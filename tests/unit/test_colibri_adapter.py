import json

import httpx
import pytest

from inference.configuration.settings import ColibriSettings
from inference.contracts import (
    Capability,
    ChatMessage,
    FinishReason,
    GenerationParameters,
    HealthStatus,
    InferenceRequest,
    MessageRole,
    ModelState,
    ResponseFormat,
    ResponseFormatType,
)
from inference.contracts.exceptions import (
    CapabilityNotSupportedError,
    InvalidRequestError,
    ProviderExecutionError,
    ProviderProtocolError,
    ProviderUnavailableError,
)
from inference.providers.openai_compatible.adapter import OpenAICompatibleProvider
from inference.providers.openai_compatible.client import OpenAIHTTPClient
from tests.support import COLIBRI_ROUTES, make_client

MODELS = {
    "object": "list",
    "data": [
        {
            "id": "glm-5.2-colibri",
            "object": "model",
            "owned_by": "colibri",
            "context_length": 65536,
            "max_model_len": 65536,
        },
        {"id": "olmoe-colibri", "object": "model", "owned_by": "colibri"},
    ],
}


def _provider(
    handler,
    *,
    base_url: str | None = "http://colibri.test",
    **overrides: object,
) -> OpenAICompatibleProvider:
    """The shared adapter with Colibri's settings group and routes."""
    options: dict[str, object] = {
        "tool_capable_models": ["glm-*"],
        "max_tokens_field": "max_tokens",
        "json_schema_supported": False,
        "degraded_on_503": True,
        "per_model_capabilities": True,
        "excluded_model_patterns": [],
    }
    options.update(overrides)
    settings = ColibriSettings(_env_file=None, base_url=base_url, **options)
    client = OpenAIHTTPClient(
        base_url=base_url or "http://unused.test",
        api_key=None,
        chat_path=COLIBRI_ROUTES.chat,
        models_path=COLIBRI_ROUTES.models,
        health_path=COLIBRI_ROUTES.health,
        health_timeout=settings.health_timeout_seconds,
        provider_id="colibri",
        provider_name=settings.display_name,
        transport=httpx.MockTransport(handler),
    )
    return OpenAICompatibleProvider(
        settings, client=client, provider_id="colibri", routes=COLIBRI_ROUTES
    )


def _request(model: str = "glm-5.2-colibri", **parameters) -> InferenceRequest:
    return InferenceRequest(
        model=model,
        messages=[ChatMessage(role=MessageRole.USER, content="Capital of France?")],
        parameters=GenerationParameters(**parameters),
    )


def _optional_router(request: httpx.Request) -> httpx.Response:
    if request.url.path == "/health":
        return httpx.Response(200, json={"status": "ok"})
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


def _router(request: httpx.Request) -> httpx.Response:
    if request.url.path == "/health":
        return httpx.Response(200, json={"status": "ok"})
    if request.url.path == "/v1/models":
        return httpx.Response(200, json=MODELS)
    if request.url.path == "/v1/chat/completions":
        return httpx.Response(
            200,
            json={
                "choices": [
                    {"message": {"content": "Paris"}, "finish_reason": "stop"}
                ],
                "usage": {"prompt_tokens": 4, "completion_tokens": 1, "total_tokens": 5},
            },
        )
    return httpx.Response(404, json={"error": {"message": "not found"}})


@pytest.mark.asyncio
async def test_reasoning_and_logprobs_are_opt_in_and_capability_gated():
    provider = _provider(
        _optional_router,
        reasoning_capable_models=["glm-*"],
        logprob_capable_models=["glm-*"],
    )
    model = next(
        item for item in await provider.discover_models() if item.model_id == "glm-5.2-colibri"
    )
    assert model.capabilities.supports(Capability.REASONING)
    assert model.capabilities.supports(Capability.LOGPROBS)

    result = await provider.infer(
        _request(include_reasoning=True, include_logprobs=True, top_logprobs=2), model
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
async def test_reasoning_request_is_rejected_when_not_advertised():
    provider = _provider(_optional_router)
    model = next(
        item for item in await provider.discover_models() if item.model_id == "glm-5.2-colibri"
    )
    with pytest.raises(CapabilityNotSupportedError):
        await provider.infer(_request(include_reasoning=True), model)


@pytest.mark.asyncio
async def test_health_reports_healthy_and_unhealthy_states():
    healthy = _provider(_router)
    report = await healthy.health()
    assert report.status is HealthStatus.HEALTHY

    def restarting(request: httpx.Request) -> httpx.Response:
        return httpx.Response(503, json={"status": "restarting"})

    degraded = await _provider(restarting).health()
    assert degraded.status is HealthStatus.DEGRADED
    assert "restarting" in (degraded.message or "")

    unconfigured = await _provider(_router, base_url=None).health()
    assert unconfigured.status is HealthStatus.UNHEALTHY
    assert (
        unconfigured.details["environment_variable"] == "INFERENCE_COLIBRI_BASE_URL"
    )


@pytest.mark.asyncio
async def test_public_projection_omits_internal_health_and_provider_diagnostics():
    internal_url = "http://colibri.internal:8000"

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/health":
            return httpx.Response(
                200,
                json={
                    "status": "ok",
                    "version": "9.9",
                    "server_path": "/srv/private/colibri.sock",
                },
            )
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        return _router(request)

    provider = _provider(handler, base_url=internal_url)
    with make_client([provider]) as client:
        payload = {
            "health": client.get("/v1/health").json(),
            "providers": client.get("/v1/providers").json(),
            "provider": client.get("/v1/providers/colibri").json(),
        }

    serialized = json.dumps(payload)
    assert internal_url not in serialized
    assert "base_url" not in serialized
    assert "/srv/private" not in serialized


@pytest.mark.asyncio
async def test_discovery_maps_metadata_and_capabilities():
    provider = _provider(_router)
    models = {model.model_id: model for model in await provider.discover_models()}

    glm = models["glm-5.2-colibri"]
    assert glm.context_window == 65536
    assert glm.state is ModelState.UNMANAGED
    assert glm.capabilities.supports(Capability.STREAMING) is True
    assert glm.capabilities.supports(Capability.TOOL_CALLING) is True  # "glm-*"
    assert glm.capabilities.supports(Capability.MODEL_LOADING) is False
    # Colibri ignores seeds and has no top_k: both are rejected, not dropped.
    assert glm.capabilities.supports(Capability.SEED) is False
    assert glm.capabilities.supports(Capability.TOP_K) is False
    # Optional engine features are not claimed unless configured for the model.
    assert glm.capabilities.supports(Capability.STOP_SEQUENCES) is False
    assert glm.capabilities.supports(Capability.STRUCTURED_OUTPUT) is False
    assert glm.capabilities.supports(Capability.MESSAGE_NAMES) is False

    olmoe = models["olmoe-colibri"]
    assert olmoe.capabilities.supports(Capability.TOOL_CALLING) is False
    assert olmoe.context_window is None


@pytest.mark.asyncio
async def test_optional_capabilities_are_never_claimed_by_default():
    provider = _provider(_router)
    model = (await provider.discover_models())[0]

    assert model.capabilities.supports(Capability.TEXT_GENERATION) is True
    assert model.capabilities.supports(Capability.CHAT) is True
    assert model.capabilities.supports(Capability.STREAMING) is True
    for capability in (
        Capability.STOP_SEQUENCES,
        Capability.STRUCTURED_OUTPUT,
        Capability.MESSAGE_NAMES,
    ):
        assert model.capabilities.supports(capability) is False


@pytest.mark.asyncio
async def test_optional_capabilities_are_enabled_per_model():
    provider = _provider(
        _router,
        stop_sequence_capable_models=["glm-*"],
        structured_output_capable_models=["glm-5.2-*"],
        message_name_capable_models=["glm-5.2-colibri"],
    )
    models = {model.model_id: model for model in await provider.discover_models()}

    glm = models["glm-5.2-colibri"]
    assert glm.capabilities.supports(Capability.STOP_SEQUENCES) is True
    assert glm.capabilities.supports(Capability.STRUCTURED_OUTPUT) is True
    assert glm.capabilities.supports(Capability.MESSAGE_NAMES) is True

    # A model matching none of the patterns gains none of the optional claims.
    olmoe = models["olmoe-colibri"]
    assert olmoe.capabilities.supports(Capability.STOP_SEQUENCES) is False
    assert olmoe.capabilities.supports(Capability.STRUCTURED_OUTPUT) is False
    assert olmoe.capabilities.supports(Capability.MESSAGE_NAMES) is False


@pytest.mark.asyncio
async def test_stop_sequences_are_rejected_until_enabled_for_the_model():
    provider = _provider(_router)
    model = (await provider.discover_models())[0]

    with pytest.raises(CapabilityNotSupportedError) as excinfo:
        await provider.infer(_request(stop=["\n\n"]), model)
    assert excinfo.value.details["unsupported"] == "stop_sequences"

    enabled = _provider(_router, stop_sequence_capable_models=["glm-*"])
    model = (await enabled.discover_models())[0]
    response = await enabled.infer(_request(stop=["\n\n"]), model)
    assert response.output.text == "Paris"


@pytest.mark.asyncio
async def test_provider_capabilities_are_the_union_of_currently_discovered_models():
    provider = _provider(_router)
    # Nothing is claimed before the provider has actually listed its models.
    assert provider.capabilities().values == []

    models = await provider.discover_models()
    union = sorted({value for model in models for value in model.capabilities.values})
    assert provider.capabilities().values == union
    assert Capability.TOOL_CALLING.value in provider.capabilities().values


@pytest.mark.asyncio
async def test_provider_capabilities_follow_a_changed_model_set():
    served = {"models": [{"id": "glm-5.2-colibri"}]}

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(
                200, json={"object": "list", "data": served["models"]}
            )
        return _router(request)

    provider = _provider(handler)
    await provider.discover_models()
    assert Capability.TOOL_CALLING.value in provider.capabilities().values

    # Replacing the served model must remove capabilities only the old model had.
    served["models"] = [{"id": "olmoe-colibri"}]
    models = await provider.discover_models()
    expected = sorted({value for model in models for value in model.capabilities.values})
    assert provider.capabilities().values == expected
    assert Capability.TOOL_CALLING.value not in provider.capabilities().values

    # An empty model list must clear the snapshot instead of preserving the union.
    served["models"] = []
    assert await provider.discover_models() == []
    assert provider.capabilities().values == []


@pytest.mark.asyncio
async def test_failed_model_refresh_clears_stale_capabilities():
    state = {"fail": False}

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            if state["fail"]:
                return httpx.Response(
                    500, json={"error": {"message": "discovery failed"}}
                )
            return httpx.Response(200, json=MODELS)
        return _router(request)

    provider = _provider(handler)
    await provider.discover_models()
    assert Capability.TOOL_CALLING.value in provider.capabilities().values

    state["fail"] = True
    with pytest.raises(ProviderExecutionError):
        await provider.discover_models()

    assert provider.capabilities().values == []


@pytest.mark.asyncio
async def test_provider_capabilities_do_not_claim_model_specific_features():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200, json={"object": "list", "data": [{"id": "olmoe-colibri"}]}
        )

    provider = _provider(handler)
    await provider.discover_models()
    values = provider.capabilities().values

    assert Capability.TOOL_CALLING.value not in values
    assert Capability.STREAMING.value in values


@pytest.mark.asyncio
async def test_unconfigured_provider_cannot_discover_models():
    provider = _provider(_router, base_url=None)
    with pytest.raises(ProviderUnavailableError):
        await provider.discover_models()


@pytest.mark.asyncio
async def test_inference_is_normalized_to_common_contract():
    provider = _provider(_router)
    model = next(
        model for model in await provider.discover_models() if model.model_id.startswith("glm")
    )

    response = await provider.infer(_request(), model)

    assert response.output.text == "Paris"
    assert response.finish_reason is FinishReason.STOP
    assert response.usage.total_tokens == 5
    assert response.metadata["engine"] == "colibri"
    assert response.provider_id == "colibri"


@pytest.mark.asyncio
async def test_json_object_response_is_parsed_into_structured_output():
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        return httpx.Response(
            200,
            json={
                "choices": [
                    {
                        "message": {"content": '{"name": "Ada"}'},
                        "finish_reason": "stop",
                    }
                ]
            },
        )

    provider = _provider(handler, structured_output_capable_models=["glm-*"])
    model = (await provider.discover_models())[0]
    response = await provider.infer(
        _request(response_format=ResponseFormat(type=ResponseFormatType.JSON_OBJECT)),
        model,
    )
    assert response.output.structured == {"name": "Ada"}


@pytest.mark.asyncio
async def test_json_object_request_rejects_a_non_json_response():
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        return httpx.Response(
            200,
            json={
                "choices": [
                    {"message": {"content": "not json"}, "finish_reason": "stop"}
                ]
            },
        )

    provider = _provider(handler, structured_output_capable_models=["glm-*"])
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderProtocolError):
        await provider.infer(
            _request(response_format=ResponseFormat(type=ResponseFormatType.JSON_OBJECT)),
            model,
        )


@pytest.mark.asyncio
async def test_json_schema_is_refused_explicitly():
    provider = _provider(_router, structured_output_capable_models=["glm-*"])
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
async def test_token_penalties_are_refused_not_ignored():
    provider = _provider(_router)
    model = (await provider.discover_models())[0]

    with pytest.raises(CapabilityNotSupportedError):
        await provider.infer(_request(presence_penalty=0.5), model)


@pytest.mark.asyncio
async def test_tool_calling_is_gated_per_model():
    provider = _provider(_router)
    models = {model.model_id: model for model in await provider.discover_models()}
    tools = [{"name": "lookup", "description": "look up", "parameters": {}}]

    with pytest.raises(CapabilityNotSupportedError):
        await provider.infer(_request(tools=tools), models["olmoe-colibri"])


@pytest.mark.asyncio
async def test_tool_history_is_rejected_for_a_non_tool_model():
    provider = _provider(_router)
    models = {model.model_id: model for model in await provider.discover_models()}
    request = InferenceRequest(
        model="olmoe-colibri",
        messages=[
            ChatMessage(role=MessageRole.USER, content="hi"),
            ChatMessage(
                role=MessageRole.ASSISTANT,
                tool_calls=[{"id": "call_1", "name": "lookup"}],
            ),
        ],
    )

    with pytest.raises(InvalidRequestError) as excinfo:
        await provider.infer(request, models["olmoe-colibri"])
    assert excinfo.value.details["unsupported"] == "tool_history"


@pytest.mark.asyncio
async def test_streaming_maps_deltas_and_reports_usage():
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        body = (
            'data: {"choices":[{"delta":{"content":"Par"},"index":0}]}\n\n'
            'data: {"choices":[{"delta":{"content":"is"},"index":0}]}\n\n'
            'data: {"choices":[{"delta":{},"finish_reason":"stop","index":0}],'
            '"usage":{"prompt_tokens":4,"completion_tokens":2,"total_tokens":6}}\n\n'
            "data: [DONE]\n\n"
        )
        return httpx.Response(200, text=body, headers={"content-type": "text/event-stream"})

    provider = _provider(handler)
    model = (await provider.discover_models())[0]
    chunks = [chunk async for chunk in provider.stream(_request(), model)]

    assert "".join(chunk.delta for chunk in chunks) == "Paris"
    assert chunks[-1].finish_reason is FinishReason.STOP
    assert chunks[-1].usage is not None and chunks[-1].usage.completion_tokens == 2


@pytest.mark.asyncio
async def test_streaming_tools_are_refused():
    provider = _provider(_router)
    models = {model.model_id: model for model in await provider.discover_models()}
    request = _request(tools=[{"name": "lookup"}])

    with pytest.raises(InvalidRequestError):
        _ = [chunk async for chunk in provider.stream(request, models["glm-5.2-colibri"])]


@pytest.mark.asyncio
async def test_model_lifecycle_is_not_owned_by_this_service():
    provider = _provider(_router)
    model = (await provider.discover_models())[0]
    with pytest.raises(CapabilityNotSupportedError):
        await provider.load_model(model.model_id)
    with pytest.raises(CapabilityNotSupportedError):
        await provider.unload_model(model.model_id)


def _completion_handler(body: dict[str, object]):
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        return httpx.Response(200, json=body)

    return handler


def _stream_handler(body: str):
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        return httpx.Response(200, text=body, headers={"content-type": "text/event-stream"})

    return handler


@pytest.mark.asyncio
@pytest.mark.parametrize(
    "body",
    [
        {"choices": ["Paris"]},
        {"choices": [{"finish_reason": "stop"}]},
        {"choices": [{"message": "Paris", "finish_reason": "stop"}]},
        {"choices": [{"message": {"content": 42}, "finish_reason": "stop"}]},
        {"choices": [{"message": {"content": [{"type": "text"}]}, "finish_reason": "stop"}]},
    ],
)
async def test_malformed_completion_bodies_fail_instead_of_returning_empty_success(body):
    provider = _provider(_completion_handler(body))
    model = next(
        item for item in await provider.discover_models() if item.model_id == "glm-5.2-colibri"
    )

    with pytest.raises(ProviderProtocolError) as excinfo:
        await provider.infer(_request(), model)
    assert excinfo.value.code == "provider_protocol_error"
    assert excinfo.value.details["response_keys"] == ["choices"]


@pytest.mark.asyncio
async def test_malformed_completion_details_bound_the_reported_keys():
    body = {"choices": ["Paris"], **{f"extra_{index}": index for index in range(50)}}
    provider = _provider(_completion_handler(body))
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderProtocolError) as excinfo:
        await provider.infer(_request(), model)
    assert len(excinfo.value.details["response_keys"]) == 20


@pytest.mark.asyncio
async def test_null_content_with_tool_calls_is_not_a_protocol_error():
    body = {
        "choices": [
            {
                "message": {
                    "content": None,
                    "tool_calls": [
                        {
                            "id": "call_1",
                            "type": "function",
                            "function": {"name": "lookup", "arguments": "{\"q\": 1}"},
                        }
                    ],
                },
                "finish_reason": "tool_calls",
            }
        ]
    }
    provider = _provider(_completion_handler(body))
    model = next(
        item for item in await provider.discover_models() if item.model_id == "glm-5.2-colibri"
    )

    response = await provider.infer(_request(), model)

    assert response.output.text == ""
    assert response.output.tool_calls[0].name == "lookup"
    assert response.finish_reason is FinishReason.TOOL_CALLS


@pytest.mark.asyncio
async def test_streaming_rejects_non_object_choices():
    body = 'data: {"choices": ["Paris"]}\n\ndata: [DONE]\n\n'
    provider = _provider(_stream_handler(body))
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
    provider = _provider(_stream_handler(body))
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
    provider = _provider(_stream_handler(body))
    model = (await provider.discover_models())[0]

    chunks = [chunk async for chunk in provider.stream(_request(), model)]
    assert "".join(chunk.delta for chunk in chunks) == "Par"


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
    provider = _provider(_completion_handler(body))
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderProtocolError) as excinfo:
        await provider.infer(_request(), model)
    assert excinfo.value.code == "provider_protocol_error"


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
    provider = _provider(_stream_handler(body))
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
        'data: {"choices": [{"delta": {"content": "Par"}}]}\n\n'
        "data: [DONE]\n\n"
    )
    provider = _provider(_stream_handler(body))
    model = (await provider.discover_models())[0]

    chunks = [chunk async for chunk in provider.stream(_request(), model)]
    assert "".join(chunk.delta for chunk in chunks) == "Par"
    assert any(chunk.usage is not None for chunk in chunks)


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("reason", "expected"),
    [("length", FinishReason.LENGTH), ("content_filter", FinishReason.CONTENT_FILTER)],
)
async def test_an_empty_reply_stopped_by_a_cap_is_a_completion(reason, expected):
    # The shared adapter treats a token cap and a content filter as normal
    # completions, so Colibri no longer raises on them.
    body = {"choices": [{"message": {"content": ""}, "finish_reason": reason}]}
    provider = _provider(_completion_handler(body))
    model = (await provider.discover_models())[0]

    response = await provider.infer(_request(), model)

    assert response.output.text == ""
    assert response.finish_reason is expected


@pytest.mark.asyncio
async def test_a_completion_body_carrying_an_error_is_rejected():
    body = {
        "choices": [{"message": {"content": "Paris"}, "finish_reason": "stop"}],
        "error": "engine restarted mid-request",
    }
    provider = _provider(_completion_handler(body))
    model = (await provider.discover_models())[0]

    with pytest.raises(ProviderExecutionError) as excinfo:
        await provider.infer(_request(), model)
    assert "engine restarted mid-request" in excinfo.value.message
