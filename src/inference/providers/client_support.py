"""Shared HTTP client helpers for provider adapters."""

from __future__ import annotations

from datetime import UTC, datetime
from email.utils import parsedate_to_datetime
from typing import Any


def parse_retry_after(value: str | None) -> float | None:
    """Parse a Retry-After header in seconds or HTTP-date form."""
    if not value:
        return None
    text = value.strip()
    try:
        return max(0.0, float(text))
    except ValueError:
        pass
    try:
        parsed = parsedate_to_datetime(text)
    except (TypeError, ValueError, IndexError, OverflowError):
        return None
    if parsed is None:
        return None
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=UTC)
    return max(0.0, (parsed - datetime.now(UTC)).total_seconds())


def model_id_from_payload(payload: dict[str, Any]) -> str | None:
    """Read the requested model id from a provider request payload."""
    value = payload.get("model")
    if isinstance(value, str):
        return value.strip() or None
    return None


def is_missing_model_error(
    status_code: int,
    error_code: str | None,
    message: str,
) -> bool:
    """Whether a provider response means the requested model is unavailable.

    A 404 or a 400 model-specific error means the model is unavailable. A 429
    or 5xx message that mentions a model is a transient provider failure and
    must keep its retry and Retry-After behaviour.
    """
    if status_code == 404:
        return True
    if status_code != 400:
        return False
    if (error_code or "").lower() in {
        "model_not_found",
        "model_not_available",
        "model_not_found_error",
        "not_found_error",
    }:
        return True
    lowered = message.lower()
    return "model" in lowered and any(
        phrase in lowered
        for phrase in (
            "not found",
            "does not exist",
            "no longer available",
            "not available",
        )
    )
