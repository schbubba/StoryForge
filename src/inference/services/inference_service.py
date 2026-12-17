"""Inference orchestration.

Resolves a model, enforces capability advertisements, optionally loads it, calls
the provider, and normalises output and errors. It contains no provider-specific
logic and no business state: this service executes inference requests only.
"""

from __future__ import annotations

import time
from collections.abc import AsyncIterator
from dataclasses import dataclass
from typing import Any

from ..configuration.settings import ServiceSettings
from ..contracts.capabilities import Capability
from ..contracts.exceptions import (
    CapabilityNotSupportedError,
    InferenceError,
    ModelLoadError,
    ProviderExecutionError,
    ProviderProtocolError,
)
from ..contracts.models import FinishReason, MessageRole, ModelInfo, ModelState, Usage
from ..contracts.requests import InferenceRequest, ModelSelectionCriteria
from ..contracts.responses import (
    InferenceResponse,
    StreamEvent,
    StreamEventType,
)
from ..monitoring.logging import bind_log_context, clear_log_context, get_logger
from ..monitoring.metrics import MetricsRegistry
from ..providers.base import InferenceProvider, require_request_supported
from ..providers.registry import ProviderRegistry
from ..storage.credentials import require_active_connection
from .admission import AdmissionController, AdmissionLease
from .capability_service import CapabilityService
from .model_registry import ModelRegistry
from .model_selection import ModelSelectionService, SelectionCandidate

logger = get_logger(__name__)

_REQUEST_COUNTER = "inference_requests_total"
_DURATION = "inference_request_duration_seconds"
_TOKENS = "inference_tokens_total"


def _extension_context(request: InferenceRequest) -> dict[str, str]:
    trace_id = request.extensions.trace_id
    return {"trace_id": trace_id} if trace_id else {}


def required_capabilities(request: InferenceRequest) -> list[Capability]:
    """Capabilities implied by the request shape and parameters."""
    required: list[Capability] = [Capability.TEXT_GENERATION]
    if len(request.messages) > 1 or any(
        message.role is not MessageRole.USER for message in request.messages
    ):
        required.append(Capability.CHAT)
    parameters = request.parameters
    if parameters.stop:
        required.append(Capability.STOP_SEQUENCES)
    if parameters.response_format is not None and parameters.response_format.type.value != "text":
        required.append(Capability.STRUCTURED_OUTPUT)
    if parameters.tools:
        required.append(Capability.TOOL_CALLING)
    if parameters.presence_penalty is not None or parameters.frequency_penalty is not None:
        required.append(Capability.PENALTIES)
    if parameters.seed is not None:
        required.append(Capability.SEED)
    if parameters.top_k is not None:
        required.append(Capability.TOP_K)
    if any(message.name for message in request.messages):
        required.append(Capability.MESSAGE_NAMES)
    if parameters.include_reasoning:
        required.append(Capability.REASONING)
    if parameters.include_logprobs or parameters.top_logprobs:
        required.append(Capability.LOGPROBS)
    if any(
        message.role is MessageRole.TOOL
        or message.tool_calls
        or message.tool_call_id
        for message in request.messages
    ):
        required.append(Capability.TOOL_CALLING)
    return list(dict.fromkeys(required))


def _selection_metadata(
    provider: InferenceProvider,
    selection: SelectionCandidate | None,
    objective: Any = None,
) -> dict[str, Any]:
    """Provenance for why this provider was selected, including locality."""
    return {
        "provider_locality": provider.locality.value,
        "selection_policy": (
            objective.value if hasattr(objective, "value") else objective
        ),
        "selection_reason": (
            "; ".join(selection.reasons)
            if selection is not None
            else "explicit provider or model pin"
        ),
        "selection_score": selection.score if selection is not None else None,
    }


@dataclass(frozen=True, slots=True)
class StreamPreparation:
    """Resolved, validated and loaded state for one stream.

    Preparing before the HTTP response starts is what makes a bad stream request
    a 4xx instead of a 200 followed by an error event.
    """

    provider: InferenceProvider
    model: ModelInfo
    lease: AdmissionLease
    selection: SelectionCandidate | None = None

    def release(self) -> None:
        self.lease.release()


class InferenceService:
    def __init__(
        self,
        *,
        providers: ProviderRegistry,
        models: ModelRegistry,
        selection: ModelSelectionService,
        capabilities: CapabilityService,
        metrics: MetricsRegistry,
        settings: ServiceSettings,
        admission: AdmissionController | None = None,
    ) -> None:
        self._providers = providers
        self._models = models
        self._selection = selection
        self._capabilities = capabilities
        self._metrics = metrics
        self._settings = settings
        # The container passes the shared controller so media and text read one
        # set of queue settings; building one here keeps a bare service usable.
        self._admission = admission or AdmissionController(
            queue_depth=settings.admission_queue_depth,
            wait_seconds=settings.admission_wait_seconds,
            retry_after_seconds=settings.admission_retry_after_seconds,
        )

    @staticmethod
    def _require_active_connection(provider: InferenceProvider) -> None:
        require_active_connection(f"inference:{provider.provider_id}", "chat")

    async def infer(self, request: InferenceRequest) -> InferenceResponse:
        provider, model, selection = await self._resolve(request)
        self._require_active_connection(provider)
        self._validate(model, request, streaming=False)
        lease = await self._admission.acquire(provider)
        try:
            response = await self._execute_inference(request, provider, model)
            metadata = {
                **response.metadata,
                **_selection_metadata(
                    provider,
                    selection,
                    request.selection.objective if request.selection else None,
                ),
            }
            return response.model_copy(update={"metadata": metadata})
        finally:
            lease.release()

    async def _execute_inference(
        self,
        request: InferenceRequest,
        provider: InferenceProvider,
        model: ModelInfo,
    ) -> InferenceResponse:
        await self._ensure_loaded(provider, model)

        token = bind_log_context(
            request_id=request.request_id,
            provider_id=provider.provider_id,
            model_id=model.model_id,
            **_extension_context(request),
        )
        started = time.perf_counter()
        try:
            response = await provider.infer(request, model)
        except InferenceError as exc:
            self._record(provider.provider_id, "infer", "error", started)
            logger.warning(
                "Inference request failed: %s",
                exc.message,
                extra={
                    "error": exc.code,
                    "error_message": exc.message,
                    "error_details": exc.details,
                    "retryable": exc.retryable,
                },
            )
            raise
        except Exception as exc:  # noqa: BLE001 - never leak raw provider errors
            self._record(provider.provider_id, "infer", "error", started)
            logger.exception("Unhandled provider failure")
            raise ProviderExecutionError(
                f"Provider '{provider.provider_id}' failed unexpectedly",
                provider_id=provider.provider_id,
                model_id=model.model_id,
                details={"error": type(exc).__name__},
                cause=exc,
            ) from exc
        finally:
            clear_log_context(token)

        elapsed_ms = round((time.perf_counter() - started) * 1000, 2)
        self._record(provider.provider_id, "infer", "success", started)
        self._record_tokens(provider.provider_id, response.usage)
        update: dict[str, Any] = {
            "latency_ms": elapsed_ms,
            "request_id": request.request_id,
            "usage": self._price_usage(provider, model, response.usage),
        }
        trace_id = request.extensions.trace_id
        if trace_id:
            update["metadata"] = {**response.metadata, "trace_id": trace_id}
        return response.model_copy(update=update)

    async def prepare_stream(self, request: InferenceRequest) -> StreamPreparation:
        """Resolve, validate and load without starting the response."""
        token = bind_log_context(
            request_id=request.request_id, **_extension_context(request)
        )
        try:
            provider, model, selection = await self._resolve(request)
            self._require_active_connection(provider)
            self._validate(model, request, streaming=True)
            lease = await self._admission.acquire(provider)
            try:
                await self._ensure_loaded(provider, model)
            except BaseException:
                lease.release()
                raise
        finally:
            clear_log_context(token)
        return StreamPreparation(
            provider=provider, model=model, lease=lease, selection=selection
        )

    async def stream(
        self,
        request: InferenceRequest,
        preparation: StreamPreparation | None = None,
    ) -> AsyncIterator[StreamEvent]:
        prepared = preparation or await self.prepare_stream(request)
        provider, model = prepared.provider, prepared.model

        token = bind_log_context(
            request_id=request.request_id,
            provider_id=provider.provider_id,
            model_id=model.model_id,
            **_extension_context(request),
        )
        started = time.perf_counter()
        index = 0
        finish_reason: FinishReason | None = None
        usage: Usage | None = None
        try:
            # The metadata frame is inside the protected region on purpose: a
            # consumer that closes the generator here (an SSE client that
            # disconnects before the first delta) must still release the
            # admission slot in the `finally` below.
            yield StreamEvent(
                type=StreamEventType.METADATA,
                request_id=request.request_id,
                provider_id=provider.provider_id,
                model_id=model.model_id,
                metadata=_selection_metadata(
                    provider,
                    prepared.selection,
                    request.selection.objective if request.selection else None,
                ),
            )
            async for chunk in provider.stream(request, model):
                if chunk.finish_reason is not None:
                    finish_reason = chunk.finish_reason
                if chunk.usage is not None:
                    usage = chunk.usage
                if chunk.delta:
                    yield StreamEvent(
                        type=StreamEventType.DELTA,
                        request_id=request.request_id,
                        provider_id=provider.provider_id,
                        model_id=model.model_id,
                        index=index,
                        delta=chunk.delta,
                    )
                    index += 1
                if chunk.reasoning_delta:
                    yield StreamEvent(
                        type=StreamEventType.DELTA,
                        request_id=request.request_id,
                        provider_id=provider.provider_id,
                        model_id=model.model_id,
                        index=index,
                        reasoning_delta=chunk.reasoning_delta,
                    )
                    index += 1
                if chunk.logprobs:
                    yield StreamEvent(
                        type=StreamEventType.DELTA,
                        request_id=request.request_id,
                        provider_id=provider.provider_id,
                        model_id=model.model_id,
                        index=index,
                        logprobs=chunk.logprobs,
                    )
                    index += 1
            if finish_reason is None:
                raise ProviderProtocolError(
                    (
                        f"Provider '{provider.provider_id}' stream ended without a "
                        "finish reason"
                    ),
                    provider_id=provider.provider_id,
                    model_id=model.model_id,
                )
        except InferenceError as exc:
            self._record(provider.provider_id, "stream", "error", started)
            logger.warning(
                "Streaming inference failed: %s",
                exc.message,
                extra={
                    "error": exc.code,
                    "error_message": exc.message,
                    "error_details": exc.details,
                    "retryable": exc.retryable,
                },
            )
            yield StreamEvent(
                type=StreamEventType.ERROR,
                request_id=request.request_id,
                provider_id=provider.provider_id,
                model_id=model.model_id,
                index=index,
                error=exc.to_error_detail(),
            )
            return
        except Exception as exc:  # noqa: BLE001
            self._record(provider.provider_id, "stream", "error", started)
            logger.exception("Unhandled streaming provider failure")
            normalized = ProviderExecutionError(
                f"Provider '{provider.provider_id}' failed unexpectedly while streaming",
                provider_id=provider.provider_id,
                model_id=model.model_id,
                details={"error": type(exc).__name__},
                cause=exc,
            )
            yield StreamEvent(
                type=StreamEventType.ERROR,
                request_id=request.request_id,
                provider_id=provider.provider_id,
                model_id=model.model_id,
                index=index,
                error=normalized.to_error_detail(),
            )
            return
        finally:
            # Release first: the slot must not be lost to a logging failure.
            prepared.release()
            clear_log_context(token)

        self._record(provider.provider_id, "stream", "success", started)
        if usage is not None:
            # Usage is reported once, in the terminal chunk, exactly as on the
            # buffered path; a provider that omits it records nothing.
            self._record_tokens(provider.provider_id, usage)
            usage = self._price_usage(provider, model, usage)
        yield StreamEvent(
            type=StreamEventType.DONE,
            request_id=request.request_id,
            provider_id=provider.provider_id,
            model_id=model.model_id,
            index=index,
            finish_reason=finish_reason,
            usage=usage,
        )

    # -- resolution and validation ----------------------------------------
    async def _resolve(
        self, request: InferenceRequest
    ) -> tuple[InferenceProvider, ModelInfo, SelectionCandidate | None]:
        if request.model:
            provider, model = await self._models.get(request.model, request.provider)
            return provider, model, None

        criteria = request.selection or ModelSelectionCriteria()
        # Parameters imply capabilities; merge them so selection never picks a
        # model that the request would immediately be rejected against.
        derived = required_capabilities(request)
        criteria = criteria.model_copy(
            update={
                "required_capabilities": list(
                    dict.fromkeys([*criteria.required_capabilities, *derived])
                )
            }
        )
        provider, model, candidate = await self._selection.select(
            criteria, provider_id=request.provider
        )
        return provider, model, candidate

    def _validate(self, model: ModelInfo, request: InferenceRequest, *, streaming: bool) -> None:
        self._capabilities.ensure(model, required_capabilities(request))
        require_request_supported(model, request, streaming=streaming)
        if streaming:
            if not model.capabilities.supports(Capability.STREAMING):
                raise CapabilityNotSupportedError(
                    f"Model '{model.model_id}' does not support streaming",
                    provider_id=model.provider_id,
                    model_id=model.model_id,
                )
    async def _ensure_loaded(self, provider: InferenceProvider, model: ModelInfo) -> None:
        if model.state is not ModelState.NOT_LOADED:
            return
        if not provider.capabilities().manages_model_lifecycle:
            raise ModelLoadError(
                f"Model '{model.model_id}' is not loaded and provider "
                f"'{provider.provider_id}' does not load models on demand",
                provider_id=provider.provider_id,
                model_id=model.model_id,
            )
        if not self._settings.auto_load_models:
            # On-demand loading can download multi-gigabyte weights, so the
            # refusal must name both ways an operator can make the model usable.
            raise ModelLoadError(
                (
                    f"Model '{model.model_id}' is not loaded, and on-demand loading "
                    "is disabled. Prefetch its weights with `scripts/engines.py "
                    "install <engine> --download-models`, load it explicitly with "
                    f"`POST /v1/providers/{provider.provider_id}/models/"
                    f"{model.model_id}/load`, or set "
                    "auto_load_models in /v1/admin/config to allow loading (and "
                    "any resulting download) on request."
                ),
                provider_id=provider.provider_id,
                model_id=model.model_id,
                details={
                    "setting": "auto_load_models",
                    "install": "scripts/engines.py install <engine> --download-models",
                },
            )
        logger.info(
            "Loading model for inference",
            extra={"provider_id": provider.provider_id, "model_id": model.model_id},
        )
        await provider.load_model(model.model_id)
        self._models.invalidate(provider.provider_id)

    def _price_usage(
        self, provider: InferenceProvider, model: ModelInfo, usage: Usage
    ) -> Usage:
        """Attach the operator's configured price, never an invented one."""
        entry = self._settings.pricing.resolve(provider.provider_id, model.model_id)
        if entry is None:
            return usage
        key, pricing = entry
        cost = (
            usage.prompt_tokens * pricing.input_per_million_tokens
            + usage.completion_tokens * pricing.output_per_million_tokens
        ) / 1_000_000
        return usage.model_copy(
            update={
                "estimated_cost_usd": round(cost, 8),
                "pricing_model": key,
            }
        )

    # -- metrics -----------------------------------------------------------
    def _record_tokens(self, provider_id: str, usage: Usage) -> None:
        """Count prompt and completion tokens, so both paths report the same cost."""
        self._metrics.increment(
            _TOKENS,
            {"provider": provider_id, "kind": "prompt"},
            usage.prompt_tokens,
            help_text="Tokens processed by the service, as reported or measured per provider.",
        )
        self._metrics.increment(
            _TOKENS,
            {"provider": provider_id, "kind": "completion"},
            usage.completion_tokens,
        )

    def _record(
        self, provider_id: str, operation: str, outcome: str, started: float
    ) -> None:
        self._metrics.increment(
            _REQUEST_COUNTER,
            {"provider": provider_id, "operation": operation, "outcome": outcome},
            help_text="Inference requests handled by the service.",
        )
        self._metrics.observe(
            _DURATION,
            time.perf_counter() - started,
            {"provider": provider_id, "operation": operation},
            help_text="Wall-clock duration of inference requests.",
        )
