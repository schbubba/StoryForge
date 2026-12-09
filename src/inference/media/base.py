"""The media engine contract.

Engines generate bytes; they never write project state, choose artifact ids or
record lineage. The service validates and wraps their output in
:class:`MediaResponse`; the orchestrator stores it.
"""

from __future__ import annotations

from abc import ABC, abstractmethod
from collections.abc import Sequence

from ..contracts.exceptions import ConfigurationError
from ..contracts.media import (
    MediaArtifact,
    MediaEngineDescriptor,
    MediaExecution,
    MediaModality,
    MediaRequest,
)


class MediaEngine(ABC):
    """One pluggable media generator (image, voice, music, effects, video)."""

    engine_id: str = ""
    display_name: str = "unknown"
    version: str = "unknown"
    model_id: str = ""
    #: Licence that applies to the output this engine produces.
    licence: str = ""
    attribution: str | None = None
    execution: MediaExecution = MediaExecution.LOCAL
    description: str = ""
    capabilities: tuple[str, ...] = ()
    modality: MediaModality
    #: Generations this engine can run at once. A local engine that keeps one
    #: model or pipeline resident advertises one, so admission never loads a
    #: second copy.
    max_concurrency: int = 1

    def __init__(self) -> None:
        if not self.engine_id:
            raise ConfigurationError("Media engines must define a non-empty engine_id")
        if self.max_concurrency < 1:
            raise ConfigurationError(
                f"Media engine '{self.engine_id}' must advertise a max_concurrency "
                "of at least 1"
            )
        if not self.model_id or not self.licence:
            raise ConfigurationError(
                f"Media engine '{self.engine_id}' must declare model_id and licence"
            )
        if not isinstance(self.modality, MediaModality):
            raise ConfigurationError(
                f"Media engine '{self.engine_id}' must declare a modality"
            )

    @abstractmethod
    async def generate(self, request: MediaRequest) -> Sequence[MediaArtifact]:
        """Generate one or more artifacts for ``request``.

        Raise to report failure; the service converts it into a typed API error
        and the orchestrator stores a failed result.
        """

    def descriptor(self) -> MediaEngineDescriptor:
        return MediaEngineDescriptor(
            engine_id=self.engine_id,
            display_name=self.display_name,
            version=self.version,
            modality=self.modality,
            model_id=self.model_id,
            licence=self.licence,
            attribution=self.attribution,
            execution=self.execution,
            description=self.description,
            capabilities=list(self.capabilities),
        )
