"""Response, streaming and error contracts."""

from __future__ import annotations

from datetime import datetime
from enum import Enum
from typing import Any

from pydantic import Field

from .capabilities import ModelCapabilities, ProviderCapabilities
from .diagnostics import DiagnosticEvent
from .models import (
    FinishReason,
    InferenceBaseModel,
    ToolCall,
    Usage,
    utc_now,
)
from .version import CONTRACT_VERSION


class TokenLogprob(InferenceBaseModel):
    """One generated token's log probability and bounded alternatives."""

    token: str = Field(max_length=256)
    logprob: float
    top_logprobs: list[TokenAlternative] = Field(default_factory=list, max_length=8)


class TokenAlternative(InferenceBaseModel):
    token: str = Field(max_length=256)
    logprob: float


class InferenceOutput(InferenceBaseModel):
    text: str = ""
    structured: dict[str, Any] | None = None
    tool_calls: list[ToolCall] = Field(default_factory=list)
    #: Provider reasoning, kept apart from user-visible prose and capped below.
    reasoning: str | None = Field(default=None, max_length=32768)
    logprobs: list[TokenLogprob] | None = Field(default=None, max_length=64)


class InferenceResponse(InferenceBaseModel):
    request_id: str
    provider_id: str
    model_id: str
    output: InferenceOutput
    finish_reason: FinishReason = FinishReason.STOP
    usage: Usage = Field(default_factory=Usage)
    latency_ms: float | None = Field(default=None, ge=0)
    created_at: datetime = Field(default_factory=utc_now)
    metadata: dict[str, Any] = Field(default_factory=dict)
    #: Envelope version, so a client can detect a server it cannot speak to.
    contract_version: str = CONTRACT_VERSION

    @property
    def qualified_model_id(self) -> str:
        return f"{self.provider_id}:{self.model_id}"


class StreamChunk(InferenceBaseModel):
    """A provider-to-service streaming unit.

    Providers emit deltas only; the service owns terminal ``done`` events so
    every provider produces the same stream shape.
    """

    delta: str = ""
    reasoning_delta: str = ""
    logprobs: list[TokenLogprob] = Field(default_factory=list)
    index: int = 0
    finish_reason: FinishReason | None = None
    usage: Usage | None = None


class StreamEventType(str, Enum):
    METADATA = "metadata"
    DELTA = "delta"
    DONE = "done"
    ERROR = "error"


class StreamEvent(InferenceBaseModel):
    """An API-facing stream event, serialised as one SSE frame."""

    type: StreamEventType
    request_id: str
    provider_id: str | None = None
    model_id: str | None = None
    index: int = 0
    delta: str = ""
    finish_reason: FinishReason | None = None
    usage: Usage | None = None
    reasoning_delta: str = ""
    logprobs: list[TokenLogprob] = Field(default_factory=list)
    error: ErrorDetail | None = None
    metadata: dict[str, Any] = Field(default_factory=dict)
    created_at: datetime = Field(default_factory=utc_now)
    contract_version: str = CONTRACT_VERSION


class ErrorDetail(InferenceBaseModel):
    """Normalised error envelope. Provider diagnostics stay in logs."""

    code: str
    message: str
    provider_id: str | None = None
    model_id: str | None = None
    retryable: bool = False
    details: dict[str, Any] = Field(default_factory=dict)


class ErrorResponse(InferenceBaseModel):
    """Top-level JSON error envelope, versioned with the wire contract."""

    error: ErrorDetail
    contract_version: str = CONTRACT_VERSION
    #: Structured diagnostic occurrences owned by the failing boundary.
    diagnostic_events: list[DiagnosticEvent] = Field(default_factory=list)


class ProviderCapabilityEntry(InferenceBaseModel):
    provider_id: str
    capabilities: ProviderCapabilities
    model_count: int = 0


class ModelCapabilityEntry(InferenceBaseModel):
    provider_id: str
    model_id: str
    capabilities: ModelCapabilities


class MediaEngineAvailability(InferenceBaseModel):
    """One media engine this build ships, and why an optional one is absent.

    ``reason`` is the availability probe's own text, so a missing engine is
    explained without the caller reading the log.
    """

    engine_id: str
    available: bool
    reason: str | None = None


class CapabilityReport(InferenceBaseModel):
    """Capability identifiers actually available across all registered providers.

    ``capabilities`` is an open string list, not a closed enum, so a provider
    with a capability unknown to this service still appears here.
    """

    capabilities: list[str] = Field(default_factory=list)
    providers: list[ProviderCapabilityEntry] = Field(default_factory=list)
    models: list[ModelCapabilityEntry] = Field(default_factory=list)
    media_engines: list[MediaEngineAvailability] = Field(default_factory=list)


StreamEvent.model_rebuild()
