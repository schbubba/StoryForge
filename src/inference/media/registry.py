"""Media engine composition: the catalog and why an optional engine is absent.

The deterministic fakes state the contract. This module decides which optional
engines join them in this build: the import-probed local engines, and the hosted
engine that needs an API key. Composition used to live beside the fakes, which
put build policy in a module that only describes the contract.

The answer is one ``MediaEngineAvailability`` per engine, so the capability
report reads exactly what the probe decided.
"""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass

from ..contracts.responses import MediaEngineAvailability
from .availability import optional_engine_reason
from .base import MediaEngine
from .fakes import (
    FakeImageEngine,
    FakeMusicEngine,
    FakeSoundEffectEngine,
    FakeSpeechEngine,
    FakeVideoEngine,
)


def _create_kokoro() -> MediaEngine:
    from .speech import KokoroSpeechEngine  # noqa: PLC0415 - optional, heavy import

    return KokoroSpeechEngine()


def _create_ace_step() -> MediaEngine:
    from .music import AceStepMusicEngine  # noqa: PLC0415 - optional, heavy import

    return AceStepMusicEngine()


def _create_deepgram() -> MediaEngine:
    from .hosted import DeepgramSpeechEngine  # noqa: PLC0415 - opt-in engine

    return DeepgramSpeechEngine()


def _hosted_reason() -> str | None:
    from .hosted import deepgram_available, deepgram_unavailable_reason  # noqa: PLC0415

    return None if deepgram_available() else deepgram_unavailable_reason()


@dataclass(frozen=True, slots=True)
class _OptionalEngine:
    """An engine that joins the catalog only when its availability check passes."""

    engine_id: str
    create: Callable[[], MediaEngine]
    reason: Callable[[], str | None]


_OPTIONAL_ENGINES = (
    _OptionalEngine(
        "kokoro",
        _create_kokoro,
        lambda: optional_engine_reason("kokoro", "kokoro", "KPipeline"),
    ),
    _OptionalEngine("deepgram-aura-2", _create_deepgram, _hosted_reason),
    _OptionalEngine(
        "ace-step",
        _create_ace_step,
        lambda: optional_engine_reason("ace-step", "diffusers", "AceStepPipeline"),
    ),
)


def _available(engine_id: str) -> MediaEngineAvailability:
    return MediaEngineAvailability(engine_id=engine_id, available=True)


def media_catalog_and_availability(
    *,
    include_kokoro: bool | None = None,
    include_deepgram: bool | None = None,
    include_ace_step: bool | None = None,
) -> tuple[list[MediaEngine], list[MediaEngineAvailability]]:
    """Every engine this build ships, plus one availability row for each.

    Kokoro and ACE-Step are optional dependencies, so they join only when their
    pipeline class imports. Deepgram is hosted, so it joins only when an API key
    is configured; it is never selected for an unnamed request either way. An
    explicit ``include_*`` states an operator or test decision and bypasses the
    check.

    The rows are sorted by engine id, so the report does not depend on the order
    in which engines join the catalog.
    """
    includes = {
        "kokoro": include_kokoro,
        "deepgram-aura-2": include_deepgram,
        "ace-step": include_ace_step,
    }
    engines: list[MediaEngine] = [
        FakeImageEngine(),
        FakeSpeechEngine(),
        FakeMusicEngine(),
        FakeSoundEffectEngine(),
        FakeVideoEngine(),
    ]
    availability = [_available(engine.engine_id) for engine in engines]

    def join(spec: _OptionalEngine) -> None:
        engines.append(spec.create())
        availability.append(_available(spec.engine_id))

    for spec in _OPTIONAL_ENGINES:
        include = includes[spec.engine_id]
        if include is False:
            continue
        if include is True:
            join(spec)
            continue
        reason = spec.reason()
        if reason is None:
            join(spec)
        else:
            availability.append(
                MediaEngineAvailability(
                    engine_id=spec.engine_id, available=False, reason=reason
                )
            )

    return engines, sorted(availability, key=lambda row: row.engine_id)


def default_media_engines(**options: bool | None) -> list[MediaEngine]:
    """Every engine this build can run; see ``media_catalog_and_availability``."""
    engines, _ = media_catalog_and_availability(**options)
    return engines


__all__ = ["default_media_engines", "media_catalog_and_availability"]
