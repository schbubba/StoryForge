"""Shared values and result helpers for workflow step handlers."""

from __future__ import annotations

import re
from dataclasses import dataclass
from typing import Any

from .artifacts import WorkflowArtifactStore
from .contracts import WorkflowStepResult

BUNDLE_FILE_NAME = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$")


@dataclass(slots=True)
class StepContext:
    """The services a handler may use."""

    inference: Any
    media: Any
    artifacts: WorkflowArtifactStore


def failed(
    message: str,
    *extra: str,
    provider: str | None = None,
    model: str | None = None,
    request_id: str | None = None,
) -> WorkflowStepResult:
    return WorkflowStepResult(
        status="failed",
        diagnostics=[message, *[item for item in extra if item]],
        provider=provider,
        model=model,
        request_id=request_id,
    )


def succeeded(
    output_name: str,
    value: Any,
    *,
    provider: str | None = None,
    model: str | None = None,
    request_id: str | None = None,
) -> WorkflowStepResult:
    return WorkflowStepResult(
        status="succeeded",
        outputs={output_name: value},
        provider=provider,
        model=model,
        request_id=request_id,
    )


def artifact_of(value: Any) -> dict[str, Any] | None:
    """Find an artifact reference inside an asset, shot or clip."""
    if not isinstance(value, dict):
        return None
    candidate = value.get("artifact")
    if isinstance(candidate, dict):
        return candidate
    assets = value.get("assets")
    if isinstance(assets, list) and assets and isinstance(assets[0], dict):
        return assets[0]
    if all(
        key in value
        for key in ("artifactId", "sha256", "mediaType", "path", "byteLength")
    ):
        return value
    return None


def number(value: Any) -> float | None:
    if value is None or value == "":
        return None
    try:
        return float(value)
    except (TypeError, ValueError):
        return None


def integer(value: Any) -> int | None:
    parsed = number(value)
    return int(parsed) if parsed is not None else None


def artifact_value(reference: Any) -> dict[str, Any]:
    """The camelCase artifact object a binary output carries."""
    return {
        "artifactId": reference.artifact_id,
        "sha256": reference.sha256,
        "mediaType": reference.media_type,
        "path": reference.path,
        "byteLength": reference.byte_length,
    }


_MISSING = object()


def _path_get(value: Any, path: str) -> Any:
    for key in path.split("."):
        if isinstance(value, dict) and key in value:
            value = value[key]
        elif isinstance(value, list) and key.isdigit() and int(key) < len(value):
            value = value[int(key)]
        else:
            return _MISSING
    return value


__all__ = [
    "BUNDLE_FILE_NAME",
    "StepContext",
    "artifact_of",
    "artifact_value",
    "failed",
    "integer",
    "number",
    "succeeded",
]
