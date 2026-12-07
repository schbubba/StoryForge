"""Core domain models shared by every provider and consumer."""

from __future__ import annotations

import uuid
from datetime import UTC, datetime
from enum import Enum
from typing import Any

from pydantic import BaseModel, ConfigDict, Field, computed_field, field_validator, model_validator

from .capabilities import ModelCapabilities, ProviderCapabilities

#: Hard request-shape limits. They are part of the OpenAPI schema
#: (``maxItems``/``maxLength``) so generated clients see the same numbers the
#: service enforces, and they bound what can reach an engine or a log line.
MAX_MESSAGES = 256
MAX_MESSAGE_CHARS = 100_000
MAX_IDENTIFIER_CHARS = 128

#: Byte counts and model sizes exceed 32 bits in practice (a quantised 30B
#: model is roughly 17 GB), so the published schema marks them ``int64``.
#: Without an explicit format a generated client maps them to 32-bit integers
#: and cannot represent real models. The JSON value itself is unchanged.
_INT64 = {"format": "int64"}


def utc_now() -> datetime:
    return datetime.now(UTC)


def new_request_id() -> str:
    return f"req_{uuid.uuid4().hex}"


class InferenceBaseModel(BaseModel):
    """Base for validated contracts: rejects unknown fields by default."""

    model_config = ConfigDict(extra="forbid", populate_by_name=True)


class Locality(str, Enum):
    """Where a provider runs. Never inferred from a URL."""

    LOCAL = "local"
    CLOUD = "cloud"
    UNKNOWN = "unknown"


class ProviderStatus(str, Enum):
    AVAILABLE = "available"
    DEGRADED = "degraded"
    UNAVAILABLE = "unavailable"
    ERROR = "error"
    UNKNOWN = "unknown"


class HealthStatus(str, Enum):
    HEALTHY = "healthy"
    DEGRADED = "degraded"
    UNHEALTHY = "unhealthy"
    UNKNOWN = "unknown"


class ModelState(str, Enum):
    """Lifecycle state of a model as seen through this service."""

    UNKNOWN = "unknown"
    NOT_LOADED = "not_loaded"
    LOADING = "loading"
    LOADED = "loaded"
    UNLOADING = "unloading"
    #: The provider owns the process and this service cannot load or unload it.
    UNMANAGED = "unmanaged"
    ERROR = "error"


class MessageRole(str, Enum):
    SYSTEM = "system"
    USER = "user"
    ASSISTANT = "assistant"
    TOOL = "tool"


class FinishReason(str, Enum):
    STOP = "stop"
    LENGTH = "length"
    TOOL_CALLS = "tool_calls"
    CONTENT_FILTER = "content_filter"
    ERROR = "error"
    UNKNOWN = "unknown"


class ToolChoice(str, Enum):
    AUTO = "auto"
    NONE = "none"
    REQUIRED = "required"


class ResponseFormatType(str, Enum):
    TEXT = "text"
    JSON_OBJECT = "json_object"
    JSON_SCHEMA = "json_schema"


class ResponseFormat(InferenceBaseModel):
    type: ResponseFormatType = ResponseFormatType.TEXT
    json_schema: dict[str, Any] | None = None


class ToolDefinition(InferenceBaseModel):
    """A tool the model may call, expressed as a JSON Schema function."""

    name: str = Field(min_length=1)
    description: str | None = None
    parameters: dict[str, Any] = Field(default_factory=dict)


class ToolCall(InferenceBaseModel):
    id: str
    name: str
    arguments: dict[str, Any] = Field(default_factory=dict)
    #: Set when the provider returned arguments that were not valid JSON, so
    #: diagnostics survive without inventing structure.
    raw_arguments: str | None = None


class ChatMessage(InferenceBaseModel):
    role: MessageRole
    content: str | None = Field(default=None, max_length=MAX_MESSAGE_CHARS)
    name: str | None = None
    tool_call_id: str | None = None
    tool_calls: list[ToolCall] = Field(default_factory=list)

    @model_validator(mode="after")
    def _validate_shape(self) -> ChatMessage:
        if self.role in (MessageRole.USER, MessageRole.SYSTEM):
            if not (self.content or "").strip():
                raise ValueError(f"content is required for {self.role.value} messages")
        if self.role is MessageRole.TOOL and not self.tool_call_id:
            raise ValueError("tool_call_id is required for tool messages")
        return self


class GenerationParameters(InferenceBaseModel):
    """Engine-agnostic generation parameters.

    Every field is optional: providers apply their own defaults. A parameter a
    provider cannot honour is rejected through its capability advertisement, not
    silently dropped.
    """

    temperature: float | None = Field(default=None, ge=0.0, le=2.0)
    top_p: float | None = Field(default=None, gt=0.0, le=1.0)
    top_k: int | None = Field(default=None, ge=0)
    max_tokens: int | None = Field(default=None, ge=1)
    stop: list[str] = Field(default_factory=list, max_length=64)
    seed: int | None = None
    presence_penalty: float | None = Field(default=None, ge=-2.0, le=2.0)
    frequency_penalty: float | None = Field(default=None, ge=-2.0, le=2.0)
    response_format: ResponseFormat | None = None
    tools: list[ToolDefinition] = Field(default_factory=list)
    tool_choice: ToolChoice = ToolChoice.AUTO
    #: Surface the provider's separate reasoning/thinking text. Off by default so
    #: existing responses do not grow a second content channel.
    include_reasoning: bool = False
    #: Surface token log probabilities. Off by default; bounded on both axes.
    include_logprobs: bool = False
    top_logprobs: int = Field(default=0, ge=0, le=8)

    @model_validator(mode="after")
    def _validate_cross_field(self) -> GenerationParameters:
        if self.response_format is not None:
            if (
                self.response_format.type is ResponseFormatType.JSON_SCHEMA
                and not self.response_format.json_schema
            ):
                raise ValueError("response_format.json_schema is required for type 'json_schema'")
        if self.tools and self.tool_choice is ToolChoice.NONE:
            raise ValueError("tools cannot be combined with tool_choice 'none'")
        if self.tool_choice is ToolChoice.REQUIRED and not self.tools:
            raise ValueError("tool_choice 'required' needs at least one tool")
        if len(set(self.stop)) != len(self.stop):
            raise ValueError("stop sequences must be unique")
        if self.top_logprobs and not self.include_logprobs:
            raise ValueError("top_logprobs requires include_logprobs")
        return self


class Usage(InferenceBaseModel):
    prompt_tokens: int = Field(default=0, ge=0)
    completion_tokens: int = Field(default=0, ge=0)
    total_tokens: int = Field(default=0, ge=0)
    #: Estimated spend for this request, when the operator configured pricing
    #: for the selected model. The service never invents a price.
    estimated_cost_usd: float | None = Field(default=None, ge=0)
    #: Which pricing entry matched: ``provider:model``, ``model`` or a wildcard.
    pricing_model: str | None = None

    @model_validator(mode="after")
    def _fill_total(self) -> Usage:
        if self.total_tokens == 0:
            self.total_tokens = self.prompt_tokens + self.completion_tokens
        return self


class AcceleratorInfo(InferenceBaseModel):
    kind: str
    name: str | None = None
    device_index: int | None = Field(default=None, json_schema_extra=_INT64)
    memory_total_bytes: int | None = Field(default=None, json_schema_extra=_INT64)
    memory_available_bytes: int | None = Field(default=None, json_schema_extra=_INT64)


class ResourceInfo(InferenceBaseModel):
    """Hardware information reported by a provider, when it can know it."""

    cpu_count: int | None = Field(default=None, json_schema_extra=_INT64)
    system_memory_total_bytes: int | None = Field(default=None, json_schema_extra=_INT64)
    system_memory_available_bytes: int | None = Field(default=None, json_schema_extra=_INT64)
    disk_free_bytes: int | None = Field(default=None, json_schema_extra=_INT64)
    accelerators: list[AcceleratorInfo] = Field(default_factory=list)
    captured_at: datetime = Field(default_factory=utc_now)
    notes: list[str] = Field(default_factory=list)


class HealthReport(InferenceBaseModel):
    status: HealthStatus = HealthStatus.UNKNOWN
    message: str | None = None
    latency_ms: float | None = None
    checked_at: datetime = Field(default_factory=utc_now)
    details: dict[str, Any] = Field(default_factory=dict)

    @property
    def is_healthy(self) -> bool:
        return self.status is HealthStatus.HEALTHY

    @property
    def is_available(self) -> bool:
        return self.status in (HealthStatus.HEALTHY, HealthStatus.DEGRADED)


class ModelInfo(InferenceBaseModel):
    """Metadata and capabilities for one model as exposed by one provider."""

    model_id: str = Field(min_length=1)
    provider_id: str = Field(min_length=1)
    display_name: str | None = None
    family: str | None = None
    state: ModelState = ModelState.UNKNOWN
    capabilities: ModelCapabilities = Field(default_factory=ModelCapabilities)
    context_window: int | None = Field(default=None, ge=1, json_schema_extra=_INT64)
    max_output_tokens: int | None = Field(default=None, ge=1, json_schema_extra=_INT64)
    parameter_count: int | None = Field(default=None, ge=0, json_schema_extra=_INT64)
    quantization: str | None = None
    format: str | None = None
    size_bytes: int | None = Field(default=None, ge=0, json_schema_extra=_INT64)
    memory_requirement_bytes: int | None = Field(
        default=None, ge=0, json_schema_extra=_INT64
    )
    metadata: dict[str, Any] = Field(default_factory=dict)

    @computed_field  # type: ignore[prop-decorator]
    @property
    def qualified_id(self) -> str:
        """Provider-unique reference: ``provider_id:model_id``."""
        return f"{self.provider_id}:{self.model_id}"

    @field_validator("model_id")
    @classmethod
    def _strip(cls, value: str) -> str:
        value = value.strip()
        if not value:
            raise ValueError("model_id must not be blank")
        return value


class ProviderInfo(InferenceBaseModel):
    """Descriptor for one registered provider."""

    provider_id: str
    display_name: str
    version: str = "unknown"
    transport: str = "unknown"
    locality: Locality = Locality.UNKNOWN
    status: ProviderStatus = ProviderStatus.UNKNOWN
    description: str | None = None
    capabilities: ProviderCapabilities = Field(default_factory=ProviderCapabilities)
    health: HealthReport | None = None
    resources: ResourceInfo | None = None
    metadata: dict[str, Any] = Field(default_factory=dict)
