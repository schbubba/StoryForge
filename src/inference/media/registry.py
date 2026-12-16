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

from ..contracts.exceptions import ConfigurationError
from ..contracts.responses import MediaEngineAvailability
from .availability import optional_engine_reason
from .base import MediaEngine
from .facts import (
    MediaEngineFacts,
    media_facts_from_catalog,
    rest_media_definitions,
    shipped_media_catalog,
)
from .fakes import (
    FakeImageEngine,
    FakeMusicEngine,
    FakeSoundEffectEngine,
    FakeSpeechEngine,
    FakeVideoEngine,
)
from .rest import RestMediaEngine, api_key_variable, needs_api_key, rest_api_key


def _create_kokoro(facts: MediaEngineFacts) -> MediaEngine:
    from .speech import KokoroSpeechEngine  # noqa: PLC0415 - optional, heavy import

    return KokoroSpeechEngine(facts)


def _create_ace_step(facts: MediaEngineFacts) -> MediaEngine:
    from .music import AceStepMusicEngine  # noqa: PLC0415 - optional, heavy import

    return AceStepMusicEngine(facts)


def _create_deepgram(facts: MediaEngineFacts) -> MediaEngine:
    from .hosted import DeepgramSpeechEngine, deepgram_credential  # noqa: PLC0415

    credential = deepgram_credential(warn_legacy=True)
    return DeepgramSpeechEngine(credential.api_key or "", facts=facts)


def _hosted_reason() -> str | None:
    from .hosted import deepgram_available, deepgram_unavailable_reason  # noqa: PLC0415

    return None if deepgram_available() else deepgram_unavailable_reason()


@dataclass(frozen=True, slots=True)
class _OptionalEngine:
    """An engine that joins the catalog only when its availability check passes."""

    engine_id: str
    create: Callable[[MediaEngineFacts], MediaEngine]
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
    catalog=None,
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

    A ``rest`` media definition joins as one hosted engine, or is reported
    unavailable when its key is missing. That is the path a new provider takes
    without Python changes.

    The rows are sorted by engine id, so the report does not depend on the order
    in which engines join the catalog.
    """
    includes = {
        "kokoro": include_kokoro,
        "deepgram-aura-2": include_deepgram,
        "ace-step": include_ace_step,
    }
    source = catalog if catalog is not None else shipped_media_catalog()
    facts = media_facts_from_catalog(source)
    engines: list[MediaEngine] = []
    availability: list[MediaEngineAvailability] = []

    def add(
        engine_id: str, create: Callable[[MediaEngineFacts], MediaEngine]
    ) -> None:
        """Join the catalog, or report why the engine cannot start."""
        row = facts.get(engine_id)
        if row is None:
            availability.append(
                MediaEngineAvailability(
                    engine_id=engine_id,
                    available=False,
                    reason="no media definition names this engine",
                )
            )
            return
        try:
            engine = create(row)
        except ConfigurationError as exc:
            availability.append(
                MediaEngineAvailability(
                    engine_id=engine_id, available=False, reason=str(exc)
                )
            )
            return
        engines.append(engine)
        availability.append(_available(engine_id))

    for fake in (
        ("fake-image", FakeImageEngine),
        ("fake-speech", FakeSpeechEngine),
        ("fake-music", FakeMusicEngine),
        ("fake-sound-effect", FakeSoundEffectEngine),
        ("fake-video", FakeVideoEngine),
    ):
        add(fake[0], fake[1])

    def join(spec: _OptionalEngine) -> None:
        add(spec.engine_id, spec.create)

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

    for definition, row in rest_media_definitions(source):
        if (
            needs_api_key(definition)
            and rest_api_key(definition) is None
            and "none" not in definition.auth.schemes
        ):
            availability.append(
                MediaEngineAvailability(
                    engine_id=row.engine_id,
                    available=False,
                    reason=f"{api_key_variable(definition)} is not set",
                )
            )
            continue
        try:
            engines.append(RestMediaEngine(row, definition))
            availability.append(
                MediaEngineAvailability(engine_id=row.engine_id, available=True)
            )
        except ConfigurationError as exc:
            availability.append(
                MediaEngineAvailability(
                    engine_id=row.engine_id, available=False, reason=str(exc)
                )
            )

    return engines, sorted(availability, key=lambda row: row.engine_id)


def default_media_engines(
    *, catalog=None, **options: bool | None
) -> list[MediaEngine]:
    """Every engine this build can run; see ``media_catalog_and_availability``."""
    engines, _ = media_catalog_and_availability(catalog=catalog, **options)
    return engines


__all__ = ["default_media_engines", "media_catalog_and_availability"]
