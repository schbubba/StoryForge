"""Deterministic episode assembly with ffmpeg.

The C# orchestrator writes a timeline that resolves every clip to a stored file
and an absolute time. This module validates that timeline, builds one ffmpeg
command, and writes an H.264/AAC MP4 plus an SRT sidecar. No model and no
network are involved; ffmpeg is the only external dependency.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import subprocess
import sys
import tempfile
from dataclasses import dataclass
from pathlib import Path
from typing import Any

AUDIO_RATE = 48_000
VIDEO_CODEC_ARGS = ["-c:v", "libx264", "-preset", "medium", "-crf", "20", "-pix_fmt", "yuv420p"]
AUDIO_CODEC_ARGS = ["-c:a", "aac", "-b:a", "192k", "-ar", str(AUDIO_RATE), "-ac", "2"]
DEFAULT_TIMEOUT_SECONDS = 1_800.0
TIMEOUT_ENV = "STORYFORGE_ASSEMBLY_TIMEOUT_SECONDS"
# The AAC encoder rejects the NaN samples loudnorm leaves in a silent mix.
DIGITAL_SILENCE_MARKER = "Input contains (near) NaN/+-Inf"


class AssemblyError(ValueError):
    """A timeline cannot be rendered as written."""


@dataclass(frozen=True)
class RenderResult:
    output: str
    duration_seconds: float
    frames: int
    video_streams: int
    audio_streams: int
    subtitle_streams: int

    def to_json(self) -> dict[str, Any]:
        return {
            "output": self.output,
            "durationSeconds": round(self.duration_seconds, 3),
            "frames": self.frames,
            "videoStreams": self.video_streams,
            "audioStreams": self.audio_streams,
            "subtitleStreams": self.subtitle_streams,
        }


def _number(value: Any, what: str) -> float:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise AssemblyError(f"{what} must be a number.")
    number = float(value)
    if not math.isfinite(number):
        raise AssemblyError(f"{what} must be finite.")
    return number


def _positive(value: Any, what: str) -> float:
    number = _number(value, what)
    if number <= 0:
        raise AssemblyError(f"{what} must be positive; it is {number}.")
    return number


def _require(entry: dict[str, Any], key: str, what: str) -> Any:
    if key not in entry:
        raise AssemblyError(f"{what} has no '{key}'.")
    return entry[key]


SVG_SUFFIXES = {".svg", ".svgz"}


def _require_decodable_still(path: Path, asset_id: str) -> None:
    """Reject formats ffmpeg cannot decode, naming the offending asset."""
    if path.suffix.lower() in SVG_SUFFIXES:
        raise AssemblyError(
            f"Asset '{asset_id}' is an SVG still ({path.name}); ffmpeg has no SVG "
            "decoder. Store the still as PNG or JPEG instead."
        )


def resolve_asset(project_root: Path, relative: str, asset_id: str) -> Path:
    """Resolve a timeline path inside the project and require it to exist."""
    if not isinstance(relative, str) or not relative.strip():
        raise AssemblyError(f"Asset '{asset_id}' has no path.")
    candidate = (project_root / relative.replace("\\", "/")).resolve()
    root = project_root.resolve()
    if root != candidate and root not in candidate.parents:
        raise AssemblyError(f"Asset '{asset_id}' points outside the project: {relative}.")
    if not candidate.is_file():
        raise AssemblyError(f"Asset '{asset_id}' is missing: {candidate}.")
    return candidate


@dataclass(frozen=True)
class Timeline:
    raw: dict[str, Any]
    video: list[dict[str, Any]]
    dialogue: list[dict[str, Any]]
    music: list[dict[str, Any]]
    effects: list[dict[str, Any]]
    subtitles: list[dict[str, Any]]
    fps: int
    width: int
    height: int
    duration: float
    loudness: float

    @classmethod
    def parse(cls, payload: dict[str, Any]) -> Timeline:
        if payload.get("version") != 1:
            raise AssemblyError(f"Unsupported timeline version {payload.get('version')!r}.")
        fps = int(_positive(payload.get("fps"), "fps"))
        if fps > 120:
            raise AssemblyError(f"fps must be at most 120; it is {fps}.")
        width = int(_positive(payload.get("width"), "width"))
        height = int(_positive(payload.get("height"), "height"))
        if width % 2 or height % 2:
            raise AssemblyError("Output width and height must be even.")
        duration = _positive(payload.get("durationSeconds"), "durationSeconds")
        loudness = _number(payload.get("loudnessLufs"), "loudnessLufs")
        if not -40 <= loudness <= -5:
            raise AssemblyError(f"loudnessLufs must be -40 to -5; it is {loudness}.")

        lists = {}
        for key in ("video", "dialogue", "music", "effects", "subtitles"):
            value = payload.get(key, [])
            if not isinstance(value, list):
                raise AssemblyError(f"'{key}' must be a list.")
            lists[key] = value

        timeline = cls(
            raw=payload,
            video=lists["video"],
            dialogue=lists["dialogue"],
            music=lists["music"],
            effects=lists["effects"],
            subtitles=lists["subtitles"],
            fps=fps,
            width=width,
            height=height,
            duration=duration,
            loudness=loudness,
        )
        timeline.validate()
        return timeline

    def validate(self) -> None:
        if not self.video:
            raise AssemblyError("The timeline has no video clips.")
        for clip in self.video:
            what = f"video shot '{clip.get('shotId')}'"
            if not str(clip.get("shotId") or "").strip():
                raise AssemblyError("A video clip has no shot id.")
            _require(clip, "assetId", what)
            _require(clip, "path", what)
            start = _number(_require(clip, "startSeconds", what), f"{what} start")
            length = _positive(_require(clip, "durationSeconds", what), f"{what} duration")
            if start < 0 or start + length > self.duration + 0.001:
                raise AssemblyError(f"{what} lies outside the episode.")
        for key in ("dialogue", "music", "effects"):
            for clip in getattr(self, key):
                clip_id = clip.get("lineId") or clip.get("cueId") or clip.get("placementId")
                what = f"{key} clip '{clip_id}'"
                _require(clip, "assetId", what)
                _require(clip, "path", what)
                start = _number(_require(clip, "startSeconds", what), f"{what} start")
                length = _positive(_require(clip, "durationSeconds", what), f"{what} duration")
                if start < 0 or start + length > self.duration + 0.001:
                    raise AssemblyError(f"{what} lies outside the episode.")
        for cue in self.subtitles:
            start = _number(_require(cue, "startSeconds", "subtitle"), "subtitle start")
            end = _number(_require(cue, "endSeconds", "subtitle"), "subtitle end")
            if end <= start:
                raise AssemblyError("A subtitle ends before it starts.")
            if end > self.duration + 0.001:
                raise AssemblyError("A subtitle lies outside the episode.")


def srt_timestamp(seconds: float) -> str:
    if seconds < 0:
        seconds = 0.0
    total_ms = int(round(seconds * 1000))
    hours, remainder = divmod(total_ms, 3_600_000)
    minutes, remainder = divmod(remainder, 60_000)
    secs, millis = divmod(remainder, 1000)
    return f"{hours:02d}:{minutes:02d}:{secs:02d},{millis:03d}"


def render_srt(cues: list[dict[str, Any]]) -> str:
    blocks = []
    for index, cue in enumerate(cues, start=1):
        text = str(cue.get("text") or "").replace("\r\n", "\n").strip()
        if not text:
            raise AssemblyError(f"Subtitle {index} has no text.")
        start = float(cue["startSeconds"])
        end = float(cue["endSeconds"])
        blocks.append(f"{index}\n{srt_timestamp(start)} --> {srt_timestamp(end)}\n{text}\n")
    return "\n".join(blocks)


def _audio_filter(clip: dict[str, Any], label: str) -> str:
    delay_ms = int(round(float(clip["startSeconds"]) * 1000))
    duration = float(clip["durationSeconds"])
    # Trim and pad to the exact clip length before delaying: trimming after
    # adelay would cut the delayed signal back to the clip length and erase it.
    parts = [
        f"atrim=0:{duration:.3f}",
        "asetpts=PTS-STARTPTS",
        f"apad=whole_dur={duration:.3f}",
        f"aresample={AUDIO_RATE}",
        "aformat=channel_layouts=stereo",
    ]
    if label == "effect":
        gain = _number(clip.get("gainDb", 0.0), "effect gain")
        pan = _number(clip.get("pan", 0.0), "effect pan")
        if not -1 <= pan <= 1:
            raise AssemblyError(f"Effect pan must be -1 to 1; it is {pan}.")
        if gain:
            parts.append(f"volume={gain}dB")
        if pan:
            parts.append(f"stereotools=balance_out={pan}")
    parts.append(f"adelay={delay_ms}|{delay_ms}")
    return ",".join(parts)


def duck_factor(ducking_db: float) -> float:
    """Linear gain applied to music while dialogue is present."""
    if not -30 <= ducking_db <= 0:
        raise AssemblyError(f"Ducking must be -30 to 0 dB; it is {ducking_db}.")
    return 10 ** (ducking_db / 20)


def _duck_expression(
    intervals: list[tuple[float, float]], ducking_db: float
) -> str | None:
    """Exact speech-keyed gain automation for one music clip."""
    factor = duck_factor(ducking_db)
    if factor >= 1.0 or not intervals:
        return None
    # Quote the expression so the commas inside gte()/lte() stay part of it;
    # ffmpeg's expression parser has no >= operator.
    condition = "+".join(
        f"gte(t,{start:.3f})*lte(t,{end:.3f})" for start, end in intervals
    )
    return f"volume='1+({factor - 1:.6f})*min(1,{condition})':eval=frame"


def _camera_filter(move: str, width: int, height: int, fps: int) -> str:
    """Map a shot camera move to a deterministic zoompan expression.

    Depth parallax is approximated by a single-layer zoom/pan in this slice.
    """
    normalized = (move or "static").strip().lower()
    centre_x = "iw/2-(iw/zoom/2)"
    centre_y = "ih/2-(ih/zoom/2)"
    common = f"d=1:s={width}x{height}:fps={fps}"
    if normalized in {"static", "wide", "none"}:
        return f"zoompan=z=1:x='{centre_x}':y='{centre_y}':{common}"
    if normalized in {"push in", "push-in", "zoom in", "slow push in"}:
        return (
            f"zoompan=z='min(zoom+0.0015,1.15)':x='{centre_x}':y='{centre_y}':{common}"
        )
    if normalized in {"pull out", "pull-out", "zoom out"}:
        return (
            f"zoompan=z='max(1.15-0.0015*on,1.0)':x='{centre_x}':y='{centre_y}':{common}"
        )
    if normalized in {"pan left", "pan-left"}:
        return (
            f"zoompan=z=1.1:x='(iw-iw/zoom)*(1-min(on/({fps}*8),1))':"
            f"y='{centre_y}':{common}"
        )
    if normalized in {"pan right", "pan-right"}:
        return (
            f"zoompan=z=1.1:x='(iw-iw/zoom)*min(on/({fps}*8),1)':"
            f"y='{centre_y}':{common}"
        )
    if normalized in {"tilt up", "tilt-up"}:
        return (
            f"zoompan=z=1.1:x='{centre_x}':"
            f"y='(ih-ih/zoom)*(1-min(on/({fps}*8),1))':{common}"
        )
    if normalized in {"tilt down", "tilt-down"}:
        return (
            f"zoompan=z=1.1:x='{centre_x}':"
            f"y='(ih-ih/zoom)*min(on/({fps}*8),1)':{common}"
        )
    if normalized == "handheld":
        return (
            f"zoompan=z='1.05+0.01*sin(on/3)':"
            f"x='{centre_x}+3*sin(on/2)':y='{centre_y}+2*cos(on/4)':{common}"
        )
    return f"zoompan=z=1:x='{centre_x}':y='{centre_y}':{common}"


def build_command(
    timeline: Timeline,
    project_root: Path,
    output: Path,
    srt_path: Path,
    *,
    normalize: bool = True,
) -> list[str]:
    """Build the complete ffmpeg command for a validated timeline."""
    args: list[str] = ["-hide_banner", "-y", "-fflags", "+bitexact", "-flags:v", "+bitexact"]
    inputs: list[dict[str, Any]] = []
    filters: list[str] = []
    video_labels: list[str] = []

    for index, clip in enumerate(timeline.video):
        path = resolve_asset(project_root, clip["path"], clip["assetId"])
        _require_decodable_still(path, clip["assetId"])
        duration = float(clip["durationSeconds"])
        args.extend([
            "-loop", "1", "-framerate", str(timeline.fps),
            "-t", f"{duration:.3f}", "-i", str(path),
        ])
        inputs.append(clip)
        input_index = len(inputs) - 1
        fade_length = min(0.25, duration / 2)
        fade = ""
        if clip.get("fadeIn"):
            fade += f",fade=t=in:st=0:d={fade_length:.3f}"
        if clip.get("fadeOut"):
            fade += f",fade=t=out:st={max(0.0, duration - fade_length):.3f}:d={fade_length:.3f}"
        camera = _camera_filter(
            str(clip.get("cameraMove", "static")),
            timeline.width,
            timeline.height,
            timeline.fps,
        )
        filters.append(
            f"[{input_index}:v]scale={timeline.width}:{timeline.height}:force_original_aspect_ratio=increase,"
            f"crop={timeline.width}:{timeline.height},setsar=1,fps={timeline.fps},"
            f"{camera},"
            f"trim=duration={duration:.3f},setpts=PTS-STARTPTS{fade}[v{index}]"
        )
        video_labels.append(f"[v{index}]")

    filters.append(
        "".join(video_labels) + f"concat=n={len(video_labels)}:v=1:a=0[vout]"
    )

    audio_inputs: list[tuple[str, dict[str, Any], str]] = []
    for clip in timeline.dialogue:
        path = resolve_asset(project_root, clip["path"], clip["assetId"])
        args.extend(["-i", str(path)])
        audio_inputs.append(("dialogue", clip, f"dline{len(audio_inputs)}"))
    for clip in timeline.music:
        path = resolve_asset(project_root, clip["path"], clip["assetId"])
        args.extend(["-i", str(path)])
        audio_inputs.append(("music", clip, f"music{len(audio_inputs)}"))
    for clip in timeline.effects:
        path = resolve_asset(project_root, clip["path"], clip["assetId"])
        args.extend(["-i", str(path)])
        audio_inputs.append(("effect", clip, f"sfx{len(audio_inputs)}"))

    effect_labels: list[str] = []
    dialogue_labels: list[str] = []
    music: list[tuple[str, float]] = []
    for offset, (kind, clip, tag) in enumerate(audio_inputs):
        input_index = len(timeline.video) + offset
        filters.append(f"[{input_index}:a]" + _audio_filter(clip, kind) + f"[{tag}]")
        if kind == "dialogue":
            dialogue_labels.append(f"[{tag}]")
        elif kind == "music":
            music.append((tag, float(clip.get("duckingDb", 0.0))))
        else:
            effect_labels.append(f"[{tag}]")

    voice_label: str | None = None
    if len(dialogue_labels) > 1:
        filters.append(
            "".join(dialogue_labels)
            + f"amix=inputs={len(dialogue_labels)}:duration=longest:normalize=0[voice]"
        )
        voice_label = "[voice]"
    elif dialogue_labels:
        voice_label = dialogue_labels[0]

    # Music ducks by the exact configured amount while any dialogue line is
    # speaking. This is gain automation keyed to speech, so the reduction does
    # not depend on a compressor threshold or program level.
    dialogue_intervals = sorted(
        (
            float(clip["startSeconds"]),
            float(clip["startSeconds"]) + float(clip["durationSeconds"]),
        )
        for clip in timeline.dialogue
    )
    music_labels: list[str] = []
    for tag, ducking in music:
        expression = _duck_expression(dialogue_intervals, ducking)
        if expression is None:
            music_labels.append(f"[{tag}]")
            continue
        filters.append(f"[{tag}]{expression}[duck{tag}]")
        music_labels.append(f"[duck{tag}]")

    mix = effect_labels + music_labels
    if voice_label is not None:
        mix.append(voice_label)
    loudness = (
        f"loudnorm=I={timeline.loudness}:TP=-1.5:LRA=11," if normalize else ""
    )
    if len(mix) > 1:
        filters.append(
            "".join(mix)
            + f"amix=inputs={len(mix)}:duration=longest:normalize=0,"
            + loudness
            + f"atrim=0:{timeline.duration:.3f},asetpts=PTS-STARTPTS[aout]"
        )
    elif mix:
        filters.append(
            mix[0]
            + loudness
            + f"atrim=0:{timeline.duration:.3f},asetpts=PTS-STARTPTS[aout]"
        )
    else:
        filters.append(
            f"anullsrc=channel_layout=stereo:sample_rate={AUDIO_RATE},"
            f"atrim=0:{timeline.duration:.3f}[aout]"
        )

    subtitle_input: int | None = None
    if timeline.subtitles:
        args.extend(["-i", str(srt_path)])
        subtitle_input = len(timeline.video) + len(audio_inputs)

    args.extend(["-filter_complex", ";".join(filters), "-map", "[vout]", "-map", "[aout]"])
    if subtitle_input is not None:
        args.extend(["-map", f"{subtitle_input}:s", "-c:s", "mov_text"])
        args.extend(["-metadata:s:s:0", "language=eng"])

    args.extend(VIDEO_CODEC_ARGS)
    args.extend(AUDIO_CODEC_ARGS)
    args.extend([
        "-r", str(timeline.fps),
        "-t", f"{timeline.duration:.3f}",
        "-movflags", "+faststart",
    ])
    args.append(str(output))
    return args


def resolve_timeout(value: float | None) -> float:
    """Return the per-call deadline: the argument, the environment, or the default."""
    if value is None:
        raw = os.environ.get(TIMEOUT_ENV)
        if raw is None or not raw.strip():
            return DEFAULT_TIMEOUT_SECONDS
        try:
            value = float(raw)
        except ValueError as error:
            raise AssemblyError(
                f"{TIMEOUT_ENV} must be a number of seconds; it is {raw!r}."
            ) from error
    timeout = _number(value, "timeout")
    if timeout <= 0:
        raise AssemblyError(f"timeout must be positive; it is {timeout}.")
    return timeout


def _run(
    command: list[str],
    *,
    run: Any,
    timeout: float,
    what: str,
) -> subprocess.CompletedProcess[str]:
    try:
        return run(command, capture_output=True, text=True, check=False, timeout=timeout)
    except subprocess.TimeoutExpired as error:
        raise AssemblyError(
            f"{what} did not finish within {timeout:g} seconds."
        ) from error


def _parse_probe(stdout: str) -> tuple[float, int, int, int, int]:
    try:
        payload = json.loads(stdout)
        if not isinstance(payload, dict):
            raise TypeError("the report is not an object")
        format_info = payload.get("format")
        if not isinstance(format_info, dict):
            raise TypeError("the report has no format object")
        streams = payload.get("streams")
        if not isinstance(streams, list):
            raise TypeError("the report has no streams list")
        for stream in streams:
            if not isinstance(stream, dict):
                raise TypeError("a stream is not an object")
        raw_duration = format_info.get("duration")
        if isinstance(raw_duration, bool):
            raise TypeError("the duration is a boolean")
        duration = float(raw_duration)
        frames = sum(
            int(stream.get("nb_read_frames") or 0)
            for stream in streams
            if stream.get("codec_type") == "video"
        )
        video = sum(1 for stream in streams if stream.get("codec_type") == "video")
        audio = sum(1 for stream in streams if stream.get("codec_type") == "audio")
        subtitles = sum(1 for stream in streams if stream.get("codec_type") == "subtitle")
    except (json.JSONDecodeError, TypeError, ValueError) as error:
        raise AssemblyError(
            f"ffprobe wrote output this renderer cannot read: {error}."
        ) from error
    if not math.isfinite(duration) or duration < 0:
        raise AssemblyError(f"ffprobe reported an invalid duration {duration!r}.")
    return duration, frames, video, audio, subtitles


def probe(
    path: Path,
    *,
    run: Any = subprocess.run,
    timeout: float | None = None,
) -> tuple[float, int, int, int, int]:
    """Return duration and stream counts using ffprobe."""
    timeout_seconds = resolve_timeout(timeout)
    command = [
        "ffprobe",
        "-v",
        "error",
        "-count_frames",
        "-print_format",
        "json",
        "-show_streams",
        "-show_format",
        str(path),
    ]
    completed = _run(command, run=run, timeout=timeout_seconds, what="ffprobe")
    if completed.returncode != 0:
        raise AssemblyError(f"ffprobe failed: {completed.stderr.strip()}")
    return _parse_probe(completed.stdout)


def _retry_failure(first_stderr: str, second: str) -> AssemblyError:
    return AssemblyError(
        "ffmpeg failed with and without loudness normalization: "
        f"{first_stderr.strip()} / {second.strip()}"
    )


def render(
    timeline_path: Path,
    project_root: Path,
    output: Path,
    *,
    run: Any = subprocess.run,
    timeout: float | None = None,
) -> RenderResult:
    timeout_seconds = resolve_timeout(timeout)
    if not timeline_path.is_file():
        raise AssemblyError(f"Timeline '{timeline_path}' is missing.")
    try:
        payload = json.loads(timeline_path.read_text(encoding="utf-8"))
    except json.JSONDecodeError as error:
        raise AssemblyError(f"Timeline '{timeline_path}' is not valid JSON.") from error

    timeline = Timeline.parse(payload)
    output.parent.mkdir(parents=True, exist_ok=True)
    srt_path = output.with_suffix(".srt")
    staged_handle, staged_name = tempfile.mkstemp(
        prefix=f".{output.stem}-", suffix=".srt", dir=output.parent
    )
    os.close(staged_handle)
    staged_srt = Path(staged_name)
    try:
        staged_srt.write_text(
            render_srt(timeline.subtitles), encoding="utf-8", newline="\n"
        )
        command = ["ffmpeg", *build_command(timeline, project_root, output, staged_srt)]
        completed = _run(command, run=run, timeout=timeout_seconds, what="ffmpeg")
        first_stderr = completed.stderr
        retried = False
        if completed.returncode != 0 and DIGITAL_SILENCE_MARKER in completed.stderr:
            # A digital-silence mix cannot be measured by loudnorm; render the same
            # graph without normalization rather than failing the episode.
            retried = True
            command = [
                "ffmpeg",
                *build_command(
                    timeline, project_root, output, staged_srt, normalize=False
                ),
            ]
            try:
                completed = _run(
                    command, run=run, timeout=timeout_seconds, what="ffmpeg"
                )
            except AssemblyError as error:
                raise _retry_failure(first_stderr, str(error)) from error
        if completed.returncode != 0:
            if retried:
                raise _retry_failure(first_stderr, completed.stderr)
            raise AssemblyError(f"ffmpeg failed: {completed.stderr.strip()}")
        if not output.is_file():
            raise AssemblyError(f"ffmpeg did not write '{output}'.")

        duration, frames, video, audio, subtitles = probe(
            output, run=run, timeout=timeout_seconds
        )
        staged_srt.replace(srt_path)
    finally:
        staged_srt.unlink(missing_ok=True)
    return RenderResult(
        output=str(output),
        duration_seconds=duration,
        frames=frames,
        video_streams=video,
        audio_streams=audio,
        subtitle_streams=subtitles,
    )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Render a StoryForge episode timeline.")
    parser.add_argument("--timeline", required=True)
    parser.add_argument("--project", required=True)
    parser.add_argument("--out", required=True)
    parser.add_argument("--json-out")
    parser.add_argument(
        "--timeout-seconds",
        type=float,
        help=(
            "Longest a single ffmpeg or ffprobe call may run. Defaults to "
            f"{TIMEOUT_ENV} or {DEFAULT_TIMEOUT_SECONDS:g}."
        ),
    )
    arguments = parser.parse_args(argv)
    try:
        result = render(
            Path(arguments.timeline).resolve(),
            Path(arguments.project).resolve(),
            Path(arguments.out).resolve(),
            timeout=arguments.timeout_seconds,
        )
    except AssemblyError as error:
        print(str(error), file=sys.stderr)
        return 3
    payload = json.dumps(result.to_json(), indent=2)
    if arguments.json_out:
        Path(arguments.json_out).write_text(payload + "\n", encoding="utf-8", newline="\n")
    print(payload)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
