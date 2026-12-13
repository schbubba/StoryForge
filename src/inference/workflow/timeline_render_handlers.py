"""Timeline-rendering step handler."""

from __future__ import annotations

import asyncio
import shutil
import subprocess
import tempfile
from pathlib import Path
from typing import Any

from .contracts import WorkflowStepRequest, WorkflowStepResult
from .step_support import StepContext
from .step_support import failed as _failed
from .step_support import integer as _integer
from .step_support import succeeded as _succeeded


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
