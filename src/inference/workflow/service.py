"""Dispatch one workflow step to its handler.

The conductor sends a resolved request; this service chooses the handler and
turns an expected failure into a ``failed`` result, so the run record learns why
the step stopped instead of receiving an HTTP error.
"""

from __future__ import annotations

from typing import Any

from ..contracts.exceptions import InferenceError
from .artifacts import ArtifactReference, WorkflowArtifactStore
from .contracts import WorkflowStepRequest, WorkflowStepResult
from .handlers import HANDLERS, StepContext


class WorkflowStepService:
    """The step runtime the conductor calls."""

    def __init__(
        self,
        inference: Any,
        media: Any,
        artifacts: WorkflowArtifactStore,
    ) -> None:
        self.inference = inference
        self.media = media
        self.artifacts = artifacts

    def store_artifact(self, data: bytes, media_type: str) -> ArtifactReference:
        """Write input bytes to the artifact store and return their reference."""
        return self.artifacts.put_bytes(data, media_type)

    def read_artifact(self, artifact_id: str) -> tuple[bytes, str]:
        """Read one stored artifact's bytes and media type."""
        return self.artifacts.read_bytes(artifact_id)

    async def execute(self, request: WorkflowStepRequest) -> WorkflowStepResult:
        handler = HANDLERS.get(f"{request.type_id}@{request.type_version}")
        if handler is None:
            return WorkflowStepResult(
                status="failed",
                diagnostics=[
                    f"Unsupported step type '{request.type_id}@{request.type_version}'."
                ],
            )

        context = StepContext(
            inference=self.inference,
            media=self.media,
            artifacts=self.artifacts,
        )
        try:
            return await handler(request, context)
        except InferenceError as exc:
            return WorkflowStepResult(status="failed", diagnostics=[exc.message])
        except Exception as exc:  # noqa: BLE001 - keep the run record usable
            return WorkflowStepResult(
                status="failed",
                diagnostics=[f"Step '{request.step_id}' failed: {exc}"],
            )


__all__ = ["WorkflowStepService"]
