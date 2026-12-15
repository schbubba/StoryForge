"""Text, validation, template and foreach step handlers."""

from __future__ import annotations

import asyncio
import json
import re
from typing import Any

from ..contracts.exceptions import InferenceError
from ..contracts.models import (
    ChatMessage,
    FinishReason,
    GenerationParameters,
    MessageRole,
    ResponseFormat,
    ResponseFormatType,
    new_request_id,
)
from ..contracts.requests import InferenceRequest
from ..json_output import JsonObjectParseError, parse_json_object
from .contracts import WorkflowStepRequest, WorkflowStepResult
from .step_support import _MISSING, StepContext, _path_get
from .step_support import failed as _failed
from .step_support import succeeded as _succeeded

_PLACEHOLDER = re.compile(
    r"\{\{([A-Za-z_][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*)\}\}"
)
_MIN_OUTPUT_TOKENS = 256
_MAX_OUTPUT_TOKENS = 65536


def _max_tokens(request: WorkflowStepRequest) -> tuple[int | None, str | None]:
    """Return the resolved output budget, or why the configured value is invalid."""
    raw = request.configuration.get("maxTokens")
    if raw is None or not str(raw).strip():
        return None, None
    try:
        value = int(str(raw))
    except ValueError:
        return None, "maxTokens must be an integer."
    if not _MIN_OUTPUT_TOKENS <= value <= _MAX_OUTPUT_TOKENS:
        return None, "maxTokens must be between 256 and 65536."
    return value, None


# ---------------------------------------------------------------------------
# Text steps
# ---------------------------------------------------------------------------


def _render(template: str, request: WorkflowStepRequest) -> str:
    """Fill each placeholder from configuration first, then from inputs."""

    def replace(match: re.Match[str]) -> str:
        name = match.group(1)
        if name in request.configuration:
            return request.configuration[name]
        root, _, rest = name.partition(".")
        if root == "feedback":
            if request.feedback is None:
                return ""
            value = request.feedback.model_dump(mode="json")
            if rest:
                value = _path_get(value, rest)
                if value is _MISSING:
                    raise ValueError(f"Placeholder '{{{{{name}}}}}' names no value.")
            if isinstance(value, str):
                return value
            return json.dumps(value, indent=2, ensure_ascii=False)
        if root not in request.inputs or request.inputs[root] is None:
            return ""
        value = request.inputs[root]
        if rest:
            value = _path_get(value, rest)
            if value is _MISSING:
                raise ValueError(f"Placeholder '{{{{{name}}}}}' names no value.")
        if isinstance(value, str):
            return value
        return json.dumps(value, indent=2, ensure_ascii=False)

    return _PLACEHOLDER.sub(replace, template)


async def _text_step(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    template = request.configuration.get("template", "")
    if not template.strip():
        return _failed(f"Step '{request.step_id}' has no 'template' configuration.")

    response_format = request.configuration.get("format", "").strip().lower()
    if response_format not in ("json", "text"):
        return _failed(
            f"Step '{request.step_id}' configuration 'format' must be 'json' or 'text'."
        )

    messages = []
    system = request.configuration.get("system", "")
    if system.strip():
        messages.append(ChatMessage(role=MessageRole.SYSTEM, content=system))
    try:
        prompt = _render(template, request)
    except ValueError as exc:
        return _failed(str(exc))
    messages.append(ChatMessage(role=MessageRole.USER, content=prompt))
    max_tokens, budget_error = _max_tokens(request)
    if budget_error is not None:
        return _failed(budget_error)

    parameters = GenerationParameters(
        max_tokens=max_tokens,
        # A JSON step asks the provider to constrain the response to an object,
        # so a decoder that supports the grammar cannot emit broken JSON. The
        # schema stays permissive because the package owns the real model.
        response_format=(
            ResponseFormat(
                type=ResponseFormatType.JSON_SCHEMA,
                json_schema={"type": "object", "additionalProperties": True},
            )
            if response_format == "json"
            else None
        ),
    )
    inference = InferenceRequest(
        provider=request.provider,
        model=request.model,
        messages=messages,
        parameters=parameters,
        request_id=request.request_id or new_request_id(),
    )
    attempts = 0
    schema_dropped = False
    while True:
        try:
            response = await context.inference.infer(inference)
            break
        except InferenceError as exc:
            if (
                response_format == "json"
                and not schema_dropped
                and (
                    "capability" in exc.message.lower()
                    or "does not support" in exc.message.lower()
                )
            ):
                # Some chat providers cannot constrain a response to a JSON
                # schema. Keep the package portable: ask again without the
                # schema and let the prompt and the parser do the work.
                schema_dropped = True
                parameters = GenerationParameters(max_tokens=max_tokens)
                inference = InferenceRequest(
                    provider=request.provider,
                    model=request.model,
                    messages=messages,
                    parameters=parameters,
                    request_id=inference.request_id,
                )
                continue
            delay = exc.retry_after_seconds
            if exc.retryable and attempts < 2 and (delay is None or delay <= 60):
                # A rate limit is a provider pause, not a bad package. Wait for
                # the provider's own delay, then try the same step up to twice.
                attempts += 1
                await asyncio.sleep(min(delay if delay is not None else 15.0, 60.0))
                continue
            return _failed(exc.message)
        except Exception as exc:  # noqa: BLE001 - provider failures are step failures
            return _failed(f"Step '{request.step_id}' could not call inference: {exc}")

    if response.finish_reason not in (FinishReason.STOP, FinishReason.UNKNOWN):
        return _failed(
            "The model stopped at the token limit."
            if response.finish_reason is FinishReason.LENGTH
            else f"The model ended with finish reason {response.finish_reason.value}."
        )

    provider = response.provider_id
    model = response.model_id
    request_id = response.request_id

    if response_format == "text":
        text = (response.output.text or "").strip()
        if not text:
            return _failed("The model returned empty text.", provider=provider)
        return _succeeded(
            request.output_name,
            text,
            provider=provider,
            model=model,
            request_id=request_id,
        )

    structured = response.output.structured
    if isinstance(structured, dict):
        return _succeeded(
            request.output_name,
            structured,
            provider=provider,
            model=model,
            request_id=request_id,
        )

    text = (response.output.text or "").strip()
    try:
        parsed = parse_json_object(text)
    except JsonObjectParseError as exc:
        return _failed(
            f"The model returned invalid JSON: {exc}",
            provider=provider,
        )
    return _succeeded(
        request.output_name,
        parsed,
        provider=provider,
        model=model,
        request_id=request_id,
    )


async def text_generate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    return await _text_step(request, context)


async def plan_generate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    return await _text_step(request, context)


async def text_review(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    return await _text_step(request, context)


async def template_render(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Fill a template from the step values without a provider."""
    template = request.configuration.get("template", "")
    if not template.strip():
        return _failed(f"Step '{request.step_id}' has no 'template' configuration.")
    try:
        text = _render(template, request).strip()
    except ValueError as exc:
        return _failed(str(exc))
    if not text:
        return _failed("The template renders to empty text.")
    return _succeeded(request.output_name, text)


def _optional_integer(request: WorkflowStepRequest, name: str) -> int | None:
    raw = request.configuration.get(name)
    if raw is None or not str(raw).strip():
        return None
    return int(str(raw))


def _patterns(request: WorkflowStepRequest, name: str) -> list[re.Pattern[str]]:
    raw = request.configuration.get(name, "")
    return [re.compile(line.strip()) for line in raw.splitlines() if line.strip()]


async def text_validate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Check word counts and patterns on one text or every file in a set."""
    targets: list[tuple[str, str]] = []
    text = request.inputs.get("text")
    if isinstance(text, str) and text.strip():
        targets.append(("text", text))

    documents = request.inputs.get("documents")
    if documents is not None:
        files = documents.get("files") if isinstance(documents, dict) else None
        if not isinstance(files, list) or not files:
            return _failed("The document set needs a non-empty 'files' array.")
        for index, item in enumerate(files):
            if not isinstance(item, dict) or not isinstance(item.get("text"), str):
                return _failed(f"Document file {index} has no text.")
            targets.append((str(item.get("name") or f"file-{index + 1}"), item["text"]))

    if not targets:
        return _failed("Provide text or a document set to check.")

    try:
        min_words = _optional_integer(request, "minWords")
        max_words = _optional_integer(request, "maxWords")
        required = _patterns(request, "requiredPatterns")
        forbidden = _patterns(request, "forbiddenPatterns")
    except ValueError as exc:
        return _failed(f"The validation rules are invalid: {exc}")
    except re.error as exc:
        return _failed(f"The validation pattern is invalid: {exc}")

    if min_words is not None and min_words < 0:
        return _failed("minWords must not be negative.")
    if max_words is not None and max_words < 1:
        return _failed("maxWords must be at least 1.")
    if min_words is not None and max_words is not None and min_words > max_words:
        return _failed("minWords must not be greater than maxWords.")

    report: list[dict[str, Any]] = []
    failures: list[str] = []
    for name, value in targets:
        words = len(value.split())
        report.append({"name": name, "words": words})
        if min_words is not None and words < min_words:
            failures.append(f"{name}: {words} words, minimum {min_words}.")
        if max_words is not None and words > max_words:
            failures.append(f"{name}: {words} words, maximum {max_words}.")
        for pattern in required:
            if not pattern.search(value):
                failures.append(f"{name}: missing required pattern '{pattern.pattern}'.")
        for pattern in forbidden:
            match = pattern.search(value)
            if match:
                failures.append(
                    f"{name}: forbidden pattern '{pattern.pattern}' matched "
                    f"'{match.group(0)}'."
                )

    if failures:
        return _failed("Validation failed.", *failures)
    return _succeeded(request.output_name, {"files": report, "passed": True})


async def foreach_generate(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Run the text step once per item and return one result per item."""
    items = request.inputs.get("items")
    if isinstance(items, dict):
        items = items.get("items") or items.get("files")
    if not isinstance(items, list) or not items:
        return _failed("foreach.generate needs a non-empty items array.")

    results: list[dict[str, Any]] = []
    for index, item in enumerate(items):
        if not isinstance(item, dict):
            return _failed(f"Item {index} is not an object.")
        item_id = str(item.get("id") or item.get("name") or index)
        inputs: dict[str, Any] = {"item": item, "index": index}
        if request.inputs.get("context") is not None:
            inputs["context"] = request.inputs["context"]
        child = request.model_copy(
            update={
                "inputs": inputs,
                "output_name": "text",
                "request_id": None,
                "configuration": {**request.configuration, "format": "text"},
            }
        )
        result = await _text_step(child, context)
        if result.status != "succeeded":
            detail = result.diagnostics[0] if result.diagnostics else "unknown error"
            return _failed(f"Item '{item_id}' failed: {detail}")
        results.append({"id": item_id, "text": result.outputs.get("text", "")})

    return _succeeded(request.output_name, {"items": results})
