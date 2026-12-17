"""Turn inference definitions into provider instances.

One definition registers one provider. The definition's ``id`` is the provider
id, its ``adapter`` selects the factory, and its endpoint, name and locality are
the defaults. A shipped definition that names a legacy settings group
(``legacySettings: colibri``) keeps that group and its tuning, so existing
deployments behave as before. The environment supplies only an API key or
token; every other value comes from the definition or the runtime
configuration.

An enabled definition whose required field has no value stops startup here. An
unknown adapter, or a known adapter with no factory, is refused; the adapter
registry binds each adapter's loader metadata to its factory at import.
"""

from __future__ import annotations

import os
from collections.abc import Callable, Mapping
from dataclasses import dataclass, field, replace
from types import MappingProxyType, UnionType
from typing import TypeVar, Union, get_args, get_origin
from urllib.parse import urlsplit

from pydantic import BaseModel, SecretStr, ValidationError

from ..configuration.settings import (
    DEFINITION_TUNING_FIELDS,
    INTEGRATION_ENV_PREFIX,
    INTEGRATION_PATH_ENV,
    AnthropicSettings,
    IntegrationOverride,
    OpenAISettings,
    ServiceSettings,
    check_environment,
    integration_env_prefix,
    is_loopback_host,
    read_integration_override,
)
from ..contracts.exceptions import ConfigurationError
from ..contracts.models import Locality
from ..integrations.adapters import ADAPTER_SETTINGS, KNOWN_ADAPTERS
from ..integrations.definition import IntegrationDefinition
from ..integrations.loader import AdapterSpec, IntegrationCatalog
from ..integrations.resolver import ResolvedIntegration, resolve_integration
from ..integrations.routes import Routes
from ..integrations.settings_groups import SETTINGS_GROUPS
from ..monitoring.logging import get_logger
from ..storage.credentials import (
    CredentialResolver,
    active_connection_api_key,
    definition_environment_key,
    override_api_key,
)
from ..storage.vault import SecretStore
from .anthropic import AnthropicProvider
from .anthropic.client import probe_headers as anthropic_probe_headers
from .base import InferenceProvider
from .openai_compatible import OpenAICompatibleProvider

logger = get_logger(__name__)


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
    #: The definition plus the values its ``${...}`` references resolved to.
    #: Kept out of the representation, so a resolved value cannot reach a log.
    resolved: ResolvedIntegration | None = field(default=None, repr=False)
    #: The merged adapter settings, built once. The factory copies it and sets
    #: the resolved identity, so the check and the provider cannot drift.
    tuning: BaseModel | None = field(default=None, repr=False)
    #: Reads the current managed or environment credential for each request.
    credential_provider: Callable[[], str | None] | None = field(
        default=None, repr=False
    )


AdapterFactory = Callable[[ProviderConfig, ServiceSettings], InferenceProvider | None]


def _settings_model(definition: IntegrationDefinition) -> type[BaseModel]:
    """The settings model that owns this definition's tuning.

    A named settings group owns its values. A group-less definition is owned by
    the model its adapter registered, so a new adapter gets its own fields
    without adding a section to the runtime-configuration document.
    """
    name = definition.legacySettings
    if name is not None:
        return SETTINGS_GROUPS[name]
    return ADAPTER_SETTINGS.get(definition.adapter, OpenAISettings)


def _secret(value: str | None) -> SecretStr | None:
    return SecretStr(value) if value else None


@dataclass(frozen=True)
class _Defaults:
    enabled: bool
    base_url: str | None
    api_key: SecretStr | None
    display_name: str | None
    locality: Locality | None


def _compatibility_defaults(
    settings: ServiceSettings, definition: IntegrationDefinition
) -> _Defaults | None:
    """The values an operator explicitly set in the named settings group.

    The definition supplies the identity defaults. A group field that is unset
    is ``None`` and is skipped, so it cannot erase the definition value. The
    loader has already refused an unknown group name, a name on an override and
    a name on a media definition, so a catalog member cannot reach here with one.
    """
    name = definition.legacySettings
    if name is None:
        return None
    values = getattr(settings, name)
    return _Defaults(
        enabled=values.enabled,
        base_url=values.base_url,
        api_key=_secret(values.api_key),
        display_name=values.display_name,
        locality=values.locality,
    )


def _definition_defaults(
    definition: IntegrationDefinition, endpoint: str | None
) -> _Defaults:
    """Defaults for a definition with no legacy settings group."""
    declared = definition.endpoint
    # An in-process definition has no address and runs on this machine.
    base_url = None if endpoint is None or declared is None else endpoint
    return _Defaults(
        enabled=False,
        base_url=base_url,
        api_key=None,
        display_name=definition.name,
        locality=None,
    )


def _check_environment_names(
    catalog: IntegrationCatalog, environ: Mapping[str, str]
) -> None:
    """Reject a block that names no definition, e.g. a misspelled id.

    :func:`check_environment` owns the rule that only a credential may come
    from the environment. This check adds the catalog's id list, which that
    function cannot know.
    """
    known = {
        integration_env_prefix(loaded.definition.id): loaded.definition.id
        for loaded in catalog.entries.values()
    }
    for name in sorted(environ):
        if name == INTEGRATION_PATH_ENV:
            # Startup reads this one as the override directory.
            continue
        if not name.startswith(INTEGRATION_ENV_PREFIX):
            continue
        if not any(name.startswith(prefix) for prefix in known):
            raise ConfigurationError(
                f"Unknown integration setting '{name}'",
                details={"known_ids": sorted(known.values())},
            )


def _reject_in_process_overrides(
    definition: IntegrationDefinition, override: IntegrationOverride
) -> None:
    """An in-process definition has no address and no key."""
    if definition.endpoint is not None or override.api_key is None:
        return
    raise ConfigurationError(
        f"Integration '{definition.id}' is in-process and does not accept: api_key",
        details={"definition": definition.id, "unsupported": ["api_key"]},
    )


def _check_provider_enablement(
    providers: Mapping[str, bool], catalog: IntegrationCatalog
) -> None:
    """Refuse a managed entry that names no inference definition."""
    known = {
        loaded.definition.id for loaded in catalog.for_kind("inference")
    }
    for name in providers:
        if name not in known:
            raise ConfigurationError(
                (
                    f"Provider enablement names unknown integration '{name}'; "
                    f"known: {', '.join(sorted(known)) or 'none'}"
                ),
                details={"setting": f"providers.{name}"},
            )


def _check_endpoint_overrides(
    overrides: Mapping[str, str],
    catalog: IntegrationCatalog,
) -> None:
    """Refuse an endpoint entry that names no inference definition."""
    known = {loaded.definition.id for loaded in catalog.for_kind("inference")}
    for name in overrides:
        if name not in known:
            raise ConfigurationError(
                (
                    f"Endpoint override names unknown integration '{name}'; "
                    f"known: {', '.join(sorted(known)) or 'none'}"
                ),
                details={"setting": f"integration_endpoints.{name}"},
            )


def check_managed_integrations(
    settings: ServiceSettings, catalog: IntegrationCatalog
) -> None:
    """Refuse a managed entry that names no inference definition.

    The admin API calls this before it saves a provider map or an endpoint
    entry, so a typo is a client error instead of a provider that silently
    never starts.
    """
    _check_provider_enablement(settings.providers, catalog)
    _check_endpoint_overrides(settings.integration_endpoints, catalog)


def effective_enabled(
    definition: IntegrationDefinition, settings: ServiceSettings
) -> bool:
    """Whether registration will enable this definition.

    The managed ``providers`` map wins, then the named settings group, then the
    definition default (off). The admin gate reads the same function, so a
    provider cannot be enabled by a channel the gate does not check.
    """
    managed = settings.providers.get(definition.id)
    if managed is not None:
        return managed
    group = _compatibility_defaults(settings, definition)
    return group.enabled if group is not None else False


def choose_endpoint(
    override: str | None, group_base_url: str | None, definition_endpoint: str | None
) -> str | None:
    """The one endpoint precedence rule: operator, group, definition."""
    return _first(override, group_base_url, definition_endpoint)


def resolve_provider_configs(
    settings: ServiceSettings,
    catalog: IntegrationCatalog,
    *,
    environ: Mapping[str, str] | None = None,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
) -> list[ProviderConfig]:
    """Resolve every inference definition, in catalog order."""
    if environ is None:
        # The gate also reads `.env`, so a direct caller cannot skip it.
        check_environment()
        source = os.environ
    else:
        check_environment(environ)
        source = environ
    resolver = credential_resolver or CredentialResolver(secret_store)
    allow_user_connection_credentials = (
        resolver.secret_store is not None
        or bool(settings.capability_public_key_file)
    )
    _check_environment_names(catalog, source)
    check_managed_integrations(settings, catalog)
    configs: list[ProviderConfig] = []
    for loaded in catalog.for_kind("inference"):
        definition = loaded.definition
        resolved = resolve_integration(loaded, settings=settings, environ=source)
        _check_reference_values(definition, resolved)
        _check_config_names(definition)
        group = _compatibility_defaults(settings, definition)
        defaults = _definition_defaults(definition, resolved.endpoint)
        override = read_integration_override(definition.id, environ=source)
        _reject_in_process_overrides(definition, override)
        environment_key = _first(
            override_api_key(override),
            group.api_key.get_secret_value() if group and group.api_key else None,
        )
        credential = resolver.resolve(definition.id, environment_key)
        group_key = (
            group.api_key.get_secret_value() if group and group.api_key else None
        )

        def live_credential(
            definition=definition,
            source=source,
            resolver=resolver,
            group_key=group_key,
        ) -> str | None:
            def installation_key() -> str | None:
                environment_now = definition_environment_key(
                    definition.id, environ=source
                )
                if environment_now is None:
                    environment_now = group_key
                return resolver.resolve(definition.id, environment_now).api_key

            return active_connection_api_key(
                f"inference:{definition.id}", "chat", installation_key
            )

        endpoint = settings.integration_endpoints.get(definition.id)
        base_url = choose_endpoint(
            endpoint,
            group.base_url if group else None,
            defaults.base_url,
        )
        if (
            base_url is not None
            and definition.endpoint is not None
            and definition.endpoint.local
            and not is_loopback_host(urlsplit(base_url).hostname)
        ):
            raise ConfigurationError(
                f"Integration '{definition.id}' declares a local endpoint but "
                "resolves to a non-loopback address",
                details={"definition": definition.id, "field": "endpoint.default"},
            )
        derived_locality = (
            Locality.LOCAL
            if base_url is None or is_loopback_host(urlsplit(base_url).hostname)
            else Locality.CLOUD
        )
        if (
            group is not None
            and group.locality is Locality.LOCAL
            and derived_locality is Locality.CLOUD
        ):
            raise ConfigurationError(
                f"Integration '{definition.id}' declares locality local but "
                "resolves to a remote endpoint",
                details={"definition": definition.id, "field": "locality"},
            )
        config = ProviderConfig(
            definition_id=definition.id,
            adapter=definition.adapter,
            # Field by field: the block wins, then a value the operator set in
            # the legacy group, then the definition. An unset group field is
            # None and cannot erase the definition default.
            display_name=(
                group.display_name if group is not None else None
            )
            or defaults.display_name,
            enabled=effective_enabled(definition, settings),
            base_url=base_url,
            api_key=_secret(credential.api_key),
            locality=derived_locality,
            resolved=resolved,
            credential_provider=live_credential,
        )
        _reject_versioned_endpoint(definition, config)
        _check_required_fields(
            definition,
            config,
            allow_user_connection_credentials=allow_user_connection_credentials,
        )
        tuning = _check_definition_tuning(config, definition, settings)
        configs.append(replace(config, tuning=tuning))
    return configs


def _check_required_fields(
    definition: IntegrationDefinition,
    config: ProviderConfig,
    *,
    allow_user_connection_credentials: bool = False,
) -> None:
    """Stop an enabled definition that a required field would break at work.

    ``required`` means one thing for an auth field and a config field alike: the
    definition needs the field to start. A provider that starts without it can
    only fail on its first work, which is the wrong time to find out, so the
    check names the definition, the field and the way to supply it. A disabled
    definition is never asked.

    Two rules keep a supported deployment legal:

    - A required ``api_key`` is satisfied on a loopback endpoint, because the
      adapter sends no key to a server on this machine.
    - A required ``api_key`` may also be supplied per request by a verified
      user connection when a vault or capability enforcement is configured;
      startup defers it and the provider fails closed if no credential arrives.
    - A field counts as supplied when the definition resolves it or the
      override block sets it, even when the adapter then leaves its value
      empty. A definition that can start without one of its settings marks it
      optional and reports the gap at work. A field the adapter's settings group
      owns is never required: the loader refuses the flag, because the group
      always holds a value.
    """
    if not config.enabled:
        return
    missing = [
        field.name
        for field in (*definition.auth.fields, *definition.config)
        if field.required
        and not _supplied(
            field.name,
            config,
            allow_user_connection_credentials=allow_user_connection_credentials,
        )
    ]
    if not missing:
        return
    remedy, details = _advice(definition, missing)
    raise ConfigurationError(
        (
            f"Integration '{definition.id}' requires "
            f"{_quoted(missing)}, and nothing supplies it: {remedy}"
        ),
        details={"definition": definition.id, **details},
    )


_Value = TypeVar("_Value")


def _first(*values: _Value | None) -> _Value | None:
    """The first value that is not None, or None."""
    return next((value for value in values if value is not None), None)


def _supplied(
    name: str,
    config: ProviderConfig,
    *,
    allow_user_connection_credentials: bool = False,
) -> bool:
    """Whether any channel holds a value for one required field.

    Two channels can supply a required field, and this is the only place that
    knows them: a value the definition resolves (a default or a ``${...}``
    reference), and a value the ``INFERENCE_INTEGRATIONS_<ID>__*`` block
    supplies. Reading both is what stops the check from refusing a field an
    operator has already set. Any other name cannot be required: the loader
    refuses the flag on a field the adapter's settings group owns, because the
    group always holds a value.
    """
    if config.resolved is not None and name in config.resolved.values:
        return True
    if name == "api_key":
        if config.api_key is not None:
            return True
        if allow_user_connection_credentials:
            return True
        # The adapter sends no key to a server on this machine.
        return config.base_url is not None and is_loopback_host(
            urlsplit(config.base_url).hostname
        )
    if name == "base_url":
        return config.base_url is not None
    # `display_name` and `locality` cannot be required, because a definition
    # always supplies a value; every other name the settings group owns cannot
    # be required either, and the loader refuses the flag on it.
    return False


def _advice(
    definition: IntegrationDefinition, names: list[str]
) -> tuple[str, dict[str, str]]:
    """How to supply a missing field, and the details that go with it.

    Only the API key can come from the environment now. A missing endpoint is
    supplied by the definition or the runtime configuration, so the message
    never names a variable the service would refuse.
    """
    if "base_url" in names:
        if definition.legacySettings is None:
            return "give the definition an endpoint", {"field": "base_url"}
        return (
            "give the definition an endpoint, or set the group base_url in "
            "/v1/admin/config",
            {"field": "base_url"},
        )
    if "api_key" in names:
        variable = f"{integration_env_prefix(definition.id)}API_KEY"
        return f"set {variable}", {
            "field": "api_key",
            "environment_variable": variable,
        }
    return f"adapter '{definition.adapter}' has no setting for it", {"field": names[0]}


def _quoted(names: list[str]) -> str:
    return ", ".join(f"'{name}'" for name in names)


def _routes(config: ProviderConfig) -> Routes:
    """The routes the definition declares, or a startup error naming it."""
    if config.resolved is None:
        raise ConfigurationError(
            f"Integration '{config.definition_id}' has no definition to read its "
            "routes from",
            details={"definition": config.definition_id},
        )
    return Routes.from_definition(config.resolved.definition)


def _reject_versioned_endpoint(
    definition: IntegrationDefinition, config: ProviderConfig
) -> None:
    """Refuse an endpoint whose path repeats the version in the routes.

    The definition owns the paths. When they already carry ``v1`` the endpoint
    must be the server root; an endpoint that also ends in ``/v1`` would send
    every request one level too deep. This runs with the other checks, before
    any provider exists: a factory that raises is logged and the provider
    disappears.
    """
    if not config.enabled or config.base_url is None:
        return
    if definition.endpoint is None:
        return
    routes = Routes.from_definition(definition)
    versioned = any(
        path == "v1" or path.startswith("v1/")
        for path in (routes.chat, routes.models, routes.health)
    )
    if not versioned:
        return
    path = urlsplit(config.base_url).path.rstrip("/")
    if path.endswith("/v1"):
        raise ConfigurationError(
            f"Integration '{definition.id}' points its endpoint at '/v1', and "
            "its routes already carry 'v1'; use the server root",
            details={"definition": definition.id, "field": "base_url"},
        )


def _api_key(config: ProviderConfig) -> str | None:
    return config.api_key.get_secret_value() if config.api_key else None


def _definition_values(
    config: ProviderConfig, model: type[BaseModel]
) -> dict[str, object]:
    """The values a definition's ``config`` supplies for a settings model.

    Both a literal default and a resolved reference count. The caller has
    already refused a name the adapter's settings model does not own.
    """
    if config.resolved is None:
        return {}
    values: dict[str, object] = {}
    for name, resolved in config.resolved.values.items():
        if name not in model.model_fields:
            continue
        value = resolved.value
        values[name] = list(value) if isinstance(value, tuple) else value
    return values


def _tuning_values(
    config: ProviderConfig,
    definition: IntegrationDefinition,
    settings: ServiceSettings,
    model: type[BaseModel],
) -> dict[str, object]:
    """Merge adapter tuning, lowest precedence first.

    The settings group holds the deployment values and their defaults. An
    operator value in the group is explicit and wins; otherwise the definition's
    ``config`` value replaces the group default, so the definition is the one
    owner of the shipped wire profile.
    """
    name = definition.legacySettings
    group = getattr(settings, name) if name else None
    if group is None:
        # A group-less definition takes its tuning from the definition. The
        # admin document is scoped to a named group, so it must not tune a
        # definition that names none.
        group = model(_env_file=None)
    values: dict[str, object] = group.model_dump()
    explicit = group.model_fields_set
    for key, value in _definition_values(config, model).items():
        if key in explicit and values.get(key) is not None:
            continue
        values[key] = value
    return values


def _check_config_names(definition: IntegrationDefinition) -> None:
    """Refuse a config field that no adapter setting consumes.

    A registered inference adapter reads its settings model, so that model is
    the only consumer a config field can have. This covers every config field,
    with or without a default, and runs for a disabled definition too: a dead
    declaration is a definition error, not a deployment choice.
    """
    if definition.adapter not in ADAPTER_SETTINGS:
        return
    model = _settings_model(definition)
    for index, entry in enumerate(definition.config):
        if entry.name in model.model_fields:
            continue
        raise ConfigurationError(
            f"Integration '{definition.id}' sets config[{index}] "
            f"'{entry.name}', and nothing consumes it: adapter "
            f"'{definition.adapter}' has no setting with that name",
            details={"definition": definition.id, "field": f"config[{index}].name"},
        )


def _check_definition_tuning(
    config: ProviderConfig,
    definition: IntegrationDefinition,
    settings: ServiceSettings,
) -> BaseModel | None:
    """Build and validate the adapter settings, before any factory runs.

    The check runs before any factory, so a bad value stops startup with the
    definition and field named instead of making the provider disappear. It
    also refuses a definition that would leave a required tuning value as None.
    """
    if config.resolved is None or definition.adapter not in ADAPTER_SETTINGS:
        return None
    model = _settings_model(definition)
    try:
        merged = model(_env_file=None, **_tuning_values(config, definition, settings, model))
    except ValidationError as exc:
        error = exc.errors()[0]
        location = ".".join(str(part) for part in error["loc"]) or "config"
        raise ConfigurationError(
            f"Integration '{definition.id}' has an unusable value for "
            f"'{location}': {error['msg']}",
            details={"definition": definition.id, "field": location},
        ) from None
    missing = sorted(
        name
        for name in DEFINITION_TUNING_FIELDS
        if name in model.model_fields and getattr(merged, name) is None
    )
    if config.enabled and missing:
        fields = ", ".join(f"'{field}'" for field in missing)
        raise ConfigurationError(
            f"Integration '{definition.id}' must set {fields} in its config; "
            "the adapter reads them as tuning",
            details={"definition": definition.id, "fields": missing},
        )
    return merged


def _scalar_fields(model: type[BaseModel]) -> set[str]:
    """The settings a single reference can supply."""
    return {
        name for name, field in model.model_fields.items() if _is_scalar(field.annotation)
    }


def _check_reference_values(
    definition: IntegrationDefinition, resolved: ResolvedIntegration
) -> None:
    """Refuse a resolved value the adapter cannot use, before any provider exists.

    A bad value would otherwise make the settings model raise inside a factory,
    where the failure is logged and the provider silently disappears. Startup
    names the setting instead.

    A reference the adapter would ignore is also an error. A misspelled name or
    a list-valued setting would otherwise resolve and change nothing, which is
    the hardest kind of configuration mistake to notice.
    """
    supplied = resolved.reference_values()
    if not supplied:
        return
    model = ADAPTER_SETTINGS.get(definition.adapter)
    if model is None:
        raise ConfigurationError(
            f"Integration '{definition.id}' resolves values, but adapter "
            f"'{definition.adapter}' has no settings to apply them to",
            details={"definition": definition.id, "adapter": definition.adapter},
        )
    scalars = _scalar_fields(model)
    for name in supplied:
        field = model.model_fields.get(name)
        if field is None:
            raise ConfigurationError(
                f"Integration '{definition.id}' resolves '{name}', but adapter "
                f"'{definition.adapter}' has no setting with that name",
                details={"definition": definition.id, "setting": name},
            )
        if name not in scalars:
            raise ConfigurationError(
                f"Integration '{definition.id}' resolves '{name}', but that "
                "setting is a list; a reference supplies one value",
                details={"definition": definition.id, "setting": name},
            )
    supplied = {name: value for name, value in supplied.items() if name in scalars}
    try:
        model(_env_file=None, **supplied)
    except ValidationError as exc:
        error = exc.errors()[0]
        location = ".".join(str(part) for part in error["loc"]) or "references"
        raise ConfigurationError(
            f"Integration '{definition.id}' has an unusable value for "
            f"'{location}': {error['msg']}",
            details={"definition": definition.id, "setting": location},
        ) from None


def _is_scalar(annotation: object) -> bool:
    """True for ``str``, ``int``, ``float`` or ``bool``, with or without None."""
    if get_origin(annotation) in (Union, UnionType):
        return any(_is_scalar(argument) for argument in get_args(annotation))
    return annotation in (str, int, float, bool)


def build_openai_compatible(
    config: ProviderConfig, settings: ServiceSettings
) -> InferenceProvider:
    """Build the shared HTTP provider for any definition that names it.

    The definition's ``config`` supplies the tuning (the wire profile, excluded
    patterns); an operator value in the named settings group wins. Timeouts and
    concurrency stay group defaults. A definition with no endpoint is left to the provider, which
    reports it as unconfigured instead of vanishing from the catalogue.
    """
    definition = config.resolved.definition if config.resolved is not None else None
    model = _settings_model(definition) if definition is not None else OpenAISettings
    # A config from the resolver always carries its merged tuning. A caller
    # that builds one by hand gets the environment model, with no second merge.
    settings_values = config.tuning if config.tuning is not None else model(_env_file=None)
    settings_values = settings_values.model_copy(
        update={
            "enabled": True,
            "base_url": config.base_url,
            "api_key": _api_key(config),
            "display_name": config.display_name,
            "locality": config.locality,
        }
    )
    return OpenAICompatibleProvider(
        settings_values,
        provider_id=config.definition_id,
        routes=_routes(config),
        api_key_provider=config.credential_provider,
    )


def build_anthropic(
    config: ProviderConfig, settings: ServiceSettings
) -> InferenceProvider:
    """Build the Messages API provider.

    The definition supplies the tuning; the endpoint and the key come from the
    runtime configuration and the environment, as for every other definition.
    """
    values = (
        config.tuning
        if config.tuning is not None
        else AnthropicSettings(_env_file=None)
    )
    values = values.model_copy(
        update={
            "enabled": True,
            "base_url": config.base_url,
            "api_key": _api_key(config),
            "display_name": config.display_name,
            "locality": config.locality,
        }
    )
    return AnthropicProvider(
        values,
        provider_id=config.definition_id,
        routes=_routes(config),
        api_key_provider=config.credential_provider,
    )


@dataclass(frozen=True)
class AdapterRegistration:
    """One adapter: the metadata the loader checks and the code that builds it.

    Both live in one table, so a spec cannot exist without a factory or the
    other way round. ``_verify_adapter_registry`` refuses such a build at import.
    """

    spec: AdapterSpec
    factory: AdapterFactory
    #: The headers an endpoint test sends, when the adapter does not use a
    #: bearer token. None keeps the shared client's bearer behaviour.
    probe_headers: Callable[[str | None], Mapping[str, str]] | None = None


#: Adapter id -> its registration. A new definition that names one of these
#: adapters needs no Python change.
ADAPTER_REGISTRY: Mapping[str, AdapterRegistration] = MappingProxyType(
    {
        "openai-compatible": AdapterRegistration(
            spec=KNOWN_ADAPTERS["openai-compatible"],
            factory=build_openai_compatible,
        ),
        "anthropic": AdapterRegistration(
            spec=KNOWN_ADAPTERS["anthropic"],
            factory=build_anthropic,
            probe_headers=anthropic_probe_headers,
        ),
    }
)


def verify_adapter_registry(
    specs: Mapping[str, AdapterSpec] = KNOWN_ADAPTERS,
    registry: Mapping[str, AdapterRegistration] = ADAPTER_REGISTRY,
) -> None:
    """Refuse metadata and construction tables that do not name the same adapters.

    Only inference adapters build providers; a media adapter has no factory here.
    A same-id entry must also carry the known spec itself, so a second spec
    object cannot shadow the one the loader checks definitions against.
    """
    specs = {name: spec for name, spec in specs.items() if spec.kind == "inference"}
    without_factory = sorted(set(specs) - set(registry))
    without_spec = sorted(set(registry) - set(specs))
    if without_factory or without_spec:
        raise RuntimeError(
            "Adapter registry does not match the known adapters: "
            f"no factory for {without_factory}, no spec for {without_spec}"
        )
    shadowed = sorted(
        name for name, entry in registry.items() if entry.spec is not specs[name]
    )
    if shadowed:
        raise RuntimeError(
            "Adapter registry does not reuse the known adapter spec: "
            f"{shadowed}"
        )


verify_adapter_registry()
