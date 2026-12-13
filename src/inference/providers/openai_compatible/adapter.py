"""The OpenAI-compatible provider adapter.

The definition names this adapter ``openai-compatible``. It speaks the
documented chat contract, discovers models from the model list and maps replies
into the common inference contract. It does not load or unload models: the
provider owns them.

The adapter is shared by a hosted API and a local engine. What differs between
them is settings, never a branch on a provider id:

- ``per_model_capabilities`` decides whether every model speaks the whole chat
  contract (a hosted API) or only the base set plus the features its pattern
  list matches (an engine with several builds);
- ``max_tokens_field``, ``json_schema_supported`` and ``degraded_on_503`` are
  wire facts about the server;
- ``excluded_model_patterns`` hides catalogue entries this contract cannot use.

What this adapter claims, and why:

- tools, structured output, stop sequences, seed, token penalties and token log
  probabilities are part of the OpenAI chat contract;
- reasoning text is not returned by the chat API, so it is not advertised
  unless a per-model pattern says a model returns it;
- ``top_k`` is not an OpenAI parameter and message names are not verified, so
  neither is advertised;
- model lifecycle stays with the provider.
"""

from __future__ import annotations

import fnmatch
import json
import time
import uuid
from collections.abc import AsyncIterator, Sequence
from typing import Any

from ...configuration.settings import OpenAISettings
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
from ...integrations.routes import Routes
from ...monitoring.logging import get_logger
from ..base import InferenceProvider, require_request_supported
from .client import OpenAIHTTPClient

logger = get_logger(__name__)

_FINISH_REASONS = {
    "stop": FinishReason.STOP,
    "length": FinishReason.LENGTH,
    "tool_calls": FinishReason.TOOL_CALLS,
    "content_filter": FinishReason.CONTENT_FILTER,
}

#: Every model behind a hosted endpoint speaks this much of the chat contract.
#: A model that rejects one of them returns its own error, which is surfaced.
_CONTRACT_CAPABILITIES = frozenset(
    {
        Capability.TEXT_GENERATION.value,
        Capability.CHAT.value,
        Capability.STREAMING.value,
        Capability.TOOL_CALLING.value,
        Capability.STRUCTURED_OUTPUT.value,
        Capability.STOP_SEQUENCES.value,
        Capability.SEED.value,
        Capability.PENALTIES.value,
        Capability.LOGPROBS.value,
    }
)

#: What every model behind a per-model engine can do, unconditionally.
_BASE_CAPABILITIES = frozenset(
    {
        Capability.TEXT_GENERATION.value,
        Capability.CHAT.value,
        Capability.STREAMING.value,
    }
)

#: Optional features a per-model engine may or may not carry, each gated by the
#: settings field that lists the models verified for it.
_OPTIONAL_CAPABILITIES = (
    (Capability.TOOL_CALLING, "tool_capable_models"),
    (Capability.STOP_SEQUENCES, "stop_sequence_capable_models"),
    (Capability.STRUCTURED_OUTPUT, "structured_output_capable_models"),
    (Capability.MESSAGE_NAMES, "message_name_capable_models"),
    (Capability.REASONING, "reasoning_capable_models"),
    (Capability.LOGPROBS, "logprob_capable_models"),
)

#: The model list reports no per-model features, so every entry repeats this
#: claim. One constant keeps the model and provider notes from drifting apart.
_PROVIDER_WIDE_NOTE = (
    "The model list reports no per-model features, so every entry repeats the "
    "provider-wide chat-contract claim. That is not a per-model probe."
)


def _map_finish(reason: str | None) -> FinishReason | None:
    if reason is None:
        return None
    return _FINISH_REASONS.get(reason, FinishReason.UNKNOWN)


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


def _json_object(text: str) -> dict[str, Any] | None:
    """Parse a JSON object, ignoring a code fence or light prose around it."""
    candidates = [text.strip()]
    if candidates[0].startswith("```"):
        fenced = candidates[0].split("\n", 1)[1] if "\n" in candidates[0] else ""
        if fenced.rstrip().endswith("```"):
            fenced = fenced.rstrip()[:-3]
        candidates.append(fenced.strip())
    start = text.find("{")
    end = text.rfind("}")
    if start != -1 and end > start:
        candidates.append(text[start : end + 1])
    for candidate in candidates:
        if not candidate:
            continue
        try:
            parsed = json.loads(candidate)
        except json.JSONDecodeError:
            continue
        if isinstance(parsed, dict):
            return parsed
    return None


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
    """Separate reasoning content, if the engine returned any."""
    for key in ("reasoning_content", "reasoning"):
        value = message.get(key)
        if isinstance(value, str) and value:
            return value[:32768]
    return None


class OpenAICompatibleProvider(InferenceProvider):
    provider_id = "openai"
    description = "OpenAI-compatible chat-completions adapter."
    transport = "http"

    def __init__(
        self,
        settings: OpenAISettings,
        client: OpenAIHTTPClient | None = None,
        *,
        provider_id: str | None = None,
        routes: Routes,
    ) -> None:
        self._settings = settings
        if provider_id:
            self.provider_id = provider_id
        # The definition supplies the name; a direct construction with no name
        # still needs one for descriptors and diagnostics.
        self.display_name = settings.display_name or self.provider_id
        if client is None and settings.base_url and settings.configured:
            client = OpenAIHTTPClient(
                base_url=settings.base_url,
                api_key=settings.api_key,
                chat_path=routes.chat,
                models_path=routes.models,
                health_path=routes.health,
                timeout=settings.request_timeout_seconds,
                connect_timeout=settings.connect_timeout_seconds,
                health_timeout=settings.health_timeout_seconds,
                discovery_timeout=settings.discovery_timeout_seconds,
                verify_tls=settings.verify_tls,
                provider_id=self.provider_id,
                provider_name=self.display_name,
            )
        self._client = client
        self._server_version: str | None = None
        #: Claimed capabilities follow the latest successful discovery. Nothing
        #: is claimed before the first model list; an empty list clears them.
        self._model_capabilities: set[str] = set()
        super().__init__()

    # -- identity ----------------------------------------------------------
    @property
    def version(self) -> str:
        return self._server_version or "external"

    @property
    def locality(self) -> Locality:
        # Registration always supplies the resolved locality; a direct
        # construction that states none is unknown, never guessed.
        return self._settings.locality or Locality.UNKNOWN

    def capabilities(self) -> ProviderCapabilities:
        return ProviderCapabilities(
            values=sorted(self._model_capabilities),
            discovers_models=True,
            reports_hardware=False,
            manages_model_lifecycle=False,
            max_concurrency=self._settings.max_concurrency,
            notes=self._provider_notes(),
        )

    def _provider_notes(self) -> list[str]:
        name = self.display_name
        if not self._settings.per_model_capabilities:
            return [
                "The provider owns its models; this service does not load or unload them.",
                "Model-list entries that are not chat models are hidden by "
                "excluded_model_patterns.",
                "Reasoning text is not returned by the chat API and is rejected.",
                "top_k and message names are not advertised; a request that "
                "needs them is rejected instead of being silently changed.",
                "Tool calling, structured output, stop sequences, seed, token "
                "penalties and token log probabilities follow the OpenAI chat "
                "contract; a model that rejects one returns its own error.",
                _PROVIDER_WIDE_NOTE,
                "Provider-level capabilities follow the latest successful model "
                "discovery, so nothing is claimed before the first list.",
            ]
        notes = [
            f"{name} owns its model process; this service cannot load or unload a model.",
            "Optional engine features are claimed only for models enabled by "
            "configuration, never for every model.",
            "Model lifecycle is owned by the server, not this service.",
            "Unadvertised capabilities are rejected, never silently ignored.",
            "Provider-level capability values follow the latest successful "
            "model discovery, so nothing is claimed before the first list "
            "and an empty list clears them.",
        ]
        if not self._settings.json_schema_supported:
            notes.append(
                "Structured output, when enabled for a model, covers JSON object "
                "responses; json_schema is not verified and is rejected with a "
                "capability error."
            )
        return notes

    def _configuration_problem(self) -> tuple[str, dict[str, str]] | None:
        """The unconfigured message and details, rendered once."""
        problem = self._settings.configuration_problem()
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
        body = result.body if isinstance(result.body, dict) else {}
        if result.status_code == 200:
            if body.get("version"):
                self._server_version = str(body["version"])
            return HealthReport(
                status=HealthStatus.HEALTHY,
                message=f"{self.display_name} is responding",
                latency_ms=latency,
                details={},
            )
        if result.status_code == 503 and self._settings.degraded_on_503 is True:
            state = body.get("status") or "unavailable"
            public_state = "restarting" if state == "restarting" else "unavailable"
            return HealthReport(
                status=HealthStatus.DEGRADED,
                message=f"{self.display_name} engine is {public_state}",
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
        # Keep the previous set until a new discovery succeeds. Clearing first
        # made a failed refresh contradict the model cache the registry keeps.
        problem = self._configuration_problem()
        if problem is not None:
            message, details = problem
            raise ProviderUnavailableError(
                message, provider_id=self.provider_id, details=details
            )
        entries = await self._client.list_models()
        kept = [
            entry
            for entry in entries
            if not self._excluded(str(entry.get("id") or ""))
        ]
        if len(kept) != len(entries):
            logger.debug(
                "Hid non-chat models from the catalogue",
                extra={"hidden": len(entries) - len(kept)},
            )
        models = [self._to_model_info(entry) for entry in kept]
        # Replace, not accumulate: a model that disappears must remove its
        # capabilities from the provider description. An empty list claims none.
        self._model_capabilities = {
            value for model in models for value in model.capabilities.values
        }
        logger.debug(
            "Discovered models",
            extra={
                "provider_id": self.provider_id,
                "count": len(models),
                "models": [model.model_id for model in models],
            },
        )
        return models

    def _excluded(self, model_id: str) -> bool:
        return any(
            fnmatch.fnmatch(model_id, pattern)
            for pattern in (self._settings.excluded_model_patterns or ())
        )

    @staticmethod
    def _enabled(model_id: str, patterns: Sequence[str]) -> bool:
        """Whether an optional feature was verified for this model."""
        return any(fnmatch.fnmatch(model_id, pattern) for pattern in patterns)

    def _model_values(self, model_id: str) -> set[str]:
        """The capabilities one model claims, from the settings' profile."""
        if not self._settings.per_model_capabilities:
            return set(_CONTRACT_CAPABILITIES)
        values = set(_BASE_CAPABILITIES)
        for capability, setting in _OPTIONAL_CAPABILITIES:
            patterns = getattr(self._settings, setting)
            if self._enabled(model_id, patterns):
                values.add(capability.value)
        return values

    def _to_model_info(self, entry: dict[str, Any]) -> ModelInfo:
        model_id = str(entry.get("id") or "").strip()
        if not model_id:
            raise ProviderProtocolError(
                f"{self.display_name} returned a model without an 'id'",
                provider_id=self.provider_id,
                details={"entry_keys": sorted(entry)},
            )
        values = self._model_values(model_id)
        notes: list[str] = []
        if self._settings.per_model_capabilities:
            notes.append("Model lifecycle is owned by the engine process.")
            notes.append(
                "Optional engine features are claimed only for models enabled "
                "by configuration, never for every model."
            )
            if Capability.REASONING.value in values:
                notes.append("Separate reasoning content enabled by configuration.")
            if Capability.LOGPROBS.value in values:
                notes.append("Token log probabilities enabled by configuration.")
            if Capability.STRUCTURED_OUTPUT.value in values:
                notes.append(
                    "JSON object responses enabled by configuration; "
                    "json_schema is rejected."
                )
            if Capability.TOOL_CALLING.value in values:
                notes.append("Tool calling enabled by configuration for this model.")
        else:
            notes.extend(
                [
                    "Model lifecycle is owned by the provider.",
                    "Reasoning text is not returned by the chat API.",
                    _PROVIDER_WIDE_NOTE,
                ]
            )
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
            capabilities=ModelCapabilities(values=sorted(values), notes=notes),
            context_window=(
                int(context_window)
                if isinstance(context_window, (int, float))
                else None
            ),
            max_output_tokens=int(max_output) if isinstance(max_output, (int, float)) else None,
            format="provider-managed",
            metadata={
                "engine": self.provider_id,
                "owned_by": entry.get("owned_by"),
                "created": entry.get("created"),
                "raw": {key: value for key, value in entry.items() if key not in known},
            },
        )

    # -- inference ---------------------------------------------------------
    async def infer(self, request: InferenceRequest, model: ModelInfo) -> InferenceResponse:
        self._check_request_supported(model, request, streaming=False)
        payload = self._payload(request, model, stream=False)
        if self._client is None:
            raise ProviderUnavailableError(
                f"{self.display_name} is not configured",
                provider_id=self.provider_id,
                model_id=model.model_id,
            )
        started = time.perf_counter()
        body = await self._client.chat_completion(payload)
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
        payload = self._payload(request, model, stream=True)
        if self._client is None:
            raise ProviderUnavailableError(
                f"{self.display_name} is not configured",
                provider_id=self.provider_id,
                model_id=model.model_id,
            )

        index = 0
        async for frame in self._client.stream_chat_completion(payload):
            # Any non-null error frame is an error, whatever its JSON shape: an
            # ignored string or list error would end the stream as a success.
            error = frame.get("error")
            if error is not None:
                raise ProviderExecutionError(
                    f"{self.display_name} reported an in-stream error: {_error_text(error)}",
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
                    f"{self.display_name} streamed 'choices' that is not a list",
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
                        f"{self.display_name} streamed a choice that is not an object",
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
                        f"{self.display_name} streamed a delta that is not an object",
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
                        f"{self.display_name} streamed delta content that is not text",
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
        if (
            response_format is not None
            and response_format.type.value == "json_schema"
            and self._settings.json_schema_supported is False
        ):
            raise CapabilityNotSupportedError(
                f"{self.display_name} does not verify json_schema responses; use "
                "json_object and validate the result yourself",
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
            field = self._settings.max_tokens_field
            if field is None:
                raise CapabilityNotSupportedError(
                    f"{self.display_name} has no output token field configured"
                )
            payload[field] = parameters.max_tokens
        if parameters.stop:
            payload["stop"] = parameters.stop
        if parameters.seed is not None:
            payload["seed"] = parameters.seed
        if parameters.presence_penalty is not None:
            payload["presence_penalty"] = parameters.presence_penalty
        if parameters.frequency_penalty is not None:
            payload["frequency_penalty"] = parameters.frequency_penalty
        if parameters.response_format is not None:
            response_format: dict[str, Any] = {
                "type": parameters.response_format.type.value
            }
            if parameters.response_format.json_schema is not None:
                response_format["json_schema"] = self._json_schema(
                    parameters.response_format.json_schema
                )
            payload["response_format"] = response_format
        if parameters.tools:
            payload["tools"] = [
                {
                    "type": "function",
                    "function": tool.model_dump(mode="json", exclude_none=True),
                }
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
    def _json_schema(schema: dict[str, Any]) -> dict[str, Any]:
        """Wrap a bare schema in the envelope OpenAI requires.

        The shared contract carries the schema object itself; OpenAI expects it
        under ``json_schema`` with a name. An envelope that already has one is
        passed through unchanged.
        """
        if isinstance(schema.get("schema"), dict):
            return schema
        return {"name": "response", "schema": schema}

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
                f"{self.display_name} reported an error with the completion: "
                f"{_error_text(error)}",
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
                f"{self.display_name} returned no choices",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"response_keys": _bounded_keys(body)},
            )
        choice = choices[0]
        if not isinstance(choice, dict):
            raise ProviderProtocolError(
                f"{self.display_name} returned a choice that is not an object",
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
                f"{self.display_name} returned a choice without an object 'message'",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={
                    "response_keys": _bounded_keys(body),
                    "choice_keys": _bounded_keys(choice),
                },
            )
        refusal = message.get("refusal")
        if isinstance(refusal, str) and refusal.strip():
            # A refusal is a real answer, not an empty completion. The shared
            # contract has no refusal field, so it is surfaced as an error.
            raise ProviderExecutionError(
                f"{self.display_name} declined the request: {refusal.strip()[:512]}",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"refusal": True},
            )
        raw_content = message.get("content")
        if raw_content is not None and not isinstance(raw_content, str):
            raise ProviderProtocolError(
                f"{self.display_name} returned message content that is not text",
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
                f"{self.display_name} returned 'tool_calls' that is not a list",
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
        finish = _map_finish(choice.get("finish_reason")) or FinishReason.UNKNOWN
        # A token cap, or a provider-side content filter, can stop the model
        # before it writes any text. Both are normal completions with their own
        # finish_reason, not a broken reply.
        if (
            not text
            and not tool_calls
            and finish not in (FinishReason.LENGTH, FinishReason.CONTENT_FILTER)
        ):
            # Nothing to return: reporting this as a successful empty
            # completion would let protocol loss look like a real draft.
            raise ProviderProtocolError(
                f"{self.display_name} returned a reply with neither text nor tool calls",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={
                    "response_keys": _bounded_keys(body),
                    "choice_keys": _bounded_keys(choice),
                    "finish_reason_raw": choice.get("finish_reason"),
                },
            )

        structured = None
        response_format = request.parameters.response_format
        wants_json = (
            response_format is not None
            and response_format.type.value in ("json_object", "json_schema")
        )
        if wants_json:
            structured = self._structured_output(text, model, choice)

        usage = _parse_usage(body.get("usage")) or Usage()
        metadata: dict[str, Any] = {
            "engine": self.provider_id,
            "finish_reason_raw": choice.get("finish_reason"),
            "usage_reported_by_provider": body.get("usage") is not None,
        }
        reasoning = (
            _reasoning_text(message) if request.parameters.include_reasoning else None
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
                f"{self.display_name} returned no JSON object for a "
                "structured-output request",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details=details,
            )
        parsed = _json_object(text)
        if parsed is None:
            raise ProviderProtocolError(
                f"{self.display_name} returned text that is not valid JSON for a "
                "structured-output request",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details=details,
            )
        if not isinstance(parsed, dict):
            raise ProviderProtocolError(
                f"{self.display_name} returned JSON that is not an object for a "
                "structured-output request",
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
