"""Passphrase-protected transfer codec for the runtime secret vault."""

from __future__ import annotations

import hashlib
import json
import os
import secrets
from datetime import UTC, datetime
from pathlib import Path

from cryptography.exceptions import InvalidTag
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

from .key_protection import KEY_BYTES as _KEY_BYTES
from .key_protection import b64decode as _b64decode
from .key_protection import b64encode as _b64encode
from .permissions import restrict_owner_only
from .vault_common import (
    _NONCE_BYTES,
    _TAG_BYTES,
    SecretVaultError,
    _path_kind,
    _validate_entries,
)

TRANSFER_FORMAT = "storyforge-vault-transfer"
TRANSFER_VERSION = 1
TRANSFER_KDF = "pbkdf2_sha256"
TRANSFER_KDF_ITERATIONS = 210_000
TRANSFER_MIN_ITERATIONS = 100_000
TRANSFER_MAX_ITERATIONS = 2_000_000
MIN_PASSPHRASE_LENGTH = 12
_TRANSFER_SALT_BYTES = 16
_TRANSFER_MAX_FILE_BYTES = 16 * 1024 * 1024


def _transfer_error(message: str) -> SecretVaultError:
    return SecretVaultError(
        f"Vault transfer: {message}",
        details={"setting": "secrets"},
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


def write_transfer(
    entries: dict[str, str],
    revision: int,
    passphrase: str,
    destination: Path,
) -> None:
    """Encrypt entries into a passphrase-protected transfer file."""
    phrase = _validate_passphrase(passphrase)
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
        raise _transfer_error("the entries could not be encrypted") from exc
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
    _write_transfer_file(destination, data)


def _write_transfer_file(destination: Path, data: bytes) -> None:
    kind = _path_kind(destination, "vault transfer file", _transfer_error)
    if kind in ("directory", "other"):
        raise _transfer_error("the destination is not a regular file")
    try:
        destination.parent.mkdir(parents=True, exist_ok=True)
    except OSError as exc:
        raise _transfer_error(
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
        raise _transfer_error("the file could not be written atomically") from exc


def _read_transfer(passphrase: str, source: Path) -> dict[str, str]:
    kind = _path_kind(source, "vault transfer file", _transfer_error)
    if kind == "missing":
        raise _transfer_error("the file was not found")
    if kind != "file":
        raise _transfer_error("the path is not a regular file")
    try:
        if source.stat().st_size > _TRANSFER_MAX_FILE_BYTES:
            raise _transfer_error("the file is too large")
        raw = source.read_bytes()
    except SecretVaultError:
        raise
    except OSError as exc:
        raise _transfer_error("the file could not be read") from exc
    try:
        document = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise _transfer_error("the file is not valid JSON") from exc
    if not isinstance(document, dict):
        raise _transfer_error("the file must be a JSON object")
    if document.get("format") != TRANSFER_FORMAT:
        raise _transfer_error("the file has an unknown format marker")
    if document.get("version") != TRANSFER_VERSION:
        raise _transfer_error("the file has an unsupported format version")
    if document.get("kdf") != TRANSFER_KDF:
        raise _transfer_error("the file uses an unsupported key derivation")
    iterations = document.get("iterations")
    if (
        isinstance(iterations, bool)
        or not isinstance(iterations, int)
        or not TRANSFER_MIN_ITERATIONS <= iterations <= TRANSFER_MAX_ITERATIONS
    ):
        raise _transfer_error("the file has invalid KDF parameters")
    salt_text = document.get("salt")
    if not isinstance(salt_text, str):
        raise _transfer_error("the file has malformed KDF salt")
    try:
        salt = _b64decode(salt_text, what="salt")
    except ValueError as exc:
        raise _transfer_error("the file has malformed KDF salt") from exc
    if len(salt) < _TRANSFER_SALT_BYTES:
        raise _transfer_error("the file has an invalid KDF salt length")
    revision = document.get("revision")
    if isinstance(revision, bool) or not isinstance(revision, int) or revision < 0:
        raise _transfer_error("the file has an invalid revision")
    exported_at = document.get("exported_at")
    if not isinstance(exported_at, str) or not exported_at:
        raise _transfer_error("the file has no export timestamp")
    entry_count = document.get("entry_count")
    if (
        isinstance(entry_count, bool)
        or not isinstance(entry_count, int)
        or entry_count < 0
    ):
        raise _transfer_error("the file has an invalid entry count")
    try:
        nonce = _b64decode(document.get("nonce"), what="nonce")
        ciphertext = _b64decode(document.get("ciphertext"), what="ciphertext")
        tag = _b64decode(document.get("tag"), what="tag")
    except ValueError as exc:
        raise _transfer_error(
            "the file has malformed encrypted fields"
        ) from exc
    if len(nonce) != _NONCE_BYTES or len(tag) != _TAG_BYTES or not ciphertext:
        raise _transfer_error("the file has invalid encrypted field lengths")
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
        raise _transfer_error(
            "the passphrase is wrong or the file is corrupt"
        ) from exc
    if not isinstance(payload, dict) or set(payload) != {"entries"}:
        raise _transfer_error("the decrypted payload is malformed")
    entries = _validate_entries(payload.get("entries"), _transfer_error)
    if len(entries) != entry_count:
        raise _transfer_error("the entry count does not match the payload")
    return entries
