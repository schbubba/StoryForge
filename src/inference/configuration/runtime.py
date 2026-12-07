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
from ..storage.config import RuntimeConfigStore
from .settings import ServiceSettings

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


def runtime_document(settings: ServiceSettings) -> dict[str, Any]:
    """Return only the settings that belong in the database."""
    return settings.model_dump(mode="json", exclude=set(INFRASTRUCTURE_FIELDS))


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


def runtime_settings_from_document(
    base: ServiceSettings, document: dict[str, Any]
) -> ServiceSettings:
    """Validate a stored/request document over the environment's infrastructure."""
    unknown = sorted(set(document) - set(RUNTIME_FIELDS))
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
        document = runtime_document(base)
        store.save(document)
        return base, document
    return runtime_settings_from_document(base, document), document


__all__ = [
    "INFRASTRUCTURE_FIELDS",
    "RUNTIME_FIELDS",
    "load_runtime_settings",
    "merge_runtime_documents",
    "runtime_document",
    "runtime_settings_from_document",
]
