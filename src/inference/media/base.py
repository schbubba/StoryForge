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
from .facts import MediaEngineFacts, facts_for


class MediaEngine(ABC):
    """One pluggable media generator (image, voice, music, effects, video).

    The class owns the pipeline and one identity fact: ``engine_id``. Everything
    a caller sees comes from that engine's shipped definition.
    """

    engine_id: str = ""
    #: Capability ids the pipeline really implements. A definition may name a
    #: subset, never add one. This is behavior, so it stays in code.
    supported_capabilities: tuple[str, ...] = ()
    #: Generations this engine can run at once. A local engine that keeps one
    #: model or pipeline resident advertises one, so admission never loads a
    #: second copy.
    max_concurrency: int = 1

    def __init__(self, facts: MediaEngineFacts | None = None) -> None:
        if not self.engine_id:
            raise ConfigurationError("Media engines must define a non-empty engine_id")
        if self.max_concurrency < 1:
            raise ConfigurationError(
                f"Media engine '{self.engine_id}' must advertise a max_concurrency "
                "of at least 1"
            )
        try:
            if facts is None:
                facts = facts_for(self.engine_id)
        except LookupError as exc:
            # A test double or an embedding build may state its own facts on the
            # class. A shipped engine has none and needs its definition.
            if not getattr(type(self), "model_id", ""):
                raise ConfigurationError(str(exc)) from exc
            self.model_id = type(self).model_id
            self.licence = getattr(type(self), "licence", "")
            self.display_name = getattr(type(self), "display_name", "unknown")
            self.version = getattr(type(self), "version", "unknown")
            self.attribution = getattr(type(self), "attribution", None)
            self.execution = getattr(type(self), "execution", MediaExecution.LOCAL)
            self.description = getattr(type(self), "description", "")
            self.capabilities = getattr(type(self), "capabilities", ())
            self.modality = getattr(type(self), "modality", None)
        else:
            self.display_name = facts.display_name
            self.version = facts.version
            self.model_id = facts.model_id
            self.licence = facts.licence
            self.attribution = facts.attribution
            self.execution = facts.execution
            self.description = facts.description
            self.capabilities = facts.capabilities
            self.modality = facts.modality
            unsupported = sorted(
                set(self.capabilities) - set(type(self).supported_capabilities)
            )
            if unsupported:
                raise ConfigurationError(
                    f"Media engine '{self.engine_id}' does not implement "
                    f"capabilities: {', '.join(unsupported)}"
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
