"""Shared endpoint verification helpers for admin API routes."""

from __future__ import annotations

import os
from collections.abc import Awaitable, Callable
from typing import Any

from fastapi import Request

from ..configuration.settings import ServiceSettings, normalise_endpoint
from ..contracts.exceptions import (
    ConfigurationError,
    InferenceError,
    InvalidRequestError,
    ProviderNotFoundError,
)
from ..integrations import IntegrationCatalog, IntegrationDefinition, LoadedIntegration
from ..integrations.routes import Routes
from ..monitoring.diagnostics import build_occurrence
from ..monitoring.logging import get_logger
from ..providers.openai_compatible.verification import EndpointCheck
from ..security import Principal
from ..services.container import ServiceContainer
from ..services.provider_verification import (
    effective_endpoint,
    health_route,
    probe_headers,
    probe_timeouts,
    provider_api_key,
    routes_for,
    same_origin,
)
from ..storage.connections import ConnectionVerificationUnsupportedError
from .auditing import audit_verification, verification_failure_occurrence
from .credentials import connection_id as validate_connection_id
from .schemas import IntegrationVerificationRequest

logger = get_logger("inference.api.routes")


def connection_verification_target(
    connection_id: str, service_kind: str, catalog: IntegrationCatalog
) -> tuple[
    str,
    str,
    LoadedIntegration,
    IntegrationDefinition,
    Routes,
    str,
    str,
]:
    """Resolve a connection service kind to its definition, routes and health route."""
    connection_id = validate_connection_id(connection_id)
    kind, _, integration_id = service_kind.partition(":")
    loaded = catalog.get(kind, integration_id)
    if loaded is None:
        raise ProviderNotFoundError(
            f"Integration '{integration_id}' was not found",
            provider_id=integration_id,
        )
    definition = loaded.definition
    if definition.endpoint is None or definition.protocol == "none":
        raise ConnectionVerificationUnsupportedError(
            f"Integration '{integration_id}' has no endpoint to verify",
            details={"service_kind": service_kind},
        )
    if not any(
        capability.id == "health" and capability.path
        for capability in definition.capabilities
    ):
        raise ConnectionVerificationUnsupportedError(
            f"Integration '{integration_id}' declares no health route",
            details={"service_kind": service_kind},
        )
    try:
        routes = routes_for(definition)
        method, path = health_route(definition)
    except ConfigurationError as error:
        raise ConnectionVerificationUnsupportedError(
            f"Integration '{integration_id}' declares no usable health route",
            details={"service_kind": service_kind},
        ) from error
    return connection_id, integration_id, loaded, definition, routes, method, path


def record_connection_verification(
    container: ServiceContainer,
    *,
    actor: dict[str, Any],
    passed: bool,
    integration_id: str,
    connection_id: str,
    service_kind: str,
    health_route: str,
    status_code: int,
    latency_ms: float,
    response_problem: str | None = None,
) -> None:
    """Log one connection verification outcome and persist a failure occurrence."""
    log_extra = {
        **actor,
        "connection_id": connection_id,
        "service_kind": service_kind,
        "health_route": health_route,
        "passed": passed,
        "status_code": status_code,
        "latency_ms": latency_ms,
    }
    if response_problem is not None:
        log_extra["response_problem"] = response_problem
    if passed:
        logger.info("Connection verified through the admin API", extra=log_extra)
        return
    message = (
        f"Integration '{integration_id}' connection verification returned "
        f"HTTP {status_code}"
    )
    if response_problem is not None:
        message = f"{message}: response body was not compatible: {response_problem}"
    occurrence = build_occurrence(
        severity="warning",
        code="integration.verification-failed",
        operation="connection.verify",
        message=message,
        source_boundary="integration.catalog",
        provider_id=integration_id,
        integration_id=integration_id,
        connection_id=connection_id,
        details={"http_status": status_code, "status_code": status_code},
    )
    logger.warning(
        "Connection verified through the admin API",
        extra={
            **log_extra,
            "diagnostic_code": occurrence.code,
            "category": occurrence.category.value,
            "source_boundary": occurrence.source_boundary.value,
            "occurrence_id": occurrence.occurrence_id,
            "fingerprint": occurrence.fingerprint,
        },
    )
    store = container.diagnostic_occurrences
    recorder = getattr(store, "record", None)
    if callable(recorder):
        recorder(occurrence)


def verification_base_url(
    loaded: LoadedIntegration,
    definition: IntegrationDefinition,
    request: IntegrationVerificationRequest | None,
    settings_now: ServiceSettings,
    integration_id: str,
) -> str:
    """Resolve the endpoint one integration verification will probe."""
    candidate = None if request is None else request.base_url
    if candidate is not None:
        try:
            base_url = normalise_endpoint(candidate)
        except ValueError as exc:
            raise InvalidRequestError(
                f"Integration '{integration_id}' has an unusable base_url: {exc}",
                details={"definition": integration_id, "field": "base_url"},
            ) from exc
    else:
        base_url = effective_endpoint(loaded, settings_now, os.environ)
    if base_url is None:
        raise InvalidRequestError(
            f"Integration '{integration_id}' has no endpoint to test",
            details={"definition": integration_id, "field": "base_url"},
        )
    return base_url


def verification_api_key(
    container: ServiceContainer,
    loaded: LoadedIntegration,
    definition: IntegrationDefinition,
    request: IntegrationVerificationRequest | None,
    base_url: str,
    settings_now: ServiceSettings,
) -> str | None:
    """Select the credential sent by one verification, never to another origin."""
    candidate = None if request is None else request.base_url
    # A test must not turn admin access into a credential probe of another host:
    # the configured key is sent only to the host the definition is configured for.
    configured = effective_endpoint(loaded, settings_now, os.environ)
    api_key = provider_api_key(
        definition,
        settings_now,
        os.environ,
        credential_resolver=container.credential_resolver,
    )
    if candidate is not None and (
        configured is None or not same_origin(base_url, configured)
    ):
        # A different scheme, host or port must not receive the configured key.
        api_key = None
    return api_key


async def probe_health_route(
    container: ServiceContainer,
    principal: Principal,
    http_request: Request,
    *,
    loaded: LoadedIntegration,
    definition: IntegrationDefinition,
    settings_now: ServiceSettings,
    base_url: str,
    credential: str | None,
    routes: Routes,
    operation: str,
    integration_id: str,
    connection_id: str | None,
    event_type: str,
    target_type: str,
    target_id: str,
    failure_metadata: Callable[[InferenceError], dict[str, Any]],
    check: Callable[..., Awaitable[EndpointCheck]],
) -> EndpointCheck:
    """Probe a declared health route and record a failure once."""
    try:
        return await check(
            base_url=base_url,
            # The adapter's own headers, so a definition is tested the way its
            # adapter sends: a bearer token for most, a key header for Anthropic.
            headers=probe_headers(definition, credential),
            routes=routes,
            provider_id=definition.id,
            provider_name=definition.name,
            **probe_timeouts(loaded, settings_now, os.environ),
        )
    except InferenceError as error:
        await audit_verification(
            container,
            principal,
            http_request,
            event_type=event_type,
            target_type=target_type,
            target_id=target_id,
            outcome="failure",
            severity="warning",
            metadata=failure_metadata(error),
        )
        verification_failure_occurrence(
            error,
            operation=operation,
            integration_id=integration_id,
            connection_id=connection_id,
        )
        raise


__all__ = [
    "connection_verification_target",
    "probe_health_route",
    "record_connection_verification",
    "verification_api_key",
    "verification_base_url",
]
