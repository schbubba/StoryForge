"""Shared credential mutation helpers for configured integrations and connections."""

from __future__ import annotations

import os
import re
from collections.abc import Callable
from dataclasses import dataclass
from functools import partial
from typing import Any, TypeVar

from fastapi import HTTPException, Request

from ..audit import (
    actor_for_principal,
    build_event,
    delegation_from_request,
    request_source,
)
from ..contracts.exceptions import InvalidRequestError
from ..integrations import IntegrationCatalog, IntegrationDefinition
from ..media.credentials import media_credential_status
from ..security import Principal
from ..services.container import ServiceContainer
from ..services.provider_verification import provider_credential
from ..storage.connections import (
    ConnectionSecretService,
    ConnectionSecretStatus,
    connection_secret_ref,
)
from ..storage.credentials import both_sources_warning, environment_fallback_warning
from ..storage.vault import SecretStore
from ..storage.verification import VerificationRecord
from .auditing import audit_mutation_with_rollback, restore_verification
from .config_helpers import credential_settings
from .schemas import IntegrationCredentialStatusResponse

_INTEGRATION_ID = re.compile(r"^[a-z0-9][a-z0-9-]*$")

S = TypeVar("S")
T = TypeVar("T")


@dataclass(frozen=True)
class IntegrationCredentialSnapshot:
    """The secret and verification state captured before an integration write."""

    store: SecretStore
    previous_secret: str | None
    previous_verification: VerificationRecord | None


@dataclass(frozen=True)
class ConnectionCredentialSnapshot:
    """The secret and service state captured before a connection write."""

    service: ConnectionSecretService
    previous_secret: str | None


def require_secret_store(container: ServiceContainer) -> SecretStore:
    if container.secret_store is None:
        raise HTTPException(
            status_code=503, detail="The credential vault is not available"
        )
    return container.secret_store


def connection_id(connection_id: str) -> str:
    try:
        connection_secret_ref(connection_id)
    except ValueError as error:
        raise InvalidRequestError(
            "The connection id is invalid",
            details={"connection_id": connection_id},
        ) from error
    return connection_id


def connection_credential_status(
    status: ConnectionSecretStatus,
) -> IntegrationCredentialStatusResponse:
    return IntegrationCredentialStatusResponse(
        api_key_set=status.secret_set,
        api_key_source="managed" if status.secret_set else "unset",
        restart_required=status.restart_required,
        warning=status.warning,
    )


def credential_definition(
    catalog: IntegrationCatalog, integration_id: str
) -> IntegrationDefinition:
    if len(integration_id) > 128 or _INTEGRATION_ID.fullmatch(integration_id) is None:
        raise InvalidRequestError(
            "The integration id is invalid",
            details={"field": "integration_id"},
        )
    for kind in ("inference", "media"):
        loaded = catalog.get(kind, integration_id)
        if loaded is not None:
            return loaded.definition
    raise HTTPException(
        status_code=404,
        detail=f"Integration '{integration_id}' was not found",
    )


def credential_audit_event(
    principal: Principal,
    http_request: Request,
    *,
    event_type: str,
    action: str,
    target_type: str,
    target_id: str,
    metadata: dict[str, Any],
) -> dict[str, Any]:
    """Build the shared credential mutation audit event."""
    return build_event(
        event_type,
        "credentials",
        action,
        actor=actor_for_principal(principal),
        target_type=target_type,
        target_id=target_id,
        metadata=metadata,
        source=request_source(http_request),
        delegation=delegation_from_request(http_request),
    )


def snapshot_integration_credential(
    container: ServiceContainer, integration_id: str
) -> IntegrationCredentialSnapshot:
    store = require_secret_store(container)
    previous_secret = store.read(integration_id)
    previous_verification = (
        container.verifications.get(integration_id)
        if container.verifications is not None
        else None
    )
    return IntegrationCredentialSnapshot(
        store=store,
        previous_secret=previous_secret,
        previous_verification=previous_verification,
    )


def apply_integration_credential(
    container: ServiceContainer,
    integration_id: str,
    api_key: str | None,
    snapshot: IntegrationCredentialSnapshot,
) -> bool:
    """Apply one configured integration credential change and invalidate caches."""
    removed = False
    if api_key is None:
        removed = snapshot.store.delete(integration_id)
    else:
        snapshot.store.set(integration_id, api_key)
    container.discovery.invalidate_health(integration_id)
    if container.verifications is not None:
        container.verifications.clear(integration_id)
    if container.models is not None:
        container.models.invalidate(integration_id)
    return removed


def restore_integration_credential(
    container: ServiceContainer,
    integration_id: str,
    snapshot: IntegrationCredentialSnapshot,
) -> None:
    """Restore the stored credential and readiness state after an audit failure."""
    if snapshot.previous_secret is None:
        snapshot.store.delete(integration_id)
    else:
        snapshot.store.set(integration_id, snapshot.previous_secret)
    container.discovery.invalidate_health(integration_id)
    if container.verifications is not None:
        restore_verification(
            container.verifications,
            integration_id,
            snapshot.previous_verification,
        )
    if container.models is not None:
        container.models.invalidate(integration_id)


def integration_credential_view(
    container: ServiceContainer,
    definition: IntegrationDefinition,
    removed: bool,
) -> tuple[bool, str, str | None, bool]:
    """Resolve credential status without exposing any secret value."""
    status = (
        media_credential_status(
            definition,
            environ=os.environ,
            credential_resolver=container.credential_resolver,
        )
        if definition.kind == "media"
        else None
    )
    if status is not None:
        api_key_set = status.api_key_set
        api_key_source = status.api_key_source
        warning = status.warning
    else:
        resolved = provider_credential(
            definition,
            credential_settings(container),
            os.environ,
            credential_resolver=container.credential_resolver,
        )
        api_key_set = resolved.api_key is not None
        api_key_source = resolved.source
        warning = (
            both_sources_warning() if resolved.ignored_environment else None
        )
    if removed and api_key_source == "environment":
        warning = environment_fallback_warning()
    restart_required = (
        container.credential_resolver.restart_required
        if container.credential_resolver is not None
        else False
    )
    return api_key_set, api_key_source, warning, restart_required


def snapshot_connection_credential(
    container: ServiceContainer, connection_id: str
) -> ConnectionCredentialSnapshot:
    store = require_secret_store(container)
    service = ConnectionSecretService(store)
    previous_secret = store.read(connection_secret_ref(connection_id))
    return ConnectionCredentialSnapshot(
        service=service,
        previous_secret=previous_secret,
    )


def restore_connection_credential(
    connection_id: str, snapshot: ConnectionCredentialSnapshot
) -> None:
    snapshot.service.set(connection_id, snapshot.previous_secret)


async def write_credential_with_rollback(
    container: ServiceContainer,
    *,
    snapshot: Callable[[], S],
    write: Callable[[S], T],
    audit_event: Callable[[T], dict[str, Any]],
    restore: Callable[[S], None],
) -> T:
    """Snapshot, mutate, and audit one credential write; restore on audit failure."""
    previous = snapshot()
    result = write(previous)
    await audit_mutation_with_rollback(
        container, audit_event(result), partial(restore, previous)
    )
    return result


__all__ = [
    "ConnectionCredentialSnapshot",
    "IntegrationCredentialSnapshot",
    "apply_integration_credential",
    "connection_credential_status",
    "connection_id",
    "credential_audit_event",
    "credential_definition",
    "integration_credential_view",
    "require_secret_store",
    "restore_connection_credential",
    "restore_integration_credential",
    "snapshot_connection_credential",
    "snapshot_integration_credential",
    "write_credential_with_rollback",
]
