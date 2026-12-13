"""Shot-planning step handler."""

from __future__ import annotations

import math
from typing import Any

from .contracts import WorkflowStepRequest, WorkflowStepResult
from .step_support import StepContext
from .step_support import failed as _failed
from .step_support import succeeded as _succeeded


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
