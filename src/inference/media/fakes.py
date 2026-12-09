"""Deterministic fake media engines.

These prove the contract and the API end to end without a model or a network.
Every engine is explicitly named ``fake-*`` and advertises the ``fake``
capability, so nothing is mistaken for a real renderer. The video engine emits
a placeholder payload, not a playable file; real engines arrive with the later
M9 slices and replace these by catalog entry, not by contract change.
"""

from __future__ import annotations

import base64
import hashlib
import math
import struct
import zlib
from collections.abc import Callable, Sequence

from ..contracts.media import (
    MediaArtifact,
    MediaArtifactType,
    MediaEngineDescriptor,
    MediaExecution,
    MediaModality,
    MediaRequest,
)
from .availability import optional_engine_reason
from .base import MediaEngine
from .music import (
    AceStepMusicEngine,
    parse_music_parameters,
    render_cue_wav,
)
from .speech import (
    DEFAULT_LOUDNESS_DBFS,
    normalize_rms,
    parse_speech_parameters,
    rms_dbfs,
)


def _artifact(
    artifact_type: MediaArtifactType,
    media_type: str,
    file_name: str,
    content: bytes,
    *,
    duration_seconds: float | None = None,
    width: int | None = None,
    height: int | None = None,
) -> MediaArtifact:
    return MediaArtifact(
        artifact_type=artifact_type,
        media_type=media_type,
        file_name=file_name,
        content_base64=base64.b64encode(content).decode("ascii"),
        byte_length=len(content),
        duration_seconds=duration_seconds,
        width=width,
        height=height,
    )


def _wav_tone(
    frequency: float,
    sample_rate: int,
    duration: float,
    *,
    loudness_dbfs: float = DEFAULT_LOUDNESS_DBFS,
    seed: int = 0,
) -> bytes:
    """A mono 16-bit PCM sine tone with an exact frame count, normalized."""
    frames = max(1, int(sample_rate * duration))
    phase = (seed % 360) * math.pi / 180.0
    raw = [
        int(0.2 * 32767 * math.sin(2 * math.pi * frequency * index / sample_rate + phase))
        for index in range(frames)
    ]
    data = struct.pack(f"<{len(raw)}h", *normalize_rms(raw, loudness_dbfs))
    return (
        b"RIFF"
        + struct.pack("<I", 36 + len(data))
        + b"WAVEfmt "
        + struct.pack("<IHHIIHH", 16, 1, 1, sample_rate, sample_rate * 2, 2, 16)
        + b"data"
        + struct.pack("<I", len(data))
        + data
    )


def _png_chunk(tag: bytes, data: bytes) -> bytes:
    return (
        struct.pack(">I", len(data))
        + tag
        + data
        + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
    )


def _png_still(prompt: str, width: int, height: int, seed: int) -> bytes:
    """A deterministic RGB PNG: a seeded gradient with colour bands.

    The bytes depend only on the prompt, dimensions and seed, so a stored still
    is reproducible. This is a placeholder, not a renderer; ffmpeg can decode
    it, which keeps the still pipeline exercisable end to end.
    """
    digest = hashlib.sha256(f"{seed}:{prompt}".encode()).digest()
    top = tuple(16 + digest[index] % 48 for index in range(3))
    bottom = tuple(96 + digest[index + 3] % 96 for index in range(3))
    band = tuple(160 + digest[index + 6] % 80 for index in range(3))
    band_height = max(8, height // 6)
    band_width = max(8, width // 10)

    raw = bytearray()
    for y in range(height):
        raw.append(0)
        ratio = y / max(1, height - 1)
        row = bytes(
            int(top[index] + (bottom[index] - top[index]) * ratio)
            for index in range(3)
        )
        for x in range(width):
            if (x // band_width + y // band_height) % 5 == 0:
                raw.extend(band)
            else:
                raw.extend(row)

    header = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    return (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", header)
        + _png_chunk(b"IDAT", zlib.compress(bytes(raw), 6))
        + _png_chunk(b"IEND", b"")
    )


class _FakeEngine(MediaEngine):
    version = "1.0.0"
    licence = "CC0-1.0"
    execution = MediaExecution.LOCAL
    capabilities = ("fake", "deterministic")


class FakeImageEngine(_FakeEngine):
    engine_id = "fake-image"
    display_name = "Fake still image"
    model_id = "storyforge-fake-image-v1"
    description = "Deterministic PNG still for contract and storage tests."
    modality = MediaModality.IMAGE

    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        width = request.width or 1024
        height = request.height or 576
        return [
            _artifact(
                MediaArtifactType.IMAGE,
                "image/png",
                "still.png",
                _png_still(request.prompt, width, height, request.seed),
                width=width,
                height=height,
            )
        ]


class FakeSpeechEngine(_FakeEngine):
    engine_id = "fake-speech"
    display_name = "Fake speech"
    model_id = "storyforge-fake-speech-v1"
    description = "Deterministic WAV tone standing in for a voice engine."
    modality = MediaModality.SPEECH

    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        line = (request.text or request.prompt).strip()
        voice, speed, pitch, loudness = parse_speech_parameters(
            request, allow_fake_voices=True, default_voice="fake-voice"
        )

        digest = hashlib.sha256(f"{voice}:{pitch}".encode()).digest()
        frequency = 120.0 + digest[0] * 1.3 + pitch * 6.0
        duration = request.duration_seconds or max(
            0.5, min(10.0, len(line) / 14.0) / speed
        )
        return [
            _artifact(
                MediaArtifactType.AUDIO,
                "audio/wav",
                "speech.wav",
                _wav_tone(
                    frequency,
                    22_050,
                    duration,
                    loudness_dbfs=loudness,
                    seed=request.seed + digest[1],
                ),
                duration_seconds=duration,
            )
        ]


class FakeMusicEngine(_FakeEngine):
    engine_id = "fake-music"
    display_name = "Fake music"
    model_id = "storyforge-fake-music-v1"
    description = "Deterministic WAV cue standing in for a music engine."
    modality = MediaModality.MUSIC

    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        mood, duration, level = parse_music_parameters(request)
        return [
            _artifact(
                MediaArtifactType.AUDIO,
                "audio/wav",
                "music.wav",
                render_cue_wav(
                    mood=mood,
                    duration_seconds=duration,
                    seed=request.seed,
                    target_dbfs=level,
                ),
                duration_seconds=duration,
            )
        ]


class FakeSoundEffectEngine(_FakeEngine):
    engine_id = "fake-sound-effect"
    display_name = "Fake sound effect"
    model_id = "storyforge-fake-sfx-v1"
    description = "Deterministic WAV effect standing in for an effects engine."
    modality = MediaModality.SOUND_EFFECT

    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        duration = request.duration_seconds or 1.0
        return [
            _artifact(
                MediaArtifactType.AUDIO,
                "audio/wav",
                "effect.wav",
                _wav_tone(880.0, 44_100, duration),
                duration_seconds=duration,
            )
        ]


class FakeVideoEngine(_FakeEngine):
    engine_id = "fake-video"
    display_name = "Fake video"
    model_id = "storyforge-fake-video-v1"
    description = (
        "Deterministic placeholder payload for the video contract; it is not "
        "a playable file."
    )
    modality = MediaModality.VIDEO

    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        width = request.width or 1280
        height = request.height or 720
        duration = request.duration_seconds or 5.0
        digest = hashlib.sha256(
            f"{request.seed}:{request.prompt}".encode()
        ).hexdigest()[:32]
        payload = (
            f"STORYFORGE-FAKE-MP4 seed={request.seed} digest={digest}\n"
        ).encode()
        return [
            _artifact(
                MediaArtifactType.VIDEO,
                "video/mp4",
                "shot.mp4",
                payload,
                duration_seconds=duration,
                width=width,
                height=height,
            )
        ]


def media_engines_and_availability(
    *,
    include_kokoro: bool | None = None,
    include_deepgram: bool | None = None,
    include_ace_step: bool | None = None,
) -> tuple[list[MediaEngine], dict[str, str]]:
    """Every engine this build ships, plus why each missing optional one is absent.

    Kokoro and ACE-Step are optional dependencies, so they join the catalog only
    when their pipeline class imports, and the probe's reason is returned for the
    capability report. Deepgram is hosted, so it joins only when an API key is
    configured; it is never selected for an unnamed request either way. An
    explicit ``include_*`` states an operator or test decision and bypasses the
    probe.
    """
    from .hosted import (  # noqa: PLC0415
        DeepgramSpeechEngine,
        deepgram_available,
        deepgram_unavailable_reason,
    )
    from .speech import KokoroSpeechEngine  # noqa: PLC0415

    engines: list[MediaEngine] = [
        FakeImageEngine(),
        FakeSpeechEngine(),
        FakeMusicEngine(),
        FakeSoundEffectEngine(),
        FakeVideoEngine(),
    ]
    unavailable: dict[str, str] = {}

    def add_optional(
        engine_id: str,
        module: str,
        symbol: str,
        create: Callable[[], MediaEngine],
        include: bool | None,
    ) -> None:
        if include is False:
            return
        if include is True:
            engines.append(create())
            return
        reason = optional_engine_reason(engine_id, module, symbol)
        if reason is None:
            engines.append(create())
        else:
            unavailable[engine_id] = reason

    add_optional("kokoro", "kokoro", "KPipeline", KokoroSpeechEngine, include_kokoro)
    hosted = deepgram_available() if include_deepgram is None else include_deepgram
    if hosted:
        engines.append(DeepgramSpeechEngine())
    elif include_deepgram is None:
        # Hosted is opt-in; say what would enable it.
        unavailable["deepgram-aura-2"] = deepgram_unavailable_reason()
    add_optional(
        "ace-step", "diffusers", "AceStepPipeline", AceStepMusicEngine, include_ace_step
    )
    return engines, unavailable


def default_media_engines(
    *,
    include_kokoro: bool | None = None,
    include_deepgram: bool | None = None,
    include_ace_step: bool | None = None,
) -> list[MediaEngine]:
    """Every engine this build can run. Adding one means adding a line here."""
    engines, _ = media_engines_and_availability(
        include_kokoro=include_kokoro,
        include_deepgram=include_deepgram,
        include_ace_step=include_ace_step,
    )
    return engines


__all__ = [
    "FakeImageEngine",
    "FakeMusicEngine",
    "FakeSoundEffectEngine",
    "FakeSpeechEngine",
    "FakeVideoEngine",
    "MediaEngineDescriptor",
    "default_media_engines",
    "media_engines_and_availability",
    "rms_dbfs",
]
