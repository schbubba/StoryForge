"""Runtime-configuration persistence and environment bootstrap.

The environment supplies bootstrap values and credentials only. On an empty
database the runtime defaults are written once; the environment does not seed
them. Afterwards the stored document wins, while infrastructure-only values
(bind address, logging, database path and authentication bootstrap) always come
from the process environment. Provider credentials resolve from the managed
vault and then the process environment; they are never written to the stored
document.
"""

from __future__ import annotations

from types import UnionType
from typing import Any, Union, get_args, get_origin

from pydantic import BaseModel, ValidationError

from ..contracts.exceptions import ConfigurationError
from ..monitoring.diagnostics import build_occurrence
from ..monitoring.logging import get_logger
from ..storage.config import RuntimeConfigStore, remove_runtime_secrets
from .settings import INFRASTRUCTURE_FIELDS, ServiceSettings

logger = get_logger(__name__)

#: Values that must be supplied by the process that starts the service. They are
#: excluded from the persisted document and from the admin API. The canonical
#: set lives in ``settings.py``, next to the model that owns the fields.

RUNTIME_FIELDS: tuple[str, ...] = tuple(
    name for name in ServiceSettings.model_fields if name not in INFRASTRUCTURE_FIELDS
)

#: Version of the persisted runtime document. Version 2 is the first to record
#: the operator's own ``auto_load_models`` choice: version 1 documents were
#: written while that setting defaulted to ``True``, so their stored value says
#: nothing about intent and must not be trusted after the default changed.
#: Version 3 drops the stored ``airllm`` section, whose provider no longer
#: exists; an old document would otherwise fail validation at startup. Version 4
#: stops storing seeded provider identity values, so the integration definition
#: supplies them unless the operator chose a value. Version 5 does the same for
#: the five tuning values that moved into the definition's ``config`` section.
#: Version 6 removes stored provider credentials: keys come from the managed
#: vault or the environment instead, and are never written to SQLite. Version 7
#: drops unrecognised top-level object sections, such as a provider section for
#: a removed integration, so an old document would otherwise fail validation at
#: startup.
CONFIG_DOCUMENT_VERSION = 7
CONFIG_VERSION_FIELD = "config_version"


def runtime_document(settings: ServiceSettings) -> dict[str, Any]:
    """Return the effective runtime settings for views and validation.

    The values include active provider credentials from the process settings so
    admin views can mask them. This is not the stored form: every write goes
    through :class:`RuntimeConfigStore`, which strips credential fields, and
    migration removes a stored key on read.
    """
    return settings.model_dump(mode="json", exclude=set(INFRASTRUCTURE_FIELDS))


def with_config_version(document: dict[str, Any]) -> dict[str, Any]:
    """The stored form: the values plus the version they were chosen under."""
    return {**document, CONFIG_VERSION_FIELD: CONFIG_DOCUMENT_VERSION}


#: Identity values that version 4 and earlier wrote from settings defaults.
#: Removing one that still holds the old default is safe: the definition now
#: supplies the same value, or the operator's environment supplies theirs. A
#: value another operator chose deliberately is different, so it stays. Remove
#: this table together with the legacy settings groups it describes.
_LEGACY_IDENTITY_DEFAULTS: dict[str, dict[str, object]] = {
    "openai": {
        "base_url": "https://api.openai.com/v1",
        "display_name": "OpenAI",
        "locality": "cloud",
    },
}


#: Tuning values that version 4 and earlier persisted from settings defaults.
#: Dropping one that still holds the old default is safe: the definition now
#: supplies the same value. A custom one stays. Remove this table with the
#: legacy settings groups.
_LEGACY_TUNING_DEFAULTS: dict[str, dict[str, object]] = {
    "openai": {
        "max_tokens_field": "max_completion_tokens",
        "json_schema_supported": True,
        "degraded_on_503": False,
        "per_model_capabilities": False,
        "excluded_model_patterns": [
            "*embedding*",
            "*moderation*",
            "*whisper*",
            "*transcribe*",
            "*tts*",
            "*dall-e*",
            "*gpt-image*",
            "*realtime*",
            "*computer-use*",
            "*sora*",
            "*diarize*",
            "*codex*",
            "*deep-research*",
            "*-pro",
            "gpt-*instruct*",
            "davinci*",
            "babbage*",
        ],
    },
}


def _warn_migration(
    message: str,
    *,
    setting: str,
    document_version: Any,
    occurrence_store: Any = None,
) -> None:
    logger.warning(
        "%s",
        message,
        extra={
            "setting": setting,
            "document_version": document_version,
            "diagnostic_code": "configuration.migration-warning",
            "category": "configuration",
            "source_boundary": "inference.service",
        },
    )
    recorder = getattr(occurrence_store, "record", None)
    if callable(recorder):
        recorder(
            build_occurrence(
                severity="warning",
                code="configuration.migration-warning",
                operation="configuration.migrate",
                message=message,
                source_boundary="inference.service",
                details={
                    "setting": setting,
                    "document_version": (
                        document_version
                        if isinstance(document_version, int)
                        else None
                    ),
                },
            )
        )


def migrate_runtime_document(
    document: dict[str, Any], *, occurrence_store: Any = None
) -> dict[str, Any]:
    """Re-derive values whose stored form predates a safer default.

    A legacy document is not rejected: the affected setting is read as if it had
    never been stored, so the current field default decides it.
    :func:`load_runtime_settings` persists the upgraded document.
    """
    version = document.get(CONFIG_VERSION_FIELD)
    if not isinstance(version, int):
        version = 1
    if version >= CONFIG_DOCUMENT_VERSION:
        without_secrets = remove_runtime_secrets(document)
        if without_secrets != document:
            _warn_migration(
                "Removed stored provider credentials; use the managed vault or environment",
                setting="provider_keys",
                document_version=version,
                occurrence_store=occurrence_store,
            )
        return without_secrets
    migrated = dict(document)
    # Version 2 is the step that stopped trusting a stored auto_load_models value.
    if version < 2 and migrated.pop("auto_load_models", None):
        _warn_migration(
            "Ignoring a pre-versioned auto_load_models value; on-demand model loading is opt-in",
            setting="auto_load_models",
            document_version=version,
            occurrence_store=occurrence_store,
        )
    # Version 3 removes the AirLLM provider; its stored section is not a setting
    # any more, and leaving it would make the document invalid.
    if version < 3 and migrated.pop("airllm", None) is not None:
        logger.info(
            "Removed the stored AirLLM section; the AirLLM integration is gone",
            extra={"setting": "airllm", "document_version": version},
        )
    # Version 4 gives identity defaults back to the integration definition. Drop
    # a stored value only when it is the seeded default; a custom one stays.
    if version < 4:
        for section, legacy in _LEGACY_IDENTITY_DEFAULTS.items():
            values = migrated.get(section)
            if not isinstance(values, dict):
                continue
            kept = dict(values)
            for name, seeded in legacy.items():
                if name in kept and kept[name] == seeded:
                    kept.pop(name)
            if len(kept) != len(values):
                if kept:
                    migrated[section] = kept
                else:
                    # Every stored key was a seeded identity value, so the
                    # section has nothing left to say.
                    migrated.pop(section)
                logger.info(
                    "Returned a seeded provider identity value to its definition",
                    extra={"setting": section, "document_version": version},
                )
    # Version 5 gives the adapter tuning back to the definition. The same rule
    # applies: only a stored value that equals the old seeded default goes.
    if version < 5:
        for section, legacy in _LEGACY_TUNING_DEFAULTS.items():
            values = migrated.get(section)
            if not isinstance(values, dict):
                continue
            kept = dict(values)
            for name, seeded in legacy.items():
                if name in kept and kept[name] == seeded:
                    kept.pop(name)
            if len(kept) != len(values):
                if kept:
                    migrated[section] = kept
                else:
                    # Every stored key was seeded tuning, so the section has
                    # nothing left to say.
                    migrated.pop(section)
                logger.info(
                    "Returned a seeded tuning value to its definition",
                    extra={"setting": section, "document_version": version},
                )
    # Version 7 drops unrecognised top-level object sections, such as a retired
    # provider section that no longer maps to a settings group. Only a top-level
    # object section is dropped; an unknown scalar still reaches validation and
    # fails.
    if version < 7:
        known = set(RUNTIME_FIELDS) | {CONFIG_VERSION_FIELD}
        retired = sorted(
            key
            for key, value in migrated.items()
            if key not in known and isinstance(value, dict)
        )
        for key in retired:
            migrated.pop(key)
            logger.info(
                "Removed an unrecognised top-level section",
                extra={"setting": key, "document_version": version},
            )
    # Version 6 removes stored provider credentials. A key that sat on disk is
    # treated as exposed; the managed vault and the environment are the
    # credential sources now.
    without_secrets = remove_runtime_secrets(migrated)
    if without_secrets != migrated:
        logger.info(
            "Removed stored provider credentials; use the managed vault or environment",
            extra={"setting": "provider_keys", "document_version": version},
        )
        migrated = without_secrets
    migrated[CONFIG_VERSION_FIELD] = CONFIG_DOCUMENT_VERSION
    return migrated


def merge_runtime_documents(
    base: dict[str, Any],
    overlay: dict[str, Any],
    model: type[BaseModel] = ServiceSettings,
) -> dict[str, Any]:
    """Overlay supplied values per field: what is not sent stays as stored.

    Only a declared section merges one field at a time, so sending one provider
    setting cannot reset its siblings. Anything else - a list, or the free-form
    price book map - is replaced whole, which is how an entry is removed.
    ``None`` clears an optional setting.
    """
    merged = dict(base)
    for key, value in overlay.items():
        field = model.model_fields.get(key)
        nested = _nested_model(field.annotation) if field is not None else None
        current = merged.get(key)
        if nested is not None and isinstance(current, dict) and isinstance(value, dict):
            merged[key] = merge_runtime_documents(current, value, nested)
        else:
            merged[key] = value
    return merged


def _nested_model(annotation: Any) -> type[BaseModel] | None:
    """The model a field holds, unwrapping ``X | None`` but not containers.

    A ``dict[str, Entry]`` holds free-form keys, so its value type is not a
    section whose keys can be checked.
    """
    if isinstance(annotation, type) and issubclass(annotation, BaseModel):
        return annotation
    if get_origin(annotation) in (Union, UnionType):
        for argument in get_args(annotation):
            nested = _nested_model(argument)
            if nested is not None:
                return nested
    return None


def _value_model(annotation: Any) -> type[BaseModel] | None:
    """The model a mapping holds for each of its free-form keys."""
    arguments = get_args(annotation)
    if get_origin(annotation) is dict and len(arguments) == 2:
        return _nested_model(arguments[1])
    return None


def unknown_runtime_setting(
    document: dict[str, Any], model: type[BaseModel] = ServiceSettings
) -> str | None:
    """Name the first key the model does not define, descending into sections.

    The settings models ignore unknown environment variables, so a typo inside a
    provider section would otherwise parse to an empty value and read as saved.
    """
    fields = model.model_fields
    for key, value in document.items():
        if key not in fields:
            return key
        annotation = fields[key].annotation
        nested = _nested_model(annotation)
        if nested is not None and isinstance(value, dict):
            found = unknown_runtime_setting(value, nested)
            if found is not None:
                return f"{key}.{found}"
        mapped = _value_model(annotation)
        if mapped is not None and isinstance(value, dict):
            for name, item in value.items():
                if not isinstance(item, dict):
                    continue
                found = unknown_runtime_setting(item, mapped)
                if found is not None:
                    # The map keys are data (model ids); only the entry is checked.
                    return f"{key}[{name}].{found}"
    return None


def updated_runtime_document(
    stored: dict[str, Any] | None,
    settings: ServiceSettings,
    supplied: dict[str, Any],
) -> dict[str, Any]:
    """Apply supplied values to the stored document and return it complete.

    The result is what a restart will read: stored values win, a key nobody has
    ever stored comes from the environment (or the field default). Persisting it
    whole is what makes GET and startup agree afterwards.
    """
    # Merge over the effective values, not the raw document: a section the stored
    # document never held keeps its environment value instead of dropping to a
    # default the moment one of its fields is set.
    current = runtime_settings_from_document(
        settings, persisted_runtime_document(stored, settings)
    )
    candidate = merge_runtime_documents(runtime_document(current), supplied)
    return runtime_document(runtime_settings_from_document(settings, candidate))


def persisted_runtime_document(
    stored: dict[str, Any] | None, settings: ServiceSettings
) -> dict[str, Any]:
    """Return the values an admin reads and edits from the stored document.

    This is the document as saved, with provider credentials removed for every
    version: a key that is absent stays absent, so the startup fallback (the
    field default) applies to it rather than being frozen into an API response.
    A legacy document is migrated first, exactly as startup reads it, and the
    version marker is not an API value.
    """
    if stored is None:
        return remove_runtime_secrets(runtime_document(settings))
    migrated = migrate_runtime_document(stored)
    return {
        key: value for key, value in migrated.items() if key != CONFIG_VERSION_FIELD
    }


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
    nested = unknown_runtime_setting(
        {name: document[name] for name in RUNTIME_FIELDS if name in document}
    )
    if nested is not None:
        raise ConfigurationError(
            "Runtime configuration contains unknown settings",
            details={"setting": nested},
        )

    payload = base.model_dump()
    for name in RUNTIME_FIELDS:
        if name not in document:
            continue
        value = document[name]
        field = ServiceSettings.model_fields.get(name)
        nested = _nested_model(field.annotation) if field is not None else None
        if nested is not None and isinstance(payload.get(name), dict) and isinstance(value, dict):
            # A stored key that was deliberately cleared stays null and wins;
            # a secret key that was never stored stays absent and falls back to
            # the environment credential in ``base``.
            payload[name] = merge_runtime_documents(payload[name], value, nested)
        else:
            payload[name] = value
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
    base: ServiceSettings,
    store: RuntimeConfigStore,
    *,
    occurrence_store: Any = None,
) -> tuple[ServiceSettings, dict[str, Any]]:
    """Load the stored document, seeding it from the environment on first use."""
    document = store.load()
    if document is None:
        # The environment supplies credentials, not stored runtime values;
        # keep secrets out of the seeded document and validate the document
        # before the first save, so a failed start writes nothing.
        document = with_config_version(remove_runtime_secrets(runtime_document(base)))
        settings = runtime_settings_from_document(base, document)
        store.save(document)
        return settings, document
    original = document
    document = migrate_runtime_document(document, occurrence_store=occurrence_store)
    try:
        settings = runtime_settings_from_document(base, document)
    except ConfigurationError:
        if document != original:
            _warn_migration(
                (
                    "Migrated runtime configuration failed validation and was not saved; "
                    "any stored provider key remains on disk until the document is fixed"
                ),
                setting="runtime_config",
                document_version=original.get(CONFIG_VERSION_FIELD),
                occurrence_store=occurrence_store,
            )
        raise
    if document != original:
        # Persist the upgrade or sanitized document only once it is known to be
        # valid, so a failed start cannot rewrite stored configuration.
        store.save(document)
    return settings, document


__all__ = [
    "CONFIG_DOCUMENT_VERSION",
    "CONFIG_VERSION_FIELD",
    "INFRASTRUCTURE_FIELDS",
    "RUNTIME_FIELDS",
    "load_runtime_settings",
    "migrate_runtime_document",
    "merge_runtime_documents",
    "persisted_runtime_document",
    "runtime_document",
    "runtime_settings_from_document",
    "unknown_runtime_setting",
    "updated_runtime_document",
    "with_config_version",
]
