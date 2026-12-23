"""Shared audit and verification helpers for admin API routes."""

from __future__ import annotations

from collections.abc import Callable
from typing import Any

from fastapi import Request

from ..audit import (
    actor_for_principal,
    build_event,
    delegation_from_request,
    request_source,
)
from ..contracts.exceptions import AuditUnavailableError, InferenceError
from ..monitoring.diagnostics import attach_occurrence, build_error_occurrence
from ..security import Principal
from ..services.container import ServiceContainer
from ..storage.verification import IntegrationVerificationStore, VerificationRecord


async def audit_mandatory(container: ServiceContainer, event: dict[str, Any]) -> None:
    if container.audit is not None:
        await container.audit.emit_mandatory(event)


def restore_verification(
    verifications: IntegrationVerificationStore,
    integration_id: str,
    previous: VerificationRecord | None,
) -> None:
    """Restore the readiness gate after a failed mandatory audit write."""
    if previous is None:
        verifications.clear(integration_id)
        return
    verifications.record(
        integration_id,
        base_url=previous.base_url,
        health_method=previous.health_method,
        health_path=previous.health_path,
        verified_at=previous.verified_at,
        credential_sent=previous.credential_sent,
    )


async def audit_mutation_with_rollback(
    container: ServiceContainer,
    event: dict[str, Any],
    rollback: Callable[[], None],
) -> None:
    """Write a mandatory audit event; undo the mutation if the write fails."""
    try:
        await audit_mandatory(container, event)
    except AuditUnavailableError:
        rollback()
        raise


async def audit_verification(
    container: ServiceContainer,
    principal: Principal,
    http_request: Request,
    *,
    event_type: str,
    target_type: str,
    target_id: str,
    outcome: str,
    severity: str,
    metadata: dict[str, Any],
) -> None:
    """Write one verification outcome to the mandatory audit trail."""
    await audit_mandatory(
        container,
        build_event(
            event_type,
            "administration",
            "verify",
            actor=actor_for_principal(principal),
            target_type=target_type,
            target_id=target_id,
            outcome=outcome,
            severity=severity,
            metadata=metadata,
            source=request_source(http_request),
            delegation=delegation_from_request(http_request),
        ),
    )


def verification_failure_occurrence(
    error: InferenceError,
    *,
    operation: str,
    integration_id: str,
    connection_id: str | None = None,
    details: dict[str, Any] | None = None,
) -> None:
    """Attach the redacted verification failure occurrence to a provider error."""
    occurrence = build_error_occurrence(
        error,
        code="integration.verification-failed",
        operation=operation,
        source_boundary="integration.catalog",
        provider_id=integration_id,
        integration_id=integration_id,
        connection_id=connection_id,
        details=details,
    )
    attach_occurrence(error, occurrence)


__all__ = [
    "audit_mandatory",
    "audit_mutation_with_rollback",
    "audit_verification",
    "restore_verification",
    "verification_failure_occurrence",
]
