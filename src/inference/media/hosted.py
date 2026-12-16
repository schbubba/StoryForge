"""Opt-in hosted speech engine.

The local engine is the default because hosted free tiers are small or
non-commercial. Deepgram Aura-2 is offered only as an explicit quality pass:
the engine joins the catalog only when its definition credential is set, it
is never chosen for an unnamed request, and every result records that the audio
was produced on a hosted service under Deepgram's terms.
"""

from __future__ import annotations

import base64
import io
import os
import wave
from collections.abc import Callable, Mapping, Sequence
from dataclasses import dataclass, field

import httpx

from ..configuration.settings import integration_env_prefix
from ..contracts.exceptions import InvalidRequestError, MediaGenerationFailedError
from ..contracts.media import (
    MediaArtifact,
    MediaArtifactType,
    MediaRequest,
)
from ..monitoring.logging import get_logger
from ..storage.credentials import (
    CredentialResolver,
    definition_environment_key,
)
from ..storage.vault import CredentialSource, SecretStore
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
DEEPGRAM_DEFINITION_ID = "deepgram-aura-2"
DEEPGRAM_API_KEY_ENV = f"{integration_env_prefix(DEEPGRAM_DEFINITION_ID)}API_KEY"
#: Temporary compatibility fallback; remove after the #706 migration.
DEEPGRAM_LEGACY_API_KEY_ENV = "DEEPGRAM_API_KEY"

logger = get_logger(__name__)

_legacy_warning_emitted = False


@dataclass(frozen=True, slots=True)
class DeepgramCredential:
    """The key the hosted engine would send, kept out of its representation."""

    api_key: str | None = field(default=None, repr=False)
    source: CredentialSource = "unset"
    ignored_environment: bool = False


def _warn_legacy_once() -> None:
    """Warn once per process when the temporary legacy variable supplies a key."""
    global _legacy_warning_emitted
    if _legacy_warning_emitted:
        return
    _legacy_warning_emitted = True
    logger.warning(
        "DEEPGRAM_API_KEY is deprecated; set %s instead; the fallback "
        "will be removed after the #706 migration",
        DEEPGRAM_API_KEY_ENV,
        extra={
            "setting": DEEPGRAM_LEGACY_API_KEY_ENV,
            "replacement": DEEPGRAM_API_KEY_ENV,
        },
    )


def deepgram_credential(
    environ: Mapping[str, str] | None = None,
    *,
    warn_legacy: bool = False,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
) -> DeepgramCredential:
    """Resolve the managed credential, then the environment and legacy fallback.

    The canonical ``INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY`` (and its
    ``__TOKEN`` alias) wins when both names are set. The legacy name still works
    until the #706 migration; that path warns once at startup without the value.
    """
    source = os.environ if environ is None else environ
    environment_key = definition_environment_key(
        DEEPGRAM_DEFINITION_ID, environ=source
    )
    used_legacy = False
    if environment_key is None:
        legacy = (source.get(DEEPGRAM_LEGACY_API_KEY_ENV) or "").strip()
        if legacy:
            environment_key = legacy
            used_legacy = True
    resolver = credential_resolver or CredentialResolver(secret_store)
    resolved = resolver.resolve(DEEPGRAM_DEFINITION_ID, environment_key)
    if resolved.source == "environment" and used_legacy and warn_legacy:
        _warn_legacy_once()
    return DeepgramCredential(
        resolved.api_key, resolved.source, resolved.ignored_environment
    )


def deepgram_available(
    environ: Mapping[str, str] | None = None,
    *,
    warn_legacy: bool = True,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
) -> bool:
    return (
        deepgram_credential(
            environ,
            warn_legacy=warn_legacy,
            secret_store=secret_store,
            credential_resolver=credential_resolver,
        ).api_key
        is not None
    )


def deepgram_unavailable_reason() -> str:
    """Why the hosted engine is absent, from the same rule that keeps it out."""
    return f"{DEEPGRAM_API_KEY_ENV} is not set"


class DeepgramSpeechEngine(MediaEngine):
    """Hosted Deepgram Aura-2 speech, used only when named explicitly."""

    engine_id = "deepgram-aura-2"
    supported_capabilities = ("speech", "hosted", "network")

    def __init__(
        self,
        api_key: str | None = None,
        *,
        facts=None,
        secret_store: SecretStore | None = None,
        credential_resolver: CredentialResolver | None = None,
        environ: Mapping[str, str] | None = None,
        api_key_provider: Callable[[], str | None] | None = None,
    ) -> None:
        super().__init__(facts)
        self._api_key_provider = api_key_provider
        self._api_key = ""
        if api_key_provider is None:
            if api_key is None:
                api_key = deepgram_credential(
                    environ=environ,
                    warn_legacy=True,
                    secret_store=secret_store,
                    credential_resolver=credential_resolver,
                ).api_key
            self._api_key = (api_key or "").strip()
            if not self._api_key:
                raise InvalidRequestError(deepgram_unavailable_reason())

    def _current_api_key(self) -> str:
        if self._api_key_provider is not None:
            # The provider already applies its explicit environ and resolver.
            return (self._api_key_provider() or "").strip()
        return self._api_key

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

        api_key = self._current_api_key()
        if not api_key:
            raise InvalidRequestError(deepgram_unavailable_reason())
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
                        "Authorization": f"Token {api_key}",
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
    "DEEPGRAM_DEFINITION_ID",
    "DEEPGRAM_LEGACY_API_KEY_ENV",
    "DEEPGRAM_SPEAK_URL",
    "DeepgramCredential",
    "DeepgramSpeechEngine",
    "deepgram_available",
    "deepgram_credential",
    "deepgram_unavailable_reason",
]
