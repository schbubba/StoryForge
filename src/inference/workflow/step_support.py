"""Shared values and result helpers for workflow step handlers."""

from __future__ import annotations

import json
import re
from dataclasses import dataclass
from typing import Any

from ..contracts.diagnostics import DiagnosticEvent
from ..monitoring.logging import redact
from .artifacts import WorkflowArtifactStore
from .contracts import WorkflowStepResult

BUNDLE_FILE_NAME = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$")
_PLACEHOLDER = re.compile(
    r"\{\{([A-Za-z_][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*)\}\}"
)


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
    diagnostic_events: list[DiagnosticEvent] | None = None,
) -> WorkflowStepResult:
    return WorkflowStepResult(
        status="failed",
        diagnostics=[redact(message), *[redact(item) for item in extra if item]],
        provider=provider,
        model=model,
        request_id=request_id,
        diagnostic_events=diagnostic_events or [],
    )


def failed_from_error(
    error: Any,
    request: Any,
    *,
    request_id: str | None = None,
    diagnostic_events: list[DiagnosticEvent] | None = None,
) -> WorkflowStepResult:
    """Turn an inference error into a failed step with safe request context."""
    provider = getattr(error, "provider_id", None) or getattr(request, "provider", None)
    model = (
        getattr(error, "model_id", None)
        or getattr(request, "model", None)
        or getattr(request, "configuration", {}).get("engine")
    )
    request_id = (
        request_id
        or getattr(request, "request_id", None)
        or getattr(error, "request_id", None)
    )
    message = redact(str(getattr(error, "message", None) or error))
    context: list[str] = []
    if provider:
        context.append(f"provider={redact(str(provider))}")
    if model:
        context.append(f"model={redact(str(model))}")
    if request_id:
        context.append(f"request_id={redact(str(request_id))}")
    if context:
        message = f"{message} ({', '.join(context)})"
    return failed(
        message,
        provider=provider,
        model=model,
        request_id=request_id,
        diagnostic_events=diagnostic_events,
    )


def succeeded(
    output_name: str,
    value: Any,
    *,
    provider: str | None = None,
    model: str | None = None,
    request_id: str | None = None,
    diagnostic_events: list[DiagnosticEvent] | None = None,
) -> WorkflowStepResult:
    return WorkflowStepResult(
        status="succeeded",
        outputs={output_name: value},
        provider=provider,
        model=model,
        request_id=request_id,
        diagnostic_events=diagnostic_events or [],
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


def placeholder_names(template: str) -> list[str]:
    """Return every template placeholder name in source order."""
    return [match.group(1) for match in _PLACEHOLDER.finditer(template)]


def render_template(template: str, request: Any) -> str:
    """Fill each placeholder from configuration first, then from inputs."""

    def replace(match: re.Match[str]) -> str:
        name = match.group(1)
        if name in request.configuration:
            return request.configuration[name]
        root, _, rest = name.partition(".")
        if root == "feedback":
            if request.feedback is None:
                return ""
            value = request.feedback.model_dump(mode="json")
            if rest:
                value = _path_get(value, rest)
                if value is _MISSING:
                    raise ValueError(f"Placeholder '{{{{{name}}}}}' names no value.")
            if isinstance(value, str):
                return value
            return json.dumps(value, indent=2, ensure_ascii=False)
        if root not in request.inputs or request.inputs[root] is None:
            return ""
        value = request.inputs[root]
        if rest:
            value = _path_get(value, rest)
            if value is _MISSING:
                raise ValueError(f"Placeholder '{{{{{name}}}}}' names no value.")
        if isinstance(value, str):
            return value
        return json.dumps(value, indent=2, ensure_ascii=False)

    return _PLACEHOLDER.sub(replace, template)


__all__ = [
    "BUNDLE_FILE_NAME",
    "StepContext",
    "artifact_of",
    "artifact_value",
    "failed",
    "failed_from_error",
    "integer",
    "number",
    "placeholder_names",
    "render_template",
    "succeeded",
]
