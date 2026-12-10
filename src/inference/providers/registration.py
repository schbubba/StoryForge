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
from dataclasses import dataclass, field
from types import MappingProxyType, UnionType
from typing import Union, get_args, get_origin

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
    read_integration_override,
)
from ..contracts.exceptions import ConfigurationError
from ..contracts.models import Locality
from ..integrations.definition import IntegrationDefinition
from ..integrations.loader import IntegrationCatalog
from ..integrations.resolver import ResolvedIntegration, resolve_integration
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
    """Which of the common values a legacy settings group supplies.

    ``enabled`` always comes from the group; the other four are named here so a
    group that has no address (AirLLM) cannot leak one.
    """

    name: str
    base_url: bool = False
    api_key: bool = False
    display_name: bool = False
    locality: bool = False


#: The settings group behind a shipped id, kept so existing deployments behave
#: as before. This table is data: it is the only id-keyed lookup left, and making
#: it a definition field is a schema change tracked separately.
_COMPATIBILITY_GROUPS: Mapping[str, _Group] = MappingProxyType(
    {
        "airllm": _Group("airllm"),
        "colibri": _Group("colibri", True, True, True, True),
        "openai": _Group("openai", True, True, True, True),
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
                resolved=resolved,
            )
        )
    return configs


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
    """Build the OpenAI-compatible provider for any matching definition."""
    if config.base_url is None:
        raise ConfigurationError(
            f"Integration '{config.definition_id}' has no endpoint",
            details={"definition": config.definition_id},
        )
    # The adapter group supplies tuning (timeouts, excluded patterns,
    # concurrency); the five common values are replaced below.
    values = settings.openai.model_dump() if config.definition_id == "openai" else {}
    values.update(_reference_values(config, OpenAISettings))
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
    values.update(_reference_values(config, AirLLMSettings))
    values["enabled"] = True
    return AirLLMProvider(
        AirLLMSettings(_env_file=None, **values),
        provider_id=config.definition_id,
        display_name=config.display_name,
    )


def build_colibri(config: ProviderConfig, settings: ServiceSettings) -> InferenceProvider:
    """Build the Colibri provider, reusing its engine tuning."""
    values = settings.colibri.model_dump()
    values.update(_reference_values(config, ColibriSettings))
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


#: Adapter id -> the settings model its definition's references feed.
ADAPTER_SETTINGS: Mapping[str, type[BaseModel]] = MappingProxyType(
    {
        "airllm": AirLLMSettings,
        "colibri": ColibriSettings,
        "openai-compatible": OpenAISettings,
    }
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
