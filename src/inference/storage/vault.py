"""Runtime-owned encrypted secret vault.

Secrets live in a versioned, authenticated AES-256-GCM file beside the runtime
database, never in SQLite or project data. The master key is protected by the
current user's OS credential store when available; a headless host falls back to
an owner-only key file and logs one warning at startup. Vault writes are atomic
and serialized with a lock file, and every mutation increments a non-secret
revision used for restart detection.
"""

from __future__ import annotations

import hashlib
import json
import logging
import os
import re
import secrets
import stat
import threading
import time
from collections.abc import Callable, Iterator
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import UTC, datetime
from pathlib import Path
from typing import Literal, Protocol, runtime_checkable

from cryptography.exceptions import InvalidTag
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

from ..contracts.exceptions import ConfigurationError
from . import key_protection
from .key_protection import KEY_BYTES as _KEY_BYTES
from .key_protection import b64decode as _b64decode
from .key_protection import b64encode as _b64encode
from .permissions import restrict_owner_only

VAULT_FORMAT = "storyforge-secret-vault"
VAULT_VERSION = 1
KEY_FORMAT = "storyforge-vault-key"
KEY_VERSION = 1
TRANSFER_FORMAT = "storyforge-vault-transfer"
TRANSFER_VERSION = 1
TRANSFER_KDF = "pbkdf2_sha256"
TRANSFER_KDF_ITERATIONS = 210_000
TRANSFER_MIN_ITERATIONS = 100_000
TRANSFER_MAX_ITERATIONS = 2_000_000
MIN_PASSPHRASE_LENGTH = 12
PREVIOUS_KEY_FILENAME = "vault.key.previous"
_TRANSFER_SALT_BYTES = 16
_TRANSFER_MAX_FILE_BYTES = 16 * 1024 * 1024
_NONCE_BYTES = 12
_TAG_BYTES = 16
_MAX_KEY_FILE_BYTES = 64 * 1024
_MAX_VAULT_FILE_BYTES = 16 * 1024 * 1024
_MAX_SECRET_BYTES = ((_MAX_VAULT_FILE_BYTES - 4096) * 3) // 4
_MAX_ID_LENGTH = 128
_ID_PATTERN = re.compile(r"^[a-z0-9][a-z0-9-]*$")

logger = logging.getLogger(__name__)

KeyProtection = Literal["os", "file_fallback"]
CredentialSource = Literal["managed", "environment", "unset"]
SecretSource = Literal["managed", "unset"]

_fallback_warned: set[str] = set()
_previous_warned: set[str] = set()
_thread_locks: dict[str, threading.RLock] = {}
_thread_locks_guard = threading.Lock()


class SecretVaultError(ConfigurationError):
    """The vault or its key material is unavailable, corrupt or unreadable."""

    code = "secret_vault_error"
    public_message = "The secret vault could not be opened"


@dataclass(frozen=True, slots=True)
class SecretStatus:
    """Non-secret status of one stored credential."""

    api_key_set: bool
    api_key_source: SecretSource = "unset"
    revision: int = 0
    key_protection: KeyProtection | None = None
    restart_required: bool = False


@runtime_checkable
class SecretStore(Protocol):
    """The runtime secret-store contract, keyed by integration definition id."""

    @property
    def key_protection(self) -> KeyProtection | None: ...

    @property
    def revision(self) -> int: ...

    @property
    def startup_revision(self) -> int: ...

    @property
    def restart_required(self) -> bool: ...

    def stored_revision(self) -> int: ...

    def read(self, definition_id: str) -> str | None: ...

    def set(self, definition_id: str, value: str) -> int: ...

    def delete(self, definition_id: str) -> bool: ...

    def status(self, definition_id: str) -> SecretStatus: ...


def _warn_fallback(key_path: Path) -> None:
    key = str(key_path)
    if key in _fallback_warned:
        return
    _fallback_warned.add(key)
    logger.warning(
        "Secret vault key protection fallback active for %s; "
        "using an owner-only key file",
        key,
        extra={
            "setting": "secrets",
            "key_protection": "file_fallback",
            "path": key,
        },
    )


def _warn_previous_key(vault_path: Path) -> None:
    key = str(vault_path)
    if key in _previous_warned:
        return
    _previous_warned.add(key)
    logger.warning(
        "Secret vault is using the previous key for %s; "
        "rotate the key again after confirming access",
        key,
        extra={"setting": "secrets"},
    )


def _validate_passphrase(passphrase: str) -> str:
    if not isinstance(passphrase, str) or len(passphrase) < MIN_PASSPHRASE_LENGTH:
        raise SecretVaultError(
            "The vault passphrase must be at least "
            f"{MIN_PASSPHRASE_LENGTH} characters.",
            details={"setting": "secrets"},
        )
    return passphrase


def _transfer_aad(
    format_name: str,
    version: int,
    kdf: str,
    iterations: int,
    salt: str,
    revision: int,
    exported_at: str,
    entry_count: int,
) -> bytes:
    document = {
        "format": format_name,
        "version": version,
        "kdf": kdf,
        "iterations": iterations,
        "salt": salt,
        "revision": revision,
        "exported_at": exported_at,
        "entry_count": entry_count,
    }
    return json.dumps(document, separators=(",", ":"), sort_keys=True).encode("utf-8")


def _validate_entries(value: object, fail: Callable[[str], SecretVaultError]) -> dict[str, str]:
    if not isinstance(value, dict):
        raise fail("plaintext entries are malformed")
    clean: dict[str, str] = {}
    for name, secret in value.items():
        if (
            not isinstance(name, str)
            or len(name) > _MAX_ID_LENGTH
            or not _ID_PATTERN.fullmatch(name)
        ):
            raise fail("plaintext entry id is malformed")
        if not isinstance(secret, str) or not secret:
            raise fail("plaintext entry value is malformed")
        clean[name] = secret
    return clean


def _path_kind(
    path: Path, label: str, fail: Callable[[str], SecretVaultError]
) -> Literal["missing", "file", "directory", "other"]:
    """Classify a path without following symlinks, failing closed on errors."""
    try:
        info = os.lstat(path)
    except FileNotFoundError:
        return "missing"
    except OSError as exc:
        raise fail(f"the {label} could not be inspected") from exc
    if stat.S_ISLNK(info.st_mode):
        raise fail(f"the {label} must not be a symbolic link")
    if stat.S_ISREG(info.st_mode):
        return "file"
    if stat.S_ISDIR(info.st_mode):
        return "directory"
    return "other"


def _validate_id(definition_id: str) -> str:
    if (
        not isinstance(definition_id, str)
        or len(definition_id) > _MAX_ID_LENGTH
        or not _ID_PATTERN.fullmatch(definition_id)
    ):
        raise ValueError("definition id must be lower-case letters, digits and hyphens")
    return definition_id


def _validate_secret(value: str) -> str:
    if not isinstance(value, str):
        raise ValueError("secret value must be text")
    secret = value.strip()
    if not secret:
        raise ValueError("secret value must not be empty")
    return secret


def _aad(format_name: str, version: int, revision: int, updated_at: str) -> bytes:
    document = {
        "format": format_name,
        "version": version,
        "revision": revision,
        "updated_at": updated_at,
    }
    return json.dumps(document, separators=(",", ":"), sort_keys=True).encode("utf-8")


def _thread_lock_for(path: Path) -> threading.RLock:
    key = str(path)
    with _thread_locks_guard:
        lock = _thread_locks.get(key)
        if lock is None:
            lock = threading.RLock()
            _thread_locks[key] = lock
        return lock


class SecretVault:
    """Encrypted local secret store anchored to the runtime database directory."""

    def __init__(self, database_path: str | Path) -> None:
        if not str(database_path).strip():
            raise ValueError("database path must not be empty")
        resolved = Path(database_path).expanduser().resolve()
        self.database_path = resolved
        self.secrets_dir = resolved.parent / "secrets"
        self.vault_path = self.secrets_dir / "vault.json"
        self.key_path = self.secrets_dir / "vault.key"
        self.previous_key_path = self.secrets_dir / PREVIOUS_KEY_FILENAME
        self.lock_path = self.secrets_dir / "vault.lock"
        self._entries: dict[str, str] = {}
        self._revision = 0
        self._startup_revision = 0
        self._updated_at: str | None = None
        self._key: bytes | None = None
        self._key_protection: KeyProtection | None = None
        self._load_existing()

    def __repr__(self) -> str:
        return (
            f"SecretVault(path={str(self.vault_path)!r}, revision={self._revision}, "
            f"key_protection={self._key_protection!r})"
        )

    @property
    def key_protection(self) -> KeyProtection | None:
        return self._key_protection

    @property
    def revision(self) -> int:
        """The latest revision known to this store, including its own writes."""
        return self._revision

    @property
    def startup_revision(self) -> int:
        """The revision this store loaded when the runtime started."""
        return self._startup_revision

    @property
    def restart_required(self) -> bool:
        """True when the persisted revision differs from the startup snapshot."""
        return self.stored_revision() != self._startup_revision

    def read(self, definition_id: str) -> str | None:
        definition_id = _validate_id(definition_id)
        return self._entries.get(definition_id)

    def set(self, definition_id: str, value: str) -> int:
        definition_id = _validate_id(definition_id)
        secret = _validate_secret(value)
        # Preflight before taking the lock or creating a brand-new vault's key
        # and lock files, so a rejected first write leaves no secret material.
        if len(secret.encode("utf-8")) > _MAX_SECRET_BYTES:
            raise self._error("the vault file would exceed the size limit")
        with self._lock():
            entries, revision, key, protection = self._state_for_write(create=True)
            entries[definition_id] = secret
            new_revision = revision + 1
            self._write_state(entries, new_revision, key, protection)
            return new_revision

    def delete(self, definition_id: str) -> bool:
        definition_id = _validate_id(definition_id)
        kind = _path_kind(self.vault_path, "vault file", self._error)
        if kind == "missing":
            self._entries = {}
            self._revision = 0
            return False
        if kind != "file":
            raise self._error("the vault path is not a regular file")
        with self._lock():
            kind = _path_kind(self.vault_path, "vault file", self._error)
            if kind == "missing":
                self._entries = {}
                self._revision = 0
                return False
            if kind != "file":
                raise self._error("the vault path is not a regular file")
            entries, revision, key, protection, _updated_at = self._read_state_locked()
            if definition_id not in entries:
                self._entries = entries
                self._revision = revision
                self._key = key
                self._key_protection = protection
                return False
            del entries[definition_id]
            new_revision = revision + 1
            self._write_state(entries, new_revision, key, protection)
            return True

    def status(self, definition_id: str) -> SecretStatus:
        definition_id = _validate_id(definition_id)
        present = definition_id in self._entries
        return SecretStatus(
            api_key_set=present,
            api_key_source="managed" if present else "unset",
            revision=self._revision,
            key_protection=self._key_protection,
            restart_required=self.restart_required,
        )

    def stored_revision(self) -> int:
        """Read the persisted revision, for restart comparison."""
        kind = _path_kind(self.vault_path, "vault file", self._error)
        if kind == "missing":
            return 0
        if kind != "file":
            raise self._error("the vault path is not a regular file")
        with self._lock():
            kind = _path_kind(self.vault_path, "vault file", self._error)
            if kind == "missing":
                return 0
            if kind != "file":
                raise self._error("the vault path is not a regular file")
            _entries, revision, _key, _protection, _updated_at = self._read_state_locked()
            return revision

    def _error(self, message: str) -> SecretVaultError:
        return SecretVaultError(
            f"Secret vault '{self.vault_path}': {message}",
            details={"setting": "secrets", "path": str(self.vault_path)},
        )

    def _key_error(self, message: str) -> SecretVaultError:
        return SecretVaultError(
            f"Secret vault key '{self.key_path}': {message}",
            details={"setting": "secrets", "path": str(self.key_path)},
        )

    def _transfer_error(self, message: str) -> SecretVaultError:
        return SecretVaultError(
            f"Vault transfer: {message}",
            details={"setting": "secrets"},
        )

    def _restrict_existing(self, path: Path, mode: int, *, key_file: bool = False) -> None:
        fail = self._key_error if key_file else self._error
        label = "key file" if key_file else "vault file"
        kind = _path_kind(path, label, fail)
        if kind == "missing":
            return
        if kind != "file":
            raise fail(f"the {label} is not a regular file")
        try:
            restrict_owner_only(path, mode)
        except OSError as exc:
            raise fail(f"the {label} could not be restricted") from exc

    def _ensure_secrets_dir(self) -> None:
        kind = _path_kind(self.secrets_dir, "secrets directory", self._error)
        if kind not in ("missing", "directory"):
            raise self._error("the secrets path is not a directory")
        try:
            self.secrets_dir.mkdir(parents=True, exist_ok=True, mode=0o700)
            restrict_owner_only(self.secrets_dir, 0o700)
        except OSError as exc:
            raise self._error("the secrets directory could not be restricted") from exc

    @contextmanager
    def _lock(self) -> Iterator[None]:
        self._ensure_secrets_dir()
        lock_kind = _path_kind(self.lock_path, "vault lock", self._error)
        if lock_kind not in ("missing", "file"):
            raise self._error("the vault lock path is not a regular file")
        lock = _thread_lock_for(self.lock_path)
        with lock:
            try:
                flags = os.O_CREAT | os.O_RDWR
                if hasattr(os, "O_NOFOLLOW"):
                    flags |= os.O_NOFOLLOW
                descriptor = os.open(self.lock_path, flags, 0o600)
            except OSError as exc:
                raise self._error("the vault lock could not be opened") from exc
            try:
                restrict_owner_only(self.lock_path, 0o600)
                locked = False
                try:
                    if os.name == "nt":
                        self._lock_windows(descriptor)
                    else:
                        import fcntl  # noqa: PLC0415 - POSIX only

                        fcntl.flock(descriptor, fcntl.LOCK_EX)
                    locked = True
                    yield
                finally:
                    if locked:
                        if os.name == "nt":
                            self._unlock_windows(descriptor)
                        else:
                            import fcntl  # noqa: PLC0415 - POSIX only

                            fcntl.flock(descriptor, fcntl.LOCK_UN)
            finally:
                os.close(descriptor)

    def _lock_windows(self, descriptor: int) -> None:
        import msvcrt  # noqa: PLC0415 - Windows only

        if os.fstat(descriptor).st_size == 0:
            os.write(descriptor, b"\0")
        deadline = time.monotonic() + 10.0
        while True:
            os.lseek(descriptor, 0, os.SEEK_SET)
            try:
                msvcrt.locking(descriptor, msvcrt.LK_NBLCK, 1)
                return
            except OSError as exc:
                if time.monotonic() >= deadline:
                    raise self._error("the vault lock timed out") from exc
                time.sleep(0.01)

    def _unlock_windows(self, descriptor: int) -> None:
        import msvcrt  # noqa: PLC0415 - Windows only

        os.lseek(descriptor, 0, os.SEEK_SET)
        msvcrt.locking(descriptor, msvcrt.LK_UNLCK, 1)

    def _read_bytes(self, path: Path, *, limit: int, key_file: bool = False) -> bytes:
        fail = self._key_error if key_file else self._error
        label = "key file" if key_file else "vault file"
        kind = _path_kind(path, label, fail)
        if kind != "file":
            raise fail(f"the {label} is missing")
        try:
            if path.stat().st_size > limit:
                raise fail(f"the {label} is too large")
            return path.read_bytes()
        except SecretVaultError:
            raise
        except OSError as exc:
            raise fail(f"the {label} could not be read") from exc

    def _write_atomic(self, path: Path, data: bytes) -> None:
        self._ensure_secrets_dir()
        key_file = path in (self.key_path, self.previous_key_path)
        fail = self._key_error if key_file else self._error
        label = "key file" if key_file else "vault file"
        kind = _path_kind(path, label, fail)
        if kind not in ("missing", "file"):
            raise fail(f"the {label} is not a regular file")
        temporary = path.with_name(
            f".{path.name}.{secrets.token_hex(8)}.tmp"
        )
        try:
            descriptor = os.open(
                temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600
            )
            with os.fdopen(descriptor, "wb") as handle:
                handle.write(data)
                handle.flush()
                os.fsync(handle.fileno())
            restrict_owner_only(temporary, 0o600)
            os.replace(temporary, path)
            if os.name != "nt":
                try:
                    directory = os.open(self.secrets_dir, os.O_RDONLY)
                    try:
                        os.fsync(directory)
                    finally:
                        os.close(directory)
                except OSError:
                    pass
        except OSError as exc:
            try:
                temporary.unlink(missing_ok=True)
            except OSError:
                pass
            raise fail(f"the {label} could not be written atomically") from exc

    def export_protected(
        self, passphrase: str, destination: str | Path
    ) -> None:
        """Write the stored entries to a passphrase-protected transfer file."""
        phrase = _validate_passphrase(passphrase)
        target = Path(destination).expanduser()
        with self._lock():
            kind = _path_kind(self.vault_path, "vault file", self._error)
            if kind == "missing":
                entries = dict(self._entries)
                revision = self._revision
            elif kind == "file":
                entries, revision, _key, _protection, _updated = (
                    self._read_state_locked()
                )
            else:
                raise self._error("the vault path is not a regular file")
        exported_at = datetime.now(UTC).isoformat().replace("+00:00", "Z")
        salt = secrets.token_bytes(_TRANSFER_SALT_BYTES)
        nonce = secrets.token_bytes(_NONCE_BYTES)
        salt_text = _b64encode(salt)
        entry_count = len(entries)
        derived = hashlib.pbkdf2_hmac(
            "sha256",
            phrase.encode("utf-8"),
            salt,
            TRANSFER_KDF_ITERATIONS,
            dklen=_KEY_BYTES,
        )
        plaintext = json.dumps(
            {"entries": entries}, separators=(",", ":"), sort_keys=True
        ).encode("utf-8")
        aad = _transfer_aad(
            TRANSFER_FORMAT,
            TRANSFER_VERSION,
            TRANSFER_KDF,
            TRANSFER_KDF_ITERATIONS,
            salt_text,
            revision,
            exported_at,
            entry_count,
        )
        try:
            encrypted = AESGCM(derived).encrypt(nonce, plaintext, aad)
        except ValueError as exc:
            raise self._transfer_error("the entries could not be encrypted") from exc
        document = {
            "format": TRANSFER_FORMAT,
            "version": TRANSFER_VERSION,
            "kdf": TRANSFER_KDF,
            "iterations": TRANSFER_KDF_ITERATIONS,
            "salt": salt_text,
            "revision": revision,
            "exported_at": exported_at,
            "entry_count": entry_count,
            "nonce": _b64encode(nonce),
            "ciphertext": _b64encode(encrypted[:-_TAG_BYTES]),
            "tag": _b64encode(encrypted[-_TAG_BYTES:]),
        }
        data = (
            json.dumps(document, separators=(",", ":"), sort_keys=True) + "\n"
        ).encode("utf-8")
        self._write_transfer_file(target, data)

    def _write_transfer_file(self, destination: Path, data: bytes) -> None:
        kind = _path_kind(destination, "vault transfer file", self._transfer_error)
        if kind in ("directory", "other"):
            raise self._transfer_error("the destination is not a regular file")
        try:
            destination.parent.mkdir(parents=True, exist_ok=True)
        except OSError as exc:
            raise self._transfer_error(
                "the destination folder could not be created"
            ) from exc
        temporary = destination.with_name(
            f".{destination.name}.{secrets.token_hex(8)}.tmp"
        )
        try:
            descriptor = os.open(
                temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600
            )
            with os.fdopen(descriptor, "wb") as handle:
                handle.write(data)
                handle.flush()
                os.fsync(handle.fileno())
            restrict_owner_only(temporary, 0o600)
            os.replace(temporary, destination)
            restrict_owner_only(destination, 0o600)
        except OSError as exc:
            try:
                temporary.unlink(missing_ok=True)
            except OSError:
                pass
            raise self._transfer_error("the file could not be written atomically") from exc

    def _read_transfer(self, passphrase: str, source: Path) -> dict[str, str]:
        kind = _path_kind(source, "vault transfer file", self._transfer_error)
        if kind == "missing":
            raise self._transfer_error("the file was not found")
        if kind != "file":
            raise self._transfer_error("the path is not a regular file")
        try:
            if source.stat().st_size > _TRANSFER_MAX_FILE_BYTES:
                raise self._transfer_error("the file is too large")
            raw = source.read_bytes()
        except SecretVaultError:
            raise
        except OSError as exc:
            raise self._transfer_error("the file could not be read") from exc
        try:
            document = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise self._transfer_error("the file is not valid JSON") from exc
        if not isinstance(document, dict):
            raise self._transfer_error("the file must be a JSON object")
        if document.get("format") != TRANSFER_FORMAT:
            raise self._transfer_error("the file has an unknown format marker")
        if document.get("version") != TRANSFER_VERSION:
            raise self._transfer_error("the file has an unsupported format version")
        if document.get("kdf") != TRANSFER_KDF:
            raise self._transfer_error("the file uses an unsupported key derivation")
        iterations = document.get("iterations")
        if (
            isinstance(iterations, bool)
            or not isinstance(iterations, int)
            or not TRANSFER_MIN_ITERATIONS <= iterations <= TRANSFER_MAX_ITERATIONS
        ):
            raise self._transfer_error("the file has invalid KDF parameters")
        salt_text = document.get("salt")
        if not isinstance(salt_text, str):
            raise self._transfer_error("the file has malformed KDF salt")
        try:
            salt = _b64decode(salt_text, what="salt")
        except ValueError as exc:
            raise self._transfer_error("the file has malformed KDF salt") from exc
        if len(salt) < _TRANSFER_SALT_BYTES:
            raise self._transfer_error("the file has an invalid KDF salt length")
        revision = document.get("revision")
        if isinstance(revision, bool) or not isinstance(revision, int) or revision < 0:
            raise self._transfer_error("the file has an invalid revision")
        exported_at = document.get("exported_at")
        if not isinstance(exported_at, str) or not exported_at:
            raise self._transfer_error("the file has no export timestamp")
        entry_count = document.get("entry_count")
        if (
            isinstance(entry_count, bool)
            or not isinstance(entry_count, int)
            or entry_count < 0
        ):
            raise self._transfer_error("the file has an invalid entry count")
        try:
            nonce = _b64decode(document.get("nonce"), what="nonce")
            ciphertext = _b64decode(document.get("ciphertext"), what="ciphertext")
            tag = _b64decode(document.get("tag"), what="tag")
        except ValueError as exc:
            raise self._transfer_error(
                "the file has malformed encrypted fields"
            ) from exc
        if len(nonce) != _NONCE_BYTES or len(tag) != _TAG_BYTES or not ciphertext:
            raise self._transfer_error("the file has invalid encrypted field lengths")
        derived = hashlib.pbkdf2_hmac(
            "sha256", passphrase.encode("utf-8"), salt, iterations, dklen=_KEY_BYTES
        )
        aad = _transfer_aad(
            TRANSFER_FORMAT,
            TRANSFER_VERSION,
            TRANSFER_KDF,
            iterations,
            salt_text,
            revision,
            exported_at,
            entry_count,
        )
        try:
            plaintext = AESGCM(derived).decrypt(nonce, ciphertext + tag, aad)
            payload = json.loads(plaintext.decode("utf-8"))
        except (InvalidTag, UnicodeDecodeError, json.JSONDecodeError, ValueError) as exc:
            raise self._transfer_error(
                "the passphrase is wrong or the file is corrupt"
            ) from exc
        if not isinstance(payload, dict) or set(payload) != {"entries"}:
            raise self._transfer_error("the decrypted payload is malformed")
        entries = _validate_entries(payload.get("entries"), self._transfer_error)
        if len(entries) != entry_count:
            raise self._transfer_error("the entry count does not match the payload")
        return entries

    def import_protected(
        self,
        passphrase: str,
        source: str | Path,
        *,
        replace: bool = False,
    ) -> int:
        """Import a passphrase-protected transfer file into this vault."""
        phrase = _validate_passphrase(passphrase)
        entries = self._read_transfer(phrase, Path(source).expanduser())
        with self._lock():
            kind = _path_kind(self.vault_path, "vault file", self._error)
            if kind == "file":
                existing_entries, existing_revision, key, protection, _updated = (
                    self._read_state_locked()
                )
                if existing_entries and not replace:
                    raise self._error(
                        "the vault already contains secrets; "
                        "pass replace=True to overwrite"
                    )
                revision = existing_revision + 1
            elif kind == "missing":
                key, protection = self._load_or_create_key(create=True)
                revision = 1
            else:
                raise self._error("the vault path is not a regular file")
            self._write_state(entries, revision, key, protection)
            return revision

    def rotate_key(self) -> int:
        """Re-encrypt every entry under a fresh master key."""
        with self._lock():
            kind = _path_kind(self.vault_path, "vault file", self._error)
            if kind == "missing":
                raise self._error("the vault file is missing; nothing to rotate")
            if kind != "file":
                raise self._error("the vault path is not a regular file")
            entries, revision, active_key, protection, _updated = (
                self._read_state_locked()
            )
            key_kind = _path_kind(self.key_path, "key file", self._key_error)
            key_file_bytes: bytes | None = None
            key_file_protection: str | None = None
            if key_kind == "file":
                try:
                    key_file_bytes = self.key_path.read_bytes()
                    document = json.loads(key_file_bytes.decode("utf-8"))
                except (OSError, UnicodeDecodeError, json.JSONDecodeError) as exc:
                    raise self._key_error("the key file could not be read") from exc
                if isinstance(document, dict):
                    key_file_protection = document.get("protection")
            elif key_kind != "missing":
                raise self._key_error("the key path is not a regular file")
            if key_kind == "file":
                if key_file_protection == "file_fallback":
                    self._write_key_file(
                        "file_fallback", active_key, self.previous_key_path
                    )
                elif key_file_protection == "dpapi":
                    if os.name != "nt":
                        raise self._key_error(
                            "DPAPI key material is not readable on this host"
                        )
                    try:
                        wrapped = key_protection.dpapi_protect(active_key)
                    except OSError as exc:
                        raise self._key_error(
                            "the previous wrapped key could not be written"
                        ) from exc
                    self._write_key_file("dpapi", wrapped, self.previous_key_path)
                else:
                    raise self._key_error(
                        "the key file has an unknown protection type"
                    )
            else:
                self._write_key_file(
                    "file_fallback", active_key, self.previous_key_path
                )
            new_key = secrets.token_bytes(_KEY_BYTES)
            try:
                if key_kind == "file":
                    if key_file_protection == "file_fallback":
                        self._write_key_file("file_fallback", new_key)
                    elif key_file_protection == "dpapi":
                        wrapped = key_protection.dpapi_protect(new_key)
                        self._write_key_file("dpapi", wrapped)
                    else:
                        raise self._key_error(
                            "the key file has an unknown protection type"
                        )
                else:
                    backend = key_protection.available_backend()
                    if backend not in ("keychain", "secret_service"):
                        raise self._key_error("the key file is missing")
                    if not key_protection.os_key_set(
                        backend, self.vault_path, new_key
                    ):
                        raise self._key_error(
                            "the rotated key could not be stored in the OS "
                            "credential store"
                        )
                self._write_state(entries, revision + 1, new_key, protection)
            except Exception:
                if key_file_bytes is not None:
                    try:
                        self._write_atomic(self.key_path, key_file_bytes)
                    except SecretVaultError:
                        pass
                else:
                    backend = key_protection.available_backend()
                    if backend in ("keychain", "secret_service"):
                        key_protection.os_key_set(
                            backend, self.vault_path, active_key
                        )
                raise
            return revision + 1

    def discard_previous_key(self) -> bool:
        """Remove the previous-key recovery file after a verified rotation."""
        kind = _path_kind(
            self.previous_key_path, "previous key file", self._key_error
        )
        if kind == "missing":
            return False
        if kind != "file":
            raise self._key_error("the previous key path is not a regular file")
        try:
            self.previous_key_path.unlink()
        except OSError as exc:
            raise self._key_error("the previous key could not be removed") from exc
        return True

    def _load_existing(self) -> None:
        dir_kind = _path_kind(self.secrets_dir, "secrets directory", self._error)
        if dir_kind not in ("missing", "directory"):
            raise self._error("the secrets path is not a directory")
        vault_kind = _path_kind(self.vault_path, "vault file", self._error)
        if vault_kind not in ("missing", "file"):
            raise self._error("the vault path is not a regular file")
        key_kind = _path_kind(self.key_path, "key file", self._key_error)
        if key_kind not in ("missing", "file"):
            raise self._key_error("the key path is not a regular file")
        lock_kind = _path_kind(self.lock_path, "vault lock", self._error)
        if lock_kind not in ("missing", "file"):
            raise self._error("the vault lock path is not a regular file")
        previous_kind = _path_kind(
            self.previous_key_path, "previous key file", self._key_error
        )
        if previous_kind not in ("missing", "file"):
            raise self._key_error("the previous key path is not a regular file")
        if dir_kind == "directory":
            try:
                restrict_owner_only(self.secrets_dir, 0o700)
            except OSError as exc:
                raise self._error(
                    "the secrets directory could not be restricted"
                ) from exc
        if vault_kind == "missing":
            if key_kind == "file":
                # Orphan key material is still validated and restricted so a
                # corrupt key fails at startup and a new vault reuses it safely.
                _material, protection = self._read_key_file()
                self._key_protection = protection
            if lock_kind == "file":
                self._restrict_existing(self.lock_path, 0o600)
            return
        with self._lock():
            self._restrict_existing(self.vault_path, 0o600)
            if key_kind == "file":
                self._restrict_existing(self.key_path, 0o600, key_file=True)
            entries, revision, key, protection, updated_at = self._read_state_locked()
            self._entries = entries
            self._revision = revision
            self._startup_revision = revision
            self._key = key
            self._key_protection = protection
            self._updated_at = updated_at

    def _state_for_write(
        self, *, create: bool
    ) -> tuple[dict[str, str], int, bytes, KeyProtection]:
        kind = _path_kind(self.vault_path, "vault file", self._error)
        if kind == "file":
            entries, revision, key, protection, _updated_at = self._read_state_locked()
            return entries, revision, key, protection
        if kind != "missing":
            raise self._error("the vault path is not a regular file")
        key, protection = self._load_or_create_key(create=create)
        return {}, 0, key, protection

    def _decrypt_entries(
        self,
        nonce: bytes,
        ciphertext: bytes,
        tag: bytes,
        key: bytes,
        revision: int,
        updated_at: str,
    ) -> dict[str, str]:
        try:
            plaintext = AESGCM(key).decrypt(
                nonce,
                ciphertext + tag,
                _aad(VAULT_FORMAT, VAULT_VERSION, revision, updated_at),
            )
            payload = json.loads(plaintext.decode("utf-8"))
        except (InvalidTag, UnicodeDecodeError, json.JSONDecodeError, ValueError) as exc:
            raise self._error(
                "data is corrupt or the key is wrong; the vault cannot be opened"
            ) from exc
        if not isinstance(payload, dict) or set(payload) != {"entries"}:
            raise self._error("plaintext payload is malformed")
        return _validate_entries(payload.get("entries"), self._error)

    def _read_previous_key(self) -> tuple[bytes, KeyProtection] | None:
        kind = _path_kind(
            self.previous_key_path, "previous key file", self._key_error
        )
        if kind != "file":
            return None
        try:
            return self._read_key_file(self.previous_key_path)
        except SecretVaultError:
            return None

    def _read_state_locked(self) -> tuple[dict[str, str], int, bytes, KeyProtection, str]:
        self._restrict_existing(self.vault_path, 0o600)
        raw = self._read_bytes(self.vault_path, limit=_MAX_VAULT_FILE_BYTES)
        try:
            document = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise self._error("data is not valid JSON") from exc
        if not isinstance(document, dict):
            raise self._error("data must be a JSON object")
        if document.get("format") != VAULT_FORMAT:
            raise self._error("data has an unknown format marker")
        if document.get("version") != VAULT_VERSION:
            raise self._error("data has an unsupported format version")
        revision = document.get("revision")
        if isinstance(revision, bool) or not isinstance(revision, int) or revision < 1:
            raise self._error("data has an invalid revision")
        updated_at = document.get("updated_at")
        if not isinstance(updated_at, str) or not updated_at:
            raise self._error("data has no update timestamp")
        try:
            nonce = _b64decode(document.get("nonce"), what="nonce")
            ciphertext = _b64decode(document.get("ciphertext"), what="ciphertext")
            tag = _b64decode(document.get("tag"), what="tag")
        except ValueError as exc:
            raise self._error("data has malformed encrypted fields") from exc
        if len(nonce) != _NONCE_BYTES or len(tag) != _TAG_BYTES or not ciphertext:
            raise self._error("data has invalid encrypted field lengths")

        key, protection = self._load_or_create_key(create=False)
        try:
            clean = self._decrypt_entries(
                nonce, ciphertext, tag, key, revision, updated_at
            )
        except SecretVaultError as primary:
            previous = self._read_previous_key()
            if previous is None or previous[0] == key:
                raise primary from None
            previous_key, previous_protection = previous
            try:
                clean = self._decrypt_entries(
                    nonce, ciphertext, tag, previous_key, revision, updated_at
                )
            except SecretVaultError as exc:
                raise self._error(
                    "data is corrupt or the key is wrong; the vault cannot be opened"
                ) from exc
            _warn_previous_key(self.vault_path)
            return clean, revision, previous_key, previous_protection, updated_at
        return clean, revision, key, protection, updated_at

    def _write_state(
        self,
        entries: dict[str, str],
        revision: int,
        key: bytes,
        protection: KeyProtection,
    ) -> None:
        updated_at = datetime.now(UTC).isoformat().replace("+00:00", "Z")
        nonce = secrets.token_bytes(_NONCE_BYTES)
        plaintext = json.dumps(
            {"entries": entries}, separators=(",", ":"), sort_keys=True
        ).encode("utf-8")
        encrypted = AESGCM(key).encrypt(
            nonce,
            plaintext,
            _aad(VAULT_FORMAT, VAULT_VERSION, revision, updated_at),
        )
        ciphertext = encrypted[:-_TAG_BYTES]
        tag = encrypted[-_TAG_BYTES:]
        document = {
            "format": VAULT_FORMAT,
            "version": VAULT_VERSION,
            "revision": revision,
            "updated_at": updated_at,
            "nonce": _b64encode(nonce),
            "ciphertext": _b64encode(ciphertext),
            "tag": _b64encode(tag),
        }
        data = (
            json.dumps(document, separators=(",", ":"), sort_keys=True) + "\n"
        ).encode("utf-8")
        if len(data) > _MAX_VAULT_FILE_BYTES:
            raise self._error("the vault file would exceed the size limit")
        self._write_atomic(self.vault_path, data)
        self._entries = entries
        self._revision = revision
        self._updated_at = updated_at
        self._key = key
        self._key_protection = protection

    def _load_or_create_key(self, *, create: bool) -> tuple[bytes, KeyProtection]:
        kind = _path_kind(self.key_path, "key file", self._key_error)
        if kind == "file":
            return self._read_key_file()
        if kind != "missing":
            raise self._key_error("the key path is not a regular file")
        backend = key_protection.available_backend()
        if backend == "dpapi":
            if not create:
                raise self._key_error("the key file is missing")
            key = secrets.token_bytes(_KEY_BYTES)
            try:
                wrapped = key_protection.dpapi_protect(key)
                self._write_key_file("dpapi", wrapped)
                return key, "os"
            except (OSError, SecretVaultError):
                return self._create_fallback_key(key)
        if backend in ("keychain", "secret_service"):
            found = key_protection.os_key_get(backend, self.vault_path)
            if found is not None:
                return found, "os"
            if not create:
                raise self._key_error("the key is missing from the OS credential store")
            key = secrets.token_bytes(_KEY_BYTES)
            if key_protection.os_key_set(backend, self.vault_path, key):
                return key, "os"
            return self._create_fallback_key(key)
        if not create:
            raise self._key_error("the key file is missing")
        return self._create_fallback_key()

    def _create_fallback_key(
        self, key: bytes | None = None
    ) -> tuple[bytes, KeyProtection]:
        material = key if key is not None else secrets.token_bytes(_KEY_BYTES)
        self._write_key_file("file_fallback", material)
        _warn_fallback(self.key_path)
        return material, "file_fallback"

    def _read_key_file(self, path: Path | None = None) -> tuple[bytes, KeyProtection]:
        key_path = path or self.key_path
        self._restrict_existing(key_path, 0o600, key_file=True)
        raw = self._read_bytes(key_path, limit=_MAX_KEY_FILE_BYTES, key_file=True)
        try:
            document = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise self._key_error("the key file is not valid JSON") from exc
        if not isinstance(document, dict):
            raise self._key_error("the key file must be a JSON object")
        if document.get("format") != KEY_FORMAT:
            raise self._key_error("the key file has an unknown format marker")
        if document.get("version") != KEY_VERSION:
            raise self._key_error("the key file has an unsupported format version")
        protection = document.get("protection")
        try:
            material = _b64decode(document.get("key"), what="key")
        except ValueError as exc:
            raise self._key_error("the key file has malformed key material") from exc
        if protection == "file_fallback":
            if len(material) != _KEY_BYTES:
                raise self._key_error("the fallback key has an invalid length")
            _warn_fallback(key_path)
            return material, "file_fallback"
        if protection == "dpapi":
            if os.name != "nt":
                raise self._key_error("DPAPI key material is not readable on this host")
            try:
                key = key_protection.dpapi_unprotect(material)
            except OSError as exc:
                raise self._key_error("the wrapped key could not be opened") from exc
            if len(key) != _KEY_BYTES:
                raise self._key_error("the wrapped key has an invalid length")
            return key, "os"
        raise self._key_error("the key file has an unknown protection type")

    def _write_key_file(
        self, protection: str, material: bytes, path: Path | None = None
    ) -> None:
        document = {
            "format": KEY_FORMAT,
            "version": KEY_VERSION,
            "protection": protection,
            "key": _b64encode(material),
        }
        data = (
            json.dumps(document, separators=(",", ":"), sort_keys=True) + "\n"
        ).encode("utf-8")
        self._write_atomic(path or self.key_path, data)


def open_secret_vault(database_path: str | Path | None) -> SecretVault | None:
    """Open the runtime vault for a database path, or None when it is disabled."""
    if database_path is None or not str(database_path).strip():
        return None
    return SecretVault(database_path)


__all__ = [
    "CredentialSource",
    "KEY_FORMAT",
    "KEY_VERSION",
    "KeyProtection",
    "MIN_PASSPHRASE_LENGTH",
    "PREVIOUS_KEY_FILENAME",
    "SecretSource",
    "TRANSFER_FORMAT",
    "TRANSFER_KDF",
    "TRANSFER_KDF_ITERATIONS",
    "TRANSFER_VERSION",
    "SecretStatus",
    "SecretStore",
    "SecretVault",
    "SecretVaultError",
    "VAULT_FORMAT",
    "VAULT_VERSION",
    "open_secret_vault",
]
