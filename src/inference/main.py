"""Application entrypoint.

    uvicorn inference.main:app --host 127.0.0.1 --port 8080
    python -m inference.main
"""

from __future__ import annotations

import ipaddress
import math
import re
from collections.abc import Sequence
from contextlib import asynccontextmanager
from pathlib import Path
from urllib.parse import urlsplit

from fastapi import FastAPI, Request
from fastapi.encoders import jsonable_encoder
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse
from starlette.exceptions import HTTPException as StarletteHTTPException

from .api.cors import RuntimeCORSMiddleware
from .api.limits import BodySizeLimitMiddleware
from .api.openapi import normalise_openapi
from .api.routes import router
from .audit import AuditEmitter
from .configuration.runtime import load_runtime_settings
from .configuration.settings import ServiceSettings, check_environment
from .contracts.diagnostics import DiagnosticEvent, ErrorOccurrence, occurrence_to_event
from .contracts.exceptions import ConfigurationError, InferenceError
from .contracts.models import new_request_id
from .contracts.responses import ErrorDetail, ErrorResponse
from .contracts.version import CONTRACT_VERSION
from .integrations import (
    KNOWN_ADAPTERS,
    IntegrationCatalog,
    IntegrationLoadError,
    default_override_catalog,
    load_catalog,
    shipped_catalog,
)
from .media import MediaEngine
from .monitoring.diagnostics import (
    attach_occurrence,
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
from .security import AuthService
from .services.container import ServiceContainer, build_container
from .storage.config import RuntimeConfigStore
from .storage.database import Database
from .storage.diagnostics import DiagnosticOccurrenceStore
from .storage.keys import ApiKeyStore
from .storage.vault import SecretStore, open_secret_vault
from .storage.verification import IntegrationVerificationStore

logger = get_logger(__name__)

#: Correlation ids travel into log lines, so only a conservative alphabet is
#: accepted from a caller-supplied `x-request-id`.
_REQUEST_ID_PATTERN = re.compile(r"[A-Za-z0-9._:-]{1,128}")

#: Values that keep the service a loopback sidecar. Anything else is a network
#: service, which must not run without authentication.
_LOOPBACK_HOSTS = frozenset({"127.0.0.1", "::1", "localhost"})


def _require_authenticated_bind(settings: ServiceSettings) -> None:
    """Refuse an unsafe network bind.

    A non-loopback bind needs authentication, and the bearer token needs TLS in
    transit. TLS may terminate here or at a named proxy. The bind address is
    environment-only configuration, so this runs at startup, not per request.
    """
    if _is_loopback_bind(settings.host):
        return
    if not settings.auth_enabled:
        raise ConfigurationError(
            f"Binding to {settings.host} is a network service and requires "
            "authentication. Set INFERENCE_AUTH_ENABLED=true with an "
            "INFERENCE_AUTH_BOOTSTRAP_TOKEN, or bind to 127.0.0.1.",
            details={
                "setting": "host",
                "environment_variable": "INFERENCE_AUTH_ENABLED",
            },
        )
    if settings.tls_certfile is not None and settings.tls_keyfile is not None:
        return
    if settings.trust_proxy_tls:
        return
    raise ConfigurationError(
        f"Binding to {settings.host} sends bearer keys and prompts in clear "
        "text without TLS. Set INFERENCE_TLS_CERTFILE and "
        "INFERENCE_TLS_KEYFILE, set INFERENCE_TRUST_PROXY_TLS=true for a "
        "TLS-terminating proxy, or bind to 127.0.0.1.",
        details={
            "setting": "host",
            "environment_variable": "INFERENCE_TLS_CERTFILE",
        },
    )


def _override_directory(settings: ServiceSettings) -> tuple[Path | None, bool]:
    """The directory to read, and whether an operator named it.

    Unset means the documented per-user location, so a file dropped there is
    read without setting anything. An empty value means no overrides at all.
    The second item separates a normal absence from a mistake: a default
    directory that does not exist is every fresh install, while a configured
    one that does not exist is worth saying out loud.
    """
    value = settings.integrations_path
    if value is None:
        return default_override_catalog().resolve(), False
    value = value.strip()
    if not value:
        return None, False
    # Resolve against the working directory once, so the log names the path the
    # process actually read rather than a relative name that may mean another.
    return Path(value).expanduser().resolve(), True


def _load_catalog(
    settings: ServiceSettings,
    occurrence_store: DiagnosticOccurrenceStore | None = None,
) -> IntegrationCatalog:
    """Load the shipped catalog, then the override directory.

    The log line says what each directory contributed, because a definition an
    operator placed outside the package is otherwise invisible: it changes the
    catalog hash and the provider list and nothing else names it.
    """

    def warn_catalog(code: str, message: str, path: Path) -> None:
        logger.warning(
            "%s",
            message,
            extra={
                "setting": "integrations_path",
                "path": str(path),
                "diagnostic_code": code,
                "category": "integration",
                "source_boundary": "integration.catalog",
            },
        )
        if occurrence_store is not None:
            occurrence_store.record(
                build_occurrence(
                    severity="warning",
                    code=code,
                    operation="integration.catalog.load",
                    message=message,
                    source_boundary="integration.catalog",
                    details={"setting": "integrations_path"},
                )
            )

    overrides, configured = _override_directory(settings)
    if overrides is not None and not overrides.is_dir():
        if overrides.exists():
            if configured:
                # A named path that is not a directory is an operator mistake.
                error = ConfigurationError(
                    f"The integration override path is not a directory: {overrides}",
                    details={"setting": "integrations_path", "path": str(overrides)},
                )
                occurrence = build_error_occurrence(
                    error,
                    code="integration.override-path-invalid",
                    operation="integration.catalog.load",
                    source_boundary="integration.catalog",
                    details={"setting": "integrations_path"},
                )
                attach_occurrence(error, occurrence)
                if occurrence_store is not None:
                    occurrence_store.record(occurrence)
                raise error
            warn_catalog(
                "integration.override-path-invalid",
                "Integration override path is not a directory; reading none",
                overrides,
            )
        elif configured:
            warn_catalog(
                "integration.override-missing",
                "Integration override directory does not exist; reading none",
                overrides,
            )
        else:
            logger.debug(
                "No integration override directory; reading the shipped catalog only",
                extra={"setting": "integrations_path", "path": str(overrides)},
            )
    shipped = shipped_catalog()
    if overrides is not None and shipped.resolve().is_relative_to(overrides):
        # Reading the shipped catalog again as if it were overrides would report
        # every shipped definition as an override, which is never what is meant.
        warn_catalog(
            "integration.override-contains-shipped",
            "The integration override directory contains the shipped catalog; reading none",
            overrides,
        )
        overrides = None
    try:
        catalog = load_catalog(shipped, overrides, adapters=KNOWN_ADAPTERS)
    except IntegrationLoadError as error:
        occurrence = build_error_occurrence(
            error,
            code="integration.catalog-load-failed",
            operation="integration.catalog.load",
            source_boundary="integration.catalog",
        )
        attach_occurrence(error, occurrence)
        if occurrence_store is not None:
            occurrence_store.record(occurrence)
        raise
    from_overrides = sorted(
        f"{kind}/{integration_id}"
        for (kind, integration_id), entry in catalog.entries.items()
        if entry.origin == "override"
    )
    named = f" ({', '.join(from_overrides)})" if from_overrides else ""
    logger.info(
        "Loaded the integration catalog: %d shipped, %d from the override directory%s",
        len(catalog) - len(from_overrides),
        len(from_overrides),
        named,
        extra={
            "catalog_hash": catalog.digest,
            "overrides": from_overrides,
            "override_path": str(overrides) if overrides else None,
        },
    )
    return catalog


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


def _is_loopback_address(host: str) -> bool:
    """True only for an IP literal in the loopback range."""
    try:
        address = ipaddress.ip_address(host)
    except ValueError:
        return False
    # A dual-stack socket reports IPv4 peers this way.
    if address.version == 6 and address.ipv4_mapped is not None:
        address = address.ipv4_mapped
    return address.is_loopback


def _is_loopback_bind(host: str | None) -> bool:
    """Whether a bind address is proven to accept only loopback connections.

    A name this process cannot resolve (a machine's LAN hostname, for example)
    binds a network interface, so anything unrecognised is a network bind. An
    empty host is unusable for uvicorn and is treated the same way.
    """
    if not host:
        return False
    return host in _LOOPBACK_HOSTS or _is_loopback_address(host)


def _is_loopback_peer(host: str | None) -> bool:
    """Whether a request peer can only have come from this machine.

    Addressless transports are local by construction: a unix socket is a
    filesystem path (uvicorn reports ``None`` for it) and the in-process test
    client only has a name. Neither can be reached from the network.
    """
    if not host or host in _LOOPBACK_HOSTS:
        return True
    try:
        ipaddress.ip_address(host)
    except ValueError:
        return True
    return _is_loopback_address(host)


def _host_header_is_loopback(value: str | None) -> bool:
    """True when a ``Host`` header names this machine.

    The port is not compared. A browser cannot forge the host name, so the name
    is the part that blocks DNS rebinding, and the service may listen on any
    port. A missing or malformed header is refused.
    """
    if not value:
        return False
    # A Host header is an authority only. Userinfo, a path or a query is not a
    # name, and urlsplit would otherwise read past the userinfo to the host.
    if "@" in value or value.endswith(":") or any(
        character in value for character in "/?#"
    ):
        return False
    try:
        parsed = urlsplit(f"//{value}")
        hostname = parsed.hostname
        port = parsed.port
    except ValueError:
        return False
    if not hostname or (port is not None and not 1 <= port <= 65535):
        return False
    return hostname.lower().rstrip(".") in _LOOPBACK_HOSTS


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
        effective = settings
        resolved_config_store = config_store
        resolved_api_keys = api_keys
        resolved_verifications = verifications
        resolved_secret_store = secret_store
        diagnostic_store: DiagnosticOccurrenceStore | None = None
        if enable_database and effective.database_path:
            # Open and validate the vault before touching the database so a
            # corrupt vault fails startup without writing runtime state.
            if resolved_secret_store is None:
                resolved_secret_store = open_secret_vault(effective.database_path)
            database = Database(effective.database_path)
            database.initialize()
            diagnostic_store = DiagnosticOccurrenceStore(database)
            diagnostic_store.cleanup()
            resolved_config_store = RuntimeConfigStore(database)
            resolved_api_keys = ApiKeyStore(database)
            resolved_verifications = IntegrationVerificationStore(database)
            effective, _ = load_runtime_settings(
                effective, resolved_config_store, occurrence_store=diagnostic_store
            )
        elif enable_database:
            # An empty path deliberately keeps the service environment-only, as
            # the local engine harness needs when it changes provider settings
            # between starts.
            logger.warning(
                "Runtime configuration database disabled; using environment settings",
                extra={
                    "setting": "database_path",
                    "diagnostic_code": "configuration.database-disabled",
                    "category": "configuration",
                    "source_boundary": "inference.service",
                },
            )

        configure_logging(
            effective.log_level,
            effective.log_json,
            log_file=effective.log_file,
            log_dir=effective.log_dir,
        )
        network_bind = not _is_loopback_bind(effective.host)
        # Configuration checks run first: a bind error must not be hidden by a
        # catalog error. Then validate the catalog once, before any provider is
        # built, so a bad definition stops startup instead of a request later.
        _require_authenticated_bind(effective)
        # The environment policy gate ran before SQLite opened, even when
        # providers are injected, so no path skips it or seeds on a bad start.
        catalog = _load_catalog(effective, occurrence_store=diagnostic_store)
        app.state.catalog = catalog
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
            if network_bind:
                logger.warning(
                    "Inference service bound to %s; health stays public and every "
                    "other request needs an API key",
                    effective.host,
                    extra={"setting": "host", "host": effective.host},
                )

        app.state.settings = effective
        resolved_audit = (
            audit_emitter
            if audit_emitter is not None
            else AuditEmitter.from_settings(effective)
        )
        if resolved_audit is not None:
            await resolved_audit.start()
        container: ServiceContainer = await build_container(
            effective,
            providers,
            catalog=catalog,
            media_engines=media_engines,
            config_store=resolved_config_store,
            api_keys=resolved_api_keys,
            auth=auth,
            verifications=resolved_verifications,
            secret_store=resolved_secret_store,
            diagnostic_store=diagnostic_store,
            audit=resolved_audit,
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
            if resolved_audit is not None:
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
        if not current.auth_enabled and not _is_loopback_peer(client):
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
        if not current.auth_enabled and not _host_header_is_loopback(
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
