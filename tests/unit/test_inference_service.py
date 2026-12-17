import pytest

from inference.contracts import (
    Capability,
    ChatMessage,
    FinishReason,
    GenerationParameters,
    InferenceRequest,
    MessageRole,
    ModelState,
    ResponseFormat,
    ResponseFormatType,
    StreamEventType,
)
from inference.contracts.exceptions import (
    CapabilityNotSupportedError,
    InvalidRequestError,
    ModelLoadError,
    ModelNotFoundError,
    ProviderExecutionError,
    ProviderUnavailableError,
)
from inference.services.container import ServiceContainer, build_container
from tests.mocks.providers import MockProvider, make_model
from tests.support import make_settings


async def _container(*providers: MockProvider, **overrides) -> ServiceContainer:
    return await build_container(make_settings(**overrides), list(providers))


def _request(model: str | None = "mock-7b", **parameters) -> InferenceRequest:
    return InferenceRequest(
        model=model,
        messages=[ChatMessage(role=MessageRole.USER, content="hello world")],
        parameters=GenerationParameters(**parameters),
    )


@pytest.mark.asyncio
async def test_normal_inference_returns_text_provider_and_usage():
    container = await _container(MockProvider())
    response = await container.inference.infer(_request())

    assert response.provider_id == "mock"
    assert response.model_id == "mock-7b"
    assert response.output.text == "mock[mock-7b]: hello world"
    assert response.usage.completion_tokens > 0
    assert response.latency_ms is not None and response.latency_ms >= 0
    assert response.request_id


@pytest.mark.asyncio
async def test_streaming_emits_metadata_deltas_and_done():
    container = await _container(MockProvider())
    events = [event async for event in container.inference.stream(_request())]

    assert events[0].type is StreamEventType.METADATA
    assert events[-1].type is StreamEventType.DONE
    assert events[-1].finish_reason.value == "stop"
    deltas = "".join(event.delta for event in events if event.type is StreamEventType.DELTA)
    assert deltas == "mock[mock-7b]: hello world"
    assert [event.index for event in events if event.type is StreamEventType.DELTA] == list(
        range(len(deltas.split(" ")))
    )


@pytest.mark.asyncio
async def test_unsupported_capability_is_rejected_before_the_provider_runs():
    container = await _container(MockProvider())
    request = _request(
        response_format=ResponseFormat(type=ResponseFormatType.JSON_OBJECT)
    )

    with pytest.raises(CapabilityNotSupportedError) as excinfo:
        await container.inference.infer(request)
    assert excinfo.value.details["missing"] == [Capability.STRUCTURED_OUTPUT.value]


class NoFinishProvider(MockProvider):
    """A provider whose stream closes after its deltas, with no finish frame."""

    async def stream(self, request, model):
        async for chunk in super().stream(request, model):
            if chunk.finish_reason is None:
                yield chunk


@pytest.mark.asyncio
async def test_a_stream_without_a_finish_reason_is_an_error():
    container = await _container(NoFinishProvider())

    events = [event async for event in container.inference.stream(_request())]

    assert events[-1].type is StreamEventType.ERROR
    assert events[-1].error.code == "provider_protocol_error"
    assert all(event.type is not StreamEventType.DONE for event in events)
    assert container.metrics.counter(
        "inference_requests_total",
        {"provider": "mock", "operation": "stream", "outcome": "error"},
    ) == 1
    assert container.metrics.counter(
        "inference_requests_total",
        {"provider": "mock", "operation": "stream", "outcome": "success"},
    ) == 0


@pytest.mark.asyncio
async def test_streaming_requires_streaming_capability():
    container = await _container(
        MockProvider(models=[make_model("no-stream", streaming=False)])
    )
    with pytest.raises(CapabilityNotSupportedError):
        _ = [event async for event in container.inference.stream(_request("no-stream"))]


@pytest.mark.asyncio
async def test_prepare_stream_rejects_bad_requests_before_any_event():
    container = await _container(MockProvider())
    with pytest.raises(ModelNotFoundError):
        await container.inference.prepare_stream(_request("ghost"))


@pytest.mark.asyncio
async def test_provider_unavailable_scenario():
    container = await _container(MockProvider(healthy=False))
    with pytest.raises(ProviderUnavailableError):
        await container.inference.infer(_request())


@pytest.mark.asyncio
async def test_unknown_model_is_reported():
    container = await _container(MockProvider())
    with pytest.raises(ModelNotFoundError):
        await container.inference.infer(_request("ghost"))


@pytest.mark.asyncio
async def test_provider_errors_are_preserved():
    upstream = ProviderExecutionError(
        "upstream exploded", provider_id="mock", model_id="mock-7b"
    )
    container = await _container(MockProvider(fail_with=upstream))

    with pytest.raises(ProviderExecutionError) as excinfo:
        await container.inference.infer(_request())
    assert excinfo.value is upstream


@pytest.mark.asyncio
async def test_unexpected_provider_exceptions_are_normalized():
    container = await _container(MockProvider(fail_with=RuntimeError("kaboom")))

    with pytest.raises(ProviderExecutionError) as excinfo:
        await container.inference.infer(_request())
    assert excinfo.value.details["error"] == "RuntimeError"
    assert isinstance(excinfo.value.__cause__, RuntimeError)


@pytest.mark.asyncio
async def test_not_loaded_model_is_loaded_after_explicit_opt_in():
    provider = MockProvider(models=[make_model("cold", state=ModelState.NOT_LOADED)])
    container = await _container(provider, auto_load_models=True)

    response = await container.inference.infer(_request("cold"))
    assert provider.load_calls == 1
    assert response.model_id == "cold"


@pytest.mark.asyncio
async def test_auto_load_is_off_by_default():
    provider = MockProvider(models=[make_model("cold", state=ModelState.NOT_LOADED)])
    container = await _container(provider)

    with pytest.raises(ModelLoadError) as excinfo:
        await container.inference.infer(_request("cold"))
    assert provider.load_calls == 0
    assert excinfo.value.details["setting"] == "auto_load_models"
    # The refusal has to name the ways an operator can make the model usable.
    assert "POST /v1/providers/mock/models/cold/load" in excinfo.value.message
    assert "auto_load_models in /v1/admin/config" in excinfo.value.message


@pytest.mark.asyncio
async def test_streaming_tool_calls_are_rejected_explicitly():
    container = await _container(
        MockProvider(models=[make_model("tools", tool_calling=True)])
    )
    request = InferenceRequest(
        model="tools",
        messages=[ChatMessage(role=MessageRole.USER, content="hi")],
        parameters=GenerationParameters(tools=[{"name": "lookup"}]),
    )

    with pytest.raises(InvalidRequestError) as excinfo:
        _ = [event async for event in container.inference.stream(request)]
    assert "Streaming tool calls" in excinfo.value.message


@pytest.mark.asyncio
async def test_advertised_structured_output_is_honoured():
    container = await _container(
        MockProvider(models=[make_model("json", structured_output=True)])
    )
    request = _request(
        "json", response_format=ResponseFormat(type=ResponseFormatType.JSON_OBJECT)
    )

    response = await container.inference.infer(request)
    assert response.output.structured == {
        "mock_text": "mock[json]: hello world"
    }


@pytest.mark.asyncio
async def test_advertised_tool_calling_is_honoured():
    container = await _container(
        MockProvider(models=[make_model("tools", tool_calling=True)])
    )
    request = InferenceRequest(
        model="tools",
        messages=[ChatMessage(role=MessageRole.USER, content="hi")],
        parameters=GenerationParameters(tools=[{"name": "lookup"}]),
    )

    response = await container.inference.infer(request)
    assert response.finish_reason is FinishReason.TOOL_CALLS
    assert response.output.tool_calls[0].name == "lookup"


@pytest.mark.asyncio
async def test_provider_rejects_sampling_it_cannot_honour():
    container = await _container(MockProvider())

    with pytest.raises(InvalidRequestError) as excinfo:
        await container.inference.infer(_request(temperature=0.7))
    assert "temperature" in excinfo.value.message


@pytest.mark.asyncio
async def test_streaming_structured_output_is_rejected():
    container = await _container(
        MockProvider(models=[make_model("json", structured_output=True)])
    )
    request = _request(
        "json", response_format=ResponseFormat(type=ResponseFormatType.JSON_OBJECT)
    )

    with pytest.raises(InvalidRequestError) as excinfo:
        _ = [event async for event in container.inference.stream(request)]
    assert "Structured output cannot be streamed" in excinfo.value.message


@pytest.mark.asyncio
async def test_selection_can_resolve_a_model_when_none_is_named():
    provider = MockProvider(
        models=[
            make_model("plain"),
            make_model("tools", tool_calling=True),
        ]
    )
    container = await _container(provider)
    request = InferenceRequest(
        messages=[ChatMessage(role=MessageRole.USER, content="hi")],
        selection={"required_capabilities": [Capability.TOOL_CALLING]},
    )

    response = await container.inference.infer(request)
    assert response.model_id == "tools"


@pytest.mark.asyncio
async def test_metrics_record_requests_and_tokens():
    container = await _container(MockProvider())
    await container.inference.infer(_request())

    assert (
        container.metrics.counter(
            "inference_requests_total",
            {"provider": "mock", "operation": "infer", "outcome": "success"},
        )
        == 1
    )
    _, count = container.metrics.histogram(
        "inference_request_duration_seconds", {"provider": "mock", "operation": "infer"}
    )
    assert count == 1
    assert container.metrics.counter(
        "inference_tokens_total", {"provider": "mock", "kind": "completion"}
    ) > 0


@pytest.mark.asyncio
async def test_streaming_records_the_same_tokens_as_buffered_inference():
    def tokens(container: ServiceContainer, kind: str) -> float:
        return container.metrics.counter(
            "inference_tokens_total", {"provider": "mock", "kind": kind}
        )

    streamed = await _container(MockProvider())
    _ = [event async for event in streamed.inference.stream(_request())]
    buffered = await _container(MockProvider())
    await buffered.inference.infer(_request())

    # A streamed request costs the same prompt tokens as a buffered one, so the
    # metric must not depend on which endpoint the client used.
    assert tokens(streamed, "prompt") == tokens(buffered, "prompt") == 2
    assert tokens(streamed, "completion") == tokens(buffered, "completion") > 0
