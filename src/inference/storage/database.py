"""SQLite connection and schema management.

The service owns one small database file. It holds runtime configuration and
API-key hashes; it never stores story data, artifacts or inference output.
Connections are short-lived so requests do not share a mutable connection across
threads, and WAL keeps a reader from blocking a configuration write.

Because that file carries secrets, its directory is owner-only and so are the
file and the WAL and SHM files SQLite creates beside it, where the platform
enforces file modes.
"""

from __future__ import annotations

import logging
import os
import sqlite3
from collections.abc import Iterator
from contextlib import contextmanager
from pathlib import Path

from .permissions import set_windows_owner_only as _set_windows_owner_only

SCHEMA_VERSION = 3

_POSIX = os.name != "nt"

# SQLite creates the WAL and SHM beside the database with the process umask, and
# the WAL can hold the same configuration document and key hashes as the database.
# A rollback journal can appear while the journal mode changes.
_WAL_SIDECARS = ("-wal", "-shm")
_SIDECAR_SUFFIXES = (*_WAL_SIDECARS, "-journal")

logger = logging.getLogger(__name__)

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

-- One row per inference definition whose endpoint passed a connection test.
-- The row holds the endpoint and health route that were tested, so a later
-- change makes it stop matching instead of being trusted.
CREATE TABLE IF NOT EXISTS integration_verification (
    definition_id TEXT PRIMARY KEY,
    base_url TEXT NOT NULL,
    health_method TEXT NOT NULL,
    health_path TEXT NOT NULL,
    verified_at TEXT NOT NULL,
    credential_sent INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS diagnostic_occurrences (
    occurrence_id TEXT PRIMARY KEY,
    created_at TEXT NOT NULL,
    severity TEXT NOT NULL,
    category TEXT NOT NULL,
    source_boundary TEXT NOT NULL,
    operation TEXT NOT NULL,
    code TEXT NOT NULL,
    message TEXT NOT NULL,
    trace_id TEXT,
    request_id TEXT,
    parent_occurrence_id TEXT,
    run_id TEXT,
    step_id TEXT,
    attempt INTEGER,
    project_id TEXT,
    workflow_id TEXT,
    workflow_version TEXT,
    provider_id TEXT,
    model_id TEXT,
    integration_id TEXT,
    connection_id TEXT,
    retryable INTEGER,
    fingerprint TEXT NOT NULL,
    fingerprint_version TEXT NOT NULL,
    details_json TEXT,
    exception_type TEXT
);

CREATE INDEX IF NOT EXISTS diagnostic_occurrences_created_at
    ON diagnostic_occurrences (created_at);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_severity_created_at
    ON diagnostic_occurrences (severity, created_at);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_category_created_at
    ON diagnostic_occurrences (category, created_at);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_boundary_created_at
    ON diagnostic_occurrences (source_boundary, created_at);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_run_id
    ON diagnostic_occurrences (run_id);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_step_attempt
    ON diagnostic_occurrences (step_id, attempt);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_workflow_created_at
    ON diagnostic_occurrences (workflow_id, created_at);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_provider_id
    ON diagnostic_occurrences (provider_id);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_integration_id
    ON diagnostic_occurrences (integration_id);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_fingerprint_created_at
    ON diagnostic_occurrences (fingerprint_version, fingerprint, created_at);
CREATE INDEX IF NOT EXISTS diagnostic_occurrences_trace_created_at
    ON diagnostic_occurrences (trace_id, created_at);
"""


def _migrate_schema(connection: sqlite3.Connection, current: int) -> None:
    """Bring an older database to the current schema."""
    if current >= 2:
        return
    columns = {
        row[1]
        for row in connection.execute("PRAGMA table_info(integration_verification)")
    }
    if "credential_sent" not in columns:
        # A record written before this column existed did not track whether the
        # test used the credential, so it must not authorize a keyed move.
        connection.execute(
            "ALTER TABLE integration_verification "
            "ADD COLUMN credential_sent INTEGER NOT NULL DEFAULT 0"
        )


class Database:
    """A file-backed SQLite database with a versioned service schema."""

    def __init__(self, path: str | Path) -> None:
        self.path = Path(path)
        if not str(self.path).strip():
            raise ValueError("database path must not be empty")
        self._directory_restricted: bool | None = None
        self._reported: set[str] = set()

    def initialize(self) -> None:
        parent = self.path.parent
        parent.mkdir(parents=True, exist_ok=True)
        # Tighten the directory before the file exists: SQLite creates the
        # database, its WAL and its SHM with the process umask, so a private
        # directory keeps them unreachable until they are restricted below.
        self._restrict_permissions(strict=True)
        with self.connect() as connection:
            connection.executescript(_SCHEMA)
            current = connection.execute("PRAGMA user_version").fetchone()[0]
            if current > SCHEMA_VERSION:
                raise RuntimeError(
                    f"database schema version {current} is newer than this service "
                    f"supports ({SCHEMA_VERSION})"
                )
            if current < SCHEMA_VERSION:
                _migrate_schema(connection, current)
            connection.execute(f"PRAGMA user_version = {SCHEMA_VERSION}")
            connection.commit()
        self._restrict_permissions(strict=True)

    @contextmanager
    def connect(self) -> Iterator[sqlite3.Connection]:
        self._reserve_sidecars()
        connection = sqlite3.connect(self.path, timeout=5.0)
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA journal_mode = WAL")
        connection.execute("PRAGMA busy_timeout = 5000")
        connection.execute("PRAGMA foreign_keys = ON")
        # Best effort: a store an administrator left open to others must not turn
        # every request into a failure, and startup has already reported it.
        self._restrict_permissions()
        try:
            yield connection
        finally:
            try:
                # A connection that wrote has created or reused the WAL and SHM.
                self._restrict_permissions()
            finally:
                connection.close()

    def _restrict_permissions(self, *, strict: bool = False) -> None:
        """Keep configuration secrets and key hashes private to the owner."""
        self._restrict_directory(strict=strict)
        self._restrict(self.path, 0o600, strict=strict)
        for suffix in _SIDECAR_SUFFIXES:
            self._restrict(
                self.path.with_name(self.path.name + suffix), 0o600, strict=strict
            )

    def _reserve_sidecars(self) -> None:
        """Create the WAL sidecars owner-only before SQLite opens them.

        SQLite creates them with the process umask, which would leave the WAL
        readable until the connection ends. An empty WAL or SHM is the state after
        a checkpoint, and SQLite initialises it before writing. Windows applies
        the DACL immediately after creating each file.
        """
        for suffix in _WAL_SIDECARS:
            sidecar = self.path.with_name(self.path.name + suffix)
            try:
                descriptor = os.open(
                    sidecar, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600
                )
            except OSError:
                # The sidecar is already there, or the directory cannot take it;
                # SQLite reports the second case when it opens the database.
                continue
            os.close(descriptor)
            self._restrict(sidecar, 0o600, strict=False)

    def _restrict_directory(self, *, strict: bool) -> None:
        if not _POSIX:
            return

        directory = self.path.parent
        if self._directory_restricted is None:
            if directory.resolve() == Path.cwd().resolve():
                # Never chmod the working directory: it may hold a checkout or
                # other projects. The database itself is still tightened.
                self._directory_restricted = False
                self._warn_once(
                    directory,
                    "the database sits in the working directory, which is not "
                    "restricted; point INFERENCE_DATABASE_PATH at a dedicated directory "
                    "so the database directory can be kept owner-only",
                )
                return

            self._directory_restricted = self._directory_is_dedicated()
            if not self._directory_restricted:
                # The layout belongs to the operator, so a shared directory is
                # reported rather than refused; the files in it are still tightened.
                self._warn_once(
                    directory,
                    f"database directory '{directory}' holds files other than the "
                    "database, so it was left as it is; point INFERENCE_DATABASE_PATH at "
                    "a dedicated directory to keep it owner-only",
                )
                return

        if self._directory_restricted:
            self._restrict(directory, 0o700, strict=strict)

    def _directory_is_dedicated(self) -> bool:
        """Whether the directory holds nothing but this database and its sidecars."""
        names = {self.path.name}
        names.update(self.path.name + suffix for suffix in _SIDECAR_SUFFIXES)
        try:
            entries = {entry.name for entry in self.path.parent.iterdir()}
        except OSError:
            return False
        return entries <= names

    def _restrict(self, path: Path, mode: int, *, strict: bool) -> None:
        if not path.exists():
            return

        if not _POSIX:
            try:
                _set_windows_owner_only(path)
            except OSError as error:
                self._report(
                    path,
                    f"database state '{path}' could not be restricted to the "
                    f"current Windows user: {error}",
                    strict=strict,
                )
            return

        try:
            path.chmod(mode)
        except OSError as error:
            self._report(
                path,
                f"database state '{path}' could not be restricted to {mode:0o}: {error}",
                strict=strict,
            )

    def _report(self, path: Path, message: str, *, strict: bool) -> None:
        if strict:
            raise RuntimeError(message)
        self._warn_once(path, message)

    def _warn_once(self, path: Path, message: str) -> None:
        key = str(path)
        if key in self._reported:
            return
        self._reported.add(key)
        logger.warning(message, extra={"path": key})


__all__ = ["Database", "SCHEMA_VERSION"]
