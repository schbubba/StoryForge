from __future__ import annotations

import asyncio
import base64
import json
import math
import os
import shutil
import subprocess
import sys
import wave
from pathlib import Path

import pytest

from inference.contracts.media import MediaInput, MediaModality, MediaRequest
from inference.media import assembly
from inference.media.fakes import FakeImageEngine

FFMPEG = shutil.which("ffmpeg")
FFPROBE = shutil.which("ffprobe")
requires_ffmpeg = pytest.mark.skipif(
    not FFMPEG or not FFPROBE,
    reason="ffmpeg and ffprobe are required for assembly integration tests",
)


def make_still(path: Path, colour: str) -> None:
    subprocess.run(
        [
            FFMPEG,
            "-hide_banner",
            "-loglevel",
            "error",
            "-y",
            "-f",
            "lavfi",
            "-i",
            f"color=c={colour}:s=320x180",
            "-frames:v",
            "1",
            str(path),
        ],
        check=True,
    )


def make_wav(path: Path, seconds: float, frequency: float = 220.0) -> None:
    rate = 48_000
    frames = int(rate * seconds)
    with wave.open(str(path), "wb") as handle:
        handle.setnchannels(1)
        handle.setsampwidth(2)
        handle.setframerate(rate)
        samples = bytearray()
        for index in range(frames):
            value = int(0.2 * 32767 * math.sin(2 * math.pi * frequency * index / rate))
            samples.extend(value.to_bytes(2, "little", signed=True))
        handle.writeframes(bytes(samples))


def timeline_payload() -> dict:
    return {
        "version": 1,
        "scenePlanHash": "a" * 64,
        "shotPlanHash": "b" * 64,
        "fps": 10,
        "width": 320,
        "height": 180,
        "durationSeconds": 3.0,
        "frameCount": 30,
        "loudnessLufs": -16.0,
        "video": [
            {
                "shotId": "shot-scene-01-01",
                "sceneId": "scene-01",
                "assetId": "media-1",
                "path": "assets/still-1.png",
                "startSeconds": 0.0,
                "durationSeconds": 1.5,
                "cameraMove": "slow push in",
                "fadeIn": True,
                "fadeOut": False,
            },
            {
                "shotId": "shot-scene-01-02",
                "sceneId": "scene-01",
                "assetId": "media-2",
                "path": "assets/still-2.png",
                "startSeconds": 1.5,
                "durationSeconds": 1.5,
                "cameraMove": "static",
                "fadeIn": False,
                "fadeOut": True,
            },
        ],
        "dialogue": [
            {
                "lineId": "scene-01:line-01",
                "sceneId": "scene-01",
                "characterId": "mara",
                "text": "We should go.",
                "assetId": "media-3",
                "path": "assets/line.wav",
                "startSeconds": 0.5,
                "durationSeconds": 1.0,
            }
        ],
        "music": [
            {
                "cueId": "cue-scene-01",
                "sceneId": "scene-01",
                "assetId": "media-4",
                "path": "assets/music.wav",
                "startSeconds": 0.0,
                "durationSeconds": 3.0,
                "duckingDb": -12.0,
            }
        ],
        "effects": [
            {
                "placementId": "cue-scene-01:1",
                "sceneId": "scene-01",
                "effectId": "door",
                "assetId": "media-5",
                "path": "assets/door.wav",
                "startSeconds": 2.0,
                "durationSeconds": 0.5,
                "gainDb": -6.0,
                "pan": 0.3,
            }
        ],
        "subtitles": [
            {"startSeconds": 0.5, "endSeconds": 1.5, "text": "We should go."}
        ],
    }


def make_silent_wav(path: Path, seconds: float) -> None:
    rate = 48_000
    with wave.open(str(path), "wb") as handle:
        handle.setnchannels(1)
        handle.setsampwidth(2)
        handle.setframerate(rate)
        handle.writeframes(bytes(int(rate * seconds) * 2))


def decode_audio(path: Path) -> list[float]:
    import array

    wav = path.with_suffix(".decoded.wav")
    subprocess.run(
        [FFMPEG, "-hide_banner", "-loglevel", "error", "-y", "-i", str(path),
         "-ac", "1", "-ar", "48000", str(wav)],
        check=True,
    )
    with wave.open(str(wav), "rb") as handle:
        samples = array.array("h")
        samples.frombytes(handle.readframes(handle.getnframes()))
    return [sample / 32768.0 for sample in samples]


def rms(samples: list[float], start: float, end: float) -> float:
    rate = 48_000
    window = samples[int(start * rate): int(end * rate)]
    if not window:
        return 0.0
    return math.sqrt(sum(value * value for value in window) / len(window))


def db(value: float) -> float:
    return 20 * math.log10(max(value, 1e-9))


def prepare_project(root: Path) -> Path:
    assets = root / "assets"
    assets.mkdir()
    make_still(assets / "still-1.png", "red")
    make_still(assets / "still-2.png", "blue")
    make_wav(assets / "line.wav", 1.0, 300.0)
    make_wav(assets / "music.wav", 3.0, 110.0)
    make_wav(assets / "door.wav", 0.5, 700.0)
    timeline = root / "timeline.json"
    timeline.write_text(json.dumps(timeline_payload()), encoding="utf-8")
    return timeline


@requires_ffmpeg
def test_fake_image_png_renders_through_assembly(tmp_path: Path) -> None:
    root = tmp_path
    assets = root / "assets"
    assets.mkdir()
    engine = FakeImageEngine()

    async def still(seed: int) -> bytes:
        request = MediaRequest(
            modality=MediaModality.IMAGE,
            prompt="Mara waits at the switchboard.",
            inputs=[
                MediaInput(
                    artifact_id="episode-1:scene-1",
                    version=1,
                    artifact_type="scene",
                    content_hash="a" * 64,
                )
            ],
            engine="fake-image",
            seed=seed,
            width=320,
            height=180,
        )
        generated = await engine.generate(request)
        return base64.b64decode(generated[0].content_base64)

    for index, seed in enumerate((1, 2), start=1):
        (assets / f"still-{index}.png").write_bytes(asyncio.run(still(seed)))
    make_wav(assets / "line.wav", 1.0, 300.0)
    make_wav(assets / "music.wav", 3.0, 110.0)
    make_wav(assets / "door.wav", 0.5, 700.0)
    timeline = root / "timeline.json"
    timeline.write_text(json.dumps(timeline_payload()), encoding="utf-8")

    output = root / "episode.mp4"
    result = assembly.render(timeline, root, output)

    assert output.is_file()
    assert result.frames == 30
    assert result.video_streams == 1


def test_timeline_rejects_missing_asset(tmp_path: Path) -> None:
    payload = timeline_payload()
    payload["video"][0]["path"] = "assets/missing.png"
    with pytest.raises(assembly.AssemblyError, match="media-1"):
        assembly.Timeline.parse(payload)
        assembly.build_command(
            assembly.Timeline.parse(payload),
            tmp_path,
            tmp_path / "out.mp4",
            tmp_path / "out.srt",
        )


def test_srt_matches_dialogue_timing() -> None:
    text = assembly.render_srt(
        [{"startSeconds": 0.5, "endSeconds": 1.5, "text": "We should go."}]
    )
    assert "00:00:00,500 --> 00:00:01,500" in text
    assert text.strip().endswith("We should go.")


def test_ducking_factor_matches_requested_decibels() -> None:
    assert assembly.duck_factor(0.0) == 1.0
    assert assembly.duck_factor(-12.0) == pytest.approx(0.2512, abs=0.001)
    assert assembly.duck_factor(-6.0) > assembly.duck_factor(-12.0)
    with pytest.raises(assembly.AssemblyError):
        assembly.duck_factor(3)


@requires_ffmpeg
def test_filter_graph_ducks_music_by_exact_amount(tmp_path: Path) -> None:
    prepare_project(tmp_path)
    parsed = assembly.Timeline.parse(timeline_payload())
    command = assembly.build_command(
        parsed, tmp_path, tmp_path / "out.mp4", tmp_path / "out.srt"
    )
    graph = command[command.index("-filter_complex") + 1]
    assert "volume='1+(-0.748811)*min(1,gte(t,0.500)*lte(t,1.500))'" in graph
    assert "loudnorm=I=-16.0" in graph


@requires_ffmpeg
def test_render_produces_mp4_srt_and_streams(tmp_path: Path) -> None:
    timeline = prepare_project(tmp_path)
    output = tmp_path / "episode.mp4"

    result = assembly.render(timeline, tmp_path, output)

    assert output.is_file()
    assert result.video_streams == 1
    assert result.audio_streams == 1
    assert result.subtitle_streams == 1
    assert result.duration_seconds == pytest.approx(3.0, abs=0.2)
    assert result.frames == 30
    srt = output.with_suffix(".srt")
    assert srt.is_file()
    assert "We should go." in srt.read_text(encoding="utf-8")


@requires_ffmpeg
def test_render_hits_loudness_target_and_exact_frame_count(tmp_path: Path) -> None:
    timeline = prepare_project(tmp_path)
    output = tmp_path / "episode.mp4"
    assembly.render(timeline, tmp_path, output)

    measured = subprocess.run(
        [
            FFMPEG,
            "-hide_banner",
            "-nostats",
            "-i",
            str(output),
            "-af",
            "ebur128=framelog=quiet",
            "-f",
            "null",
            "-",
        ],
        capture_output=True,
        text=True,
        check=True,
    ).stderr
    integrated = [
        line for line in measured.splitlines() if "I:" in line and "LUFS" in line
    ]
    assert integrated, measured
    value = float(integrated[-1].split("I:")[1].split("LUFS")[0].strip())
    assert abs(value - (-16.0)) <= 1.0, measured

    counted = subprocess.run(
        [
            FFPROBE,
            "-v",
            "error",
            "-select_streams",
            "v:0",
            "-count_frames",
            "-show_entries",
            "stream=nb_read_frames",
            "-of",
            "csv=p=0",
            str(output),
        ],
        capture_output=True,
        text=True,
        check=True,
    ).stdout.strip()
    assert int(counted) == 30


@requires_ffmpeg
def test_render_is_deterministic_in_timeline_and_frames(tmp_path: Path) -> None:
    prepare_project(tmp_path)
    parsed = assembly.Timeline.parse(timeline_payload())
    command_one = assembly.build_command(
        parsed, tmp_path, tmp_path / "one.mp4", tmp_path / "one.srt"
    )
    command_two = assembly.build_command(
        parsed, tmp_path, tmp_path / "two.mp4", tmp_path / "two.srt"
    )
    assert command_one[command_one.index("-filter_complex") + 1] == (
        command_two[command_two.index("-filter_complex") + 1]
    )
    assert parsed.duration * parsed.fps == pytest.approx(parsed.raw["frameCount"])


def single_shot_payload(duration: float = 2.0) -> dict:
    return {
        "version": 1,
        "scenePlanHash": "a" * 64,
        "shotPlanHash": "b" * 64,
        "fps": 10,
        "width": 320,
        "height": 180,
        "durationSeconds": duration,
        "frameCount": int(duration * 10),
        "loudnessLufs": -16.0,
        "video": [
            {
                "shotId": "shot-scene-01-01",
                "sceneId": "scene-01",
                "assetId": "media-1",
                "path": "assets/still-1.png",
                "startSeconds": 0.0,
                "durationSeconds": duration,
                "cameraMove": "static",
                "fadeIn": False,
                "fadeOut": False,
            }
        ],
        "dialogue": [],
        "music": [],
        "effects": [],
        "subtitles": [],
    }


def prepare_single_shot(root: Path, duration: float = 2.0) -> Path:
    assets = root / "assets"
    assets.mkdir()
    make_still(assets / "still-1.png", "red")
    make_wav(assets / "line.wav", 1.0, 300.0)
    make_silent_wav(assets / "silent.wav", 1.0)
    make_wav(assets / "music.wav", 3.0, 110.0)
    make_wav(assets / "door.wav", 0.5, 700.0)
    timeline = root / "timeline.json"
    timeline.write_text(json.dumps(single_shot_payload(duration)), encoding="utf-8")
    return timeline


@requires_ffmpeg
def test_effect_after_delay_is_audible_at_its_placement(tmp_path: Path) -> None:
    timeline = prepare_single_shot(tmp_path)
    payload = json.loads(timeline.read_text(encoding="utf-8"))
    payload["effects"] = [
        {
            "placementId": "cue-scene-01:1",
            "sceneId": "scene-01",
            "effectId": "door",
            "assetId": "media-5",
            "path": "assets/door.wav",
            "startSeconds": 1.0,
            "durationSeconds": 0.5,
            "gainDb": 0.0,
            "pan": 0.0,
        }
    ]
    timeline.write_text(json.dumps(payload), encoding="utf-8")
    output = tmp_path / "effect.mp4"
    assembly.render(timeline, tmp_path, output)
    samples = decode_audio(output)
    assert rms(samples, 0.0, 0.8) < 0.002
    assert rms(samples, 1.05, 1.45) > 0.01


@requires_ffmpeg
def test_dialogue_is_not_truncated_after_placement(tmp_path: Path) -> None:
    timeline = prepare_single_shot(tmp_path)
    payload = json.loads(timeline.read_text(encoding="utf-8"))
    payload["dialogue"] = [
        {
            "lineId": "scene-01:line-01",
            "sceneId": "scene-01",
            "characterId": "mara",
            "text": "We should go.",
            "assetId": "media-3",
            "path": "assets/line.wav",
            "startSeconds": 0.5,
            "durationSeconds": 1.0,
        }
    ]
    payload["subtitles"] = [
        {"startSeconds": 0.5, "endSeconds": 1.5, "text": "We should go."}
    ]
    timeline.write_text(json.dumps(payload), encoding="utf-8")
    output = tmp_path / "line.mp4"
    assembly.render(timeline, tmp_path, output)
    samples = decode_audio(output)
    assert rms(samples, 0.0, 0.4) < 0.002
    assert rms(samples, 0.6, 1.4) > 0.01
    assert rms(samples, 1.35, 1.48) > 0.01


@requires_ffmpeg
def test_silent_timeline_renders_silent_audio(tmp_path: Path) -> None:
    timeline = prepare_single_shot(tmp_path)
    output = tmp_path / "silent.mp4"
    result = assembly.render(timeline, tmp_path, output)
    assert result.audio_streams == 1
    samples = decode_audio(output)
    assert max(abs(value) for value in samples) < 0.0001


@requires_ffmpeg
def test_silent_music_retries_without_loudness_normalization(tmp_path: Path) -> None:
    assets = tmp_path / "assets"
    assets.mkdir()
    make_still(assets / "still-1.png", "red")
    make_silent_wav(assets / "silent.wav", 2.0)
    payload = single_shot_payload(duration=2.0)
    payload["music"] = [
        {
            "cueId": "cue-1",
            "sceneId": "scene-01",
            "assetId": "media-music",
            "path": "assets/silent.wav",
            "startSeconds": 0.0,
            "durationSeconds": 2.0,
            "duckingDb": -12.0,
        }
    ]
    timeline = tmp_path / "timeline.json"
    timeline.write_text(json.dumps(payload), encoding="utf-8")
    output = tmp_path / "silent-music.mp4"

    result = assembly.render(timeline, tmp_path, output)

    assert output.is_file()
    assert result.audio_streams == 1
    assert output.with_suffix(".srt").is_file()


@requires_ffmpeg
def test_music_ducks_by_measured_amount_under_dialogue(tmp_path: Path) -> None:
    timeline = prepare_single_shot(tmp_path, duration=3.0)
    payload = json.loads(timeline.read_text(encoding="utf-8"))
    payload["dialogue"] = [
        {
            "lineId": "scene-01:line-01",
            "sceneId": "scene-01",
            "characterId": "mara",
            "text": "...",
            "assetId": "media-3",
            "path": "assets/silent.wav",
            "startSeconds": 0.5,
            "durationSeconds": 1.0,
        }
    ]
    payload["music"] = [
        {
            "cueId": "cue-scene-01",
            "sceneId": "scene-01",
            "assetId": "media-4",
            "path": "assets/music.wav",
            "startSeconds": 0.0,
            "durationSeconds": 3.0,
            "duckingDb": -12.0,
        }
    ]
    timeline.write_text(json.dumps(payload), encoding="utf-8")
    output = tmp_path / "duck.mp4"
    assembly.render(timeline, tmp_path, output)
    samples = decode_audio(output)
    ducked = rms(samples, 0.65, 1.35)
    open_level = rms(samples, 2.0, 2.8)
    assert db(open_level) - db(ducked) == pytest.approx(12.0, abs=1.0)


@requires_ffmpeg
def test_camera_moves_produce_distinct_filters(tmp_path: Path) -> None:
    prepare_single_shot(tmp_path)
    static = single_shot_payload()
    pan = single_shot_payload()
    pan["video"][0]["cameraMove"] = "pan left"
    static_graph = assembly.build_command(
        assembly.Timeline.parse(static), tmp_path, tmp_path / "a.mp4", tmp_path / "a.srt"
    )
    pan_graph = assembly.build_command(
        assembly.Timeline.parse(pan), tmp_path, tmp_path / "b.mp4", tmp_path / "b.srt"
    )
    static_filter = static_graph[static_graph.index("-filter_complex") + 1]
    pan_filter = pan_graph[pan_graph.index("-filter_complex") + 1]
    assert static_filter != pan_filter
    assert "zoompan=z=1:" in static_filter
    assert "zoompan=z=1.1:" in pan_filter


@requires_ffmpeg
def test_renderer_reports_measured_frames_not_requested(tmp_path: Path) -> None:
    timeline = prepare_single_shot(tmp_path)
    payload = json.loads(timeline.read_text(encoding="utf-8"))
    payload["frameCount"] = 999
    timeline.write_text(json.dumps(payload), encoding="utf-8")
    result = assembly.render(timeline, tmp_path, tmp_path / "frames.mp4")
    assert result.frames == 20


@requires_ffmpeg
def test_cli_renders_timeline_end_to_end(tmp_path: Path) -> None:
    timeline = prepare_single_shot(tmp_path)
    output = tmp_path / "cli.mp4"
    environment = dict(os.environ)
    environment["PYTHONPATH"] = str(Path(__file__).resolve().parents[2] / "src")
    completed = subprocess.run(
        [
            sys.executable,
            "-m",
            "inference.media.assembly",
            "--timeline",
            str(timeline),
            "--project",
            str(tmp_path),
            "--out",
            str(output),
        ],
        capture_output=True,
        text=True,
        env=environment,
        check=False,
    )
    assert completed.returncode == 0, completed.stderr
    receipt = json.loads(completed.stdout)
    assert receipt["frames"] == 20
    assert receipt["audioStreams"] == 1
    assert output.is_file()


def test_cli_passes_its_timeout_to_render(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    timeline = minimal_render_timeline(tmp_path)
    output = tmp_path / "episode.mp4"
    seen: dict[str, object] = {}

    def fake_render(timeline_path: Path, project_root: Path, out: Path, *, timeout):
        seen["timeout"] = timeout
        return assembly.RenderResult(str(out), 1.0, 10, 1, 1, 0)

    monkeypatch.setattr(assembly, "render", fake_render)
    code = assembly.main(
        [
            "--timeline",
            str(timeline),
            "--project",
            str(tmp_path),
            "--out",
            str(output),
            "--timeout-seconds",
            "9",
        ]
    )

    assert code == 0
    assert seen["timeout"] == 9


def test_svg_still_is_rejected_with_its_asset_id(tmp_path: Path) -> None:
    payload = single_shot_payload(duration=1.0)
    payload["video"][0]["assetId"] = "media-svg"
    payload["video"][0]["path"] = "assets/still.svg"
    assets = tmp_path / "assets"
    assets.mkdir()
    (assets / "still.svg").write_text(
        '<svg xmlns="http://www.w3.org/2000/svg"></svg>', encoding="utf-8"
    )

    with pytest.raises(assembly.AssemblyError) as caught:
        assembly.build_command(
            assembly.Timeline.parse(payload),
            tmp_path,
            tmp_path / "out.mp4",
            tmp_path / "out.srt",
        )

    message = str(caught.value)
    assert "media-svg" in message
    assert "SVG" in message
    assert "PNG" in message


def minimal_render_timeline(root: Path, *, with_subtitles: bool = True) -> Path:
    stills = root / "stills"
    stills.mkdir()
    (stills / "still.png").write_bytes(b"the fake ffmpeg run never decodes this")
    (root / "music.wav").write_bytes(b"the fake ffmpeg run never decodes this")
    payload = single_shot_payload(duration=1.0)
    payload["video"][0]["path"] = "stills/still.png"
    payload["music"] = [
        {
            "cueId": "cue-1",
            "sceneId": "scene-01",
            "assetId": "media-music",
            "path": "music.wav",
            "startSeconds": 0.0,
            "durationSeconds": 1.0,
            "duckingDb": -12.0,
        }
    ]
    payload["subtitles"] = (
        [{"startSeconds": 0.0, "endSeconds": 1.0, "text": "We should go."}]
        if with_subtitles
        else []
    )
    timeline = root / "timeline.json"
    timeline.write_text(json.dumps(payload), encoding="utf-8")
    return timeline


PROBE_OK = json.dumps(
    {
        "format": {"duration": "1.0"},
        "streams": [
            {"codec_type": "video", "nb_read_frames": "10"},
            {"codec_type": "audio"},
        ],
    }
)


def completed(
    command: list[str], returncode: int = 0, stdout: str = "", stderr: str = ""
) -> subprocess.CompletedProcess[str]:
    return subprocess.CompletedProcess(command, returncode, stdout, stderr)


def test_render_passes_the_timeout_to_ffmpeg_and_ffprobe(tmp_path: Path) -> None:
    timeline = minimal_render_timeline(tmp_path)
    output = tmp_path / "episode.mp4"
    calls: list[tuple[str, dict]] = []

    def run(command: list[str], **options: object):
        calls.append((command[0], options))
        if command[0] == "ffprobe":
            return completed(command, stdout=PROBE_OK)
        output.write_bytes(b"mp4")
        return completed(command)

    assembly.render(timeline, tmp_path, output, run=run, timeout=12)

    assert [name for name, _ in calls] == ["ffmpeg", "ffprobe"]
    assert [options["timeout"] for _, options in calls] == [12, 12]


def test_render_reads_the_timeout_from_the_environment(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setenv(assembly.TIMEOUT_ENV, "7.5")
    timeline = minimal_render_timeline(tmp_path)
    output = tmp_path / "episode.mp4"
    timeouts = []

    def run(command: list[str], **options: object):
        timeouts.append(options["timeout"])
        if command[0] == "ffprobe":
            return completed(command, stdout=PROBE_OK)
        output.write_bytes(b"mp4")
        return completed(command)

    assembly.render(timeline, tmp_path, output, run=run)

    assert timeouts == [7.5, 7.5]


def test_a_malformed_timeout_setting_is_an_assembly_error(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setenv(assembly.TIMEOUT_ENV, "soon")
    timeline = minimal_render_timeline(tmp_path)

    with pytest.raises(assembly.AssemblyError, match=assembly.TIMEOUT_ENV):
        assembly.render(
            timeline, tmp_path, tmp_path / "episode.mp4", run=lambda *a, **k: None
        )
    with pytest.raises(assembly.AssemblyError, match="positive"):
        assembly.render(
            timeline, tmp_path, tmp_path / "episode.mp4", run=lambda *a, **k: None, timeout=0
        )


def test_ffmpeg_timeout_is_an_assembly_error(tmp_path: Path) -> None:
    timeline = minimal_render_timeline(tmp_path)

    def run(command: list[str], **options: object):
        raise subprocess.TimeoutExpired(command, options.get("timeout", 0))

    with pytest.raises(assembly.AssemblyError, match="did not finish within 5 seconds"):
        assembly.render(timeline, tmp_path, tmp_path / "episode.mp4", run=run, timeout=5)


def test_ffprobe_timeout_is_an_assembly_error(tmp_path: Path) -> None:
    def run(command: list[str], **options: object):
        raise subprocess.TimeoutExpired(command, options.get("timeout", 0))

    with pytest.raises(assembly.AssemblyError, match="ffprobe did not finish"):
        assembly.probe(tmp_path / "out.mp4", run=run, timeout=5)


def test_probe_rejects_a_non_positive_timeout(tmp_path: Path) -> None:
    with pytest.raises(assembly.AssemblyError, match="positive"):
        assembly.probe(tmp_path / "out.mp4", timeout=0)


@pytest.mark.parametrize(
    "stdout",
    [
        "not json",
        json.dumps([]),
        json.dumps({"format": {}, "streams": []}),
        json.dumps({"format": {"duration": "soon"}, "streams": []}),
        json.dumps({"format": {"duration": "NaN"}, "streams": []}),
        json.dumps({"format": {"duration": True}, "streams": []}),
        json.dumps(
            {
                "format": {"duration": "1.0"},
                "streams": [{"codec_type": "video", "nb_read_frames": "N/A"}],
            }
        ),
    ],
)
def test_probe_wraps_malformed_output_in_assembly_error(
    tmp_path: Path, stdout: str
) -> None:
    def run(command: list[str], **options: object):
        return completed(command, stdout=stdout)

    with pytest.raises(assembly.AssemblyError):
        assembly.probe(tmp_path / "out.mp4", run=run, timeout=5)


def test_probe_parses_a_valid_report(tmp_path: Path) -> None:
    def run(command: list[str], **options: object):
        return completed(command, stdout=PROBE_OK)

    assert assembly.probe(tmp_path / "out.mp4", run=run, timeout=5) == (
        1.0,
        10,
        1,
        1,
        0,
    )


def test_failed_render_keeps_the_previous_srt(tmp_path: Path) -> None:
    timeline = minimal_render_timeline(tmp_path)
    output = tmp_path / "episode.mp4"
    srt = output.with_suffix(".srt")
    srt.write_text("previous subtitles\n", encoding="utf-8")

    def run(command: list[str], **options: object):
        return completed(command, returncode=1, stderr="boom")

    with pytest.raises(assembly.AssemblyError, match="boom"):
        assembly.render(timeline, tmp_path, output, run=run)

    assert srt.read_text(encoding="utf-8") == "previous subtitles\n"
    assert sorted(path.name for path in tmp_path.iterdir() if path.suffix == ".srt") == [
        "episode.srt"
    ]


def test_failed_render_writes_no_new_srt(tmp_path: Path) -> None:
    timeline = minimal_render_timeline(tmp_path)
    output = tmp_path / "episode.mp4"

    def run(command: list[str], **options: object):
        return completed(command, returncode=1, stderr="boom")

    with pytest.raises(assembly.AssemblyError):
        assembly.render(timeline, tmp_path, output, run=run)

    assert not output.with_suffix(".srt").exists()
    assert not [path for path in tmp_path.iterdir() if path.suffix == ".srt"]


def test_an_unrelated_ffmpeg_failure_is_not_retried(tmp_path: Path) -> None:
    timeline = minimal_render_timeline(tmp_path)
    calls: list[list[str]] = []

    def run(command: list[str], **options: object):
        calls.append(command)
        return completed(
            command,
            returncode=1,
            stderr="[aac] Invalid argument while reading NaN samples",
        )

    with pytest.raises(assembly.AssemblyError):
        assembly.render(timeline, tmp_path, tmp_path / "episode.mp4", run=run)

    assert len(calls) == 1


def test_digital_silence_retries_without_normalization(tmp_path: Path) -> None:
    timeline = minimal_render_timeline(tmp_path)
    output = tmp_path / "episode.mp4"
    calls: list[list[str]] = []

    def run(command: list[str], **options: object):
        calls.append(command)
        if command[0] == "ffprobe":
            return completed(command, stdout=PROBE_OK)
        if len(calls) == 1:
            return completed(
                command,
                returncode=1,
                stderr="[aac @ 0x0] Input contains (near) NaN/+-Inf\nConversion failed!",
            )
        output.write_bytes(b"mp4")
        return completed(command)

    assembly.render(timeline, tmp_path, output, run=run)

    ffmpeg_calls = [command for command in calls if command[0] == "ffmpeg"]
    assert len(ffmpeg_calls) == 2
    assert "loudnorm=" in " ".join(ffmpeg_calls[0])
    assert "loudnorm=" not in " ".join(ffmpeg_calls[1])


@pytest.mark.parametrize("second_attempt_times_out", [False, True])
def test_a_failed_retry_keeps_the_original_stderr(
    tmp_path: Path, second_attempt_times_out: bool
) -> None:
    timeline = minimal_render_timeline(tmp_path)
    attempts: list[list[str]] = []

    def run(command: list[str], **options: object):
        attempts.append(command)
        if len(attempts) == 1:
            return completed(
                command,
                returncode=1,
                stderr="first failure: Input contains (near) NaN/+-Inf",
            )
        if second_attempt_times_out:
            raise subprocess.TimeoutExpired(command, options.get("timeout", 0))
        return completed(command, returncode=1, stderr="second failure: disk full")

    with pytest.raises(assembly.AssemblyError) as caught:
        assembly.render(
            timeline, tmp_path, tmp_path / "episode.mp4", run=run, timeout=5
        )

    message = str(caught.value)
    assert "first failure" in message
    if second_attempt_times_out:
        assert "did not finish within 5 seconds" in message
    else:
        assert "second failure" in message
