"""The explicit set of media engines this build ships.

Adding an engine means adding it to the base catalog or the optional specs in
``registry.py``; there is no discovery, entry-point scanning or loading from
disk. Selection is by explicit id or by a unique modality match.
"""

from __future__ import annotations

from collections.abc import Sequence

from ..contracts.exceptions import (
    InvalidRequestError,
    MediaEngineNotFoundError,
    ProviderAlreadyRegisteredError,
)
from ..contracts.media import MediaEngineDescriptor, MediaModality, MediaRequest
from .base import MediaEngine


class MediaEngineCatalog:
    """In-memory, compile-time catalog of media engines."""

    def __init__(self, engines: Sequence[MediaEngine]) -> None:
        by_id: dict[str, MediaEngine] = {}
        for engine in engines:
            if engine.engine_id in by_id:
                raise ProviderAlreadyRegisteredError(
                    f"Media engine '{engine.engine_id}' is registered more than once",
                    details={"registered": sorted(by_id)},
                )
            by_id[engine.engine_id] = engine
        self._engines = by_id

    def get(self, engine_id: str) -> MediaEngine:
        try:
            return self._engines[engine_id]
        except KeyError as exc:
            raise MediaEngineNotFoundError(
                f"Unknown media engine '{engine_id}'",
                details={"registered": sorted(self._engines)},
            ) from exc

    def ids(self) -> list[str]:
        return sorted(self._engines)

    def all(self) -> list[MediaEngine]:
        return [self._engines[engine_id] for engine_id in self.ids()]

    def for_modality(self, modality: MediaModality) -> list[MediaEngine]:
        return [engine for engine in self.all() if engine.modality is modality]

    def descriptors(self) -> list[MediaEngineDescriptor]:
        return [engine.descriptor() for engine in self.all()]

    def resolve(
        self,
        request: MediaRequest,
        *,
        unavailable: frozenset[str] = frozenset(),
    ) -> MediaEngine:
        """Choose the engine, or explain precisely why no choice is possible."""
        if request.engine is not None:
            if request.engine in unavailable:
                raise MediaEngineNotFoundError(
                    f"Unknown media engine '{request.engine}'",
                    details={"registered": sorted(set(self._engines) - unavailable)},
                )
            engine = self.get(request.engine)
            if engine.modality is not request.modality:
                raise InvalidRequestError(
                    f"Engine '{engine.engine_id}' generates "
                    f"'{engine.modality.value}', not '{request.modality.value}'",
                    details={
                        "engine_id": engine.engine_id,
                        "modality": request.modality.value,
                    },
                )
            return engine

        candidates = [
            engine
            for engine in self.for_modality(request.modality)
            if engine.engine_id not in unavailable
        ]
        if not candidates:
            raise MediaEngineNotFoundError(
                f"No media engine generates '{request.modality.value}'",
                details={"modality": request.modality.value},
            )
        if len(candidates) > 1:
            raise InvalidRequestError(
                f"Several media engines generate '{request.modality.value}'; "
                "name one explicitly",
                details={
                    "candidates": [engine.engine_id for engine in candidates],
                    "modality": request.modality.value,
                },
            )
        return candidates[0]

    def __len__(self) -> int:
        return len(self._engines)

    def __contains__(self, engine_id: object) -> bool:
        return engine_id in self._engines
