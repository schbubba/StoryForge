"""Dispatch one workflow step to its handler.

The conductor sends a resolved request; this service verifies any connection
capability, resolves the vault secret for a user connection, binds the
credential to the handler call and turns expected failures into a ``failed``
result, so the run record learns why the step stopped.
"""

from __future__ import annotations

from typing import Any

from ..contracts.diagnostics import occurrence_to_event
from ..contracts.exceptions import InferenceError
from ..monitoring.diagnostics import (
    build_error_occurrence,
    build_occurrence,
    occurrence_log_extra,
    provider_error_code,
)
from ..monitoring.logging import (
    bind_log_context,
    clear_log_context,
    current_log_context,
    get_logger,
    redact,
)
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

logger = get_logger(__name__)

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
        trace_id = request.trace_id or current_log_context().get("trace_id")
        log_token = bind_log_context(
            **{
                "trace_id": trace_id,
                "run_id": request.run_id,
                "step_id": request.step_id,
                "attempt": request.attempt,
                "project_id": request.project_id,
                "workflow_id": request.workflow_id,
                "workflow_version": request.workflow_version,
            }
        )
        try:
            return await self._execute(request, trace_id)
        finally:
            clear_log_context(log_token)

    def _failure_result(
        self,
        request: WorkflowStepRequest,
        *,
        code: str,
        message: str,
        trace_id: str | None,
        operation: str = "workflow.step.execute",
        error: BaseException | None = None,
        provider: str | None = None,
        model: str | None = None,
        request_id: str | None = None,
        extra_diagnostics: list[str] | None = None,
    ) -> WorkflowStepResult:
        context = {
            "code": code,
            "operation": operation,
            "source_boundary": "workflow.runtime",
            "trace_id": trace_id,
            "request_id": request_id,
            "run_id": request.run_id,
            "step_id": request.step_id,
            "attempt": request.attempt,
            "project_id": request.project_id,
            "workflow_id": request.workflow_id,
            "workflow_version": request.workflow_version,
            "provider_id": provider or request.provider,
            "model_id": model or request.model,
            "integration_id": provider or request.provider,
            "connection_id": request.connection_id,
        }
        if error is None:
            occurrence = build_occurrence(
                severity="error",
                message=message,
                **context,
            )
        else:
            occurrence = build_error_occurrence(error, **context)
        event = occurrence_to_event(occurrence)
        extra = occurrence_log_extra(occurrence)
        if error is not None:
            logger.exception(
                "Workflow step failed: %s", message, extra=extra
            )
        else:
            logger.error("Workflow step failed: %s", message, extra=extra)
        return WorkflowStepResult(
            status="failed",
            diagnostics=[redact(message), *(extra_diagnostics or [])],
            provider=provider,
            model=model,
            request_id=request_id,
            diagnostic_events=[event],
        )

    async def _execute(
        self, request: WorkflowStepRequest, trace_id: str | None
    ) -> WorkflowStepResult:
        handler = HANDLERS.get(f"{request.type_id}@{request.type_version}")
        if handler is None:
            return self._failure_result(
                request,
                code="workflow.step-failed",
                message=(
                    f"Unsupported step type '{request.type_id}@{request.type_version}'."
                ),
                trace_id=trace_id,
            )
        bound = self._resolve_active_credential(request, trace_id)
        if isinstance(bound, WorkflowStepResult):
            return bound
        context = StepContext(
            inference=self.inference,
            media=self.media,
            artifacts=self.artifacts,
        )
        token = (
            set_active_connection_credential(bound) if bound is not None else None
        )
        try:
            return await handler(request, context)
        except InferenceError as exc:
            return self._inference_failure(request, trace_id, exc)
        except Exception as exc:  # noqa: BLE001 - keep the run record usable
            return self._failure_result(
                request,
                code="workflow.step-failed",
                message=f"Step '{request.step_id}' failed: {exc}",
                trace_id=trace_id,
                error=exc,
            )
        finally:
            if token is not None:
                reset_active_connection_credential(token)

    def _resolve_active_credential(
        self, request: WorkflowStepRequest, trace_id: str | None
    ) -> ActiveConnectionCredential | WorkflowStepResult | None:
        service_error = self._validate_service_request(request)
        if service_error is not None:
            return self._failure_result(
                request,
                code="workflow.connection-binding-missing",
                message=service_error,
                trace_id=trace_id,
            )
        if request.service_kind is not None and request.capability_token is None:
            return self._failure_result(
                request,
                code="workflow.connection-binding-missing",
                message=(
                    f"Step '{request.step_id}' was refused: "
                    "a service connection requires a capability token."
                ),
                trace_id=trace_id,
            )
        if request.capability_token is None:
            return None
        if (
            request.service_kind is None
            or request.operation is None
            or request.connection_id is None
        ):
            return self._failure_result(
                request,
                code="workflow.connection-binding-missing",
                message=(
                    f"Step '{request.step_id}' was refused: "
                    "capability token has no service connection binding."
                ),
                trace_id=trace_id,
            )
        if self._capabilities is None or not self._capabilities.configured:
            return self._failure_result(
                request,
                code="workflow.connection-authorizer-missing",
                message=(
                    "Step "
                    f"'{request.step_id}' was refused: "
                    "Capability token verification is not configured."
                ),
                trace_id=trace_id,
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
            return self._failure_result(
                request,
                code="workflow.connection-authorization-failed",
                message=f"Step '{request.step_id}' was refused: {exc}",
                trace_id=trace_id,
                error=exc,
            )
        return self._bind_active_credential(request, claims.connection_id, trace_id)

    def _inference_failure(
        self,
        request: WorkflowStepRequest,
        trace_id: str | None,
        exc: InferenceError,
    ) -> WorkflowStepResult:
        occurrence = build_error_occurrence(
            exc,
            code=provider_error_code(exc),
            operation="workflow.step.execute",
            source_boundary="workflow.runtime",
            trace_id=trace_id,
            request_id=request.request_id,
            run_id=request.run_id,
            step_id=request.step_id,
            attempt=request.attempt,
            project_id=request.project_id,
            workflow_id=request.workflow_id,
            workflow_version=request.workflow_version,
            provider_id=request.provider,
            model_id=request.model,
            integration_id=request.provider,
            connection_id=request.connection_id,
        )
        logger.error(
            "Workflow step failed: %s",
            exc.message,
            extra=occurrence_log_extra(occurrence),
        )
        return failed_from_error(
            exc,
            request,
            diagnostic_events=[occurrence_to_event(occurrence)],
        )

    def _bind_active_credential(
        self,
        request: WorkflowStepRequest,
        connection_id: str | None,
        trace_id: str | None,
    ) -> ActiveConnectionCredential | WorkflowStepResult:
        if connection_id is None:
            return self._failure_result(
                request,
                code="workflow.connection-binding-missing",
                message=(
                    f"Step '{request.step_id}' was refused: capability has no connection."
                ),
                trace_id=trace_id,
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
            return self._failure_result(
                request,
                code="workflow.connection-authorization-failed",
                message=(
                    f"Step '{request.step_id}' could not use connection "
                    f"'{connection_id}': connection_secret_unavailable: "
                    "The credential vault is not available"
                ),
                trace_id=trace_id,
            )
        except ConnectionSecretError as exc:
            return self._failure_result(
                request,
                code="workflow.connection-authorization-failed",
                message=(
                    f"Step '{request.step_id}' could not use connection "
                    f"'{connection_id}': {exc.code}: {redact(exc.message)}"
                ),
                trace_id=trace_id,
                error=exc,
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
