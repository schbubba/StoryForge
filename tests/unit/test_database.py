"""Owner-only permissions for the database directory, file and WAL sidecars.

The database holds runtime configuration and API-key hashes. A private main file
is not enough on a multi-user host: a permissive parent directory exposes the
file, and SQLite creates its WAL and SHM files with the process umask.
"""

from __future__ import annotations

import logging
import os
import re
import sqlite3
import stat
import subprocess
import tempfile
from pathlib import Path

import pytest

from inference.main import create_app
from inference.storage import database as database_module
from inference.storage.database import Database
from inference.storage.verification import IntegrationVerificationStore
from tests.mocks.providers import MockProvider
from tests.support import LoopbackTestClient as TestClient
from tests.support import make_settings

POSIX_ONLY = pytest.mark.skipif(
    os.name == "nt", reason="file modes are enforced by the OS on POSIX only"
)
WINDOWS_ONLY = pytest.mark.skipif(
    os.name != "nt", reason="Windows DACLs are enforced by the OS on Windows only"
)


def _mode(path: Path) -> int:
    return stat.S_IMODE(path.stat().st_mode)


def _wal_sidecars(database: Database) -> list[Path]:
    return [
        database.path.with_name(database.path.name + suffix)
        for suffix in database_module._WAL_SIDECARS
    ]


def _dacl_aces(path: Path) -> list[list[str]]:
    """Return each DACL ACE as its SDDL fields, without name resolution."""
    with tempfile.NamedTemporaryFile(suffix=".acl", delete=False) as handle:
        dump = Path(handle.name)
    try:
        subprocess.run(
            ["icacls", str(path), "/save", str(dump)],
            capture_output=True,
            check=True,
        )
        raw = dump.read_bytes()
        for encoding in ("utf-16", "utf-8"):
            try:
                text = raw.decode(encoding)
            except UnicodeError:
                continue
            if "D:" in text:
                break
        else:
            raise AssertionError(f"no DACL in icacls output for {path}")
    finally:
        dump.unlink(missing_ok=True)
    dacl = text.rsplit("D:", 1)[1].split("S:", 1)[0]
    return [ace.split(";") for ace in re.findall(r"\(([^()]*)\)", dacl)]


def _current_windows_sid() -> str:
    completed = subprocess.run(
        ["whoami", "/user", "/fo", "csv", "/nh"],
        capture_output=True,
        text=True,
        check=True,
    )
    return completed.stdout.strip().rsplit(",", 1)[-1].strip().strip('"')


def _is_current_sid(sddl_sid: str, current_sid: str) -> bool:
    if sddl_sid == current_sid:
        return True
    # SDDL abbreviates the built-in local administrator account (RID 500).
    return sddl_sid == "LA" and current_sid.endswith("-500")


@POSIX_ONLY
def test_initialize_creates_the_directory_owner_only(tmp_path: Path) -> None:
    database = Database(tmp_path / "created" / "inference.db")

    database.initialize()

    assert _mode(tmp_path / "created") == 0o700
    assert _mode(database.path) == 0o600


@POSIX_ONLY
def test_initialize_tightens_a_preexisting_directory(tmp_path: Path) -> None:
    parent = tmp_path / "state"
    parent.mkdir()
    parent.chmod(0o755)
    database = Database(parent / "inference.db")

    database.initialize()

    assert _mode(parent) == 0o700
    assert _mode(database.path) == 0o600


@POSIX_ONLY
def test_a_write_leaves_every_database_path_owner_only(tmp_path: Path) -> None:
    database = Database(tmp_path / "state" / "inference.db")
    database.initialize()
    previous = os.umask(0o022)
    try:
        with database.connect() as connection:
            connection.execute(
                "INSERT INTO api_keys (key_id, name, token_hash, scopes, created_at)"
                " VALUES ('key-1', 'test', 'hash', '[]', '2026-12-08T00:00:00Z')"
            )
            connection.commit()

            written = [sidecar for sidecar in _wal_sidecars(database) if sidecar.exists()]
            assert written
            assert _mode(database.path.parent) == 0o700
            assert _mode(database.path) == 0o600
            assert {_mode(sidecar) for sidecar in written} == {0o600}
    finally:
        os.umask(previous)


@POSIX_ONLY
def test_initialize_names_a_directory_it_cannot_restrict(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    parent = tmp_path / "state"
    parent.mkdir()

    def deny(path: Path, mode: int, *args: object, **kwargs: object) -> None:
        if path == parent:
            raise PermissionError(13, "Permission denied")

    monkeypatch.setattr(Path, "chmod", deny)
    database = Database(parent / "inference.db")

    with pytest.raises(RuntimeError, match="could not be restricted"):
        database.initialize()


def test_a_database_in_the_working_directory_is_reported(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    """The working directory is never chmodded, even when it holds only the database."""
    monkeypatch.setattr(database_module, "_POSIX", True)
    tightened: list[tuple[Path, int]] = []

    def record(path: Path, mode: int, *args: object, **kwargs: object) -> None:
        tightened.append((path, mode))

    monkeypatch.chdir(tmp_path)
    monkeypatch.setattr(Path, "chmod", record)
    database = Database("state.db")

    with caplog.at_level(logging.WARNING, logger="inference.storage.database"):
        database.initialize()

    assert (database.path, 0o600) in tightened
    assert all(mode != 0o700 for _, mode in tightened)
    assert len(caplog.records) == 1
    assert "working directory" in caplog.records[0].getMessage()


def test_startup_restricts_the_database_directory(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """The application lifespan is where the strict pass runs."""
    monkeypatch.setattr(database_module, "_POSIX", True)
    tightened: list[tuple[Path, int]] = []

    def record(path: Path, mode: int, *args: object, **kwargs: object) -> None:
        tightened.append((path, mode))

    monkeypatch.setattr(Path, "chmod", record)
    settings = make_settings(database_path=str(tmp_path / "state" / "inference.db"))

    with TestClient(create_app(settings, [MockProvider()], enable_database=True)):
        pass

    assert (tmp_path / "state", 0o700) in tightened
    assert (tmp_path / "state" / "inference.db", 0o600) in tightened


def test_every_database_path_is_restricted(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """The directory, the file and both WAL sidecars are tightened."""
    monkeypatch.setattr(database_module, "_POSIX", True)
    tightened: list[tuple[Path, int]] = []

    def record(path: Path, mode: int, *args: object, **kwargs: object) -> None:
        tightened.append((path, mode))

    monkeypatch.setattr(Path, "chmod", record)
    database = Database(tmp_path / "state" / "inference.db")

    database.initialize()
    tightened.clear()
    with database.connect():
        assert all(sidecar.exists() for sidecar in _wal_sidecars(database))

    assert (database.path.parent, 0o700) in tightened
    assert (database.path, 0o600) in tightened
    for sidecar in _wal_sidecars(database):
        assert (sidecar, 0o600) in tightened


@WINDOWS_ONLY
def test_windows_dacl_is_owner_only_for_the_database_and_sidecars(
    tmp_path: Path,
) -> None:
    database = Database(tmp_path / "state" / "inference.db")
    database.initialize()
    current_sid = _current_windows_sid()

    with database.connect() as connection:
        connection.execute("SELECT 1")
        paths = [
            database.path,
            *(sidecar for sidecar in _wal_sidecars(database) if sidecar.exists()),
        ]
        assert len(paths) >= 2
        for path in paths:
            aces = _dacl_aces(path)
            assert len(aces) == 1, (path, aces)
            ace_type, flags, _rights, _object, _inherit_object, sid = aces[0]
            assert ace_type == "A", (path, aces)
            assert "ID" not in flags, (path, aces)
            assert _is_current_sid(sid, current_sid), (path, aces, current_sid)


@WINDOWS_ONLY
def test_windows_dacl_is_reapplied_when_the_database_is_opened(tmp_path: Path) -> None:
    database = Database(tmp_path / "state" / "inference.db")
    database.initialize()
    subprocess.run(
        ["icacls", str(database.path), "/grant", "*S-1-1-0:(R)"],
        capture_output=True,
        check=True,
    )
    assert len(_dacl_aces(database.path)) > 1

    with database.connect() as connection:
        connection.execute("SELECT 1")

    aces = _dacl_aces(database.path)
    assert len(aces) == 1, aces
    ace_type, flags, _rights, _object, _inherit_object, sid = aces[0]
    assert ace_type == "A", aces
    assert "ID" not in flags, aces
    current_sid = _current_windows_sid()
    assert _is_current_sid(sid, current_sid), (aces, current_sid)


def test_initialize_upgrades_a_version_one_verification_table(tmp_path: Path) -> None:
    """An old pass has no credential flag, so it must not authorize a keyed move."""
    path = tmp_path / "state" / "inference.db"
    path.parent.mkdir()
    connection = sqlite3.connect(path)
    try:
        connection.executescript(
            """
            CREATE TABLE integration_verification (
                definition_id TEXT PRIMARY KEY,
                base_url TEXT NOT NULL,
                health_method TEXT NOT NULL,
                health_path TEXT NOT NULL,
                verified_at TEXT NOT NULL
            );
            """
        )
        connection.execute(
            "INSERT INTO integration_verification VALUES (?, ?, ?, ?, ?)",
            (
                "old",
                "http://127.0.0.1:1/v1",
                "GET",
                "models",
                "2026-01-01T00:00:00+00:00",
            ),
        )
        connection.execute("PRAGMA user_version = 1")
        connection.commit()
    finally:
        connection.close()

    database = Database(path)
    database.initialize()

    record = IntegrationVerificationStore(database).get("old")
    assert record is not None
    assert record.credential_sent is False
    with database.connect() as connection:
        assert (
            connection.execute("PRAGMA user_version").fetchone()[0]
            == database_module.SCHEMA_VERSION
        )


def test_a_shared_directory_is_reported_and_left_alone(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    """A directory holding other files is never chmodded; the file still is."""
    monkeypatch.setattr(database_module, "_POSIX", True)
    tightened: list[tuple[Path, int]] = []

    def record(path: Path, mode: int, *args: object, **kwargs: object) -> None:
        tightened.append((path, mode))

    parent = tmp_path / "shared"
    parent.mkdir()
    (parent / "other-service.conf").write_text("settings", encoding="utf-8")
    database = Database(parent / "inference.db")

    with caplog.at_level(logging.WARNING, logger="inference.storage.database"):
        monkeypatch.setattr(Path, "chmod", record)
        database.initialize()
        with database.connect() as connection:
            assert connection.execute("SELECT 1").fetchone()[0] == 1

    assert (parent, 0o700) not in tightened
    assert (database.path, 0o600) in tightened
    assert len(caplog.records) == 1
    assert str(parent) in caplog.records[0].getMessage()


def test_a_rollback_journal_counts_as_database_state(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    monkeypatch.setattr(database_module, "_POSIX", True)
    database = Database(tmp_path / "state" / "inference.db")
    database.initialize()
    database.path.with_name(database.path.name + "-journal").write_bytes(b"")

    with caplog.at_level(logging.WARNING, logger="inference.storage.database"):
        with database.connect() as connection:
            assert connection.execute("SELECT 1").fetchone()[0] == 1

    assert caplog.records == []


def test_a_body_failure_is_not_masked_by_a_permission_failure(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr(database_module, "_POSIX", True)
    database = Database(tmp_path / "state" / "inference.db")
    database.initialize()

    def deny(path: Path, mode: int, *args: object, **kwargs: object) -> None:
        if path == database.path:
            raise PermissionError(13, "Permission denied")

    monkeypatch.setattr(Path, "chmod", deny)
    opened: sqlite3.Connection | None = None

    with pytest.raises(ValueError, match="the real failure"):
        with database.connect() as connection:
            opened = connection
            raise ValueError("the real failure")

    assert opened is not None
    with pytest.raises(sqlite3.ProgrammingError):
        opened.execute("SELECT 1")
