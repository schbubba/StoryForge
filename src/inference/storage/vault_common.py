"""Shared constants, errors and validation helpers for the runtime vault."""

from __future__ import annotations

import os
import re
import stat
from collections.abc import Callable
from pathlib import Path
from typing import Literal

from ..contracts.exceptions import ConfigurationError

_NONCE_BYTES = 12
_TAG_BYTES = 16
_MAX_ID_LENGTH = 128
_ID_PATTERN = re.compile(r"^[a-z0-9][a-z0-9-]*$")

KeyProtection = Literal["os", "file_fallback"]
CredentialSource = Literal["managed", "environment", "unset"]
SecretSource = Literal["managed", "unset"]


class SecretVaultError(ConfigurationError):
    """The vault or its key material is unavailable, corrupt or unreadable."""

    code = "secret_vault_error"
    public_message = "The secret vault could not be opened"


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
