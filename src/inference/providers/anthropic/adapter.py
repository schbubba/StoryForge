"""The Anthropic Messages API provider adapter.

The definition names this adapter ``anthropic``. It sends the Messages API
contract, discovers models from the model list and maps replies into the common
inference contract. It does not load or unload models: the provider owns them.

What this adapter claims, and why:

- text, chat and streaming are the core of the Messages API;
- tool definitions, tool-use replies and tool results are part of it, in a
  non-streaming request, because the shared contract refuses stream and tools
  together;
- stop sequences and ``top_k`` are native request fields;
- structured output, seed, token penalties, token log probabilities, message
  names and separate reasoning text are not advertised; a request that needs
  one is rejected instead of being silently changed;
- model lifecycle stays with the provider.

Anthropic sends the system prompt as one top-level field, not as a message, and
represents tool traffic as content blocks. That translation stays here.
"""

from __future__ import annotations

import json
import time
import uuid
from collections.abc import AsyncIterator, Callable, Sequence
from typing import Any

from ...configuration.settings import AnthropicSettings
from ...contracts.capabilities import (
    Capability,
    ModelCapabilities,
    ProviderCapabilities,
)
from ...contracts.exceptions import (
    CapabilityNotSupportedError,
    InvalidRequestError,
    ProviderExecutionError,
    ProviderProtocolError,
    ProviderUnavailableError,
)
from ...contracts.models import (
    ChatMessage,
    FinishReason,
    GenerationParameters,
    HealthReport,
    HealthStatus,
    Locality,
    MessageRole,
    ModelInfo,
    ModelState,
    ProviderInfo,
    ProviderStatus,
    ToolCall,
    Usage,
)
from ...contracts.requests import InferenceRequest
from ...contracts.responses import InferenceOutput, InferenceResponse, StreamChunk
from ...integrations.routes import Routes
from ...monitoring.logging import get_logger
from ..base import InferenceProvider, require_request_supported
from .client import AnthropicHTTPClient

logger = get_logger(__name__)

_FINISH_REASONS = {
    "end_turn": FinishReason.STOP,
    "stop_sequence": FinishReason.STOP,
    "max_tokens": FinishReason.LENGTH,
    "tool_use": FinishReason.TOOL_CALLS,
    "refusal": FinishReason.CONTENT_FILTER,
}

#: The Messages API accepts at most four stop sequences.
_MAX_STOP_SEQUENCES = 4

#: Every Messages API model speaks this much of the contract. A model that
#: rejects one of them returns its own error, which is surfaced.
_CAPABILITIES = frozenset(
    {
        Capability.TEXT_GENERATION.value,
        Capability.CHAT.value,
        Capability.STREAMING.value,
        Capability.TOOL_CALLING.value,
        Capability.STOP_SEQUENCES.value,
        Capability.TOP_K.value,
    }
)

def _map_finish(reason: str | None) -> FinishReason | None:
    if reason is None:
        return None
    return _FINISH_REASONS.get(reason, FinishReason.UNKNOWN)


def _bounded_keys(payload: Any, limit: int = 20) -> list[str]:
    if not isinstance(payload, dict):
        return []
    return sorted(str(key) for key in payload)[:limit]


def _error_text(value: Any, limit: int = 512) -> str:
    if isinstance(value, dict):
        value = value.get("message") or value
    return str(value).strip()[:limit] or "no error message"


def _parse_usage(payload: Any) -> Usage | None:
    """Anthropic reports input and output tokens separately."""
    if not isinstance(payload, dict):
        return None
    try:
        return Usage(
            prompt_tokens=int(payload.get("input_tokens") or 0),
            completion_tokens=int(payload.get("output_tokens") or 0),
        )
    except (TypeError, ValueError):
        return None


class AnthropicProvider(InferenceProvider):
    provider_id = "anthropic"
    description = "Anthropic Messages API adapter."
    transport = "http"

    def __init__(
        self,
        settings: AnthropicSettings,
        client: AnthropicHTTPClient | None = None,
        *,
        provider_id: str | None = None,
        routes: Routes,
        api_key_provider: Callable[[], str | None] | None = None,
    ) -> None:
        self._settings = settings
        self._api_key_provider = api_key_provider
        if provider_id:
            self.provider_id = provider_id
        self.display_name = settings.display_name or self.provider_id
        if client is None and settings.base_url:
            client = AnthropicHTTPClient(
                base_url=settings.base_url,
                api_key=settings.api_key,
                api_key_provider=api_key_provider,
                messages_path=routes.chat,
                models_path=routes.models,
                health_path=routes.health,
                api_version=settings.api_version,
                timeout=settings.request_timeout_seconds,
                connect_timeout=settings.connect_timeout_seconds,
                health_timeout=settings.health_timeout_seconds,
                discovery_timeout=settings.discovery_timeout_seconds,
                verify_tls=settings.verify_tls,
                provider_id=self.provider_id,
                provider_name=self.display_name,
            )
        self._client = client
        super().__init__()

    # -- identity ----------------------------------------------------------
    @property
    def version(self) -> str:
        return "external"

    @property
    def locality(self) -> Locality:
        return self._settings.locality or Locality.UNKNOWN

    def capabilities(self) -> ProviderCapabilities:
        return ProviderCapabilities(
            values=sorted(_CAPABILITIES),
            discovers_models=True,
            reports_hardware=False,
            manages_model_lifecycle=False,
            max_concurrency=self._settings.max_concurrency,
            notes=[
                "The provider owns its models; this service does not load or "
                "unload them.",
                "Structured output, seed, token penalties, token log "
                "probabilities, message names and reasoning text are not "
                "advertised; a request that needs one is rejected.",
                "Tool calls work in a non-streaming request; the service "
                "refuses stream and tools together.",
                "Capability values are the contract this adapter implements; "
                "the model list reports no per-model features.",
            ],
        )

    def _current_settings(self) -> AnthropicSettings:
        if self._api_key_provider is None:
            return self._settings
        return self._settings.model_copy(
            update={"api_key": self._api_key_provider()}
        )

    def _configuration_problem(self) -> tuple[str, dict[str, str]] | None:
        problem = self._current_settings().configuration_problem()
        if problem is None:
            return None
        text, variable = problem
        return f"{self.display_name} {text}", {"setting": variable}

    # -- health ------------------------------------------------------------
    async def health(self) -> HealthReport:
        started = time.perf_counter()
        problem = self._configuration_problem()
        if problem is not None:
            message, details = problem
            return HealthReport(
                status=HealthStatus.UNHEALTHY,
                message=message,
                latency_ms=round((time.perf_counter() - started) * 1000, 2),
                details=details,
            )
        try:
            result = await self._client.health()
        except Exception as exc:  # noqa: BLE001 - health must report, not raise
            logger.warning(
                "Provider health probe failed",
                extra={
                    "provider_id": self.provider_id,
                    "error": type(exc).__name__,
                    "error_message": getattr(exc, "message", str(exc)),
                },
            )
            timed_out = getattr(exc, "code", None) == "provider_timeout"
            return HealthReport(
                status=HealthStatus.UNHEALTHY,
                message=(
                    f"{self.display_name} health check timed out"
                    if timed_out
                    else f"{self.display_name} health check failed"
                ),
                latency_ms=round((time.perf_counter() - started) * 1000, 2),
                details={},
            )
        latency = round((time.perf_counter() - started) * 1000, 2)
        if result.status_code == 200:
            return HealthReport(
                status=HealthStatus.HEALTHY,
                message=f"{self.display_name} is responding",
                latency_ms=latency,
                details={},
            )
        if result.status_code in (401, 403):
            return HealthReport(
                status=HealthStatus.UNHEALTHY,
                message=f"{self.display_name} rejected this service's credentials",
                latency_ms=latency,
                details={"status_code": result.status_code},
            )
        if result.status_code == 429:
            return HealthReport(
                status=HealthStatus.DEGRADED,
                message=f"{self.display_name} is rate limited",
                latency_ms=latency,
                details={"status_code": result.status_code},
            )
        return HealthReport(
            status=HealthStatus.UNHEALTHY,
            message=(
                f"{self.display_name} health check returned HTTP {result.status_code}"
            ),
            latency_ms=latency,
            details={"status_code": result.status_code},
        )

    # -- models ------------------------------------------------------------
    async def discover_models(self) -> Sequence[ModelInfo]:
        problem = self._configuration_problem()
        if problem is not None:
            message, details = problem
            raise ProviderUnavailableError(
                message, provider_id=self.provider_id, details=details
            )
        entries = await self._client.list_models()
        models = [self._to_model_info(entry) for entry in entries]
        logger.debug(
            "Discovered models",
            extra={
                "provider_id": self.provider_id,
                "count": len(models),
                "models": [model.model_id for model in models],
            },
        )
        return models

    def _to_model_info(self, entry: dict[str, Any]) -> ModelInfo:
        model_id = str(entry.get("id") or "").strip()
        if not model_id:
            raise ProviderProtocolError(
                f"{self.display_name} returned a model without an 'id'",
                provider_id=self.provider_id,
                details={"entry_keys": sorted(entry)},
            )
        # The model list reports identity only: no per-model features and no
        # context window. Claiming either would be a guess.
        return ModelInfo(
            model_id=model_id,
            provider_id=self.provider_id,
            display_name=str(entry.get("display_name") or model_id),
            family="anthropic",
            state=ModelState.UNMANAGED,
            capabilities=ModelCapabilities(
                values=sorted(_CAPABILITIES),
                notes=[
                    "Model lifecycle is owned by the provider.",
                    "The model list reports no per-model features; this entry "
                    "repeats the contract this adapter implements.",
                ],
            ),
            format="provider-managed",
            metadata={
                "engine": self.provider_id,
                "created_at": entry.get("created_at"),
                "type": entry.get("type"),
                "raw": {
                    key: value
                    for key, value in entry.items()
                    if key not in {"id", "display_name", "created_at", "type"}
                },
            },
        )

    # -- inference ---------------------------------------------------------
    async def infer(
        self, request: InferenceRequest, model: ModelInfo
    ) -> InferenceResponse:
        self._check_request_supported(model, request, streaming=False)
        problem = self._configuration_problem()
        if problem is not None:
            message, details = problem
            raise ProviderUnavailableError(
                message,
                provider_id=self.provider_id,
                model_id=model.model_id,
                details=details,
            )
        payload = self._payload(request, model, stream=False)
        if self._client is None:
            raise ProviderUnavailableError(
                f"{self.display_name} is not configured",
                provider_id=self.provider_id,
                model_id=model.model_id,
            )
        started = time.perf_counter()
        body = await self._client.messages(payload)
        return self._normalise(body, request, model, started)

    async def stream(
        self, request: InferenceRequest, model: ModelInfo
    ) -> AsyncIterator[StreamChunk]:
        if not model.capabilities.supports(Capability.STREAMING):
            raise CapabilityNotSupportedError(
                f"This {self.display_name} model does not support streaming",
                provider_id=self.provider_id,
                model_id=model.model_id,
            )
        self._check_request_supported(model, request, streaming=True)
        problem = self._configuration_problem()
        if problem is not None:
            message, details = problem
            raise ProviderUnavailableError(
                message,
                provider_id=self.provider_id,
                model_id=model.model_id,
                details=details,
            )
        payload = self._payload(request, model, stream=True)
        if self._client is None:
            raise ProviderUnavailableError(
                f"{self.display_name} is not configured",
                provider_id=self.provider_id,
                model_id=model.model_id,
            )

        index = 0
        prompt_tokens = 0
        async for frame in self._client.stream_messages(payload):
            event = frame.get("type")
            if event == "ping":
                continue
            if event == "error":
                raise ProviderExecutionError(
                    f"{self.display_name} reported an in-stream error: "
                    f"{_error_text(frame.get('error'))}",
                    provider_id=self.provider_id,
                    model_id=model.model_id,
                    details={"in_stream": True},
                )
            if event == "message_start":
                message = frame.get("message")
                usage = _parse_usage(
                    message.get("usage") if isinstance(message, dict) else None
                )
                if usage is not None:
                    prompt_tokens = usage.prompt_tokens
                continue
            if event == "content_block_start":
                block = frame.get("content_block")
                if not isinstance(block, dict) or block.get("type") != "text":
                    # Streaming tools are refused before this point, and no
                    # other block type is enabled, so this is a frame the
                    # adapter cannot honour.
                    raise ProviderProtocolError(
                        f"{self.display_name} streamed a block this adapter "
                        "cannot map",
                        provider_id=self.provider_id,
                        model_id=model.model_id,
                        details={
                            "frame_type": event,
                            "block_type": (
                                block.get("type") if isinstance(block, dict) else None
                            ),
                        },
                    )
                continue
            if event == "content_block_delta":
                delta = frame.get("delta")
                if not isinstance(delta, dict) or delta.get("type") != "text_delta":
                    raise ProviderProtocolError(
                        f"{self.display_name} streamed a delta this adapter "
                        "cannot map",
                        provider_id=self.provider_id,
                        model_id=model.model_id,
                        details={
                            "frame_type": event,
                            "delta_type": (
                                delta.get("type") if isinstance(delta, dict) else None
                            ),
                        },
                    )
                text = delta.get("text")
                if text is not None and not isinstance(text, str):
                    raise ProviderProtocolError(
                        f"{self.display_name} streamed delta text that is not text",
                        provider_id=self.provider_id,
                        model_id=model.model_id,
                        details={"text_type": type(text).__name__},
                    )
                if text:
                    yield StreamChunk(delta=text, index=index)
                    index += 1
                continue
            if event == "content_block_stop":
                continue
            if event == "message_delta":
                delta = frame.get("delta")
                usage = _parse_usage(frame.get("usage"))
                finish = _map_finish(
                    delta.get("stop_reason") if isinstance(delta, dict) else None
                )
                if usage is not None and prompt_tokens:
                    usage = Usage(
                        prompt_tokens=prompt_tokens,
                        completion_tokens=usage.completion_tokens,
                    )
                if finish is not None or usage is not None:
                    yield StreamChunk(
                        index=index, finish_reason=finish, usage=usage
                    )
                continue
            if event == "message_stop":
                return
            raise ProviderProtocolError(
                f"{self.display_name} streamed an event this adapter cannot map",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"frame_type": event, "frame_keys": _bounded_keys(frame)},
            )

        raise ProviderProtocolError(
            f"{self.display_name} stream ended without message_stop",
            provider_id=self.provider_id,
            model_id=model.model_id,
            details={"expected": "message_stop"},
        )

    def _check_request_supported(
        self, model: ModelInfo, request: InferenceRequest, *, streaming: bool
    ) -> None:
        # ``require_request_supported`` owns the streaming rule, so it also
        # refuses stream and tools together for this adapter.
        require_request_supported(model, request, streaming=streaming)
        if not any(
            message.role is not MessageRole.SYSTEM for message in request.messages
        ):
            # Anthropic accepts a system prompt only beside a user turn.
            raise InvalidRequestError(
                f"{self.display_name} needs at least one non-system message",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"messages": len(request.messages)},
            )
        if len(request.parameters.stop) > _MAX_STOP_SEQUENCES:
            raise InvalidRequestError(
                f"{self.display_name} accepts at most {_MAX_STOP_SEQUENCES} "
                "stop sequences",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"stop_sequences": len(request.parameters.stop)},
            )
        top_k = request.parameters.top_k
        if top_k is not None and top_k < 1:
            # The shared contract allows 0; the Messages API does not, and a
            # local rejection names the field instead of an upstream 400.
            raise InvalidRequestError(
                f"{self.display_name} needs top_k to be at least 1",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"top_k": top_k},
            )
        for index, message in enumerate(request.messages):
            if message.role is MessageRole.ASSISTANT and not (
                (message.content or "").strip() or message.tool_calls
            ):
                raise InvalidRequestError(
                    (
                        f"{self.display_name} cannot represent an assistant "
                        f"message with neither text nor tool calls (message "
                        f"{index})"
                    ),
                    provider_id=self.provider_id,
                    model_id=model.model_id,
                    details={"message_index": index},
                )

    def _payload(
        self, request: InferenceRequest, model: ModelInfo, *, stream: bool
    ) -> dict[str, Any]:
        parameters = request.parameters
        system_parts = [
            (message.content or "").strip()
            for message in request.messages
            if message.role is MessageRole.SYSTEM
        ]
        payload: dict[str, Any] = {
            "model": model.model_id,
            "messages": [
                self._message_payload(message)
                for message in request.messages
                if message.role is not MessageRole.SYSTEM
            ],
            # Anthropic requires a cap on every request.
            "max_tokens": parameters.max_tokens or self._settings.default_max_tokens,
            "stream": stream,
        }
        if system_parts:
            payload["system"] = "\n\n".join(system_parts)
        if parameters.temperature is not None:
            payload["temperature"] = parameters.temperature
        if parameters.top_p is not None:
            payload["top_p"] = parameters.top_p
        if parameters.top_k is not None:
            payload["top_k"] = parameters.top_k
        if parameters.stop:
            payload["stop_sequences"] = parameters.stop
        if parameters.tools:
            payload["tools"] = [
                {
                    "name": tool.name,
                    "description": tool.description or "",
                    "input_schema": tool.parameters,
                }
                for tool in parameters.tools
            ]
            payload["tool_choice"] = self._tool_choice(parameters)
        return payload

    @staticmethod
    def _tool_choice(parameters: GenerationParameters) -> dict[str, Any]:
        if parameters.tool_choice.value == "required":
            return {"type": "any"}
        return {"type": "auto"}

    @staticmethod
    def _message_payload(message: ChatMessage) -> dict[str, Any]:
        if message.role is MessageRole.TOOL:
            return {
                "role": "user",
                "content": [
                    {
                        "type": "tool_result",
                        "tool_use_id": message.tool_call_id,
                        # Sent exactly as the caller wrote it: an invented
                        # placeholder would reach the model as real output.
                        "content": message.content or "",
                    }
                ],
            }
        if message.role is MessageRole.ASSISTANT:
            blocks: list[dict[str, Any]] = []
            if (message.content or "").strip():
                blocks.append({"type": "text", "text": message.content})
            blocks.extend(
                {
                    "type": "tool_use",
                    "id": call.id,
                    "name": call.name,
                    "input": call.arguments,
                }
                for call in message.tool_calls
            )
            return {"role": "assistant", "content": blocks}
        return {"role": "user", "content": message.content or ""}

    def _normalise(
        self,
        body: dict[str, Any],
        request: InferenceRequest,
        model: ModelInfo,
        started: float,
    ) -> InferenceResponse:
        # A 200 carrying an error must not be reported as a completion.
        if body.get("error") is not None:
            raise ProviderExecutionError(
                f"{self.display_name} reported an error with the reply: "
                f"{_error_text(body.get('error'))}",
                provider_id=self.provider_id,
                model_id=model.model_id,
            )
        if body.get("type") not in (None, "message", "error"):
            raise ProviderProtocolError(
                f"{self.display_name} returned an unexpected reply type",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"response_type": body.get("type")},
            )
        content = body.get("content")
        if not isinstance(content, list):
            raise ProviderProtocolError(
                f"{self.display_name} returned no content blocks",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"response_keys": _bounded_keys(body)},
            )
        text_parts: list[str] = []
        tool_calls: list[ToolCall] = []
        for block in content:
            if not isinstance(block, dict):
                raise ProviderProtocolError(
                    f"{self.display_name} returned a content block that is not "
                    "an object",
                    provider_id=self.provider_id,
                    model_id=model.model_id,
                    details={"response_keys": _bounded_keys(body)},
                )
            kind = block.get("type")
            if kind == "text":
                value = block.get("text")
                if not isinstance(value, str):
                    raise ProviderProtocolError(
                        f"{self.display_name} returned a text block without text",
                        provider_id=self.provider_id,
                        model_id=model.model_id,
                        details={"block_keys": _bounded_keys(block)},
                    )
                text_parts.append(value)
            elif kind == "tool_use":
                tool_calls.append(self._tool_call(block))
            else:
                # Reasoning and other block types are not advertised, so a
                # reply that carries one is not silently reduced to its text.
                raise ProviderProtocolError(
                    f"{self.display_name} returned a content block this adapter "
                    "cannot map",
                    provider_id=self.provider_id,
                    model_id=model.model_id,
                    details={"block_type": kind},
                )

        finish = _map_finish(body.get("stop_reason")) or FinishReason.UNKNOWN
        text = "".join(text_parts)
        if (
            not text
            and not tool_calls
            and finish not in (FinishReason.LENGTH, FinishReason.CONTENT_FILTER)
        ):
            raise ProviderProtocolError(
                f"{self.display_name} returned a reply with neither text nor "
                "tool calls",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={
                    "response_keys": _bounded_keys(body),
                    "stop_reason_raw": body.get("stop_reason"),
                },
            )

        usage = _parse_usage(body.get("usage")) or Usage()
        return InferenceResponse(
            request_id=request.request_id,
            provider_id=self.provider_id,
            model_id=model.model_id,
            output=InferenceOutput(text=text, tool_calls=tool_calls),
            finish_reason=finish,
            usage=usage,
            latency_ms=round((time.perf_counter() - started) * 1000, 2),
            metadata={
                "engine": self.provider_id,
                "stop_reason_raw": body.get("stop_reason"),
                "usage_reported_by_provider": body.get("usage") is not None,
                "upstream_model": body.get("model"),
            },
        )

    @staticmethod
    def _tool_call(block: dict[str, Any]) -> ToolCall:
        """One ``tool_use`` block, keeping arguments this adapter cannot parse.

        Anthropic documents ``input`` as an object. A proxy may return the
        arguments as a JSON string instead, and dropping that would lose the
        call silently, so it is parsed, or kept in ``raw_arguments``.
        """
        raw = block.get("input")
        arguments: dict[str, Any] = {}
        unparsed: str | None = None
        if isinstance(raw, dict):
            arguments = raw
        elif isinstance(raw, str) and raw.strip():
            try:
                parsed = json.loads(raw)
            except json.JSONDecodeError:
                unparsed = raw
            else:
                if isinstance(parsed, dict):
                    arguments = parsed
                else:
                    unparsed = raw
        elif raw is not None:
            try:
                unparsed = json.dumps(raw, ensure_ascii=False)
            except (TypeError, ValueError):
                unparsed = str(raw)
        return ToolCall(
            id=str(block.get("id") or f"call_{uuid.uuid4().hex[:12]}"),
            name=str(block.get("name") or "unknown"),
            arguments=arguments,
            raw_arguments=unparsed,
        )

    async def describe(self, *, health: HealthReport | None = None) -> ProviderInfo:
        health = health or await self.health()
        status = {
            HealthStatus.HEALTHY: ProviderStatus.AVAILABLE,
            HealthStatus.DEGRADED: ProviderStatus.DEGRADED,
            HealthStatus.UNHEALTHY: ProviderStatus.UNAVAILABLE,
        }.get(health.status, ProviderStatus.UNKNOWN)
        return ProviderInfo(
            provider_id=self.provider_id,
            display_name=self.display_name,
            version=self.version,
            transport=self.transport,
            locality=self.locality,
            status=status,
            description=self.description,
            capabilities=self.capabilities(),
            health=health,
        )

    async def shutdown(self) -> None:
        if self._client is not None:
            await self._client.aclose()
