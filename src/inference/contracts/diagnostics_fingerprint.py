"""Deterministic v1 diagnostic fingerprint helpers.

Kept separate from the event models so the contract module stays within the
maintainability size threshold while preserving the existing public exports.
"""

from __future__ import annotations

import hashlib
import unicodedata
from collections.abc import Mapping
from dataclasses import dataclass
from typing import Any

FINGERPRINT_VERSION = "v1"


@dataclass(frozen=True, slots=True)
class FingerprintInputs:
    """The eight exact v1 fingerprint input fields."""

    category: str = ""
    code: str = ""
    error_family: str = ""
    http_status: int | None = None
    integration_id: str = ""
    operation: str = ""
    provider_id: str = ""
    source_boundary: str = ""


def _normalise_fingerprint_string(value: str | None) -> str:
    text = unicodedata.normalize("NFC", (value or "").strip())
    result: list[str] = []
    for char in text:
        if ord(char) > 127:
            result.append("?")
        elif "A" <= char <= "Z":
            result.append(char.lower())
        else:
            result.append(char)
    return "".join(result)


def _json_string_bytes(value: str) -> str:
    out = ['"']
    for char in value:
        code = ord(char)
        if char == '"':
            out.append('\\"')
        elif char == "\\":
            out.append("\\\\")
        elif char == "\b":
            out.append("\\b")
        elif char == "\f":
            out.append("\\f")
        elif char == "\n":
            out.append("\\n")
        elif char == "\r":
            out.append("\\r")
        elif char == "\t":
            out.append("\\t")
        elif code < 0x20:
            out.append(f"\\u{code:04x}")
        else:
            out.append(char)
    out.append('"')
    return "".join(out)


def canonicalize_fingerprint(inputs: FingerprintInputs) -> str:
    """Serialize the exact canonical v1 fingerprint input bytes."""
    if inputs.http_status is not None and (
        isinstance(inputs.http_status, bool) or not isinstance(inputs.http_status, int)
    ):
        raise TypeError("http_status must be an int or None")
    values = {
        "category": _normalise_fingerprint_string(inputs.category),
        "code": _normalise_fingerprint_string(inputs.code),
        "error_family": _normalise_fingerprint_string(inputs.error_family),
        "http_status": (
            "null" if inputs.http_status is None else str(inputs.http_status)
        ),
        "integration_id": _normalise_fingerprint_string(inputs.integration_id),
        "operation": _normalise_fingerprint_string(inputs.operation),
        "provider_id": _normalise_fingerprint_string(inputs.provider_id),
        "source_boundary": _normalise_fingerprint_string(inputs.source_boundary),
    }
    parts: list[str] = []
    for key in sorted(values):
        raw = values[key]
        encoded = raw if key == "http_status" else _json_string_bytes(raw)
        parts.append(f'"{key}":{encoded}')
    return "{" + ",".join(parts) + "}"


def compute_fingerprint(inputs: FingerprintInputs) -> str:
    """Return ``v1:`` plus the first 32 hex characters of SHA-256."""
    canonical = canonicalize_fingerprint(inputs)
    digest = hashlib.sha256(canonical.encode("utf-8")).hexdigest()
    return f"{FINGERPRINT_VERSION}:{digest[:32]}"


def detail_error_family(details: Mapping[str, Any] | None) -> str | None:
    if not details:
        return None
    value = details.get("error_family")
    return value if isinstance(value, str) and value else None


def detail_http_status(details: Mapping[str, Any] | None) -> int | None:
    if not details:
        return None
    for key in ("http_status", "status_code", "upstream_status"):
        value = details.get(key)
        if isinstance(value, int) and not isinstance(value, bool):
            return value
    return None


def event_fingerprint(
    *,
    category: str,
    code: str | None,
    error_family: str | None,
    http_status: int | None,
    integration_id: str | None,
    operation: str,
    provider_id: str | None,
    source_boundary: str,
    details: Mapping[str, Any] | None,
) -> tuple[str, str]:
    family = error_family or detail_error_family(details) or ""
    status = http_status if http_status is not None else detail_http_status(details)
    fingerprint = compute_fingerprint(
        FingerprintInputs(
            category=category,
            code=code or "",
            error_family=family,
            http_status=status,
            integration_id=integration_id or "",
            operation=operation,
            provider_id=provider_id or "",
            source_boundary=source_boundary,
        )
    )
    return fingerprint, FINGERPRINT_VERSION
