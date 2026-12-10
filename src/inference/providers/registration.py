"""Turn inference definitions into provider instances.

One definition registers one provider. The definition's ``id`` is the provider
id, its ``adapter`` selects the factory, and its endpoint, name and locality are
the defaults. Runtime values come from the generic
``INFERENCE_INTEGRATIONS_<ID>__*`` block. A definition id that already has a
legacy settings group (``airllm``, ``colibri``, ``openai``) keeps that group and
its tuning, so existing deployments behave as before.

An enabled definition whose required field has no value stops startup here; a
missing factory is tolerated and skipped, with a warning. An unknown adapter is a
loader error and never reaches this module.
"""

from __future__ import annotations

import os
from collections.abc import Callable, Mapping
from dataclasses import dataclass, field
from types import MappingProxyType, UnionType
from typing import Union, get_args, get_origin
from urllib.parse import urlsplit

from pydantic import BaseModel, SecretStr, ValidationError

from ..configuration.settings import (
    INTEGRATION_ENV_PREFIX,
    INTEGRATION_PATH_ENV,
    AirLLMSettings,
    ColibriSettings,
    IntegrationOverride,
    OpenAISettings,
    ServiceSettings,
    integration_env_prefix,
    is_loopback_host,
    read_integration_override,
)
from ..contracts.exceptions import ConfigurationError
from ..contracts.models import Locality
from ..integrations.adapters import ADAPTER_SETTINGS
from ..integrations.definition import IntegrationDefinition
from ..integrations.loader import ENFORCEABLE_REQUIRED_FIELDS, IntegrationCatalog
from ..integrations.resolver import ResolvedIntegration, resolve_integration
from ..integrations.routes import Routes
from .airllm import AirLLMProvider
from .base import InferenceProvider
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
    #: The definition plus the values its ``${...}`` references resolved to.
    #: Kept out of the representation, so a resolved value cannot reach a log.
    resolved: ResolvedIntegration | None = field(default=None, repr=False)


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


@dataclass(frozen=True)
class _Group:
    """Which values a legacy settings group supplies.

    ``enabled`` always comes from the group; the other four are named here so a
    group that has no address (AirLLM) cannot leak one. ``settings`` is the
    model a shared adapter reads its tuning from, or None for a group that only
    holds common values.
    """

    name: str
    base_url: bool = False
    api_key: bool = False
    display_name: bool = False
    locality: bool = False
    settings: type[OpenAISettings] | None = None


#: The settings group behind a shipped id, kept so existing deployments behave
#: as before. This table is data: it is the only id-keyed lookup left, and making
#: it a definition field is a schema change tracked separately.
_COMPATIBILITY_GROUPS: Mapping[str, _Group] = MappingProxyType(
    {
        "airllm": _Group("airllm"),
        "colibri": _Group(
            "colibri", True, True, True, True, settings=ColibriSettings
        ),
        "openai": _Group("openai", True, True, True, True, settings=OpenAISettings),
    }
)


def _compatibility_defaults(
            settings: ServiceSettings, definition: IntegrationDefinition
) -> _Defaults | None:
    """The settings group an existing provider already uses, if it has one.

    The group keeps ``INFERENCE_AIRLLM_ENABLED`` and the Colibri/OpenAI groups
    working, so an existing deployment behaves as before.
    """
    mapping = _COMPATIBILITY_GROUPS.get(definition.id)
    if mapping is None:
        return None
    group = getattr(settings, mapping.name)
    return _Defaults(
        enabled=group.enabled,
        base_url=group.base_url if mapping.base_url else None,
        api_key=_secret(group.api_key) if mapping.api_key else None,
        display_name=(
            group.display_name if mapping.display_name else definition.name
        ),
        locality=group.locality if mapping.locality else Locality.LOCAL,
    )


def _definition_defaults(
    definition: IntegrationDefinition, endpoint: str | None
) -> _Defaults:
    """Defaults for a definition with no legacy settings group."""
    declared = definition.endpoint
    if endpoint is None or declared is None:
        # In-process definitions have no address and run on this machine.
        base_url, locality = None, Locality.LOCAL
    else:
        base_url = endpoint
        locality = Locality.LOCAL if declared.local else Locality.CLOUD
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
        if name == INTEGRATION_PATH_ENV:
            # Startup reads this one as the override directory.
            continue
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
        resolved = resolve_integration(loaded, settings=settings, environ=source)
        _check_reference_values(definition, resolved)
        defaults = _compatibility_defaults(settings, definition)
        if defaults is None:
            defaults = _definition_defaults(definition, resolved.endpoint)
        override = read_integration_override(definition.id, environ=source)
        _reject_in_process_overrides(definition, override)
        config = ProviderConfig(
            definition_id=definition.id,
            adapter=definition.adapter,
            display_name=(
                override.display_name
                if override.display_name is not None
                else defaults.display_name
            ),
            enabled=(
                override.enabled if override.enabled is not None else defaults.enabled
            ),
            base_url=(
                override.base_url
                if override.base_url is not None
                else defaults.base_url
            ),
            api_key=(
                override.api_key if override.api_key is not None else defaults.api_key
            ),
            locality=(
                override.locality
                if override.locality is not None
                else defaults.locality
            ),
            resolved=resolved,
        )
        _reject_versioned_endpoint(definition, config)
        _check_required_fields(definition, config)
        configs.append(config)
    return configs


def _check_required_fields(
    definition: IntegrationDefinition, config: ProviderConfig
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
    - A field counts as supplied when the definition resolves it or the
      override block sets it, even when the adapter then leaves its value
      empty. A definition that can start without one of its settings marks it
      optional and reports the gap at work, which is what the shipped AirLLM
      definition does with its model catalogue. A field the adapter's settings
      group owns is never required: the loader refuses the flag, because the
      group always holds a value.
    """
    if not config.enabled:
        return
    missing = [
        field.name
        for field in (*definition.auth.fields, *definition.config)
        if field.required and not _supplied(field.name, config)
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


def _supplied(name: str, config: ProviderConfig) -> bool:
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


#: Fields the ``INFERENCE_INTEGRATIONS_<ID>__*`` block can actually set, limited
#: to the ones a definition can still be missing. It is the loader's own set, so
#: the two rules cannot drift.
_SETTABLE_FIELDS = ENFORCEABLE_REQUIRED_FIELDS


def _advice(
    definition: IntegrationDefinition, names: list[str]
) -> tuple[str, dict[str, str]]:
    """How to supply a missing field, and the details that go with it.

    Only a field the override block carries gets an environment variable in the
    message; naming a variable the service rejects would be worse than none. When
    several fields are missing, the remedy points at one the operator can act on.
    """
    settable = next((name for name in names if name in _SETTABLE_FIELDS), None)
    if settable is not None:
        variable = f"{integration_env_prefix(definition.id)}{settable.upper()}"
        return f"set {variable}", {
            "field": settable,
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


def _reference_values(
    config: ProviderConfig, model: type[BaseModel]
) -> dict[str, object]:
    """The values a definition's references supply for a settings model.

    Only a reference counts: a literal default is the definition's own opinion
    and must not override a setting the operator already chose. A list-valued
    setting is skipped, because a reference is a single value - a list syntax is
    a separate decision.
    """
    if config.resolved is None:
        return {}
    allowed = _scalar_fields(model)
    return {
        name: value
        for name, value in config.resolved.reference_values().items()
        if name in allowed
    }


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

    The definition's settings group supplies the tuning (timeouts, the wire
    profile, excluded patterns, concurrency); the common values are replaced
    below. A definition with no group and no endpoint is left to the provider,
    which reports it as unconfigured instead of vanishing from the catalogue.
    """
    group = _COMPATIBILITY_GROUPS.get(config.definition_id)
    model = group.settings if group is not None and group.settings else OpenAISettings
    values = (
        getattr(settings, group.name).model_dump()
        if group is not None
        else {}
    )
    values.update(_reference_values(config, OpenAISettings))
    values.update(
        enabled=True,
        base_url=config.base_url,
        api_key=_api_key(config),
        display_name=config.display_name,
        locality=config.locality,
    )
    return OpenAICompatibleProvider(
        model(_env_file=None, **values),
        provider_id=config.definition_id,
        routes=_routes(config),
    )


def build_airllm(config: ProviderConfig, settings: ServiceSettings) -> InferenceProvider:
    """Build the in-process AirLLM provider with its configured model list."""
    values = settings.airllm.model_dump()
    values.update(_reference_values(config, AirLLMSettings))
    values["enabled"] = True
    return AirLLMProvider(
        AirLLMSettings(_env_file=None, **values),
        provider_id=config.definition_id,
        display_name=config.display_name,
    )


#: Adapter id -> the code that builds its provider. A new definition that names
#: one of these adapters needs no Python change.
ADAPTER_FACTORIES: Mapping[str, AdapterFactory] = MappingProxyType(
    {
        "airllm": build_airllm,
        "openai-compatible": build_openai_compatible,
    }
)
