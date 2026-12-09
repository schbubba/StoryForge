"""Persisted runtime configuration.

One JSON document mirrors the validated runtime settings. Infrastructure values
that must come from the process environment (bind address, log level, database
path and authentication bootstrap) are deliberately excluded.
"""

from __future__ import annotations

import json
from datetime import UTC, datetime

from ..contracts.exceptions import ConfigurationError
from .database import Database

REDACTED_SECRET = "********"
SECRET_PATHS: tuple[tuple[str, str], ...] = (
    ("airllm", "hf_token"),
    ("colibri", "api_key"),
    ("openai", "api_key"),
)


class RuntimeConfigStore:
    """Loads and replaces the single runtime-configuration document."""

    def __init__(self, database: Database) -> None:
        self._database = database

    def load(self) -> dict | None:
        with self._database.connect() as connection:
            row = connection.execute(
                "SELECT document, updated_at FROM runtime_config WHERE id = 1"
            ).fetchone()
        if row is None:
            return None
        try:
            document = json.loads(row["document"])
        except json.JSONDecodeError as exc:
            raise ConfigurationError(
                "Stored runtime configuration is not valid JSON",
                details={"setting": "runtime_config.document"},
                cause=exc,
            ) from exc
        if not isinstance(document, dict):
            raise ConfigurationError(
                "Stored runtime configuration must be a JSON object",
                details={"setting": "runtime_config.document"},
            )
        return document

    def save(self, document: dict) -> datetime:
        updated_at = datetime.now(UTC)
        payload = json.dumps(document, separators=(",", ":"), sort_keys=True)
        with self._database.connect() as connection:
            connection.execute(
                """
                INSERT INTO runtime_config (id, document, updated_at)
                VALUES (1, ?, ?)
                ON CONFLICT (id) DO UPDATE SET
                    document = excluded.document,
                    updated_at = excluded.updated_at
                """,
                (payload, updated_at.isoformat()),
            )
            connection.commit()
        return updated_at

    def updated_at(self) -> datetime | None:
        with self._database.connect() as connection:
            row = connection.execute(
                "SELECT updated_at FROM runtime_config WHERE id = 1"
            ).fetchone()
        if row is None:
            return None
        return datetime.fromisoformat(row["updated_at"])


def redact_runtime_document(document: dict) -> tuple[dict, list[str]]:
    """Replace set secrets with a stable placeholder.

    The placeholder round-trips: a later update may send it back unchanged to
    keep the stored secret without ever revealing it.
    """
    import copy

    redacted = copy.deepcopy(document)
    redacted_fields: list[str] = []
    for section, key in SECRET_PATHS:
        values = redacted.get(section)
        if isinstance(values, dict) and values.get(key):
            values[key] = REDACTED_SECRET
            redacted_fields.append(f"{section}.{key}")
    return redacted, redacted_fields


def restore_redacted_secrets(incoming: dict, current: dict) -> dict:
    """Carry forward a stored secret when the update sends the placeholder."""
    import copy

    restored = copy.deepcopy(incoming)
    for section, key in SECRET_PATHS:
        incoming_section = restored.get(section)
        current_section = current.get(section)
        if not isinstance(incoming_section, dict) or not isinstance(current_section, dict):
            continue
        if incoming_section.get(key) == REDACTED_SECRET:
            incoming_section[key] = current_section.get(key)
    return restored


__all__ = [
    "REDACTED_SECRET",
    "SECRET_PATHS",
    "RuntimeConfigStore",
    "redact_runtime_document",
    "restore_redacted_secrets",
]
