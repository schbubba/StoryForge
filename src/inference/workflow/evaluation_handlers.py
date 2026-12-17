"""Deterministic evaluation step handler."""

from __future__ import annotations

import json
from typing import Any

from .contracts import (
    WorkflowEvaluationConditionResult,
    WorkflowEvaluationResult,
    WorkflowStepRequest,
    WorkflowStepResult,
)
from .step_support import _MISSING, StepContext, _path_get
from .step_support import failed as _failed

_OPERATORS = {"==", "!=", "<", "<=", ">", ">=", "contains"}
_MAX_CONDITIONS = 64
_MAX_EXPLANATION_LENGTH = 500
_MAX_FIELD_PATH_LENGTH = 256


def _is_number(value: Any) -> bool:
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def _is_scalar(value: Any) -> bool:
    return value is None or isinstance(value, (str, int, float, bool))


def _same_value(left: Any, right: Any) -> bool:
    if _is_number(left) and _is_number(right):
        return float(left) == float(right)
    if isinstance(left, bool) or isinstance(right, bool):
        return type(left) is type(right) and left == right
    return type(left) is type(right) and left == right


def _display(value: Any) -> str:
    if value is _MISSING:
        return "<missing>"
    text = json.dumps(value, ensure_ascii=False)
    return text if len(text) <= 200 else text[:197] + "..."


def _parse_conditions(raw: str) -> list[dict[str, Any]]:
    try:
        parsed = json.loads(raw)
    except json.JSONDecodeError as exc:
        raise ValueError(f"conditions is not valid JSON: {exc.msg}.") from exc
    if not isinstance(parsed, list) or not parsed:
        raise ValueError("conditions must be a non-empty JSON array.")
    if len(parsed) > _MAX_CONDITIONS:
        raise ValueError(
            f"conditions must contain at most {_MAX_CONDITIONS} conditions."
        )

    conditions: list[dict[str, Any]] = []
    seen: set[str] = set()
    for index, item in enumerate(parsed):
        if not isinstance(item, dict):
            raise ValueError(f"Condition {index} must be an object.")
        unknown = set(item) - {"id", "field", "operator", "value", "explanation"}
        if unknown:
            raise ValueError(
                f"Condition {index} has unknown key '{sorted(unknown)[0]}'."
            )
        cond_id = item.get("id")
        if not isinstance(cond_id, str) or not cond_id.strip():
            raise ValueError(f"Condition {index} needs a non-empty 'id'.")
        cond_id = cond_id.strip()
        if len(cond_id) > 64:
            raise ValueError(f"Condition '{cond_id}' id is too long.")
        if cond_id in seen:
            raise ValueError(f"Condition id '{cond_id}' is used more than once.")
        seen.add(cond_id)

        field = item.get("field")
        if not isinstance(field, str) or not field.strip():
            raise ValueError(f"Condition '{cond_id}' needs a non-empty 'field'.")
        field = field.strip()
        if len(field) > _MAX_FIELD_PATH_LENGTH:
            raise ValueError(
                f"Condition '{cond_id}' field path must be at most "
                f"{_MAX_FIELD_PATH_LENGTH} characters."
            )

        operator = item.get("operator")
        if not isinstance(operator, str) or operator not in _OPERATORS:
            raise ValueError(
                f"Condition '{cond_id}' operator must be one of "
                f"{', '.join(sorted(_OPERATORS))}."
            )

        if "value" not in item:
            raise ValueError(f"Condition '{cond_id}' needs a 'value'.")
        value = item["value"]
        if not _is_scalar(value):
            raise ValueError(
                f"Condition '{cond_id}' value must be a string, number, "
                "boolean or null."
            )

        explanation = item.get("explanation")
        if explanation is not None:
            if not isinstance(explanation, str) or not explanation.strip():
                raise ValueError(
                    f"Condition '{cond_id}' explanation must be a non-empty string."
                )
            explanation = explanation.strip()
            if len(explanation) > _MAX_EXPLANATION_LENGTH:
                raise ValueError(
                    f"Condition '{cond_id}' explanation must be at most "
                    f"{_MAX_EXPLANATION_LENGTH} characters."
                )

        conditions.append(
            {
                "id": cond_id,
                "field": field,
                "operator": operator,
                "value": value,
                "explanation": explanation,
            }
        )
    return conditions


def _default_explanation(
    field: str, operator: str, expected: Any, actual: Any, passed: bool
) -> str:
    if actual is _MISSING:
        return (
            f"Field '{field}' is missing; expected {operator} "
            f"{_display(expected)}."
        )
    state = "satisfied" if passed else "did not satisfy"
    return (
        f"Field '{field}' {state} {operator} {_display(expected)} "
        f"(actual {_display(actual)})."
    )


def _evaluate_condition(
    condition: dict[str, Any], source: dict[str, Any]
) -> WorkflowEvaluationConditionResult:
    field = condition["field"]
    operator = condition["operator"]
    expected = condition["value"]
    actual = _path_get(source, field)
    passed = False

    if expected is None:
        if operator not in ("==", "!="):
            raise ValueError(
                f"Condition '{condition['id']}' uses null, which needs '==' or '!='."
            )
        is_null = actual is _MISSING or actual is None
        passed = is_null == (operator == "==")
    elif actual is _MISSING:
        passed = False
    elif actual is None:
        passed = False
    elif operator == "contains":
        if isinstance(actual, str):
            if not isinstance(expected, str):
                raise ValueError(
                    f"Condition '{condition['id']}' uses contains on text, "
                    "so its value must be text."
                )
            passed = expected in actual
        elif isinstance(actual, list):
            passed = any(_same_value(item, expected) for item in actual)
        else:
            raise ValueError(
                f"Condition '{condition['id']}' uses contains on a field "
                "that is not text or an array."
            )
    elif _is_number(expected):
        if not _is_number(actual):
            passed = False
        else:
            left = float(actual)
            right = float(expected)
            passed = {
                "==": left == right,
                "!=": left != right,
                "<": left < right,
                "<=": left <= right,
                ">": left > right,
                ">=": left >= right,
            }[operator]
    elif isinstance(expected, bool):
        if operator not in ("==", "!="):
            raise ValueError(
                f"Condition '{condition['id']}' compares a boolean, which "
                "needs '==' or '!='."
            )
        if not isinstance(actual, bool):
            passed = False
        else:
            passed = actual == expected if operator == "==" else actual != expected
    else:
        if not isinstance(actual, str):
            passed = False
        else:
            order = 0 if actual == expected else (-1 if actual < expected else 1)
            passed = {
                "==": order == 0,
                "!=": order != 0,
                "<": order < 0,
                "<=": order <= 0,
                ">": order > 0,
                ">=": order >= 0,
            }[operator]

    explanation = condition["explanation"] or _default_explanation(
        field, operator, expected, actual, passed
    )
    return WorkflowEvaluationConditionResult(
        id=condition["id"],
        field=field,
        operator=operator,
        expected=expected,
        actual=None if actual is _MISSING else actual,
        passed=passed,
        explanation=explanation,
    )


async def evaluate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Evaluate deterministic conditions against an earlier step output."""
    if (request.configuration.get("model") or "").strip():
        return _failed(
            "Model validation runs in the conductor; the runtime handles conditions only."
        )
    method = (request.configuration.get("method") or "deterministic").strip().lower()
    if method != "deterministic":
        return _failed(
            f"Evaluation method '{method}' is not supported; use 'deterministic'."
        )

    source = request.inputs.get("source")
    if not isinstance(source, dict):
        return _failed("evaluate needs an object input named 'source'.")

    try:
        conditions = _parse_conditions(request.configuration.get("conditions", ""))
        results = [_evaluate_condition(condition, source) for condition in conditions]
    except ValueError as exc:
        return _failed(f"Step '{request.step_id}' evaluation is invalid: {exc}")

    failed = [result for result in results if not result.passed]
    if failed:
        summary = (
            f"{len(failed)} of {len(results)} condition(s) failed: "
            + "; ".join(f"{result.id}: {result.explanation}" for result in failed)
        )
    else:
        summary = f"All {len(results)} condition(s) passed."

    evaluation = WorkflowEvaluationResult(
        method="deterministic",
        passed=not failed,
        summary=summary,
        conditions=results,
    )
    return WorkflowStepResult(status="succeeded", outputs={}, evaluation=evaluation)
