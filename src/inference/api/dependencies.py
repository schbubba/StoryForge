"""Shared FastAPI dependencies."""

from __future__ import annotations

from fastapi import Depends, HTTPException, Request
from fastapi.security import HTTPAuthorizationCredentials, HTTPBearer

from ..audit import actor_for_principal, build_event, request_source
from ..contracts.exceptions import (
    AuthenticationRequiredError,
    PermissionDeniedError,
)
from ..integrations import IntegrationCatalog
from ..monitoring.logging import get_logger
from ..security import ANONYMOUS, AuthService, Principal
from ..services.container import ServiceContainer
from ..storage.keys import ApiScope

logger = get_logger(__name__)

#: Published as the OpenAPI security scheme. ``auto_error`` is off so a disabled
#: authenticator can treat a missing header as anonymous.
bearer_scheme = HTTPBearer(
    auto_error=False,
    scheme_name="ApiKey",
    description="Bearer API key created through /v1/admin/keys",
)


def get_container(request: Request) -> ServiceContainer:
    container = getattr(request.app.state, "container", None)
    if container is None:  # pragma: no cover - lifespan always sets this
        raise HTTPException(status_code=503, detail="Service container is not initialized")
    return container


def get_catalog(request: Request) -> IntegrationCatalog:
    catalog = getattr(request.app.state, "catalog", None)
    if catalog is None:  # pragma: no cover - lifespan always sets this
        raise HTTPException(status_code=503, detail="Integration catalog is not initialized")
    return catalog


def _auth(request: Request) -> AuthService | None:
    return get_container(request).auth


def require_scope(scope: ApiScope):
    """Require a bearer key with ``scope`` when authentication is enabled."""

    async def dependency(
        request: Request,
        credentials: HTTPAuthorizationCredentials | None = Depends(bearer_scheme),
    ) -> Principal:
        auth = _auth(request)
        if auth is None or not auth.enabled:
            return ANONYMOUS
        token = credentials.credentials if credentials is not None else None
        try:
            return auth.authorize(token, scope)
        except (AuthenticationRequiredError, PermissionDeniedError) as error:
            # Never log the token. The peer and route are enough to correlate a
            # failure without disclosing a credential.
            logger.warning(
                "API key authentication failed",
                extra={
                    "peer": request.client.host if request.client else None,
                    "path": request.url.path,
                    "scope": scope.value,
                    "reason": type(error).__name__,
                },
            )
            emitter = get_container(request).audit
            if emitter is not None:
                try:
                    denied_principal = (
                        None
                        if isinstance(error, AuthenticationRequiredError)
                        else auth.identify(token)
                    )
                    await emitter.enqueue(
                        build_event(
                            "auth.api.denied",
                            "authentication"
                            if isinstance(error, AuthenticationRequiredError)
                            else "authorization",
                            "access",
                            actor=actor_for_principal(denied_principal),
                            target_type="api_route",
                            target_id=request.url.path,
                            outcome="denied",
                            severity="warning",
                            reason=type(error).__name__,
                            metadata={
                                "method": request.method,
                                "path": request.url.path,
                                "requiredScope": scope.value,
                            },
                            source=request_source(request),
                        )
                    )
                except Exception:  # noqa: BLE001 - never mask the auth answer
                    logger.warning(
                        "Could not queue an authentication audit event",
                        extra={"path": request.url.path},
                    )
            raise

    # The route sweep test reads the declared scope, so a route that leaves the
    # dependency out is a failing test rather than a silently public endpoint.
    dependency.required_scopes = (scope,)
    return dependency


__all__ = ["bearer_scheme", "get_catalog", "get_container", "require_scope"]
