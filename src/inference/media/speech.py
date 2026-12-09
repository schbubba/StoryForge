"""Real speech engines.

The default voice engine is Kokoro-82M: Apache 2.0, small enough for CPU and
offline once its optional dependency and weights are installed. It is an
optional extra, so the package imports and the test suite run without it; the
engine is added to the catalog only when ``kokoro`` can be imported. Selection
stays explicit in the orchestrator, so installing the extra does not change the
meaning of an existing ``fake-speech`` request.
"""

from __future__ import annotations

import base64
import io
import math
import struct
import threading
import wave
from collections.abc import Sequence

from ..contracts.exceptions import InvalidRequestError
from ..contracts.media import (
    MediaArtifact,
    MediaArtifactType,
    MediaExecution,
    MediaModality,
    MediaRequest,
)
from .availability import optional_engine_available
from .base import MediaEngine

#: Voices Kokoro-82M ships. An unknown id is a request error, not a guess.
KOKORO_VOICES = frozenset(
    {
        "af_alloy",
        "af_aoede",
        "af_bella",
        "af_heart",
        "af_jessica",
        "af_kore",
        "af_nicole",
        "af_nova",
        "af_river",
        "af_sarah",
        "af_sky",
        "am_adam",
        "am_echo",
        "am_eric",
        "am_fenrir",
        "am_liam",
        "am_michael",
        "am_onyx",
        "am_puck",
        "am_santa",
        "bf_alice",
        "bf_emma",
        "bf_isabella",
        "bf_lily",
        "bm_daniel",
        "bm_fable",
        "bm_george",
        "bm_lewis",
    }
)

DEFAULT_VOICE = "af_heart"
DEFAULT_SPEED = 1.0
DEFAULT_PITCH = 0.0
DEFAULT_LOUDNESS_DBFS = -18.0


def kokoro_available() -> bool:
    """Whether the optional Kokoro package provides its pipeline class."""
    return optional_engine_available("kokoro", "kokoro", "KPipeline")


def parse_speech_parameters(
    request: MediaRequest,
    *,
    allow_fake_voices: bool = False,
    default_voice: str = DEFAULT_VOICE,
) -> tuple[str, float, float, float]:
    """Resolve voice, speed, pitch and loudness from a speech request.

    Values come from the typed ``voice_id`` field or the parameter map, and are
    bounded here so an engine never receives a nonsense rate or target. The
    fake engine reuses this function with ``allow_fake_voices`` so both engines
    accept the same ids and reject the same nonsense.
    """
    voice = request.voice_id or request.parameters.get("voice") or default_voice
    if voice not in KOKORO_VOICES and not (
        allow_fake_voices and voice.startswith("fake-")
    ):
        label = "speech" if allow_fake_voices else "Kokoro"
        raise InvalidRequestError(
            f"Unknown {label} voice '{voice}'",
            details={"voices": sorted(KOKORO_VOICES)[:20]},
        )

    speed = speech_number(request, "speed", DEFAULT_SPEED)
    pitch = speech_number(request, "pitch", DEFAULT_PITCH)
    loudness = speech_number(request, "loudness_dbfs", DEFAULT_LOUDNESS_DBFS)

    if not 0.5 <= speed <= 2.0:
        raise InvalidRequestError("speed must be between 0.5 and 2.0")
    if not -12.0 <= pitch <= 12.0:
        raise InvalidRequestError("pitch must be between -12 and 12 semitones")
    if not -40.0 <= loudness <= -5.0:
        raise InvalidRequestError("loudness_dbfs must be between -40 and -5")
    return voice, speed, pitch, loudness


def speech_number(request: MediaRequest, key: str, default: float) -> float:
    """Read one finite numeric speech parameter, rejecting non-numbers."""
    raw = request.parameters.get(key)
    if raw is None or not raw.strip():
        return default
    try:
        value = float(raw)
    except ValueError as exc:
        raise InvalidRequestError(f"Parameter '{key}' must be a number") from exc
    if not math.isfinite(value):
        raise InvalidRequestError(f"Parameter '{key}' must be finite")
    return value


def pcm16_samples(content: bytes) -> tuple[list[int], int]:
    """Decode a mono/stereo 16-bit PCM WAV into interleaved samples."""
    with wave.open(io.BytesIO(content), "rb") as reader:
        if reader.getsampwidth() != 2:
            raise ValueError("only 16-bit PCM WAV is supported")
        frames = reader.readframes(reader.getnframes())
        rate = reader.getframerate()
    samples = list(struct.unpack(f"<{len(frames) // 2}h", frames))
    return samples, rate


def rms_dbfs(samples: Sequence[int]) -> float:
    """Root-mean-square level of 16-bit samples, in dBFS."""
    if not samples:
        return -120.0
    mean_square = sum(sample * sample for sample in samples) / len(samples)
    if mean_square <= 0:
        return -120.0
    return 20.0 * math.log10(math.sqrt(mean_square) / 32768.0)


def normalize_rms(samples: Sequence[int], target_dbfs: float) -> list[int]:
    """Scale samples to ``target_dbfs`` without clipping.

    The target is RMS level, not program loudness: the service records the
    target it applied, and the assembly stage measures integrated loudness with
    ffmpeg where a real meter is required.
    """
    current = rms_dbfs(samples)
    if current <= -120.0:
        return list(samples)
    gain = 10.0 ** ((target_dbfs - current) / 20.0)
    peak = max((abs(sample) for sample in samples), default=0)
    if peak * gain > 32767:
        gain = 32767 / peak
    return [max(-32768, min(32767, round(sample * gain))) for sample in samples]


def encode_pcm16_wav(samples: Sequence[int], sample_rate: int) -> bytes:
    """Encode mono 16-bit samples as a WAV file."""
    data = struct.pack(f"<{len(samples)}h", *samples)
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as writer:
        writer.setnchannels(1)
        writer.setsampwidth(2)
        writer.setframerate(sample_rate)
        writer.writeframes(data)
    return buffer.getvalue()


def _resample(samples: Sequence[int], factor: float) -> list[int]:
    """Linear resample by ``factor``."""
    if not samples or factor == 1.0:
        return list(samples)
    length = max(1, int(len(samples) / factor))
    return [
        samples[min(len(samples) - 1, int(index * factor))]
        for index in range(length)
    ]


def pitch_shift(samples: Sequence[int], semitones: float) -> list[int]:
    """Shift pitch by resampling.

    Resampling changes pitch and duration together: a positive shift raises the
    pitch and shortens the line by the same factor. Kokoro therefore reports
    the resulting duration, and a casting pitch change produces new timing.
    """
    if not samples or semitones == 0:
        return list(samples)
    return _resample(samples, 2.0 ** (semitones / 12.0))


class KokoroSpeechEngine(MediaEngine):
    """Kokoro-82M rendered locally, then normalized and returned as WAV."""

    engine_id = "kokoro"
    display_name = "Kokoro speech"
    version = "1.0.0"
    model_id = "kokoro-82m"
    licence = "Apache-2.0"
    attribution = "Kokoro-82M (hexgrad), Apache License 2.0"
    execution = MediaExecution.LOCAL
    description = (
        "Local, CPU-capable voice synthesis. Requires the optional kokoro "
        "package and the model weights; numpy is declared by the speech extra."
    )
    capabilities = ("speech", "offline", "cpu")
    modality = MediaModality.SPEECH
    sample_rate = 24_000

    def __init__(self) -> None:
        super().__init__()
        # Loading the weights dominates a line, so one pipeline is kept per
        # language code and reused. The lock also keeps a first call from
        # building the same pipeline twice.
        self._pipelines: dict[str, object] = {}
        self._pipeline_lock = threading.Lock()

    def _pipeline_for(self, lang_code: str):
        """The loaded pipeline for ``lang_code``, built on first use."""
        with self._pipeline_lock:
            pipeline = self._pipelines.get(lang_code)
            if pipeline is None:
                from kokoro import KPipeline  # noqa: PLC0415 - optional dependency

                pipeline = KPipeline(lang_code=lang_code)
                self._pipelines[lang_code] = pipeline
            return pipeline

    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        voice, speed, pitch, loudness = parse_speech_parameters(request)
        text = (request.text or request.prompt).strip()
        if not text:
            raise InvalidRequestError("A speech request needs text to speak")

        samples = self._synthesize(text, voice, speed)
        samples = pitch_shift(samples, pitch)
        samples = normalize_rms(samples, loudness)
        content = encode_pcm16_wav(samples, self.sample_rate)

        return [
            MediaArtifact(
                artifact_type=MediaArtifactType.AUDIO,
                media_type="audio/wav",
                file_name="speech.wav",
                content_base64=base64.b64encode(content).decode("ascii"),
                byte_length=len(content),
                duration_seconds=len(samples) / self.sample_rate,
            )
        ]

    def _synthesize(self, text: str, voice: str, speed: float) -> list[int]:
        # Imported lazily: the package is optional and the model is large.
        import numpy  # noqa: PLC0415 - optional dependency

        pipeline = self._pipeline_for(voice[0])
        chunks = [
            audio
            for _, _, audio in pipeline(text, voice=voice, speed=speed)
            if audio is not None
        ]
        if not chunks:
            raise RuntimeError("Kokoro produced no audio")
        audio = chunks[0] if len(chunks) == 1 else numpy.concatenate(chunks)
        return [
            max(-32768, min(32767, int(round(float(value) * 32767))))
            for value in numpy.asarray(audio).reshape(-1)
        ]


__all__ = [
    "DEFAULT_LOUDNESS_DBFS",
    "DEFAULT_PITCH",
    "DEFAULT_SPEED",
    "DEFAULT_VOICE",
    "KOKORO_VOICES",
    "KokoroSpeechEngine",
    "encode_pcm16_wav",
    "kokoro_available",
    "normalize_rms",
    "parse_speech_parameters",
    "pcm16_samples",
    "pitch_shift",
    "rms_dbfs",
    "speech_number",
]
