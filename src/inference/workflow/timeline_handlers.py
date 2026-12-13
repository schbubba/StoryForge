"""Timeline-building step handler."""

from __future__ import annotations

from typing import Any

from .contracts import WorkflowStepRequest, WorkflowStepResult
from .step_support import StepContext
from .step_support import artifact_of as _artifact_of
from .step_support import failed as _failed
from .step_support import integer as _integer
from .step_support import number as _number
from .step_support import succeeded as _succeeded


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
