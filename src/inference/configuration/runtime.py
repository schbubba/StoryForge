"""Runtime-configuration persistence and environment bootstrap.

Environment variables remain the bootstrap source: on an empty database the
validated environment settings are written once. Afterwards the stored document
wins, while infrastructure-only values (bind address, logging, database path and
authentication bootstrap) always come from the process environment.
"""

from __future__ import annotations

from typing import Any

from pydantic import ValidationError

from ..contracts.exceptions import ConfigurationError
from ..monitoring.logging import get_logger
from ..storage.config import RuntimeConfigStore
from .settings import ServiceSettings

logger = get_logger(__name__)

#: Values that must be supplied by the process that starts the service. They are
#: excluded from the persisted document and from the admin API.
INFRASTRUCTURE_FIELDS: frozenset[str] = frozenset(
    {
        "host",
        "port",
        "log_level",
        "log_json",
        "database_path",
        "auth_enabled",
        "auth_bootstrap_token",
    }
)

RUNTIME_FIELDS: tuple[str, ...] = tuple(
    name for name in ServiceSettings.model_fields if name not in INFRASTRUCTURE_FIELDS
)

#: Version of the persisted runtime document. Version 2 is the first to record
#: the operator's own ``auto_load_models`` choice: version 1 documents were
#: written while that setting defaulted to ``True``, so their stored value says
#: nothing about intent and must not be trusted after the default changed.
CONFIG_DOCUMENT_VERSION = 2
CONFIG_VERSION_FIELD = "config_version"


def runtime_document(settings: ServiceSettings) -> dict[str, Any]:
    """Return only the settings that belong in the database, without its marker."""
    return settings.model_dump(mode="json", exclude=set(INFRASTRUCTURE_FIELDS))


def with_config_version(document: dict[str, Any]) -> dict[str, Any]:
    """The stored form: the values plus the version they were chosen under."""
    return {**document, CONFIG_VERSION_FIELD: CONFIG_DOCUMENT_VERSION}


def migrate_runtime_document(document: dict[str, Any]) -> dict[str, Any]:
    """Re-derive values whose stored form predates a safer default.

    A legacy document is not rejected: the affected setting is read as if it had
    never been stored, so the current default (or the process environment)
    decides it. :func:`load_runtime_settings` persists the upgraded document.
    """
    version = document.get(CONFIG_VERSION_FIELD)
    if not isinstance(version, int):
        version = 1
    if version >= CONFIG_DOCUMENT_VERSION:
        return document
    migrated = dict(document)
    # Version 2 is the step that stopped trusting a stored auto_load_models value.
    if version < 2 and migrated.pop("auto_load_models", None):
        logger.warning(
            "Ignoring a pre-versioned auto_load_models value; on-demand model "
            "loading is opt-in",
            extra={"setting": "auto_load_models", "document_version": version},
        )
    migrated[CONFIG_VERSION_FIELD] = CONFIG_DOCUMENT_VERSION
    return migrated


def merge_runtime_documents(
    base: dict[str, Any], overlay: dict[str, Any]
) -> dict[str, Any]:
    """Deep-merge a stored document over current runtime values."""
    merged = dict(base)
    for key, value in overlay.items():
        current = merged.get(key)
        if isinstance(current, dict) and isinstance(value, dict):
            merged[key] = merge_runtime_documents(current, value)
        else:
            merged[key] = value
    return merged


def apply_stored_document(
    base: dict[str, Any], stored: dict[str, Any] | None
) -> dict[str, Any]:
    """Merge a stored document over current values, migrating it on read.

    The version marker is bookkeeping for the store, so it never reaches an API
    document.
    """
    if stored is None:
        return base
    migrated = migrate_runtime_document(stored)
    overlay = {
        key: value for key, value in migrated.items() if key != CONFIG_VERSION_FIELD
    }
    return merge_runtime_documents(base, overlay)


def runtime_settings_from_document(
    base: ServiceSettings, document: dict[str, Any]
) -> ServiceSettings:
    """Validate a stored/request document over the environment's infrastructure."""
    unknown = sorted(set(document) - set(RUNTIME_FIELDS) - {CONFIG_VERSION_FIELD})
    if unknown:
        raise ConfigurationError(
            "Runtime configuration contains unknown settings",
            details={"setting": unknown[0]},
        )

    payload = base.model_dump()
    for name in RUNTIME_FIELDS:
        if name in document:
            payload[name] = document[name]
    for name in INFRASTRUCTURE_FIELDS:
        payload[name] = getattr(base, name)
    try:
        return ServiceSettings.model_validate(payload)
    except ValidationError as exc:
        location = ".".join(str(part) for part in exc.errors()[0]["loc"])
        raise ConfigurationError(
            f"Runtime configuration is invalid at {location or 'document'}",
            details={"setting": location or "runtime_config"},
            cause=exc,
        ) from exc


def load_runtime_settings(
    base: ServiceSettings, store: RuntimeConfigStore
) -> tuple[ServiceSettings, dict[str, Any]]:
    """Load the stored document, seeding it from the environment on first use."""
    document = store.load()
    if document is None:
        document = with_config_version(runtime_document(base))
        store.save(document)
        return base, document
    version = document.get(CONFIG_VERSION_FIELD)
    document = migrate_runtime_document(document)
    settings = runtime_settings_from_document(base, document)
    if document.get(CONFIG_VERSION_FIELD) != version:
        # Persist the upgrade only once the document is known to be valid, so a
        # failed start cannot rewrite stored configuration.
        store.save(document)
    return settings, document


__all__ = [
    "CONFIG_DOCUMENT_VERSION",
    "CONFIG_VERSION_FIELD",
    "INFRASTRUCTURE_FIELDS",
    "RUNTIME_FIELDS",
    "apply_stored_document",
    "load_runtime_settings",
    "merge_runtime_documents",
    "migrate_runtime_document",
    "runtime_document",
    "runtime_settings_from_document",
    "with_config_version",
]
