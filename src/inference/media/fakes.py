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
import html
import math
import struct
from collections.abc import Sequence

from ..contracts.media import (
    MediaArtifact,
    MediaArtifactType,
    MediaEngineDescriptor,
    MediaExecution,
    MediaModality,
    MediaRequest,
)
from .base import MediaEngine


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


def _wav_tone(frequency: float, sample_rate: int, duration: float) -> bytes:
    """A mono 16-bit PCM sine tone with an exact frame count."""
    frames = max(1, int(sample_rate * duration))
    samples = bytearray()
    for index in range(frames):
        value = int(0.2 * 32767 * math.sin(2 * math.pi * frequency * index / sample_rate))
        samples += struct.pack("<h", value)
    data = bytes(samples)
    return (
        b"RIFF"
        + struct.pack("<I", 36 + len(data))
        + b"WAVEfmt "
        + struct.pack("<IHHIIHH", 16, 1, 1, sample_rate, sample_rate * 2, 2, 16)
        + b"data"
        + struct.pack("<I", len(data))
        + data
    )


def _svg_still(prompt: str, width: int, height: int, seed: int) -> bytes:
    caption = html.escape(prompt.strip()[:240])
    font = max(12, min(width, height) // 18)
    return (
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" '
        f'height="{height}" viewBox="0 0 {width} {height}">'
        f'<rect width="100%" height="100%" fill="#101820"/>'
        f'<text x="50%" y="45%" fill="#f2aa4c" font-family="sans-serif" '
        f'font-size="{font}" text-anchor="middle">{caption}</text>'
        f'<text x="50%" y="55%" fill="#8fa3ad" font-family="monospace" '
        f'font-size="{max(10, font // 2)}" text-anchor="middle">'
        f"fake-image seed {seed}</text>"
        "</svg>"
    ).encode()


class _FakeEngine(MediaEngine):
    version = "1.0.0"
    licence = "CC0-1.0"
    execution = MediaExecution.LOCAL
    capabilities = ("fake", "deterministic")


class FakeImageEngine(_FakeEngine):
    engine_id = "fake-image"
    display_name = "Fake still image"
    model_id = "storyforge-fake-image-v1"
    description = "Deterministic SVG still for contract and storage tests."
    modality = MediaModality.IMAGE

    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        width = request.width or 1024
        height = request.height or 576
        return [
            _artifact(
                MediaArtifactType.IMAGE,
                "image/svg+xml",
                "still.svg",
                _svg_still(request.prompt, width, height, request.seed),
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
        duration = request.duration_seconds or max(1.0, min(10.0, len(line) / 14))
        frequency = 140 + sum(request.voice_id.encode("utf-8")) % 120 if request.voice_id else 180
        return [
            _artifact(
                MediaArtifactType.AUDIO,
                "audio/wav",
                "speech.wav",
                _wav_tone(frequency, 22_050, duration),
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
        duration = request.duration_seconds or 8.0
        return [
            _artifact(
                MediaArtifactType.AUDIO,
                "audio/wav",
                "music.wav",
                _wav_tone(220.0, 22_050, duration),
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


def default_media_engines() -> list[MediaEngine]:
    """Every engine this build ships. Adding one means adding a line here."""
    return [
        FakeImageEngine(),
        FakeSpeechEngine(),
        FakeMusicEngine(),
        FakeSoundEffectEngine(),
        FakeVideoEngine(),
    ]


__all__ = [
    "FakeImageEngine",
    "FakeMusicEngine",
    "FakeSoundEffectEngine",
    "FakeSpeechEngine",
    "FakeVideoEngine",
    "MediaEngineDescriptor",
    "default_media_engines",
]
