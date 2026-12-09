"""Music cue generation helpers and the optional ACE-Step engine.

Looping, trimming and loudness normalization are audio work, so they live here
in the inference service. The orchestrator only asks for a duration and stores
the returned WAV.
"""

from __future__ import annotations

import math
import struct
import threading
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    import numpy as np

from ..contracts.exceptions import InvalidRequestError, MediaGenerationFailedError
from ..contracts.media import (
    MediaArtifact,
    MediaArtifactType,
    MediaExecution,
    MediaModality,
    MediaRequest,
)
from .base import MediaEngine
from .speech import rms_dbfs

DEFAULT_CUE_DBFS = -18.0
MIN_CUE_DBFS = -40.0
MAX_CUE_DBFS = -5.0
BASE_PHRASE_SECONDS = 2.0
CUE_MOODS = frozenset(
    {"action", "tense", "mystery", "sad", "hopeful", "calm", "neutral"}
)
SAMPLE_RATE = 22_050


def acestep_available() -> bool:
    """Whether the optional ACE-Step pipeline itself is importable.

    ``diffusers`` alone is not enough: an install without ``AceStepPipeline``
    would advertise an engine that can only fail at request time.
    """
    try:
        from diffusers import AceStepPipeline  # noqa: PLC0415,F401 - optional
    except Exception:  # noqa: BLE001 - a broken optional install is unavailable
        return False
    return True


def parse_music_parameters(request: MediaRequest) -> tuple[str, float, float]:
    """Validate and return ``(mood, duration_seconds, target_dbfs)``."""
    parameters = request.parameters
    mood = parameters.get("mood", "neutral").strip().lower()
    if mood not in CUE_MOODS:
        raise InvalidRequestError(
            f"Unknown music mood '{mood}'",
            details={"mood": mood, "supported": sorted(CUE_MOODS)},
        )

    duration = request.duration_seconds
    if duration is None:
        raw_duration = parameters.get("duration_seconds")
        if raw_duration is not None:
            try:
                duration = float(raw_duration)
            except ValueError as exc:
                raise InvalidRequestError(
                    "Music duration_seconds must be a number",
                    details={"duration_seconds": raw_duration},
                ) from exc
    duration = 8.0 if duration is None else duration
    if not math.isfinite(duration) or duration < 0.5 or duration > 600:
        raise InvalidRequestError(
            "Music duration must be 0.5 to 600 seconds",
            details={"duration_seconds": duration},
        )

    raw_level = parameters.get("target_level_dbfs", str(DEFAULT_CUE_DBFS))
    try:
        level = float(raw_level)
    except ValueError as exc:
        raise InvalidRequestError(
            "Music target_level_dbfs must be a number",
            details={"target_level_dbfs": raw_level},
        ) from exc
    if not math.isfinite(level) or level < MIN_CUE_DBFS or level > MAX_CUE_DBFS:
        raise InvalidRequestError(
            f"Music target level must be {MIN_CUE_DBFS:g} to {MAX_CUE_DBFS:g} dBFS",
            details={"target_level_dbfs": level},
        )
    return mood, duration, level


def _normalize_int16(samples: np.ndarray, target_dbfs: float) -> np.ndarray:
    """Scale int16 samples to an RMS target without clipping.

    Uses an exact int64 sum for the mean square, so the level and the resulting
    bytes match ``speech.normalize_rms`` while staying vectorized.
    """
    import numpy as np  # noqa: PLC0415 - optional dependency

    if samples.size == 0:
        return samples.astype(np.int16, copy=False)
    squares = np.square(samples.astype(np.int64))
    mean_square = int(np.sum(squares, dtype=np.int64)) / samples.size
    if mean_square <= 0:
        return samples.astype(np.int16, copy=False)
    current = 20.0 * math.log10(math.sqrt(mean_square) / 32768.0)
    gain = 10.0 ** ((target_dbfs - current) / 20.0)
    peak = int(np.max(np.abs(samples.astype(np.int32))))
    if peak * gain > 32767:
        gain = 32767 / peak
    scaled = np.rint(samples.astype(np.float64) * gain)
    return np.clip(scaled, -32768, 32767).astype(np.int16)


def _pcm16_wav(samples: np.ndarray, sample_rate: int) -> bytes:
    """Encode mono int16 samples as a WAV file without a Python int list."""
    data = samples.astype("<i2", copy=False).tobytes()
    return (
        b"RIFF"
        + struct.pack("<I", 36 + len(data))
        + b"WAVEfmt "
        + struct.pack("<IHHIIHH", 16, 1, 1, sample_rate, sample_rate * 2, 2, 16)
        + b"data"
        + struct.pack("<I", len(data))
        + data
    )


def render_cue_wav(
    *,
    mood: str,
    duration_seconds: float,
    seed: int,
    target_dbfs: float = DEFAULT_CUE_DBFS,
    sample_rate: int = SAMPLE_RATE,
) -> bytes:
    """Loop a deterministic phrase and trim it to the exact cue length."""
    import numpy as np  # noqa: PLC0415 - optional dependency

    base_frames = max(1, int(sample_rate * BASE_PHRASE_SECONDS))
    frames = max(1, int(round(sample_rate * duration_seconds)))
    mood_offset = {
        "action": 0.0,
        "tense": 1.5,
        "mystery": 3.0,
        "sad": 4.5,
        "hopeful": 6.0,
        "calm": 7.5,
        "neutral": 2.25,
    }[mood]
    phase = (seed % 360) * math.pi / 180.0
    base = np.empty(base_frames, dtype=np.int16)
    for index in range(base_frames):
        position = index / sample_rate
        value = (
            0.35 * math.sin(2 * math.pi * 110.0 * position + phase)
            + 0.2 * math.sin(2 * math.pi * 165.0 * position + mood_offset)
            + 0.1 * math.sin(2 * math.pi * 220.0 * position + phase / 2)
        )
        base[index] = int(value * 32767)

    looped = np.resize(base, frames)
    return _pcm16_wav(_normalize_int16(looped, target_dbfs), sample_rate)


class AceStepMusicEngine(MediaEngine):
    """Optional local ACE-Step engine, loaded only when diffusers is present."""

    engine_id = "ace-step"
    display_name = "ACE-Step music"
    version = "1.0.0"
    model_id = "ACE-Step/ACE-Step-v1-5"
    licence = "MIT"
    attribution = "ACE-Step contributors"
    execution = MediaExecution.LOCAL
    description = "Local ACE-Step music generation; requires optional weights."
    capabilities = ("music", "local")
    modality = MediaModality.MUSIC

    def __init__(self) -> None:
        # Through the base class, so the engine-id, model, licence and modality
        # checks run for this engine too.
        super().__init__()
        self._pipeline = None
        self._pipeline_lock = threading.Lock()

    def _load_pipeline(self):
        from diffusers import AceStepPipeline  # noqa: PLC0415

        return AceStepPipeline.from_pretrained(self.model_id)

    def _get_pipeline(self):
        """The loaded pipeline, built once even under concurrent first calls."""
        with self._pipeline_lock:
            if self._pipeline is None:
                self._pipeline = self._load_pipeline()
            return self._pipeline

    async def generate(self, request: MediaRequest) -> list[MediaArtifact]:
        mood, duration, level = parse_music_parameters(request)
        try:
            import numpy as np  # noqa: PLC0415
            import torch  # noqa: PLC0415
        except ImportError as exc:  # pragma: no cover - optional dependency
            raise MediaGenerationFailedError(
                "ACE-Step needs numpy and torch",
                details={"engine_id": self.engine_id},
            ) from exc

        pipeline = self._get_pipeline()
        try:
            generator = torch.Generator().manual_seed(request.seed)
            result = pipeline(
                prompt=f"{mood} instrumental score. {request.prompt}",
                lyrics="",
                audio_duration=duration,
                num_inference_steps=8,
                generator=generator,
            )
            audio = result.audios[0]
            samples = (
                audio.detach().cpu().numpy()
                if hasattr(audio, "detach")
                else np.asarray(audio)
            )
            mono = samples.reshape(-1)
            peak = float(np.max(np.abs(mono))) if mono.size else 0.0
            if peak <= 0:
                raise ValueError("ACE-Step returned silence")
            pcm = np.trunc(mono / peak * 32767.0).astype(np.int16)
            frames = max(1, int(round(48_000 * duration)))
            looped = np.resize(pcm, frames)
            content = _pcm16_wav(_normalize_int16(looped, level), 48_000)
        except Exception as exc:  # pragma: no cover - model path
            raise MediaGenerationFailedError(
                f"ACE-Step generation failed: {exc}",
                details={"engine_id": self.engine_id},
            ) from exc

        return [
            MediaArtifact(
                artifact_type=MediaArtifactType.AUDIO,
                media_type="audio/wav",
                file_name="cue.wav",
                content_base64=__import__("base64").b64encode(content).decode("ascii"),
                byte_length=len(content),
                duration_seconds=duration,
            )
        ]


__all__ = [
    "AceStepMusicEngine",
    "CUE_MOODS",
    "acestep_available",
    "parse_music_parameters",
    "render_cue_wav",
    "rms_dbfs",
]
