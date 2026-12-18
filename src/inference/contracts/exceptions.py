"""Error hierarchy.

Every provider failure is normalised into one of these types. The public API
returns a stable ``code``/``message`` pair; internal diagnostics (upstream body,
status code, traceback) are attached for logging and never used to change the
public contract.
"""

from __future__ import annotations

import re
from typing import Any, ClassVar

from .responses import ErrorDetail

#: Details that are stable, client-actionable, and safe to expose. Provider
#: diagnostics (upstream bodies, request paths, model references) are logged
#: instead of being copied into the public error envelope.
_PUBLIC_DETAIL_KEYS = frozenset(
    {
        "candidates",
        "combination",
        "configured_models",
        "context_window",
        "criteria",
        "duration_seconds",
        "environment_variable",
        "engine_id",
        "errors",
        "exclusions",
        "finish_reason_raw",
        "height",
        "json_type",
        "known_providers",
        "max_duration_seconds",
        "max_new_tokens",
        "max_output_tokens",
        "max_pixels",
        "max_tokens",
        "media_type",
        "message_index",
        "missing",
        "modality",
        "package",
        "prompt_tokens",
        "providers",
        "queue_depth",
        "reason",
        "retry_after",
        "registered",
        "searched",
        "searched_providers",
        "setting",
        "supported",
        "supported_response_formats",
        "temperature",
        "top_k",
        "top_p",
        "unsupported",
        "width",
    }
)

_PATH_PATTERN = re.compile(
    r"(?:^|[\s\"'(=:])(?:[A-Za-z]:[\\/]|\\\\[^\\\s]+\\|/(?!/)[^\s\"']*)"
)
_REDACTED = "[redacted]"


def _redact_paths(value: Any) -> Any:
    """Remove path-like values recursively from public details."""
    if isinstance(value, str):
        return _REDACTED if _PATH_PATTERN.search(value) else value
    if isinstance(value, dict):
        return {key: _redact_paths(item) for key, item in value.items()}
    if isinstance(value, (list, tuple, set)):
        return [_redact_paths(item) for item in value]
    return value


def _public_details(details: dict[str, Any]) -> dict[str, Any]:
    return {
        key: _redact_paths(value)
        for key, value in details.items()
        if key in _PUBLIC_DETAIL_KEYS
    }


class InferenceError(Exception):
    """Base class for all expected inference failures."""

    code: ClassVar[str] = "inference_error"
    http_status: ClassVar[int] = 500
    default_retryable: ClassVar[bool] = False
    default_retry_after_seconds: ClassVar[float | None] = None
    public_message: ClassVar[str] = "Inference request failed"

    def __init__(
        self,
        message: str,
        *,
        provider_id: str | None = None,
        model_id: str | None = None,
        details: dict[str, Any] | None = None,
        retryable: bool | None = None,
        retry_after_seconds: float | None = None,
        cause: BaseException | None = None,
    ) -> None:
        super().__init__(message)
        self.message = message
        self.provider_id = provider_id
        self.model_id = model_id
        self.details = details or {}
        self.retryable = self.default_retryable if retryable is None else retryable
        self.retry_after_seconds = (
            self.default_retry_after_seconds
            if retry_after_seconds is None
            else retry_after_seconds
        )
        if cause is not None:
            self.__cause__ = cause

    def __str__(self) -> str:  # pragma: no cover - trivial
        return self.message

    def to_error_detail(self) -> ErrorDetail:
        """Build the public envelope without provider diagnostics.

        ``message`` and ``details`` still contain the full diagnostic text for
        logging; only a stable message and safe details cross the API boundary.
        """
        return ErrorDetail(
            code=self.code,
            message=self.public_message,
            provider_id=_redact_paths(self.provider_id),
            model_id=_redact_paths(self.model_id),
            retryable=self.retryable,
            details=_public_details(self.details),
        )


class ConfigurationError(InferenceError):
    code = "configuration_error"
    http_status = 500
    public_message = "Inference service is misconfigured"


class AuthenticationRequiredError(InferenceError):
    code = "unauthorized"
    http_status = 401
    public_message = "Authentication is required"


class PermissionDeniedError(InferenceError):
    code = "forbidden"
    http_status = 403
    public_message = "The API key does not grant this operation"


class AuditUnavailableError(InferenceError):
    """The configured audit service could not accept a mandatory event."""

    code = "audit_unavailable"
    http_status = 503
    default_retryable = True
    public_message = "The security audit service is unavailable"


class InvalidRequestError(InferenceError):
    code = "invalid_request"
    http_status = 400
    public_message = "The request is invalid"


class ContextLengthExceededError(InvalidRequestError):
    code = "context_length_exceeded"
    http_status = 400
    public_message = "The request exceeds the model context window"


class CapabilityNotSupportedError(InvalidRequestError):
    code = "capability_not_supported"
    http_status = 400
    public_message = "The model does not support a requested capability"


class ProviderNotFoundError(InferenceError):
    code = "provider_not_found"
    http_status = 404
    public_message = "Provider not found"


class ModelNotFoundError(InferenceError):
    code = "model_not_found"
    http_status = 404
    public_message = "Model not found"


class ProviderAlreadyRegisteredError(InferenceError):
    code = "provider_already_registered"
    http_status = 409
    public_message = "Provider is already registered"


class ProviderUnavailableError(InferenceError):
    code = "provider_unavailable"
    http_status = 503
    default_retryable = True
    public_message = "The inference provider is unavailable"


class ProviderAuthenticationError(InferenceError):
    """This service could not authenticate to the provider.

    Server-side misconfiguration, so the caller sees a bad-gateway error rather
    than an auth failure it cannot act on.
    """

    code = "provider_authentication_failed"
    http_status = 502
    public_message = "The inference provider rejected the service credentials"


class ProviderTimeoutError(InferenceError):
    code = "provider_timeout"
    http_status = 504
    default_retryable = True
    public_message = "The inference provider timed out"


class ProviderProtocolError(InferenceError):
    code = "provider_protocol_error"
    http_status = 502
    public_message = "The inference provider returned an invalid response"


class ProviderExecutionError(InferenceError):
    code = "provider_error"
    http_status = 502
    public_message = "The inference provider failed"


class ResourceExhaustedError(InferenceError):
    code = "provider_resource_exhausted"
    http_status = 503
    default_retryable = True
    public_message = "The inference provider is out of resources"


class ModelLoadError(InferenceError):
    code = "model_load_failed"
    http_status = 502
    public_message = "The model could not be loaded"


class MediaEngineNotFoundError(InferenceError):
    code = "media_engine_not_found"
    http_status = 404
    public_message = "No media engine can serve this request"


class MediaGenerationFailedError(InferenceError):
    code = "media_generation_failed"
    http_status = 502
    public_message = "The media engine failed to generate the requested asset"


class AdmissionRejectedError(InferenceError):
    """The engine is at capacity and the request was not admitted.

    Returned as 429 with ``Retry-After`` rather than queued behind a generation
    that may run for minutes.
    """

    code = "admission_rejected"
    http_status = 429
    default_retryable = True
    public_message = "The inference engine is at capacity; retry after the indicated delay"
