"""Request contracts."""

from __future__ import annotations

from enum import Enum
from typing import Any

from pydantic import Field, model_validator

from .capabilities import Capability
from .models import (
    MAX_IDENTIFIER_CHARS,
    MAX_MESSAGES,
    ChatMessage,
    GenerationParameters,
    InferenceBaseModel,
    Locality,
    new_request_id,
)

#: Byte counts exceed 32 bits; see ``contracts.models`` for why this is published.
_INT64 = {"format": "int64"}


class SelectionObjective(str, Enum):
    """What a caller wants selection to optimise, given measured scores."""

    BALANCED = "balanced"
    QUALITY = "quality"
    COST = "cost"
    LATENCY = "latency"


class ModelScore(InferenceBaseModel):
    """Caller-supplied measurements for one model.

    The service does not invent quality, price or latency. A model without a
    score remains eligible for balanced selection and is excluded by a quality
    threshold.
    """

    quality: float | None = Field(default=None, ge=0.0, le=1.0)
    input_cost_per_million: float | None = Field(default=None, ge=0)
    output_cost_per_million: float | None = Field(default=None, ge=0)
    latency_ms: float | None = Field(default=None, ge=0)


class ModelSelectionCriteria(InferenceBaseModel):
    """Criteria for the model-selection service.

    This is deliberately a filter-and-rank mechanism, not speculative automatic
    optimisation. Unknown weights are not guessed.
    """

    required_capabilities: list[Capability] = Field(default_factory=list)
    min_context_window: int | None = Field(
        default=None, ge=1, json_schema_extra=_INT64
    )
    preferred_models: list[str] = Field(default_factory=list)
    preferred_providers: list[str] = Field(default_factory=list)
    #: Soft locality preference: matching providers rank first, others remain eligible.
    preferred_locality: Locality | None = None
    #: Hard locality constraint: non-matching providers are excluded.
    required_locality: Locality | None = None
    #: Skip providers whose health check does not report them available.
    require_provider_availability: bool = True
    #: Skip models whose known memory requirement exceeds known free memory.
    require_hardware_fit: bool = True
    max_model_size_bytes: int | None = Field(
        default=None, gt=0, json_schema_extra=_INT64
    )
    #: Allow selecting a model that is not resident yet, if the provider can load it.
    allow_loading: bool = True
    #: Ranking objective. Balanced preserves the original scoring when no scores
    #: are supplied; quality never silently falls back to a cheaper model.
    objective: SelectionObjective = SelectionObjective.BALANCED
    #: Measured scores keyed by ``provider:model`` or ``model``.
    model_scores: dict[str, ModelScore] = Field(default_factory=dict)
    #: When set with the quality objective, unscored or below-threshold models
    #: are hard exclusions rather than quiet fallbacks.
    min_quality_score: float | None = Field(default=None, ge=0.0, le=1.0)


class RequestExtensions(InferenceBaseModel):
    """Explicitly recognized request extensions.

    Each field here is honoured by the service; unknown keys are rejected, so a
    client cannot lose a value silently. Forward compatibility is a new optional
    field plus the code that honours it, not a free-form bag.
    """

    #: Correlates this request's logs and is echoed in non-streaming response
    #: metadata.
    trace_id: str | None = Field(
        default=None,
        min_length=1,
        max_length=MAX_IDENTIFIER_CHARS,
        pattern=r"^[A-Za-z0-9._:-]{1,128}$",
    )


class InferenceRequest(InferenceBaseModel):
    """One inference request, independent of any provider."""

    messages: list[ChatMessage] = Field(min_length=1, max_length=MAX_MESSAGES)
    #: ``model_id`` or ``provider_id:model_id``. Mutually exclusive with
    #: ``selection``; optional when exactly one model is resolvable.
    model: str | None = None
    provider: str | None = None
    parameters: GenerationParameters = Field(default_factory=GenerationParameters)
    selection: ModelSelectionCriteria | None = None
    #: Explicitly recognized extensions; unknown keys are rejected.
    extensions: RequestExtensions = Field(default_factory=RequestExtensions)
    #: Correlation id; the server adopts its own when this is omitted. Bounded
    #: and restricted because it is echoed into headers and log lines.
    request_id: str = Field(
        default_factory=new_request_id,
        min_length=1,
        max_length=MAX_IDENTIFIER_CHARS,
        pattern=r"^[A-Za-z0-9._:-]+$",
    )

    @model_validator(mode="after")
    def _single_reference_form(self) -> InferenceRequest:
        if self.model and ":" in self.model and self.provider:
            qualified, _, _ = self.model.partition(":")
            if qualified != self.provider:
                raise ValueError("model is qualified with a different provider than 'provider'")
        if self.model and self.selection is not None:
            # Selection was silently ignored whenever a model was named, which
            # accepted criteria the service would never apply.
            raise ValueError("'model' and 'selection' are mutually exclusive")
        return self

    @property
    def last_user_message(self) -> ChatMessage | None:
        for message in reversed(self.messages):
            if message.role.value == "user":
                return message
        return None


class LoadModelOptions(InferenceBaseModel):
    """Provider-agnostic load options; providers ignore what they cannot honour."""

    device: str | None = None
    dtype: str | None = None
    max_sequence_length: int | None = Field(default=None, ge=1)
    quantization: str | None = None
    extra: dict[str, Any] = Field(default_factory=dict)
