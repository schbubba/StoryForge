"""Wire contract between the C# conductor and the Python step runtime."""

from __future__ import annotations

from typing import Any, Literal

from pydantic import Field

from ..contracts.models import InferenceBaseModel

#: One run may execute many steps; these bounds keep a request loggable.
MAX_CONFIGURATION_VALUE = 100_000
MAX_INPUT_ITEMS = 256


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


class WorkflowStepResult(InferenceBaseModel):
    """The result of one step, or a typed step-level failure."""

    status: Literal["succeeded", "failed", "waiting_for_approval"]
    outputs: dict[str, Any] = Field(default_factory=dict)
    diagnostics: list[str] = Field(default_factory=list)
    provider: str | None = None
    model: str | None = None
    request_id: str | None = None


__all__ = ["WorkflowStepRequest", "WorkflowStepResult"]
