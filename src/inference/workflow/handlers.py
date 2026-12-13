"""Step handlers for the declarative workflow runtime.

Every handler receives the resolved step request and a context of services.
A handler returns a :class:`WorkflowStepResult` and never raises a provider
error at the caller; the service turns an expected failure into ``failed``.
"""

from __future__ import annotations

import asyncio
import base64
import hashlib
import io
import json
import math
import re
import shutil
import subprocess
import tempfile
import zipfile
from dataclasses import dataclass
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from ..contracts.exceptions import InferenceError
from ..contracts.media import MediaInput, MediaModality, MediaRequest
from ..contracts.models import (
    ChatMessage,
    FinishReason,
    GenerationParameters,
    MessageRole,
    ResponseFormat,
    ResponseFormatType,
    new_request_id,
)
from ..contracts.requests import InferenceRequest
from ..json_output import JsonObjectParseError, parse_json_object
from .artifacts import ArtifactError, WorkflowArtifactStore
from .contracts import WorkflowStepRequest, WorkflowStepResult

_PLACEHOLDER = re.compile(
    r"\{\{([A-Za-z_][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*)\}\}"
)
_MIN_OUTPUT_TOKENS = 256
_MAX_OUTPUT_TOKENS = 65536


def _max_tokens(request: WorkflowStepRequest) -> tuple[int | None, str | None]:
    """Return the resolved output budget, or why the configured value is invalid."""
    raw = request.configuration.get("maxTokens")
    if raw is None or not str(raw).strip():
        return None, None
    try:
        value = int(str(raw))
    except ValueError:
        return None, "maxTokens must be an integer."
    if not _MIN_OUTPUT_TOKENS <= value <= _MAX_OUTPUT_TOKENS:
        return None, "maxTokens must be between 256 and 65536."
    return value, None


@dataclass(slots=True)
class StepContext:
    """The services a handler may use."""

    inference: Any
    media: Any
    artifacts: WorkflowArtifactStore


def _failed(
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


def _succeeded(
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


# ---------------------------------------------------------------------------
# Text steps
# ---------------------------------------------------------------------------


def _render(template: str, request: WorkflowStepRequest) -> str:
    """Fill each placeholder from configuration first, then from inputs."""

    def replace(match: re.Match[str]) -> str:
        name = match.group(1)
        if name in request.configuration:
            return request.configuration[name]
        root, _, rest = name.partition(".")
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


async def _text_step(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    template = request.configuration.get("template", "")
    if not template.strip():
        return _failed(f"Step '{request.step_id}' has no 'template' configuration.")

    response_format = request.configuration.get("format", "").strip().lower()
    if response_format not in ("json", "text"):
        return _failed(
            f"Step '{request.step_id}' configuration 'format' must be 'json' or 'text'."
        )

    messages = []
    system = request.configuration.get("system", "")
    if system.strip():
        messages.append(ChatMessage(role=MessageRole.SYSTEM, content=system))
    try:
        prompt = _render(template, request)
    except ValueError as exc:
        return _failed(str(exc))
    messages.append(ChatMessage(role=MessageRole.USER, content=prompt))
    max_tokens, budget_error = _max_tokens(request)
    if budget_error is not None:
        return _failed(budget_error)

    parameters = GenerationParameters(
        max_tokens=max_tokens,
        # A JSON step asks the provider to constrain the response to an object,
        # so a decoder that supports the grammar cannot emit broken JSON. The
        # schema stays permissive because the package owns the real model.
        response_format=(
            ResponseFormat(
                type=ResponseFormatType.JSON_SCHEMA,
                json_schema={"type": "object", "additionalProperties": True},
            )
            if response_format == "json"
            else None
        ),
    )
    inference = InferenceRequest(
        provider=request.provider,
        model=request.model,
        messages=messages,
        parameters=parameters,
        request_id=request.request_id or new_request_id(),
    )
    attempts = 0
    schema_dropped = False
    while True:
        try:
            response = await context.inference.infer(inference)
            break
        except InferenceError as exc:
            if (
                response_format == "json"
                and not schema_dropped
                and (
                    "capability" in exc.message.lower()
                    or "does not support" in exc.message.lower()
                )
            ):
                # Some chat providers cannot constrain a response to a JSON
                # schema. Keep the package portable: ask again without the
                # schema and let the prompt and the parser do the work.
                schema_dropped = True
                parameters = GenerationParameters(max_tokens=max_tokens)
                inference = InferenceRequest(
                    provider=request.provider,
                    model=request.model,
                    messages=messages,
                    parameters=parameters,
                    request_id=inference.request_id,
                )
                continue
            delay = exc.retry_after_seconds
            if exc.retryable and attempts < 2 and (delay is None or delay <= 60):
                # A rate limit is a provider pause, not a bad package. Wait for
                # the provider's own delay, then try the same step up to twice.
                attempts += 1
                await asyncio.sleep(min(delay if delay is not None else 15.0, 60.0))
                continue
            return _failed(exc.message)
        except Exception as exc:  # noqa: BLE001 - provider failures are step failures
            return _failed(f"Step '{request.step_id}' could not call inference: {exc}")

    if response.finish_reason not in (FinishReason.STOP, FinishReason.UNKNOWN):
        return _failed(
            "The model stopped at the token limit."
            if response.finish_reason is FinishReason.LENGTH
            else f"The model ended with finish reason {response.finish_reason.value}."
        )

    provider = response.provider_id
    model = response.model_id
    request_id = response.request_id

    if response_format == "text":
        text = (response.output.text or "").strip()
        if not text:
            return _failed("The model returned empty text.", provider=provider)
        return _succeeded(
            request.output_name,
            text,
            provider=provider,
            model=model,
            request_id=request_id,
        )

    structured = response.output.structured
    if isinstance(structured, dict):
        return _succeeded(
            request.output_name,
            structured,
            provider=provider,
            model=model,
            request_id=request_id,
        )

    text = (response.output.text or "").strip()
    try:
        parsed = parse_json_object(text)
    except JsonObjectParseError as exc:
        return _failed(
            f"The model returned invalid JSON: {exc}",
            provider=provider,
        )
    return _succeeded(
        request.output_name,
        parsed,
        provider=provider,
        model=model,
        request_id=request_id,
    )


async def text_generate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    return await _text_step(request, context)


async def plan_generate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    return await _text_step(request, context)


async def text_review(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    return await _text_step(request, context)


async def template_render(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Fill a template from the step values without a provider."""
    template = request.configuration.get("template", "")
    if not template.strip():
        return _failed(f"Step '{request.step_id}' has no 'template' configuration.")
    try:
        text = _render(template, request).strip()
    except ValueError as exc:
        return _failed(str(exc))
    if not text:
        return _failed("The template renders to empty text.")
    return _succeeded(request.output_name, text)


def _optional_integer(request: WorkflowStepRequest, name: str) -> int | None:
    raw = request.configuration.get(name)
    if raw is None or not str(raw).strip():
        return None
    return int(str(raw))


def _patterns(request: WorkflowStepRequest, name: str) -> list[re.Pattern[str]]:
    raw = request.configuration.get(name, "")
    return [re.compile(line.strip()) for line in raw.splitlines() if line.strip()]


async def text_validate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Check word counts and patterns on one text or every file in a set."""
    targets: list[tuple[str, str]] = []
    text = request.inputs.get("text")
    if isinstance(text, str) and text.strip():
        targets.append(("text", text))

    documents = request.inputs.get("documents")
    if documents is not None:
        files = documents.get("files") if isinstance(documents, dict) else None
        if not isinstance(files, list) or not files:
            return _failed("The document set needs a non-empty 'files' array.")
        for index, item in enumerate(files):
            if not isinstance(item, dict) or not isinstance(item.get("text"), str):
                return _failed(f"Document file {index} has no text.")
            targets.append((str(item.get("name") or f"file-{index + 1}"), item["text"]))

    if not targets:
        return _failed("Provide text or a document set to check.")

    try:
        min_words = _optional_integer(request, "minWords")
        max_words = _optional_integer(request, "maxWords")
        required = _patterns(request, "requiredPatterns")
        forbidden = _patterns(request, "forbiddenPatterns")
    except ValueError as exc:
        return _failed(f"The validation rules are invalid: {exc}")
    except re.error as exc:
        return _failed(f"The validation pattern is invalid: {exc}")

    if min_words is not None and min_words < 0:
        return _failed("minWords must not be negative.")
    if max_words is not None and max_words < 1:
        return _failed("maxWords must be at least 1.")
    if min_words is not None and max_words is not None and min_words > max_words:
        return _failed("minWords must not be greater than maxWords.")

    report: list[dict[str, Any]] = []
    failures: list[str] = []
    for name, value in targets:
        words = len(value.split())
        report.append({"name": name, "words": words})
        if min_words is not None and words < min_words:
            failures.append(f"{name}: {words} words, minimum {min_words}.")
        if max_words is not None and words > max_words:
            failures.append(f"{name}: {words} words, maximum {max_words}.")
        for pattern in required:
            if not pattern.search(value):
                failures.append(f"{name}: missing required pattern '{pattern.pattern}'.")
        for pattern in forbidden:
            match = pattern.search(value)
            if match:
                failures.append(
                    f"{name}: forbidden pattern '{pattern.pattern}' matched "
                    f"'{match.group(0)}'."
                )

    if failures:
        return _failed("Validation failed.", *failures)
    return _succeeded(request.output_name, {"files": report, "passed": True})


async def foreach_generate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Run the text step once per item and return one result per item."""
    items = request.inputs.get("items")
    if isinstance(items, dict):
        items = items.get("items") or items.get("files")
    if not isinstance(items, list) or not items:
        return _failed("foreach.generate needs a non-empty items array.")

    results: list[dict[str, Any]] = []
    for index, item in enumerate(items):
        if not isinstance(item, dict):
            return _failed(f"Item {index} is not an object.")
        item_id = str(item.get("id") or item.get("name") or index)
        inputs: dict[str, Any] = {"item": item, "index": index}
        if request.inputs.get("context") is not None:
            inputs["context"] = request.inputs["context"]
        child = request.model_copy(
            update={
                "inputs": inputs,
                "output_name": "text",
                "request_id": None,
                "configuration": {**request.configuration, "format": "text"},
            }
        )
        result = await _text_step(child, context)
        if result.status != "succeeded":
            detail = result.diagnostics[0] if result.diagnostics else "unknown error"
            return _failed(f"Item '{item_id}' failed: {detail}")
        results.append({"id": item_id, "text": result.outputs.get("text", "")})

    return _succeeded(request.output_name, {"items": results})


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
        if not _BUNDLE_FILE_NAME.fullmatch(name):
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


# ---------------------------------------------------------------------------
# Shots
# ---------------------------------------------------------------------------


def _scenes(outline: Any) -> list[dict[str, Any]]:
    if not isinstance(outline, dict):
        return []
    scenes: list[dict[str, Any]] = []
    for act in outline.get("acts") or []:
        if isinstance(act, dict):
            scenes.extend(scene for scene in act.get("scenes") or [] if isinstance(scene, dict))
    scenes.extend(scene for scene in outline.get("scenes") or [] if isinstance(scene, dict))
    return scenes


def _scene_seconds(scene: dict[str, Any]) -> float:
    for key in ("seconds", "durationSeconds", "duration"):
        value = scene.get(key)
        if isinstance(value, (int, float)) and value > 0:
            return float(value)
    return 0.0


def _scene_text(scene: dict[str, Any]) -> str:
    action = scene.get("action") or scene.get("objective") or ""
    beats = scene.get("beats")
    if isinstance(beats, list) and beats:
        joined = "; ".join(str(beat) for beat in beats if str(beat).strip())
        return f"{action}. {joined}".strip(". ")
    return str(action).strip()


async def shots_plan(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    outline = request.inputs.get("outline")
    scenes = _scenes(outline)
    if not scenes:
        return _failed("The outline has no scenes to split into shots.")

    try:
        shot_seconds = float(request.configuration.get("shotSeconds", 6))
        max_shots = int(request.configuration.get("maxShots", 12))
    except ValueError:
        return _failed("shotSeconds and maxShots must be numbers.")
    if not 1 <= shot_seconds <= 30:
        return _failed("shotSeconds must be between 1 and 30.")
    if not 1 <= max_shots <= 60:
        return _failed("maxShots must be between 1 and 60.")

    aspect = request.configuration.get("aspect", "16:9")
    if aspect not in ("16:9", "9:16", "1:1"):
        return _failed("aspect must be 16:9, 9:16 or 1:1.")

    shots: list[dict[str, Any]] = []
    for scene in scenes:
        if len(shots) >= max_shots:
            break
        scene_id = str(scene.get("id") or f"scene-{len(shots) + 1:02d}")
        duration = _scene_seconds(scene)
        pieces = max(1, math.ceil(duration / shot_seconds)) if duration else 1
        per_piece = round(duration / pieces, 3) if duration else shot_seconds
        locations = scene.get("locationIds")
        location = (
            str(locations[0])
            if isinstance(locations, list) and locations
            else str(scene.get("location") or "unstated")
        )
        time_of_day = str(scene.get("timeOfDay") or "night")
        action = _scene_text(scene)
        camera = str(scene.get("camera") or "static")
        for _ in range(pieces):
            if len(shots) >= max_shots:
                break
            index = len(shots)
            prompt = f"{location}, {time_of_day}. {action}".strip()
            shots.append(
                {
                    "id": f"shot-{index + 1:02d}",
                    "sceneId": scene_id,
                    "index": index,
                    "seconds": per_piece,
                    "location": location,
                    "timeOfDay": time_of_day,
                    "action": action,
                    "camera": camera,
                    "aspect": aspect,
                    "prompt": prompt,
                }
            )

    if not shots:
        return _failed("The outline produced no shots.")
    return _succeeded(request.output_name, {"shots": shots})


# ---------------------------------------------------------------------------
# Media
# ---------------------------------------------------------------------------

_MODALITIES = {modality.value for modality in MediaModality}


def _artifact_of(value: Any) -> dict[str, Any] | None:
    """Find an artifact reference inside an asset, shot or clip."""
    if not isinstance(value, dict):
        return None
    for key in ("artifact",):
        candidate = value.get(key)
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


def _media_items(payload: Any, modality: str) -> list[dict[str, Any]]:
    """Resolve the item list a package may express in several shapes."""
    if isinstance(payload, list):
        return [item for item in payload if isinstance(item, dict)]
    if not isinstance(payload, dict):
        return []
    for key in ("items", "shots", "lines"):
        value = payload.get(key)
        if isinstance(value, list):
            return [item for item in value if isinstance(item, dict)]
    if modality == "music":
        music = payload.get("music")
        if isinstance(music, dict):
            return [music]
    effects = payload.get("effects")
    if isinstance(effects, list):
        return [item for item in effects if isinstance(item, dict)]
    return []


def _number(value: Any) -> float | None:
    if value is None or value == "":
        return None
    try:
        return float(value)
    except (TypeError, ValueError):
        return None


def _integer(value: Any) -> int | None:
    number = _number(value)
    return int(number) if number is not None else None


async def media_generate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    modality = request.configuration.get("modality", "").strip().lower()
    if modality not in _MODALITIES:
        return _failed(
            "modality must be image, speech, music, sound_effect or video."
        )
    try:
        media_modality = MediaModality(modality)
    except ValueError:
        return _failed(f"Unknown media modality '{modality}'.")

    items = _media_items(request.inputs.get("items"), modality)
    if not items:
        return _failed("The step has no items to generate.")

    reference = _artifact_of(request.inputs.get("reference"))
    configured_seed = _integer(request.configuration.get("seed")) or 0
    configured_duration = _number(request.configuration.get("durationSeconds"))
    configured_width = _integer(request.configuration.get("width"))
    configured_height = _integer(request.configuration.get("height"))
    configured_rate = _integer(request.configuration.get("sampleRateHz"))
    configured_voice = request.configuration.get("voiceId") or None
    configured_style = request.configuration.get("style") or None
    engine = request.configuration.get("engine") or None

    assets: list[dict[str, Any]] = []
    provider: str | None = None
    model: str | None = None
    request_id: str | None = None

    for index, item in enumerate(items):
        item_id = str(item.get("id") or f"item-{index + 1:02d}")
        text = item.get("text")
        prompt = item.get("prompt") or text
        if not prompt:
            return _failed(f"Item '{item_id}' has no prompt.")
        if modality == "speech" and not text:
            return _failed(f"Speech item '{item_id}' has no text.")

        if reference is not None:
            inputs = [
                MediaInput(
                    artifact_id=str(reference["artifactId"]),
                    version=1,
                    artifact_type=str(reference.get("mediaType") or "artifact")[:64],
                    content_hash=str(reference["sha256"]),
                )
            ]
        else:
            stored = context.artifacts.put_text(str(prompt))
            inputs = [
                MediaInput(
                    artifact_id=stored.artifact_id,
                    version=1,
                    artifact_type="text",
                    content_hash=stored.sha256,
                )
            ]

        duration = _number(item.get("seconds")) or configured_duration
        width = _integer(item.get("width")) or configured_width
        height = _integer(item.get("height")) or configured_height
        rate = _integer(item.get("sampleRateHz")) or configured_rate
        voice = item.get("voiceId") or configured_voice
        style = item.get("style") or configured_style
        if modality == "image":
            duration = None
        if modality == "video":
            rate = None
        if modality != "speech":
            voice = None
        if (width is None) != (height is None):
            return _failed(f"Item '{item_id}' must set width and height together.")

        try:
            media_request = MediaRequest(
                modality=media_modality,
                prompt=str(prompt),
                text=str(text) if text else None,
                inputs=inputs,
                engine=engine,
                seed=configured_seed,
                duration_seconds=duration,
                width=width,
                height=height,
                sample_rate_hz=rate,
                voice_id=voice,
                style=style,
                request_id=request.request_id or new_request_id(),
            )
        except ValueError as exc:
            return _failed(f"Item '{item_id}' is not a valid media request: {exc}")

        try:
            response = await context.media.generate(media_request)
        except InferenceError as exc:
            return _failed(exc.message)
        except Exception as exc:  # noqa: BLE001 - engine failures are step failures
            return _failed(f"Media generation failed for item '{item_id}': {exc}")

        provider = response.provenance.engine_id
        model = response.provenance.model_id
        request_id = response.request_id
        for artifact in response.artifacts:
            data = base64.b64decode(artifact.content_base64)
            stored = context.artifacts.put_bytes(data, artifact.media_type)
            assets.append(
                {
                    "id": item_id,
                    "mediaType": stored.media_type,
                    "artifactId": stored.artifact_id,
                    "sha256": stored.sha256,
                    "path": stored.path,
                    "byteLength": stored.byte_length,
                    "durationSeconds": artifact.duration_seconds,
                    "width": artifact.width,
                    "height": artifact.height,
                    "shotId": item.get("shotId"),
                }
            )

    return _succeeded(
        request.output_name,
        {"assets": assets},
        provider=provider,
        model=model,
        request_id=request_id,
    )


# ---------------------------------------------------------------------------
# Timeline
# ---------------------------------------------------------------------------


def _asset_list(value: Any) -> list[dict[str, Any]]:
    if not isinstance(value, dict):
        return []
    assets = value.get("assets")
    return [asset for asset in assets or [] if isinstance(asset, dict)]


def _clip(artifact_id: str, start: int, end: int) -> dict[str, Any]:
    return {"artifactId": artifact_id, "startFrame": start, "endFrame": end}


async def timeline_build(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    shots_payload = request.inputs.get("shots")
    shots = (
        shots_payload.get("shots")
        if isinstance(shots_payload, dict)
        else None
    )
    if not isinstance(shots, list) or not shots:
        return _failed("timeline.build needs a shot list.")
    if len(shots) > 60:
        return _failed("timeline.build accepts at most 60 shots.")

    try:
        fps = int(request.configuration.get("fps", 24))
        sample_rate = int(request.configuration.get("sampleRateHz", 48000))
    except ValueError:
        return _failed("fps and sampleRateHz must be integers.")
    if not 1 <= fps <= 120:
        return _failed("fps must be between 1 and 120.")
    if not 8000 <= sample_rate <= 192000:
        return _failed("sampleRateHz must be between 8000 and 192000.")

    style = request.inputs.get("style")
    width = _integer(request.configuration.get("width"))
    height = _integer(request.configuration.get("height"))
    if isinstance(style, dict):
        width = width or _integer(style.get("width"))
        height = height or _integer(style.get("height"))
    width = width or 1920
    height = height or 1080
    if not 16 <= width <= 8192 or not 16 <= height <= 8192:
        return _failed("width and height must be between 16 and 8192.")

    stills = {
        str(asset.get("id")): asset
        for asset in _asset_list(request.inputs.get("stills"))
    }

    video: list[dict[str, Any]] = []
    shot_windows: list[tuple[int, int, str]] = []
    frame = 0
    for index, shot in enumerate(shots):
        if not isinstance(shot, dict):
            return _failed(f"Shot {index} is not an object.")
        seconds = _number(shot.get("seconds"))
        if seconds is None or seconds <= 0:
            return _failed(f"Shot {index} needs a positive duration.")
        artifact = _artifact_of(shot) or _artifact_of(stills.get(str(shot.get("id"))))
        if artifact is None:
            return _failed(f"Shot {index} has no asset.")
        start = frame
        end = start + max(1, round(seconds * fps))
        video.append(_clip(str(artifact["artifactId"]), start, end))
        shot_windows.append((start, end, str(shot.get("id"))))
        frame = end

    duration_frames = frame
    tracks: list[dict[str, Any]] = [{"kind": "video", "clips": video}]

    voice_assets = _asset_list(request.inputs.get("voice"))
    if voice_assets:
        clips: list[dict[str, Any]] = []
        for index, asset in enumerate(voice_assets):
            if index >= len(shot_windows):
                break
            start, shot_end, _ = shot_windows[index]
            seconds = _number(asset.get("durationSeconds")) or _number(
                shots[index].get("seconds")
            )
            if seconds is None or seconds <= 0:
                return _failed(f"Voice asset {index} needs a positive duration.")
            # The line belongs to its shot, so it starts where the shot starts.
            end = start + max(1, round(seconds * fps))
            if end > shot_end:
                return _failed(f"Voice asset {index} is longer than its shot.")
            clips.append(_clip(str(asset["artifactId"]), start, end))
        tracks.append({"kind": "voice", "clips": clips})

    music_assets = _asset_list(request.inputs.get("music"))
    if music_assets:
        asset = music_assets[0]
        seconds = _number(asset.get("durationSeconds")) or duration_frames / fps
        end = min(duration_frames, round(seconds * fps))
        if end <= 0:
            return _failed("The music cue has no duration.")
        tracks.append({"kind": "music", "clips": [_clip(str(asset["artifactId"]), 0, end)]})

    effect_assets = _asset_list(request.inputs.get("effects"))
    if effect_assets:
        clips = []
        by_shot = {shot_id: (start, end) for start, end, shot_id in shot_windows}
        previous_end = 0
        for index, asset in enumerate(effect_assets):
            seconds = _number(asset.get("durationSeconds")) or 1.0
            shot_id = str(asset.get("shotId") or "")
            window = by_shot.get(shot_id)
            # A cue with a shot id starts with its shot; otherwise it follows the
            # previous cue, so an unplaced cue is still inside the timeline.
            start = window[0] if window else previous_end
            limit = window[1] if window else duration_frames
            end = start + max(1, round(seconds * fps))
            if end > limit:
                return _failed(
                    f"Effect cue {index} is longer than its shot."
                    if window
                    else f"Effect cue {index} ends after the timeline."
                )
            clips.append(_clip(str(asset["artifactId"]), start, end))
            previous_end = end
        tracks.append({"kind": "effects", "clips": clips})

    return _succeeded(
        request.output_name,
        {
            "fps": fps,
            "width": width,
            "height": height,
            "sampleRateHz": sample_rate,
            "durationFrames": duration_frames,
            "tracks": tracks,
        },
    )


# ---------------------------------------------------------------------------
# Render
# ---------------------------------------------------------------------------


def _concat_quote(path: Path) -> str:
    return "'" + str(path).replace("'", "'\\''") + "'"


def _track_clips(timeline: dict[str, Any], kind: str) -> list[dict[str, Any]]:
    for track in timeline.get("tracks") or []:
        if isinstance(track, dict) and track.get("kind") == kind:
            return [clip for clip in track.get("clips") or [] if isinstance(clip, dict)]
    return []


async def timeline_render(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    timeline = request.inputs.get("timeline")
    if not isinstance(timeline, dict):
        return _failed("timeline.render needs a timeline object.")
    if shutil.which("ffmpeg") is None:
        return _failed("ffmpeg is not on PATH.")

    try:
        fps = int(timeline["fps"])
        width = int(timeline["width"])
        height = int(timeline["height"])
        duration_frames = int(timeline["durationFrames"])
    except (KeyError, TypeError, ValueError):
        return _failed("The timeline is missing fps, width, height or durationFrames.")
    if duration_frames <= 0:
        return _failed("The timeline has no frames.")

    video_clips = _track_clips(timeline, "video")
    if not video_clips:
        return _failed("The timeline has no video clips.")

    try:
        duration_seconds = duration_frames / fps
        with tempfile.TemporaryDirectory(prefix="storyforge-render-") as temporary:
            work = Path(temporary)
            target = work / "out.mp4"
            concat = work / "concat.txt"
            lines: list[str] = []
            last_path: Path | None = None
            for clip in video_clips:
                path = context.artifacts.path_for(str(clip["artifactId"]))
                last_path = path
                start = int(clip["startFrame"])
                end = int(clip["endFrame"])
                lines.append(f"file {_concat_quote(path)}")
                lines.append(f"duration {(end - start) / fps:.6f}")
            if last_path is not None:
                lines.append(f"file {_concat_quote(last_path)}")
            concat.write_text("\n".join(lines) + "\n", encoding="utf-8")

            command = [
                "ffmpeg",
                "-y",
                "-f",
                "concat",
                "-safe",
                "0",
                "-i",
                str(concat),
            ]

            audio_inputs: list[tuple[int, int, float]] = []
            index = 1
            for kind, volume in (("voice", 1.0), ("music", 0.35), ("effects", 0.8)):
                for clip in _track_clips(timeline, kind):
                    path = context.artifacts.path_for(str(clip["artifactId"]))
                    command.extend(["-i", str(path)])
                    audio_inputs.append(
                        (index, int(clip["startFrame"]), volume)
                    )
                    index += 1

            video_filter = f"scale={width}:{height},format=yuv420p"
            if audio_inputs:
                parts = []
                labels = []
                for input_index, start_frame, volume in audio_inputs:
                    delay = round(start_frame / fps * 1000)
                    label = f"a{input_index}"
                    parts.append(
                        f"[{input_index}:a]adelay={delay}|{delay},volume={volume}[{label}]"
                    )
                    labels.append(f"[{label}]")
                parts.append(
                    f"{''.join(labels)}amix=inputs={len(labels)}:duration=longest:normalize=0[aout]"
                )
                command.extend(
                    [
                        "-filter_complex",
                        ";".join(parts),
                        "-map",
                        "0:v",
                        "-map",
                        "[aout]",
                        "-vf",
                        video_filter,
                        "-c:v",
                        "libx264",
                        "-crf",
                        str(_integer(request.configuration.get("crf")) or 20),
                        "-c:a",
                        "aac",
                        "-b:a",
                        request.configuration.get("audioBitrate", "192k"),
                    ]
                )
            else:
                command.extend(
                    [
                        "-vf",
                        video_filter,
                        "-c:v",
                        "libx264",
                        "-crf",
                        str(_integer(request.configuration.get("crf")) or 20),
                        "-an",
                    ]
                )
            command.extend(
                ["-t", f"{duration_seconds:.6f}", "-movflags", "+faststart", str(target)]
            )

            completed = await asyncio.to_thread(
                subprocess.run,
                command,
                capture_output=True,
                text=True,
                timeout=900,
                check=False,
            )
            if completed.returncode != 0 or not target.is_file():
                tail = (completed.stderr or "")[-2000:]
                return _failed(
                    "ffmpeg could not render the timeline.",
                    tail.strip(),
                )

            stored = context.artifacts.put_bytes(
                target.read_bytes(), "video/mp4"
            )
    except FileNotFoundError as exc:
        return _failed(f"A timeline artifact is missing: {exc}")
    except subprocess.TimeoutExpired:
        return _failed("ffmpeg did not finish within 900 seconds.")
    except Exception as exc:  # noqa: BLE001 - a render failure is a step failure
        return _failed(f"The timeline could not be rendered: {exc}")

    return _succeeded(
        request.output_name,
        {
            "artifactId": stored.artifact_id,
            "sha256": stored.sha256,
            "mediaType": stored.media_type,
            "path": stored.path,
            "byteLength": stored.byte_length,
        },
    )


# ---------------------------------------------------------------------------
# SVG
# ---------------------------------------------------------------------------

_SVG_SCRIPT = re.compile(r"<script\b[^>]*>.*?</script\s*>", re.I | re.S)
_SVG_SCRIPT_TAG = re.compile(r"<script\b[^>]*/>", re.I)
_SVG_LINK = re.compile(r"<link\b[^>]*>", re.I)
_SVG_RESOURCE = re.compile(
    r"<(use|feImage|image|img)\b[^>]*(?:/>|>.*?</\1\s*>)", re.I | re.S
)
_SVG_ANCHOR = re.compile(r"<a\b[^>]*>(.*?)</a\s*>", re.I | re.S)
_SVG_HREF = re.compile(
    r"(?:xlink:)?href\s*=\s*(?:\"([^\"]*)\"|'([^']*)'|([^\s>]+))", re.I
)
_SVG_SRC = re.compile(
    r"\bsrc\s*=\s*(?:\"([^\"]*)\"|'([^']*)'|([^\s>]+))", re.I
)
_SVG_FONT_FACE = re.compile(r"@font-face\s*\{[^}]*\}", re.I | re.S)
_SVG_IMPORT = re.compile(
    r"@import\s+url\([^)]*\)\s*;?|@import\s+(?!url\b)[^;{}<\n]*;?", re.I
)
_SVG_SELF_CLOSING = re.compile(r"<svg\b[^>]*/>", re.I | re.S)
_SVG_URL = re.compile(r"url\(\s*(['\"]?)(.*?)\1\s*\)", re.I | re.S)
_SVG_STYLE_BLOCK = re.compile(
    r"(<style\b[^>]*>)(.*?)(</style\s*>)", re.I | re.S
)
_SVG_STYLE_ATTR = re.compile(r"(style\s*=\s*)(['\"])(.*?)\2", re.I | re.S)
_SVG_FONT_DECL = re.compile(r"(font-family\s*:\s*)([^;}]+)", re.I)
_SVG_FONT_ATTR = re.compile(
    r"(font-family\s*=\s*)(?:\"([^\"]*)\"|'([^']*)'|([^\s>]+))", re.I
)
_GENERIC_FONTS = {"serif", "sans-serif", "monospace", "cursive", "fantasy", "system-ui"}
_SERIF_FONTS = {
    "georgia",
    "times",
    "times new roman",
    "playfair display",
    "garamond",
    "merriweather",
    "book antiqua",
    "palatino",
}


def _is_external_reference(value: str) -> bool:
    """A fragment or data URI is local; every other URL leaves the document."""
    value = value.strip().lower()
    return bool(value) and not value.startswith(("#", "data:"))


def _attribute_value(match: re.Match[str]) -> str:
    """Return the first quoted or unquoted value from the last three groups."""
    for group in match.groups()[-3:]:
        if group is not None:
            return group
    return ""


def _generic_font_family(value: str) -> str:
    """Pick one generic family for a requested font list."""
    families = [part.strip().strip("'\"").lower() for part in value.split(",")]
    for family in families:
        if family in _GENERIC_FONTS:
            return family
    for family in families:
        if "mono" in family or family in {"courier", "consolas", "courier new"}:
            return "monospace"
        if "sans" in family:
            return "sans-serif"
        if family in _SERIF_FONTS or "serif" in family:
            return "serif"
    return "sans-serif"


def _rewrite_font_family(value: str, notes: list[str]) -> str:
    """Return the generic family and report a change."""
    generic = _generic_font_family(value)
    if value.strip().strip("'\"").lower() != generic:
        notes.append(f"font family '{value.strip()[:80]}' -> {generic}")
    return generic


async def svg_sanitize(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Remove external SVG references and map fonts to generic families."""
    svg = request.inputs.get("svg")
    if (
        not isinstance(svg, str)
        or "<svg" not in svg.lower()
        or (
            "</svg>" not in svg.lower()
            and _SVG_SELF_CLOSING.search(svg) is None
        )
    ):
        return _failed("svg.sanitize needs one complete SVG document.")

    notes: list[str] = []

    def drop_script(match: re.Match[str]) -> str:
        notes.append("removed a script element")
        return ""

    def drop_link(match: re.Match[str]) -> str:
        notes.append("removed a link element")
        return ""

    def drop_resource(match: re.Match[str]) -> str:
        tag = match.group(0)
        reference = _SVG_HREF.search(tag) or _SVG_SRC.search(tag)
        value = _attribute_value(reference) if reference is not None else ""
        if _is_external_reference(value):
            notes.append(f"removed external {match.group(1)} {value.strip()[:80]}")
            return ""
        return tag

    def drop_anchor(match: re.Match[str]) -> str:
        tag = match.group(0)
        href = _SVG_HREF.search(tag)
        value = _attribute_value(href) if href is not None else ""
        if _is_external_reference(value):
            notes.append(f"removed external link {value.strip()[:80]}")
            return match.group(1)
        return tag

    def drop_font_face(match: re.Match[str]) -> str:
        block = match.group(0)
        if any(
            _is_external_reference(reference.group(2))
            for reference in _SVG_URL.finditer(block)
        ):
            notes.append("removed @font-face with an external font URL")
            return ""
        return block

    def drop_import(match: re.Match[str]) -> str:
        notes.append(f"removed {match.group(0).strip()[:100]}")
        return ""

    def drop_external_url(match: re.Match[str]) -> str:
        value = match.group(2).strip()
        if not _is_external_reference(value):
            return match.group(0)
        notes.append(f"removed external url({value[:80]})")
        return "none"

    def rewrite_declarations(value: str) -> str:
        return _SVG_FONT_DECL.sub(
            lambda match: match.group(1)
            + _rewrite_font_family(match.group(2), notes),
            value,
        )

    def replace_style_block(match: re.Match[str]) -> str:
        return match.group(1) + rewrite_declarations(match.group(2)) + match.group(3)

    def replace_style_attr(match: re.Match[str]) -> str:
        quote = match.group(2)
        value = rewrite_declarations(match.group(3))
        return f"{match.group(1)}{quote}{value}{quote}"

    def replace_attribute_font(match: re.Match[str]) -> str:
        family = _rewrite_font_family(_attribute_value(match), notes)
        return f'{match.group(1)}"{family}"'

    sanitized = _SVG_SCRIPT.sub(drop_script, svg)
    sanitized = _SVG_SCRIPT_TAG.sub(drop_script, sanitized)
    sanitized = _SVG_LINK.sub(drop_link, sanitized)
    sanitized = _SVG_RESOURCE.sub(drop_resource, sanitized)
    sanitized = _SVG_ANCHOR.sub(drop_anchor, sanitized)
    sanitized = _SVG_FONT_FACE.sub(drop_font_face, sanitized)
    sanitized = _SVG_IMPORT.sub(drop_import, sanitized)
    sanitized = _SVG_URL.sub(drop_external_url, sanitized)
    sanitized = _SVG_STYLE_BLOCK.sub(replace_style_block, sanitized)
    sanitized = _SVG_STYLE_ATTR.sub(replace_style_attr, sanitized)
    sanitized = _SVG_FONT_ATTR.sub(replace_attribute_font, sanitized)

    return WorkflowStepResult(
        status="succeeded",
        outputs={
            request.output_name: sanitized,
            "replacements": {"items": notes},
        },
        diagnostics=notes,
    )


# ---------------------------------------------------------------------------
# Export
# ---------------------------------------------------------------------------

_SAFE_FILE_NAME = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,119}$")


def _artifact_value(reference: Any) -> dict[str, Any]:
    """The camelCase artifact object a binary output carries."""
    return {
        "artifactId": reference.artifact_id,
        "sha256": reference.sha256,
        "mediaType": reference.media_type,
        "path": reference.path,
        "byteLength": reference.byte_length,
    }


async def export_package(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Copy the rendered video and write the export manifest beside it."""
    video = request.inputs.get("video")
    if not isinstance(video, dict):
        return _failed("export.package needs a video artifact reference.")
    artifact_id = video.get("artifactId")
    if not isinstance(artifact_id, str) or not artifact_id:
        return _failed("export.package needs a video artifact id.")

    try:
        data = context.artifacts.path_for(artifact_id).read_bytes()
    except ArtifactError as exc:
        return _failed(f"The video artifact cannot be read: {exc}")
    except OSError as exc:
        return _failed(f"The video artifact cannot be read: {exc}")
    if not data:
        return _failed("The video artifact is empty.")

    try:
        video_stored = context.artifacts.put_bytes(data, "video/mp4")
        manifest: dict[str, Any] = {
            "schemaVersion": 1,
            "exportedAt": datetime.now(UTC).isoformat(),
            "workflowId": request.workflow_id,
            "workflowVersion": request.workflow_version,
            "runId": request.run_id,
            "stepId": request.step_id,
            "sourceArtifactId": artifact_id,
            "video": {
                "artifactId": video_stored.artifact_id,
                "sha256": video_stored.sha256,
                "mediaType": video_stored.media_type,
                "byteLength": video_stored.byte_length,
            },
        }
        file_name = request.configuration.get("fileName", "").strip()
        if file_name and _SAFE_FILE_NAME.fullmatch(file_name):
            manifest["fileName"] = file_name
        manifest_stored = context.artifacts.put_bytes(
            json.dumps(manifest, indent=2, ensure_ascii=False).encode("utf-8"),
            "application/json",
        )
    except ArtifactError as exc:
        return _failed(f"The export cannot be stored: {exc}")

    return WorkflowStepResult(
        status="succeeded",
        outputs={
            "video": _artifact_value(video_stored),
            "manifest": _artifact_value(manifest_stored),
        },
    )


# ---------------------------------------------------------------------------
# Bundle
# ---------------------------------------------------------------------------

_BUNDLE_FILE_NAME = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$")


def _bundle_entries(documents: Any) -> tuple[list[tuple[str, str, str]], str | None]:
    """Collect the named text files a bundle may contain."""
    if not isinstance(documents, dict):
        return [], "bundle.package needs a document set object."
    files = documents.get("files")
    if not isinstance(files, list) or not files:
        return [], "The document set needs a non-empty 'files' array."

    entries: list[tuple[str, str, str]] = []
    seen: set[str] = set()
    for index, item in enumerate(files):
        if not isinstance(item, dict):
            return [], f"Document file {index} is not an object."
        name = str(item.get("name") or "").strip()
        media_type = str(item.get("mediaType") or "text/markdown").strip().lower()
        text = item.get("text")
        if not _BUNDLE_FILE_NAME.fullmatch(name):
            return [], (
                f"Document file {index} needs a safe name of letters, digits, "
                "dots, dashes or underscores."
            )
        if name.lower() == "manifest.json":
            return [], "The name 'manifest.json' is reserved for the bundle manifest."
        if name.lower() in seen:
            return [], f"Document name '{name}' is used more than once."
        if "/" not in media_type:
            return [], f"Document '{name}' needs a media type."
        if not isinstance(text, str) or not text.strip():
            return [], f"Document '{name}' has no text."
        seen.add(name.lower())
        entries.append((name, media_type, text))
    return entries, None


async def bundle_package(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Write named text files, an optional README and cover, and a manifest into one zip."""
    entries, error = _bundle_entries(request.inputs.get("documents"))
    if error is not None:
        return _failed(error)

    names = {name.lower() for name, _, _ in entries}
    readme = request.inputs.get("readme")
    if readme is not None:
        if not isinstance(readme, str) or not readme.strip():
            return _failed("README text must be non-empty when supplied.")
        if "readme.md" in names:
            return _failed("The document set already contains README.md.")
        names.add("readme.md")
        entries.append(("README.md", "text/markdown", readme))

    cover = request.inputs.get("cover")
    if cover is not None:
        if not isinstance(cover, str) or not cover.strip():
            return _failed("Cover markup must be non-empty when supplied.")
        if "cover.svg" in names:
            return _failed("The document set already contains cover.svg.")
        names.add("cover.svg")
        entries.append(("cover.svg", "image/svg+xml", cover))

    manifest_files = [
        {
            "name": name,
            "mediaType": media_type,
            "sha256": hashlib.sha256(text.encode("utf-8")).hexdigest(),
            "byteLength": len(text.encode("utf-8")),
        }
        for name, media_type, text in entries
    ]
    manifest: dict[str, Any] = {
        "schemaVersion": 1,
        "createdAt": datetime.now(UTC).isoformat(),
        "workflowId": request.workflow_id,
        "workflowVersion": request.workflow_version,
        "runId": request.run_id,
        "stepId": request.step_id,
        # Content files only. The manifest itself is not counted.
        "fileCount": len(entries),
        "files": manifest_files,
    }
    file_name = request.configuration.get("fileName", "").strip()
    if file_name:
        if not _BUNDLE_FILE_NAME.fullmatch(file_name):
            return _failed("fileName must be a safe archive file name.")
        manifest["fileName"] = file_name

    archive = io.BytesIO()
    try:
        with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as bundle:
            for name, _, text in entries:
                bundle.writestr(name, text.encode("utf-8"))
            bundle.writestr(
                "manifest.json",
                json.dumps(manifest, indent=2, ensure_ascii=False).encode("utf-8"),
            )
        stored = context.artifacts.put_bytes(archive.getvalue(), "application/zip")
        manifest_stored = context.artifacts.put_bytes(
            json.dumps(manifest, indent=2, ensure_ascii=False).encode("utf-8"),
            "application/json",
        )
    except ArtifactError as exc:
        return _failed(f"The bundle cannot be stored: {exc}")

    return WorkflowStepResult(
        status="succeeded",
        outputs={
            "bundle": _artifact_value(stored),
            "manifest": _artifact_value(manifest_stored),
        },
    )


# ---------------------------------------------------------------------------
# Approval
# ---------------------------------------------------------------------------


async def human_approval(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """The host owns the pause; this keeps the runtime contract complete."""
    return WorkflowStepResult(status="waiting_for_approval")


HANDLERS = {
    "text.generate@1.0.0": text_generate,
    "plan.generate@1.0.0": plan_generate,
    "text.review@1.0.0": text_review,
    "text.review@1.1.0": text_review,
    "text.validate@1.0.0": text_validate,
    "template.render@1.0.0": template_render,
    "foreach.generate@1.1.0": foreach_generate,
    "data.select@1.0.0": data_select,
    "data.collect@1.0.0": data_collect,
    "data.merge@1.0.0": data_merge,
    "shots.plan@1.0.0": shots_plan,
    "media.generate@1.0.0": media_generate,
    "timeline.build@1.0.0": timeline_build,
    "timeline.render@1.0.0": timeline_render,
    "svg.sanitize@1.0.0": svg_sanitize,
    "export.package@1.0.0": export_package,
    "bundle.package@1.0.0": bundle_package,
    "human.approval@1.0.0": human_approval,
}


__all__ = ["HANDLERS", "StepContext"]
