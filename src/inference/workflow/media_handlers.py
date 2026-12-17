"""Media-generation step handler."""

from __future__ import annotations

import base64
from typing import Any

from ..contracts.exceptions import InferenceError
from ..contracts.media import MediaInput, MediaModality, MediaRequest
from ..contracts.models import new_request_id
from .contracts import WorkflowStepRequest, WorkflowStepResult
from .step_support import StepContext, failed_from_error
from .step_support import artifact_of as _artifact_of
from .step_support import failed as _failed
from .step_support import integer as _integer
from .step_support import number as _number
from .step_support import succeeded as _succeeded

_MODALITIES = {modality.value for modality in MediaModality}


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
            return failed_from_error(
                exc,
                request,
                request_id=media_request.request_id,
            )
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
