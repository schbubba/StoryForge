"""Runtime helpers that build and persist structured diagnostic occurrences."""

from __future__ import annotations

import re
from collections.abc import Mapping
from pathlib import Path
from typing import Any

from ..contracts.diagnostics import (
    DIAGNOSTIC_CODES,
    DiagnosticCategory,
    DiagnosticSeverity,
    DiagnosticSourceBoundary,
    ErrorOccurrence,
    create_event,
)
from ..contracts.exceptions import (
    ConfigurationError,
    InferenceError,
    ProviderAuthenticationError,
    ProviderExecutionError,
    ProviderNotFoundError,
    ProviderProtocolError,
    ProviderTimeoutError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)

_SECRET_PATH_PLACEHOLDER = "<home>"
_UNSAFE_PATH_RE = re.compile(
    r'(?<![A-Za-z0-9:/])(?:[A-Za-z]:[\\/]|/)(?:[^\s"\'<>]*)'
)


def _scrub_unsafe_paths(message: str) -> str:
    """Replace absolute filesystem-looking paths with a stable placeholder."""
    return _UNSAFE_PATH_RE.sub("<path>", message)

_PROVIDER_ERROR_CODES: tuple[tuple[type[BaseException], str], ...] = (
    (ProviderAuthenticationError, "provider.authentication-failed"),
    (ProviderTimeoutError, "inference.provider-timeout"),
    (ResourceExhaustedError, "provider.resource-exhausted"),
    (ProviderUnavailableError, "provider.unavailable"),
    (ProviderProtocolError, "provider.protocol-error"),
    (ProviderExecutionError, "provider.execution-failed"),
    (ProviderNotFoundError, "provider.execution-failed"),
)


def default_paths() -> dict[str, str]:
    """Stable path map for redacting the current user's home directory."""
    try:
        home = str(Path.home())
    except RuntimeError:  # pragma: no cover - no home in a minimal container
        return {}
    return {_SECRET_PATH_PLACEHOLDER: home} if len(home) > 1 else {}


def category_for_code(code: str) -> DiagnosticCategory:
    return DIAGNOSTIC_CODES.get(code, DiagnosticCategory.RUNTIME)


def provider_error_code(error: BaseException) -> str:
    """Map an inference/provider exception to a stable registry code."""
    for error_type, code in _PROVIDER_ERROR_CODES:
        if isinstance(error, error_type):
            return code
    if isinstance(error, ConfigurationError):
        return "configuration.invalid"
    if type(error).__name__ in {
        "ConnectionSecretError",
        "ConnectionSecretMismatchError",
        "ConnectionCredentialMismatchError",
        "SecretVaultError",
    }:
        return "workflow.connection-authorization-failed"
    if isinstance(error, InferenceError):
        return "provider.execution-failed"
    return "runtime.unhandled-exception"


def boundary_for_code(
    code: str, default: DiagnosticSourceBoundary
) -> DiagnosticSourceBoundary:
    if code.startswith("workflow."):
        return DiagnosticSourceBoundary.WORKFLOW_RUNTIME
    if code.startswith("provider.") or code.startswith("inference."):
        return default
    if code.startswith("integration."):
        return DiagnosticSourceBoundary.INTEGRATION_CATALOG
    if code.startswith("configuration."):
        return DiagnosticSourceBoundary.INFERENCE_SERVICE
    return default


def build_occurrence(
    *,
    severity: DiagnosticSeverity | str,
    code: str,
    operation: str,
    message: str,
    source_boundary: DiagnosticSourceBoundary | str,
    category: DiagnosticCategory | str | None = None,
    trace_id: str | None = None,
    request_id: str | None = None,
    parent_occurrence_id: str | None = None,
    run_id: str | None = None,
    step_id: str | None = None,
    attempt: int | None = None,
    project_id: str | None = None,
    workflow_id: str | None = None,
    workflow_version: str | None = None,
    provider_id: str | None = None,
    model_id: str | None = None,
    integration_id: str | None = None,
    connection_id: str | None = None,
    retryable: bool | None = None,
    details: Mapping[str, Any] | None = None,
    error_family: str | None = None,
    http_status: int | None = None,
    exception_type: str | None = None,
    exception_stack: str | None = None,
    timestamp: Any = None,
    occurrence_id: str | None = None,
) -> ErrorOccurrence:
    resolved_category = category or category_for_code(code)
    safe_message = _scrub_unsafe_paths(message)
    event = create_event(
        severity=severity,
        category=resolved_category,
        source_boundary=source_boundary,
        operation=operation,
        message=safe_message,
        code=code,
        occurrence_id=occurrence_id,
        error_family=error_family,
        http_status=http_status,
        trace_id=trace_id,
        request_id=request_id,
        parent_occurrence_id=parent_occurrence_id,
        run_id=run_id,
        step_id=step_id,
        attempt=attempt,
        project_id=project_id,
        workflow_id=workflow_id,
        workflow_version=workflow_version,
        provider_id=provider_id,
        model_id=model_id,
        integration_id=integration_id,
        connection_id=connection_id,
        retryable=retryable,
        details=dict(details) if details is not None else None,
        exception_type=exception_type,
        exception_stack=exception_stack,
        timestamp=timestamp,
        paths=default_paths(),
    )
    return event.to_occurrence(http_status=http_status, paths=default_paths())


def build_error_occurrence(
    error: BaseException,
    *,
    operation: str,
    source_boundary: DiagnosticSourceBoundary | str,
    severity: DiagnosticSeverity | str = "error",
    code: str | None = None,
    trace_id: str | None = None,
    request_id: str | None = None,
    parent_occurrence_id: str | None = None,
    run_id: str | None = None,
    step_id: str | None = None,
    attempt: int | None = None,
    project_id: str | None = None,
    workflow_id: str | None = None,
    workflow_version: str | None = None,
    provider_id: str | None = None,
    model_id: str | None = None,
    integration_id: str | None = None,
    connection_id: str | None = None,
    details: Mapping[str, Any] | None = None,
    http_status: int | None = None,
) -> ErrorOccurrence:
    """Project an exception into one redacted occurrence."""
    resolved_code = code or provider_error_code(error)
    message = (
        getattr(error, "message", None)
        if isinstance(error, InferenceError)
        else None
    ) or str(error)
    merged_details: dict[str, Any] = {}
    if isinstance(error, InferenceError):
        raw_details = error.details
        retry_after = raw_details.get("retry_after")
        if isinstance(retry_after, (int, float)) and not isinstance(retry_after, bool):
            merged_details["retry_after_seconds"] = retry_after
        for key in ("http_status", "status_code", "upstream_status", "error_family", "setting"):
            if key in raw_details:
                merged_details[key] = raw_details[key]
        error_family = type(error).__name__
    else:
        error_family = type(error).__name__
    if details:
        merged_details.update(details)
    resolved_provider = provider_id or getattr(error, "provider_id", None)
    resolved_model = model_id or getattr(error, "model_id", None)
    retryable = getattr(error, "retryable", None)
    resolved_http = http_status
    if resolved_http is None:
        resolved_http = getattr(error, "http_status", None)
    if resolved_http is None and isinstance(error, InferenceError):
        resolved_http = error.http_status
    resolved_severity = DiagnosticSeverity(severity)
    return build_occurrence(
        severity=resolved_severity,
        code=resolved_code,
        operation=operation,
        message=message,
        source_boundary=source_boundary,
        trace_id=trace_id,
        request_id=request_id,
        parent_occurrence_id=parent_occurrence_id,
        run_id=run_id,
        step_id=step_id,
        attempt=attempt,
        project_id=project_id,
        workflow_id=workflow_id,
        workflow_version=workflow_version,
        provider_id=resolved_provider,
        model_id=resolved_model,
        integration_id=integration_id,
        connection_id=connection_id,
        retryable=retryable if isinstance(retryable, bool) else None,
        details=merged_details or None,
        error_family=error_family,
        http_status=resolved_http,
        exception_type=(
            type(error).__name__
            if resolved_severity is not DiagnosticSeverity.WARNING
            else None
        ),
    )


def occurrence_log_extra(occurrence: ErrorOccurrence) -> dict[str, Any]:
    """Structured fields attached to the owning boundary log line."""
    return {
        "diagnostic_code": occurrence.code,
        "category": occurrence.category.value,
        "source_boundary": occurrence.source_boundary.value,
        "occurrence_id": occurrence.occurrence_id,
        "trace_id": occurrence.trace_id,
        "run_id": occurrence.run_id,
        "step_id": occurrence.step_id,
        "attempt": occurrence.attempt,
        "provider_id": occurrence.provider_id,
        "model_id": occurrence.model_id,
        "integration_id": occurrence.integration_id,
        "connection_id": occurrence.connection_id,
        "retryable": occurrence.retryable,
        "fingerprint": occurrence.fingerprint,
    }


def attach_occurrence(error: BaseException, occurrence: ErrorOccurrence) -> None:
    """Attach the owning occurrence so the HTTP handler does not create a second."""
    error._diagnostic_occurrence = occurrence  # type: ignore[attr-defined]


def attached_occurrence(error: BaseException) -> ErrorOccurrence | None:
    occurrence = getattr(error, "_diagnostic_occurrence", None)
    return occurrence if isinstance(occurrence, ErrorOccurrence) else None


def safe_occurrence_payload(occurrence: ErrorOccurrence) -> dict[str, Any]:
    """Canonical API projection, omitting absent optional fields."""
    return occurrence.model_dump(mode="json", exclude_none=True)


__all__ = [
    "attach_occurrence",
    "attached_occurrence",
    "boundary_for_code",
    "build_error_occurrence",
    "build_occurrence",
    "category_for_code",
    "default_paths",
    "occurrence_log_extra",
    "provider_error_code",
    "safe_occurrence_payload",
]
