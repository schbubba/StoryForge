"""Speech engine tests: the fake engine's parameters and Kokoro's contract.

No model and no network: Kokoro is exercised through its declared identity and
its parameter validation, while the fake engine proves determinism, gain and
voice separation.
"""

from __future__ import annotations

import asyncio
import base64
import sys
import threading
import time
import types
from concurrent.futures import ThreadPoolExecutor

import pytest

from inference.contracts.exceptions import InvalidRequestError
from inference.contracts.media import MediaInput, MediaModality, MediaRequest
from inference.media import (
    KOKORO_VOICES,
    DeepgramSpeechEngine,
    KokoroSpeechEngine,
    MediaEngineCatalog,
    default_media_engines,
    pcm16_samples,
    rms_dbfs,
)
from inference.media.speech import pitch_shift

HASH = "b" * 64


def request(**overrides) -> MediaRequest:
    values: dict = {
        "modality": MediaModality.SPEECH,
        "prompt": "Speak this line.",
        "text": "We should not be here.",
        "inputs": [
            MediaInput(
                artifact_id="episode-1:scene-1",
                version=1,
                artifact_type="scene",
                content_hash=HASH,
            )
        ],
        "engine": "fake-speech",
    }
    values.update(overrides)
    return MediaRequest(**values)


def generate(engine, media_request):
    artifacts = asyncio.run(engine.generate(media_request))
    assert len(artifacts) == 1
    return artifacts[0]


def test_fake_speech_is_deterministic_for_the_same_parameters():
    engine = next(e for e in default_media_engines() if e.engine_id == "fake-speech")
    first = generate(engine, request(voice_id="af_heart"))
    second = generate(engine, request(voice_id="af_heart"))
    assert first.content_base64 == second.content_base64
    assert first.media_type == "audio/wav"
    assert first.duration_seconds > 0


def test_fake_speech_voices_and_pitch_produce_different_bytes():
    engine = next(e for e in default_media_engines() if e.engine_id == "fake-speech")
    mara = generate(engine, request(voice_id="af_heart"))
    jonas = generate(engine, request(voice_id="am_michael"))
    high = generate(engine, request(voice_id="af_heart", parameters={"pitch": "4"}))
    assert mara.content_base64 != jonas.content_base64
    assert mara.content_base64 != high.content_base64


def test_fake_speech_speed_shortens_the_line():
    engine = next(e for e in default_media_engines() if e.engine_id == "fake-speech")
    normal = generate(engine, request())
    fast = generate(engine, request(parameters={"speed": "2"}))
    assert fast.duration_seconds < normal.duration_seconds


def test_fake_speech_normalizes_to_the_requested_level():
    engine = next(e for e in default_media_engines() if e.engine_id == "fake-speech")
    artifact = generate(engine, request(parameters={"loudness_dbfs": "-22"}))
    samples, rate = pcm16_samples(base64.b64decode(artifact.content_base64))
    assert rate == 22_050
    assert abs(rms_dbfs(samples) - (-22.0)) <= 0.5


@pytest.mark.parametrize(
    ("parameters", "message"),
    [
        ({"speed": "9"}, "speed"),
        ({"pitch": "20"}, "pitch"),
        ({"loudness_dbfs": "-90"}, "loudness_dbfs"),
        ({"speed": "fast"}, "speed"),
    ],
)
def test_fake_speech_rejects_unusable_parameters(parameters, message):
    engine = next(e for e in default_media_engines() if e.engine_id == "fake-speech")
    with pytest.raises(InvalidRequestError, match=message):
        asyncio.run(engine.generate(request(parameters=parameters)))


def test_fake_speech_rejects_a_voice_outside_the_whitelist():
    engine = next(e for e in default_media_engines() if e.engine_id == "fake-speech")
    with pytest.raises(InvalidRequestError, match="Unknown speech voice"):
        asyncio.run(engine.generate(request(voice_id="mara")))
    # A fake-* id is accepted, so the deterministic engine keeps its own names.
    artifact = generate(engine, request(voice_id="fake-narrator"))
    assert artifact.duration_seconds > 0


def _hosted_wav(seconds: float = 0.25, rate: int = 24_000) -> bytes:
    import io
    import math
    import struct
    import wave

    frames = int(rate * seconds)
    samples = [
        int(9_000 * math.sin(2 * math.pi * 180 * index / rate))
        for index in range(frames)
    ]
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as writer:
        writer.setnchannels(1)
        writer.setsampwidth(2)
        writer.setframerate(rate)
        writer.writeframes(struct.pack(f"<{frames}h", *samples))
    return buffer.getvalue()


def _hosted_engine(monkeypatch, content: bytes) -> DeepgramSpeechEngine:
    from inference.media import hosted

    class Response:
        status_code = 200

        def __init__(self) -> None:
            self.content = content

    class Client:
        def __init__(self, *args, **kwargs) -> None:
            self.calls = []

        async def __aenter__(self):
            return self

        async def __aexit__(self, *args):
            return False

        async def post(self, url, **kwargs):
            self.calls.append((url, kwargs))
            return Response()

    monkeypatch.setattr(hosted.httpx, "AsyncClient", Client)
    return hosted.DeepgramSpeechEngine("test-key")


def test_hosted_engine_returns_a_timed_wav_and_records_data_terms(monkeypatch):
    engine = _hosted_engine(monkeypatch, _hosted_wav())
    artifact = generate(
        engine,
        request(engine="deepgram-aura-2", voice_id="aura-2-thalia-en"),
    )

    assert artifact.media_type == "audio/wav"
    assert artifact.duration_seconds == pytest.approx(0.25, abs=1e-3)
    assert "leaves this machine" in engine.licence


def test_hosted_engine_applies_the_loudness_target(monkeypatch):
    engine = _hosted_engine(monkeypatch, _hosted_wav())
    artifact = generate(
        engine,
        request(
            engine="deepgram-aura-2",
            voice_id="aura-2-thalia-en",
            parameters={"loudness_dbfs": "-22"},
        ),
    )

    samples, _ = pcm16_samples(base64.b64decode(artifact.content_base64))
    assert abs(rms_dbfs(samples) - (-22.0)) <= 0.5


@pytest.mark.parametrize(("parameter", "value"), [("speed", "1.5"), ("pitch", "-2")])
def test_hosted_engine_rejects_unsupported_delivery_parameters(
    monkeypatch, parameter, value
):
    engine = _hosted_engine(monkeypatch, _hosted_wav())
    with pytest.raises(InvalidRequestError, match=parameter):
        asyncio.run(
            engine.generate(
                request(
                    engine="deepgram-aura-2",
                    voice_id="aura-2-thalia-en",
                    parameters={parameter: value},
                )
            )
        )


def test_hosted_engine_accepts_explicit_neutral_delivery_parameters(monkeypatch):
    engine = _hosted_engine(monkeypatch, _hosted_wav())
    artifact = generate(
        engine,
        request(
            engine="deepgram-aura-2",
            voice_id="aura-2-thalia-en",
            parameters={"speed": "1", "pitch": "0"},
        ),
    )
    assert artifact.duration_seconds == pytest.approx(0.25, abs=1e-3)


def test_pitch_shift_raises_pitch_and_documents_the_duration_coupling():
    import math

    samples = [
        int(12_000 * math.sin(2 * math.pi * 100 * index / 24_000))
        for index in range(4_800)
    ]
    shifted = pitch_shift(samples, 12)

    # Kokoro shifts pitch by resampling, so +12 semitones doubles the pitch
    # and halves the duration. The coupling is documented on pitch_shift and
    # asserted here so a change in either is deliberate.
    assert abs(len(shifted) - len(samples) // 2) <= 1
    assert shifted != samples
    crossings = sum(
        1 for left, right in zip(samples, samples[1:], strict=False) if left < 0 <= right
    )
    shifted_crossings = sum(
        1
        for left, right in zip(shifted, shifted[1:], strict=False)
        if left < 0 <= right
    )
    rate = 24_000
    original_hz = crossings / (len(samples) / rate)
    shifted_hz = shifted_crossings / (len(shifted) / rate)
    assert shifted_hz > original_hz * 1.7


def test_catalog_registers_kokoro_only_when_asked_or_installed():
    without = MediaEngineCatalog(default_media_engines(include_kokoro=False))
    assert "kokoro" not in without
    with_kokoro = MediaEngineCatalog(default_media_engines(include_kokoro=True))
    assert "kokoro" in with_kokoro

    # Two speech engines make an unnamed request ambiguous; an explicit id
    # still resolves, so selecting a real voice is always deliberate.
    with pytest.raises(InvalidRequestError, match="Several media engines"):
        with_kokoro.resolve(request(engine=None))
    assert with_kokoro.resolve(request(engine="kokoro")).engine_id == "kokoro"


def test_kokoro_declares_identity_and_validates_parameters():
    engine = KokoroSpeechEngine()
    descriptor = engine.descriptor()
    assert descriptor.engine_id == "kokoro"
    assert descriptor.modality is MediaModality.SPEECH
    assert descriptor.model_id == "kokoro-82m"
    assert descriptor.licence == "Apache-2.0"
    assert descriptor.execution.value == "local"
    assert "af_heart" in KOKORO_VOICES

    with pytest.raises(InvalidRequestError, match="Unknown Kokoro voice"):
        asyncio.run(engine.generate(request(voice_id="not-a-voice")))
    with pytest.raises(InvalidRequestError, match="speed"):
        asyncio.run(engine.generate(request(voice_id="af_heart", parameters={"speed": "3"})))


def _fake_kokoro(monkeypatch) -> list:
    """A Kokoro module whose pipeline records every construction."""
    import numpy

    created = []
    module = types.ModuleType("kokoro")

    class FakePipeline:
        def __init__(self, lang_code: str) -> None:
            # A real load is slow; the delay gives a missing lock time to race.
            time.sleep(0.05)
            self.lang_code = lang_code
            created.append(self)

        def __call__(self, text: str, *, voice: str, speed: float):
            return [(None, None, numpy.zeros(2_400, dtype="float32"))]

    module.KPipeline = FakePipeline
    monkeypatch.setitem(sys.modules, "kokoro", module)
    return created


def test_kokoro_reuses_one_pipeline_per_language(monkeypatch):
    created = _fake_kokoro(monkeypatch)
    engine = KokoroSpeechEngine()

    # Two lines in one language pay for one model load, not two.
    first = asyncio.run(engine.generate(request(voice_id="af_heart")))
    second = asyncio.run(engine.generate(request(voice_id="af_heart")))
    # A second language needs its own pipeline, built on its first line.
    other = asyncio.run(engine.generate(request(voice_id="bm_george")))

    assert [pipeline.lang_code for pipeline in created] == ["a", "b"]
    assert first == second
    assert other[0].duration_seconds == pytest.approx(first[0].duration_seconds)


def test_kokoro_builds_one_pipeline_for_concurrent_first_lines(monkeypatch):
    created = _fake_kokoro(monkeypatch)
    engine = KokoroSpeechEngine()
    start = threading.Barrier(4)

    def line() -> None:
        start.wait()
        asyncio.run(engine.generate(request(voice_id="af_heart")))

    with ThreadPoolExecutor(max_workers=4) as pool:
        for future in [pool.submit(line) for _ in range(4)]:
            future.result(timeout=10)

    assert [pipeline.lang_code for pipeline in created] == ["a"]


def test_hosted_engine_sends_the_token_authorization_header_from_the_definition_variable(
    monkeypatch,
):
    from inference.media import hosted

    captured = {}

    class Response:
        status_code = 200
        content = _hosted_wav()

    class Client:
        def __init__(self, *args, **kwargs) -> None:
            pass

        async def __aenter__(self):
            return self

        async def __aexit__(self, *args):
            return False

        async def post(self, url, **kwargs):
            captured.update(kwargs)
            return Response()

    monkeypatch.delenv("DEEPGRAM_API_KEY", raising=False)
    monkeypatch.setenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", "env-key")
    monkeypatch.setattr(hosted.httpx, "AsyncClient", Client)

    engine = DeepgramSpeechEngine()
    generate(engine, request(engine="deepgram-aura-2", voice_id="aura-2-thalia-en"))

    assert captured["headers"]["Authorization"] == "Token env-key"


def test_hosted_engine_is_opt_in_and_never_selected_implicitly(monkeypatch):
    monkeypatch.delenv("DEEPGRAM_API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", raising=False)
    monkeypatch.delenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__TOKEN", raising=False)
    assert "deepgram-aura-2" not in MediaEngineCatalog(
        default_media_engines(include_deepgram=False)
    )
    with pytest.raises(
        InvalidRequestError,
        match="INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY",
    ):
        DeepgramSpeechEngine()

    monkeypatch.setenv("INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY", "test-key")
    catalog = MediaEngineCatalog(default_media_engines(include_deepgram=True))
    assert "deepgram-aura-2" in catalog
    descriptor = catalog.get("deepgram-aura-2").descriptor()
    assert descriptor.execution.value == "hosted"
    assert "Deepgram" in descriptor.licence

    with pytest.raises(InvalidRequestError, match="Several media engines"):
        catalog.resolve(request(engine=None))
    with pytest.raises(InvalidRequestError, match="voice id"):
        asyncio.run(catalog.get("deepgram-aura-2").generate(
            request(engine="deepgram-aura-2", voice_id=None)
        ))
