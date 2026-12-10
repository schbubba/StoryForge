"""Music cue engine tests: deterministic loops, moods and loudness target."""

from __future__ import annotations

import asyncio
import base64
import sys
import threading
import time
import types
from concurrent.futures import ThreadPoolExecutor

import pytest

from inference.contracts.exceptions import ConfigurationError, InvalidRequestError
from inference.contracts.media import MediaInput, MediaModality, MediaRequest
from inference.media import FakeMusicEngine, MediaEngine, default_media_engines
from inference.media.music import (
    AceStepMusicEngine,
    acestep_available,
    parse_music_parameters,
    render_cue_wav,
)
from inference.media.speech import pcm16_samples, rms_dbfs

HASH = "b" * 64


def music_request(**overrides) -> MediaRequest:
    values: dict = {
        "modality": MediaModality.MUSIC,
        "prompt": "tense cue under the switchboard scene",
        "inputs": [
            MediaInput(
                artifact_id="episode-1:scene-1",
                version=1,
                artifact_type="scene",
                content_hash=HASH,
            )
        ],
        "engine": "fake-music",
    }
    values.update(overrides)
    return MediaRequest(**values)


def generated(request: MediaRequest):
    artifact = asyncio.run(FakeMusicEngine().generate(request))[0]
    return artifact, base64.b64decode(artifact.content_base64)


def test_music_loops_and_trims_to_the_exact_requested_duration():
    for seconds in (0.5, 2.0, 8.0, 17.25):
        artifact, content = generated(music_request(duration_seconds=seconds))
        samples, rate = pcm16_samples(content)
        assert rate == 22_050
        assert len(samples) / rate == pytest.approx(seconds, abs=1 / rate)
        assert artifact.duration_seconds == pytest.approx(seconds)


def test_music_is_deterministic_and_mood_changes_the_audio():
    first = generated(
        music_request(duration_seconds=4.0, parameters={"mood": "tense"})
    )[1]
    second = generated(
        music_request(duration_seconds=4.0, parameters={"mood": "tense"})
    )[1]
    other = generated(
        music_request(duration_seconds=4.0, parameters={"mood": "hopeful"})
    )[1]

    assert first == second
    assert first != other


def test_music_normalizes_to_the_requested_level():
    artifact, content = generated(
        music_request(
            duration_seconds=3.0,
            parameters={"mood": "calm", "target_level_dbfs": "-23"},
        )
    )
    samples, _ = pcm16_samples(content)
    assert rms_dbfs(samples) == pytest.approx(-23.0, abs=0.5)
    assert artifact.artifact_type.value == "audio"


@pytest.mark.parametrize(
    ("parameters", "duration"),
    [
        ({"mood": "battle"}, None),
        ({"target_level_dbfs": "-1"}, None),
        ({}, 0.1),
    ],
)
def test_music_rejects_invalid_parameters(parameters, duration):
    with pytest.raises(InvalidRequestError):
        asyncio.run(
            FakeMusicEngine().generate(
                music_request(parameters=parameters, duration_seconds=duration)
            )
        )


def test_parse_music_parameters_reads_duration_from_parameters():
    mood, duration, level = parse_music_parameters(
        music_request(parameters={"mood": "sad", "duration_seconds": "12.5"})
    )
    assert (mood, duration, level) == ("sad", 12.5, -18.0)


def test_ace_step_joins_the_catalog_only_when_requested():
    assert "ace-step" not in [engine.engine_id for engine in default_media_engines()]

    engines = default_media_engines(include_ace_step=True)
    ace = next(engine for engine in engines if engine.engine_id == "ace-step")
    descriptor = ace.descriptor()

    assert descriptor.modality is MediaModality.MUSIC
    assert descriptor.model_id == "ACE-Step/ACE-Step-v1-5"
    assert descriptor.licence == "MIT"
    assert descriptor.execution.value == "local"


def test_ace_step_is_advertised_only_when_its_pipeline_class_imports(monkeypatch):
    # A diffusers install without the ACE-Step pipeline would advertise music
    # that can only fail at request time, so the class is what proves it.
    fake = types.ModuleType("diffusers")
    monkeypatch.setitem(sys.modules, "diffusers", fake)

    assert acestep_available() is False
    assert "ace-step" not in [engine.engine_id for engine in default_media_engines()]

    fake.AceStepPipeline = object

    assert acestep_available() is True
    assert "ace-step" in [engine.engine_id for engine in default_media_engines()]


def test_ace_step_construction_runs_the_engine_contract():
    assert AceStepMusicEngine().descriptor().modality is MediaModality.MUSIC

    class NoModel(MediaEngine):
        engine_id = "no-model"
        model_id = "custom-v1"
        licence = ""
        modality = MediaModality.MUSIC

        async def generate(self, request):
            return []

    with pytest.raises(ConfigurationError, match="model_id and licence"):
        NoModel()


def test_ace_step_loads_its_pipeline_once_under_concurrency():
    engine = AceStepMusicEngine()
    loaded = []
    sentinel = object()
    start = threading.Barrier(4)

    def slow_load():
        loaded.append(1)
        # Long enough that a missing guard lets the other threads in.
        time.sleep(0.05)
        return sentinel

    engine._load_pipeline = slow_load

    def first_call():
        start.wait()
        return engine._get_pipeline()

    with ThreadPoolExecutor(max_workers=4) as pool:
        futures = [pool.submit(first_call) for _ in range(4)]
        results = [future.result(timeout=5) for future in futures]

    assert loaded == [1]
    assert results == [sentinel] * 4
    # A later call reuses the loaded pipeline rather than loading again.
    assert engine._get_pipeline() is sentinel
    assert loaded == [1]


def test_render_cue_wav_is_exact_and_loop_consistent():
    first = render_cue_wav(
        mood="action", duration_seconds=0.5, seed=7, target_dbfs=-20
    )
    second = render_cue_wav(
        mood="action", duration_seconds=0.5, seed=7, target_dbfs=-20
    )
    samples, rate = pcm16_samples(first)
    assert first == second
    assert len(samples) == round(rate * 0.5)
    assert rms_dbfs(samples) == pytest.approx(-20.0, abs=0.5)
