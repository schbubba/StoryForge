"""What one inference definition will use at work, for verification.

The admin API has to answer three questions for one definition without building
a provider: which endpoint it will use, which health route answers it, and which
key the adapter will send. Registration already applies the same precedence; this
module reads it in one place so the test and the started provider cannot drift.
"""

from __future__ import annotations

from collections.abc import Mapping
from dataclasses import dataclass
from urllib.parse import urlsplit

from ..configuration.settings import OpenAISettings, ServiceSettings
from ..integrations.definition import IntegrationDefinition
from ..integrations.loader import LoadedIntegration
from ..integrations.resolver import resolve_integration
from ..integrations.routes import HEALTH, Routes
from ..providers.registration import ADAPTER_REGISTRY, choose_endpoint
from ..storage.credentials import (
    CredentialResolver,
    ResolvedCredential,
    definition_environment_key,
)
from ..storage.vault import SecretStore
from ..storage.verification import IntegrationVerificationStore, VerificationRecord


@dataclass(frozen=True, slots=True)
class EndpointState:
    """The effective endpoint, plus the test record that describes it."""

    base_url: str | None
    verification: VerificationRecord | None
    #: A record exists but does not describe this endpoint or route.
    stale: bool = False


def effective_endpoint(
    loaded: LoadedIntegration,
    settings: ServiceSettings,
    environ: Mapping[str, str] | None = None,
) -> str | None:
    """The endpoint this definition uses, highest precedence first."""
    definition = loaded.definition
    group = _settings_group(definition, settings)
    return choose_endpoint(
        settings.integration_endpoints.get(definition.id),
        group.base_url if group is not None else None,
        resolve_integration(loaded, settings=settings, environ=environ).endpoint,
    )


def endpoint_state(
    loaded: LoadedIntegration,
    settings: ServiceSettings,
    verifications: IntegrationVerificationStore | None,
    environ: Mapping[str, str] | None = None,
) -> EndpointState:
    """The endpoint, and the record only when it still describes that endpoint."""
    definition = loaded.definition
    base_url = effective_endpoint(loaded, settings, environ)
    if verifications is None:
        return EndpointState(base_url=base_url, verification=None)
    record = verifications.get(definition.id)
    if record is None:
        return EndpointState(base_url=base_url, verification=None)
    method, path = health_route(definition)
    if base_url is None or not record.matches(
        base_url=base_url, health_method=method, health_path=path
    ):
        return EndpointState(base_url=base_url, verification=None, stale=True)
    return EndpointState(base_url=base_url, verification=record)


def health_route(definition: IntegrationDefinition) -> tuple[str, str]:
    """The method and path the definition declares for its health probe."""
    capability = next(
        entry for entry in definition.capabilities if entry.id == HEALTH
    )
    # The loader holds an HTTP definition to GET on this route, so both are set.
    return capability.method or "GET", capability.path or ""


def provider_credential(
    definition: IntegrationDefinition,
    settings: ServiceSettings,
    environ: Mapping[str, str] | None = None,
    *,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
) -> ResolvedCredential:
    """The live credential and source the adapter would use."""
    group = _settings_group(definition, settings)
    environment_key = definition_environment_key(definition.id, environ=environ)
    if environment_key is None and group is not None and group.api_key:
        environment_key = group.api_key
    resolver = credential_resolver or CredentialResolver(secret_store)
    return resolver.resolve(definition.id, environment_key)


def provider_api_key(
    definition: IntegrationDefinition,
    settings: ServiceSettings,
    environ: Mapping[str, str] | None = None,
    *,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
) -> str | None:
    """The key the adapter would send, from the same channels it reads."""
    return provider_credential(
        definition,
        settings,
        environ,
        secret_store=secret_store,
        credential_resolver=credential_resolver,
    ).api_key


def probe_headers(
    definition: IntegrationDefinition, api_key: str | None
) -> dict[str, str]:
    """The headers an endpoint test sends for this definition's adapter.

    An adapter that registers a header builder supplies its own credential
    header; every other adapter keeps the bearer token the shared client sends.
    """
    registration = ADAPTER_REGISTRY.get(definition.adapter)
    builder = registration.probe_headers if registration is not None else None
    if builder is not None:
        return dict(builder(api_key))
    return {"Authorization": f"Bearer {api_key}"} if api_key else {}


def _origin(value: str) -> tuple[str, str, int] | None:
    """The scheme, host and port of one endpoint, with the default port filled in."""
    try:
        parsed = urlsplit(value)
        port = parsed.port
    except ValueError:
        return None
    scheme = parsed.scheme.lower()
    return (
        scheme,
        (parsed.hostname or "").lower(),
        port if port is not None else (443 if scheme == "https" else 80),
    )


def same_origin(left: str, right: str) -> bool:
    """Whether two endpoints name the same scheme, host and port."""
    left_origin = _origin(left)
    return left_origin is not None and left_origin == _origin(right)


def probe_timeouts(
    loaded: LoadedIntegration,
    settings: ServiceSettings,
    environ: Mapping[str, str] | None = None,
) -> dict:
    """The timeout and TLS values a health request uses for this definition.

    A definition that names a settings group takes them from that group, which
    the operator can set. A group-less definition has no operator section, so its
    own ``config`` values decide, then the adapter defaults. A ``${...}``
    reference resolves through the same resolver registration uses, so the test
    sends the value the started provider would.
    """
    definition = loaded.definition
    group = _settings_group(definition, settings)
    values = (group or OpenAISettings(_env_file=None)).model_dump()
    if group is None:
        resolved = resolve_integration(
            loaded, settings=settings, environ=environ
        )
        for name, value in resolved.values.items():
            if name in values:
                values[name] = value.value
    typed = OpenAISettings.model_validate(values)
    return {
        "health_timeout": typed.health_timeout_seconds,
        "connect_timeout": typed.connect_timeout_seconds,
        "verify_tls": typed.verify_tls,
    }


def routes_for(definition: IntegrationDefinition) -> Routes:
    """The three paths the adapter sends for this definition."""
    return Routes.from_definition(definition)


def _settings_group(
    definition: IntegrationDefinition, settings: ServiceSettings
) -> OpenAISettings | None:
    name = definition.legacySettings
    if name is None or not hasattr(settings, name):
        return None
    group = getattr(settings, name)
    return group if isinstance(group, OpenAISettings) else None


__all__ = [
    "EndpointState",
    "effective_endpoint",
    "endpoint_state",
    "health_route",
    "probe_headers",
    "probe_timeouts",
    "provider_api_key",
    "provider_credential",
    "routes_for",
    "same_origin",
]
