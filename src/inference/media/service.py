"""Media generation service: resolve an engine, admit it, run it, wrap the output.

The service owns validation, admission and provenance. Engines only produce bytes.
"""

from __future__ import annotations

from collections.abc import Callable, Sequence
from typing import TYPE_CHECKING

from pydantic import ValidationError

from ..contracts.exceptions import InferenceError, MediaGenerationFailedError
from ..contracts.media import (
    MediaEngineDescriptor,
    MediaProvenance,
    MediaRequest,
    MediaResponse,
    MediaStatus,
)
from ..contracts.models import utc_now
from ..contracts.responses import MediaEngineAvailability
from ..storage.credentials import (
    ConnectionCredentialMismatchError,
    current_connection_credential,
    require_active_connection,
)
from .base import MediaEngine
from .catalog import MediaEngineCatalog

if TYPE_CHECKING:  # services re-exports the capability service, so importing it
    from ..services.admission import AdmissionController  # at runtime would cycle


class MediaService:
    def __init__(
        self,
        engines: MediaEngineCatalog,
        availability: Sequence[MediaEngineAvailability] | None = None,
        *,
        admission: AdmissionController,
        availability_provider: Callable[[], Sequence[MediaEngineAvailability]] | None = None,
    ) -> None:
        self.engines = engines
        #: One gate per engine, shared with text inference's queue settings.
        self._admission = admission
        #: Every engine this build ships, including optional ones it cannot run.
        rows = (
            availability
            if availability is not None
            else [
                MediaEngineAvailability(engine_id=engine_id, available=True)
                for engine_id in self.engines.ids()
            ]
        )
        self._availability = sorted(
            (row.model_copy() for row in rows), key=lambda row: row.engine_id
        )
        self._availability_provider = availability_provider

    def descriptors(self) -> list[MediaEngineDescriptor]:
        return self.engines.descriptors()

    def availability(self) -> list[MediaEngineAvailability]:
        """Every engine this build ships, with the reason a missing one is absent."""
        rows = (
            self._availability_provider()
            if self._availability_provider is not None
            else self._availability
        )
        return [row.model_copy() for row in rows]

    async def generate(self, request: MediaRequest) -> MediaResponse:
        """Generate one response, holding one of the engine's slots throughout.

        An unknown engine is a 404 before any slot is taken, and a busy engine
        answers 429 with ``Retry-After`` instead of loading another pipeline.
        """
        active = current_connection_credential()
        unavailable = frozenset(
            row.engine_id for row in self.availability() if not row.available
        )
        if active is not None:
            if active.operation != "generate" or not active.service_kind.startswith(
                "media:"
            ):
                raise ConnectionCredentialMismatchError(
                    "The active connection cannot be used by this media engine"
                )
            active_engine_id = active.service_kind.removeprefix("media:")
            if request.engine is not None and request.engine != active_engine_id:
                raise ConnectionCredentialMismatchError(
                    "The active connection cannot be used by this media engine"
                )
            # A user connection supplies the credential for its own engine, so
            # a missing installation key must not hide that engine here.
            unavailable = frozenset(
                engine_id
                for engine_id in self.engines.ids()
                if engine_id != active_engine_id
            )
        engine = self.engines.resolve(request, unavailable=unavailable)
        require_active_connection(f"media:{engine.engine_id}", "generate")
        lease = await self._admission.admit_media_engine(
            engine.engine_id, engine.max_concurrency
        )
        try:
            return await self._run(engine, request)
        finally:
            lease.release()

    async def _run(self, engine: MediaEngine, request: MediaRequest) -> MediaResponse:
        started_at = utc_now()
        try:
            artifacts = list(await engine.generate(request))
        except InferenceError:
            raise
        except Exception as exc:  # noqa: BLE001 - engine failures are typed
            raise MediaGenerationFailedError(
                f"Media engine '{engine.engine_id}' failed: {exc}",
                details={"engine_id": engine.engine_id},
            ) from exc

        if not artifacts:
            raise MediaGenerationFailedError(
                f"Media engine '{engine.engine_id}' returned no artifacts",
                details={"engine_id": engine.engine_id},
            )

        completed_at = utc_now()
        try:
            return MediaResponse(
                request_id=request.request_id,
                status=MediaStatus.SUCCEEDED,
                modality=request.modality,
                artifacts=artifacts,
                provenance=MediaProvenance(
                    engine_id=engine.engine_id,
                    engine_version=engine.version,
                    model_id=engine.model_id,
                    licence=engine.licence,
                    attribution=engine.attribution,
                    execution=engine.execution,
                    seed=request.seed,
                    parameters=request.parameter_map(),
                    inputs=request.inputs,
                    started_at=started_at,
                    completed_at=completed_at,
                ),
            )
        except ValidationError as exc:
            raise MediaGenerationFailedError(
                f"Media engine '{engine.engine_id}' returned output that does "
                "not satisfy the media contract",
                details={"engine_id": engine.engine_id},
            ) from exc


__all__ = ["MediaService", "MediaEngine"]
