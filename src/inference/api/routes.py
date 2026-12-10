"""REST endpoints.

Errors are raised as :class:`InferenceError` and normalised by the handlers in
``inference.main``; provider diagnostics are logged, not returned.
"""

from __future__ import annotations

from collections.abc import AsyncIterator

from fastapi import APIRouter, Depends, HTTPException, Query, Request, Response
from fastapi.responses import JSONResponse, PlainTextResponse, StreamingResponse
from pydantic import ValidationError
from starlette.types import Receive, Scope, Send

from .. import __version__
from ..configuration.runtime import (
    runtime_document,
    updated_runtime_document,
    with_config_version,
)
from ..contracts.exceptions import ConfigurationError, InferenceError, InvalidRequestError
from ..contracts.media import MediaRequest, MediaResponse
from ..contracts.models import HealthReport, HealthStatus, ModelInfo, ProviderInfo
from ..contracts.requests import InferenceRequest, LoadModelOptions
from ..contracts.responses import (
    CapabilityReport,
    ErrorDetail,
    ErrorResponse,
    InferenceResponse,
    StreamEvent,
    StreamEventType,
)
from ..contracts.version import CONTRACT_VERSION
from ..integrations import IntegrationCatalog
from ..monitoring.logging import bind_log_context, clear_log_context, get_logger
from ..security import Principal
from ..services.container import ServiceContainer
from ..services.inference_service import StreamPreparation
from ..storage.config import redact_runtime_document, restore_redacted_secrets
from ..storage.keys import ApiScope
from .dependencies import get_catalog, get_container, require_scope
from .openapi import STREAM_EVENT_REF
from .schemas import (
    ApiKeyCreateRequest,
    ApiKeyCreateResponse,
    ApiKeyListResponse,
    ApiKeyView,
    IntegrationConfigView,
    ModelListResponse,
    PrincipalResponse,
    ProviderHealthEntry,
    ProviderListResponse,
    RuntimeConfig,
    RuntimeConfigResponse,
    RuntimeConfigUpdateResponse,
    ServiceHealthResponse,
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
        details={"provider_count": len(entries)},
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


def _encode_event(event: StreamEvent) -> str:
    return f"event: {event.type.value}\ndata: {event.model_dump_json()}\n\n"


class _ReleasingStreamingResponse(StreamingResponse):
    """An SSE response that frees its admission slot when it unwinds.

    Starlette never closes ``body_iterator`` itself, so a client that
    disconnects at a send boundary would otherwise leave the slot to the loop's
    async-generator finalizer, which can be arbitrarily late.
    """

    def __init__(
        self, content: AsyncIterator[str], *, preparation: StreamPreparation
    ) -> None:
        super().__init__(
            content,
            media_type="text/event-stream",
            headers={
                "Cache-Control": "no-cache",
                "Connection": "keep-alive",
                "X-Accel-Buffering": "no",
            },
        )
        self._content = content
        self._preparation = preparation

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        try:
            await super().__call__(scope, receive, send)
        finally:
            # Close the stream first so the provider stops, but release the slot
            # even when that close is itself cancelled.
            try:
                await self._content.aclose()
            finally:
                self._preparation.release()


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

    async def event_source() -> AsyncIterator[str]:
        token = bind_log_context(request_id=payload.request_id)
        try:
            async for event in container.inference.stream(payload, preparation):
                yield _encode_event(event)
        except InferenceError as exc:
            logger.warning(
                "Streaming request failed: %s",
                exc.message,
                extra={
                    "error": exc.code,
                    "error_message": exc.message,
                    "provider_id": exc.provider_id,
                    "model_id": exc.model_id,
                    "error_details": exc.details,
                },
            )
            yield _encode_event(
                StreamEvent(
                    type=StreamEventType.ERROR,
                    request_id=payload.request_id,
                    error=exc.to_error_detail(),
                )
            )
        except Exception:  # noqa: BLE001 - last-resort stream guard
            logger.exception("Unhandled error while streaming")
            yield _encode_event(
                StreamEvent(
                    type=StreamEventType.ERROR,
                    request_id=payload.request_id,
                    error=ErrorDetail(
                        code="internal_error", message="Internal server error"
                    ),
                )
            )
        finally:
            clear_log_context(token)

    try:
        return _ReleasingStreamingResponse(event_source(), preparation=preparation)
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


def _updated_document(
    container: ServiceContainer, stored: dict | None, supplied: dict
) -> dict:
    """The complete document an update produces, or an ``invalid_request`` (400)."""
    try:
        return updated_runtime_document(stored, container.settings, supplied)
    except ConfigurationError as exc:
        raise InvalidRequestError(exc.message, details=exc.details) from exc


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


def _key_view(record) -> ApiKeyView:
    return ApiKeyView(
        key_id=record.key_id,
        name=record.name,
        scopes=sorted(record.scopes, key=lambda scope: scope.value),
        created_at=record.created_at,
        last_used_at=record.last_used_at,
        revoked_at=record.revoked_at,
    )


@router.get(
    "/admin/config",
    response_model=RuntimeConfigResponse,
    summary="Read the effective runtime configuration",
    responses=_error_responses(400, 401, 403, 500, 503),
)
async def get_admin_config(
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> RuntimeConfigResponse:
    store = _require_config_store(container)
    document = _updated_document(container, store.load(), {})
    redacted, redacted_fields = redact_runtime_document(document)
    configs = container.discovery.configs
    return RuntimeConfigResponse(
        config=_config_view(redacted),
        redacted_fields=redacted_fields,
        restart_required=document != runtime_document(container.settings),
        integrations=(
            None
            if configs is None
            else [IntegrationConfigView.from_config(definition) for definition in configs]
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
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> RuntimeConfigUpdateResponse:
    store = _require_config_store(container)
    stored = store.load()
    # Only the supplied fields are serialised, so a client can send the one setting
    # it changes; the rest of the stored document is kept, field by field, including
    # inside a provider section. ``null`` is how a setting is cleared outright.
    supplied = restore_redacted_secrets(
        config.model_dump(mode="json", exclude_unset=True),
        _updated_document(container, stored, {}),
    )
    # Persist the validated, complete document, so GET returns exactly what took
    # effect and a cleared key cannot fall back to the environment on the next read.
    document = _updated_document(container, stored, supplied)
    updated_at = store.save(with_config_version(document))
    logger.info("Runtime configuration updated through the admin API")
    return RuntimeConfigUpdateResponse(
        updated_at=updated_at,
        restart_required=document != runtime_document(container.settings),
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
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> ApiKeyCreateResponse:
    store = _require_api_keys(container)
    try:
        record, token = store.create(name=request.name, scopes=tuple(request.scopes))
    except ValueError as error:
        # The schema rejects a blank name first; this keeps any other store rule
        # a client error instead of an unhandled 500.
        raise InvalidRequestError(str(error)) from error
    logger.info("API key created", extra={"key_id": record.key_id})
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
    container: ServiceContainer = Depends(get_container),
    _principal: Principal = Depends(require_scope(ApiScope.ADMIN)),
) -> Response:
    store = _require_api_keys(container)
    if not store.revoke(key_id):
        raise HTTPException(status_code=404, detail="API key not found or already revoked")
    logger.info("API key revoked", extra={"key_id": key_id})
    return Response(status_code=204)
