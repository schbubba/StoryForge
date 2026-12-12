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

import ctypes
import logging
import os
import sqlite3
from collections.abc import Iterator
from contextlib import contextmanager
from ctypes import wintypes
from functools import lru_cache
from pathlib import Path
from typing import Any

SCHEMA_VERSION = 2

_POSIX = os.name != "nt"

# SQLite creates the WAL and SHM beside the database with the process umask, and
# the WAL can hold the same configuration document and key hashes as the database.
# A rollback journal can appear while the journal mode changes.
_WAL_SIDECARS = ("-wal", "-shm")
_SIDECAR_SUFFIXES = (*_WAL_SIDECARS, "-journal")

logger = logging.getLogger(__name__)

# Windows security constants for an owner-only DACL. The DACL replaces inherited
# access, so the database and its sidecars stay readable only by this account.
_TOKEN_QUERY = 0x0008
_TOKEN_USER = 1
_SE_FILE_OBJECT = 1
_ACL_REVISION = 2
_FILE_ALL_ACCESS = 0x1F01FF
_DACL_SECURITY_INFORMATION = 0x00000004
_PROTECTED_DACL_SECURITY_INFORMATION = 0x80000000

_WINDOWS_API: tuple[Any, Any] | None = None


class _SidAndAttributes(ctypes.Structure):
    _fields_ = [("Sid", ctypes.c_void_p), ("Attributes", wintypes.DWORD)]


class _TokenUser(ctypes.Structure):
    _fields_ = [("User", _SidAndAttributes)]


def _windows_api() -> tuple[Any, Any]:
    """Return advapi32 and kernel32 with typed signatures for DACL calls."""
    global _WINDOWS_API
    if _WINDOWS_API is not None:
        return _WINDOWS_API

    advapi32 = ctypes.WinDLL("advapi32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    advapi32.OpenProcessToken.argtypes = [
        wintypes.HANDLE,
        wintypes.DWORD,
        ctypes.POINTER(wintypes.HANDLE),
    ]
    advapi32.OpenProcessToken.restype = wintypes.BOOL
    advapi32.GetTokenInformation.argtypes = [
        wintypes.HANDLE,
        ctypes.c_int,
        ctypes.c_void_p,
        wintypes.DWORD,
        ctypes.POINTER(wintypes.DWORD),
    ]
    advapi32.GetTokenInformation.restype = wintypes.BOOL
    advapi32.GetLengthSid.argtypes = [ctypes.c_void_p]
    advapi32.GetLengthSid.restype = wintypes.DWORD
    advapi32.InitializeAcl.argtypes = [
        ctypes.c_void_p,
        wintypes.DWORD,
        wintypes.DWORD,
    ]
    advapi32.InitializeAcl.restype = wintypes.BOOL
    advapi32.AddAccessAllowedAce.argtypes = [
        ctypes.c_void_p,
        wintypes.DWORD,
        wintypes.DWORD,
        ctypes.c_void_p,
    ]
    advapi32.AddAccessAllowedAce.restype = wintypes.BOOL
    advapi32.SetNamedSecurityInfoW.argtypes = [
        wintypes.LPWSTR,
        ctypes.c_int,
        wintypes.DWORD,
        ctypes.c_void_p,
        ctypes.c_void_p,
        ctypes.c_void_p,
        ctypes.c_void_p,
    ]
    advapi32.SetNamedSecurityInfoW.restype = wintypes.DWORD
    kernel32.GetCurrentProcess.restype = wintypes.HANDLE
    kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel32.CloseHandle.restype = wintypes.BOOL
    _WINDOWS_API = (advapi32, kernel32)
    return _WINDOWS_API


@lru_cache(maxsize=1)
def _windows_current_sid() -> bytes:
    """Return this process user's SID as bytes."""
    advapi32, kernel32 = _windows_api()
    token = wintypes.HANDLE()
    if not advapi32.OpenProcessToken(
        kernel32.GetCurrentProcess(), _TOKEN_QUERY, ctypes.byref(token)
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        size = wintypes.DWORD()
        advapi32.GetTokenInformation(
            token, _TOKEN_USER, None, 0, ctypes.byref(size)
        )
        if not size.value:
            raise ctypes.WinError(ctypes.get_last_error())
        buffer = ctypes.create_string_buffer(size.value)
        if not advapi32.GetTokenInformation(
            token, _TOKEN_USER, buffer, size, ctypes.byref(size)
        ):
            raise ctypes.WinError(ctypes.get_last_error())
        user = ctypes.cast(buffer, ctypes.POINTER(_TokenUser)).contents
        length = advapi32.GetLengthSid(user.User.Sid)
        if not length:
            raise ctypes.WinError(ctypes.get_last_error())
        return ctypes.string_at(user.User.Sid, length)
    finally:
        kernel32.CloseHandle(token)


def _set_windows_owner_only(path: Path) -> None:
    """Replace a file's DACL with one full-control ACE for this user."""
    advapi32, _ = _windows_api()
    sid = ctypes.create_string_buffer(_windows_current_sid())
    acl = ctypes.create_string_buffer(1024)
    if not advapi32.InitializeAcl(
        ctypes.cast(acl, ctypes.c_void_p), len(acl), _ACL_REVISION
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    if not advapi32.AddAccessAllowedAce(
        ctypes.cast(acl, ctypes.c_void_p),
        _ACL_REVISION,
        _FILE_ALL_ACCESS,
        ctypes.cast(sid, ctypes.c_void_p),
    ):
        raise ctypes.WinError(ctypes.get_last_error())
    result = advapi32.SetNamedSecurityInfoW(
        str(path.resolve()),
        _SE_FILE_OBJECT,
        _DACL_SECURITY_INFORMATION | _PROTECTED_DACL_SECURITY_INFORMATION,
        None,
        None,
        ctypes.cast(acl, ctypes.c_void_p),
        None,
    )
    if result:
        raise ctypes.WinError(result)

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
