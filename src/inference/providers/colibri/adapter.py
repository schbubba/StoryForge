"""Colibri provider adapter.

Colibri owns its model process, its scheduler and its KV cache. This adapter
therefore never loads or unloads models and never duplicates generation logic; it
discovers models and capabilities over HTTP and translates between the common
contracts and Colibri's OpenAI-compatible API.
"""

from __future__ import annotations

import fnmatch
import json
import time
import uuid
from collections.abc import AsyncIterator, Sequence
from typing import Any

from ...configuration.settings import ColibriSettings, ServiceSettings
from ...contracts.capabilities import (
    Capability,
    ModelCapabilities,
    ProviderCapabilities,
)
from ...contracts.exceptions import (
    CapabilityNotSupportedError,
    ProviderExecutionError,
    ProviderProtocolError,
    ProviderUnavailableError,
)
from ...contracts.models import (
    FinishReason,
    HealthReport,
    HealthStatus,
    Locality,
    ModelInfo,
    ModelState,
    ProviderInfo,
    ProviderStatus,
    ToolCall,
    Usage,
)
from ...contracts.requests import InferenceRequest
from ...contracts.responses import (
    InferenceOutput,
    InferenceResponse,
    StreamChunk,
    TokenAlternative,
    TokenLogprob,
)
from ...monitoring.logging import get_logger
from ..base import InferenceProvider, require_request_supported
from .client import COLIBRI_BASE_URL_ENV, ColibriHTTPClient

logger = get_logger(__name__)

_FINISH_REASONS = {
    "stop": FinishReason.STOP,
    "length": FinishReason.LENGTH,
    "tool_calls": FinishReason.TOOL_CALLS,
    "content_filter": FinishReason.CONTENT_FILTER,
}

_NO_TOOL_NOTE = (
    "Tool calling is enabled per model with INFERENCE_COLIBRI_TOOL_CAPABLE_MODELS; "
    "the engine must support it (GLM, Kimi K3, Qwen3.x, DeepSeek V4, MiMo)."
)


def _map_finish(reason: str | None) -> FinishReason | None:
    if reason is None:
        return None
    return _FINISH_REASONS.get(reason, FinishReason.UNKNOWN)


def _parse_logprobs(payload: Any) -> list[TokenLogprob]:
    """Parse OpenAI-style content logprobs, bounded and never guessing."""
    if not isinstance(payload, dict):
        return []
    content = payload.get("content")
    if not isinstance(content, list):
        return []
    tokens: list[TokenLogprob] = []
    for entry in content[:64]:
        if not isinstance(entry, dict):
            continue
        token = entry.get("token")
        logprob = entry.get("logprob")
        if not isinstance(token, str) or not isinstance(logprob, (int, float)):
            continue
        alternatives: list[TokenAlternative] = []
        for alternative in (entry.get("top_logprobs") or [])[:8]:
            if not isinstance(alternative, dict):
                continue
            alt_token = alternative.get("token")
            alt_logprob = alternative.get("logprob")
            if isinstance(alt_token, str) and isinstance(alt_logprob, (int, float)):
                alternatives.append(
                    TokenAlternative(token=alt_token[:256], logprob=float(alt_logprob))
                )
        tokens.append(
            TokenLogprob(
                token=token[:256], logprob=float(logprob), top_logprobs=alternatives
            )
        )
    return tokens


def _reasoning_text(message: dict[str, Any]) -> str | None:
    for key in ("reasoning_content", "reasoning"):
        value = message.get(key)
        if isinstance(value, str) and value:
            return value[:32768]
    return None


def _bounded_keys(payload: Any, limit: int = 20) -> list[str]:
    """Sorted object keys, bounded so a noisy body cannot flood diagnostics."""
    if not isinstance(payload, dict):
        return []
    return sorted(str(key) for key in payload)[:limit]


def _error_text(value: Any, limit: int = 512) -> str:
    """A bounded string form of an upstream error value of any JSON shape."""
    if isinstance(value, dict):
        value = value.get("message") or value
    if not isinstance(value, str):
        try:
            value = json.dumps(value, default=str, ensure_ascii=False)
        except (TypeError, ValueError):
            value = str(value)
    return value.strip()[:limit] or "no error message"


def _parse_usage(payload: Any) -> Usage | None:
    if not isinstance(payload, dict):
        return None
    try:
        return Usage(
            prompt_tokens=int(payload.get("prompt_tokens") or 0),
            completion_tokens=int(payload.get("completion_tokens") or 0),
            total_tokens=int(payload.get("total_tokens") or 0),
        )
    except (TypeError, ValueError):
        return None


class ColibriProvider(InferenceProvider):
    provider_id = "colibri"
    description = "HTTP adapter for the external Colibri (coli serve) inference engine."
    transport = "http"

    def __init__(
        self,
        settings: ColibriSettings,
        client: ColibriHTTPClient | None = None,
        *,
        provider_id: str = "colibri",
    ) -> None:
        self.provider_id = provider_id
        self._settings = settings
        self._locality = settings.locality
        self.display_name = settings.display_name
        self._client = client or ColibriHTTPClient(
            base_url=settings.base_url,
            api_key=settings.api_key,
            timeout=settings.request_timeout_seconds,
            connect_timeout=settings.connect_timeout_seconds,
            health_timeout=settings.health_timeout_seconds,
            discovery_timeout=settings.discovery_timeout_seconds,
            verify_tls=settings.verify_tls,
        )
        self._server_version: str | None = None
        #: Capabilities from the most recent successful discovery. Nothing is
        #: claimed before the first model list; an empty list clears them.
        self._model_capabilities: set[str] = set()
        super().__init__()

    # -- identity ----------------------------------------------------------
    @property
    def version(self) -> str:
        return self._server_version or "external"

    @property
    def locality(self) -> Locality:
        return self._locality

    def capabilities(self) -> ProviderCapabilities:
        return ProviderCapabilities(
            values=sorted(self._model_capabilities),
            discovers_models=True,
            reports_hardware=False,
            manages_model_lifecycle=False,
            max_concurrency=1,
            notes=[
                "Colibri serves one model per process; this service cannot load or unload it.",
                "Structured output, when enabled for a model, covers JSON object responses; "
                "json_schema is not verified and is rejected with a capability error.",
                "Token penalties are refused by Colibri and rejected locally.",
                "Seed control and top_k are not honoured by Colibri and are "
                "rejected locally instead of being silently dropped.",
                "Unadvertised capabilities are rejected, never silently ignored.",
                "Provider-level capability values follow the latest successful "
                "model discovery, so nothing is claimed before the first list "
                "and an empty list clears them.",
                "Reasoning content and token log probabilities are enabled per model "
                "and returned only when requested.",
                _NO_TOOL_NOTE,
            ],
        )

    # -- health ------------------------------------------------------------
    async def health(self) -> HealthReport:
        started = time.perf_counter()
        if not self._client.configured:
            return HealthReport(
                status=HealthStatus.UNHEALTHY,
                message="Colibri endpoint is not configured",
                latency_ms=round((time.perf_counter() - started) * 1000, 2),
                details={"environment_variable": COLIBRI_BASE_URL_ENV},
            )
        try:
            result = await self._client.health()
        except Exception as exc:  # noqa: BLE001 - health must report, not raise
            logger.warning(
                "Colibri health probe failed",
                extra={
                    "provider_id": self.provider_id,
                    "base_url": self._client.base_url,
                    "error": type(exc).__name__,
                    "error_message": getattr(exc, "message", str(exc)),
                },
            )
            timed_out = getattr(exc, "code", None) == "provider_timeout"
            return HealthReport(
                status=HealthStatus.UNHEALTHY,
                message=(
                    "Colibri health check timed out"
                    if timed_out
                    else "Colibri health check failed"
                ),
                latency_ms=round((time.perf_counter() - started) * 1000, 2),
                details={},
            )

        latency = round((time.perf_counter() - started) * 1000, 2)
        body = result.body if isinstance(result.body, dict) else {}
        if result.status_code == 200:
            self._server_version = str(body.get("version")) if body.get("version") else None
            logger.debug(
                "Colibri health check succeeded",
                extra={
                    "provider_id": self.provider_id,
                    "base_url": self._client.base_url,
                    "server": body,
                },
            )
            return HealthReport(
                status=HealthStatus.HEALTHY,
                message="Colibri server is responding",
                latency_ms=latency,
                details={},
            )
        if result.status_code == 503:
            state = body.get("status") or "unavailable"
            logger.warning(
                "Colibri health check reported degraded",
                extra={
                    "provider_id": self.provider_id,
                    "base_url": self._client.base_url,
                    "server": body,
                },
            )
            public_state = "restarting" if state == "restarting" else "unavailable"
            return HealthReport(
                status=HealthStatus.DEGRADED,
                message=f"Colibri engine is {public_state}",
                latency_ms=latency,
                details={},
            )
        if result.status_code in (401, 403):
            logger.warning(
                "Colibri health check rejected this service's credentials",
                extra={
                    "provider_id": self.provider_id,
                    "base_url": self._client.base_url,
                    "status_code": result.status_code,
                },
            )
            return HealthReport(
                status=HealthStatus.UNHEALTHY,
                message="Colibri rejected this service's credentials",
                latency_ms=latency,
                details={"status_code": result.status_code},
            )
        logger.warning(
            "Colibri health check failed",
            extra={
                "provider_id": self.provider_id,
                "base_url": self._client.base_url,
                "status_code": result.status_code,
                "server": body,
            },
        )
        return HealthReport(
            status=HealthStatus.UNHEALTHY,
            message=f"Colibri health check returned HTTP {result.status_code}",
            latency_ms=latency,
            details={},
        )

    async def is_available(self) -> bool:
        return (await self.health()).is_available

    # -- models ------------------------------------------------------------
    async def discover_models(self) -> Sequence[ModelInfo]:
        # Clear before the request: a failed refresh must not leave capabilities
        # from an older model set advertised.
        self._model_capabilities.clear()
        if not self._client.configured:
            raise ProviderUnavailableError(
                "Colibri endpoint is not configured",
                provider_id=self.provider_id,
                details={"environment_variable": COLIBRI_BASE_URL_ENV},
            )
        entries = await self._client.list_models()
        models = [self._to_model_info(entry) for entry in entries]
        # Replace, rather than accumulate: a model disappearing from the server
        # must also remove its capabilities from the provider description.
        self._model_capabilities = {
            value for model in models for value in model.capabilities.values
        }
        logger.debug(
            "Discovered Colibri models",
            extra={"count": len(models), "models": [model.model_id for model in models]},
        )
        return models

    @staticmethod
    def _enabled(model_id: str, patterns: Sequence[str]) -> bool:
        """Whether an optional feature was verified for this model."""
        return any(fnmatch.fnmatch(model_id, pattern) for pattern in patterns)

    def _tools_enabled(self, model_id: str) -> bool:
        return self._enabled(model_id, self._settings.tool_capable_models)

    def _to_model_info(self, entry: dict[str, Any]) -> ModelInfo:
        model_id = str(entry.get("id") or "").strip()
        if not model_id:
            raise ProviderProtocolError(
                "Colibri returned a model without an 'id'",
                provider_id=self.provider_id,
                details={"entry_keys": sorted(entry)},
            )
        tools = self._tools_enabled(model_id)
        structured_output = self._enabled(
            model_id, self._settings.structured_output_capable_models
        )
        notes = [
            "Model lifecycle is owned by the Colibri process, not this service.",
            "Optional engine features are claimed only for models enabled by "
            "configuration, never for every model.",
        ]
        if structured_output:
            notes.append(
                "JSON object responses enabled by configuration; json_schema is rejected."
            )
        if tools:
            notes.append("Tool calling enabled by configuration for this model.")
        # Only what every Colibri model can do is unconditional. Stop sequences,
        # JSON object output and message names depend on the engine build and the
        # chat template, so each is opt-in per model.
        values = {
            Capability.TEXT_GENERATION.value,
            Capability.CHAT.value,
            Capability.STREAMING.value,
        }
        if self._enabled(model_id, self._settings.stop_sequence_capable_models):
            values.add(Capability.STOP_SEQUENCES.value)
        if structured_output:
            values.add(Capability.STRUCTURED_OUTPUT.value)
        if self._enabled(model_id, self._settings.message_name_capable_models):
            values.add(Capability.MESSAGE_NAMES.value)
        if tools:
            values.add(Capability.TOOL_CALLING.value)
        if self._enabled(model_id, self._settings.reasoning_capable_models):
            values.add(Capability.REASONING.value)
            notes.append("Separate reasoning content enabled by configuration.")
        if self._enabled(model_id, self._settings.logprob_capable_models):
            values.add(Capability.LOGPROBS.value)
            notes.append("Token log probabilities enabled by configuration.")
        capabilities = ModelCapabilities(values=sorted(values), notes=notes)
        context_window = entry.get("context_length") or entry.get("max_model_len")
        max_output = entry.get("max_tokens")
        known = {
            "id",
            "object",
            "created",
            "owned_by",
            "context_length",
            "max_model_len",
            "max_tokens",
        }
        return ModelInfo(
            model_id=model_id,
            provider_id=self.provider_id,
            display_name=str(entry.get("name") or model_id),
            family=str(entry["owned_by"]) if entry.get("owned_by") else None,
            state=ModelState.UNMANAGED,
            capabilities=capabilities,
            context_window=(
                int(context_window)
                if isinstance(context_window, (int, float))
                else None
            ),
            max_output_tokens=int(max_output) if isinstance(max_output, (int, float)) else None,
            format="gguf-or-native",
            metadata={
                "engine": "colibri",
                "owned_by": entry.get("owned_by"),
                "created": entry.get("created"),
                "raw": {key: value for key, value in entry.items() if key not in known},
            },
        )

    # -- lifecycle ---------------------------------------------------------
    async def load_model(self, model_id: str, options: Any = None) -> ModelInfo:
        raise CapabilityNotSupportedError(
            "Colibri owns its model process; start 'coli serve' with the model you want",
            provider_id=self.provider_id,
            model_id=model_id,
        )

    async def unload_model(self, model_id: str) -> None:
        raise CapabilityNotSupportedError(
            "Colibri owns its model process; this service cannot unload it",
            provider_id=self.provider_id,
            model_id=model_id,
        )

    # -- inference ---------------------------------------------------------
    async def infer(self, request: InferenceRequest, model: ModelInfo) -> InferenceResponse:
        self._check_request_supported(model, request)
        payload = self._payload(request, model, stream=False)
        started = time.perf_counter()
        body = await self._client.chat_completion(payload)
        return self._normalise(body, request, model, started)

    async def stream(
        self, request: InferenceRequest, model: ModelInfo
    ) -> AsyncIterator[StreamChunk]:
        if not model.capabilities.supports(Capability.STREAMING):
            raise CapabilityNotSupportedError(
                "This Colibri model does not support streaming",
                provider_id=self.provider_id,
                model_id=model.model_id,
            )
        self._check_request_supported(model, request, streaming=True)
        payload = self._payload(request, model, stream=True)

        index = 0
        async for frame in self._client.stream_chat_completion(payload):
            # Any non-null error frame is an error, whatever its JSON shape: an
            # ignored string or list error would end the stream as a success.
            error = frame.get("error")
            if error is not None:
                raise ProviderExecutionError(
                    f"Colibri reported an in-stream error: {_error_text(error)}",
                    provider_id=self.provider_id,
                    model_id=model.model_id,
                    details={
                        "upstream_code": (
                            error.get("code") if isinstance(error, dict) else None
                        ),
                        "in_stream": True,
                    },
                )
            choices = frame.get("choices")
            usage = _parse_usage(frame.get("usage"))
            # Absent or null choices are heartbeats and usage-only frames; any
            # other non-list value is a frame this adapter cannot interpret.
            if choices is not None and not isinstance(choices, list):
                raise ProviderProtocolError(
                    "Colibri streamed 'choices' that is not a list",
                    provider_id=self.provider_id,
                    model_id=model.model_id,
                    details={
                        "frame_keys": _bounded_keys(frame),
                        "choices_type": type(choices).__name__,
                    },
                )
            if not choices:
                if usage is not None:
                    yield StreamChunk(index=index, usage=usage)
                continue
            for choice in choices:
                if not isinstance(choice, dict):
                    # Skipping it would end the stream with no content and no
                    # error, which callers cannot tell from a real completion.
                    raise ProviderProtocolError(
                        "Colibri streamed a choice that is not an object",
                        provider_id=self.provider_id,
                        model_id=model.model_id,
                        details={
                            "frame_keys": _bounded_keys(frame),
                            "choice_type": type(choice).__name__,
                        },
                    )
                delta = choice.get("delta")
                if delta is not None and not isinstance(delta, dict):
                    raise ProviderProtocolError(
                        "Colibri streamed a delta that is not an object",
                        provider_id=self.provider_id,
                        model_id=model.model_id,
                        details={
                            "frame_keys": _bounded_keys(frame),
                            "delta_type": type(delta).__name__,
                        },
                    )
                content = delta.get("content") if isinstance(delta, dict) else None
                if content is not None and not isinstance(content, str):
                    raise ProviderProtocolError(
                        "Colibri streamed delta content that is not text",
                        provider_id=self.provider_id,
                        model_id=model.model_id,
                        details={
                            "frame_keys": _bounded_keys(frame),
                            "content_type": type(content).__name__,
                        },
                    )
                reasoning = (
                    _reasoning_text(delta)
                    if isinstance(delta, dict) and request.parameters.include_reasoning
                    else None
                )
                logprobs = (
                    _parse_logprobs(choice.get("logprobs"))
                    if request.parameters.include_logprobs
                    else []
                )
                finish = _map_finish(choice.get("finish_reason"))
                if content:
                    yield StreamChunk(delta=content, index=index)
                    index += 1
                if reasoning:
                    yield StreamChunk(reasoning_delta=reasoning, index=index)
                    index += 1
                if logprobs:
                    yield StreamChunk(logprobs=logprobs, index=index)
                    index += 1
                if finish is not None or usage is not None:
                    yield StreamChunk(index=index, finish_reason=finish, usage=usage)

    def _check_request_supported(
        self, model: ModelInfo, request: InferenceRequest, *, streaming: bool = False
    ) -> None:
        require_request_supported(model, request, streaming=streaming)
        response_format = request.parameters.response_format
        if response_format is not None and response_format.type.value == "json_schema":
            raise CapabilityNotSupportedError(
                "Colibri does not verify json_schema responses; use json_object and validate "
                "the result yourself",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"supported_response_formats": ["text", "json_object"]},
            )

    def _payload(
        self, request: InferenceRequest, model: ModelInfo, *, stream: bool
    ) -> dict[str, Any]:
        parameters = request.parameters
        payload: dict[str, Any] = {
            "model": model.model_id,
            "messages": [self._message_payload(message) for message in request.messages],
            "stream": stream,
        }
        if parameters.temperature is not None:
            payload["temperature"] = parameters.temperature
        if parameters.top_p is not None:
            payload["top_p"] = parameters.top_p
        if parameters.max_tokens is not None:
            payload["max_tokens"] = parameters.max_tokens
        if parameters.stop:
            payload["stop"] = parameters.stop
        if parameters.response_format is not None:
            response_format: dict[str, Any] = {"type": parameters.response_format.type.value}
            if parameters.response_format.json_schema is not None:
                response_format["json_schema"] = parameters.response_format.json_schema
            payload["response_format"] = response_format
        if parameters.tools:
            payload["tools"] = [
                {"type": "function", "function": tool.model_dump(mode="json", exclude_none=True)}
                for tool in parameters.tools
            ]
            payload["tool_choice"] = parameters.tool_choice.value
        if parameters.include_logprobs:
            payload["logprobs"] = True
            if parameters.top_logprobs:
                payload["top_logprobs"] = parameters.top_logprobs
        if stream:
            payload["stream_options"] = {"include_usage": True}
        return payload

    @staticmethod
    def _message_payload(message: Any) -> dict[str, Any]:
        """Build an OpenAI-shaped message without empty optional fields."""
        payload: dict[str, Any] = {"role": message.role.value}
        if message.content is not None:
            payload["content"] = message.content
        if message.name:
            payload["name"] = message.name
        if message.tool_call_id:
            payload["tool_call_id"] = message.tool_call_id
        if message.tool_calls:
            payload["tool_calls"] = [
                {
                    "id": call.id,
                    "type": "function",
                    "function": {
                        "name": call.name,
                        "arguments": json.dumps(call.arguments),
                    },
                }
                for call in message.tool_calls
            ]
        return payload

    def _normalise(
        self,
        body: dict[str, Any],
        request: InferenceRequest,
        model: ModelInfo,
        started: float,
    ) -> InferenceResponse:
        # A 200 carrying an engine error must not be reported as a completion.
        error = body.get("error")
        if error is not None:
            raise ProviderExecutionError(
                f"Colibri reported an error with the completion: {_error_text(error)}",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={
                    "upstream_code": (
                        error.get("code") if isinstance(error, dict) else None
                    )
                },
            )
        choices = body.get("choices")
        if not isinstance(choices, list) or not choices:
            raise ProviderProtocolError(
                "Colibri returned no choices",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"response_keys": _bounded_keys(body)},
            )
        choice = choices[0]
        if not isinstance(choice, dict):
            raise ProviderProtocolError(
                "Colibri returned a choice that is not an object",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={
                    "response_keys": _bounded_keys(body),
                    "choice_type": type(choice).__name__,
                },
            )
        message = choice.get("message")
        if not isinstance(message, dict):
            raise ProviderProtocolError(
                "Colibri returned a choice without an object 'message'",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={
                    "response_keys": _bounded_keys(body),
                    "choice_keys": _bounded_keys(choice),
                },
            )
        raw_content = message.get("content")
        if raw_content is not None and not isinstance(raw_content, str):
            raise ProviderProtocolError(
                "Colibri returned message content that is not text",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={
                    "response_keys": _bounded_keys(body),
                    "content_type": type(raw_content).__name__,
                },
            )
        # null content is structural: a tool-call-only reply has no text.
        text = raw_content or ""
        raw_tool_calls = message.get("tool_calls")
        if raw_tool_calls is not None and not isinstance(raw_tool_calls, list):
            raise ProviderProtocolError(
                "Colibri returned 'tool_calls' that is not a list",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={
                    "response_keys": _bounded_keys(body),
                    "tool_calls_type": type(raw_tool_calls).__name__,
                },
            )
        tool_calls = [
            self._parse_tool_call(item)
            for item in (raw_tool_calls or [])
            if isinstance(item, dict)
        ]
        if not text and not tool_calls:
            # Nothing to return: reporting this as a successful empty
            # completion would let protocol loss look like a real draft.
            raise ProviderProtocolError(
                "Colibri returned a reply with neither text nor tool calls",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={
                    "response_keys": _bounded_keys(body),
                    "choice_keys": _bounded_keys(choice),
                    "finish_reason_raw": choice.get("finish_reason"),
                },
            )
        structured = None
        wants_json = (
            request.parameters.response_format is not None
            and request.parameters.response_format.type.value == "json_object"
        )
        if wants_json:
            structured = self._structured_output(text, model, choice)

        finish = _map_finish(choice.get("finish_reason")) or FinishReason.UNKNOWN
        usage = _parse_usage(body.get("usage")) or Usage()
        metadata: dict[str, Any] = {
            "engine": "colibri",
            "finish_reason_raw": choice.get("finish_reason"),
            "usage_reported_by_provider": body.get("usage") is not None,
        }
        reasoning = (
            _reasoning_text(message)
            if request.parameters.include_reasoning
            else None
        )
        logprobs = (
            _parse_logprobs(choice.get("logprobs"))
            if request.parameters.include_logprobs
            else None
        )
        if reasoning is not None:
            metadata["reasoning_surfaced"] = True
        if logprobs:
            metadata["logprobs_surfaced"] = len(logprobs)

        return InferenceResponse(
            request_id=request.request_id,
            provider_id=self.provider_id,
            model_id=model.model_id,
            output=InferenceOutput(
                text=text,
                structured=structured,
                tool_calls=tool_calls,
                reasoning=reasoning,
                logprobs=logprobs,
            ),
            finish_reason=finish,
            usage=usage,
            latency_ms=round((time.perf_counter() - started) * 1000, 2),
            metadata=metadata,
        )

    def _structured_output(
        self, text: str, model: ModelInfo, choice: dict[str, Any]
    ) -> dict[str, Any]:
        """Return the parsed JSON object, or fail instead of dropping it."""
        details = {"finish_reason_raw": choice.get("finish_reason")}
        if not text.strip():
            raise ProviderProtocolError(
                "Colibri returned no JSON object for a json_object request",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details=details,
            )
        try:
            parsed = json.loads(text)
        except json.JSONDecodeError as exc:
            raise ProviderProtocolError(
                "Colibri returned text that is not valid JSON for a json_object request",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details=details,
                cause=exc,
            ) from exc
        if not isinstance(parsed, dict):
            raise ProviderProtocolError(
                "Colibri returned JSON that is not an object for a json_object request",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={**details, "json_type": type(parsed).__name__},
            )
        return parsed

    @staticmethod
    def _parse_tool_call(item: dict[str, Any]) -> ToolCall:
        function = item.get("function") if isinstance(item.get("function"), dict) else {}
        raw_arguments = function.get("arguments")
        arguments: dict[str, Any] = {}
        unparsed: str | None = None
        if isinstance(raw_arguments, dict):
            arguments = raw_arguments
        elif isinstance(raw_arguments, str) and raw_arguments.strip():
            try:
                parsed = json.loads(raw_arguments)
                arguments = parsed if isinstance(parsed, dict) else {"value": parsed}
            except json.JSONDecodeError:
                unparsed = raw_arguments
        return ToolCall(
            id=str(item.get("id") or f"call_{uuid.uuid4().hex[:12]}"),
            name=str(function.get("name") or "unknown"),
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
        logger.debug(
            "Describing Colibri provider",
            extra={"provider_id": self.provider_id, "base_url": self._client.base_url},
        )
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
        await self._client.aclose()


def create_colibri_provider(settings: ServiceSettings) -> ColibriProvider | None:
    if not settings.colibri.enabled:
        logger.info("Colibri provider disabled by configuration")
        return None
    return ColibriProvider(settings.colibri)
