"""Persisted runtime configuration.

One JSON document mirrors the validated runtime settings. Infrastructure values
that must come from the process environment (bind address, log level, database
path and authentication bootstrap) are deliberately excluded.
"""

from __future__ import annotations

import copy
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
        """Replace the stored document; provider credentials are never written."""
        document = remove_runtime_secrets(document)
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
        was. Provider credentials are stripped before the write.
        ``after_save`` runs inside the same transaction, so a related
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
                document = remove_runtime_secrets(document)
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

    def restore(self, document: dict | None) -> None:
        """Restore a previous document after a failed mandatory audit write."""
        if document is None:
            with self._database.connect() as connection:
                connection.execute("DELETE FROM runtime_config WHERE id = 1")
                connection.commit()
            return
        self.save(document)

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

    The value of a set secret is never returned. An update may send the
    placeholder back as a no-op, but it is never written to the stored document.
    """
    redacted = copy.deepcopy(document)
    redacted_fields: list[str] = []
    for section, key in SECRET_PATHS:
        values = redacted.get(section)
        if isinstance(values, dict) and values.get(key):
            values[key] = REDACTED_SECRET
            redacted_fields.append(f"{section}.{key}")
    return redacted, redacted_fields


def redact_runtime_view(
    document: dict, stored: dict | None
) -> tuple[dict, list[str]]:
    """Mask effective secrets and legacy stored fields in the admin view.

    A stored key is never an effective value. Its field is still shown as the
    placeholder and listed in ``redacted_fields`` so an operator knows to clean
    it, but the key itself never enters the returned document.
    """
    redacted, _ = redact_runtime_document(document)
    _, stored_fields = redact_runtime_document(stored or {})
    for path in stored_fields:
        section, key = path.split(".", 1)
        if not isinstance(redacted.get(section), dict):
            redacted[section] = {}
        redacted[section][key] = REDACTED_SECRET
    return redacted, stored_fields


def clean_runtime_secret_update(incoming: dict) -> tuple[dict, list[str]]:
    """Remove secret fields from an update and list any plaintext values.

    Provider credentials resolve from the managed vault or the process
    environment, not this document. A placeholder or null for a secret field is
    accepted as a no-op; any other value is rejected by the caller and never
    reaches the stored document.
    """
    cleaned = copy.deepcopy(incoming)
    rejected: list[str] = []
    for section, key in SECRET_PATHS:
        values = cleaned.get(section)
        if not isinstance(values, dict) or key not in values:
            continue
        value = values.pop(key)
        if value is not None and value != REDACTED_SECRET:
            rejected.append(f"{section}.{key}")
    return cleaned, rejected


def remove_runtime_secrets(document: dict) -> dict:
    """Return a copy without secret fields."""
    stripped = copy.deepcopy(document)
    for section, key in SECRET_PATHS:
        values = stripped.get(section)
        if isinstance(values, dict):
            values.pop(key, None)
    return stripped


__all__ = [
    "REDACTED_SECRET",
    "SECRET_PATHS",
    "derive_secret_paths",
    "RuntimeConfigStore",
    "clean_runtime_secret_update",
    "redact_runtime_document",
    "redact_runtime_view",
    "remove_runtime_secrets",
]
