"""SQLite connection and schema management.

The service owns one small database file. It holds runtime configuration and
API-key hashes; it never stores story data, artifacts or inference output.
Connections are short-lived so requests do not share a mutable connection across
threads, and WAL keeps a reader from blocking a configuration write.
"""

from __future__ import annotations

import os
import sqlite3
from collections.abc import Iterator
from contextlib import contextmanager
from pathlib import Path

SCHEMA_VERSION = 1

_SCHEMA = """
CREATE TABLE IF NOT EXISTS runtime_config (
    id INTEGER PRIMARY KEY CHECK (id = 1),
    document TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS api_keys (
    key_id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    token_hash TEXT NOT NULL,
    scopes TEXT NOT NULL,
    created_at TEXT NOT NULL,
    last_used_at TEXT,
    revoked_at TEXT
);

CREATE INDEX IF NOT EXISTS api_keys_created_at
    ON api_keys (created_at);
"""


class Database:
    """A file-backed SQLite database with a versioned service schema."""

    def __init__(self, path: str | Path) -> None:
        self.path = Path(path)
        if not str(self.path).strip():
            raise ValueError("database path must not be empty")

    def initialize(self) -> None:
        parent = self.path.parent
        created_parent = not parent.exists()
        parent.mkdir(parents=True, exist_ok=True)
        if created_parent and os.name != "nt":
            parent.chmod(0o700)
        with self.connect() as connection:
            connection.executescript(_SCHEMA)
            current = connection.execute("PRAGMA user_version").fetchone()[0]
            if current > SCHEMA_VERSION:
                raise RuntimeError(
                    f"database schema version {current} is newer than this service "
                    f"supports ({SCHEMA_VERSION})"
                )
            connection.execute(f"PRAGMA user_version = {SCHEMA_VERSION}")
            connection.commit()
        self._restrict_permissions()

    @contextmanager
    def connect(self) -> Iterator[sqlite3.Connection]:
        connection = sqlite3.connect(self.path, timeout=5.0)
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA journal_mode = WAL")
        connection.execute("PRAGMA busy_timeout = 5000")
        connection.execute("PRAGMA foreign_keys = ON")
        try:
            yield connection
        finally:
            connection.close()

    def _restrict_permissions(self) -> None:
        """Keep configuration secrets and key hashes private to the owner."""
        if os.name == "nt" or not self.path.exists():
            return
        self.path.chmod(0o600)


__all__ = ["Database", "SCHEMA_VERSION"]
