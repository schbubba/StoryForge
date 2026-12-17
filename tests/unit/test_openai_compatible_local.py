"""Generic local OpenAI-compatible provider coverage.

These tests keep the per-model capability and bounded metadata coverage that
applied to the shared OpenAI-compatible adapter, without a provider-specific
settings group.
"""

import asyncio
import json
import time

import httpx
import pytest

from inference.configuration.settings import OpenAISettings
from inference.contracts import (
    Capability,
    ChatMessage,
    GenerationParameters,
    HealthStatus,
    InferenceRequest,
    MessageRole,
    ResponseFormat,
    ResponseFormatType,
)
from inference.contracts.exceptions import (
    CapabilityNotSupportedError,
    InvalidRequestError,
    ProviderExecutionError,
    ProviderProtocolError,
    ProviderTimeoutError,
)
from inference.providers.openai_compatible.adapter import OpenAICompatibleProvider
from inference.providers.openai_compatible.client import OpenAIHTTPClient
from inference.services.container import build_container
from tests.support import (
    OPENAI_ROUTES,
    make_client,
    make_settings,
    unresponsive_server,
)

MODELS = {
    "object": "list",
    "data": [
        {"id": "local-model", "object": "model", "owned_by": "local"},
        {"id": "other-model", "object": "model", "owned_by": "local"},
    ],
}


def _settings(url: str, **overrides: object) -> OpenAISettings:
    values: dict[str, object] = {
        "request_timeout_seconds": 300.0,
        "health_timeout_seconds": 0.1,
        "discovery_timeout_seconds": 0.1,
        "connect_timeout_seconds": 0.1,
        "max_tokens_field": "max_tokens",
        "json_schema_supported": False,
        "degraded_on_503": True,
        "per_model_capabilities": True,
        "excluded_model_patterns": [],
    }
    values.update(overrides)
    return OpenAISettings(_env_file=None, base_url=url, **values)


def _provider(
    handler,
    *,
    url: str = "http://127.0.0.1:1234/v1",
    **overrides: object,
) -> OpenAICompatibleProvider:
    settings = _settings(url, **overrides)
    client = OpenAIHTTPClient(
        base_url=url,
        api_key=None,
        chat_path=OPENAI_ROUTES.chat,
        models_path=OPENAI_ROUTES.models,
        health_path=OPENAI_ROUTES.health,
        health_timeout=settings.health_timeout_seconds,
        provider_id="local",
        provider_name="Local OpenAI-compatible",
        transport=httpx.MockTransport(handler),
    )
    return OpenAICompatibleProvider(
        settings, client=client, provider_id="local", routes=OPENAI_ROUTES
    )


def _request(model: str = "local-model", **parameters):
    return InferenceRequest(
        model=model,
        messages=[ChatMessage(role=MessageRole.USER, content="Capital of France?")],
        parameters=GenerationParameters(**parameters),
    )


def _router(request: httpx.Request) -> httpx.Response:
    if request.url.path == "/v1/models":
        return httpx.Response(200, json=MODELS)
    return httpx.Response(
        200,
        json={
            "choices": [{"message": {"content": "Paris"}, "finish_reason": "stop"}],
            "usage": {"prompt_tokens": 4, "completion_tokens": 1, "total_tokens": 5},
        },
    )


def _completion_provider(body: dict[str, object]) -> OpenAICompatibleProvider:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        return httpx.Response(200, json=body)

    return _provider(handler)


def _streaming_provider(body: str) -> OpenAICompatibleProvider:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        return httpx.Response(
            200, text=body, headers={"content-type": "text/event-stream"}
        )

    return _provider(handler)


@pytest.mark.asyncio
async def test_reasoning_and_logprobs_are_opt_in_and_capability_gated():
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        return httpx.Response(
            200,
            json={
                "choices": [
                    {
                        "message": {
                            "content": "Paris",
                            "reasoning_content": "France's capital is Paris.",
                        },
                        "finish_reason": "stop",
                        "logprobs": {
                            "content": [
                                {
                                    "token": "Paris",
                                    "logprob": -0.2,
                                    "top_logprobs": [
                                        {"token": "Paris", "logprob": -0.2},
                                        {"token": "Lyon", "logprob": -2.0},
                                    ],
                                }
                            ]
                        },
                    }
                ],
                "usage": {"prompt_tokens": 4, "completion_tokens": 1},
            },
        )

    provider = _provider(
        handler,
        tool_capable_models=["local-*"],
        reasoning_capable_models=["local-*"],
        logprob_capable_models=["local-*"],
    )
    models = {model.model_id: model for model in await provider.discover_models()}
    model = models["local-model"]

    assert model.capabilities.supports(Capability.TOOL_CALLING)
    assert model.capabilities.supports(Capability.REASONING)
    assert model.capabilities.supports(Capability.LOGPROBS)
    assert not models["other-model"].capabilities.supports(Capability.TOOL_CALLING)

    result = await provider.infer(
        _request(include_reasoning=True, include_logprobs=True, top_logprobs=2),
        model,
    )
    assert result.output.text == "Paris"
    assert result.output.reasoning == "France's capital is Paris."
    assert result.output.logprobs is not None
    assert result.output.logprobs[0].token == "Paris"
    assert result.output.logprobs[0].top_logprobs[1].token == "Lyon"

    plain = await provider.infer(_request(), model)
    assert plain.output.reasoning is None
    assert plain.output.logprobs is None


@pytest.mark.asyncio
async def test_health_uses_short_timeout_against_unresponsive_server():
    with unresponsive_server() as url:
        provider = OpenAICompatibleProvider(
            _settings(url), provider_id="local", routes=OPENAI_ROUTES
        )
        try:
            started = time.monotonic()
            report = await provider.health()
            elapsed = time.monotonic() - started
        finally:
            await provider.shutdown()

    assert report.status is HealthStatus.UNHEALTHY
    assert "timed out" in (report.message or "").lower()
    assert url not in report.model_dump_json()
    assert "base_url" not in report.model_dump_json()
    assert elapsed < 1.0


@pytest.mark.asyncio
async def test_discovery_uses_bounded_timeout_against_unresponsive_server():
    with unresponsive_server() as url:
        provider = OpenAICompatibleProvider(
            _settings(url), provider_id="local", routes=OPENAI_ROUTES
        )
        try:
            started = time.monotonic()
            with pytest.raises(ProviderTimeoutError):
                await provider.discover_models()
            elapsed = time.monotonic() - started
        finally:
            await provider.shutdown()

    assert elapsed < 1.0


@pytest.mark.asyncio
async def test_startup_is_bounded_when_discovery_hangs():
    with unresponsive_server() as url:
        settings = _settings(url)
        provider = OpenAICompatibleProvider(
            settings, provider_id="local", routes=OPENAI_ROUTES
        )
        service_settings = make_settings(
            openai=settings, model_cache_ttl_seconds=0.0
        )

        started = time.monotonic()
        container = await asyncio.wait_for(
            build_container(service_settings, [provider]), timeout=2.0
        )
        elapsed = time.monotonic() - started
        await container.aclose()

    assert elapsed < 1.0


def test_metadata_route_is_bounded_when_health_hangs():
    with unresponsive_server() as url:
        provider = OpenAICompatibleProvider(
            _settings(url), provider_id="local", routes=OPENAI_ROUTES
        )
        with make_client([provider], model_cache_ttl_seconds=0.0) as client:
            started = time.monotonic()
            response = client.get("/v1/providers")
            elapsed = time.monotonic() - started

    assert response.status_code == 200
    assert url not in response.text
    assert "base_url" not in response.text
    assert elapsed < 2.0


@pytest.mark.asyncio
async def test_reasoning_request_is_rejected_when_not_advertised():
    provider = _provider(_router)
    model = (await provider.discover_models())[0]

    with pytest.raises(CapabilityNotSupportedError):
        await provider.infer(_request(include_reasoning=True), model)


@pytest.mark.asyncio
async def test_optional_capabilities_are_gated_per_model():
    provider = _provider(
        _router,
        stop_sequence_capable_models=["local-*"],
        structured_output_capable_models=["local-*"],
        message_name_capable_models=["local-model"],
    )
    models = {model.model_id: model for model in await provider.discover_models()}

    for capability in (
        Capability.STOP_SEQUENCES,
        Capability.STRUCTURED_OUTPUT,
        Capability.MESSAGE_NAMES,
    ):
        assert models["local-model"].capabilities.supports(capability)
        assert not models["other-model"].capabilities.supports(capability)


@pytest.mark.asyncio
async def test_stop_sequences_are_rejected_until_enabled_for_the_model():
    provider = _provider(_router)
    models = {model.model_id: model for model in await provider.discover_models()}

    with pytest.raises(CapabilityNotSupportedError) as excinfo:
        await provider.infer(_request(stop=["\n\n"]), models["local-model"])
    assert excinfo.value.details["unsupported"] == "stop_sequences"

    enabled = _provider(_router, stop_sequence_capable_models=["local-*"])
    models = {model.model_id: model for model in await enabled.discover_models()}
    response = await enabled.infer(_request(stop=["\n\n"]), models["local-model"])
    assert response.output.text == "Paris"


@pytest.mark.asyncio
async def test_json_schema_is_refused_explicitly():
    provider = _provider(_router, structured_output_capable_models=["local-*"])
    model = (await provider.discover_models())[0]

    with pytest.raises(CapabilityNotSupportedError) as excinfo:
        await provider.infer(
            _request(
                response_format=ResponseFormat(
                    type=ResponseFormatType.JSON_SCHEMA,
                    json_schema={"type": "object"},
                )
            ),
            model,
        )
    assert "json_schema" in excinfo.value.message


@pytest.mark.asyncio
async def test_tool_calling_is_gated_per_model():
    provider = _provider(_router, tool_capable_models=["local-*"])
    models = {model.model_id: model for model in await provider.discover_models()}
    tools = [{"name": "lookup", "description": "look up", "parameters": {}}]

    with pytest.raises(CapabilityNotSupportedError):
        await provider.infer(_request(model="other-model", tools=tools), models["other-model"])


@pytest.mark.asyncio
async def test_tool_history_is_rejected_for_a_non_tool_model():
    provider = _provider(_router, tool_capable_models=["local-*"])
    models = {model.model_id: model for model in await provider.discover_models()}
    request = InferenceRequest(
        model="other-model",
        messages=[
            ChatMessage(role=MessageRole.USER, content="hi"),
            ChatMessage(
                role=MessageRole.ASSISTANT,
                tool_calls=[{"id": "call_1", "name": "lookup"}],
            ),
        ],
    )

    with pytest.raises(InvalidRequestError) as excinfo:
        await provider.infer(request, models["other-model"])
    assert excinfo.value.details["unsupported"] == "tool_history"


@pytest.mark.asyncio
async def test_malformed_completion_details_bound_the_reported_keys():
    body = {"choices": ["Paris"], **{f"extra_{index}": index for index in range(50)}}
    provider = _completion_provider(body)
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderProtocolError) as excinfo:
        await provider.infer(_request(), model)
    assert len(excinfo.value.details["response_keys"]) == 20


@pytest.mark.asyncio
@pytest.mark.parametrize(
    "message",
    [
        {"content": None},
        {"content": None, "tool_calls": "abc"},
        {"content": None, "tool_calls": {"name": "lookup"}},
        {"content": None, "tool_calls": [1, 2]},
    ],
)
async def test_a_reply_with_neither_text_nor_usable_tool_calls_is_rejected(message):
    body = {"choices": [{"message": message, "finish_reason": "stop"}]}
    provider = _completion_provider(body)
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderProtocolError) as excinfo:
        await provider.infer(_request(), model)
    assert excinfo.value.code == "provider_protocol_error"


@pytest.mark.asyncio
async def test_streaming_rejects_non_object_choices():
    provider = _streaming_provider('data: {"choices": ["Paris"]}\n\ndata: [DONE]\n\n')
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderProtocolError) as excinfo:
        _ = [chunk async for chunk in provider.stream(_request(), model)]
    assert excinfo.value.code == "provider_protocol_error"


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("error", "expected"),
    [
        ("engine exploded", "engine exploded"),
        (["boom"], "boom"),
        ({"message": "engine exploded", "code": "internal"}, "engine exploded"),
        (7, "7"),
    ],
)
async def test_streaming_surfaces_error_frames_of_any_json_shape(error, expected):
    body = f"data: {json.dumps({'error': error})}\n\ndata: [DONE]\n\n"
    provider = _streaming_provider(body)
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderExecutionError) as excinfo:
        _ = [chunk async for chunk in provider.stream(_request(), model)]
    assert expected in excinfo.value.message


@pytest.mark.asyncio
async def test_streaming_accepts_an_explicitly_null_error_frame():
    body = (
        'data: {"error": null, "choices": [{"delta": {"content": "Par"}}]}\n\n'
        "data: [DONE]\n\n"
    )
    provider = _streaming_provider(body)
    model = (await provider.discover_models())[0]

    chunks = [chunk async for chunk in provider.stream(_request(), model)]
    assert "".join(chunk.delta for chunk in chunks) == "Par"


@pytest.mark.asyncio
@pytest.mark.parametrize(
    "frame",
    [
        {"choices": "nope"},
        {"choices": [{"delta": "Par"}]},
        {"choices": [{"delta": ["Par"]}]},
        {"choices": [{"delta": {"content": 42}}]},
        {"choices": [{"delta": {"content": ["Par"]}}]},
    ],
)
async def test_malformed_stream_frames_are_rejected(frame):
    body = f"data: {json.dumps(frame)}\n\ndata: [DONE]\n\n"
    provider = _streaming_provider(body)
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderProtocolError) as excinfo:
        _ = [chunk async for chunk in provider.stream(_request(), model)]
    assert excinfo.value.code == "provider_protocol_error"


@pytest.mark.asyncio
async def test_streaming_still_skips_frames_without_choices():
    body = (
        "data: {}\n\n"
        'data: {"choices": [], "usage": {"completion_tokens": 1}}\n\n'
        'data: {"choices": [{"delta": {"content": ""}}]}\n\n'
        'data: {"choices": [{"delta": {"content": "Par"}}]}'
        "\n\ndata: [DONE]\n\n"
    )
    provider = _streaming_provider(body)
    model = (await provider.discover_models())[0]

    chunks = [chunk async for chunk in provider.stream(_request(), model)]
    assert "".join(chunk.delta for chunk in chunks) == "Par"
    assert any(chunk.usage is not None for chunk in chunks)


@pytest.mark.asyncio
async def test_a_completion_body_carrying_an_error_is_rejected():
    body = {
        "choices": [{"message": {"content": "Paris"}, "finish_reason": "stop"}],
        "error": "engine restarted mid-request",
    }
    provider = _completion_provider(body)
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderExecutionError) as excinfo:
        await provider.infer(_request(), model)
    assert "engine restarted mid-request" in excinfo.value.message
