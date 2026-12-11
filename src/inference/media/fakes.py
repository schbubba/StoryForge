"""Deterministic fake media engines.

These prove the contract and the API end to end without a model or a network.
Every engine is explicitly named ``fake-*`` and advertises the ``fake``
capability, so nothing is mistaken for a real renderer. The video engine emits
a placeholder payload, not a playable file; real engines arrive with the later
M9 slices and replace these by catalog entry, not by contract change.

Which optional engines join them is decided in ``registry.py``.
"""

from __future__ import annotations

import base64
import hashlib
import math
import struct
import zlib
from collections.abc import Sequence

from ..contracts.exceptions import InvalidRequestError
from ..contracts.media import (
    MediaArtifact,
    MediaArtifactType,
    MediaEngineDescriptor,
    MediaRequest,
)
from .base import BlockingMediaEngine, MediaEngine
from .music import parse_music_parameters, render_cue_wav
from .speech import (
    DEFAULT_LOUDNESS_DBFS,
    normalize_rms,
    parse_speech_parameters,
    rms_dbfs,
)

#: Largest output the pure-Python fake still encoder accepts. 2048 x 2048 is
#: 4 Mi pixels; above it the per-pixel loop and zlib buffer grow without bound.
MAX_FAKE_IMAGE_PIXELS = 4_194_304

#: Longest fake audio the in-Python tone encoder accepts. Above it the sample
#: lists and the single ``struct.pack`` call grow into hundreds of megabytes.
MAX_FAKE_AUDIO_SECONDS = 30.0


def _check_fake_image(width: int, height: int) -> None:
    if width * height > MAX_FAKE_IMAGE_PIXELS:
        raise InvalidRequestError(
            f"fake-image supports at most {MAX_FAKE_IMAGE_PIXELS} output pixels",
            details={
                "width": width,
                "height": height,
                "max_pixels": MAX_FAKE_IMAGE_PIXELS,
            },
        )


def _check_fake_audio(engine_id: str, duration: float) -> None:
    if duration > MAX_FAKE_AUDIO_SECONDS:
        raise InvalidRequestError(
            f"{engine_id} supports at most {MAX_FAKE_AUDIO_SECONDS:g} seconds of audio",
            details={
                "duration_seconds": duration,
                "max_duration_seconds": MAX_FAKE_AUDIO_SECONDS,
            },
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


class FakeImageEngine(BlockingMediaEngine):
    engine_id = "fake-image"
    supported_capabilities = ("fake", "deterministic")

    def generate_blocking(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        width = request.width or 1024
        height = request.height or 576
        _check_fake_image(width, height)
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


class FakeSpeechEngine(BlockingMediaEngine):
    engine_id = "fake-speech"
    supported_capabilities = ("fake", "deterministic")

    def generate_blocking(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        line = (request.text or request.prompt).strip()
        voice, speed, pitch, loudness = parse_speech_parameters(
            request, allow_fake_voices=True, default_voice="fake-voice"
        )

        digest = hashlib.sha256(f"{voice}:{pitch}".encode()).digest()
        frequency = 120.0 + digest[0] * 1.3 + pitch * 6.0
        duration = request.duration_seconds or max(
            0.5, min(10.0, len(line) / 14.0) / speed
        )
        _check_fake_audio(self.engine_id, duration)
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


class FakeMusicEngine(BlockingMediaEngine):
    engine_id = "fake-music"
    supported_capabilities = ("fake", "deterministic")

    def generate_blocking(self, request: MediaRequest) -> Sequence[MediaArtifact]:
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


class FakeSoundEffectEngine(BlockingMediaEngine):
    engine_id = "fake-sound-effect"
    supported_capabilities = ("fake", "deterministic")

    def generate_blocking(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        duration = request.duration_seconds or 1.0
        _check_fake_audio(self.engine_id, duration)
        return [
            _artifact(
                MediaArtifactType.AUDIO,
                "audio/wav",
                "effect.wav",
                _wav_tone(880.0, 44_100, duration),
                duration_seconds=duration,
            )
        ]


class FakeVideoEngine(MediaEngine):
    engine_id = "fake-video"
    supported_capabilities = ("fake", "deterministic")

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


__all__ = [
    "MAX_FAKE_AUDIO_SECONDS",
    "MAX_FAKE_IMAGE_PIXELS",
    "FakeImageEngine",
    "FakeMusicEngine",
    "FakeSoundEffectEngine",
    "FakeSpeechEngine",
    "FakeVideoEngine",
    "MediaEngineDescriptor",
    "rms_dbfs",
]
