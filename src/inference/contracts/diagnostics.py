"""Shared diagnostic envelope, fingerprints and redaction.

This module is the Python half of the ``storyforge.diagnostic/v1`` contract
documented in ``docs/design/diagnostics.md``. C# mirrors it in
``StoryForge.Core.Diagnostics`` and both test suites consume the fixtures under
``schemas/fixtures/diagnostics``.
"""

from __future__ import annotations

import hashlib
import json
import re
import unicodedata
import uuid
from collections.abc import Mapping
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from enum import Enum
from typing import Any, Literal

from pydantic import Field, field_validator, model_validator

from .models import InferenceBaseModel

DIAGNOSTIC_SCHEMA = "storyforge.diagnostic/v1"
FINGERPRINT_VERSION = "v1"
MAX_CODE_CHARS = 128
MAX_MESSAGE_CHARS = 1000
MAX_IDENTIFIER_CHARS = 128
MAX_DETAIL_STRING_CHARS = 256
MAX_DETAIL_KEYS = 16
MAX_DETAILS_JSON_BYTES = 4096
MAX_EXCEPTION_STACK_CHARS = 16000

IDENTIFIER_PATTERN = r"^[A-Za-z0-9._:-]{1,128}$"
OCCURRENCE_ID_PATTERN = r"^occ_[a-z][a-z0-9]*_[A-Za-z0-9._-]{4,110}$"
CODE_PATTERN = r"^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$"
FINGERPRINT_PATTERN = r"^v1:[0-9a-f]{32}$"


class DiagnosticSeverity(str, Enum):
    ERROR = "error"
    WARNING = "warning"
    DEBUG = "debug"


class DiagnosticCategory(str, Enum):
    WORKFLOW = "workflow"
    VALIDATION = "validation"
    INFERENCE = "inference"
    PROVIDER = "provider"
    INTEGRATION = "integration"
    CONFIGURATION = "configuration"
    SECURITY = "security"
    STORAGE = "storage"
    HOST = "host"
    RUNTIME = "runtime"


class DiagnosticSourceBoundary(str, Enum):
    HOST_API = "host.api"
    HOST_CLI = "host.cli"
    HOST_CONDUCTOR = "host.conductor"
    HOST_PERSISTENCE = "host.persistence"
    WORKFLOW_RUNTIME = "workflow.runtime"
    INFERENCE_SERVICE = "inference.service"
    PROVIDER_ADAPTER = "provider.adapter"
    INTEGRATION_CATALOG = "integration.catalog"


#: Initial stable codes. Unknown codes are accepted as strings; contract tests
#: flag registry drift when fixtures or code introduce a missing entry.
DIAGNOSTIC_CODES: dict[str, DiagnosticCategory] = {
    "configuration.credential-both-sources": DiagnosticCategory.CONFIGURATION,
    "configuration.credential-deprecated": DiagnosticCategory.CONFIGURATION,
    "configuration.database-disabled": DiagnosticCategory.CONFIGURATION,
    "configuration.invalid": DiagnosticCategory.CONFIGURATION,
    "configuration.migration-warning": DiagnosticCategory.CONFIGURATION,
    "host.background-failure": DiagnosticCategory.HOST,
    "host.lease-renewal-failed": DiagnosticCategory.HOST,
    "host.resume-loop-failed": DiagnosticCategory.HOST,
    "host.runtime-invalid-response": DiagnosticCategory.INFERENCE,
    "host.runtime-timeout": DiagnosticCategory.INFERENCE,
    "host.runtime-unreachable": DiagnosticCategory.INFERENCE,
    "host.unhandled-exception": DiagnosticCategory.HOST,
    "inference.provider-timeout": DiagnosticCategory.INFERENCE,
    "integration.catalog-load-failed": DiagnosticCategory.INTEGRATION,
    "integration.override-contains-shipped": DiagnosticCategory.INTEGRATION,
    "integration.override-missing": DiagnosticCategory.INTEGRATION,
    "integration.override-path-invalid": DiagnosticCategory.INTEGRATION,
    "integration.verification-failed": DiagnosticCategory.INTEGRATION,
    "provider.authentication-failed": DiagnosticCategory.PROVIDER,
    "provider.execution-failed": DiagnosticCategory.PROVIDER,
    "provider.health-degraded": DiagnosticCategory.PROVIDER,
    "provider.protocol-error": DiagnosticCategory.PROVIDER,
    "provider.rate-limited": DiagnosticCategory.PROVIDER,
    "provider.resource-exhausted": DiagnosticCategory.PROVIDER,
    "provider.timeout": DiagnosticCategory.PROVIDER,
    "provider.unavailable": DiagnosticCategory.PROVIDER,
    "runtime.invalid-request": DiagnosticCategory.RUNTIME,
    "runtime.log-write-failed": DiagnosticCategory.RUNTIME,
    "runtime.retention-cleanup-failed": DiagnosticCategory.RUNTIME,
    "runtime.unhandled-exception": DiagnosticCategory.RUNTIME,
    "storage.write-failed": DiagnosticCategory.STORAGE,
    "validation.input-invalid": DiagnosticCategory.VALIDATION,
    "workflow.connection-authorization-failed": DiagnosticCategory.WORKFLOW,
    "workflow.connection-authorization-mismatch": DiagnosticCategory.WORKFLOW,
    "workflow.connection-authorizer-missing": DiagnosticCategory.WORKFLOW,
    "workflow.connection-binding-missing": DiagnosticCategory.WORKFLOW,
    "workflow.evaluation-failed": DiagnosticCategory.WORKFLOW,
    "workflow.provider-retry": DiagnosticCategory.WORKFLOW,
    "workflow.step-failed": DiagnosticCategory.WORKFLOW,
    "workflow.step-timeout": DiagnosticCategory.WORKFLOW,
}

#: Safe scalar detail keys. Unknown keys and nested values are dropped by the
#: redacting factory and rejected by the raw contract models.
SAFE_DETAIL_KEYS = frozenset(
    {
        "attempt",
        "count",
        "error_family",
        "http_status",
        "limit",
        "limit_name",
        "retry_after_seconds",
        "setting",
        "status_code",
        "upstream_status",
    }
)

_SECRET_FIELD_NAMES = frozenset(
    {
        "access_token",
        "apikey",
        "api_key",
        "authorization",
        "bearer",
        "client_secret",
        "credential",
        "credentials",
        "key",
        "password",
        "passwd",
        "provider_key",
        "refresh_token",
        "secret",
        "token",
    }
)
_SECRET_FIELD_SUFFIXES = (
    "_credential",
    "_credentials",
    "_key",
    "_password",
    "_secret",
    "_token",
)

_SETUP_TOKEN_RE = re.compile(r"setup[\s_-]*token\s*[:=]\s*\S+", re.IGNORECASE)
_PROVIDER_KEY_RE = re.compile(
    r"(?<![A-Za-z0-9])(?:sk-[A-Za-z0-9_-]{8,}|AIza[A-Za-z0-9_-]{20,}|"
    r"gsk_[A-Za-z0-9]{20,}|xai-[A-Za-z0-9]{20,})"
)
_HOST_TOKEN_RE = re.compile(r"sf_[A-Za-z0-9_-]{8,}")
_SECRET_JSON_FIELD_RE = re.compile(
    r'"\s*(?P<name>api_key|apiKey|token|access_token|accessToken|password|'
    r"secret|setup_token|setupToken|authorization|cookie|refresh_token|"
    r'client_secret|x-api-key)\s*"\s*:\s*"[^"]*"',
    re.IGNORECASE,
)
_AUTH_HEADER_RE = re.compile(
    r"(?P<prefix>\bauthorization\s*[:=]\s*)"
    r"(?:(?P<scheme>[A-Za-z]+)\s+)?"
    r"[^\r\n,;\"'}\s]+",
    re.IGNORECASE,
)
_BEARER_RE = re.compile(r"\bBearer\s+[A-Za-z0-9._~+/=\-]+", re.IGNORECASE)
_SECRET_ASSIGNMENT_RE = re.compile(
    r"(?P<prefix>\b(?:api[_-]?key|access[_-]?token|refresh[_-]?token|"
    r"client[_-]?secret|password|passwd|secret|token)\s*[:=]\s*)"
    r"[^\s,;\"'&]+",
    re.IGNORECASE,
)
_SENSITIVE_QUERY_RE = re.compile(
    r"(?P<prefix>[?&](?:code|token|access_token|accessToken|api_key|apiKey|"
    r"secret|password|setup_token|setupToken)=)[^&\s\"']+",
    re.IGNORECASE,
)
_COOKIE_HEADER_RE = re.compile(r"\bCookie\s*[:=]\s*[^\r\n]+", re.IGNORECASE)
_COOKIE_PAIR_RE = re.compile(
    r"(?<![A-Za-z0-9_])(?P<name>sf_session|sf_csrf)=[^;\s\"']+",
    re.IGNORECASE,
)
_HOME_PATH_RE = re.compile(
    r"(?:[A-Za-z]:[\\/]Users[\\/][^\\/\s\"']+|/(?:Users|home)/[^/\s\"']+)",
    re.IGNORECASE,
)


def _truncate(value: str, max_chars: int) -> str:
    if len(value) <= max_chars:
        return value
    if max_chars <= 3:
        return value[:max_chars]
    return value[: max_chars - 3] + "..."


def _normalise_path_roots(
    paths: Mapping[str, str] | None,
) -> list[tuple[str, str]]:
    if not paths:
        return []
    roots: list[tuple[str, str]] = []
    for placeholder, path in paths.items():
        cleaned = (path or "").rstrip("/\\")
        if len(cleaned) < 2:
            continue
        roots.append((placeholder, cleaned))
    roots.sort(key=lambda item: len(item[1]), reverse=True)
    return roots


def scrub_paths(text: str, *, paths: Mapping[str, str] | None = None) -> str:
    """Replace configured roots and common home paths with stable placeholders."""
    for placeholder, root in _normalise_path_roots(paths):
        text = re.sub(
            re.escape(root),
            lambda _match, value=placeholder: value,
            text,
            flags=re.IGNORECASE,
        )
    return _HOME_PATH_RE.sub("<home>", text)


def is_secret_field(name: str) -> bool:
    """True when a field name holds a credential rather than a metric."""
    normalised = re.sub(r"(?<=[a-z0-9])(?=[A-Z])", "_", name.strip())
    normalised = normalised.lower().replace("-", "_").replace(".", "_")
    return normalised in _SECRET_FIELD_NAMES or normalised.endswith(
        _SECRET_FIELD_SUFFIXES
    )


def redact(value: str, *, paths: Mapping[str, str] | None = None) -> str:
    """Remove credential-looking fragments and unsafe paths from text."""
    redacted = _SETUP_TOKEN_RE.sub("setup token: ***", value)
    redacted = _PROVIDER_KEY_RE.sub("***", redacted)
    redacted = _HOST_TOKEN_RE.sub("sf_***", redacted)
    redacted = _SECRET_JSON_FIELD_RE.sub(
        lambda match: f'"{match.group("name")}": "***"', redacted
    )
    redacted = _AUTH_HEADER_RE.sub(_replace_auth_header, redacted)
    redacted = _BEARER_RE.sub("Bearer ***", redacted)
    redacted = _SECRET_ASSIGNMENT_RE.sub(lambda match: match.group("prefix") + "***", redacted)
    redacted = _SENSITIVE_QUERY_RE.sub(lambda match: match.group("prefix") + "***", redacted)
    redacted = _COOKIE_HEADER_RE.sub("Cookie: ***", redacted)
    redacted = _COOKIE_PAIR_RE.sub(lambda match: match.group("name") + "=***", redacted)
    return scrub_paths(redacted, paths=paths)


def _replace_auth_header(match: re.Match[str]) -> str:
    prefix = match.group("prefix")
    scheme = match.group("scheme")
    if scheme and scheme.lower() == "bearer":
        return f"{prefix}Bearer ***"
    return f"{prefix}***"


def redact_data(value: Any, *, paths: Mapping[str, str] | None = None) -> Any:
    """Redact a nested JSON-like value, including secret-named fields."""
    if isinstance(value, str):
        return redact(value, paths=paths)
    if isinstance(value, Mapping):
        result: dict[str, Any] = {}
        for name, item in value.items():
            key = str(name)
            if is_secret_field(key):
                result[key] = "***"
            else:
                result[key] = redact_data(item, paths=paths)
        return result
    if isinstance(value, (list, tuple)):
        return [redact_data(item, paths=paths) for item in value]
    return value


def sanitize_details(
    details: Mapping[str, Any] | None,
    *,
    paths: Mapping[str, str] | None = None,
) -> dict[str, Any] | None:
    """Keep allowlisted scalar details, redacted and bounded."""
    if details is None:
        return None
    cleaned: dict[str, Any] = {}
    for key, value in details.items():
        if key not in SAFE_DETAIL_KEYS:
            continue
        if isinstance(value, str):
            cleaned[key] = _truncate(
                redact(value, paths=paths), MAX_DETAIL_STRING_CHARS
            )
        elif isinstance(value, (bool, int, float)) or value is None:
            cleaned[key] = value
    while len(cleaned) > MAX_DETAIL_KEYS:
        cleaned.pop(next(reversed(cleaned)))
    while cleaned and _compact_json_bytes(cleaned) > MAX_DETAILS_JSON_BYTES:
        cleaned.pop(next(reversed(cleaned)))
    return cleaned


def _compact_json_bytes(value: Any) -> int:
    return len(
        json.dumps(value, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    )


def _validate_details(details: dict[str, Any] | None) -> dict[str, Any] | None:
    if details is None:
        return None
    if len(details) > MAX_DETAIL_KEYS:
        raise ValueError(f"details must contain at most {MAX_DETAIL_KEYS} keys")
    for key, value in details.items():
        if key not in SAFE_DETAIL_KEYS:
            raise ValueError(f"details key '{key}' is not allowlisted")
        if isinstance(value, str):
            if len(value) > MAX_DETAIL_STRING_CHARS:
                raise ValueError(
                    f"details['{key}'] must be at most {MAX_DETAIL_STRING_CHARS} characters"
                )
        elif isinstance(value, bool) or value is None:
            continue
        elif not isinstance(value, (int, float)):
            raise ValueError(f"details['{key}'] must be a scalar value")
    return details


def _validate_utc_timestamp(value: datetime) -> datetime:
    if value.tzinfo is None or value.utcoffset() != timedelta(0):
        raise ValueError("timestamp must be UTC")
    return value


class DiagnosticExceptionInfo(InferenceBaseModel):
    """Exception identity for logs; durable occurrences keep only the type."""

    type: str = Field(min_length=1, max_length=128)
    stack: str | None = Field(default=None, max_length=MAX_EXCEPTION_STACK_CHARS)


class DiagnosticEvent(InferenceBaseModel):
    """One structured diagnostic event for a log or an occurrence projection."""

    schema_: Literal["storyforge.diagnostic/v1"] = Field(alias="schema")
    occurrence_id: str | None = Field(default=None, pattern=OCCURRENCE_ID_PATTERN)
    timestamp: datetime
    severity: DiagnosticSeverity
    code: str | None = Field(default=None, pattern=CODE_PATTERN, max_length=MAX_CODE_CHARS)
    category: DiagnosticCategory
    source_boundary: DiagnosticSourceBoundary
    operation: str = Field(pattern=CODE_PATTERN, max_length=MAX_CODE_CHARS)
    message: str = Field(min_length=1, max_length=MAX_MESSAGE_CHARS)
    trace_id: str | None = Field(default=None, pattern=IDENTIFIER_PATTERN)
    request_id: str | None = Field(default=None, pattern=IDENTIFIER_PATTERN)
    parent_occurrence_id: str | None = Field(default=None, pattern=OCCURRENCE_ID_PATTERN)
    run_id: str | None = Field(default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS)
    step_id: str | None = Field(default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS)
    attempt: int | None = Field(default=None, ge=0)
    project_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    workflow_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    workflow_version: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    provider_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    model_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    integration_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    connection_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    retryable: bool | None = None
    fingerprint: str | None = Field(default=None, pattern=FINGERPRINT_PATTERN)
    fingerprint_version: Literal["v1"] | None = None
    details: dict[str, Any] | None = None
    exception: DiagnosticExceptionInfo | None = None

    model_config = {
        "populate_by_name": True,
        "extra": "forbid",
        "serialize_by_alias": True,
    }

    @field_validator("timestamp")
    @classmethod
    def _utc_timestamp(cls, value: datetime) -> datetime:
        return _validate_utc_timestamp(value)

    @field_validator("details")
    @classmethod
    def _details(cls, value: dict[str, Any] | None) -> dict[str, Any] | None:
        return _validate_details(value)

    @model_validator(mode="after")
    def _durable_fields(self) -> DiagnosticEvent:
        if self.severity in (
            DiagnosticSeverity.WARNING,
            DiagnosticSeverity.ERROR,
        ):
            if not self.occurrence_id:
                raise ValueError("warning/error events require occurrence_id")
            if not self.code:
                raise ValueError("warning/error events require code")
            if not self.fingerprint or not self.fingerprint_version:
                raise ValueError("warning/error events require fingerprint and version")
        if self.severity is DiagnosticSeverity.WARNING and self.exception is not None:
            raise ValueError("exception details are only valid for error or debug events")
        return self

    def to_occurrence(
        self,
        *,
        error_family: str | None = None,
        http_status: int | None = None,
        paths: Mapping[str, str] | None = None,
    ) -> ErrorOccurrence:
        """Project a warning/error event into its durable occurrence record."""
        if self.severity is DiagnosticSeverity.DEBUG:
            raise ValueError("debug events cannot become durable occurrences")
        if not self.code:
            raise ValueError("warning/error events require code")
        family = (
            error_family
            or (self.exception.type if self.exception is not None else None)
            or _detail_error_family(self.details)
        )
        status = http_status if http_status is not None else _detail_http_status(self.details)
        occurrence_id = self.occurrence_id or new_occurrence_id(
            source_boundary=self.source_boundary
        )
        fingerprint = self.fingerprint or compute_fingerprint(
            FingerprintInputs(
                category=self.category.value,
                code=self.code,
                error_family=family or "",
                http_status=status,
                integration_id=self.integration_id or "",
                operation=self.operation,
                provider_id=self.provider_id or "",
                source_boundary=self.source_boundary.value,
            )
        )
        return ErrorOccurrence(
            schema=DIAGNOSTIC_SCHEMA,
            occurrence_id=occurrence_id,
            timestamp=self.timestamp,
            severity=self.severity,
            code=self.code,
            category=self.category,
            source_boundary=self.source_boundary,
            operation=self.operation,
            message=_truncate(
                redact(self.message, paths=paths), MAX_MESSAGE_CHARS
            ),
            trace_id=self.trace_id,
            request_id=self.request_id,
            parent_occurrence_id=self.parent_occurrence_id,
            run_id=self.run_id,
            step_id=self.step_id,
            attempt=self.attempt,
            project_id=self.project_id,
            workflow_id=self.workflow_id,
            workflow_version=self.workflow_version,
            provider_id=self.provider_id,
            model_id=(
                scrub_paths(self.model_id, paths=paths)
                if self.model_id is not None
                else None
            ),
            integration_id=self.integration_id,
            connection_id=self.connection_id,
            retryable=self.retryable,
            fingerprint=fingerprint,
            fingerprint_version=FINGERPRINT_VERSION,
            details=sanitize_details(self.details, paths=paths),
            exception_type=self.exception.type if self.exception is not None else None,
        )


class ErrorOccurrence(InferenceBaseModel):
    """Durable warning or error occurrence. Debug is not representable."""

    schema_: Literal["storyforge.diagnostic/v1"] = Field(alias="schema")
    occurrence_id: str = Field(pattern=OCCURRENCE_ID_PATTERN)
    timestamp: datetime
    severity: DiagnosticSeverity
    code: str = Field(pattern=CODE_PATTERN, max_length=MAX_CODE_CHARS)
    category: DiagnosticCategory
    source_boundary: DiagnosticSourceBoundary
    operation: str = Field(pattern=CODE_PATTERN, max_length=MAX_CODE_CHARS)
    message: str = Field(min_length=1, max_length=MAX_MESSAGE_CHARS)
    trace_id: str | None = Field(default=None, pattern=IDENTIFIER_PATTERN)
    request_id: str | None = Field(default=None, pattern=IDENTIFIER_PATTERN)
    parent_occurrence_id: str | None = Field(default=None, pattern=OCCURRENCE_ID_PATTERN)
    run_id: str | None = Field(default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS)
    step_id: str | None = Field(default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS)
    attempt: int | None = Field(default=None, ge=0)
    project_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    workflow_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    workflow_version: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    provider_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    model_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    integration_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    connection_id: str | None = Field(
        default=None, min_length=1, max_length=MAX_IDENTIFIER_CHARS
    )
    retryable: bool | None = None
    fingerprint: str = Field(pattern=FINGERPRINT_PATTERN)
    fingerprint_version: Literal["v1"]
    details: dict[str, Any] | None = None
    exception_type: str | None = Field(default=None, min_length=1, max_length=128)

    model_config = {
        "populate_by_name": True,
        "extra": "forbid",
        "serialize_by_alias": True,
    }

    @field_validator("timestamp")
    @classmethod
    def _utc_timestamp(cls, value: datetime) -> datetime:
        return _validate_utc_timestamp(value)

    @field_validator("details")
    @classmethod
    def _details(cls, value: dict[str, Any] | None) -> dict[str, Any] | None:
        return _validate_details(value)

    @field_validator("severity")
    @classmethod
    def _not_debug(cls, value: DiagnosticSeverity) -> DiagnosticSeverity:
        if value is DiagnosticSeverity.DEBUG:
            raise ValueError("debug events cannot become durable occurrences")
        return value


def new_occurrence_id(
    prefix: str = "host",
    *,
    source_boundary: DiagnosticSourceBoundary | str | None = None,
) -> str:
    """Generate a unique occurrence id with a boundary-derived prefix."""
    if source_boundary is not None:
        boundary = DiagnosticSourceBoundary(source_boundary)
        prefix = "host" if boundary.value.startswith("host.") else "rt"
    if not re.fullmatch(r"[a-z][a-z0-9]*", prefix):
        raise ValueError("occurrence id prefix must be lowercase ASCII letters/digits")
    return f"occ_{prefix}_{uuid.uuid4().hex}"


def create_event(
    *,
    severity: DiagnosticSeverity | str,
    category: DiagnosticCategory | str,
    source_boundary: DiagnosticSourceBoundary | str,
    operation: str,
    message: str,
    code: str | None = None,
    occurrence_id: str | None = None,
    error_family: str | None = None,
    http_status: int | None = None,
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
    exception_type: str | None = None,
    exception_stack: str | None = None,
    timestamp: datetime | None = None,
    paths: Mapping[str, str] | None = None,
) -> DiagnosticEvent:
    """Build a redacted event and compute its fingerprint/occurrence id."""
    resolved_severity = DiagnosticSeverity(severity)
    resolved_category = DiagnosticCategory(category)
    resolved_boundary = DiagnosticSourceBoundary(source_boundary)
    if resolved_severity is DiagnosticSeverity.DEBUG:
        if occurrence_id is not None and not occurrence_id:
            raise ValueError("occurrence_id must not be blank")
    elif not code:
        raise ValueError("warning/error events require code")
    if occurrence_id is None and resolved_severity is not DiagnosticSeverity.DEBUG:
        occurrence_id = new_occurrence_id(source_boundary=resolved_boundary)
    cleaned_details = sanitize_details(details, paths=paths)
    cleaned_exception = None
    if exception_type is not None:
        cleaned_exception = DiagnosticExceptionInfo(
            type=exception_type[:128],
            stack=(
                _truncate(redact(exception_stack, paths=paths), MAX_EXCEPTION_STACK_CHARS)
                if exception_stack is not None
                else None
            ),
        )
    fingerprint = None
    fingerprint_version = None
    if resolved_severity is not DiagnosticSeverity.DEBUG:
        family = error_family or exception_type or _detail_error_family(cleaned_details) or ""
        status = http_status if http_status is not None else _detail_http_status(
            cleaned_details
        )
        fingerprint = compute_fingerprint(
            FingerprintInputs(
                category=resolved_category.value,
                code=code or "",
                error_family=family,
                http_status=status,
                integration_id=integration_id or "",
                operation=operation,
                provider_id=provider_id or "",
                source_boundary=resolved_boundary.value,
            )
        )
        fingerprint_version = FINGERPRINT_VERSION
    return DiagnosticEvent(
        schema=DIAGNOSTIC_SCHEMA,
        occurrence_id=occurrence_id,
        timestamp=timestamp or datetime.now(UTC),
        severity=resolved_severity,
        code=code,
        category=resolved_category,
        source_boundary=resolved_boundary,
        operation=operation,
        message=_truncate(redact(message, paths=paths), MAX_MESSAGE_CHARS),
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
        model_id=(
            _truncate(scrub_paths(model_id, paths=paths), MAX_IDENTIFIER_CHARS)
            if model_id is not None
            else None
        ),
        integration_id=integration_id,
        connection_id=connection_id,
        retryable=retryable,
        fingerprint=fingerprint,
        fingerprint_version=fingerprint_version,
        details=cleaned_details,
        exception=cleaned_exception,
    )


def occurrence_to_event(occurrence: ErrorOccurrence) -> DiagnosticEvent:
    """Project a stored occurrence back to the log/wire event envelope."""
    return DiagnosticEvent(
        schema=DIAGNOSTIC_SCHEMA,
        occurrence_id=occurrence.occurrence_id,
        timestamp=occurrence.timestamp,
        severity=occurrence.severity,
        code=occurrence.code,
        category=occurrence.category,
        source_boundary=occurrence.source_boundary,
        operation=occurrence.operation,
        message=occurrence.message,
        trace_id=occurrence.trace_id,
        request_id=occurrence.request_id,
        parent_occurrence_id=occurrence.parent_occurrence_id,
        run_id=occurrence.run_id,
        step_id=occurrence.step_id,
        attempt=occurrence.attempt,
        project_id=occurrence.project_id,
        workflow_id=occurrence.workflow_id,
        workflow_version=occurrence.workflow_version,
        provider_id=occurrence.provider_id,
        model_id=occurrence.model_id,
        integration_id=occurrence.integration_id,
        connection_id=occurrence.connection_id,
        retryable=occurrence.retryable,
        fingerprint=occurrence.fingerprint,
        fingerprint_version=occurrence.fingerprint_version,
        details=occurrence.details,
        exception=(
            DiagnosticExceptionInfo(type=occurrence.exception_type)
            if occurrence.exception_type is not None
            else None
        ),
    )


def _detail_error_family(details: Mapping[str, Any] | None) -> str | None:
    if not details:
        return None
    value = details.get("error_family")
    return value if isinstance(value, str) and value else None


def _detail_http_status(details: Mapping[str, Any] | None) -> int | None:
    if not details:
        return None
    for key in ("http_status", "status_code", "upstream_status"):
        value = details.get(key)
        if isinstance(value, int) and not isinstance(value, bool):
            return value
    return None


@dataclass(frozen=True, slots=True)
class FingerprintInputs:
    """The eight exact v1 fingerprint input fields."""

    category: str = ""
    code: str = ""
    error_family: str = ""
    http_status: int | None = None
    integration_id: str = ""
    operation: str = ""
    provider_id: str = ""
    source_boundary: str = ""


def _normalise_fingerprint_string(value: str | None) -> str:
    text = unicodedata.normalize("NFC", (value or "").strip())
    result: list[str] = []
    for char in text:
        if ord(char) > 127:
            result.append("?")
        elif "A" <= char <= "Z":
            result.append(char.lower())
        else:
            result.append(char)
    return "".join(result)


def _json_string_bytes(value: str) -> str:
    out = ['"']
    for char in value:
        code = ord(char)
        if char == '"':
            out.append('\\"')
        elif char == "\\":
            out.append("\\\\")
        elif char == "\b":
            out.append("\\b")
        elif char == "\f":
            out.append("\\f")
        elif char == "\n":
            out.append("\\n")
        elif char == "\r":
            out.append("\\r")
        elif char == "\t":
            out.append("\\t")
        elif code < 0x20:
            out.append(f"\\u{code:04x}")
        else:
            out.append(char)
    out.append('"')
    return "".join(out)


def canonicalize_fingerprint(inputs: FingerprintInputs) -> str:
    """Serialize the exact canonical v1 fingerprint input bytes."""
    if inputs.http_status is not None and (
        isinstance(inputs.http_status, bool) or not isinstance(inputs.http_status, int)
    ):
        raise TypeError("http_status must be an int or None")
    values = {
        "category": _normalise_fingerprint_string(inputs.category),
        "code": _normalise_fingerprint_string(inputs.code),
        "error_family": _normalise_fingerprint_string(inputs.error_family),
        "http_status": (
            "null" if inputs.http_status is None else str(inputs.http_status)
        ),
        "integration_id": _normalise_fingerprint_string(inputs.integration_id),
        "operation": _normalise_fingerprint_string(inputs.operation),
        "provider_id": _normalise_fingerprint_string(inputs.provider_id),
        "source_boundary": _normalise_fingerprint_string(inputs.source_boundary),
    }
    parts: list[str] = []
    for key in sorted(values):
        raw = values[key]
        encoded = raw if key == "http_status" else _json_string_bytes(raw)
        parts.append(f'"{key}":{encoded}')
    return "{" + ",".join(parts) + "}"


def compute_fingerprint(inputs: FingerprintInputs) -> str:
    """Return ``v1:`` plus the first 32 hex characters of SHA-256."""
    canonical = canonicalize_fingerprint(inputs)
    digest = hashlib.sha256(canonical.encode("utf-8")).hexdigest()
    return f"{FINGERPRINT_VERSION}:{digest[:32]}"


__all__ = [
    "DIAGNOSTIC_CODES",
    "DIAGNOSTIC_SCHEMA",
    "DiagnosticCategory",
    "DiagnosticEvent",
    "DiagnosticExceptionInfo",
    "DiagnosticSeverity",
    "DiagnosticSourceBoundary",
    "ErrorOccurrence",
    "FINGERPRINT_VERSION",
    "FingerprintInputs",
    "IDENTIFIER_PATTERN",
    "MAX_CODE_CHARS",
    "MAX_DETAILS_JSON_BYTES",
    "MAX_DETAIL_KEYS",
    "MAX_DETAIL_STRING_CHARS",
    "MAX_EXCEPTION_STACK_CHARS",
    "MAX_IDENTIFIER_CHARS",
    "MAX_MESSAGE_CHARS",
    "OCCURRENCE_ID_PATTERN",
    "SAFE_DETAIL_KEYS",
    "canonicalize_fingerprint",
    "compute_fingerprint",
    "create_event",
    "is_secret_field",
    "new_occurrence_id",
    "occurrence_to_event",
    "redact",
    "redact_data",
    "sanitize_details",
    "scrub_paths",
]
