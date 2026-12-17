"""Environment and managed-integration checks for provider registration.

These checks validate operator-controlled environment variables, provider
enablement and endpoint overrides against the loaded integration catalog before
any provider is resolved or constructed.
"""

from __future__ import annotations

from collections.abc import Mapping

from ..configuration.settings import (
    INTEGRATION_ENV_PREFIX,
    INTEGRATION_PATH_ENV,
    IntegrationOverride,
    ServiceSettings,
    integration_env_prefix,
)
from ..contracts.exceptions import ConfigurationError
from ..integrations.definition import IntegrationDefinition
from ..integrations.loader import IntegrationCatalog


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
