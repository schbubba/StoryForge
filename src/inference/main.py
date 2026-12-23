"""Application entrypoint.

    uvicorn inference.main:app --host 127.0.0.1 --port 8080
    python -m inference.main
"""

from __future__ import annotations

import math
import re
from collections.abc import Sequence
from contextlib import asynccontextmanager

from fastapi import FastAPI, Request
from fastapi.encoders import jsonable_encoder
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse
from starlette.exceptions import HTTPException as StarletteHTTPException

from .api.cors import RuntimeCORSMiddleware
from .api.limits import BodySizeLimitMiddleware
from .api.openapi import normalise_openapi
from .api.routes import router
from .audit import CONTRACT_SERVICE, AuditEmitter, build_event
from .configuration.settings import ServiceSettings, check_environment
from .contracts.diagnostics import DiagnosticEvent, ErrorOccurrence, occurrence_to_event
from .contracts.exceptions import InferenceError
from .contracts.models import new_request_id
from .contracts.responses import ErrorDetail, ErrorResponse
from .contracts.version import CONTRACT_VERSION
from .integrations import IntegrationCatalog, load_catalog
from .media import MediaEngine
from .monitoring.diagnostics import (
    attached_occurrence,
    build_error_occurrence,
    build_occurrence,
    occurrence_log_extra,
)
from .monitoring.logging import (
    bind_log_context,
    clear_log_context,
    configure_logging,
    get_logger,
    uvicorn_log_level,
)
from .providers.base import InferenceProvider
from .security.loopback import (
    host_header_is_loopback,
    is_loopback_bind,
    is_loopback_peer,
    require_authenticated_bind,
)
from .services.container import ServiceContainer, build_container
from .startup import build_auth_service, prepare_startup, start_audit_emitter
from .startup_catalog import load_startup_catalog
from .storage.config import RuntimeConfigStore
from .storage.diagnostics import DiagnosticOccurrenceStore
from .storage.keys import ApiKeyStore
from .storage.vault import SecretStore
from .storage.verification import IntegrationVerificationStore

logger = get_logger(__name__)

#: Correlation ids travel into log lines, so only a conservative alphabet is
#: accepted from a caller-supplied `x-request-id`.
_REQUEST_ID_PATTERN = re.compile(r"[A-Za-z0-9._:-]{1,128}")

# Backward-compatible aliases for callers that imported the old main helpers.
_host_header_is_loopback = host_header_is_loopback
_is_loopback_bind = is_loopback_bind
_is_loopback_peer = is_loopback_peer
_require_authenticated_bind = require_authenticated_bind

def _load_catalog(
    settings: ServiceSettings,
    occurrence_store: DiagnosticOccurrenceStore | None = None,
) -> IntegrationCatalog:
    """Load the shipped catalog, then the override directory."""
    return load_startup_catalog(
        settings,
        occurrence_store,
        log=logger,
        loader=load_catalog,
    )


def _error_body(
    detail: ErrorDetail, diagnostic_events: list[DiagnosticEvent] | None = None
) -> dict:
    return ErrorResponse(
        error=detail, diagnostic_events=diagnostic_events or []
    ).model_dump(mode="json")


def _request_identity(request: Request) -> tuple[str | None, str | None]:
    trace_id = getattr(request.state, "trace_id", None)
    request_id = getattr(request.state, "request_id", None)
    return (
        trace_id if isinstance(trace_id, str) and trace_id else request_id,
        request_id if isinstance(request_id, str) and request_id else None,
    )


def _with_request_identity(
    occurrence: ErrorOccurrence, request: Request
) -> ErrorOccurrence:
    trace_id, request_id = _request_identity(request)
    updates: dict[str, object] = {}
    if occurrence.trace_id is None and trace_id is not None:
        updates["trace_id"] = trace_id
    if occurrence.request_id is None and request_id is not None:
        updates["request_id"] = request_id
    return occurrence.model_copy(update=updates) if updates else occurrence


def _record_http_occurrence(request: Request, occurrence: ErrorOccurrence) -> None:
    """Persist direct runtime occurrences, never host-owned workflow steps."""
    if request.url.path.startswith("/v1/workflow/steps/execute"):
        return
    container = getattr(request.app.state, "container", None)
    store = getattr(container, "diagnostic_occurrences", None)
    recorder = getattr(store, "record", None)
    if callable(recorder):
        recorder(occurrence)


def _safe_validation_errors(exc: RequestValidationError) -> list[dict[str, object]]:
    """Keep validation locations and reasons, but never the submitted value."""
    return [
        {
            "type": str(error.get("type", "value_error")),
            "loc": error.get("loc", []),
            "msg": str(error.get("msg", "Invalid value")),
        }
        for error in exc.errors()
    ]


def create_app(
    settings: ServiceSettings | None = None,
    providers: Sequence[InferenceProvider] | None = None,
    *,
    media_engines: Sequence[MediaEngine] | None = None,
    enable_database: bool | None = None,
    config_store: RuntimeConfigStore | None = None,
    api_keys: ApiKeyStore | None = None,
    verifications: IntegrationVerificationStore | None = None,
    secret_store: SecretStore | None = None,
    audit_emitter: AuditEmitter | None = None,
) -> FastAPI:
    """Build the application.

    ``providers`` is an injection point for tests and embedding; production
    composition comes from :class:`ProviderDiscoveryService`. Passing explicit
    ``settings`` keeps the test-friendly environment-only behaviour unless
    ``enable_database`` is true. The production ``app`` opens SQLite in its
    lifespan, so importing this module never creates the file.
    """
    if settings is None:
        settings = ServiceSettings()
        if enable_database is None:
            enable_database = True
    elif enable_database is None:
        enable_database = False

    @asynccontextmanager
    async def lifespan(app: FastAPI):
        # Validate the environment policy before opening SQLite or seeding
        # defaults: a failed start must not write a runtime document.
        check_environment()
        resources = prepare_startup(
            settings,
            enable_database=bool(enable_database),
            config_store=config_store,
            api_keys=api_keys,
            verifications=verifications,
            secret_store=secret_store,
            log=logger,
        )
        effective = resources.settings
        configure_logging(
            effective.log_level,
            effective.log_json,
            log_file=effective.log_file,
            log_dir=effective.log_dir,
        )
        network_bind = not is_loopback_bind(effective.host)
        # Configuration checks run first: a bind error must not be hidden by a
        # catalog error. Then validate the catalog once, before any provider is
        # built, so a bad definition stops startup instead of a request later.
        require_authenticated_bind(effective)
        # The environment policy gate ran before SQLite opened, even when
        # providers are injected, so no path skips it or seeds on a bad start.
        catalog = _load_catalog(
            effective, occurrence_store=resources.diagnostic_store
        )
        app.state.catalog = catalog
        auth = build_auth_service(
            effective,
            resources.api_keys,
            network_bind=network_bind,
            log=logger,
        )
        app.state.settings = effective
        resolved_audit = await start_audit_emitter(effective, audit_emitter)
        container: ServiceContainer = await build_container(
            effective,
            providers,
            catalog=catalog,
            media_engines=media_engines,
            config_store=resources.config_store,
            api_keys=resources.api_keys,
            auth=auth,
            verifications=resources.verifications,
            secret_store=resources.secret_store,
            diagnostic_store=resources.diagnostic_store,
            audit=resolved_audit,
        )
        app.state.container = container
        if resolved_audit is not None:
            await resolved_audit.enqueue(build_event(
                "service.started",
                "system",
                "start",
                target_type="service",
                target_id=CONTRACT_SERVICE,
                metadata={"service": CONTRACT_SERVICE},
            ))
        logger.info(
            "Inference service started",
            extra={
                "providers": container.providers.ids(),
                # refresh_all() already warmed the cache; do not discover again.
                "models_cached": container.models.cached_count(),
            },
        )
        try:
            yield
        finally:
            await container.aclose()
            if resolved_audit is not None:
                await resolved_audit.enqueue(build_event(
                    "service.stopped",
                    "system",
                    "stop",
                    target_type="service",
                    target_id=CONTRACT_SERVICE,
                    metadata={"service": CONTRACT_SERVICE},
                ))
                await resolved_audit.flush()
                await resolved_audit.aclose()
            logger.info("Inference service stopped")

    # The doc routes are anonymous by nature. A network service must not publish
    # its schema, so they exist only while authentication is off. ``auth_enabled``
    # is an infrastructure field: it always comes from the process environment,
    # never from the runtime configuration document.
    docs_visible = not settings.auth_enabled
    app = FastAPI(
        title="Python Inference Service",
        # Every route lives under `/v1`, including the generated schema and the
        # interactive docs, so an operator or tool that follows the service
        # documentation never lands on a FastAPI default path.
        openapi_url="/v1/openapi.json" if docs_visible else None,
        docs_url="/v1/docs" if docs_visible else None,
        redoc_url="/v1/redoc" if docs_visible else None,
        # The generated client is versioned by the wire contract, not the
        # service build version. OpenAPI 3.1 is pinned deliberately: FastAPI /
        # Pydantic v2 emit JSON Schema 2020-12, and Kiota consumes 3.1.
        version=CONTRACT_VERSION,
        description=(
            "Provider-independent inference infrastructure. Executes inference "
            "requests through pluggable engines; owns no production state."
        ),
        lifespan=lifespan,
    )
    app.openapi_version = "3.1.0"
    app.state.settings = settings

    # Bounds the body before it can be parsed or handed to a provider.
    app.add_middleware(
        BodySizeLimitMiddleware,
        max_bytes=lambda: getattr(app.state, "settings", settings).max_request_bytes,
        overrides={
            "/v1/workflow/artifacts": lambda: getattr(
                app.state, "settings", settings
            ).artifact_max_bytes,
        },
    )

    @app.middleware("http")
    async def loopback_only(request: Request, call_next):
        # The bind address is chosen by the launcher, so a non-loopback
        # INFERENCE_HOST cannot be the only guard: refuse any real client that
        # is not on this machine while authentication is off.
        current = getattr(app.state, "settings", settings)
        client = request.client.host if request.client else None
        if not current.auth_enabled and not is_loopback_peer(client):
            # Say it once per process: a flood of blocked clients must not turn
            # into a flood of log lines, but the exposure has to be visible.
            if not getattr(app.state, "remote_refusal_logged", False):
                app.state.remote_refusal_logged = True
                logger.warning(
                    "Refused a request from %s while authentication is disabled; "
                    "this process is reachable beyond loopback",
                    client,
                    extra={"setting": "host", "client": client},
                )
            return JSONResponse(
                status_code=403,
                content=_error_body(
                    ErrorDetail(
                        code="forbidden",
                        message=(
                            "The inference service accepts non-loopback requests "
                            "only with authentication enabled"
                        ),
                    )
                ),
            )
        # A loopback peer is not enough while authentication is off: a page on
        # the internet can resolve its own name to 127.0.0.1 (DNS rebinding) and
        # then reach this service as a same-origin request. The browser keeps
        # sending its own name in Host, so refuse any Host that is not this
        # machine. The rule applies to every peer: a proxy can rewrite the peer
        # address, so it cannot be the thing the decision rests on.
        if not current.auth_enabled and not host_header_is_loopback(
            request.headers.get("host")
        ):
            return JSONResponse(
                status_code=400,
                content=_error_body(
                    ErrorDetail(
                        code="invalid_host",
                        message="The Host header is not a loopback name",
                    )
                ),
            )
        return await call_next(request)

    @app.middleware("http")
    async def request_context(request: Request, call_next):
        # One correlation id: an accepted `x-request-id`, or a generated one. A
        # sandboxed header value is discarded rather than written into logs.
        incoming = request.headers.get("x-request-id", "")
        request_id = (
            incoming if _REQUEST_ID_PATTERN.fullmatch(incoming) else new_request_id()
        )
        request.state.request_id = request_id
        request.state.trace_id = request_id
        token = bind_log_context(trace_id=request_id, request_id=request_id)
        try:
            response = await call_next(request)
        finally:
            clear_log_context(token)
        # Routes may adopt a body-supplied id; echo whatever ended up authoritative.
        response.headers["x-request-id"] = getattr(request.state, "request_id", request_id)
        return response

    # Add CORS last so it is outermost. The body-limit 413 and loopback 403 then
    # carry the headers a browser needs to read those error envelopes.
    app.add_middleware(
        RuntimeCORSMiddleware,
        settings_provider=lambda: getattr(app.state, "settings", settings),
    )

    @app.exception_handler(InferenceError)
    async def inference_error_handler(request: Request, exc: InferenceError) -> JSONResponse:
        trace_id, request_id = _request_identity(request)
        occurrence = attached_occurrence(exc)
        operational = attached_occurrence(exc) is not None or exc.http_status >= 500
        if operational and occurrence is None:
            occurrence = build_error_occurrence(
                exc,
                operation=(
                    "inference.stream"
                    if request.url.path.endswith("/inference/stream")
                    else "inference.chat"
                    if request.url.path.endswith("/inference")
                    else "runtime.request"
                ),
                source_boundary="inference.service",
                trace_id=trace_id,
                request_id=request_id,
                integration_id=exc.provider_id,
            )
        if occurrence is not None:
            occurrence = _with_request_identity(occurrence, request)
            if occurrence.severity.value == "error":
                logger.error(
                    "Inference request failed: %s",
                    exc.message,
                    extra={
                        "error": exc.code,
                        "error_message": exc.message,
                        "provider_id": exc.provider_id,
                        "model_id": exc.model_id,
                        "error_details": exc.details,
                        **occurrence_log_extra(occurrence),
                    },
                )
            else:
                logger.warning(
                    "Inference request failed: %s",
                    exc.message,
                    extra={
                        "error": exc.code,
                        "error_message": exc.message,
                        "provider_id": exc.provider_id,
                        "model_id": exc.model_id,
                        "error_details": exc.details,
                        **occurrence_log_extra(occurrence),
                    },
                )
            _record_http_occurrence(request, occurrence)
        elif exc.http_status in (401, 403):
            # The authentication dependency owns the single warning for these.
            logger.debug(
                "Inference request rejected: %s",
                exc.message,
                extra={"error": exc.code},
            )
        else:
            logger.warning(
                "Inference request failed: %s",
                exc.message,
                extra={
                    "error": exc.code,
                    "error_message": exc.message,
                    "provider_id": exc.provider_id,
                    "model_id": exc.model_id,
                    "error_details": exc.details,
                },
            )
        headers: dict[str, str] = {}
        if exc.retry_after_seconds is not None:
            headers["Retry-After"] = str(max(1, math.ceil(exc.retry_after_seconds)))
        if exc.http_status == 401:
            headers["WWW-Authenticate"] = "Bearer"
        event = occurrence_to_event(occurrence) if occurrence is not None else None
        return JSONResponse(
            status_code=exc.http_status,
            content=_error_body(exc.to_error_detail(), [event] if event else []),
            headers=headers or None,
        )

    @app.exception_handler(StarletteHTTPException)
    async def http_error_handler(_: Request, exc: StarletteHTTPException) -> JSONResponse:
        code = {
            404: "not_found",
            405: "method_not_allowed",
            503: "service_unavailable",
        }.get(exc.status_code, "http_error")
        message = exc.detail if isinstance(exc.detail, str) else "Request failed"
        return JSONResponse(
            status_code=exc.status_code,
            content=_error_body(ErrorDetail(code=code, message=message)),
            headers=exc.headers,
        )

    @app.exception_handler(RequestValidationError)
    async def validation_error_handler(
        request: Request, exc: RequestValidationError
    ) -> JSONResponse:
        events: list[DiagnosticEvent] = []
        if request.url.path.startswith("/v1/workflow/steps/execute"):
            trace_id, request_id = _request_identity(request)
            occurrence = build_occurrence(
                severity="error",
                code="workflow.step-failed",
                operation="workflow.step.execute",
                message="Workflow step request validation failed",
                source_boundary="workflow.runtime",
                trace_id=trace_id,
                request_id=request_id,
            )
            logger.error(
                "Workflow step request validation failed",
                extra=occurrence_log_extra(occurrence),
            )
            events.append(occurrence_to_event(occurrence))
        return JSONResponse(
            status_code=422,
            content=_error_body(
                ErrorDetail(
                    code="invalid_request",
                    message="Request validation failed",
                    details={
                        "errors": jsonable_encoder(_safe_validation_errors(exc))
                    },
                ),
                events,
            ),
        )

    @app.exception_handler(Exception)
    async def unhandled_error_handler(request: Request, exc: Exception) -> JSONResponse:
        trace_id, request_id = _request_identity(request)
        occurrence = build_error_occurrence(
            exc,
            code="runtime.unhandled-exception",
            operation=(
                "workflow.step.execute"
                if request.url.path.startswith("/v1/workflow/steps/execute")
                else "runtime.request"
            ),
            source_boundary=(
                "workflow.runtime"
                if request.url.path.startswith("/v1/workflow/steps/execute")
                else "inference.service"
            ),
            trace_id=trace_id,
            request_id=request_id,
        )
        logger.exception(
            "Unhandled request error", extra=occurrence_log_extra(occurrence)
        )
        _record_http_occurrence(request, occurrence)
        return JSONResponse(
            status_code=500,
            content=_error_body(
                ErrorDetail(code="internal_error", message="Internal server error"),
                [occurrence_to_event(occurrence)],
            ),
        )

    # Every route is namespaced so the contract can evolve beside a live client.
    app.include_router(router, prefix="/v1")

    # Post-process once, after the routes exist: nullable scalars become type
    # arrays and the SSE frame schema is published for the generated client.
    generate_openapi = app.openapi

    def _client_openapi() -> dict:
        return normalise_openapi(generate_openapi())

    app.openapi = _client_openapi
    return app


app = create_app()


def main() -> None:  # pragma: no cover - process entrypoint
    import uvicorn

    settings = ServiceSettings()
    configure_logging(
        settings.log_level,
        settings.log_json,
        log_file=settings.log_file,
        log_dir=settings.log_dir,
    )
    uvicorn.run(
        "inference.main:app",
        host=settings.host,
        port=settings.port,
        log_level=uvicorn_log_level(settings.log_level),
        ssl_certfile=str(settings.tls_certfile) if settings.tls_certfile else None,
        ssl_keyfile=str(settings.tls_keyfile) if settings.tls_keyfile else None,
    )


if __name__ == "__main__":  # pragma: no cover
    main()
