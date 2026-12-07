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
from .configuration.runtime import load_runtime_settings
from .configuration.settings import ServiceSettings
from .contracts.exceptions import ConfigurationError, InferenceError
from .contracts.models import new_request_id
from .contracts.responses import ErrorDetail, ErrorResponse
from .contracts.version import CONTRACT_VERSION
from .media import MediaEngine
from .monitoring.logging import (
    bind_log_context,
    clear_log_context,
    configure_logging,
    get_logger,
)
from .providers.base import InferenceProvider
from .security import AuthService
from .services.container import ServiceContainer, build_container
from .storage.config import RuntimeConfigStore
from .storage.database import Database
from .storage.keys import ApiKeyStore

logger = get_logger(__name__)

#: Correlation ids travel into log lines, so only a conservative alphabet is
#: accepted from a caller-supplied `x-request-id`.
_REQUEST_ID_PATTERN = re.compile(r"[A-Za-z0-9._:-]{1,128}")


def _error_body(detail: ErrorDetail) -> dict:
    return ErrorResponse(error=detail).model_dump(mode="json")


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
        effective = settings
        resolved_config_store = config_store
        resolved_api_keys = api_keys
        if enable_database and effective.database_path:
            database = Database(effective.database_path)
            database.initialize()
            resolved_config_store = RuntimeConfigStore(database)
            resolved_api_keys = ApiKeyStore(database)
            effective, _ = load_runtime_settings(effective, resolved_config_store)
        elif enable_database:
            # An empty path deliberately keeps the service environment-only, as
            # the local engine harness needs when it changes provider settings
            # between starts.
            logger.warning(
                "Runtime configuration database disabled; using environment settings",
                extra={"setting": "database_path"},
            )

        configure_logging(effective.log_level, effective.log_json)
        auth: AuthService | None = None
        if effective.auth_enabled:
            if resolved_api_keys is None:
                raise ConfigurationError(
                    "Authentication requires a SQLite API-key store",
                    details={"setting": "auth_enabled"},
                )
            auth = AuthService(resolved_api_keys, enabled=True)
            bootstrap = (
                effective.auth_bootstrap_token.get_secret_value()
                if effective.auth_bootstrap_token is not None
                else None
            )
            auth.ensure_bootstrap(bootstrap)

        app.state.settings = effective
        container: ServiceContainer = await build_container(
            effective,
            providers,
            media_engines=media_engines,
            config_store=resolved_config_store,
            api_keys=resolved_api_keys,
            auth=auth,
        )
        app.state.container = container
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
            logger.info("Inference service stopped")

    app = FastAPI(
        title="Python Inference Service",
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

    # The allow-list is read per request so the database-backed value loaded in
    # the lifespan applies without rebuilding the middleware stack.
    app.add_middleware(
        RuntimeCORSMiddleware,
        settings_provider=lambda: getattr(app.state, "settings", settings),
    )

    # Bounds the body before it can be parsed or handed to a provider.
    app.add_middleware(
        BodySizeLimitMiddleware,
        max_bytes=lambda: getattr(app.state, "settings", settings).max_request_bytes,
    )

    @app.middleware("http")
    async def request_context(request: Request, call_next):
        # One correlation id: an accepted `x-request-id`, or a generated one. A
        # sandboxed header value is discarded rather than written into logs.
        incoming = request.headers.get("x-request-id", "")
        request_id = (
            incoming if _REQUEST_ID_PATTERN.fullmatch(incoming) else new_request_id()
        )
        request.state.request_id = request_id
        token = bind_log_context(request_id=request_id)
        try:
            response = await call_next(request)
        finally:
            clear_log_context(token)
        # Routes may adopt a body-supplied id; echo whatever ended up authoritative.
        response.headers["x-request-id"] = getattr(request.state, "request_id", request_id)
        return response

    @app.exception_handler(InferenceError)
    async def inference_error_handler(_: Request, exc: InferenceError) -> JSONResponse:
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
        return JSONResponse(
            status_code=exc.http_status,
            content=_error_body(exc.to_error_detail()),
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
        _: Request, exc: RequestValidationError
    ) -> JSONResponse:
        return JSONResponse(
            status_code=422,
            content=_error_body(
                ErrorDetail(
                    code="invalid_request",
                    message="Request validation failed",
                    details={
                        "errors": jsonable_encoder(_safe_validation_errors(exc))
                    },
                )
            ),
        )

    @app.exception_handler(Exception)
    async def unhandled_error_handler(_: Request, exc: Exception) -> JSONResponse:
        logger.exception("Unhandled request error")
        return JSONResponse(
            status_code=500,
            content=_error_body(
                ErrorDetail(code="internal_error", message="Internal server error")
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
    configure_logging(settings.log_level, settings.log_json)
    uvicorn.run(
        "inference.main:app",
        host=settings.host,
        port=settings.port,
        log_level=settings.log_level.lower(),
    )


if __name__ == "__main__":  # pragma: no cover
    main()
