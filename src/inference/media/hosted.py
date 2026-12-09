"""Opt-in hosted speech engine.

The local engine is the default because hosted free tiers are small or
non-commercial. Deepgram Aura-2 is offered only as an explicit quality pass:
the engine joins the catalog only when ``DEEPGRAM_API_KEY`` is set, it is never
chosen for an unnamed request, and every result records that the audio was
produced on a hosted service under Deepgram's terms.
"""

from __future__ import annotations

import base64
import io
import os
import wave
from collections.abc import Sequence

import httpx

from ..contracts.exceptions import InvalidRequestError, MediaGenerationFailedError
from ..contracts.media import (
    MediaArtifact,
    MediaArtifactType,
    MediaExecution,
    MediaModality,
    MediaRequest,
)
from .base import MediaEngine
from .speech import (
    DEFAULT_LOUDNESS_DBFS,
    DEFAULT_PITCH,
    DEFAULT_SPEED,
    encode_pcm16_wav,
    normalize_rms,
    pcm16_samples,
    speech_number,
)

DEEPGRAM_SPEAK_URL = "https://api.deepgram.com/v1/speak"
DEEPGRAM_API_KEY_ENV = "DEEPGRAM_API_KEY"


def deepgram_available() -> bool:
    return bool(os.environ.get(DEEPGRAM_API_KEY_ENV, "").strip())


def deepgram_unavailable_reason() -> str:
    """Why the hosted engine is absent, from the same rule that keeps it out."""
    return f"{DEEPGRAM_API_KEY_ENV} is not set"


class DeepgramSpeechEngine(MediaEngine):
    """Hosted Deepgram Aura-2 speech, used only when named explicitly."""

    engine_id = "deepgram-aura-2"
    display_name = "Deepgram Aura-2 (hosted)"
    version = "1.0.0"
    model_id = "aura-2"
    licence = (
        "Deepgram Aura-2 terms of service (hosted; dialogue text leaves this "
        "machine and is processed by Deepgram)"
    )
    attribution = "Speech synthesized by Deepgram Aura-2"
    execution = MediaExecution.HOSTED
    description = (
        "Opt-in hosted quality pass. Requires DEEPGRAM_API_KEY and sends the "
        "dialogue text to Deepgram; never selected implicitly."
    )
    capabilities = ("speech", "hosted", "network")
    modality = MediaModality.SPEECH

    def __init__(self, api_key: str | None = None) -> None:
        super().__init__()
        self._api_key = (api_key or os.environ.get(DEEPGRAM_API_KEY_ENV, "")).strip()
        if not self._api_key:
            raise InvalidRequestError(deepgram_unavailable_reason())

    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        voice = request.voice_id or request.parameters.get("voice")
        if not voice:
            raise InvalidRequestError(
                "The hosted engine needs an explicit voice id, such as aura-2-thalia-en"
            )

        # Deepgram's speak endpoint has no rate or pitch controls. Reject them
        # rather than accepting casting fields that would not change the audio.
        if speech_number(request, "speed", DEFAULT_SPEED) != DEFAULT_SPEED:
            raise InvalidRequestError(
                "Deepgram Aura-2 does not support the 'speed' parameter",
                details={"parameter": "speed", "engine_id": self.engine_id},
            )
        if speech_number(request, "pitch", DEFAULT_PITCH) != DEFAULT_PITCH:
            raise InvalidRequestError(
                "Deepgram Aura-2 does not support the 'pitch' parameter",
                details={"parameter": "pitch", "engine_id": self.engine_id},
            )
        loudness = speech_number(request, "loudness_dbfs", DEFAULT_LOUDNESS_DBFS)

        text = (request.text or request.prompt).strip()
        if not text:
            raise InvalidRequestError("A speech request needs text to speak")

        try:
            async with httpx.AsyncClient(timeout=60.0) as client:
                response = await client.post(
                    DEEPGRAM_SPEAK_URL,
                    params={
                        "model": voice,
                        "encoding": "linear16",
                        "sample_rate": "24000",
                        "container": "wav",
                    },
                    headers={
                        "Authorization": f"Token {self._api_key}",
                        "Content-Type": "application/json",
                    },
                    json={"text": text},
                )
        except httpx.HTTPError as exc:
            raise MediaGenerationFailedError(
                f"Deepgram request failed: {exc}",
                details={"engine_id": self.engine_id},
            ) from exc

        if response.status_code >= 400:
            raise MediaGenerationFailedError(
                f"Deepgram returned HTTP {response.status_code}",
                details={"engine_id": self.engine_id, "status": response.status_code},
            )

        content = response.content
        if not content:
            raise MediaGenerationFailedError(
                "Deepgram returned no audio", details={"engine_id": self.engine_id}
            )

        try:
            with wave.open(io.BytesIO(content), "rb") as reader:
                if reader.getnchannels() != 1 or reader.getsampwidth() != 2:
                    raise ValueError("Deepgram must return mono 16-bit PCM")
                frames = reader.getnframes()
                rate = reader.getframerate()
            samples, _ = pcm16_samples(content)
        except (wave.Error, EOFError, ValueError) as exc:
            raise MediaGenerationFailedError(
                "Deepgram returned audio without readable timing metadata",
                details={"engine_id": self.engine_id},
            ) from exc

        if frames <= 0 or rate <= 0 or not samples:
            raise MediaGenerationFailedError(
                "Deepgram returned audio with no duration",
                details={"engine_id": self.engine_id},
            )

        # Hosted audio is still normalized here, so casting's loudness target
        # applies on both paths; the bytes returned are always mono PCM WAV.
        content = encode_pcm16_wav(normalize_rms(samples, loudness), rate)

        return [
            MediaArtifact(
                artifact_type=MediaArtifactType.AUDIO,
                media_type="audio/wav",
                file_name="speech.wav",
                content_base64=base64.b64encode(content).decode("ascii"),
                byte_length=len(content),
                duration_seconds=len(samples) / rate,
            )
        ]


__all__ = [
    "DEEPGRAM_API_KEY_ENV",
    "DEEPGRAM_SPEAK_URL",
    "DeepgramSpeechEngine",
    "deepgram_available",
    "deepgram_unavailable_reason",
]
