"""AirLLM provider adapter.

AirLLM is in-process and single-model, so this adapter owns a resident model.
Exclusive use of the engine is enforced by a single-owner daemon worker: a
timed-out request cannot interrupt its worker thread, so the next call queues
behind the running one. The stream path does not hold the asyncio lock while a
client consumes; it uses a bounded thread-safe handoff whose producer is the
same single-owner worker. A generation that cannot be interrupted can delay the
next request (the engine is genuinely busy), but it cannot prevent the process
from exiting: the worker is a daemon and shutdown is bounded.

It never imports ``airllm`` itself; it depends on :class:`AirLLMRuntime`, which
makes it fully unit-testable on a machine without AirLLM, torch or a GPU.
"""

from __future__ import annotations

import asyncio
import functools
import queue
import threading
import time
from collections.abc import AsyncIterator, Callable, Sequence
from concurrent.futures import Future, InvalidStateError

from ...configuration.settings import AirLLMModelConfig, AirLLMSettings, ServiceSettings
from ...contracts.capabilities import (
    Capability,
    ModelCapabilities,
    ProviderCapabilities,
)
from ...contracts.exceptions import (
    CapabilityNotSupportedError,
    InferenceError,
    InvalidRequestError,
    ModelLoadError,
    ModelNotFoundError,
    ProviderExecutionError,
    ProviderTimeoutError,
    ProviderUnavailableError,
)
from ...contracts.models import (
    FinishReason,
    HealthReport,
    HealthStatus,
    Locality,
    ModelInfo,
    ModelState,
    ResourceInfo,
)
from ...contracts.requests import InferenceRequest, LoadModelOptions
from ...contracts.responses import InferenceOutput, InferenceResponse, StreamChunk, Usage
from ...monitoring.logging import get_logger
from ..base import InferenceProvider, require_request_supported
from .client import AIRLLM_INSTALL_HINT, AirLLMClient, AirLLMRuntime

logger = get_logger(__name__)

_CHAT_NOTE = (
    "Chat prompts use the tokenizer's chat template when the checkpoint ships one, "
    "otherwise a plain role transcript."
)
_NO_NATIVE_FEATURES = (
    "AirLLM exposes no native stop sequences, JSON mode, token penalties, tool "
    "calling or named messages; requests for them are rejected rather than ignored."
)

#: How many streamed chunks may be buffered ahead of a client. Bounded so a slow
#: consumer applies backpressure to generation instead of growing memory.
_STREAM_BUFFER_CHUNKS = 256
#: Shutdown waits at most this long for an idle worker to unload the model. A
#: stuck generation is left on its daemon worker rather than blocking shutdown.
_SHUTDOWN_GRACE_SECONDS = 1.0


class _WorkerClosed(RuntimeError):
    """The single-owner engine worker has been shut down."""


class _EngineWorker:
    """Runs every engine call on one daemon thread, one at a time.

    ``ThreadPoolExecutor`` workers are non-daemon and are joined at interpreter
    exit. A generation blocked inside native code would then keep the process
    alive. This worker is deliberately a daemon: a stuck call cannot be
    interrupted, but it also cannot prevent the process from exiting. Jobs queued
    behind it run in order once it returns.
    """

    def __init__(self) -> None:
        self._jobs: queue.Queue[tuple[Callable[[], object], Future] | None] = queue.Queue()
        self._start_lock = threading.Lock()
        self._thread: threading.Thread | None = None
        self._closed = False

    def submit(self, call: Callable[[], object]) -> Future:
        future: Future = Future()
        # The put happens under the same lock that shutdown takes: otherwise a
        # shutdown between the closed check and the put would queue this job
        # behind the sentinel, leaving its future pending forever.
        with self._start_lock:
            if self._closed:
                raise _WorkerClosed("engine worker is shut down")
            if self._thread is None:
                self._thread = threading.Thread(
                    target=self._run, name="airllm-engine", daemon=True
                )
                self._thread.start()
            self._jobs.put((call, future))
        return future

    def _run(self) -> None:
        while True:
            job = self._jobs.get()
            if job is None:
                return
            call, future = job
            try:
                result = call()
            except BaseException as exc:  # noqa: BLE001 - delivered to the awaiter
                if not future.done():
                    try:
                        future.set_exception(exc)
                    except InvalidStateError:
                        # The asyncio wrapper was cancelled after the check.
                        pass
            else:
                if not future.done():
                    try:
                        future.set_result(result)
                    except InvalidStateError:
                        # The asyncio wrapper was cancelled after the check.
                        pass

    def shutdown(self, *, wait_timeout: float = 0.0) -> None:
        with self._start_lock:
            if self._closed:
                return
            self._closed = True
            thread = self._thread
        if thread is None:
            return
        self._jobs.put(None)
        if wait_timeout > 0:
            thread.join(wait_timeout)


def _consume_future_exception(future: Future) -> None:
    """Retrieve an abandoned worker future's exception so it is not logged."""
    try:
        future.exception()
    except BaseException:  # noqa: BLE001 - cancellation is expected here
        pass


class AirLLMProvider(InferenceProvider):
    provider_id = "airllm"
    display_name = "AirLLM"
    description = "In-process Hugging Face inference that streams layer weights from disk."
    transport = "in-process"
    locality = Locality.LOCAL

    def __init__(
        self,
        settings: AirLLMSettings,
        runtime: AirLLMRuntime | None = None,
        *,
        provider_id: str = "airllm",
        display_name: str | None = None,
    ) -> None:
        self.provider_id = provider_id
        if display_name is not None:
            self.display_name = display_name
        self._settings = settings
        self._client: AirLLMRuntime = runtime or AirLLMClient(
            device=settings.device,
            compression=settings.compression,
            layer_shards_path=settings.layer_shards_path,
            hf_token=settings.hf_token,
        )
        self._catalog: dict[str, AirLLMModelConfig] = {
            model.model_id: model for model in settings.models
        }
        self._lock = asyncio.Lock()
        #: The engine is single-model and not re-entrant. Every call into it runs
        #: on this one daemon worker, so a timed-out request leaves its thread
        #: running yet the next call queues behind it instead of starting a second
        #: generation on the same resident model.
        self._worker = _EngineWorker()
        #: Stop events for live streams, so shutdown can ask them to finish.
        self._stream_stops: set[threading.Event] = set()
        self._stream_stops_lock = threading.Lock()
        self._closed = False
        self._state: dict[str, ModelState] = {
            model_id: ModelState.NOT_LOADED for model_id in self._catalog
        }
        self._loaded_model_id: str | None = None
        super().__init__()

    # -- identity ----------------------------------------------------------
    @property
    def version(self) -> str:
        return self._client.library_version() or "unavailable"

    def capabilities(self) -> ProviderCapabilities:
        values = [
            Capability.TEXT_GENERATION.value,
            Capability.STREAMING.value,
            Capability.MODEL_LOADING.value,
            Capability.SEED.value,
            Capability.TOP_K.value,
        ]
        if any(model.supports_chat for model in self._catalog.values()):
            values.append(Capability.CHAT.value)
        return ProviderCapabilities(
            values=sorted(values),
            discovers_models=False,
            reports_hardware=True,
            manages_model_lifecycle=True,
            max_concurrency=1,
            notes=[
                "Models are a configured catalogue: AirLLM has no model registry to query.",
                _CHAT_NOTE,
                _NO_NATIVE_FEATURES,
                "Generation is serialised; the engine holds one model resident.",
            ],
        )

    # -- engine ownership ---------------------------------------------------
    async def _run_in_engine(self, call):
        """Run one engine call on the single-owner worker and return its result.

        ``asyncio.wait_for`` cancels the await, not the thread, so exclusivity is
        enforced here rather than by releasing the request lock on timeout.
        """
        if self._closed:
            raise ProviderUnavailableError(
                "AirLLM provider has been shut down", provider_id=self.provider_id
            )
        try:
            future = self._worker.submit(call)
        except _WorkerClosed as exc:
            raise ProviderUnavailableError(
                "AirLLM provider has been shut down",
                provider_id=self.provider_id,
                cause=exc,
            ) from exc
        return await asyncio.wrap_future(future)

    # -- health ------------------------------------------------------------
    async def health(self) -> HealthReport:
        started = time.perf_counter()
        unavailable = self._client.unavailable_reason()
        if unavailable is not None:
            return HealthReport(
                status=HealthStatus.UNHEALTHY,
                message=unavailable,
                latency_ms=round((time.perf_counter() - started) * 1000, 2),
                details={
                    "install": AIRLLM_INSTALL_HINT,
                    "configured_models": len(self._catalog),
                },
            )

        details = {
            "device": self._client.device_description(),
            "loaded_model": self._loaded_model_id,
            "configured_models": len(self._catalog),
            "version": self._client.library_version(),
        }
        if not self._catalog:
            return HealthReport(
                status=HealthStatus.DEGRADED,
                message=(
                    "AirLLM is installed but no models are configured "
                    "(set INFERENCE_AIRLLM_MODELS)"
                ),
                latency_ms=round((time.perf_counter() - started) * 1000, 2),
                details=details,
            )
        return HealthReport(
            status=HealthStatus.HEALTHY,
            message="AirLLM runtime is importable",
            latency_ms=round((time.perf_counter() - started) * 1000, 2),
            details=details,
        )

    # -- models ------------------------------------------------------------
    async def discover_models(self) -> Sequence[ModelInfo]:
        unavailable = self._client.unavailable_reason()
        if unavailable is not None:
            raise ProviderUnavailableError(
                unavailable,
                provider_id=self.provider_id,
                details={"install": AIRLLM_INSTALL_HINT},
            )
        return [self._model_info(config) for config in self._catalog.values()]

    def _model_info(self, config: AirLLMModelConfig) -> ModelInfo:
        state = self._state.get(config.model_id, ModelState.NOT_LOADED)
        values = [
            Capability.TEXT_GENERATION.value,
            Capability.STREAMING.value,
            Capability.MODEL_LOADING.value,
            Capability.SEED.value,
            Capability.TOP_K.value,
        ]
        if config.supports_chat:
            values.append(Capability.CHAT.value)
        capabilities = ModelCapabilities(
            values=sorted(values),
            notes=[
                _CHAT_NOTE,
                _NO_NATIVE_FEATURES,
                "Unadvertised capabilities are rejected, never silently ignored.",
            ],
        )
        public_metadata = {**config.metadata, "engine": "airllm"}
        public_metadata.pop("reference", None)
        logger.debug(
            "Describing AirLLM model",
            extra={
                "provider_id": self.provider_id,
                "model_id": config.model_id,
                "reference": config.reference,
            },
        )
        return ModelInfo(
            model_id=config.model_id,
            provider_id=self.provider_id,
            display_name=config.display_name or config.model_id,
            family=config.metadata.get("family"),
            state=state,
            capabilities=capabilities,
            context_window=config.context_window,
            max_output_tokens=config.max_output_tokens,
            parameter_count=config.parameter_count,
            quantization=config.quantization,
            format="huggingface",
            memory_requirement_bytes=config.memory_requirement_bytes,
            metadata=public_metadata,
        )

    def _runtime_model_state(self, config: AirLLMModelConfig) -> bool | None:
        """Ask the runtime whether the reference is resident, ``None`` if unknown.

        Only used to describe a timeout: a runtime that cannot answer must not
        replace the timeout error or leave the model state unreported.
        """
        try:
            return self._client.is_loaded(config.reference)
        except Exception:  # noqa: BLE001 - diagnostics never replace the error
            logger.debug(
                "Could not determine whether the AirLLM model is loaded",
                exc_info=True,
                extra={"provider_id": self.provider_id, "model_id": config.model_id},
            )
            return None

    def _require_config(self, model_id: str) -> AirLLMModelConfig:
        config = self._catalog.get(model_id)
        if config is None:
            raise ModelNotFoundError(
                f"Model '{model_id}' is not in the AirLLM catalogue",
                provider_id=self.provider_id,
                model_id=model_id,
                details={"configured_models": sorted(self._catalog)},
            )
        return config

    # -- lifecycle ---------------------------------------------------------
    async def load_model(
        self, model_id: str, options: LoadModelOptions | None = None
    ) -> ModelInfo:
        config = self._require_config(model_id)
        unavailable = self._client.unavailable_reason()
        if unavailable is not None:
            raise ProviderUnavailableError(
                unavailable,
                provider_id=self.provider_id,
                model_id=model_id,
                details={"install": AIRLLM_INSTALL_HINT},
            )
        if self._client.is_loaded(config.reference):
            self._state[model_id] = ModelState.LOADED
            return self._model_info(config)

        options = options or LoadModelOptions()
        max_sequence_length = options.max_sequence_length or config.context_window
        self._state[model_id] = ModelState.LOADING
        try:
            # The budget covers waiting for the engine as well as the load: a
            # queued request must not wait longer than its configured timeout.
            async with asyncio.timeout(self._settings.load_timeout_seconds):
                async with self._lock:
                    await self._run_in_engine(
                        functools.partial(
                            self._client.load,
                            config.reference,
                            max_sequence_length=max_sequence_length,
                            device=options.device,
                            compression=options.quantization
                            or self._settings.compression,
                        )
                    )
        except TimeoutError as exc:
            # A load queued behind another request can land before this one
            # gives up, so report what the runtime says rather than assuming
            # failure - and record it as the resident model, or a later unload
            # would refuse to free it.
            if self._runtime_model_state(config):
                if self._loaded_model_id and self._loaded_model_id != model_id:
                    self._state[self._loaded_model_id] = ModelState.NOT_LOADED
                self._loaded_model_id = model_id
                self._state[model_id] = ModelState.LOADED
            else:
                self._state[model_id] = ModelState.ERROR
            raise ModelLoadError(
                f"Loading '{model_id}' exceeded {self._settings.load_timeout_seconds}s",
                provider_id=self.provider_id,
                model_id=model_id,
                details={"reference": config.reference},
                cause=exc,
            ) from exc
        except Exception:
            self._state[model_id] = ModelState.ERROR
            raise

        if self._loaded_model_id and self._loaded_model_id != model_id:
            self._state[self._loaded_model_id] = ModelState.NOT_LOADED
        self._loaded_model_id = model_id
        self._state[model_id] = ModelState.LOADED
        return self._model_info(config)

    async def unload_model(self, model_id: str) -> None:
        config = self._require_config(model_id)
        if self._loaded_model_id != model_id:
            self._state[model_id] = ModelState.NOT_LOADED
            return
        self._state[model_id] = ModelState.UNLOADING
        try:
            async with asyncio.timeout(self._settings.load_timeout_seconds):
                async with self._lock:
                    await self._run_in_engine(self._client.unload)
        except TimeoutError as exc:
            # The queued unload can still run on the engine worker, so ask the
            # runtime rather than assuming either outcome; unknown keeps the
            # model listed while that queued unload may still land.
            loaded = self._runtime_model_state(config)
            self._state[model_id] = (
                ModelState.NOT_LOADED if loaded is False else ModelState.LOADED
            )
            if loaded is False:
                self._loaded_model_id = None
            raise ProviderTimeoutError(
                f"Unloading '{model_id}' exceeded {self._settings.load_timeout_seconds}s",
                provider_id=self.provider_id,
                model_id=model_id,
                cause=exc,
            ) from exc
        self._state[model_id] = ModelState.NOT_LOADED
        self._loaded_model_id = None

    def _require_loaded(self, model_id: str) -> AirLLMModelConfig:
        config = self._require_config(model_id)
        unavailable = self._client.unavailable_reason()
        if unavailable is not None:
            raise ProviderUnavailableError(
                unavailable,
                provider_id=self.provider_id,
                model_id=model_id,
                details={"install": AIRLLM_INSTALL_HINT},
            )
        if not self._client.is_loaded(config.reference):
            raise ModelLoadError(
                f"Model '{model_id}' is not loaded",
                provider_id=self.provider_id,
                model_id=model_id,
                details={"reference": config.reference},
            )
        return config

    def _max_new_tokens(self, config: AirLLMModelConfig, request: InferenceRequest) -> int:
        return request.parameters.max_tokens or config.max_output_tokens

    @staticmethod
    def _require_sampling_supported(
        request: InferenceRequest, model: ModelInfo
    ) -> None:
        """Reject sampling parameters the AirLLM client would drop.

        The client samples only when ``temperature`` is positive; otherwise it
        decodes greedily and ``top_p``/``top_k`` would have no effect.
        """
        parameters = request.parameters
        temperature = parameters.temperature
        if temperature is not None and temperature > 0:
            return
        if parameters.top_p is not None or parameters.top_k is not None:
            raise InvalidRequestError(
                "AirLLM applies top_p/top_k only when temperature is positive; "
                "set temperature > 0 or remove them",
                provider_id=model.provider_id,
                model_id=model.model_id,
                details={
                    "temperature": temperature,
                    "top_p": parameters.top_p,
                    "top_k": parameters.top_k,
                },
            )

    # -- inference ---------------------------------------------------------
    async def infer(self, request: InferenceRequest, model: ModelInfo) -> InferenceResponse:
        require_request_supported(model, request, streaming=False)
        self._require_sampling_supported(request, model)
        config = self._require_loaded(model.model_id)
        max_new_tokens = self._max_new_tokens(config, request)

        started = time.perf_counter()
        try:
            # The budget covers waiting for the engine as well as generating.
            async with asyncio.timeout(self._settings.generation_timeout_seconds):
                async with self._lock:
                    result = await self._run_in_engine(
                        functools.partial(
                            self._client.generate,
                            request.messages,
                            request.parameters,
                            max_new_tokens,
                        )
                    )
        except TimeoutError as exc:
            raise ProviderTimeoutError(
                f"AirLLM generation exceeded {self._settings.generation_timeout_seconds}s",
                provider_id=self.provider_id,
                model_id=model.model_id,
                details={"max_new_tokens": max_new_tokens},
                cause=exc,
            ) from exc

        logger.debug(
            "AirLLM inference completed",
            extra={
                "provider_id": self.provider_id,
                "model_id": model.model_id,
                "reference": config.reference,
            },
        )
        return InferenceResponse(
            request_id=request.request_id,
            provider_id=self.provider_id,
            model_id=model.model_id,
            output=InferenceOutput(text=result.text),
            finish_reason=result.finish_reason,
            usage=Usage(
                prompt_tokens=result.prompt_tokens,
                completion_tokens=result.completion_tokens,
            ),
            latency_ms=round((time.perf_counter() - started) * 1000, 2),
            metadata={
                "engine": "airllm",
                "device": result.device,
                # Token counts come from the tokenizer, not an engine report.
                "usage_source": "tokenizer",
            },
        )

    async def stream(
        self, request: InferenceRequest, model: ModelInfo
    ) -> AsyncIterator[StreamChunk]:
        if not model.capabilities.supports(Capability.STREAMING):
            raise CapabilityNotSupportedError(
                "This AirLLM model does not support streaming",
                provider_id=self.provider_id,
                model_id=model.model_id,
            )
        require_request_supported(model, request, streaming=True)
        self._require_sampling_supported(request, model)
        config = self._require_loaded(model.model_id)
        max_new_tokens = self._max_new_tokens(config, request)

        # The asyncio queue is the only consumer-facing object. The producer is
        # the engine worker; it hands chunks over with call_soon_threadsafe and a
        # thread semaphore bounds buffering. No asyncio.to_thread() call is made,
        # so cancelling the consumer never leaves a default-executor thread
        # blocked on a queue read. The asyncio lock is intentionally not held
        # here: the worker already makes the engine exclusive, and a slow client
        # must not hold engine ownership while it consumes.
        bridge: asyncio.Queue[tuple[str, object]] = asyncio.Queue()
        permits = threading.Semaphore(_STREAM_BUFFER_CHUNKS)
        stop = threading.Event()
        loop = asyncio.get_running_loop()
        emitted = 0

        def _finish(kind: str, payload: object) -> None:
            """Deliver a terminal event even after ``stop`` (shutdown/cancel)."""
            try:
                loop.call_soon_threadsafe(bridge.put_nowait, (kind, payload))
            except RuntimeError:  # the event loop has already closed
                return

        def _send_chunk(token: str) -> bool:
            while not stop.is_set():
                if permits.acquire(timeout=0.2):
                    break
            else:
                return False
            if stop.is_set():
                return False
            _finish("chunk", token)
            return True

        def _produce() -> None:
            terminal = False
            try:
                if stop.is_set():
                    return
                for token in self._client.generate_stream(
                    request.messages, request.parameters, max_new_tokens
                ):
                    if stop.is_set() or not _send_chunk(token):
                        break
                terminal = True
                _finish("done", None)
            except BaseException as exc:  # noqa: BLE001 - re-raised in the consumer
                terminal = True
                _finish("error", exc)
            finally:
                # If ``stop`` interrupted the loop before a terminal event, wake
                # the consumer anyway. This is what lets shutdown end an active
                # stream promptly instead of waiting for the client timeout.
                if not terminal:
                    _finish("done", None)

        with self._stream_stops_lock:
            self._stream_stops.add(stop)
        try:
            try:
                producer = self._worker.submit(_produce)
            except _WorkerClosed as exc:
                raise ProviderUnavailableError(
                    "AirLLM provider has been shut down",
                    provider_id=self.provider_id,
                    model_id=model.model_id,
                    cause=exc,
                ) from exc
            producer.add_done_callback(_consume_future_exception)
            try:
                async with asyncio.timeout(self._settings.generation_timeout_seconds):
                    while True:
                        kind, payload = await bridge.get()
                        if kind == "chunk":
                            permits.release()
                            assert isinstance(payload, str)
                            emitted += 1
                            yield StreamChunk(delta=payload, index=emitted - 1)
                            continue
                        if kind == "done":
                            break
                        assert kind == "error"
                        assert isinstance(payload, BaseException)
                        if isinstance(payload, InferenceError):
                            raise payload
                        raise ProviderExecutionError(
                            f"AirLLM streaming generation failed: {payload}",
                            provider_id=self.provider_id,
                            model_id=model.model_id,
                            details={"error": type(payload).__name__},
                            cause=payload,
                        ) from payload
            except TimeoutError as exc:
                raise ProviderTimeoutError(
                    f"AirLLM streaming exceeded {self._settings.generation_timeout_seconds}s",
                    provider_id=self.provider_id,
                    model_id=model.model_id,
                    cause=exc,
                ) from exc
        finally:
            stop.set()
            with self._stream_stops_lock:
                self._stream_stops.discard(stop)

        yield StreamChunk(
            index=emitted,
            finish_reason=(
                FinishReason.LENGTH if emitted >= max_new_tokens else FinishReason.STOP
            ),
        )

    async def shutdown(self) -> None:
        """Stop live streams and shut down without waiting for a stuck engine.

        A generation already running on the worker cannot be interrupted. The
        unload is therefore attempted with a bounded grace period; if the worker
        is still busy, the daemon thread is left to finish on its own instead of
        blocking process shutdown.
        """
        if self._closed:
            return
        self._closed = True
        with self._stream_stops_lock:
            stops = list(self._stream_stops)
        for stop in stops:
            stop.set()

        try:
            try:
                holds_model = (
                    self._client.is_available()
                    and self._client.loaded_reference() is not None
                )
            except Exception:  # noqa: BLE001 - shutdown must not fail on diagnostics
                holds_model = False
            if holds_model:
                try:
                    unload = self._worker.submit(self._client.unload)
                except _WorkerClosed:
                    unload = None
                if unload is not None:
                    try:
                        await asyncio.wait_for(
                            asyncio.wrap_future(unload),
                            timeout=_SHUTDOWN_GRACE_SECONDS,
                        )
                    except TimeoutError:
                        logger.warning(
                            "AirLLM shutdown left an unload queued behind a busy worker"
                        )
                    except InferenceError:
                        logger.warning(
                            "Failed to unload the AirLLM model on shutdown", exc_info=True
                        )
                    except Exception:  # noqa: BLE001 - never fail shutdown
                        logger.warning(
                            "Unexpected error while unloading AirLLM on shutdown",
                            exc_info=True,
                        )
        finally:
            self._loaded_model_id = None
            self._worker.shutdown(wait_timeout=0.0)

    def resources(self) -> ResourceInfo | None:
        return self._client.resources()


def create_airllm_provider(settings: ServiceSettings) -> AirLLMProvider | None:
    if not settings.airllm.enabled:
        logger.info("AirLLM provider disabled by configuration")
        return None
    return AirLLMProvider(settings.airllm)
