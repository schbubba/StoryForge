"""A deterministic provider used by the unit and integration suites.

It implements the real provider contract, including capability gating, so tests
exercise the same code paths as AirLLM and Colibri without either dependency.
"""

from __future__ import annotations

import asyncio
import json
from collections.abc import AsyncIterator, Callable, Sequence

from inference.contracts.capabilities import (
    Capability,
    ModelCapabilities,
    ProviderCapabilities,
)
from inference.contracts.exceptions import (
    CapabilityNotSupportedError,
    InvalidRequestError,
    ProviderUnavailableError,
)
from inference.contracts.models import (
    FinishReason,
    GenerationParameters,
    HealthReport,
    HealthStatus,
    ModelInfo,
    ModelState,
    ResourceInfo,
    ToolCall,
    Usage,
)
from inference.contracts.requests import InferenceRequest
from inference.contracts.responses import InferenceOutput, InferenceResponse, StreamChunk
from inference.providers.base import InferenceProvider, require_request_supported


def make_model(
    model_id: str = "mock-7b",
    provider_id: str = "mock",
    *,
    chat: bool = True,
    streaming: bool = True,
    structured_output: bool = False,
    tool_calling: bool = False,
    #: The mock has no sampling distribution, so penalties cannot be honoured.
    penalties: bool = False,
    stop_sequences: bool = True,
    state: ModelState = ModelState.LOADED,
    context_window: int = 8192,
    max_output_tokens: int = 128,
    memory_requirement_bytes: int | None = None,
    notes: Sequence[str] = (),
) -> ModelInfo:
    return ModelInfo(
        model_id=model_id,
        provider_id=provider_id,
        display_name=model_id,
        state=state,
        capabilities=ModelCapabilities(
            values=sorted(
                {
                    Capability.TEXT_GENERATION.value,
                    Capability.MODEL_LOADING.value,
                    *([Capability.CHAT.value] if chat else []),
                    *([Capability.STREAMING.value] if streaming else []),
                    *([Capability.STRUCTURED_OUTPUT.value] if structured_output else []),
                    *([Capability.TOOL_CALLING.value] if tool_calling else []),
                    *([Capability.STOP_SEQUENCES.value] if stop_sequences else []),
                    *([Capability.PENALTIES.value] if penalties else []),
                }
            ),
            notes=list(notes),
        ),
        context_window=context_window,
        max_output_tokens=max_output_tokens,
        memory_requirement_bytes=memory_requirement_bytes,
        metadata={"mock": True},
    )


def _word_count(text: str) -> int:
    return len([word for word in text.split(" ") if word])


class MockProvider(InferenceProvider):
    provider_id = "mock"
    display_name = "Mock Provider"
    description = "Deterministic in-process provider for tests."
    transport = "in-process"

    def __init__(
        self,
        *,
        provider_id: str = "mock",
        models: Sequence[ModelInfo] | None = None,
        healthy: bool = True,
        health_message: str | None = None,
        fail_with: BaseException | None = None,
        fail_stream_with: BaseException | None = None,
        respond: Callable[[InferenceRequest, ModelInfo], str] | None = None,
        token_delay: float = 0.0,
        load_on_demand: bool = True,
        resources: ResourceInfo | None = None,
    ) -> None:
        self.provider_id = provider_id
        self.display_name = f"Mock Provider ({provider_id})"
        self.description = "Deterministic in-process provider for tests."
        self.transport = "in-process"
        self._models = [
            model.model_copy(update={"provider_id": provider_id})
            for model in (models or [make_model(provider_id=provider_id)])
        ]
        self.healthy = healthy
        self.health_message = health_message
        self.fail_with = fail_with
        self.fail_stream_with = fail_stream_with
        self._respond = respond
        self._token_delay = token_delay
        self.load_on_demand = load_on_demand
        self._resources = resources

        self.loaded: set[str] = {
            model.model_id for model in self._models if model.state is ModelState.LOADED
        }
        self.discovery_calls = 0
        self.load_calls = 0
        self.unload_calls = 0
        self.startup_calls = 0
        self.shutdown_calls = 0
        super().__init__()

    @property
    def version(self) -> str:
        return "1.0.0-test"

    def capabilities(self) -> ProviderCapabilities:
        values: set[str] = set()
        for model in self._models:
            values.update(model.capabilities.values)
        return ProviderCapabilities(
            values=sorted(values),
            discovers_models=True,
            reports_hardware=self._resources is not None,
            manages_model_lifecycle=self.load_on_demand,
            max_concurrency=1,
        )

    async def health(self) -> HealthReport:
        return HealthReport(
            status=HealthStatus.HEALTHY if self.healthy else HealthStatus.UNHEALTHY,
            message=self.health_message
            or ("ready" if self.healthy else "mock provider is unhealthy"),
            details={"models": len(self._models), "loaded": sorted(self.loaded)},
        )

    async def discover_models(self) -> Sequence[ModelInfo]:
        self.discovery_calls += 1
        if not self.healthy:
            raise ProviderUnavailableError(
                self.health_message or "mock provider is unavailable",
                provider_id=self.provider_id,
            )
        return [
            model.model_copy(
                update={
                    "state": ModelState.LOADED
                    if model.model_id in self.loaded
                    else ModelState.NOT_LOADED
                }
            )
            for model in self._models
        ]

    async def load_model(self, model_id: str, options=None) -> ModelInfo:
        if not self.load_on_demand:
            raise CapabilityNotSupportedError(
                "mock provider does not load models", provider_id=self.provider_id
            )
        self._require(model_id)
        self.load_calls += 1
        self.loaded.add(model_id)
        return next(
            model.model_copy(update={"state": ModelState.LOADED})
            for model in self._models
            if model.model_id == model_id
        )

    async def unload_model(self, model_id: str) -> None:
        self.unload_calls += 1
        self.loaded.discard(model_id)

    def _require(self, model_id: str) -> ModelInfo:
        for model in self._models:
            if model.model_id == model_id:
                return model
        raise AssertionError(f"mock provider has no model {model_id!r}")

    def _text(self, request: InferenceRequest, model: ModelInfo) -> str:
        if self._respond is not None:
            text = self._respond(request, model)
        else:
            last = request.last_user_message
            content = last.content if last is not None else ""
            text = f"mock[{model.model_id}]: {content}"
        return self._honour_limits(text, request)

    @staticmethod
    def _require_greedy(parameters: GenerationParameters, model: ModelInfo) -> None:
        """The mock decodes greedily, so sampling controls cannot be honoured."""
        if parameters.temperature not in (None, 0.0) or parameters.top_p is not None:
            raise InvalidRequestError(
                "MockProvider decodes greedily; temperature and top_p cannot be honoured",
                provider_id=model.provider_id,
                model_id=model.model_id,
                details={
                    "temperature": parameters.temperature,
                    "top_p": parameters.top_p,
                },
            )

    @staticmethod
    def _honour_limits(text: str, request: InferenceRequest) -> str:
        """Apply the output controls this mock advertises (stop, max_tokens)."""
        for stop in request.parameters.stop:
            index = text.find(stop)
            if index >= 0:
                text = text[:index]
        max_tokens = request.parameters.max_tokens
        if max_tokens is not None:
            words = text.split(" ")
            if len(words) > max_tokens:
                text = " ".join(words[:max_tokens])
        return text

    async def infer(self, request: InferenceRequest, model: ModelInfo) -> InferenceResponse:
        if self.fail_with is not None:
            raise self.fail_with
        require_request_supported(model, request, streaming=False)
        self._require_greedy(request.parameters, model)
        self._require_structured_supported(model, request)
        if request.parameters.tools:
            tool = request.parameters.tools[0]
            return InferenceResponse(
                request_id=request.request_id,
                provider_id=self.provider_id,
                model_id=model.model_id,
                output=InferenceOutput(
                    tool_calls=[ToolCall(id="call_mock", name=tool.name, arguments={})]
                ),
                finish_reason=FinishReason.TOOL_CALLS,
                metadata={"mock": True},
            )

        text = self._text(request, model)
        structured = None
        response_format = request.parameters.response_format
        if (
            response_format is not None
            and response_format.type.value == "json_object"
        ):
            structured = {"mock_text": text}
            text = json.dumps(structured)
        return InferenceResponse(
            request_id=request.request_id,
            provider_id=self.provider_id,
            model_id=model.model_id,
            output=InferenceOutput(text=text, structured=structured),
            finish_reason=FinishReason.STOP,
            usage=Usage(
                prompt_tokens=_word_count(
                    " ".join(message.content or "" for message in request.messages)
                ),
                completion_tokens=_word_count(text),
            ),
            metadata={"mock": True},
        )

    @staticmethod
    def _require_structured_supported(model: ModelInfo, request: InferenceRequest) -> None:
        response_format = request.parameters.response_format
        if response_format is not None and response_format.type.value == "json_schema":
            raise CapabilityNotSupportedError(
                "MockProvider does not validate json_schema responses; use json_object",
                provider_id=model.provider_id,
                model_id=model.model_id,
                details={"supported_response_formats": ["text", "json_object"]},
            )

    async def stream(
        self, request: InferenceRequest, model: ModelInfo
    ) -> AsyncIterator[StreamChunk]:
        if self.fail_stream_with is not None:
            raise self.fail_stream_with
        if not model.capabilities.supports(Capability.STREAMING):
            raise CapabilityNotSupportedError(
                "mock model does not stream",
                provider_id=self.provider_id,
                model_id=model.model_id,
            )
        require_request_supported(model, request, streaming=True)
        self._require_greedy(request.parameters, model)
        text = self._text(request, model)
        words = text.split(" ")
        for index, word in enumerate(words):
            if self._token_delay:
                await asyncio.sleep(self._token_delay)
            delta = word if index == 0 else f" {word}"
            yield StreamChunk(delta=delta, index=index)
        yield StreamChunk(
            index=len(words),
            finish_reason=FinishReason.STOP,
            usage=Usage(
                prompt_tokens=_word_count(
                    " ".join(message.content or "" for message in request.messages)
                ),
                completion_tokens=len(words),
            ),
        )

    def resources(self) -> ResourceInfo | None:
        return self._resources

    async def startup(self) -> None:
        self.startup_calls += 1

    async def shutdown(self) -> None:
        self.shutdown_calls += 1

