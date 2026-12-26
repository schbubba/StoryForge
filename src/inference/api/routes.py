"""REST endpoints.

Errors are raised as :class:`InferenceError` and normalised by the handlers in
``inference.main``; provider diagnostics are logged, not returned.
"""

from __future__ import annotations

import hashlib
import os
from datetime import UTC, datetime, timedelta
from functools import partial
from typing import Any, Literal

from fastapi import APIRouter, Depends, HTTPException, Query, Request, Response
from fastapi.responses import JSONResponse, PlainTextResponse, StreamingResponse
from pydantic import ValidationError

from .. import __version__
from ..audit import (
    actor_for_principal,
    build_event,
    delegation_from_request,
    request_source,
)
from ..configuration.runtime import (
    runtime_document,
    runtime_settings_from_document,
)
from ..configuration.settings import ServiceSettings
from ..contracts.diagnostics import ErrorOccurrence
from ..contracts.exceptions import (
    AuditUnavailableError,
    ConfigurationError,
    InvalidRequestError,
    ProviderAuthenticationError,
    ProviderExecutionError,
    ProviderProtocolError,
)
from ..contracts.media import MediaRequest, MediaResponse
from ..contracts.models import HealthReport, HealthStatus, ModelInfo, ProviderInfo
from ..contracts.requests import InferenceRequest, LoadModelOptions
from ..contracts.responses import (
    CapabilityReport,
    ErrorResponse,
    InferenceResponse,
)
from ..contracts.version import CONTRACT_VERSION
from ..integrations import IntegrationCatalog
from ..media.credentials import media_credential_status
from ..monitoring.logging import get_logger
from ..providers.openai_compatible.verification import EndpointCheck, check_endpoint
from ..providers.registration import (
    effective_enabled,
)
from ..security import Principal
from ..services.container import ServiceContainer
from ..services.provider_verification import (
    effective_endpoint,
    endpoint_state,
    health_body_problem,
    health_route,
    provider_credential,
    routes_for,
)
from ..storage.config import (
    redact_runtime_view,
)
from ..storage.connections import (
    CalendarSecretService,
    CalendarSecretStatus,
    ConnectionSecretService,
    ConnectionVerificationUnsupportedError,
    IntegrationSecretService,
    IntegrationSecretStatus,
    calendar_secret_entry,
    calendar_secret_ref,
    integration_secret_entry,
    integration_secret_ref,
)
from ..storage.credentials import (
    CredentialResolver,
    both_sources_warning,
)
from ..storage.diagnostics import DiagnosticOccurrenceQuery
from ..storage.keys import ApiScope
from ..storage.verification import IntegrationVerificationStore
from ..workflow import (
    WORKFLOW_STEP_CONTRACT_VERSION,
    ArtifactCorruptError,
    ArtifactError,
    ArtifactInvalidIdError,
    ArtifactNotFoundError,
    ArtifactReference,
    WorkflowStepRequest,
    WorkflowStepResult,
)
from .auditing import (
    audit_mandatory as _audit_mandatory,
)
from .auditing import (
    audit_mutation_with_rollback,
    audit_verification,
    restore_verification,
    verification_failure_occurrence,
)
from .config_helpers import (
    apply_admin_config_update,
    changed_settings,
    clear_invalidated_verifications,
    credential_settings,
    rollback_admin_config,
    stored_settings,
    updated_document,
)
from .credentials import (
    IntegrationCredentialSnapshot,
    apply_integration_credential,
    connection_credential_status,
    credential_audit_event,
    credential_definition,
    integration_credential_view,
    require_secret_store,
    restore_connection_credential,
    restore_integration_credential,
    snapshot_connection_credential,
    snapshot_integration_credential,
    write_credential_with_rollback,
)
from .credentials import (
    connection_id as _connection_id,
)
from .dependencies import get_catalog, get_container, require_scope
from .openapi import STREAM_EVENT_REF
from .schemas import (
    ApiKeyCreateRequest,
    ApiKeyCreateResponse,
    ApiKeyListResponse,
    ApiKeyView,
    CalendarSecretStatusResponse,
    CalendarSecretUpdateRequest,
    CalendarSecretValueResponse,
    ConnectionVerificationRequest,
    ConnectionVerificationResponse,
    DiagnosticFingerprintListResponse,
    DiagnosticFingerprintQueryRequest,
    DiagnosticFingerprintSummary,
    DiagnosticOccurrenceIdsResponse,
    DiagnosticOccurrenceListResponse,
    IntegrationConfigView,
    IntegrationCredentialStatusResponse,
    IntegrationCredentialUpdateRequest,
    IntegrationSecretStatusResponse,
    IntegrationSecretUpdateRequest,
    IntegrationSecretValueResponse,
    IntegrationVerificationRequest,
    IntegrationVerificationResponse,
    MediaIntegrationConfigView,
    ModelListResponse,
    PrincipalResponse,
    ProviderHealthEntry,
    ProviderListResponse,
    PublicConfigFieldView,
    RuntimeConfig,
    RuntimeConfigResponse,
    RuntimeConfigUpdateResponse,
    ServiceHealthResponse,
)
from .streaming import ReleasingStreamingResponse, stream_event_source
from .verification import (
    connection_verification_target,
    probe_health_route,
    record_connection_verification,
    verification_api_key,
    verification_base_url,
)

logger = get_logger(__name__)

router = APIRouter()

_MODEL_REFRESH_DESCRIPTION = (
    "Bypass the model cache; concurrent refreshes coalesce unless a "
    "cache invalidation supersedes the discovery"
)

_ERROR_DESCRIPTIONS = {
    400: "The request is invalid or unsupported by the selected model",
    401: "A valid Bearer API key is required",
    403: "The API key does not grant the operation",
    404: "The requested provider or model was not found",
    413: "The request body exceeds the configured maximum size",
    422: "Request validation failed",
    429: "The inference engine is at capacity; retry after the indicated delay",
    500: "Internal server error",
    502: "The provider rejected the request or failed",
    503: "The provider is unavailable or out of resources",
    504: "The provider timed out",
}


def _error_responses(*statuses: int) -> dict:
    """Expose the same normalized error envelope for every declared failure."""
    return {
        status: {"model": ErrorResponse, "description": _ERROR_DESCRIPTIONS[status]}
        for status in statuses
    }


def _json_error_responses(*statuses: int) -> dict:
    """Declare JSON errors when the success response uses another media type."""
    return {
        status: {
            "description": _ERROR_DESCRIPTIONS[status],
            "content": {
                "application/json": {
                    "schema": {"$ref": "#/components/schemas/ErrorResponse"}
                }
            },
        }
        for status in statuses
    }


def _aggregate_health(entries: list[ProviderHealthEntry]) -> HealthStatus:
    if not entries:
        return HealthStatus.UNHEALTHY
    statuses = [entry.health.status for entry in entries]
    if all(status is HealthStatus.HEALTHY for status in statuses):
        return HealthStatus.HEALTHY
    if any(status in (HealthStatus.HEALTHY, HealthStatus.DEGRADED) for status in statuses):
        return HealthStatus.DEGRADED
    return HealthStatus.UNHEALTHY


def _correlate_request_id(
    payload: InferenceRequest, http_request: Request
) -> InferenceRequest:
    """Use one id for the response header, the logs and the body.

    A client-supplied body ``request_id`` wins and is echoed in
    ``x-request-id``; otherwise the middleware's id (an accepted
    ``x-request-id`` or a generated one) is adopted into the body.
    """
    if "request_id" in payload.model_fields_set:
        http_request.state.request_id = payload.request_id
        return payload
    correlation = getattr(http_request.state, "request_id", None)
    if correlation is None:  # pragma: no cover - middleware always sets it
        return payload
    http_request.state.request_id = correlation
    return payload.model_copy(update={"request_id": correlation})


@router.get(
    "/health",
    response_model=ServiceHealthResponse,
    summary="Aggregate service and provider health",
    responses={
        **_error_responses(500),
        503: {
            "model": ServiceHealthResponse,
            "description": "No provider is available",
        },
    },
)
async def health(
    container: ServiceContainer = Depends(get_container),
    catalog: IntegrationCatalog = Depends(get_catalog),
) -> ServiceHealthResponse | JSONResponse:
    infos = await container.describe_providers()
    entries = [
        ProviderHealthEntry(
            provider_id=info.provider_id,
            display_name=info.display_name,
            status=info.status,
            health=info.health
            or HealthReport(status=HealthStatus.UNKNOWN, message="No health report"),
        )
        for info in infos
    ]
    status = _aggregate_health(entries)
    payload = ServiceHealthResponse(
        status=status,
        service=container.settings.service_name,
        version=__version__,
        contract_version=CONTRACT_VERSION,
        catalog_hash=catalog.digest,
        providers=entries,
        details={
            "provider_count": len(entries),
            "workflow_step_contract_version": WORKFLOW_STEP_CONTRACT_VERSION,
        },
    )
    if status is HealthStatus.UNHEALTHY:
        # A health endpoint that never fails is not a health endpoint.
        return JSONResponse(status_code=503, content=payload.model_dump(mode="json"))
    return payload


@router.get(
    "/providers",
    response_model=ProviderListResponse,
    responses=_error_responses(401, 403, 500),
)
async def list_providers(
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.READ)),
) -> ProviderListResponse:
    return ProviderListResponse(providers=await container.describe_providers())


@router.get(
    "/providers/{provider_id}",
    response_model=ProviderInfo,
    responses=_error_responses(401, 403, 404, 422, 500),
)
async def get_provider(
    provider_id: str,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.READ)),
) -> ProviderInfo:
    return await container.describe_provider(provider_id)


@router.get(
    "/providers/{provider_id}/models",
    response_model=ModelListResponse,
    responses=_error_responses(401, 403, 404, 422, 500, 503),
)
async def list_provider_models(
    provider_id: str,
    refresh: bool = Query(default=False, description=_MODEL_REFRESH_DESCRIPTION),
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.READ)),
) -> ModelListResponse:
    models = await container.models.list_models(provider_id=provider_id, refresh=refresh)
    return ModelListResponse(models=models, count=len(models))


@router.get(
    "/models",
    response_model=ModelListResponse,
    responses=_error_responses(401, 403, 404, 422, 500, 503),
)
async def list_models(
    provider_id: str | None = Query(default=None, description="Restrict to one provider"),
    refresh: bool = Query(default=False, description=_MODEL_REFRESH_DESCRIPTION),
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.READ)),
) -> ModelListResponse:
    models = await container.models.list_models(provider_id=provider_id, refresh=refresh)
    return ModelListResponse(models=models, count=len(models))


@router.get(
    "/models/{model_id:path}",
    response_model=ModelInfo,
    responses=_error_responses(400, 401, 403, 404, 422, 500, 503),
)
async def get_model(
    model_id: str,
    provider: str | None = Query(default=None, description="Disambiguate the provider"),
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.READ)),
) -> ModelInfo:
    _, model = await container.models.get(model_id, provider)
    return model


@router.post(
    "/providers/{provider_id}/models/{model_id:path}/load",
    response_model=ModelInfo,
    summary="Load a model through its provider",
    responses=_error_responses(400, 401, 403, 404, 422, 500, 502, 503),
)
async def load_model(
    provider_id: str,
    model_id: str,
    options: LoadModelOptions | None = None,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.INFERENCE)),
) -> ModelInfo:
    return await container.load_model(provider_id, model_id, options)


@router.post(
    "/providers/{provider_id}/models/{model_id:path}/unload",
    status_code=204,
    response_class=Response,
    summary="Unload a model through its provider",
    responses=_json_error_responses(400, 401, 403, 404, 422, 500, 502, 503),
)
async def unload_model(
    provider_id: str,
    model_id: str,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.INFERENCE)),
) -> Response:
    await container.unload_model(provider_id, model_id)
    return Response(status_code=204)


@router.get(
    "/capabilities",
    response_model=CapabilityReport,
    responses=_error_responses(401, 403, 500),
)
async def capabilities(
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.READ)),
) -> CapabilityReport:
    return await container.capabilities.report()


@router.post(
    "/inference",
    response_model=InferenceResponse,
    responses=_error_responses(400, 401, 403, 404, 413, 422, 429, 500, 502, 503, 504),
)
async def infer(
    request: InferenceRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.INFERENCE)),
) -> InferenceResponse:
    return await container.inference.infer(_correlate_request_id(request, http_request))


@router.post(
    "/media/generate",
    response_model=MediaResponse,
    summary="Generate an image, speech, music, effect or video asset",
    responses=_error_responses(400, 401, 403, 404, 413, 422, 429, 500, 502, 503),
)
async def generate_media(
    request: MediaRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.INFERENCE)),
) -> MediaResponse:
    # One id for the header, the logs and the body, as the inference route does.
    if "request_id" in request.model_fields_set:
        http_request.state.request_id = request.request_id
    else:
        request = request.model_copy(
            update={
                "request_id": getattr(
                    http_request.state, "request_id", request.request_id
                )
            }
        )
    return await container.media.generate(request)


@router.post(
    "/workflow/steps/execute",
    response_model=WorkflowStepResult,
    summary="Execute one resolved workflow step",
    responses=_error_responses(400, 401, 403, 422, 500),
)
async def execute_workflow_step(
    request: WorkflowStepRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.INFERENCE)),
) -> WorkflowStepResult:
    """Run one declarative step and return its outputs or a typed failure."""
    trace_id = getattr(http_request.state, "trace_id", None) or getattr(
        http_request.state, "request_id", None
    )
    if request.trace_id is None and isinstance(trace_id, str) and trace_id:
        request = request.model_copy(update={"trace_id": trace_id})
    result = await container.workflow.execute(request)
    succeeded = result.status in ("succeeded", "waiting_for_approval")
    await _audit_best_effort(
        container,
        build_event(
            "workflow.step.executed",
            "workflows",
            "execute",
            actor=actor_for_principal(_principal),
            target_type="run",
            target_id=request.run_id,
            outcome="success" if succeeded else "failure",
            severity="info" if succeeded else "warning",
            metadata={
                "runId": request.run_id,
                "stepId": request.step_id,
                "attempt": request.attempt,
                "projectId": request.project_id,
                "workflowId": request.workflow_id,
                "workflowVersion": request.workflow_version,
                "stepType": f"{request.type_id}@{request.type_version}",
                "status": result.status,
                "provider": result.provider,
                "model": result.model,
            },
            source=request_source(http_request),
        ),
    )
    return result


@router.post(
    "/workflow/artifacts",
    response_model=ArtifactReference,
    status_code=201,
    summary="Store raw bytes as a workflow artifact",
    openapi_extra={
        "requestBody": {
            "required": True,
            "content": {
                "application/octet-stream": {
                    "schema": {"type": "string", "format": "binary"}
                }
            },
        }
    },
    responses=_error_responses(400, 401, 403, 413, 422, 500),
)
async def store_workflow_artifact(
    http_request: Request,
    media_type: str = Query(min_length=1, max_length=128),
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.INFERENCE)),
) -> ArtifactReference:
    """Stage input bytes for a workflow run and return their relative reference."""
    data = await http_request.body()
    try:
        return container.workflow.store_artifact(data, media_type)
    except ArtifactError as exc:
        raise InvalidRequestError(str(exc), details={"media_type": media_type}) from exc


@router.get(
    "/workflow/artifacts/{artifact_id}",
    summary="Read a stored workflow artifact",
    response_class=Response,
    responses={
        200: {
            "description": "The stored bytes of the workflow artifact.",
            "content": {
                "application/octet-stream": {
                    "schema": {"type": "string", "format": "binary"}
                }
            },
        },
        **_error_responses(400, 401, 403, 404, 422, 500),
    },
)
def read_workflow_artifact(
    artifact_id: str,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.INFERENCE)),
) -> Response:
    """Return one stored workflow artifact's bytes and media type."""
    try:
        data, media_type = container.workflow.read_artifact(artifact_id)
    except ArtifactInvalidIdError as exc:
        raise InvalidRequestError(
            "The workflow artifact id is not a 64-character hex hash"
        ) from exc
    except ArtifactNotFoundError as exc:
        raise HTTPException(
            status_code=404, detail="Workflow artifact was not found"
        ) from exc
    except ArtifactCorruptError as exc:
        raise HTTPException(
            status_code=500, detail="Workflow artifact could not be read"
        ) from exc
    except ArtifactError as exc:
        raise HTTPException(
            status_code=500, detail="Workflow artifact could not be read"
        ) from exc
    return Response(
        content=data,
        media_type=media_type,
        headers={
            "Cache-Control": "no-store",
            "ETag": f'"{hashlib.sha256(data).hexdigest()}"',
        },
    )


@router.post(
    "/inference/stream",
    summary="Stream inference as Server-Sent Events",
    response_class=StreamingResponse,
    responses={
        200: {
            "description": (
                "SSE stream. Each `data:` line is a `StreamEvent` JSON frame. "
                "Requests are resolved and validated before the stream starts, "
                "so request failures are 4xx; failures after the first frame "
                "arrive as a terminal `error` event."
            ),
            "content": {
                "text/event-stream": {"schema": {"$ref": STREAM_EVENT_REF}}
            },
        },
        **_error_responses(400, 401, 403, 404, 413, 422, 429, 500, 502, 503, 504),
    },
)
async def infer_stream(
    request: InferenceRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.INFERENCE)),
) -> StreamingResponse:
    payload = _correlate_request_id(request, http_request)
    # Resolve, validate and load before the response starts; after this point a
    # 200 has been sent, so only failures during generation remain stream events.
    preparation = await container.inference.prepare_stream(payload)
    try:
        return ReleasingStreamingResponse(
            stream_event_source(container, payload, preparation, http_request),
            preparation=preparation,
        )
    except BaseException:
        # The slot is held for the stream's lifetime; never leak it when the
        # response cannot be built.
        preparation.release()
        raise


@router.get(
    "/metrics",
    summary="Prometheus metrics for this service",
    response_class=PlainTextResponse,
    responses={
        200: {
            "description": "Prometheus text exposition",
            "content": {"text/plain": {"schema": {"type": "string"}}},
        },
        **_json_error_responses(401, 403, 404, 500),
    },
)
async def metrics(
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.READ)),
) -> PlainTextResponse:
    if not container.settings.expose_metrics:
        raise HTTPException(status_code=404, detail="Metrics are disabled")
    return PlainTextResponse(
        container.metrics.render(),
        media_type="text/plain; version=0.0.4; charset=utf-8",
    )


@router.get(
    "/auth/me",
    response_model=PrincipalResponse,
    summary="Describe the authenticated API key",
    responses=_error_responses(401, 403, 500),
)
async def whoami(
    principal: Principal = Depends(require_scope(ApiScope.READ)),
) -> PrincipalResponse:
    return PrincipalResponse(
        key_id=principal.key_id,
        name=principal.name,
        scopes=sorted(principal.scopes, key=lambda scope: scope.value),
        anonymous=principal.anonymous,
    )


def _require_config_store(container: ServiceContainer):
    if container.config_store is None:
        raise HTTPException(
            status_code=503, detail="The configuration database is not available"
        )
    return container.config_store


def _require_diagnostic_store(container: ServiceContainer):
    store = container.diagnostic_occurrences
    if store is None:
        raise HTTPException(
            status_code=503, detail="The diagnostic database is not available"
        )
    return store


def _config_view(document: dict) -> RuntimeConfig:
    """Validate a stored document against the API schema, not just the settings."""
    try:
        return RuntimeConfig.model_validate(document)
    except ValidationError as exc:
        location = ".".join(str(part) for part in exc.errors()[0]["loc"])
        raise InvalidRequestError(
            f"Runtime configuration is invalid at {location or 'document'}",
            details={"setting": location or "runtime_config"},
        ) from exc


def _require_api_keys(container: ServiceContainer):
    if container.api_keys is None:
        raise HTTPException(status_code=503, detail="The API-key database is not available")
    return container.api_keys


def _require_verifications(container: ServiceContainer) -> IntegrationVerificationStore:
    if container.verifications is None:
        raise HTTPException(
            status_code=503, detail="The configuration database is not available"
        )
    return container.verifications


def _inference_definition(catalog: IntegrationCatalog, integration_id: str):
    loaded = catalog.get("inference", integration_id)
    if loaded is None:
        raise HTTPException(
            status_code=404,
            detail=f"Integration '{integration_id}' is not an inference definition",
        )
    return loaded


def _integration_views(
    container: ServiceContainer,
    catalog: IntegrationCatalog,
    settings_now: ServiceSettings,
    *,
    restart_required: bool,
) -> list[IntegrationConfigView] | None:
    """Each definition's stored-effective endpoint, route and verification."""
    configs = container.discovery.configs
    if configs is None:
        return None
    verifications = container.verifications
    views: list[IntegrationConfigView] = []
    for config in configs:
        loaded = catalog.get("inference", config.definition_id)
        if loaded is None:
            views.append(IntegrationConfigView.from_config(config))
            continue
        definition = loaded.definition
        enabled = effective_enabled(definition, settings_now)
        credential = provider_credential(
            definition,
            settings_now,
            os.environ,
            credential_resolver=container.credential_resolver,
        )
        api_key_set = credential.api_key is not None
        try:
            state = endpoint_state(loaded, settings_now, verifications, os.environ)
            base_url = state.base_url or config.base_url
        except ConfigurationError:
            # A stored reference that cannot resolve must not break the read;
            # startup will refuse it with the definition and field named.
            state = None
            base_url = config.base_url
        method, path = health_route(definition)
        views.append(
            IntegrationConfigView.from_config(
                config,
                enabled=enabled,
                accepts_api_key=any(
                    field.name == "api_key" and field.secret
                    for field in definition.auth.fields
                ),
                api_key_set=api_key_set,
                api_key_source=credential.source,
                restart_required=restart_required,
                warning=(
                    both_sources_warning()
                    if credential.ignored_environment
                    else None
                ),
                base_url=base_url,
                health_route=f"{method} {path}",
                endpoint_configurable=bool(
                    definition.endpoint and definition.endpoint.configurable
                ),
                verification=None if state is None else state.verification,
                public_config=_public_config_view(definition),
            )
        )
    return views


def _public_config_view(definition) -> list[PublicConfigFieldView]:
    return [
        PublicConfigFieldView(
            name=field.name,
            type=field.type,
            allowed=list(field.allowed) if field.allowed is not None else None,
        )
        for field in definition.publicConfig
    ]


def _media_integration_views(
    catalog: IntegrationCatalog,
    credential_resolver: CredentialResolver | None = None,
    *,
    restart_required: bool = False,
) -> list[MediaIntegrationConfigView]:
    """Credential status of each keyed media definition, never its value."""
    views: list[MediaIntegrationConfigView] = []
    for loaded in catalog.for_kind("media"):
        definition = loaded.definition
        if not any(field.secret for field in definition.auth.fields):
            continue
        status = media_credential_status(
            definition,
            environ=os.environ,
            credential_resolver=credential_resolver,
        )
        views.append(
            MediaIntegrationConfigView(
                definition_id=definition.id,
                adapter=definition.adapter,
                display_name=definition.name,
                api_key_set=status.api_key_set,
                api_key_source=status.api_key_source,
                restart_required=restart_required,
                warning=status.warning,
                public_config=_public_config_view(definition),
            )
        )
    return views


def _actor(principal: Principal) -> dict[str, object]:
    """The acting key on an admin mutation, including the anonymous case."""
    return {
        "actor_key_id": principal.key_id,
        "actor_name": principal.name,
        "actor_anonymous": principal.anonymous,
    }


def _audit_draft(
    principal: Principal,
    http_request: Request,
    event_type: str,
    category: str,
    action: str,
    *,
    target_type: str | None = None,
    target_id: str | None = None,
    metadata: dict[str, Any] | None = None,
) -> dict[str, Any]:
    return build_event(
        event_type,
        category,
        action,
        actor=actor_for_principal(principal),
        target_type=target_type,
        target_id=target_id,
        metadata=metadata,
        source=request_source(http_request),
        delegation=delegation_from_request(http_request),
    )


async def _audit_preflight(
    container: ServiceContainer, event: dict[str, Any]
) -> None:
    """Validate producer, store and event before a sensitive mutation."""
    if container.audit is not None:
        await container.audit.preflight(event)


async def _audit_best_effort(container: ServiceContainer, event: dict) -> None:
    if container.audit is None:
        return
    try:
        await container.audit.enqueue(event)
    except Exception:  # noqa: BLE001 - operational events must not fail a request
        logger.warning(
            "Could not queue an audit event",
            extra={"event_type": event.get("eventType")},
        )


def _key_view(record) -> ApiKeyView:
    return ApiKeyView(
        key_id=record.key_id,
        name=record.name,
        scopes=sorted(record.scopes, key=lambda scope: scope.value),
        created_at=record.created_at,
        last_used_at=record.last_used_at,
        revoked_at=record.revoked_at,
    )


def _admin_diagnostic_query(
    *,
    now: datetime,
    since: datetime | None,
    until: datetime | None,
    severity: str | None,
    category: str | None,
    boundary: str | None,
    code: str | None,
    operation: str | None,
    run: str | None,
    step: str | None,
    attempt: int | None,
    project: str | None,
    workflow: str | None,
    provider: str | None,
    integration: str | None,
    connection: str | None,
    fingerprint: str | None,
    trace: str | None,
    limit: int,
    offset: int,
) -> DiagnosticOccurrenceQuery:
    start = since or now - timedelta(days=1)
    end = until or now
    if start.tzinfo is None or end.tzinfo is None:
        raise InvalidRequestError(
            "Time filters must include a UTC offset",
            details={"field": "since"},
        )
    start = start.astimezone(UTC)
    end = end.astimezone(UTC)
    if start > end:
        raise InvalidRequestError(
            "The start of the time range must not be after its end",
            details={"field": "since"},
        )
    if end - start > timedelta(days=30):
        raise InvalidRequestError(
            "The time range must not exceed 30 days",
            details={"limit_name": "max_range_days"},
        )
    workflow_id: str | None = None
    workflow_version: str | None = None
    if workflow:
        if "@" in workflow:
            workflow_id, _, workflow_version = workflow.partition("@")
        else:
            workflow_id = workflow
    return DiagnosticOccurrenceQuery(
        since=start,
        until=end,
        severity=severity,
        category=category,
        boundary=boundary,
        code=code,
        operation=operation,
        run_id=run,
        step_id=step,
        attempt=attempt,
        project_id=project,
        workflow_id=workflow_id,
        workflow_version=workflow_version,
        provider_id=provider,
        integration_id=integration,
        connection_id=connection,
        fingerprint=fingerprint,
        trace_id=trace,
        limit=limit,
        offset=offset,
    )


@router.get(
    "/admin/diagnostics/occurrences",
    response_model=DiagnosticOccurrenceListResponse,
    summary="Query redacted direct-runtime diagnostic occurrences",
    responses=_error_responses(400, 401, 403, 422, 500, 503),
)
async def list_admin_diagnostic_occurrences(
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
    since: datetime | None = Query(default=None),
    until: datetime | None = Query(default=None),
    severity: Literal["error", "warning"] | None = Query(default=None),
    category: str | None = Query(default=None, max_length=64),
    boundary: str | None = Query(default=None, max_length=64),
    code: str | None = Query(default=None, max_length=128),
    operation: str | None = Query(default=None, max_length=128),
    run: str | None = Query(default=None, max_length=128),
    step: str | None = Query(default=None, max_length=128),
    attempt: int | None = Query(default=None, ge=0),
    project: str | None = Query(default=None, max_length=128),
    workflow: str | None = Query(default=None, max_length=192),
    provider: str | None = Query(default=None, max_length=128),
    integration: str | None = Query(default=None, max_length=128),
    connection: str | None = Query(default=None, max_length=128),
    fingerprint: str | None = Query(default=None, max_length=128),
    trace: str | None = Query(default=None, max_length=128),
    limit: int = Query(default=50, ge=1, le=100),
    offset: int = Query(default=0, ge=0),
) -> DiagnosticOccurrenceListResponse:
    """Read host/support queries over runtime-owned occurrence history."""
    store = _require_diagnostic_store(container)
    now = datetime.now(UTC)
    query = _admin_diagnostic_query(
        now=now,
        since=since,
        until=until,
        severity=severity,
        category=category,
        boundary=boundary,
        code=code,
        operation=operation,
        run=run,
        step=step,
        attempt=attempt,
        project=project,
        workflow=workflow,
        provider=provider,
        integration=integration,
        connection=connection,
        fingerprint=fingerprint,
        trace=trace,
        limit=limit,
        offset=offset,
    )
    store.cleanup(now=now)
    page = store.query(query)
    return DiagnosticOccurrenceListResponse(
        items=list(page.items),
        total=page.total,
        limit=page.limit,
        offset=page.offset,
    )


@router.get(
    "/admin/diagnostics/occurrence-ids",
    response_model=DiagnosticOccurrenceIdsResponse,
    summary="List matching direct-runtime diagnostic occurrence ids",
    responses=_error_responses(400, 401, 403, 422, 500, 503),
)
async def list_admin_diagnostic_occurrence_ids(
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
    since: datetime | None = Query(default=None),
    until: datetime | None = Query(default=None),
    severity: Literal["error", "warning"] | None = Query(default=None),
    category: str | None = Query(default=None, max_length=64),
    boundary: str | None = Query(default=None, max_length=64),
    code: str | None = Query(default=None, max_length=128),
    operation: str | None = Query(default=None, max_length=128),
    run: str | None = Query(default=None, max_length=128),
    step: str | None = Query(default=None, max_length=128),
    attempt: int | None = Query(default=None, ge=0),
    project: str | None = Query(default=None, max_length=128),
    workflow: str | None = Query(default=None, max_length=192),
    provider: str | None = Query(default=None, max_length=128),
    integration: str | None = Query(default=None, max_length=128),
    connection: str | None = Query(default=None, max_length=128),
    fingerprint: str | None = Query(default=None, max_length=128),
    trace: str | None = Query(default=None, max_length=128),
) -> DiagnosticOccurrenceIdsResponse:
    """Return ids so the host can de-duplicate merged queries exactly."""
    store = _require_diagnostic_store(container)
    now = datetime.now(UTC)
    query = _admin_diagnostic_query(
        now=now,
        since=since,
        until=until,
        severity=severity,
        category=category,
        boundary=boundary,
        code=code,
        operation=operation,
        run=run,
        step=step,
        attempt=attempt,
        project=project,
        workflow=workflow,
        provider=provider,
        integration=integration,
        connection=connection,
        fingerprint=fingerprint,
        trace=trace,
        limit=1,
        offset=0,
    )
    store.cleanup(now=now)
    ids = store.query_ids(query)
    return DiagnosticOccurrenceIdsResponse(items=ids, total=len(ids))


@router.post(
    "/admin/diagnostics/fingerprints/query",
    response_model=DiagnosticFingerprintListResponse,
    summary="Aggregate direct-runtime diagnostic occurrences by fingerprint",
    responses=_error_responses(400, 401, 403, 422, 500, 503),
)
async def query_admin_diagnostic_fingerprints(
    body: DiagnosticFingerprintQueryRequest,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> DiagnosticFingerprintListResponse:
    """Aggregate over runtime rows, optionally excluding host-owned ids."""
    store = _require_diagnostic_store(container)
    now = datetime.now(UTC)
    query = _admin_diagnostic_query(
        now=now,
        since=body.since,
        until=body.until,
        severity=body.severity,
        category=body.category,
        boundary=body.boundary,
        code=body.code,
        operation=body.operation,
        run=body.run,
        step=body.step,
        attempt=body.attempt,
        project=body.project,
        workflow=body.workflow,
        provider=body.provider,
        integration=body.integration,
        connection=body.connection,
        fingerprint=body.fingerprint,
        trace=body.trace,
        limit=body.limit,
        offset=0,
    )
    store.cleanup(now=now)
    summaries = store.fingerprint_summaries(
        query,
        limit=body.limit,
        exclude_occurrence_ids=body.exclude_occurrence_ids,
    )
    return DiagnosticFingerprintListResponse(
        items=[
            DiagnosticFingerprintSummary(
                fingerprint=item.fingerprint,
                fingerprint_version=item.fingerprint_version,
                code=item.code,
                severity=item.severity,
                category=item.category,
                message=item.message,
                count=item.count,
                first_seen_at=item.first_seen_at,
                last_seen_at=item.last_seen_at,
            )
            for item in summaries
        ]
    )


@router.get(
    "/admin/diagnostics/occurrences/{occurrence_id}",
    response_model=ErrorOccurrence,
    summary="Read one redacted direct-runtime diagnostic occurrence",
    responses=_error_responses(401, 403, 404, 422, 500, 503),
)
async def get_admin_diagnostic_occurrence(
    occurrence_id: str,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> ErrorOccurrence:
    store = _require_diagnostic_store(container)
    occurrence = store.get(occurrence_id)
    if occurrence is None:
        raise HTTPException(status_code=404, detail="Diagnostic occurrence not found")
    return occurrence


@router.get(
    "/admin/config",
    response_model=RuntimeConfigResponse,
    summary="Read the effective runtime configuration",
    responses=_error_responses(400, 401, 403, 500, 503),
)
async def get_admin_config(
    container: ServiceContainer = Depends(get_container),
    catalog: IntegrationCatalog = Depends(get_catalog),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> RuntimeConfigResponse:
    store = _require_config_store(container)
    stored = store.load()
    document = updated_document(container, stored, {})
    redacted, redacted_fields = redact_runtime_view(document, stored)
    settings_now = runtime_settings_from_document(container.settings, document)
    credential_restart_required = container.credential_resolver.restart_required
    return RuntimeConfigResponse(
        config=_config_view(redacted),
        redacted_fields=redacted_fields,
        restart_required=document != runtime_document(container.settings),
        integrations=_integration_views(
            container,
            catalog,
            settings_now,
            restart_required=credential_restart_required,
        ),
        media_integrations=_media_integration_views(
            catalog,
            container.credential_resolver,
            restart_required=credential_restart_required,
        ),
    )


@router.put(
    "/admin/config",
    response_model=RuntimeConfigUpdateResponse,
    summary="Update the persisted runtime configuration",
    responses=_error_responses(400, 401, 403, 422, 500, 503),
)
async def put_admin_config(
    config: RuntimeConfig,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    catalog: IntegrationCatalog = Depends(get_catalog),
    principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> RuntimeConfigUpdateResponse:
    changed_paths = changed_settings(config)
    await _audit_preflight(
        container,
        _audit_draft(
            principal,
            http_request,
            "config.updated",
            "administration",
            "update",
            target_type="runtime_config",
            target_id="runtime",
            metadata={"changedSettings": changed_paths},
        ),
    )
    store = _require_config_store(container)
    invalidated: list[str] = []
    previous_document = store.load()
    previous_verifications = (
        container.verifications.snapshot()
        if container.verifications is not None
        else {}
    )
    updated_at, document = store.update(
        partial(apply_admin_config_update, config, container, catalog, invalidated),
        after_save=partial(
            clear_invalidated_verifications, container, invalidated
        ),
    )
    await audit_mutation_with_rollback(
        container,
        build_event(
            "config.updated",
            "administration",
            "update",
            actor=actor_for_principal(principal),
            target_type="runtime_config",
            target_id="runtime",
            metadata={
                "changedSettings": changed_paths,
                "invalidatedIntegrations": invalidated,
            },
            source=request_source(http_request),
            delegation=delegation_from_request(http_request),
        ),
        partial(
            rollback_admin_config,
            store,
            container,
            previous_document,
            invalidated,
            previous_verifications,
        ),
    )
    logger.info(
        "Runtime configuration updated through the admin API",
        extra={
            **_actor(principal),
            "changed_settings": changed_paths,
            "invalidated_integrations": invalidated,
        },
    )
    return RuntimeConfigUpdateResponse(
        updated_at=updated_at,
        restart_required=document != runtime_document(container.settings),
    )


@router.post(
    "/admin/integrations/{integration_id}/verify",
    response_model=IntegrationVerificationResponse,
    summary="Test a provider endpoint through its declared health route",
    responses=_error_responses(400, 401, 403, 404, 422, 500, 502, 503, 504),
)
async def verify_integration(
    integration_id: str,
    http_request: Request,
    request: IntegrationVerificationRequest | None = None,
    container: ServiceContainer = Depends(get_container),
    catalog: IntegrationCatalog = Depends(get_catalog),
    principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> IntegrationVerificationResponse:
    """Send the declared health route once and record a compatible 200.

    A test may name an endpoint that is not saved yet, so an operator can prove
    a value before it is stored. A 200 with the declared response shape makes
    the definition verifiable; any other answer is a typed provider error and
    no record is kept.
    """
    await _audit_preflight(
        container,
        _audit_draft(
            principal,
            http_request,
            "integration.verified",
            "administration",
            "verify",
            target_type="integration",
            target_id=integration_id,
        ),
    )
    verifications = _require_verifications(container)
    loaded = _inference_definition(catalog, integration_id)
    definition = loaded.definition
    if definition.endpoint is None or definition.protocol == "none":
        raise InvalidRequestError(
            f"Integration '{integration_id}' runs in this process and has no "
            "endpoint to test",
            details={"definition": integration_id},
        )
    store = _require_config_store(container)
    settings_now = stored_settings(container, store.load())
    base_url = verification_base_url(
        loaded, definition, request, settings_now, integration_id
    )
    api_key = verification_api_key(
        container, loaded, definition, request, base_url, settings_now
    )
    method, path = health_route(definition)
    routes = routes_for(definition)

    async def audit_outcome(
        outcome: str, severity: str, status_code: int | None = None
    ) -> None:
        metadata: dict[str, Any] = {
            "healthRoute": f"{method} {path}",
            "credentialSent": api_key is not None,
        }
        if status_code is not None:
            metadata["statusCode"] = status_code
        await audit_verification(
            container,
            principal,
            http_request,
            event_type="integration.verified",
            target_type="integration",
            target_id=integration_id,
            outcome=outcome,
            severity=severity,
            metadata=metadata,
        )

    check = await probe_health_route(
        container,
        principal,
        http_request,
        loaded=loaded,
        definition=definition,
        settings_now=settings_now,
        base_url=base_url,
        credential=api_key,
        routes=routes,
        operation="integration.verify",
        integration_id=integration_id,
        connection_id=None,
        event_type="integration.verified",
        target_type="integration",
        target_id=integration_id,
        failure_metadata=lambda _error: {
            "healthRoute": f"{method} {path}",
            "credentialSent": api_key is not None,
        },
        check=check_endpoint,
    )
    if check.status_code != 200:
        await audit_outcome("failure", "warning", check.status_code)
        if check.status_code in (401, 403):
            error = ProviderAuthenticationError(
                f"Integration '{integration_id}' rejected this service's credentials",
                provider_id=integration_id,
            )
        else:
            error = ProviderExecutionError(
                (
                    f"Integration '{integration_id}' health check returned HTTP "
                    f"{check.status_code}"
                ),
                provider_id=integration_id,
            )
        verification_failure_occurrence(
            error,
            operation="integration.verify",
            integration_id=integration_id,
            details={
                "http_status": check.status_code,
                "status_code": check.status_code,
            },
        )
        raise error
    body_problem = health_body_problem(
        definition, text=check.text, routes=routes
    )
    if body_problem is not None:
        await audit_outcome("failure", "warning", check.status_code)
        error = ProviderProtocolError(
            (
                f"Integration '{integration_id}' health response was not "
                f"compatible: {body_problem}"
            ),
            provider_id=integration_id,
        )
        verification_failure_occurrence(
            error,
            operation="integration.verify",
            integration_id=integration_id,
            details={
                "http_status": check.status_code,
                "status_code": check.status_code,
            },
        )
        raise error
    previous_verification = verifications.get(integration_id)
    record = verifications.record(
        integration_id,
        base_url=base_url,
        health_method=method,
        health_path=path,
        credential_sent=api_key is not None,
    )
    await audit_mutation_with_rollback(
        container,
        build_event(
            "integration.verified",
            "administration",
            "verify",
            actor=actor_for_principal(principal),
            target_type="integration",
            target_id=integration_id,
            metadata={
                "healthRoute": f"{method} {path}",
                "credentialSent": api_key is not None,
                "statusCode": check.status_code,
            },
            source=request_source(http_request),
            delegation=delegation_from_request(http_request),
        ),
        partial(
            restore_verification,
            verifications,
            integration_id,
            previous_verification,
        ),
    )
    logger.info(
        "Integration endpoint verified",
        extra={
            **_actor(principal),
            "provider_id": integration_id,
            "base_url": base_url,
            "health_route": f"{method} {path}",
        },
    )
    return IntegrationVerificationResponse(
        definition_id=integration_id,
        base_url=base_url,
        health_method=method,
        health_path=path,
        status_code=check.status_code,
        latency_ms=check.latency_ms,
        verified_at=record.verified_at,
    )


@router.put(
    "/admin/integrations/{integration_id}/credential",
    response_model=IntegrationCredentialStatusResponse,
    summary="Set or remove one integration credential",
    responses=_error_responses(400, 401, 403, 404, 422, 500, 503),
)
async def put_integration_credential(
    integration_id: str,
    request: IntegrationCredentialUpdateRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    catalog: IntegrationCatalog = Depends(get_catalog),
    principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> IntegrationCredentialStatusResponse:
    """Write or remove one credential; the response never carries its value."""
    action = "remove" if request.api_key is None else "set"
    credential_action = "removed" if request.api_key is None else "set"
    await _audit_preflight(
        container,
        _audit_draft(
            principal,
            http_request,
            "integration.credential.updated",
            "credentials",
            action,
            target_type="integration",
            target_id=integration_id,
        ),
    )
    definition = credential_definition(catalog, integration_id)
    if not any(
        field.name == "api_key" and field.secret for field in definition.auth.fields
    ):
        raise InvalidRequestError(
            f"Integration '{integration_id}' does not accept a credential",
            details={"definition": integration_id},
        )

    def apply_credential(
        previous: IntegrationCredentialSnapshot,
    ) -> tuple[bool, str, str | None, bool]:
        removed = apply_integration_credential(
            container, integration_id, request.api_key, previous
        )
        return integration_credential_view(container, definition, removed)

    api_key_set, api_key_source, warning, restart_required = (
        await write_credential_with_rollback(
            container,
            snapshot=partial(
                snapshot_integration_credential, container, integration_id
            ),
            write=apply_credential,
            audit_event=lambda credential: credential_audit_event(
                principal,
                http_request,
                event_type="integration.credential.updated",
                action=action,
                target_type="integration",
                target_id=integration_id,
                metadata={
                    "credentialAction": credential_action,
                    "apiKeySet": credential[0],
                    "apiKeySource": credential[1],
                    "restartRequired": credential[3],
                },
            ),
            restore=partial(
                restore_integration_credential, container, integration_id
            ),
        )
    )
    logger.info(
        "Integration credential updated through the admin API",
        extra={
            **_actor(principal),
            "integration_id": integration_id,
            "credential_action": credential_action,
            "api_key_set": api_key_set,
            "api_key_source": api_key_source,
            "restart_required": restart_required,
        },
    )
    return IntegrationCredentialStatusResponse(
        api_key_set=api_key_set,
        api_key_source=api_key_source,
        restart_required=restart_required,
        warning=warning,
    )


@router.get(
    "/admin/connections/{connection_id}/credential",
    response_model=IntegrationCredentialStatusResponse,
    summary="Read one user connection credential status",
    responses=_error_responses(400, 401, 403, 422, 500, 503),
)
async def get_connection_credential(
    connection_id: str,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> IntegrationCredentialStatusResponse:
    """Report whether the vault holds a secret; never return its value."""
    status = ConnectionSecretService(container.secret_store).status(
        _connection_id(connection_id)
    )
    return connection_credential_status(status)


@router.put(
    "/admin/connections/{connection_id}/credential",
    response_model=IntegrationCredentialStatusResponse,
    summary="Set or remove one user connection credential",
    responses=_error_responses(400, 401, 403, 404, 422, 500, 503),
)
async def put_connection_credential(
    connection_id: str,
    request: IntegrationCredentialUpdateRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> IntegrationCredentialStatusResponse:
    """Write or remove one connection credential; the response never carries it."""
    action = "remove" if request.api_key is None else "set"
    credential_action = "removed" if request.api_key is None else "set"
    await _audit_preflight(
        container,
        _audit_draft(
            principal,
            http_request,
            "connection.credential.updated",
            "credentials",
            action,
            target_type="connection",
            target_id=connection_id,
        ),
    )
    connection_id = _connection_id(connection_id)
    status = await write_credential_with_rollback(
        container,
        snapshot=partial(
            snapshot_connection_credential, container, connection_id
        ),
        write=lambda previous: previous.service.set(
            connection_id, request.api_key
        ),
        audit_event=lambda credential: credential_audit_event(
            principal,
            http_request,
            event_type="connection.credential.updated",
            action=action,
            target_type="connection",
            target_id=connection_id,
            metadata={
                "credentialAction": credential_action,
                "apiKeySet": credential.secret_set,
                "restartRequired": credential.restart_required,
            },
        ),
        restore=partial(restore_connection_credential, connection_id),
    )
    logger.info(
        "Connection credential updated through the admin API",
        extra={
            **_actor(principal),
            "connection_id": connection_id,
            "secret_ref": status.secret_ref,
            "credential_action": credential_action,
            "api_key_set": status.secret_set,
            "restart_required": status.restart_required,
        },
    )
    return connection_credential_status(status)


@router.put(
    "/admin/calendar/connections/{organization_id}/{connection_id}/secret",
    response_model=CalendarSecretStatusResponse,
    summary="Set or remove one calendar connection secret",
    responses=_error_responses(400, 401, 403, 422, 500, 503),
)
async def put_calendar_connection_secret(
    organization_id: str,
    connection_id: str,
    request: CalendarSecretUpdateRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> CalendarSecretStatusResponse:
    """Write or remove one calendar secret; the response never carries it."""
    try:
        entry = calendar_secret_ref(organization_id, connection_id)
    except ValueError as error:
        raise InvalidRequestError(
            "The calendar connection id is invalid",
            details={
                "organization_id": organization_id,
                "connection_id": connection_id,
            },
        ) from error
    action = "remove" if request.secret is None else "set"
    credential_action = "removed" if request.secret is None else "set"
    await _audit_preflight(
        container,
        _audit_draft(
            principal,
            http_request,
            "calendar.secret.updated",
            "credentials",
            action,
            target_type="calendar_connection",
            target_id=f"{organization_id}/{connection_id}",
        ),
    )

    def snapshot() -> str | None:
        return require_secret_store(container).read(entry)

    def write(previous: str | None) -> tuple[CalendarSecretStatus, bool]:
        status = CalendarSecretService(container.secret_store).set(
            organization_id, connection_id, request.secret
        )
        removed = request.secret is None and previous is not None
        return status, removed

    def restore(previous: str | None) -> None:
        store = require_secret_store(container)
        if previous is None:
            store.delete(entry)
        else:
            store.set(entry, previous)

    status, removed = await write_credential_with_rollback(
        container,
        snapshot=snapshot,
        write=write,
        audit_event=lambda result: credential_audit_event(
            principal,
            http_request,
            event_type="calendar.secret.updated",
            action=action,
            target_type="calendar_connection",
            target_id=f"{organization_id}/{connection_id}",
            metadata={
                "credentialAction": credential_action,
                "secretSet": result[0].secret_set,
                "removed": result[1],
                "restartRequired": result[0].restart_required,
            },
        ),
        restore=restore,
    )
    logger.info(
        "Calendar connection secret updated through the admin API",
        extra={
            **_actor(principal),
            "organization_id": organization_id,
            "connection_id": connection_id,
            "credential_action": credential_action,
            "secret_set": status.secret_set,
            "removed": removed,
            "restart_required": status.restart_required,
        },
    )
    return CalendarSecretStatusResponse(
        secret_set=status.secret_set,
        removed=removed,
        restart_required=status.restart_required,
        warning=status.warning,
    )


@router.post(
    "/admin/calendar/connections/{organization_id}/{connection_id}/secret/resolve",
    response_model=CalendarSecretValueResponse,
    summary="Resolve one calendar connection secret for the host runtime",
    responses=_error_responses(400, 401, 403, 404, 422, 500, 503),
)
async def resolve_calendar_connection_secret(
    organization_id: str,
    connection_id: str,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> CalendarSecretValueResponse:
    """Return one calendar secret only to an admin caller; never log it."""
    try:
        calendar_secret_entry(organization_id, connection_id)
    except ValueError as error:
        raise InvalidRequestError(
            "The calendar connection id is invalid",
            details={
                "organization_id": organization_id,
                "connection_id": connection_id,
            },
        ) from error
    secret = CalendarSecretService(container.secret_store).resolve(
        organization_id, connection_id
    )
    return CalendarSecretValueResponse(secret=secret)


@router.put(
    "/admin/integrations/connections/{organization_id}/{connection_id}/secret",
    response_model=IntegrationSecretStatusResponse,
    summary="Set or remove one Operations integration connection secret",
    responses=_error_responses(400, 401, 403, 422, 500, 503),
)
async def put_integration_connection_secret(
    organization_id: str,
    connection_id: str,
    request: IntegrationSecretUpdateRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> IntegrationSecretStatusResponse:
    """Write or remove one integration secret; the response never carries it."""
    try:
        entry = integration_secret_ref(organization_id, connection_id)
    except ValueError as error:
        raise InvalidRequestError(
            "The integration connection id is invalid",
            details={
                "organization_id": organization_id,
                "connection_id": connection_id,
            },
        ) from error
    action = "remove" if request.secret is None else "set"
    credential_action = "removed" if request.secret is None else "set"
    await _audit_preflight(
        container,
        _audit_draft(
            principal,
            http_request,
            "integration.secret.updated",
            "credentials",
            action,
            target_type="integration_connection",
            target_id=f"{organization_id}/{connection_id}",
        ),
    )

    def snapshot() -> str | None:
        return require_secret_store(container).read(entry)

    def write(previous: str | None) -> tuple[IntegrationSecretStatus, bool]:
        status = IntegrationSecretService(container.secret_store).set(
            organization_id, connection_id, request.secret
        )
        removed = request.secret is None and previous is not None
        return status, removed

    def restore(previous: str | None) -> None:
        store = require_secret_store(container)
        if previous is None:
            store.delete(entry)
        else:
            store.set(entry, previous)

    status, removed = await write_credential_with_rollback(
        container,
        snapshot=snapshot,
        write=write,
        audit_event=lambda result: credential_audit_event(
            principal,
            http_request,
            event_type="integration.secret.updated",
            action=action,
            target_type="integration_connection",
            target_id=f"{organization_id}/{connection_id}",
            metadata={
                "credentialAction": credential_action,
                "secretSet": result[0].secret_set,
                "removed": result[1],
                "restartRequired": result[0].restart_required,
            },
        ),
        restore=restore,
    )
    logger.info(
        "Integration connection secret updated through the admin API",
        extra={
            **_actor(principal),
            "organization_id": organization_id,
            "connection_id": connection_id,
            "credential_action": credential_action,
            "secret_set": status.secret_set,
            "removed": removed,
            "restart_required": status.restart_required,
        },
    )
    return IntegrationSecretStatusResponse(
        secret_set=status.secret_set,
        removed=removed,
        restart_required=status.restart_required,
        warning=status.warning,
    )


@router.post(
    "/admin/integrations/connections/{organization_id}/{connection_id}/secret/resolve",
    response_model=IntegrationSecretValueResponse,
    summary="Resolve one Operations integration connection secret for the host runtime",
    responses=_error_responses(400, 401, 403, 404, 422, 500, 503),
)
async def resolve_integration_connection_secret(
    organization_id: str,
    connection_id: str,
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> IntegrationSecretValueResponse:
    """Return one integration secret only to an admin caller; never log it."""
    try:
        integration_secret_entry(organization_id, connection_id)
    except ValueError as error:
        raise InvalidRequestError(
            "The integration connection id is invalid",
            details={
                "organization_id": organization_id,
                "connection_id": connection_id,
            },
        ) from error
    secret = IntegrationSecretService(container.secret_store).resolve(
        organization_id, connection_id
    )
    return IntegrationSecretValueResponse(secret=secret)


async def _audit_connection_verification_request(
    container: ServiceContainer,
    principal: Principal,
    http_request: Request,
    connection_id: str,
    service_kind: str,
) -> None:
    await _audit_preflight(
        container,
        _audit_draft(
            principal,
            http_request,
            "connection.verified",
            "administration",
            "verify",
            target_type="connection",
            target_id=connection_id,
            metadata={"serviceKind": service_kind},
        ),
    )


def _connection_verification_response(
    service_kind: str,
    check: EndpointCheck,
    body_problem: str | None,
    checked_at: datetime,
) -> ConnectionVerificationResponse:
    detail = f"Health route answered HTTP {check.status_code}."
    if body_problem is not None:
        detail = (
            f"Health route answered HTTP {check.status_code} but the response "
            f"body was not compatible: {body_problem}"
        )
    return ConnectionVerificationResponse(
        service_kind=service_kind,
        passed=check.status_code == 200 and body_problem is None,
        status_code=check.status_code,
        latency_ms=check.latency_ms,
        checked_at=checked_at,
        detail=detail,
    )


@router.post(
    "/admin/connections/{connection_id}/verify",
    response_model=ConnectionVerificationResponse,
    summary="Verify one user connection through its definition health route",
    responses=_error_responses(400, 401, 403, 404, 422, 500, 502, 503, 504),
)
async def verify_connection(
    connection_id: str,
    request: ConnectionVerificationRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    catalog: IntegrationCatalog = Depends(get_catalog),
    principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> ConnectionVerificationResponse:
    """Send the declared health route with the vault credential; never return it."""
    await _audit_connection_verification_request(
        container, principal, http_request, connection_id, request.service_kind
    )
    target = connection_verification_target(
        connection_id, request.service_kind, catalog
    )
    connection_id, integration_id, loaded, definition, routes, method, path = target
    secret = ConnectionSecretService(container.secret_store).resolve(connection_id)
    settings_now = credential_settings(container)
    base_url = effective_endpoint(loaded, settings_now, os.environ)
    if base_url is None:
        raise ConnectionVerificationUnsupportedError(
            f"Integration '{integration_id}' has no endpoint to verify",
            details={"service_kind": request.service_kind},
        )
    check = await probe_health_route(
        container,
        principal,
        http_request,
        loaded=loaded,
        definition=definition,
        settings_now=settings_now,
        base_url=base_url,
        credential=secret,
        routes=routes,
        operation="connection.verify",
        integration_id=integration_id,
        connection_id=connection_id,
        event_type="connection.verified",
        target_type="connection",
        target_id=connection_id,
        failure_metadata=lambda error: {
            "serviceKind": request.service_kind,
            "errorCode": error.code,
        },
        check=check_endpoint,
    )
    body_problem = (
        health_body_problem(definition, text=check.text, routes=routes)
        if check.status_code == 200
        else None
    )
    passed = check.status_code == 200 and body_problem is None
    checked_at = datetime.now(UTC)
    await audit_verification(
        container,
        principal,
        http_request,
        event_type="connection.verified",
        target_type="connection",
        target_id=connection_id,
        outcome="success" if passed else "failure",
        severity="info" if passed else "warning",
        metadata={
            "serviceKind": request.service_kind,
            "healthRoute": f"{method} {path}",
            "passed": passed,
            "statusCode": check.status_code,
        },
    )
    record_connection_verification(
        container,
        actor=_actor(principal),
        passed=passed,
        integration_id=integration_id,
        connection_id=connection_id,
        service_kind=request.service_kind,
        health_route=f"{method} {path}",
        status_code=check.status_code,
        latency_ms=check.latency_ms,
        response_problem=body_problem,
    )
    return _connection_verification_response(
        request.service_kind, check, body_problem, checked_at
    )


@router.get(
    "/admin/keys",
    response_model=ApiKeyListResponse,
    summary="List API keys without secrets",
    responses=_error_responses(401, 403, 500, 503),
)
async def list_api_keys(
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> ApiKeyListResponse:
    store = _require_api_keys(container)
    return ApiKeyListResponse(keys=[_key_view(record) for record in store.list()])


@router.post(
    "/admin/keys",
    response_model=ApiKeyCreateResponse,
    status_code=201,
    summary="Create an API key and return its token once",
    responses=_error_responses(400, 401, 403, 422, 500, 503),
)
async def create_api_key(
    request: ApiKeyCreateRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> ApiKeyCreateResponse:
    await _audit_preflight(
        container,
        _audit_draft(
            principal,
            http_request,
            "api_key.created",
            "credentials",
            "create",
            target_type="api_key",
            metadata={
                "name": request.name,
                "scopes": sorted(scope.value for scope in request.scopes),
            },
        ),
    )
    store = _require_api_keys(container)
    try:
        record, token = store.create(name=request.name, scopes=tuple(request.scopes))
    except ValueError as error:
        # The schema rejects a blank name first; this keeps any other store rule
        # a client error instead of an unhandled 500.
        raise InvalidRequestError(str(error)) from error
    try:
        await _audit_mandatory(
            container,
            build_event(
                "api_key.created",
                "credentials",
                "create",
                actor=actor_for_principal(principal),
                target_type="api_key",
                target_id=record.key_id,
                metadata={
                    "name": record.name,
                    "scopes": sorted(scope.value for scope in record.scopes),
                },
                source=request_source(http_request),
                delegation=delegation_from_request(http_request),
            ),
        )
    except AuditUnavailableError:
        store.discard_new(record.key_id)
        raise
    logger.info(
        "API key created",
        extra={**_actor(principal), "target_key_id": record.key_id},
    )
    return ApiKeyCreateResponse(**_key_view(record).model_dump(), token=token)


@router.delete(
    "/admin/keys/{key_id}",
    status_code=204,
    response_class=Response,
    summary="Revoke an API key",
    responses=_json_error_responses(401, 403, 404, 422, 500, 503),
)
async def revoke_api_key(
    key_id: str,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
    principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> Response:
    await _audit_preflight(
        container,
        _audit_draft(
            principal,
            http_request,
            "api_key.revoked",
            "credentials",
            "revoke",
            target_type="api_key",
            target_id=key_id,
        ),
    )
    store = _require_api_keys(container)
    if not store.revoke(key_id):
        raise HTTPException(status_code=404, detail="API key not found or already revoked")
    try:
        await _audit_mandatory(
            container,
            build_event(
                "api_key.revoked",
                "credentials",
                "revoke",
                actor=actor_for_principal(principal),
                target_type="api_key",
                target_id=key_id,
                source=request_source(http_request),
                delegation=delegation_from_request(http_request),
            ),
        )
    except AuditUnavailableError:
        store.restore_revoked(key_id)
        raise
    logger.info(
        "API key revoked",
        extra={**_actor(principal), "target_key_id": key_id},
    )
    return Response(status_code=204)
