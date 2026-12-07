"""REST endpoints.

Errors are raised as :class:`InferenceError` and normalised by the handlers in
``inference.main``; provider diagnostics are logged, not returned.
"""

from __future__ import annotations

from collections.abc import AsyncIterator

from fastapi import APIRouter, Depends, HTTPException, Query, Request, Response
from fastapi.responses import JSONResponse, PlainTextResponse, StreamingResponse

from .. import __version__
from ..contracts.exceptions import InferenceError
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
from ..monitoring.logging import bind_log_context, clear_log_context, get_logger
from ..services.container import ServiceContainer
from .openapi import STREAM_EVENT_REF
from .schemas import (
    ModelListResponse,
    ProviderHealthEntry,
    ProviderListResponse,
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


def get_container(request: Request) -> ServiceContainer:
    container = getattr(request.app.state, "container", None)
    if container is None:  # pragma: no cover - lifespan always sets this
        raise HTTPException(status_code=503, detail="Service container is not initialized")
    return container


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
    responses=_error_responses(500),
)
async def list_providers(
    container: ServiceContainer = Depends(get_container),
) -> ProviderListResponse:
    return ProviderListResponse(providers=await container.describe_providers())


@router.get(
    "/providers/{provider_id}",
    response_model=ProviderInfo,
    responses=_error_responses(404, 422, 500),
)
async def get_provider(
    provider_id: str,
    container: ServiceContainer = Depends(get_container),
) -> ProviderInfo:
    return await container.describe_provider(provider_id)


@router.get(
    "/providers/{provider_id}/models",
    response_model=ModelListResponse,
    responses=_error_responses(404, 422, 500, 503),
)
async def list_provider_models(
    provider_id: str,
    refresh: bool = Query(default=False, description=_MODEL_REFRESH_DESCRIPTION),
    container: ServiceContainer = Depends(get_container),
) -> ModelListResponse:
    models = await container.models.list_models(provider_id=provider_id, refresh=refresh)
    return ModelListResponse(models=models, count=len(models))


@router.get(
    "/models",
    response_model=ModelListResponse,
    responses=_error_responses(404, 422, 500, 503),
)
async def list_models(
    provider_id: str | None = Query(default=None, description="Restrict to one provider"),
    refresh: bool = Query(default=False, description=_MODEL_REFRESH_DESCRIPTION),
    container: ServiceContainer = Depends(get_container),
) -> ModelListResponse:
    models = await container.models.list_models(provider_id=provider_id, refresh=refresh)
    return ModelListResponse(models=models, count=len(models))


@router.get(
    "/models/{model_id:path}",
    response_model=ModelInfo,
    responses=_error_responses(400, 404, 422, 500, 503),
)
async def get_model(
    model_id: str,
    provider: str | None = Query(default=None, description="Disambiguate the provider"),
    container: ServiceContainer = Depends(get_container),
) -> ModelInfo:
    _, model = await container.models.get(model_id, provider)
    return model


@router.post(
    "/providers/{provider_id}/models/{model_id:path}/load",
    response_model=ModelInfo,
    summary="Load a model through its provider",
    responses=_error_responses(400, 404, 422, 500, 502, 503),
)
async def load_model(
    provider_id: str,
    model_id: str,
    options: LoadModelOptions | None = None,
    container: ServiceContainer = Depends(get_container),
) -> ModelInfo:
    return await container.load_model(provider_id, model_id, options)


@router.post(
    "/providers/{provider_id}/models/{model_id:path}/unload",
    status_code=204,
    response_class=Response,
    summary="Unload a model through its provider",
    responses=_json_error_responses(400, 404, 422, 500, 502, 503),
)
async def unload_model(
    provider_id: str,
    model_id: str,
    container: ServiceContainer = Depends(get_container),
) -> Response:
    await container.unload_model(provider_id, model_id)
    return Response(status_code=204)


@router.get(
    "/capabilities",
    response_model=CapabilityReport,
    responses=_error_responses(500),
)
async def capabilities(
    container: ServiceContainer = Depends(get_container),
) -> CapabilityReport:
    return await container.capabilities.report()


@router.post(
    "/inference",
    response_model=InferenceResponse,
    responses=_error_responses(400, 404, 413, 422, 429, 500, 502, 503, 504),
)
async def infer(
    request: InferenceRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
) -> InferenceResponse:
    return await container.inference.infer(_correlate_request_id(request, http_request))


def _encode_event(event: StreamEvent) -> str:
    return f"event: {event.type.value}\ndata: {event.model_dump_json()}\n\n"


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
        **_error_responses(400, 404, 413, 422, 429, 500, 502, 503, 504),
    },
)
async def infer_stream(
    request: InferenceRequest,
    http_request: Request,
    container: ServiceContainer = Depends(get_container),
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
        return StreamingResponse(
            event_source(),
            media_type="text/event-stream",
            headers={
                "Cache-Control": "no-cache",
                "Connection": "keep-alive",
                "X-Accel-Buffering": "no",
            },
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
        **_json_error_responses(404, 500),
    },
)
async def metrics(container: ServiceContainer = Depends(get_container)) -> PlainTextResponse:
    if not container.settings.expose_metrics:
        raise HTTPException(status_code=404, detail="Metrics are disabled")
    return PlainTextResponse(
        container.metrics.render(),
        media_type="text/plain; version=0.0.4; charset=utf-8",
    )
