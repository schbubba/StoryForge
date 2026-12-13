"""Deterministic data-shaping step handlers."""

from __future__ import annotations

from typing import Any

from .contracts import WorkflowStepRequest, WorkflowStepResult
from .step_support import _MISSING, BUNDLE_FILE_NAME, StepContext, _path_get
from .step_support import failed as _failed
from .step_support import succeeded as _succeeded


async def data_select(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Return selected fields keyed by the last path segment."""
    source = request.inputs.get("source")
    if not isinstance(source, dict):
        return _failed("data.select needs a source object.")
    paths = [item.strip() for item in request.configuration.get("fields", "").split(",")]
    paths = [item for item in paths if item]
    if not paths:
        return _failed("data.select needs a 'fields' list.")

    result: dict[str, Any] = {}
    for path in paths:
        value = _path_get(source, path)
        if value is _MISSING:
            return _failed(f"Field '{path}' is missing.")
        key = path.split(".")[-1]
        if key in result:
            return _failed(f"Field name '{key}' is selected more than once.")
        result[key] = value
    return _succeeded(request.output_name, result)


def _deep_merge(base: dict[str, Any], overlay: dict[str, Any]) -> dict[str, Any]:
    merged = dict(base)
    for key, value in overlay.items():
        if isinstance(merged.get(key), dict) and isinstance(value, dict):
            merged[key] = _deep_merge(merged[key], value)
        else:
            merged[key] = value
    return merged


async def data_collect(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Map per-item results into one files array."""
    source = request.inputs.get("source")
    items = source.get("items") if isinstance(source, dict) else None
    if not isinstance(items, list) or not items:
        return _failed("data.collect needs a non-empty source.items array.")

    name_field = request.configuration.get("nameField", "id").strip() or "id"
    media_type = (
        request.configuration.get("mediaType", "text/markdown").strip()
        or "text/markdown"
    )
    if "/" not in media_type:
        return _failed("data.collect mediaType must look like 'text/markdown'.")

    files: list[dict[str, str]] = []
    seen: set[str] = set()
    for index, item in enumerate(items):
        if not isinstance(item, dict):
            return _failed(f"data.collect item {index} is not an object.")
        name = str(item.get(name_field) or "").strip()
        text = item.get("text")
        if not name:
            return _failed(f"data.collect item {index} has no '{name_field}' value.")
        if not BUNDLE_FILE_NAME.fullmatch(name):
            return _failed(
                f"data.collect name '{name}' must use letters, digits, dots, "
                "dashes or underscores."
            )
        if name.lower() in {"manifest.json", "readme.md", "cover.svg"}:
            return _failed(f"data.collect name '{name}' is reserved for the bundle.")
        if not isinstance(text, str) or not text.strip():
            return _failed(f"data.collect item '{name}' has no text.")
        if name.lower() in seen:
            return _failed(f"data.collect name '{name}' is used more than once.")
        seen.add(name.lower())
        files.append({"name": name, "mediaType": media_type, "text": text})

    return _succeeded(request.output_name, {"files": files})


async def data_merge(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Deep-merge the overlay into the base object."""
    base = request.inputs.get("base")
    overlay = request.inputs.get("overlay")
    if not isinstance(base, dict) or not isinstance(overlay, dict):
        return _failed("data.merge needs base and overlay objects.")
    return _succeeded(request.output_name, _deep_merge(base, overlay))
