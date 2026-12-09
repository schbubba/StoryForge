"""Turn inference definitions into provider instances.

One definition registers one provider. The definition's ``id`` is the provider
id, its ``adapter`` selects the factory, and its endpoint, name and locality are
the defaults. Runtime values come from the generic
``INFERENCE_INTEGRATIONS_<ID>__*`` block. A definition id that already has a
legacy settings group (``airllm``, ``colibri``, ``openai``) keeps that group and
its tuning, so existing deployments behave as before.

Only a missing factory is tolerated here: the service warns and skips it. An
unknown adapter is a loader error and never reaches this module.
"""

from __future__ import annotations

import os
from collections.abc import Callable, Mapping
from dataclasses import dataclass
from types import MappingProxyType

from pydantic import SecretStr

from ..configuration.settings import (
    INTEGRATION_ENV_PREFIX,
    AirLLMSettings,
    ColibriSettings,
    IntegrationOverride,
    OpenAISettings,
    ServiceSettings,
    integration_env_prefix,
    read_integration_override,
)
from ..contracts.exceptions import ConfigurationError
from ..contracts.models import Locality
from ..integrations.definition import IntegrationDefinition
from ..integrations.loader import IntegrationCatalog
from .airllm import AirLLMProvider
from .base import InferenceProvider
from .colibri import ColibriProvider
from .openai_compatible import OpenAICompatibleProvider


@dataclass(frozen=True)
class ProviderConfig:
    """The resolved settings for one definition, before a provider exists."""

    definition_id: str
    adapter: str
    display_name: str
    enabled: bool
    base_url: str | None
    api_key: SecretStr | None
    locality: Locality


AdapterFactory = Callable[[ProviderConfig, ServiceSettings], InferenceProvider | None]


def _secret(value: str | None) -> SecretStr | None:
    return SecretStr(value) if value else None


@dataclass(frozen=True)
class _Defaults:
    enabled: bool
    base_url: str | None
    api_key: SecretStr | None
    display_name: str
    locality: Locality


def _legacy_defaults(
    settings: ServiceSettings, definition: IntegrationDefinition
) -> _Defaults | None:
    """The settings group an existing provider already uses, if it has one."""
    definition_id = definition.id
    if definition_id == "airllm":
        group = settings.airllm
        return _Defaults(
            enabled=group.enabled,
            base_url=None,
            api_key=None,
            display_name=definition.name,
            locality=Locality.LOCAL,
        )
    if definition_id == "colibri":
        group = settings.colibri
        return _Defaults(
            enabled=group.enabled,
            base_url=group.base_url,
            api_key=_secret(group.api_key),
            display_name=group.display_name,
            locality=group.locality,
        )
    if definition_id == "openai":
        group = settings.openai
        return _Defaults(
            enabled=group.enabled,
            base_url=group.base_url,
            api_key=_secret(group.api_key),
            display_name=group.display_name,
            locality=group.locality,
        )
    return None


def _definition_defaults(definition: IntegrationDefinition) -> _Defaults:
    """Defaults for a definition with no legacy settings group."""
    endpoint = definition.endpoint
    if endpoint is None:
        # In-process definitions have no address and run on this machine.
        base_url, locality = None, Locality.LOCAL
    else:
        base_url = endpoint.default
        locality = Locality.LOCAL if endpoint.local else Locality.CLOUD
    return _Defaults(
        enabled=False,
        base_url=base_url,
        api_key=None,
        display_name=definition.name,
        locality=locality,
    )


def _check_environment_names(
    catalog: IntegrationCatalog, environ: Mapping[str, str]
) -> None:
    """Reject a block that names no definition, e.g. a misspelled id."""
    known = tuple(
        integration_env_prefix(loaded.definition.id)
        for loaded in catalog.entries.values()
    )
    for name in environ:
        if name.startswith(INTEGRATION_ENV_PREFIX) and not name.startswith(known):
            raise ConfigurationError(
                f"Unknown integration setting '{name}'",
                details={
                    "known_ids": sorted(
                        loaded.definition.id
                        for loaded in catalog.entries.values()
                    )
                },
            )


def _reject_in_process_overrides(
    definition: IntegrationDefinition, override: IntegrationOverride
) -> None:
    """An in-process definition has no address and no key."""
    if definition.endpoint is not None:
        return
    unsupported = [
        name
        for name, value in (
            ("base_url", override.base_url),
            ("api_key", override.api_key),
            ("locality", override.locality),
        )
        if value is not None
    ]
    if unsupported:
        raise ConfigurationError(
            (
                f"Integration '{definition.id}' is in-process and does not "
                f"accept: {', '.join(unsupported)}"
            ),
            details={"definition": definition.id, "unsupported": unsupported},
        )


def resolve_provider_configs(
    settings: ServiceSettings,
    catalog: IntegrationCatalog,
    *,
    environ: Mapping[str, str] | None = None,
) -> list[ProviderConfig]:
    """Resolve every inference definition, in catalog order."""
    source = os.environ if environ is None else environ
    _check_environment_names(catalog, source)
    configs: list[ProviderConfig] = []
    for loaded in catalog.for_kind("inference"):
        definition = loaded.definition
        defaults = _legacy_defaults(settings, definition)
        if defaults is None:
            defaults = _definition_defaults(definition)
        override = read_integration_override(definition.id, environ=source)
        _reject_in_process_overrides(definition, override)
        configs.append(
            ProviderConfig(
                definition_id=definition.id,
                adapter=definition.adapter,
                display_name=(
                    override.display_name
                    if override.display_name is not None
                    else defaults.display_name
                ),
                enabled=(
                    override.enabled
                    if override.enabled is not None
                    else defaults.enabled
                ),
                base_url=(
                    override.base_url
                    if override.base_url is not None
                    else defaults.base_url
                ),
                api_key=(
                    override.api_key
                    if override.api_key is not None
                    else defaults.api_key
                ),
                locality=(
                    override.locality
                    if override.locality is not None
                    else defaults.locality
                ),
            )
        )
    return configs


def _api_key(config: ProviderConfig) -> str | None:
    return config.api_key.get_secret_value() if config.api_key else None


def build_openai_compatible(
    config: ProviderConfig, settings: ServiceSettings
) -> InferenceProvider:
    """Build the OpenAI-compatible provider for any matching definition."""
    if config.base_url is None:
        raise ConfigurationError(
            f"Integration '{config.definition_id}' has no endpoint",
            details={"definition": config.definition_id},
        )
    # The adapter group supplies tuning (timeouts, excluded patterns,
    # concurrency); the five common values are replaced below.
    values = settings.openai.model_dump() if config.definition_id == "openai" else {}
    values.update(
        enabled=True,
        base_url=config.base_url,
        api_key=_api_key(config),
        display_name=config.display_name,
        locality=config.locality,
    )
    return OpenAICompatibleProvider(
        OpenAISettings(_env_file=None, **values),
        provider_id=config.definition_id,
    )


def build_airllm(config: ProviderConfig, settings: ServiceSettings) -> InferenceProvider:
    """Build the in-process AirLLM provider with its configured model list."""
    values = settings.airllm.model_dump()
    values["enabled"] = True
    return AirLLMProvider(
        AirLLMSettings(_env_file=None, **values),
        provider_id=config.definition_id,
        display_name=config.display_name,
    )


def build_colibri(config: ProviderConfig, settings: ServiceSettings) -> InferenceProvider:
    """Build the Colibri provider, reusing its engine tuning."""
    values = settings.colibri.model_dump()
    values.update(
        enabled=True,
        base_url=config.base_url,
        api_key=_api_key(config),
        display_name=config.display_name,
        locality=config.locality,
    )
    return ColibriProvider(
        ColibriSettings(_env_file=None, **values),
        provider_id=config.definition_id,
    )


#: Adapter id -> the code that builds its provider. A new definition that names
#: one of these adapters needs no Python change.
ADAPTER_FACTORIES: Mapping[str, AdapterFactory] = MappingProxyType(
    {
        "airllm": build_airllm,
        "colibri": build_colibri,
        "openai-compatible": build_openai_compatible,
    }
)
