"""Persisted runtime configuration.

One JSON document mirrors the validated runtime settings. Infrastructure values
that must come from the process environment (bind address, log level, database
path and authentication bootstrap) are deliberately excluded.
"""

from __future__ import annotations

import json
import sqlite3
from collections.abc import Callable
from datetime import UTC, datetime
from typing import TypeVar

from ..configuration.settings import SECRET_PATHS, derive_secret_paths
from ..contracts.exceptions import ConfigurationError
from .database import Database

REDACTED_SECRET = "********"

_Result = TypeVar("_Result")


def _decode_document(row: sqlite3.Row | None) -> dict | None:
    """Read one stored document, refusing a row that is not a JSON object."""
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


def _encode_document(document: dict) -> str:
    return json.dumps(document, separators=(",", ":"), sort_keys=True)


class RuntimeConfigStore:
    """Loads and replaces the single runtime-configuration document."""

    def __init__(self, database: Database) -> None:
        self._database = database

    def load(self) -> dict | None:
        with self._database.connect() as connection:
            row = connection.execute(
                "SELECT document, updated_at FROM runtime_config WHERE id = 1"
            ).fetchone()
        return _decode_document(row)

    def save(self, document: dict) -> datetime:
        updated_at = datetime.now(UTC)
        with self._database.connect() as connection:
            connection.execute(
                """
                INSERT INTO runtime_config (id, document, updated_at)
                VALUES (1, ?, ?)
                ON CONFLICT (id) DO UPDATE SET
                    document = excluded.document,
                    updated_at = excluded.updated_at
                """,
                (_encode_document(document), updated_at.isoformat()),
            )
            connection.commit()
        return updated_at

    def update(
        self,
        change: Callable[[dict | None], tuple[dict, _Result]],
        *,
        after_save: Callable[[sqlite3.Connection, _Result], None] | None = None,
    ) -> tuple[datetime, _Result]:
        """Read, change and replace the document in one write transaction.

        ``BEGIN IMMEDIATE`` takes the write lock before the read. Two processes
        cannot both read the same document and overwrite each other: the second
        waits for the first to commit, then reads its result. The callback may
        raise; the transaction rolls back and the stored document stays as it
        was. ``after_save`` runs inside the same transaction, so a related
        delete cannot land between the write and the change it describes.
        """
        with self._database.connect() as connection:
            connection.execute("BEGIN IMMEDIATE")
            try:
                row = connection.execute(
                    "SELECT document FROM runtime_config WHERE id = 1"
                ).fetchone()
                stored = _decode_document(row)
                document, result = change(stored)
                updated_at = datetime.now(UTC)
                connection.execute(
                    """
                    INSERT INTO runtime_config (id, document, updated_at)
                    VALUES (1, ?, ?)
                    ON CONFLICT (id) DO UPDATE SET
                        document = excluded.document,
                        updated_at = excluded.updated_at
                    """,
                    (_encode_document(document), updated_at.isoformat()),
                )
                if after_save is not None:
                    after_save(connection, result)
                connection.commit()
            except BaseException:
                connection.rollback()
                raise
        return updated_at, result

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
    """Carry forward a stored secret when the update sends the placeholder.

    A placeholder that has no stored secret to restore (for example an
    environment-only key) is removed from the update instead of being written
    back as the literal placeholder or copied from the environment.
    """
    import copy

    restored = copy.deepcopy(incoming)
    for section, key in SECRET_PATHS:
        incoming_section = restored.get(section)
        if not isinstance(incoming_section, dict):
            continue
        if incoming_section.get(key) != REDACTED_SECRET:
            continue
        current_section = current.get(section)
        stored = (
            current_section.get(key) if isinstance(current_section, dict) else None
        )
        if stored:
            incoming_section[key] = stored
        else:
            incoming_section.pop(key, None)
    return restored


def prepare_runtime_secret_update(
    incoming: dict, stored: dict
) -> tuple[dict, set[tuple[str, str]]]:
    """Prepare an update's secrets and list the paths it may persist."""
    supplied = restore_redacted_secrets(incoming, stored)
    preserved: set[tuple[str, str]] = set()
    for section, key in SECRET_PATHS:
        stored_section = stored.get(section)
        if isinstance(stored_section, dict) and key in stored_section:
            preserved.add((section, key))
        incoming_section = incoming.get(section)
        if (
            isinstance(incoming_section, dict)
            and key in incoming_section
            and incoming_section[key] != REDACTED_SECRET
        ):
            preserved.add((section, key))
    return supplied, preserved


def remove_runtime_secrets(
    document: dict, *, except_paths: set[tuple[str, str]] | None = None
) -> dict:
    """Return a copy without secret fields, except the paths named."""
    import copy

    kept = except_paths or set()
    stripped = copy.deepcopy(document)
    for section, key in SECRET_PATHS:
        if (section, key) in kept:
            continue
        values = stripped.get(section)
        if isinstance(values, dict):
            values.pop(key, None)
    return stripped


__all__ = [
    "REDACTED_SECRET",
    "SECRET_PATHS",
    "derive_secret_paths",
    "RuntimeConfigStore",
    "prepare_runtime_secret_update",
    "redact_runtime_document",
    "remove_runtime_secrets",
    "restore_redacted_secrets",
]
