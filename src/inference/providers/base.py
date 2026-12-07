"""The common provider contract.

Everything a provider must implement lives here. Provider-specific transports,
libraries and error vocabularies stay inside ``providers/<id>/``.
"""

from __future__ import annotations

from abc import ABC, abstractmethod
from collections.abc import AsyncIterator, Sequence

from ..contracts.capabilities import Capability, ProviderCapabilities
from ..contracts.exceptions import (
    CapabilityNotSupportedError,
    ConfigurationError,
    InvalidRequestError,
    ModelNotFoundError,
)
from ..contracts.models import (
    ChatMessage,
    GenerationParameters,
    HealthReport,
    HealthStatus,
    Locality,
    MessageRole,
    ModelInfo,
    ProviderInfo,
    ProviderStatus,
    ResourceInfo,
)
from ..contracts.requests import InferenceRequest, LoadModelOptions
from ..contracts.responses import InferenceResponse, StreamChunk

_HEALTH_TO_STATUS = {
    HealthStatus.HEALTHY: ProviderStatus.AVAILABLE,
    HealthStatus.DEGRADED: ProviderStatus.DEGRADED,
    HealthStatus.UNHEALTHY: ProviderStatus.UNAVAILABLE,
    HealthStatus.UNKNOWN: ProviderStatus.UNKNOWN,
}


def require_parameters_supported(model: ModelInfo, parameters: GenerationParameters) -> None:
    """Reject request features the model does not advertise.

    Called by the service and again at each adapter boundary so a direct
    provider call cannot silently drop a parameter.
    """
    capabilities = model.capabilities
    if parameters.stop and not capabilities.supports(Capability.STOP_SEQUENCES):
        raise CapabilityNotSupportedError(
            f"{model.provider_id} model '{model.model_id}' does not support stop sequences",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"unsupported": Capability.STOP_SEQUENCES.value},
        )
    if (
        parameters.response_format is not None
        and parameters.response_format.type.value != "text"
        and not capabilities.supports(Capability.STRUCTURED_OUTPUT)
    ):
        raise CapabilityNotSupportedError(
            f"{model.provider_id} model '{model.model_id}' does not support structured output",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"unsupported": Capability.STRUCTURED_OUTPUT.value},
        )
    if parameters.tools and not capabilities.supports(Capability.TOOL_CALLING):
        raise CapabilityNotSupportedError(
            f"{model.provider_id} model '{model.model_id}' does not support tool calling",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"unsupported": Capability.TOOL_CALLING.value},
        )
    if parameters.include_reasoning and not capabilities.supports(Capability.REASONING):
        raise CapabilityNotSupportedError(
            f"{model.provider_id} model '{model.model_id}' does not expose reasoning",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"unsupported": Capability.REASONING.value},
        )
    if (
        parameters.include_logprobs or parameters.top_logprobs
    ) and not capabilities.supports(Capability.LOGPROBS):
        raise CapabilityNotSupportedError(
            f"{model.provider_id} model '{model.model_id}' does not expose log probabilities",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"unsupported": Capability.LOGPROBS.value},
        )
    if parameters.seed is not None and not capabilities.supports(Capability.SEED):
        raise CapabilityNotSupportedError(
            f"{model.provider_id} model '{model.model_id}' does not support a seed",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"unsupported": Capability.SEED.value},
        )
    if parameters.top_k is not None and not capabilities.supports(Capability.TOP_K):
        raise CapabilityNotSupportedError(
            f"{model.provider_id} model '{model.model_id}' does not support top_k",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"unsupported": Capability.TOP_K.value},
        )
    if (
        parameters.presence_penalty is not None
        or parameters.frequency_penalty is not None
    ) and not capabilities.supports(Capability.PENALTIES):
        raise CapabilityNotSupportedError(
            f"{model.provider_id} model '{model.model_id}' does not support token penalties",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"unsupported": Capability.PENALTIES.value},
        )


def require_messages_supported(
    model: ModelInfo, messages: Sequence[ChatMessage]
) -> None:
    """Reject message shapes the model cannot honour.

    Tool history and participant names would otherwise be dropped while a prompt
    is rendered, which turns the request into something else.
    """
    capabilities = model.capabilities
    for index, message in enumerate(messages):
        uses_tools = bool(
            message.role is MessageRole.TOOL
            or message.tool_calls
            or message.tool_call_id
        )
        if uses_tools and not capabilities.supports(Capability.TOOL_CALLING):
            raise InvalidRequestError(
                (
                    f"{model.provider_id} model '{model.model_id}' cannot "
                    f"represent tool conversation history (message {index}, "
                    f"role '{message.role.value}')"
                ),
                provider_id=model.provider_id,
                model_id=model.model_id,
                details={"unsupported": "tool_history", "message_index": index},
            )
        if message.name and not capabilities.supports(Capability.MESSAGE_NAMES):
            raise InvalidRequestError(
                (
                    f"{model.provider_id} model '{model.model_id}' cannot "
                    f"represent message names (message {index})"
                ),
                provider_id=model.provider_id,
                model_id=model.model_id,
                details={
                    "unsupported": Capability.MESSAGE_NAMES.value,
                    "message_index": index,
                },
            )


def require_request_supported(
    model: ModelInfo,
    request: InferenceRequest,
    *,
    streaming: bool,
) -> None:
    """The one strict check run by the service and every adapter.

    A request is either honoured exactly as specified or rejected with a
    descriptive error. A direct provider call cannot bypass it, and a new
    provider gets the same behaviour by calling it.
    """
    require_parameters_supported(model, request.parameters)
    require_messages_supported(model, request.messages)
    max_tokens = request.parameters.max_tokens
    if (
        max_tokens is not None
        and model.max_output_tokens is not None
        and max_tokens > model.max_output_tokens
    ):
        raise InvalidRequestError(
            (
                f"Model '{model.model_id}' can produce at most "
                f"{model.max_output_tokens} output tokens, but {max_tokens} "
                "were requested"
            ),
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={
                "max_tokens": max_tokens,
                "max_output_tokens": model.max_output_tokens,
            },
        )
    if streaming and request.parameters.tools:
        raise InvalidRequestError(
            "Streaming tool calls are not supported by this service yet",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"combination": "stream + tools"},
        )
    response_format = request.parameters.response_format
    if streaming and response_format is not None and response_format.type.value != "text":
        raise InvalidRequestError(
            "Structured output cannot be streamed; delta events carry text only",
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={
                "combination": "stream + response_format",
                "response_format": response_format.type.value,
            },
        )


class InferenceProvider(ABC):
    """One pluggable inference engine."""

    provider_id: str = ""
    display_name: str = "unknown"
    description: str = ""
    transport: str = "unknown"

    def __init__(self) -> None:
        if not self.provider_id:
            raise ConfigurationError("Providers must define a non-empty provider_id")

    # -- identity ----------------------------------------------------------
    @property
    def version(self) -> str:
        """Provider or engine version, when knowable."""
        return "unknown"

    @property
    def locality(self) -> Locality:
        """Where this provider runs. Unknown until a provider says otherwise."""
        return Locality.UNKNOWN

    @abstractmethod
    def capabilities(self) -> ProviderCapabilities:
        """Static description of what this provider can do in principle."""

    # -- health ------------------------------------------------------------
    @abstractmethod
    async def health(self) -> HealthReport:
        """Probe the provider. Must not raise for expected outages."""

    async def is_available(self) -> bool:
        report = await self.health()
        return report.is_available

    # -- models ------------------------------------------------------------
    @abstractmethod
    async def discover_models(self) -> Sequence[ModelInfo]:
        """List models this provider can serve right now."""

    async def get_model(self, model_id: str) -> ModelInfo:
        for model in await self.discover_models():
            if model.model_id == model_id:
                return model
        raise ModelNotFoundError(
            f"Model '{model_id}' is not exposed by provider '{self.provider_id}'",
            provider_id=self.provider_id,
            model_id=model_id,
        )

    async def load_model(
        self, model_id: str, options: LoadModelOptions | None = None
    ) -> ModelInfo:
        raise CapabilityNotSupportedError(
            f"Provider '{self.provider_id}' does not support loading models through this service",
            provider_id=self.provider_id,
            model_id=model_id,
        )

    async def unload_model(self, model_id: str) -> None:
        raise CapabilityNotSupportedError(
            f"Provider '{self.provider_id}' does not support unloading models through this service",
            provider_id=self.provider_id,
            model_id=model_id,
        )

    # -- inference ---------------------------------------------------------
    @abstractmethod
    async def infer(self, request: InferenceRequest, model: ModelInfo) -> InferenceResponse:
        """Run one non-streaming inference request."""

    async def stream(
        self, request: InferenceRequest, model: ModelInfo
    ) -> AsyncIterator[StreamChunk]:
        """Yield incremental text deltas. Providers that cannot stream do not override this."""
        raise CapabilityNotSupportedError(
            f"Provider '{self.provider_id}' does not support streaming inference",
            provider_id=self.provider_id,
            model_id=model.model_id,
            details={"unsupported": Capability.STREAMING.value},
        )
        yield StreamChunk()  # pragma: no cover - makes this an async generator

    # -- resources and lifecycle ------------------------------------------
    def resources(self) -> ResourceInfo | None:
        """Hardware information, when the provider can observe it."""
        return None

    async def startup(self) -> None:  # noqa: B027 - optional hook, not abstract
        """Optional warm-up. Default: nothing to do."""

    async def shutdown(self) -> None:  # noqa: B027 - optional hook, not abstract
        """Optional cleanup. Default: nothing to do."""

    # -- composition -------------------------------------------------------
    async def describe(self, *, health: HealthReport | None = None) -> ProviderInfo:
        health = health or await self.health()
        return ProviderInfo(
            provider_id=self.provider_id,
            display_name=self.display_name,
            version=self.version,
            transport=self.transport,
            locality=self.locality,
            status=_HEALTH_TO_STATUS.get(health.status, ProviderStatus.UNKNOWN),
            description=self.description or None,
            capabilities=self.capabilities(),
            health=health,
            resources=self.resources(),
        )

