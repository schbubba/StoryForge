"""Live, per-model verification of an engine's optional capabilities.

A per-model adapter only advertises optional features for models the operator
has verified. This module performs that verification against a running engine
and returns evidence that can be archived and rerun after an upgrade. It never
enables a capability itself; it only reports what the engine did.
"""

from __future__ import annotations

import json
import time
from collections.abc import Awaitable, Callable, Mapping
from dataclasses import dataclass, field
from datetime import UTC, datetime
from typing import Any

import httpx

from ...contracts.capabilities import Capability
from ...contracts.exceptions import InferenceError
from ...integrations.routes import Routes
from .client import OpenAIHTTPClient

_CHECKED = (
    Capability.TOOL_CALLING,
    Capability.STOP_SEQUENCES,
    Capability.STRUCTURED_OUTPUT,
    Capability.MESSAGE_NAMES,
    Capability.LOGPROBS,
    Capability.REASONING,
)


@dataclass(frozen=True, slots=True)
class CapabilityEvidence:
    capability: str
    passed: bool
    detail: str


@dataclass(frozen=True, slots=True)
class ModelVerification:
    model_id: str
    engine_version: str
    checked_at: str
    results: tuple[CapabilityEvidence, ...] = field(default_factory=tuple)

    def as_dict(self) -> dict[str, Any]:
        return {
            "model_id": self.model_id,
            "engine_version": self.engine_version,
            "checked_at": self.checked_at,
            "results": [
                {
                    "capability": result.capability,
                    "passed": result.passed,
                    "detail": result.detail,
                }
                for result in self.results
            ],
        }


def _choice(body: dict[str, Any]) -> dict[str, Any]:
    choices = body.get("choices")
    if not isinstance(choices, list) or not choices:
        return {}
    return choices[0] if isinstance(choices[0], dict) else {}


def _message(body: dict[str, Any]) -> dict[str, Any]:
    message = _choice(body).get("message")
    return message if isinstance(message, dict) else {}


def _payload(model_id: str, prompt: str, **extra: Any) -> dict[str, Any]:
    payload: dict[str, Any] = {
        "model": model_id,
        "messages": [{"role": "user", "content": prompt}],
        "stream": False,
        "max_tokens": 96,
    }
    payload.update(extra)
    return payload


async def _tool_check(
    client: OpenAIHTTPClient, model_id: str
) -> CapabilityEvidence:
    body = await client.chat_completion(
        _payload(
            model_id,
            "Call the ping tool with value 'ok'. Do not answer in prose.",
            tools=[
                {
                    "type": "function",
                    "function": {
                        "name": "ping",
                        "description": "Return the supplied value.",
                        "parameters": {
                            "type": "object",
                            "properties": {"value": {"type": "string"}},
                            "required": ["value"],
                        },
                    },
                }
            ],
            tool_choice="auto",
        )
    )
    calls = _message(body).get("tool_calls")
    passed = isinstance(calls, list) and bool(calls)
    return CapabilityEvidence(
        Capability.TOOL_CALLING.value,
        passed,
        "engine returned a tool call" if passed else "engine returned no tool call",
    )


async def _stop_check(
    client: OpenAIHTTPClient, model_id: str
) -> CapabilityEvidence:
    body = await client.chat_completion(
        _payload(model_id, "Count upward forever: 1, 2, 3, ...", stop=["STOP"])
    )
    text = str(_message(body).get("content") or "")
    finish = str(_choice(body).get("finish_reason") or "")
    passed = "STOP" not in text and finish in {"stop", "length"}
    return CapabilityEvidence(
        Capability.STOP_SEQUENCES.value,
        passed,
        f"finish_reason={finish or 'missing'}; stop token "
        f"{'absent' if 'STOP' not in text else 'present'}",
    )


async def _structured_check(
    client: OpenAIHTTPClient, model_id: str
) -> CapabilityEvidence:
    body = await client.chat_completion(
        _payload(
            model_id,
            'Return exactly {"ok": true} and nothing else.',
            response_format={"type": "json_object"},
        )
    )
    text = str(_message(body).get("content") or "")
    try:
        parsed = json.loads(text)
        passed = isinstance(parsed, dict)
        detail = "engine returned a JSON object" if passed else "JSON was not an object"
    except json.JSONDecodeError:
        passed = False
        detail = "engine did not return parseable JSON"
    return CapabilityEvidence(Capability.STRUCTURED_OUTPUT.value, passed, detail)


async def _message_name_check(
    client: OpenAIHTTPClient, model_id: str
) -> CapabilityEvidence:
    body = await client.chat_completion(
        {
            "model": model_id,
            "messages": [
                {"role": "user", "name": "reviewer", "content": "Say ready."}
            ],
            "stream": False,
            "max_tokens": 24,
        }
    )
    text = str(_message(body).get("content") or "")
    passed = bool(text.strip())
    return CapabilityEvidence(
        Capability.MESSAGE_NAMES.value,
        passed,
        "engine accepted a named message" if passed else "engine returned no content",
    )


async def _logprob_check(
    client: OpenAIHTTPClient, model_id: str
) -> CapabilityEvidence:
    body = await client.chat_completion(
        _payload(model_id, "Say hello.", logprobs=True, top_logprobs=2)
    )
    logprobs = _choice(body).get("logprobs")
    content = logprobs.get("content") if isinstance(logprobs, dict) else None
    passed = isinstance(content, list) and bool(content)
    return CapabilityEvidence(
        Capability.LOGPROBS.value,
        passed,
        "engine returned token log probabilities"
        if passed
        else "engine returned no token log probabilities",
    )


async def _reasoning_check(
    client: OpenAIHTTPClient, model_id: str
) -> CapabilityEvidence:
    body = await client.chat_completion(
        _payload(model_id, "Think briefly, then answer: 2 + 2?")
    )
    message = _message(body)
    passed = isinstance(
        message.get("reasoning_content") or message.get("reasoning"), str
    )
    return CapabilityEvidence(
        Capability.REASONING.value,
        passed,
        "engine returned separate reasoning content"
        if passed
        else "engine returned no separate reasoning content",
    )


_CHECKS: dict[str, Callable[[OpenAIHTTPClient, str], Awaitable[CapabilityEvidence]]] = {
    Capability.TOOL_CALLING.value: _tool_check,
    Capability.STOP_SEQUENCES.value: _stop_check,
    Capability.STRUCTURED_OUTPUT.value: _structured_check,
    Capability.MESSAGE_NAMES.value: _message_name_check,
    Capability.LOGPROBS.value: _logprob_check,
    Capability.REASONING.value: _reasoning_check,
}


async def verify_model(
    client: OpenAIHTTPClient,
    model_id: str,
    *,
    engine_version: str = "unknown",
    capabilities: tuple[Capability, ...] = _CHECKED,
) -> ModelVerification:
    """Run each requested check and record a pass/fail tied to model and engine."""
    results: list[CapabilityEvidence] = []
    for capability in capabilities:
        check = _CHECKS.get(capability.value)
        if check is None:
            results.append(
                CapabilityEvidence(
                    capability.value, False, "no live check is implemented"
                )
            )
            continue
        try:
            results.append(await check(client, model_id))
        except InferenceError as exc:
            results.append(
                CapabilityEvidence(
                    capability.value,
                    False,
                    f"check failed: {getattr(exc, 'code', 'error')}: {exc.message}",
                )
            )
        except Exception as exc:  # noqa: BLE001 - evidence must survive bad engines
            results.append(
                CapabilityEvidence(
                    capability.value, False, f"check failed: {type(exc).__name__}"
                )
            )
    return ModelVerification(
        model_id=model_id,
        engine_version=engine_version,
        checked_at=datetime.now(UTC).isoformat(),
        results=tuple(results),
    )


@dataclass(frozen=True, slots=True)
class EndpointCheck:
    """The raw answer to one health request: status, latency and body text."""

    status_code: int
    latency_ms: float
    text: str = ""


async def check_endpoint(
    *,
    base_url: str,
    api_key: str | None = None,
    headers: Mapping[str, str] | None = None,
    routes: Routes,
    provider_id: str,
    provider_name: str,
    health_timeout: float = 10.0,
    connect_timeout: float = 5.0,
    verify_tls: bool = True,
    transport: httpx.AsyncBaseTransport | None = None,
) -> EndpointCheck:
    """Send the definition's health route once and return the raw status.

    This is the adapter's own request path, so a verification test uses the
    protocol, credentials and route the provider will use at work. It does not
    map the answer: the caller decides what counts as a pass. A transport
    failure raises the usual provider timeout or unavailable error.
    """
    client = OpenAIHTTPClient(
        base_url=base_url,
        # Headers supplied by the adapter carry their own credential, so the
        # shared client must not add a bearer token beside them.
        api_key=None if headers is not None else api_key,
        extra_headers=headers,
        chat_path=routes.chat,
        models_path=routes.models,
        health_path=routes.health,
        health_timeout=health_timeout,
        connect_timeout=connect_timeout,
        verify_tls=verify_tls,
        provider_id=provider_id,
        provider_name=provider_name,
        transport=transport,
    )
    started = time.perf_counter()
    try:
        result = await client.health()
    finally:
        await client.aclose()
    return EndpointCheck(
        status_code=result.status_code,
        latency_ms=round((time.perf_counter() - started) * 1000, 2),
        text=result.text,
    )


__all__ = [
    "CapabilityEvidence",
    "EndpointCheck",
    "ModelVerification",
    "check_endpoint",
    "verify_model",
]
