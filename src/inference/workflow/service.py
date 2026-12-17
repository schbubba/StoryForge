"""Dispatch one workflow step to its handler.

The conductor sends a resolved request; this service verifies any connection
capability, resolves the vault secret for a user connection, binds the
credential to the handler call and turns expected failures into a ``failed``
result, so the run record learns why the step stopped.
"""

from __future__ import annotations

from typing import Any

from ..contracts.exceptions import InferenceError
from ..monitoring.logging import redact
from ..security.capabilities import CapabilityError, WorkflowCapabilityVerifier
from ..storage.connections import (
    ConnectionSecretError,
    ConnectionSecretService,
)
from ..storage.credentials import (
    ActiveConnectionCredential,
    reset_active_connection_credential,
    set_active_connection_credential,
)
from ..storage.vault import SecretStore, SecretVaultError
from .artifacts import ArtifactReference, WorkflowArtifactStore
from .contracts import WorkflowStepRequest, WorkflowStepResult
from .handlers import HANDLERS, StepContext
from .step_support import failed_from_error

_PROVIDER_STEP_TYPES = frozenset(
    {"text.generate", "plan.generate", "text.review", "foreach.generate"}
)
_MEDIA_STEP_TYPES = frozenset({"media.generate"})


class WorkflowStepService:
    """The step runtime the conductor calls."""

    def __init__(
        self,
        inference: Any,
        media: Any,
        artifacts: WorkflowArtifactStore,
        *,
        secret_store: SecretStore | None = None,
        capabilities: WorkflowCapabilityVerifier | None = None,
    ) -> None:
        self.inference = inference
        self.media = media
        self.artifacts = artifacts
        self._secret_store = secret_store
        self._capabilities = capabilities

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

        service_error = self._validate_service_request(request)
        if service_error is not None:
            return WorkflowStepResult(status="failed", diagnostics=[service_error])

        if request.service_kind is not None and request.capability_token is None:
            return WorkflowStepResult(
                status="failed",
                diagnostics=[
                    f"Step '{request.step_id}' was refused: "
                    "a service connection requires a capability token."
                ],
            )

        active_credential: ActiveConnectionCredential | None = None
        if request.capability_token is not None:
            if (
                request.service_kind is None
                or request.operation is None
                or request.connection_id is None
            ):
                return WorkflowStepResult(
                    status="failed",
                    diagnostics=[
                        f"Step '{request.step_id}' was refused: "
                        "capability token has no service connection binding."
                    ],
                )
            if self._capabilities is None or not self._capabilities.configured:
                return WorkflowStepResult(
                    status="failed",
                    diagnostics=[
                        "Step "
                        f"'{request.step_id}' was refused: "
                        "Capability token verification is not configured."
                    ],
                )
            try:
                claims = self._capabilities.verify(
                    request.capability_token,
                    run_id=request.run_id,
                    step_id=request.step_id,
                    attempt=request.attempt,
                    project_id=request.project_id,
                    connection_id=request.connection_id,
                    operation=request.operation,
                )
            except CapabilityError as exc:
                return WorkflowStepResult(
                    status="failed",
                    diagnostics=[
                        f"Step '{request.step_id}' was refused: {exc}"
                    ],
                )
            bound = self._bind_active_credential(request, claims.connection_id)
            if isinstance(bound, WorkflowStepResult):
                return bound
            active_credential = bound

        context = StepContext(
            inference=self.inference,
            media=self.media,
            artifacts=self.artifacts,
        )
        token = (
            set_active_connection_credential(active_credential)
            if active_credential is not None
            else None
        )
        try:
            return await handler(request, context)
        except InferenceError as exc:
            return failed_from_error(exc, request)
        except Exception as exc:  # noqa: BLE001 - keep the run record usable
            return WorkflowStepResult(
                status="failed",
                diagnostics=[redact(f"Step '{request.step_id}' failed: {exc}")],
            )
        finally:
            if token is not None:
                reset_active_connection_credential(token)

    def _bind_active_credential(
        self,
        request: WorkflowStepRequest,
        connection_id: str | None,
    ) -> ActiveConnectionCredential | WorkflowStepResult:
        if connection_id is None:
            return WorkflowStepResult(
                status="failed",
                diagnostics=[
                    f"Step '{request.step_id}' was refused: capability has no connection."
                ],
            )
        assert request.service_kind is not None
        assert request.operation is not None
        category, _, definition_id = request.service_kind.partition(":")
        if connection_id == f"default-{category}-{definition_id}":
            return ActiveConnectionCredential(
                service_kind=request.service_kind,
                connection_id=connection_id,
                operation=request.operation,
                installation_default=True,
            )
        try:
            api_key = ConnectionSecretService(self._secret_store).resolve(connection_id)
        except SecretVaultError:
            return WorkflowStepResult(
                status="failed",
                diagnostics=[
                    f"Step '{request.step_id}' could not use connection "
                    f"'{connection_id}': connection_secret_unavailable: "
                    "The credential vault is not available"
                ],
            )
        except ConnectionSecretError as exc:
            return WorkflowStepResult(
                status="failed",
                diagnostics=[
                    f"Step '{request.step_id}' could not use connection "
                    f"'{connection_id}': {exc.code}: {redact(exc.message)}"
                ],
            )
        return ActiveConnectionCredential(
            service_kind=request.service_kind,
            connection_id=connection_id,
            operation=request.operation,
            api_key=api_key,
        )

    @staticmethod
    def _validate_service_request(request: WorkflowStepRequest) -> str | None:
        if request.service_kind is None:
            return None

        category = request.service_kind.partition(":")[0]
        if request.type_id in _PROVIDER_STEP_TYPES:
            if category != "inference" or request.operation != "chat":
                return (
                    f"Step '{request.step_id}' type '{request.type_id}' needs "
                    "service kind 'inference:*' and operation 'chat'."
                )
        elif request.type_id in _MEDIA_STEP_TYPES:
            if category != "media" or request.operation != "generate":
                return (
                    f"Step '{request.step_id}' type '{request.type_id}' needs "
                    "service kind 'media:*' and operation 'generate'."
                )
        else:
            return (
                f"Step '{request.step_id}' type '{request.type_id}' cannot use "
                "a service connection."
            )
        return None


__all__ = ["WorkflowStepService"]
