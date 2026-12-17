"""The generic evaluate step and its feedback contract."""

from __future__ import annotations

import asyncio
import json

import pytest

from inference.contracts.models import FinishReason, Usage
from inference.contracts.responses import InferenceOutput, InferenceResponse
from inference.workflow import (
    WorkflowArtifactStore,
    WorkflowEvaluationConditionResult,
    WorkflowEvaluationFeedback,
    WorkflowStepRequest,
    WorkflowStepService,
)


def _request(type_id: str, **overrides) -> WorkflowStepRequest:
    values = {
        "run_id": "run_1",
        "workflow_id": "test",
        "workflow_version": "1.0.0",
        "step_id": "quality",
        "type_id": type_id,
        "type_version": "1.0.0",
        "output_name": "result",
    }
    values.update(overrides)
    return WorkflowStepRequest(**values)


def _conditions(value) -> str:
    return json.dumps(value)


def _run(tmp_path, request: WorkflowStepRequest):
    service = WorkflowStepService(
        inference=object(),
        media=object(),
        artifacts=WorkflowArtifactStore(tmp_path),
    )
    return asyncio.run(service.execute(request))


def test_evaluate_rejects_model_validation_in_the_runtime(tmp_path):
    result = _run(
        tmp_path,
        _request("evaluate", configuration={"model": "models/note.yaml"}),
    )

    assert result.status == "failed"
    assert "conductor" in result.diagnostics[0]


def test_evaluate_returns_structured_pass_results(tmp_path):
    result = _run(
        tmp_path,
        _request(
            "evaluate",
            configuration={
                "conditions": _conditions(
                    [
                        {
                            "id": "score",
                            "field": "score",
                            "operator": ">=",
                            "value": 4,
                            "explanation": "The score must be at least 4.",
                        },
                        {
                            "id": "verdict",
                            "field": "verdict",
                            "operator": "==",
                            "value": "ready",
                        },
                    ]
                )
            },
            inputs={"source": {"score": 4, "verdict": "ready"}},
        ),
    )

    assert result.status == "succeeded"
    assert result.outputs == {}
    assert result.evaluation is not None
    assert result.evaluation.method == "deterministic"
    assert result.evaluation.passed is True
    assert result.evaluation.summary == "All 2 condition(s) passed."
    assert [item.id for item in result.evaluation.conditions] == ["score", "verdict"]
    assert all(item.passed for item in result.evaluation.conditions)
    assert result.evaluation.conditions[0].explanation == (
        "The score must be at least 4."
    )
    assert "satisfied" in result.evaluation.conditions[1].explanation


def test_evaluate_failing_result_keeps_actual_expected_and_explanation(tmp_path):
    result = _run(
        tmp_path,
        _request(
            "evaluate",
            configuration={
                "conditions": _conditions(
                    [
                        {
                            "id": "score",
                            "field": "score",
                            "operator": ">=",
                            "value": 4,
                            "explanation": "The score must be at least 4.",
                        }
                    ]
                )
            },
            inputs={"source": {"score": 3}},
        ),
    )

    assert result.status == "succeeded"
    evaluation = result.evaluation
    assert evaluation is not None
    assert evaluation.passed is False
    assert "1 of 1 condition(s) failed" in evaluation.summary
    condition = evaluation.conditions[0]
    assert condition.id == "score"
    assert condition.field == "score"
    assert condition.expected == 4
    assert condition.actual == 3
    assert condition.passed is False
    assert condition.explanation == "The score must be at least 4."


def test_evaluate_supports_comparisons_text_and_array_contains(tmp_path):
    conditions = [
        {"id": "eq", "field": "status", "operator": "==", "value": "ready"},
        {"id": "ne", "field": "status", "operator": "!=", "value": "done"},
        {"id": "lt", "field": "count", "operator": "<", "value": 5},
        {"id": "le", "field": "count", "operator": "<=", "value": 3},
        {"id": "gt", "field": "count", "operator": ">", "value": 2},
        {"id": "ge", "field": "count", "operator": ">=", "value": 3},
        {
            "id": "text-contains",
            "field": "notes",
            "operator": "contains",
            "value": "world",
        },
        {
            "id": "array-contains",
            "field": "tags",
            "operator": "contains",
            "value": "beta",
        },
        {"id": "absent-is-null", "field": "optional", "operator": "==", "value": None},
        {"id": "value-not-null", "field": "status", "operator": "!=", "value": None},
    ]
    result = _run(
        tmp_path,
        _request(
            "evaluate",
            configuration={"conditions": _conditions(conditions)},
            inputs={
                "source": {
                    "status": "ready",
                    "count": 3,
                    "notes": "hello world",
                    "tags": ["alpha", "beta"],
                }
            },
        ),
    )

    assert result.status == "succeeded"
    assert result.evaluation is not None
    assert result.evaluation.passed is True
    assert len(result.evaluation.conditions) == len(conditions)


def test_evaluate_missing_and_wrong_type_fields_fail_conditions(tmp_path):
    result = _run(
        tmp_path,
        _request(
            "evaluate",
            configuration={
                "conditions": _conditions(
                    [
                        {
                            "id": "missing",
                            "field": "missing",
                            "operator": "==",
                            "value": "x",
                        },
                        {
                            "id": "wrong-type",
                            "field": "score",
                            "operator": ">=",
                            "value": 4,
                        },
                    ]
                )
            },
            inputs={"source": {"score": "4"}},
        ),
    )

    assert result.status == "succeeded"
    evaluation = result.evaluation
    assert evaluation is not None
    assert evaluation.passed is False
    assert all(not item.passed for item in evaluation.conditions)
    assert "missing" in evaluation.conditions[0].explanation
    assert "score" in evaluation.conditions[1].explanation


@pytest.mark.parametrize(
    ("configuration", "message"),
    [
        ({"conditions": "["}, "not valid JSON"),
        ({"conditions": "[]"}, "non-empty JSON array"),
        (
            {
                "conditions": _conditions(
                    [
                        {
                            "id": "a",
                            "field": "score",
                            "operator": "~=",
                            "value": 4,
                        }
                    ]
                )
            },
            "operator must be one of",
        ),
        (
            {
                "conditions": _conditions(
                    [
                        {
                            "id": "a",
                            "field": "score",
                            "operator": " >= ",
                            "value": 4,
                        }
                    ]
                )
            },
            "operator must be one of",
        ),
        (
            {
                "conditions": _conditions(
                    [
                        {"id": "a", "field": "score", "operator": ">=", "value": 4},
                        {"id": "a", "field": "score", "operator": ">=", "value": 3},
                    ]
                )
            },
            "used more than once",
        ),
        (
            {"conditions": _conditions([{"id": "a", "field": "score", "operator": ">="}])},
            "needs a 'value'",
        ),
        (
            {
                "conditions": _conditions(
                    [{"id": "a", "field": "score", "operator": ">=", "value": [4]}]
                )
            },
            "must be a string, number, boolean or null",
        ),
        (
            {
                "method": "model",
                "conditions": _conditions(
                    [{"id": "a", "field": "score", "operator": ">=", "value": 4}]
                ),
            },
            "not supported",
        ),
    ],
)
def test_evaluate_rejects_invalid_configuration(tmp_path, configuration, message):
    result = _run(
        tmp_path,
        _request(
            "evaluate",
            configuration=configuration,
            inputs={"source": {"score": 4}},
        ),
    )

    assert result.status == "failed"
    assert message in result.diagnostics[0]


def test_evaluate_summary_handles_the_maximum_condition_set(tmp_path):
    conditions = [
        {
            "id": f"condition-{index}",
            "field": "score",
            "operator": ">=",
            "value": 4,
            "explanation": "x" * 500,
        }
        for index in range(64)
    ]
    result = _run(
        tmp_path,
        _request(
            "evaluate",
            configuration={"conditions": _conditions(conditions)},
            inputs={"source": {"score": 3}},
        ),
    )

    assert result.status == "succeeded"
    evaluation = result.evaluation
    assert evaluation is not None
    assert evaluation.passed is False
    assert len(evaluation.conditions) == 64
    assert len(evaluation.summary) > 8000
    assert len(evaluation.summary) < 65536


def test_evaluate_needs_an_object_source(tmp_path):
    result = _run(
        tmp_path,
        _request(
            "evaluate",
            configuration={
                "conditions": _conditions(
                    [{"id": "a", "field": "score", "operator": ">=", "value": 4}]
                )
            },
            inputs={"source": "not an object"},
        ),
    )

    assert result.status == "failed"
    assert "object input named 'source'" in result.diagnostics[0]


class _FakeInference:
    def __init__(self) -> None:
        self.requests = []

    async def infer(self, request):
        self.requests.append(request)
        return InferenceResponse(
            request_id="req_test",
            provider_id="fake",
            model_id="fake-1",
            output=InferenceOutput(text="ok"),
            finish_reason=FinishReason.STOP,
            usage=Usage(),
        )


def test_feedback_renders_into_a_retried_text_step(tmp_path):
    feedback = WorkflowEvaluationFeedback(
        evaluation_step_id="quality",
        attempt=1,
        passed=False,
        summary="1 of 1 condition(s) failed: score: The score must be at least 4.",
        conditions=[
            WorkflowEvaluationConditionResult(
                id="score",
                field="score",
                operator=">=",
                expected=4,
                actual=3,
                passed=False,
                explanation="The score must be at least 4.",
            )
        ],
    )
    inference = _FakeInference()
    service = WorkflowStepService(
        inference=inference,
        media=object(),
        artifacts=WorkflowArtifactStore(tmp_path),
    )
    result = asyncio.run(
        service.execute(
            _request(
                "text.generate",
                step_id="draft",
                output_name="text",
                configuration={
                    "instruction": "Revise.",
                    "template": "{{feedback}}\nSummary: {{feedback.summary}}",
                    "format": "text",
                },
                feedback=feedback,
            )
        )
    )

    assert result.status == "succeeded"
    prompt = inference.requests[0].messages[-1].content
    assert "The score must be at least 4." in prompt
    assert "1 of 1 condition(s) failed" in prompt
    assert '"evaluation_step_id": "quality"' in prompt
    assert "Summary: 1 of 1 condition(s) failed" in prompt
