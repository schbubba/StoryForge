"""Platform key protection for the runtime secret vault.

The vault key is wrapped by an OS credential store when one is available:
Windows DPAPI, macOS Keychain via the interactive ``security`` tool, or Linux
Secret Service via ``secret-tool``. Callers own the key-file fallback; this
module only performs the platform protection operations and never logs key
material.
"""

from __future__ import annotations

import base64
import binascii
import ctypes
import hashlib
import os
import shlex
import shutil
import subprocess
import sys
from pathlib import Path
from typing import Literal, Protocol

KEY_BYTES = 32
KEYCHAIN_SERVICE = "storyforge-secret-vault"
KEYCHAIN_ACCOUNT_PREFIX = "vault-"
_KEY_TIMEOUT_SECONDS = 10

OsBackend = Literal["dpapi", "keychain", "secret_service"]


def b64encode(data: bytes) -> str:
    return base64.b64encode(data).decode("ascii")


def b64decode(value: object, *, what: str) -> bytes:
    if not isinstance(value, str):
        raise ValueError(f"{what} must be base64 text")
    try:
        return base64.b64decode(value, validate=True)
    except (binascii.Error, ValueError) as exc:
        raise ValueError(f"{what} is not valid base64") from exc


class _DataBlob(ctypes.Structure):
    _fields_ = [("cbData", ctypes.c_uint32), ("pbData", ctypes.c_void_p)]


def _dpapi_libraries() -> tuple[object, object]:
    windll = getattr(ctypes, "WinDLL", None)
    if windll is None:
        raise OSError("DPAPI is available only on Windows")
    crypt32 = windll("crypt32", use_last_error=True)
    kernel32 = windll("kernel32", use_last_error=True)
    blob_pointer = ctypes.POINTER(_DataBlob)
    crypt32.CryptProtectData.argtypes = [
        blob_pointer,
        ctypes.c_wchar_p,
        blob_pointer,
        ctypes.c_void_p,
        ctypes.c_void_p,
        ctypes.c_uint32,
        blob_pointer,
    ]
    crypt32.CryptProtectData.restype = ctypes.c_int
    crypt32.CryptUnprotectData.argtypes = [
        blob_pointer,
        ctypes.POINTER(ctypes.c_wchar_p),
        blob_pointer,
        ctypes.c_void_p,
        ctypes.c_void_p,
        ctypes.c_uint32,
        blob_pointer,
    ]
    crypt32.CryptUnprotectData.restype = ctypes.c_int
    kernel32.LocalFree.argtypes = [ctypes.c_void_p]
    kernel32.LocalFree.restype = ctypes.c_void_p
    return crypt32, kernel32


def dpapi_protect(data: bytes) -> bytes:
    crypt32, kernel32 = _dpapi_libraries()
    buffer = ctypes.create_string_buffer(data, len(data))
    source = _DataBlob(len(data), ctypes.cast(buffer, ctypes.c_void_p))
    result = _DataBlob()
    if not crypt32.CryptProtectData(
        ctypes.byref(source),
        "StoryForge secret vault key",
        None,
        None,
        None,
        0,
        ctypes.byref(result),
    ):
        raise OSError(ctypes.get_last_error(), "DPAPI could not protect the vault key")
    try:
        return ctypes.string_at(result.pbData, result.cbData)
    finally:
        kernel32.LocalFree(result.pbData)


def dpapi_unprotect(data: bytes) -> bytes:
    crypt32, kernel32 = _dpapi_libraries()
    buffer = ctypes.create_string_buffer(data, len(data))
    source = _DataBlob(len(data), ctypes.cast(buffer, ctypes.c_void_p))
    result = _DataBlob()
    description = ctypes.c_wchar_p()
    if not crypt32.CryptUnprotectData(
        ctypes.byref(source),
        ctypes.byref(description),
        None,
        None,
        None,
        0,
        ctypes.byref(result),
    ):
        raise OSError(ctypes.get_last_error(), "DPAPI could not unprotect the vault key")
    try:
        return ctypes.string_at(result.pbData, result.cbData)
    finally:
        kernel32.LocalFree(result.pbData)
        description_pointer = ctypes.cast(description, ctypes.c_void_p)
        if description_pointer.value:
            kernel32.LocalFree(description_pointer)


def available_backend() -> OsBackend | None:
    """Return the OS key-protection backend available on this host, if any."""
    if os.name == "nt":
        return "dpapi"
    if sys.platform == "darwin" and shutil.which("security"):
        return "keychain"
    if sys.platform.startswith("linux") and shutil.which("secret-tool"):
        return "secret_service"
    return None


def os_account(vault_path: Path) -> str:
    digest = hashlib.sha256(str(vault_path.resolve()).encode("utf-8")).hexdigest()
    return f"{KEYCHAIN_ACCOUNT_PREFIX}{digest[:32]}"


class ExternalKeyStore(Protocol):
    """Testable interface for an OS credential-store key backend."""

    def get(self, account: str) -> bytes | None: ...

    def put(self, account: str, key: bytes) -> bool: ...


class _KeychainStore:
    def get(self, account: str) -> bytes | None:
        try:
            completed = subprocess.run(
                [
                    "security",
                    "find-generic-password",
                    "-a",
                    account,
                    "-s",
                    KEYCHAIN_SERVICE,
                    "-w",
                ],
                capture_output=True,
                text=True,
                timeout=_KEY_TIMEOUT_SECONDS,
                check=False,
            )
        except (OSError, subprocess.SubprocessError):
            return None
        if completed.returncode != 0:
            return None
        try:
            key = b64decode(completed.stdout.strip(), what="OS key")
        except ValueError:
            return None
        return key if len(key) == KEY_BYTES else None

    def put(self, account: str, key: bytes) -> bool:
        # Interactive mode passes the key through stdin, not process arguments,
        # so other local accounts cannot read it from the process list.
        encoded = b64encode(key)
        command = (
            f"add-generic-password -U -a {shlex.quote(account)} "
            f"-s {shlex.quote(KEYCHAIN_SERVICE)} -w {shlex.quote(encoded)}\n"
        )
        try:
            completed = subprocess.run(
                ["security", "-i"],
                input=command,
                capture_output=True,
                text=True,
                timeout=_KEY_TIMEOUT_SECONDS,
                check=False,
            )
        except (OSError, subprocess.SubprocessError):
            return False
        if completed.returncode != 0:
            return False
        # security -i can exit 0 after a failed command, so read back the item.
        return self.get(account) == key


class _SecretServiceStore:
    def get(self, account: str) -> bytes | None:
        try:
            completed = subprocess.run(
                [
                    "secret-tool",
                    "lookup",
                    "key",
                    KEYCHAIN_SERVICE,
                    "account",
                    account,
                ],
                capture_output=True,
                text=True,
                timeout=_KEY_TIMEOUT_SECONDS,
                check=False,
            )
        except (OSError, subprocess.SubprocessError):
            return None
        if completed.returncode != 0:
            return None
        try:
            key = b64decode(completed.stdout.strip(), what="OS key")
        except ValueError:
            return None
        return key if len(key) == KEY_BYTES else None

    def put(self, account: str, key: bytes) -> bool:
        encoded = b64encode(key)
        try:
            completed = subprocess.run(
                [
                    "secret-tool",
                    "store",
                    f"--label={KEYCHAIN_SERVICE}",
                    "key",
                    KEYCHAIN_SERVICE,
                    "account",
                    account,
                ],
                input=encoded,
                capture_output=True,
                text=True,
                timeout=_KEY_TIMEOUT_SECONDS,
                check=False,
            )
        except (OSError, subprocess.SubprocessError):
            return False
        if completed.returncode != 0:
            return False
        # Confirm the item can be read back before trusting the vault key to it.
        return self.get(account) == key


def external_store(backend: Literal["keychain", "secret_service"]) -> ExternalKeyStore:
    """Return the credential-store backend object for a selected backend."""
    return _KeychainStore() if backend == "keychain" else _SecretServiceStore()


def os_key_get(
    backend: Literal["keychain", "secret_service"], vault_path: Path
) -> bytes | None:
    return external_store(backend).get(os_account(vault_path))


def os_key_set(
    backend: Literal["keychain", "secret_service"], vault_path: Path, key: bytes
) -> bool:
    return external_store(backend).put(os_account(vault_path), key)


__all__ = [
    "KEY_BYTES",
    "KEYCHAIN_ACCOUNT_PREFIX",
    "KEYCHAIN_SERVICE",
    "ExternalKeyStore",
    "OsBackend",
    "available_backend",
    "b64decode",
    "b64encode",
    "dpapi_protect",
    "dpapi_unprotect",
    "external_store",
    "os_account",
    "os_key_get",
    "os_key_set",
]
