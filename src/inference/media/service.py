"""Media generation service: resolve an engine, run it, wrap the output.

The service owns validation and provenance. Engines only produce bytes.
"""

from __future__ import annotations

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
from .base import MediaEngine
from .catalog import MediaEngineCatalog


class MediaService:
    def __init__(self, engines: MediaEngineCatalog) -> None:
        self.engines = engines

    def descriptors(self) -> list[MediaEngineDescriptor]:
        return self.engines.descriptors()

    async def generate(self, request: MediaRequest) -> MediaResponse:
        engine = self.engines.resolve(request)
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
