"""Master-key loading, rotation and recovery file handling for the vault."""

from __future__ import annotations

import json
import logging
import os
import secrets
from pathlib import Path
from typing import TYPE_CHECKING

from . import key_protection
from .key_protection import KEY_BYTES as _KEY_BYTES
from .key_protection import b64decode as _b64decode
from .key_protection import b64encode as _b64encode
from .vault_common import (
    KeyProtection,
    SecretVaultError,
    _path_kind,
)

if TYPE_CHECKING:
    from .vault import SecretVault

KEY_FORMAT = "storyforge-vault-key"
KEY_VERSION = 1
PREVIOUS_KEY_FILENAME = "vault.key.previous"
_MAX_KEY_FILE_BYTES = 64 * 1024


def warn_fallback(
    key_path: Path, warned: set[str], logger: logging.Logger
) -> None:
    key = str(key_path)
    if key in warned:
        return
    warned.add(key)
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


def warn_previous_key(
    vault_path: Path, warned: set[str], logger: logging.Logger
) -> None:
    key = str(vault_path)
    if key in warned:
        return
    warned.add(key)
    logger.warning(
        "Secret vault is using the previous key for %s; "
        "rotate the key again after confirming access",
        key,
        extra={"setting": "secrets"},
    )


def load_or_create_key(
    vault: SecretVault, *, create: bool
) -> tuple[bytes, KeyProtection]:
    kind = _path_kind(vault.key_path, "key file", vault._key_error)
    if kind == "file":
        return read_key_file(vault)
    if kind != "missing":
        raise vault._key_error("the key path is not a regular file")
    backend = key_protection.available_backend()
    if backend == "dpapi":
        if not create:
            raise vault._key_error("the key file is missing")
        key = secrets.token_bytes(_KEY_BYTES)
        try:
            wrapped = key_protection.dpapi_protect(key)
            write_key_file(vault, "dpapi", wrapped)
            return key, "os"
        except (OSError, SecretVaultError):
            return create_fallback_key(vault, key)
    if backend in ("keychain", "secret_service"):
        found = key_protection.os_key_get(backend, vault.vault_path)
        if found is not None:
            return found, "os"
        if not create:
            raise vault._key_error("the key is missing from the OS credential store")
        key = secrets.token_bytes(_KEY_BYTES)
        if key_protection.os_key_set(backend, vault.vault_path, key):
            return key, "os"
        return create_fallback_key(vault, key)
    if not create:
        raise vault._key_error("the key file is missing")
    return create_fallback_key(vault)


def create_fallback_key(
    vault: SecretVault, key: bytes | None = None
) -> tuple[bytes, KeyProtection]:
    material = key if key is not None else secrets.token_bytes(_KEY_BYTES)
    write_key_file(vault, "file_fallback", material)
    vault._warn_fallback(vault.key_path)
    return material, "file_fallback"


def read_key_file(
    vault: SecretVault, path: Path | None = None
) -> tuple[bytes, KeyProtection]:
    key_path = path or vault.key_path
    vault._restrict_existing(key_path, 0o600, key_file=True)
    raw = vault._read_bytes(key_path, limit=_MAX_KEY_FILE_BYTES, key_file=True)
    try:
        document = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise vault._key_error("the key file is not valid JSON") from exc
    if not isinstance(document, dict):
        raise vault._key_error("the key file must be a JSON object")
    if document.get("format") != KEY_FORMAT:
        raise vault._key_error("the key file has an unknown format marker")
    if document.get("version") != KEY_VERSION:
        raise vault._key_error("the key file has an unsupported format version")
    protection = document.get("protection")
    try:
        material = _b64decode(document.get("key"), what="key")
    except ValueError as exc:
        raise vault._key_error("the key file has malformed key material") from exc
    if protection == "file_fallback":
        if len(material) != _KEY_BYTES:
            raise vault._key_error("the fallback key has an invalid length")
        vault._warn_fallback(key_path)
        return material, "file_fallback"
    if protection == "dpapi":
        if os.name != "nt":
            raise vault._key_error("DPAPI key material is not readable on this host")
        try:
            key = key_protection.dpapi_unprotect(material)
        except OSError as exc:
            raise vault._key_error("the wrapped key could not be opened") from exc
        if len(key) != _KEY_BYTES:
            raise vault._key_error("the wrapped key has an invalid length")
        return key, "os"
    raise vault._key_error("the key file has an unknown protection type")


def write_key_file(
    vault: SecretVault,
    protection: str,
    material: bytes,
    path: Path | None = None,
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
    vault._write_atomic(path or vault.key_path, data)


def read_previous_key(vault: SecretVault) -> tuple[bytes, KeyProtection] | None:
    kind = _path_kind(
        vault.previous_key_path, "previous key file", vault._key_error
    )
    if kind != "file":
        return None
    try:
        return read_key_file(vault, vault.previous_key_path)
    except SecretVaultError:
        return None


def rotate_key(vault: SecretVault) -> int:
    """Re-encrypt every entry under a fresh master key."""
    with vault._lock():
        kind = _path_kind(vault.vault_path, "vault file", vault._error)
        if kind == "missing":
            raise vault._error("the vault file is missing; nothing to rotate")
        if kind != "file":
            raise vault._error("the vault path is not a regular file")
        entries, revision, active_key, protection, _updated = (
            vault._read_state_locked()
        )
        key_kind = _path_kind(vault.key_path, "key file", vault._key_error)
        key_file_bytes: bytes | None = None
        key_file_protection: str | None = None
        if key_kind == "file":
            try:
                key_file_bytes = vault.key_path.read_bytes()
                document = json.loads(key_file_bytes.decode("utf-8"))
            except (OSError, UnicodeDecodeError, json.JSONDecodeError) as exc:
                raise vault._key_error("the key file could not be read") from exc
            if isinstance(document, dict):
                key_file_protection = document.get("protection")
        elif key_kind != "missing":
            raise vault._key_error("the key path is not a regular file")
        if key_kind == "file":
            if key_file_protection == "file_fallback":
                vault._write_key_file(
                    "file_fallback", active_key, vault.previous_key_path
                )
            elif key_file_protection == "dpapi":
                if os.name != "nt":
                    raise vault._key_error(
                        "DPAPI key material is not readable on this host"
                    )
                try:
                    wrapped = key_protection.dpapi_protect(active_key)
                except OSError as exc:
                    raise vault._key_error(
                        "the previous wrapped key could not be written"
                    ) from exc
                vault._write_key_file("dpapi", wrapped, vault.previous_key_path)
            else:
                raise vault._key_error(
                    "the key file has an unknown protection type"
                )
        else:
            vault._write_key_file(
                "file_fallback", active_key, vault.previous_key_path
            )
        new_key = secrets.token_bytes(_KEY_BYTES)
        try:
            if key_kind == "file":
                if key_file_protection == "file_fallback":
                    vault._write_key_file("file_fallback", new_key)
                elif key_file_protection == "dpapi":
                    wrapped = key_protection.dpapi_protect(new_key)
                    vault._write_key_file("dpapi", wrapped)
                else:
                    raise vault._key_error(
                        "the key file has an unknown protection type"
                    )
            else:
                backend = key_protection.available_backend()
                if backend not in ("keychain", "secret_service"):
                    raise vault._key_error("the key file is missing")
                if not key_protection.os_key_set(
                    backend, vault.vault_path, new_key
                ):
                    raise vault._key_error(
                        "the rotated key could not be stored in the OS "
                        "credential store"
                    )
            vault._write_state(entries, revision + 1, new_key, protection)
        except Exception:
            if key_file_bytes is not None:
                try:
                    vault._write_atomic(vault.key_path, key_file_bytes)
                except SecretVaultError:
                    pass
            else:
                backend = key_protection.available_backend()
                if backend in ("keychain", "secret_service"):
                    key_protection.os_key_set(
                        backend, vault.vault_path, active_key
                    )
            raise
        return revision + 1


def discard_previous_key(vault: SecretVault) -> bool:
    """Remove the previous-key recovery file after a verified rotation."""
    kind = _path_kind(
        vault.previous_key_path, "previous key file", vault._key_error
    )
    if kind == "missing":
        return False
    if kind != "file":
        raise vault._key_error("the previous key path is not a regular file")
    try:
        vault.previous_key_path.unlink()
    except OSError as exc:
        raise vault._key_error("the previous key could not be removed") from exc
    return True
