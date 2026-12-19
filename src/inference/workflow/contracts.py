"""Wire contract between the C# conductor and the Python step runtime."""

from __future__ import annotations

from typing import Any, Literal

from pydantic import Field, model_validator

from ..contracts.diagnostics import DiagnosticEvent
from ..contracts.models import InferenceBaseModel

#: One run may execute many steps; these bounds keep a request loggable.
MAX_CONFIGURATION_VALUE = 100_000
MAX_INPUT_ITEMS = 256

#: Compatibility version of the workflow step request and result schema.
WORKFLOW_STEP_CONTRACT_VERSION = "1.1.0"


class WorkflowEvaluationConditionResult(InferenceBaseModel):
    """One deterministic or model-assisted condition result."""

    id: str = Field(min_length=1, max_length=64)
    field: str = Field(min_length=1, max_length=256)
    operator: str = Field(min_length=1, max_length=16)
    expected: Any = None
    actual: Any = None
    passed: bool
    explanation: str = Field(min_length=1, max_length=2000)


class WorkflowEvaluationResult(InferenceBaseModel):
    """Internal structured result of an evaluate step, not workflow output."""

    method: str = Field(min_length=1, max_length=32, default="deterministic")
    passed: bool
    summary: str = Field(min_length=1, max_length=65536)
    conditions: list[WorkflowEvaluationConditionResult] = Field(default_factory=list)


class WorkflowEvaluationFeedback(InferenceBaseModel):
    """Internal feedback passed to the step a failed evaluation reroutes to."""

    evaluation_step_id: str = Field(min_length=1, max_length=64)
    attempt: int = Field(ge=1)
    passed: bool
    summary: str = Field(min_length=1, max_length=65536)
    conditions: list[WorkflowEvaluationConditionResult] = Field(default_factory=list)


class WorkflowStepRequest(InferenceBaseModel):
    """One resolved step sent by the conductor."""

    run_id: str = Field(min_length=1, max_length=128)
    workflow_id: str = Field(min_length=1, max_length=64)
    workflow_version: str = Field(min_length=1, max_length=32)
    step_id: str = Field(min_length=1, max_length=64)
    type_id: str = Field(min_length=1, max_length=64)
    type_version: str = Field(min_length=1, max_length=32)
    configuration: dict[str, str] = Field(default_factory=dict)
    inputs: dict[str, Any] = Field(default_factory=dict)
    output_name: str = Field(min_length=1, max_length=64)
    provider: str | None = None
    model: str | None = None
    request_id: str | None = Field(
        default=None, pattern=r"^[A-Za-z0-9._:-]{1,128}$"
    )
    trace_id: str | None = Field(
        default=None, pattern=r"^[A-Za-z0-9._:-]{1,128}$"
    )
    feedback: WorkflowEvaluationFeedback | None = None
    output_schema: dict[str, Any] | None = None
    service_kind: str | None = Field(
        default=None,
        max_length=100,
        pattern=r"^(inference|media):[a-z0-9][a-z0-9-]*$",
    )
    operation: str | None = Field(
        default=None, max_length=32, pattern=r"^[a-z][a-z0-9_]*$"
    )
    connection_id: str | None = Field(
        default=None,
        max_length=100,
        pattern=r"^[a-z0-9][a-z0-9-]*$",
    )
    capability_token: str | None = Field(default=None, min_length=1, max_length=8192)
    attempt: int | None = Field(default=None, ge=1)
    project_id: str | None = Field(default=None, min_length=1, max_length=128)

    @model_validator(mode="after")
    def _connection_binding(self) -> WorkflowStepRequest:
        if (self.service_kind is None) != (self.operation is None):
            raise ValueError("service_kind and operation must be set together")
        if self.service_kind is not None and self.capability_token is None:
            raise ValueError("a service connection requires a capability token")
        if self.connection_id is not None or self.capability_token is not None:
            if (self.connection_id is None) != (self.capability_token is None):
                raise ValueError(
                    "connection_id and capability_token must be set together"
                )
            if (
                self.service_kind is None
                or self.operation is None
                or self.project_id is None
                or self.attempt is None
            ):
                raise ValueError(
                    "a connection binding needs service_kind, operation, "
                    "project_id and attempt"
                )
        return self

    @model_validator(mode="after")
    def _within_loggable_bounds(self) -> WorkflowStepRequest:
        if any(
            len(value) > MAX_CONFIGURATION_VALUE
            for value in self.configuration.values()
        ):
            raise ValueError(
                "configuration values must be at most "
                f"{MAX_CONFIGURATION_VALUE} characters"
            )
        if len(self.inputs) > MAX_INPUT_ITEMS:
            raise ValueError(f"inputs must contain at most {MAX_INPUT_ITEMS} items")
        return self


class WorkflowStepResult(InferenceBaseModel):
    """The result of one step, or a typed step-level failure."""

    status: Literal["succeeded", "failed", "waiting_for_approval"]
    outputs: dict[str, Any] = Field(default_factory=dict)
    diagnostics: list[str] = Field(default_factory=list)
    provider: str | None = None
    model: str | None = None
    request_id: str | None = None
    evaluation: WorkflowEvaluationResult | None = None
    #: Structured diagnostics beside the legacy string list.
    diagnostic_events: list[DiagnosticEvent] = Field(default_factory=list)


__all__ = [
    "WORKFLOW_STEP_CONTRACT_VERSION",
    "WorkflowEvaluationConditionResult",
    "WorkflowEvaluationFeedback",
    "WorkflowEvaluationResult",
    "WorkflowStepRequest",
    "WorkflowStepResult",
]
