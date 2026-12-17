"""Media engine composition: the catalog and why an optional engine is absent.

The deterministic fakes state the contract. This module decides which optional
engines join them in this build: the import-probed local engines, and the hosted
engine that needs an API key. Composition used to live beside the fakes, which
put build policy in a module that only describes the contract.

The answer is one ``MediaEngineAvailability`` per engine, so the capability
report reads exactly what the probe decided.
"""

from __future__ import annotations

from collections.abc import Callable, Mapping
from dataclasses import dataclass

from ..contracts.exceptions import ConfigurationError
from ..contracts.responses import MediaEngineAvailability
from ..storage.credentials import (
    CredentialResolver,
    active_connection_api_key,
)
from ..storage.vault import SecretStore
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
from .rest import RestMediaEngine, api_key_variable, needs_api_key, rest_credential


def _create_kokoro(facts: MediaEngineFacts) -> MediaEngine:
    from .speech import KokoroSpeechEngine  # noqa: PLC0415 - optional, heavy import

    return KokoroSpeechEngine(facts)


def _create_ace_step(facts: MediaEngineFacts) -> MediaEngine:
    from .music import AceStepMusicEngine  # noqa: PLC0415 - optional, heavy import

    return AceStepMusicEngine(facts)


Environ = Mapping[str, str] | None


def _create_deepgram(
    facts: MediaEngineFacts,
    resolver: CredentialResolver,
    environ: Environ,
) -> MediaEngine:
    from .hosted import (  # noqa: PLC0415
        DeepgramSpeechEngine,
        deepgram_credential,
    )

    def current_key() -> str | None:
        return active_connection_api_key(
            f"media:{facts.engine_id}",
            "generate",
            lambda: deepgram_credential(
                environ=environ, credential_resolver=resolver
            ).api_key,
        )

    return DeepgramSpeechEngine(facts=facts, api_key_provider=current_key)


def _hosted_reason(resolver: CredentialResolver, environ: Environ) -> str | None:
    from .hosted import deepgram_available, deepgram_unavailable_reason  # noqa: PLC0415

    return (
        None
        if deepgram_available(environ=environ, credential_resolver=resolver)
        else deepgram_unavailable_reason()
    )


@dataclass(frozen=True, slots=True)
class _OptionalEngine:
    """An engine that joins the catalog only when its availability check passes."""

    engine_id: str
    create: Callable[[MediaEngineFacts, CredentialResolver, Environ], MediaEngine]
    reason: Callable[[CredentialResolver, Environ], str | None]


_OPTIONAL_ENGINES = (
    _OptionalEngine(
        "kokoro",
        lambda facts, _resolver, _environ: _create_kokoro(facts),
        lambda _resolver, _environ: optional_engine_reason(
            "kokoro", "kokoro", "KPipeline"
        ),
    ),
    _OptionalEngine("deepgram-aura-2", _create_deepgram, _hosted_reason),
    _OptionalEngine(
        "ace-step",
        lambda facts, _resolver, _environ: _create_ace_step(facts),
        lambda _resolver, _environ: optional_engine_reason(
            "ace-step", "diffusers", "AceStepPipeline"
        ),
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
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
    environ: Mapping[str, str] | None = None,
    live_credentials: bool = False,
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
    resolver = credential_resolver or CredentialResolver(secret_store)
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
        def build(row: MediaEngineFacts) -> MediaEngine:
            return spec.create(row, resolver, environ)

        add(spec.engine_id, build)

    for spec in _OPTIONAL_ENGINES:
        include = includes[spec.engine_id]
        if include is False:
            continue
        if spec.engine_id == "deepgram-aura-2" and live_credentials:
            reason = None if include is True else spec.reason(resolver, environ)
            row = facts.get(spec.engine_id)
            if row is None:
                availability.append(
                    MediaEngineAvailability(
                        engine_id=spec.engine_id,
                        available=False,
                        reason="no media definition names this engine",
                    )
                )
                continue
            try:
                engines.append(spec.create(row, resolver, environ))
                availability.append(
                    MediaEngineAvailability(
                        engine_id=spec.engine_id,
                        available=reason is None,
                        reason=reason,
                    )
                )
            except ConfigurationError as exc:
                availability.append(
                    MediaEngineAvailability(
                        engine_id=spec.engine_id, available=False, reason=str(exc)
                    )
                )
            continue
        if spec.engine_id == "deepgram-aura-2" and include is True:
            join(spec)
            continue
        if include is True:
            join(spec)
            continue
        reason = spec.reason(resolver, environ)
        if reason is None:
            join(spec)
        else:
            availability.append(
                MediaEngineAvailability(
                    engine_id=spec.engine_id, available=False, reason=reason
                )
            )

    for definition, row in rest_media_definitions(source):
        credential = rest_credential(
            definition,
            environ=environ,
            credential_resolver=resolver,
        )
        missing_key = (
            needs_api_key(definition)
            and credential.api_key is None
            and "none" not in definition.auth.schemes
        )
        if missing_key and not live_credentials:
            availability.append(
                MediaEngineAvailability(
                    engine_id=row.engine_id,
                    available=False,
                    reason=f"{api_key_variable(definition)} is not set",
                )
            )
            continue
        try:
            engines.append(
                RestMediaEngine(
                    row,
                    definition,
                    credential_resolver=resolver,
                    environ=environ,
                )
            )
            availability.append(
                MediaEngineAvailability(
                    engine_id=row.engine_id,
                    available=not missing_key,
                    reason=(
                        f"{api_key_variable(definition)} is not set"
                        if missing_key
                        else None
                    ),
                )
            )
        except ConfigurationError as exc:
            availability.append(
                MediaEngineAvailability(
                    engine_id=row.engine_id, available=False, reason=str(exc)
                )
            )

    return engines, sorted(availability, key=lambda row: row.engine_id)


def media_engine_availability(
    engines: list[MediaEngine],
    *,
    catalog=None,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
    environ: Mapping[str, str] | None = None,
    base: list[MediaEngineAvailability] | None = None,
) -> list[MediaEngineAvailability]:
    """Refresh credential-backed availability rows for the live store."""
    from .hosted import (  # noqa: PLC0415
        DEEPGRAM_DEFINITION_ID,
        deepgram_credential,
        deepgram_unavailable_reason,
    )

    resolver = credential_resolver or CredentialResolver(secret_store)
    source = catalog if catalog is not None else shipped_media_catalog()
    rows = {row.engine_id: row for row in (base or [])}
    by_id = {engine.engine_id: engine for engine in engines}

    if DEEPGRAM_DEFINITION_ID in by_id:
        credential = deepgram_credential(
            environ=environ,
            credential_resolver=resolver,
        )
        rows[DEEPGRAM_DEFINITION_ID] = MediaEngineAvailability(
            engine_id=DEEPGRAM_DEFINITION_ID,
            available=credential.api_key is not None,
            reason=None if credential.api_key else deepgram_unavailable_reason(),
        )

    for definition, row in rest_media_definitions(source):
        if row.engine_id not in by_id:
            continue
        credential = rest_credential(
            definition,
            environ=environ,
            credential_resolver=resolver,
        )
        missing_key = (
            needs_api_key(definition)
            and credential.api_key is None
            and "none" not in definition.auth.schemes
        )
        rows[row.engine_id] = MediaEngineAvailability(
            engine_id=row.engine_id,
            available=not missing_key,
            reason=(
                f"{api_key_variable(definition)} is not set" if missing_key else None
            ),
        )

    return sorted(rows.values(), key=lambda row: row.engine_id)


def default_media_engines(
    *,
    catalog=None,
    include_kokoro: bool | None = None,
    include_deepgram: bool | None = None,
    include_ace_step: bool | None = None,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
    environ: Mapping[str, str] | None = None,
    live_credentials: bool = False,
) -> list[MediaEngine]:
    """Every engine this build can run; see ``media_catalog_and_availability``."""
    engines, _ = media_catalog_and_availability(
        catalog=catalog,
        include_kokoro=include_kokoro,
        include_deepgram=include_deepgram,
        include_ace_step=include_ace_step,
        secret_store=secret_store,
        credential_resolver=credential_resolver,
        environ=environ,
        live_credentials=live_credentials,
    )
    return engines


__all__ = [
    "default_media_engines",
    "media_catalog_and_availability",
    "media_engine_availability",
]
