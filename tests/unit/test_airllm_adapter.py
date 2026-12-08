import asyncio
import importlib.util
import json
import queue
import threading
import time

import pytest

from inference.configuration.settings import AirLLMModelConfig, AirLLMSettings
from inference.contracts import (
    Capability,
    ChatMessage,
    FinishReason,
    GenerationParameters,
    HealthStatus,
    InferenceRequest,
    MessageRole,
    ModelState,
)
from inference.contracts.exceptions import (
    CapabilityNotSupportedError,
    ContextLengthExceededError,
    InvalidRequestError,
    ModelLoadError,
    ProviderTimeoutError,
    ProviderUnavailableError,
)
from inference.providers.airllm.adapter import AirLLMProvider, _EngineWorker, _WorkerClosed
from inference.providers.airllm.client import AirLLMClient
from tests.mocks.airllm import FakeAirLLMRuntime, SlowAirLLMRuntime
from tests.support import make_client


def _settings(*, models: bool = True) -> AirLLMSettings:
    return AirLLMSettings(
        _env_file=None,
        models=(
            [
                AirLLMModelConfig(
                    model_id="tiny",
                    reference="org/tiny-model",
                    context_window=2048,
                    max_output_tokens=64,
                    parameter_count=1_000_000,
                )
            ]
            if models
            else []
        ),
        generation_timeout_seconds=5,
        load_timeout_seconds=5,
    )


def _provider(runtime: FakeAirLLMRuntime, *, models: bool = True) -> AirLLMProvider:
    return AirLLMProvider(_settings(models=models), runtime=runtime)


async def _wait_until(predicate, *, limit_seconds: float = 2.0) -> None:
    deadline = asyncio.get_running_loop().time() + limit_seconds
    while not predicate():
        if asyncio.get_running_loop().time() >= deadline:
            raise AssertionError("timed out waiting for the expected state")
        await asyncio.sleep(0.01)


def _request(model: str = "tiny", **parameters) -> InferenceRequest:
    return InferenceRequest(
        model=model,
        messages=[ChatMessage(role=MessageRole.USER, content="hi")],
        parameters=GenerationParameters(**parameters),
    )


class _FakeTokenIds:
    def __init__(self, length: int) -> None:
        self.shape = (1, length)


class _FakeTokenizer:
    def __call__(self, texts, **kwargs):
        token_count = len(texts[0].split())
        if kwargs.get("truncation"):
            token_count = min(token_count, kwargs["max_length"])
        return {"input_ids": _FakeTokenIds(token_count)}


class _FakeModel:
    def __init__(self) -> None:
        self.tokenizer = _FakeTokenizer()
        self.device = None

    def generate(self, *args, **kwargs):
        raise AssertionError("generation must not run for an oversized prompt")


class _LoadedFakeAirLLMClient(AirLLMClient):
    """Production AirLLM tokenization with a fake resident model."""

    def __init__(self) -> None:
        super().__init__()
        self._model = _FakeModel()
        self._reference = "org/tiny-model"
        self._max_sequence_length = 8

    def is_available(self) -> bool:
        return True

    def unavailable_reason(self) -> str | None:
        return None

    def library_version(self) -> str | None:
        return "fake"


@pytest.mark.asyncio
@pytest.mark.skipif(
    importlib.util.find_spec("airllm") is not None,
    reason="airllm is installed in this environment",
)
async def test_missing_library_is_reported_without_crashing():
    provider = AirLLMProvider(AirLLMSettings(_env_file=None))

    report = await provider.health()
    assert report.status is HealthStatus.UNHEALTHY
    assert "install" in report.details

    with pytest.raises(ProviderUnavailableError):
        await provider.discover_models()


@pytest.mark.asyncio
async def test_health_is_degraded_when_no_models_are_configured():
    provider = _provider(FakeAirLLMRuntime(), models=False)
    report = await provider.health()
    assert report.status is HealthStatus.DEGRADED
    assert "no models are configured" in (report.message or "")


@pytest.mark.asyncio
async def test_discovery_exposes_only_truthful_capabilities():
    provider = _provider(FakeAirLLMRuntime())
    model = (await provider.discover_models())[0]

    assert model.model_id == "tiny"
    assert model.state is ModelState.NOT_LOADED
    assert model.capabilities.supports(Capability.TEXT_GENERATION) is True
    assert model.capabilities.supports(Capability.STREAMING) is True
    assert model.capabilities.supports(Capability.MODEL_LOADING) is True
    assert model.capabilities.supports(Capability.SEED) is True
    assert model.capabilities.supports(Capability.TOP_K) is True
    # AirLLM has no native JSON mode, tools, stop sequences or penalties.
    assert model.capabilities.supports(Capability.STRUCTURED_OUTPUT) is False
    assert model.capabilities.supports(Capability.TOOL_CALLING) is False
    assert model.capabilities.supports(Capability.STOP_SEQUENCES) is False
    assert model.capabilities.supports(Capability.PENALTIES) is False


@pytest.mark.asyncio
async def test_public_projection_omits_checkpoint_reference():
    provider = _provider(FakeAirLLMRuntime())
    model = (await provider.discover_models())[0]
    assert "reference" not in model.metadata
    assert "org/tiny-model" not in model.model_dump_json()

    loaded = await provider.load_model("tiny")
    response = await provider.infer(_request(), loaded)
    assert "reference" not in response.metadata
    assert "org/tiny-model" not in response.model_dump_json()

    with make_client([provider]) as client:
        payload = {
            "models": client.get("/v1/models").json(),
            "providers": client.get("/v1/providers").json(),
        }

    serialized = json.dumps(payload)
    assert "reference" not in serialized
    assert "org/tiny-model" not in serialized


@pytest.mark.asyncio
async def test_oversized_prompt_is_a_context_length_error():
    provider = AirLLMProvider(_settings(), runtime=_LoadedFakeAirLLMClient())
    model = await provider.load_model("tiny")
    request = InferenceRequest(
        model="tiny",
        messages=[
            ChatMessage(
                role=MessageRole.USER,
                content=" ".join(["token"] * 20),
            )
        ],
        parameters=GenerationParameters(max_tokens=4),
    )

    for call in (
        lambda: provider.infer(request, model),
        lambda: _consume_stream(provider.stream(request, model)),
    ):
        with pytest.raises(ContextLengthExceededError) as excinfo:
            await call()
        assert excinfo.value.details["context_window"] == 8
        assert excinfo.value.details["max_new_tokens"] == 4
        assert excinfo.value.details["prompt_tokens"] > 4

    await provider.shutdown()


async def _consume_stream(stream):
    return [chunk async for chunk in stream]


@pytest.mark.asyncio
async def test_load_then_infer_through_the_runtime():
    runtime = FakeAirLLMRuntime()
    provider = _provider(runtime)

    loaded = await provider.load_model("tiny")
    assert loaded.state is ModelState.LOADED
    assert runtime.loaded == "org/tiny-model"
    assert runtime.load_kwargs["max_sequence_length"] == 2048

    response = await provider.infer(_request(), loaded)
    assert response.output.text == "hello from airllm"
    assert response.finish_reason is FinishReason.STOP
    assert response.metadata["usage_source"] == "tokenizer"


@pytest.mark.asyncio
async def test_inference_requires_a_loaded_model():
    provider = _provider(FakeAirLLMRuntime())
    model = (await provider.discover_models())[0]

    with pytest.raises(ModelLoadError):
        await provider.infer(_request(), model)


@pytest.mark.asyncio
async def test_streaming_yields_tokens_and_a_terminal_chunk():
    provider = _provider(FakeAirLLMRuntime())
    model = await provider.load_model("tiny")

    chunks = [chunk async for chunk in provider.stream(_request(), model)]

    assert "".join(chunk.delta for chunk in chunks) == "hello from airllm"
    assert chunks[-1].finish_reason is FinishReason.STOP
    assert chunks[-1].delta == ""


@pytest.mark.asyncio
async def test_unload_resets_model_state():
    runtime = FakeAirLLMRuntime()
    provider = _provider(runtime)
    await provider.load_model("tiny")
    await provider.unload_model("tiny")

    assert runtime.unloaded == 1
    model = (await provider.discover_models())[0]
    assert model.state is ModelState.NOT_LOADED


@pytest.mark.asyncio
async def test_unsupported_parameter_is_rejected_at_the_adapter_boundary():
    provider = _provider(FakeAirLLMRuntime())
    model = await provider.load_model("tiny")

    with pytest.raises(CapabilityNotSupportedError):
        await provider.infer(_request(stop=["END"]), model)


@pytest.mark.asyncio
async def test_tool_history_and_named_messages_are_rejected():
    provider = _provider(FakeAirLLMRuntime())
    model = await provider.load_model("tiny")

    named = InferenceRequest(
        model="tiny",
        messages=[ChatMessage(role=MessageRole.USER, content="hi", name="scout")],
    )
    with pytest.raises(InvalidRequestError) as named_error:
        await provider.infer(named, model)
    assert named_error.value.details["unsupported"] == "message_names"

    history = InferenceRequest(
        model="tiny",
        messages=[
            ChatMessage(role=MessageRole.USER, content="hi"),
            ChatMessage(role=MessageRole.TOOL, content="result", tool_call_id="call_1"),
        ],
    )
    with pytest.raises(InvalidRequestError) as history_error:
        await provider.infer(history, model)
    assert history_error.value.details["unsupported"] == "tool_history"


@pytest.mark.asyncio
async def test_sampling_parameters_need_a_positive_temperature():
    provider = _provider(FakeAirLLMRuntime())
    model = await provider.load_model("tiny")

    with pytest.raises(InvalidRequestError) as excinfo:
        await provider.infer(_request(top_p=0.9), model)
    assert "temperature" in excinfo.value.message


@pytest.mark.asyncio
async def test_unavailable_runtime_blocks_loading():
    runtime = FakeAirLLMRuntime(available=False)
    provider = _provider(runtime)

    with pytest.raises(ProviderUnavailableError):
        await provider.load_model("tiny")


def test_adapter_exposes_runtime_version_and_resources():
    provider = _provider(FakeAirLLMRuntime())
    assert provider.version == "3.0.0-fake"
    resources = provider.resources()
    assert resources is not None
    assert resources.cpu_count == 4


@pytest.mark.asyncio
async def test_stream_timeout_does_not_leak_a_non_daemon_thread():
    """A timed-out stream must not leave the old asyncio.to_thread bridge behind."""

    class TimedOutStream(FakeAirLLMRuntime):
        def __init__(self) -> None:
            super().__init__(tokens=("first", "second"), text="firstsecond")
            self.finished = threading.Event()

        def generate_stream(self, *args, **kwargs):
            try:
                yield "first"
                time.sleep(0.35)
                yield "second"
            finally:
                self.finished.set()

    before = {id(thread) for thread in threading.enumerate()}
    runtime = TimedOutStream()
    settings = _settings().model_copy(update={"generation_timeout_seconds": 0.1})
    provider = AirLLMProvider(settings, runtime=runtime)
    model = await provider.load_model("tiny")

    with pytest.raises(ProviderTimeoutError):
        _ = [chunk async for chunk in provider.stream(_request(), model)]

    leaked = [
        thread
        for thread in threading.enumerate()
        if id(thread) not in before
        and thread is not threading.main_thread()
        and not thread.daemon
    ]
    assert leaked == []
    engine_threads = [thread for thread in threading.enumerate() if thread.name == "airllm-engine"]
    assert engine_threads
    assert all(thread.daemon for thread in engine_threads)
    await asyncio.wait_for(provider.shutdown(), timeout=2.0)


@pytest.mark.asyncio
async def test_cancelled_stream_stops_and_does_not_leak_a_non_daemon_thread():
    """Closing an SSE stream must stop its producer without leaking a thread."""

    class CancelledStream(FakeAirLLMRuntime):
        def __init__(self) -> None:
            super().__init__(tokens=("one", "two", "three"), text="onetwothree")
            self.finished = threading.Event()

        def generate_stream(self, *args, **kwargs):
            try:
                for token in self.tokens:
                    time.sleep(0.05)
                    yield token
            finally:
                self.finished.set()

    before = {id(thread) for thread in threading.enumerate()}
    runtime = CancelledStream()
    provider = _provider(runtime)
    model = await provider.load_model("tiny")
    stream = provider.stream(_request(), model)

    first = await stream.__anext__()
    assert first.delta == "one"
    await stream.aclose()
    await _wait_until(runtime.finished.is_set)

    leaked = [
        thread
        for thread in threading.enumerate()
        if id(thread) not in before
        and thread is not threading.main_thread()
        and not thread.daemon
    ]
    assert leaked == []
    await asyncio.wait_for(provider.shutdown(), timeout=2.0)


@pytest.mark.asyncio
async def test_slow_consumer_does_not_hold_the_engine_lock_for_inference():
    """Once generation is done, a paused client must not own the engine lock."""

    class FastStream(FakeAirLLMRuntime):
        def __init__(self) -> None:
            super().__init__(tokens=("a", "b", "c"), text="abc")
            self.finished = threading.Event()

        def generate_stream(self, *args, **kwargs):
            try:
                yield from super().generate_stream(*args, **kwargs)
            finally:
                self.finished.set()

    runtime = FastStream()
    provider = _provider(runtime)
    model = await provider.load_model("tiny")
    stream = provider.stream(_request(), model)

    first = await stream.__anext__()
    assert first.delta == "a"
    await _wait_until(runtime.finished.is_set)

    # The client is paused with the stream still open. The worker has finished
    # generating, so the engine lock must be free and inference must proceed.
    assert provider._lock.locked() is False
    response = await asyncio.wait_for(provider.infer(_request(), model), timeout=1.0)
    assert response.output.text == "abc"

    rest = [chunk async for chunk in stream]
    assert "".join(chunk.delta for chunk in rest) == "bc"
    await provider.shutdown()


@pytest.mark.asyncio
async def test_shutdown_does_not_wait_for_a_stuck_stream():
    """Shutdown must return even when generation is blocked inside the runtime."""

    class StuckStream(FakeAirLLMRuntime):
        def __init__(self) -> None:
            super().__init__(tokens=("late",), text="late")
            self.started = threading.Event()
            self.release = threading.Event()

        def generate_stream(self, *args, **kwargs):
            self.started.set()
            self.release.wait(timeout=5.0)
            yield "late"

    runtime = StuckStream()
    provider = _provider(runtime)
    model = await provider.load_model("tiny")
    stream = provider.stream(_request(), model)
    pending = asyncio.create_task(stream.__anext__())

    await _wait_until(runtime.started.is_set)
    started = asyncio.get_running_loop().time()
    await asyncio.wait_for(provider.shutdown(), timeout=2.0)
    assert asyncio.get_running_loop().time() - started < 1.8

    runtime.release.set()
    pending.cancel()
    await asyncio.gather(pending, return_exceptions=True)
    await stream.aclose()


@pytest.mark.asyncio
async def test_runtime_errors_are_not_relabelled_as_a_shutdown():
    class ExplodingRuntime(FakeAirLLMRuntime):
        def generate(self, *args, **kwargs):
            raise RuntimeError("torch exploded")

    provider = _provider(ExplodingRuntime())
    model = await provider.load_model("tiny")

    with pytest.raises(RuntimeError, match="torch exploded"):
        await provider.infer(_request(), model)

    await provider.shutdown()


@pytest.mark.asyncio
async def test_generation_timeout_never_overlaps_two_generations():
    """A timeout must not hand the resident model to a second generation."""
    runtime = SlowAirLLMRuntime(delay=1.0)
    settings = AirLLMSettings(
        _env_file=None,
        models=[
            AirLLMModelConfig(
                model_id="tiny",
                reference="org/tiny-model",
                context_window=2048,
                max_output_tokens=64,
            )
        ],
        generation_timeout_seconds=0.2,
        load_timeout_seconds=0.2,
    )
    provider = AirLLMProvider(settings, runtime=runtime)
    runtime.loaded = "org/tiny-model"
    model = (await provider.discover_models())[0]

    results = await asyncio.gather(
        provider.infer(_request(), model),
        provider.infer(_request(), model),
        return_exceptions=True,
    )

    assert runtime.max_concurrent == 1
    assert [type(result).__name__ for result in results] == [
        "ProviderTimeoutError",
        "ProviderTimeoutError",
    ]
    assert all(isinstance(result, ProviderTimeoutError) for result in results)


@pytest.mark.asyncio
async def test_shutdown_closes_the_engine_after_a_timeout():
    """Shutdown must not deadlock behind a generation that timed out."""
    runtime = SlowAirLLMRuntime(delay=0.2)
    settings = AirLLMSettings(
        _env_file=None,
        models=[
            AirLLMModelConfig(
                model_id="tiny", reference="org/tiny-model", context_window=512
            )
        ],
        generation_timeout_seconds=0.05,
    )
    provider = AirLLMProvider(settings, runtime=runtime)
    runtime.loaded = "org/tiny-model"
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderTimeoutError):
        await provider.infer(_request(), model)

    await provider.shutdown()
    assert runtime.unloaded == 1


class _GatedQueue(queue.Queue):
    """A job queue that holds the first job until the test opens the gate.

    Used to stand between ``submit``'s closed check and its queue put, which is
    where a shutdown can otherwise slip in and strand the job behind the sentinel.
    """

    def __init__(self) -> None:
        super().__init__()
        self.block = False
        self.entered = threading.Event()
        self.gate = threading.Event()

    def put(self, item, block=True, timeout=None):
        if item is not None and self.block:
            self.block = False
            self.entered.set()
            assert self.gate.wait(5.0)
        super().put(item, block=block, timeout=timeout)


def test_a_job_submitted_as_shutdown_starts_never_stays_pending():
    """A submit that wins the closed check must still run before the sentinel."""
    worker = _EngineWorker()
    gated = _GatedQueue()
    gated.block = True
    worker._jobs = gated
    outcome: dict[str, object] = {}

    def submit() -> None:
        try:
            outcome["future"] = worker.submit(lambda: 42)
        except _WorkerClosed as exc:
            outcome["closed"] = exc

    submitter = threading.Thread(target=submit, daemon=True)
    submitter.start()
    assert gated.entered.wait(2.0)

    stopper = threading.Thread(target=worker.shutdown, daemon=True)
    stopper.start()
    deadline = time.monotonic() + 0.3
    while not worker._closed and time.monotonic() < deadline:
        time.sleep(0.005)
    gated.gate.set()

    submitter.join(2.0)
    stopper.join(2.0)
    assert not submitter.is_alive()
    assert not stopper.is_alive()

    accepted = outcome.get("future")
    if accepted is None:
        assert isinstance(outcome.get("closed"), _WorkerClosed)
    else:
        assert accepted.result(timeout=1.0) == 42


@pytest.mark.asyncio
async def test_inference_timeout_covers_waiting_for_the_engine_lock():
    """A queued request must not wait longer than the generation budget."""
    runtime = FakeAirLLMRuntime()
    settings = _settings().model_copy(update={"generation_timeout_seconds": 0.1})
    provider = AirLLMProvider(settings, runtime=runtime)
    model = await provider.load_model("tiny")

    await provider._lock.acquire()
    try:
        with pytest.raises(ProviderTimeoutError):
            await asyncio.wait_for(provider.infer(_request(), model), timeout=1.0)
    finally:
        provider._lock.release()
    await provider.shutdown()


@pytest.mark.asyncio
async def test_load_timeout_covers_waiting_for_the_engine_lock():
    runtime = FakeAirLLMRuntime()
    settings = _settings().model_copy(update={"load_timeout_seconds": 0.1})
    provider = AirLLMProvider(settings, runtime=runtime)

    await provider._lock.acquire()
    try:
        with pytest.raises(ModelLoadError):
            await asyncio.wait_for(provider.load_model("tiny"), timeout=1.0)
    finally:
        provider._lock.release()

    assert provider._state["tiny"] is ModelState.ERROR
    await provider.shutdown()


class _UnreadableStateRuntime(FakeAirLLMRuntime):
    """A runtime whose ``is_loaded`` starts failing, as a dying engine would."""

    def __init__(self) -> None:
        super().__init__()
        self.fail = False

    def is_loaded(self, reference: str) -> bool:
        if self.fail:
            raise RuntimeError("runtime is gone")
        return super().is_loaded(reference)


@pytest.mark.asyncio
async def test_a_runtime_that_cannot_report_state_still_times_out_cleanly():
    """A failing ``is_loaded`` must not replace the timeout or strand the state."""
    runtime = _UnreadableStateRuntime()
    settings = _settings().model_copy(update={"load_timeout_seconds": 0.1})
    provider = AirLLMProvider(settings, runtime=runtime)

    await provider._lock.acquire()
    try:
        # Let the load pass its "already resident?" check, then kill the runtime
        # so only the timeout branch's own state read fails.
        loading = asyncio.create_task(provider.load_model("tiny"))
        await asyncio.sleep(0)
        runtime.fail = True
        with pytest.raises(ModelLoadError):
            await asyncio.wait_for(loading, timeout=1.0)
        assert provider._state["tiny"] is ModelState.ERROR

        runtime.loaded = "org/tiny-model"
        provider._loaded_model_id = "tiny"
        provider._state["tiny"] = ModelState.LOADED
        with pytest.raises(ProviderTimeoutError):
            await asyncio.wait_for(provider.unload_model("tiny"), timeout=1.0)
        assert provider._state["tiny"] is ModelState.LOADED
        assert provider._loaded_model_id == "tiny"
    finally:
        provider._lock.release()

    await provider.shutdown()


@pytest.mark.asyncio
async def test_a_load_timeout_that_left_the_model_resident_stays_unloadable():
    """A timed-out load that still landed must not strand the resident model."""
    runtime = FakeAirLLMRuntime()
    settings = _settings().model_copy(update={"load_timeout_seconds": 0.1})
    provider = AirLLMProvider(settings, runtime=runtime)

    await provider._lock.acquire()
    try:
        loading = asyncio.create_task(provider.load_model("tiny"))
        await asyncio.sleep(0)
        # The load that held the engine finished while this one waited.
        runtime.loaded = "org/tiny-model"
        with pytest.raises(ModelLoadError):
            await asyncio.wait_for(loading, timeout=1.0)
        assert provider._state["tiny"] is ModelState.LOADED
        assert provider._loaded_model_id == "tiny"
    finally:
        provider._lock.release()

    await provider.unload_model("tiny")
    assert runtime.unloaded == 1
    await provider.shutdown()


@pytest.mark.asyncio
async def test_unload_timeout_covers_waiting_for_the_engine_lock():
    runtime = FakeAirLLMRuntime()
    settings = _settings().model_copy(update={"load_timeout_seconds": 0.1})
    provider = AirLLMProvider(settings, runtime=runtime)
    await provider.load_model("tiny")

    await provider._lock.acquire()
    try:
        with pytest.raises(ProviderTimeoutError):
            await asyncio.wait_for(provider.unload_model("tiny"), timeout=1.0)
    finally:
        provider._lock.release()

    assert provider._loaded_model_id == "tiny"
    await provider.shutdown()
