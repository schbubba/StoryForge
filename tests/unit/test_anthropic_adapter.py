"""The Anthropic Messages API adapter, driven by a stub transport.

Every test runs against ``httpx.MockTransport`` so no network and no key are
needed. The adapter must translate the Messages API into the common inference
contract, and must fail loudly on a reply it cannot interpret.
"""

import json

import httpx
import pytest

from inference.configuration.settings import AnthropicSettings
from inference.contracts import (
    Capability,
    ChatMessage,
    FinishReason,
    GenerationParameters,
    HealthStatus,
    InferenceRequest,
    MessageRole,
    ModelCapabilities,
    ModelInfo,
    ModelState,
    ResponseFormat,
    ResponseFormatType,
    ToolCall,
    ToolChoice,
    ToolDefinition,
)
from inference.contracts.exceptions import (
    CapabilityNotSupportedError,
    ContextLengthExceededError,
    InvalidRequestError,
    ProviderAuthenticationError,
    ProviderExecutionError,
    ProviderProtocolError,
    ResourceExhaustedError,
)
from inference.integrations import KNOWN_ADAPTERS, load_file, shipped_catalog
from inference.integrations.routes import Routes
from inference.providers.anthropic import AnthropicHTTPClient, AnthropicProvider
from inference.providers.anthropic.client import API_VERSION
from inference.providers.openai_compatible.verification import check_endpoint
from inference.providers.registration import ADAPTER_REGISTRY

ROUTES = Routes(chat="v1/messages", models="v1/models", health="v1/models")

CAPABILITIES = [
    Capability.TEXT_GENERATION.value,
    Capability.CHAT.value,
    Capability.STREAMING.value,
    Capability.TOOL_CALLING.value,
    Capability.STOP_SEQUENCES.value,
    Capability.TOP_K.value,
]


def _definition():
    path = shipped_catalog() / "inference" / "anthropic" / "integration.yaml"
    return load_file(path, adapters=KNOWN_ADAPTERS).definition


def _model(model_id: str = "claude-test") -> ModelInfo:
    return ModelInfo(
        model_id=model_id,
        provider_id="anthropic",
        state=ModelState.UNMANAGED,
        capabilities=ModelCapabilities(values=list(CAPABILITIES)),
    )


def _provider(handler, *, api_key: str | None = "sk-ant-test", **overrides):
    settings = AnthropicSettings(
        _env_file=None,
        enabled=True,
        base_url="https://anthropic.test",
        api_key=api_key,
        **overrides,
    )
    client = AnthropicHTTPClient(
        base_url=settings.base_url,
        api_key=settings.api_key,
        messages_path=ROUTES.chat,
        models_path=ROUTES.models,
        health_path=ROUTES.health,
        transport=httpx.MockTransport(handler),
    )
    return AnthropicProvider(settings, client=client, routes=ROUTES)


def _request(*messages: ChatMessage, model: str = "claude-test", **parameters):
    return InferenceRequest(
        model=model,
        messages=list(messages),
        parameters=GenerationParameters(**parameters),
    )


def _reply(requests: list[httpx.Request], body: dict, status: int = 200):
    def handle(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        return httpx.Response(status, json=body)

    return handle


def _sse(frames: list[dict]) -> bytes:
    return "".join(
        f"event: {frame.get('type', 'message')}\ndata: {json.dumps(frame)}\n\n"
        for frame in frames
    ).encode()


# -- request serialization -------------------------------------------------


@pytest.mark.asyncio
async def test_system_messages_become_one_top_level_field() -> None:
    seen: list[httpx.Request] = []
    provider = _provider(
        _reply(
            seen,
            {
                "type": "message",
                "content": [{"type": "text", "text": "Paris"}],
                "stop_reason": "end_turn",
                "usage": {"input_tokens": 4, "output_tokens": 1},
            },
        )
    )
    request = _request(
        ChatMessage(role=MessageRole.SYSTEM, content="Be terse."),
        ChatMessage(role=MessageRole.SYSTEM, content="Answer in French."),
        ChatMessage(role=MessageRole.USER, content="Capital of France?"),
    )

    await provider.infer(request, _model())

    payload = json.loads(seen[0].content)
    assert payload["system"] == "Be terse.\n\nAnswer in French."
    assert payload["messages"] == [
        {"role": "user", "content": "Capital of France?"}
    ]
    # Anthropic requires a cap, so the adapter supplies its own when unset.
    assert payload["max_tokens"] == 4096
    assert payload["stream"] is False


@pytest.mark.asyncio
async def test_generation_parameters_map_to_messages_fields() -> None:
    seen: list[httpx.Request] = []
    provider = _provider(
        _reply(
            seen,
            {
                "type": "message",
                "content": [{"type": "text", "text": "ok"}],
                "stop_reason": "stop_sequence",
                "usage": {"input_tokens": 2, "output_tokens": 1},
            },
        )
    )
    request = _request(
        ChatMessage(role=MessageRole.USER, content="Hi"),
        max_tokens=64,
        temperature=0.2,
        top_p=0.9,
        top_k=5,
        stop=["END"],
    )

    await provider.infer(request, _model())

    payload = json.loads(seen[0].content)
    assert payload["max_tokens"] == 64
    assert payload["temperature"] == 0.2
    assert payload["top_p"] == 0.9
    assert payload["top_k"] == 5
    assert payload["stop_sequences"] == ["END"]
    for unsupported in ("seed", "presence_penalty", "frequency_penalty", "logprobs"):
        assert unsupported not in payload


@pytest.mark.asyncio
async def test_tool_definitions_and_choice_use_the_messages_shape() -> None:
    seen: list[httpx.Request] = []
    provider = _provider(
        _reply(
            seen,
            {
                "type": "message",
                "content": [
                    {"type": "tool_use", "id": "toolu_1", "name": "lookup", "input": {"q": "x"}}
                ],
                "stop_reason": "tool_use",
                "usage": {"input_tokens": 3, "output_tokens": 2},
            },
        )
    )
    tool = ToolDefinition(
        name="lookup", description="Find one record.", parameters={"type": "object"}
    )
    request = _request(
        ChatMessage(role=MessageRole.USER, content="Find it"),
        tools=[tool],
        tool_choice=ToolChoice.REQUIRED,
    )

    response = await provider.infer(request, _model())

    payload = json.loads(seen[0].content)
    assert payload["tools"] == [
        {
            "name": "lookup",
            "description": "Find one record.",
            "input_schema": {"type": "object"},
        }
    ]
    assert payload["tool_choice"] == {"type": "any"}
    assert response.finish_reason is FinishReason.TOOL_CALLS
    assert response.output.tool_calls == [
        ToolCall(id="toolu_1", name="lookup", arguments={"q": "x"})
    ]


@pytest.mark.asyncio
async def test_tool_history_becomes_content_blocks() -> None:
    seen: list[httpx.Request] = []
    provider = _provider(
        _reply(
            seen,
            {
                "type": "message",
                "content": [{"type": "text", "text": "It is 12."}],
                "stop_reason": "end_turn",
                "usage": {"input_tokens": 5, "output_tokens": 2},
            },
        )
    )
    request = _request(
        ChatMessage(role=MessageRole.USER, content="What is the time?"),
        ChatMessage(
            role=MessageRole.ASSISTANT,
            content="Let me check.",
            tool_calls=[ToolCall(id="toolu_1", name="clock", arguments={})],
        ),
        ChatMessage(role=MessageRole.TOOL, tool_call_id="toolu_1", content="12:00"),
    )

    await provider.infer(request, _model())

    payload = json.loads(seen[0].content)
    assert payload["messages"][1] == {
        "role": "assistant",
        "content": [
            {"type": "text", "text": "Let me check."},
            {"type": "tool_use", "id": "toolu_1", "name": "clock", "input": {}},
        ],
    }
    assert payload["messages"][2] == {
        "role": "user",
        "content": [
            {"type": "tool_result", "tool_use_id": "toolu_1", "content": "12:00"}
        ],
    }


# -- response parsing ------------------------------------------------------


@pytest.mark.asyncio
async def test_stop_reason_and_usage_are_mapped() -> None:
    provider = _provider(
        _reply(
            [],
            {
                "type": "message",
                "model": "claude-test",
                "content": [{"type": "text", "text": "A long answer"}],
                "stop_reason": "max_tokens",
                "usage": {"input_tokens": 7, "output_tokens": 9},
            },
        )
    )

    response = await provider.infer(
        _request(ChatMessage(role=MessageRole.USER, content="Go")), _model()
    )

    assert response.output.text == "A long answer"
    assert response.finish_reason is FinishReason.LENGTH
    assert response.usage.prompt_tokens == 7
    assert response.usage.completion_tokens == 9
    assert response.usage.total_tokens == 16
    assert response.metadata["stop_reason_raw"] == "max_tokens"


@pytest.mark.asyncio
async def test_an_empty_reply_is_a_protocol_error() -> None:
    provider = _provider(
        _reply(
            [],
            {
                "type": "message",
                "content": [],
                "stop_reason": "end_turn",
                "usage": {"input_tokens": 1, "output_tokens": 0},
            },
        )
    )

    with pytest.raises(ProviderProtocolError):
        await provider.infer(
            _request(ChatMessage(role=MessageRole.USER, content="Go")), _model()
        )


# -- streaming -------------------------------------------------------------


@pytest.mark.asyncio
async def test_stream_translates_text_and_reports_usage() -> None:
    frames = [
        {
            "type": "message_start",
            "message": {"model": "claude-test", "usage": {"input_tokens": 6}},
        },
        {"type": "content_block_start", "index": 0, "content_block": {"type": "text", "text": ""}},
        {"type": "content_block_delta", "index": 0, "delta": {"type": "text_delta", "text": "Pa"}},
        {"type": "content_block_delta", "index": 0, "delta": {"type": "text_delta", "text": "ris"}},
        {"type": "content_block_stop", "index": 0},
        {
            "type": "message_delta",
            "delta": {"stop_reason": "end_turn"},
            "usage": {"output_tokens": 2},
        },
        {"type": "message_stop"},
    ]
    provider = _provider(lambda request: httpx.Response(200, content=_sse(frames)))

    chunks = [
        chunk
        async for chunk in provider.stream(
            _request(ChatMessage(role=MessageRole.USER, content="Capital?")), _model()
        )
    ]

    assert "".join(chunk.delta for chunk in chunks) == "Paris"
    final = chunks[-1]
    assert final.finish_reason is FinishReason.STOP
    assert final.usage is not None
    assert final.usage.prompt_tokens == 6
    assert final.usage.completion_tokens == 2


@pytest.mark.asyncio
async def test_an_in_stream_error_frame_fails_loudly() -> None:
    frames = [
        {"type": "message_start", "message": {"usage": {"input_tokens": 1}}},
        {
            "type": "error",
            "error": {"type": "overloaded_error", "message": "Overloaded"},
        },
    ]
    provider = _provider(lambda request: httpx.Response(200, content=_sse(frames)))

    with pytest.raises(ProviderExecutionError) as caught:
        async for _ in provider.stream(
            _request(ChatMessage(role=MessageRole.USER, content="Go")), _model()
        ):
            pass
    assert "Overloaded" in str(caught.value)


@pytest.mark.asyncio
async def test_a_stream_without_message_stop_is_an_error() -> None:
    frames = [
        {"type": "message_start", "message": {"usage": {"input_tokens": 1}}},
        {
            "type": "content_block_delta",
            "index": 0,
            "delta": {"type": "text_delta", "text": "Pa"},
        },
        {
            "type": "message_delta",
            "delta": {"stop_reason": "end_turn"},
            "usage": {"output_tokens": 1},
        },
    ]
    provider = _provider(lambda request: httpx.Response(200, content=_sse(frames)))

    with pytest.raises(ProviderProtocolError):
        async for _ in provider.stream(
            _request(ChatMessage(role=MessageRole.USER, content="Go")), _model()
        ):
            pass


# -- headers and errors ----------------------------------------------------


@pytest.mark.asyncio
async def test_headers_carry_the_key_and_the_version() -> None:
    seen: list[httpx.Request] = []

    def handle(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(200, json={"data": []})

    client = AnthropicHTTPClient(
        base_url="https://anthropic.test",
        api_key="sk-ant-test",
        messages_path=ROUTES.chat,
        models_path=ROUTES.models,
        health_path=ROUTES.health,
        transport=httpx.MockTransport(handle),
    )

    await client.health()
    await client.aclose()

    assert seen[0].headers["x-api-key"] == "sk-ant-test"
    assert seen[0].headers["anthropic-version"] == API_VERSION
    assert "authorization" not in seen[0].headers
    assert seen[0].url.path == "/v1/models"


@pytest.mark.asyncio
async def test_a_rejected_key_is_an_authentication_error() -> None:
    provider = _provider(
        _reply(
            [],
            {"type": "error", "error": {"type": "authentication_error", "message": "bad key"}},
            status=401,
        )
    )

    with pytest.raises(ProviderAuthenticationError):
        await provider.infer(
            _request(ChatMessage(role=MessageRole.USER, content="Go")), _model()
        )


@pytest.mark.asyncio
async def test_a_rate_limit_is_a_resource_error() -> None:
    provider = _provider(
        _reply(
            [],
            {"type": "error", "error": {"type": "rate_limit_error", "message": "slow down"}},
            status=429,
        )
    )

    with pytest.raises(ResourceExhaustedError):
        await provider.infer(
            _request(ChatMessage(role=MessageRole.USER, content="Go")), _model()
        )


@pytest.mark.asyncio
async def test_an_over_long_prompt_is_a_context_error() -> None:
    provider = _provider(
        _reply(
            [],
            {
                "type": "error",
                "error": {
                    "type": "invalid_request_error",
                    "message": "prompt is too long: 300000 tokens > 200000 maximum",
                },
            },
            status=400,
        )
    )

    with pytest.raises(ContextLengthExceededError):
        await provider.infer(
            _request(ChatMessage(role=MessageRole.USER, content="Go")), _model()
        )


# -- capabilities ----------------------------------------------------------


@pytest.mark.asyncio
async def test_structured_output_and_streaming_tools_are_rejected() -> None:
    provider = _provider(lambda request: httpx.Response(200, json={}))
    structured = _request(
        ChatMessage(role=MessageRole.USER, content="Give JSON"),
        response_format=ResponseFormat(type=ResponseFormatType.JSON_OBJECT),
    )
    with pytest.raises(CapabilityNotSupportedError):
        await provider.infer(structured, _model())

    streamed_tools = _request(
        ChatMessage(role=MessageRole.USER, content="Find it"),
        tools=[ToolDefinition(name="lookup")],
    )
    with pytest.raises(InvalidRequestError):
        async for _ in provider.stream(streamed_tools, _model()):
            pass


@pytest.mark.asyncio
async def test_model_discovery_claims_only_the_contract() -> None:
    provider = _provider(
        lambda request: httpx.Response(
            200,
            json={
                "data": [
                    {
                        "id": "claude-sonnet-4-5",
                        "display_name": "Claude Sonnet 4.5",
                        "type": "model",
                    }
                ]
            },
        )
    )

    models = await provider.discover_models()

    assert [model.model_id for model in models] == ["claude-sonnet-4-5"]
    assert models[0].capabilities.supports(Capability.TOOL_CALLING)
    assert not models[0].capabilities.supports(Capability.STRUCTURED_OUTPUT)
    assert not models[0].capabilities.supports(Capability.REASONING)
    assert provider.capabilities().supports(Capability.TOP_K)


@pytest.mark.asyncio
async def test_health_reports_a_bad_key() -> None:
    provider = _provider(
        _reply(
            [],
            {"type": "error", "error": {"type": "authentication_error", "message": "bad key"}},
            status=401,
        )
    )

    report = await provider.health()

    assert report.status is HealthStatus.UNHEALTHY
    assert "credentials" in (report.message or "")


# -- definition and registration ------------------------------------------


@pytest.mark.asyncio
async def test_tool_arguments_are_never_dropped_silently() -> None:
    provider = _provider(
        _reply(
            [],
            {
                "type": "message",
                "content": [
                    {"type": "tool_use", "id": "toolu_a", "name": "lookup", "input": "oops"},
                    {
                        "type": "tool_use",
                        "id": "toolu_b",
                        "name": "lookup",
                        "input": '{"q": "x"}',
                    },
                ],
                "stop_reason": "tool_use",
                "usage": {"input_tokens": 1, "output_tokens": 2},
            },
        )
    )

    response = await provider.infer(
        _request(ChatMessage(role=MessageRole.USER, content="Go")), _model()
    )

    first, second = response.output.tool_calls
    assert first.arguments == {}
    assert first.raw_arguments == "oops"
    assert second.arguments == {"q": "x"}
    assert second.raw_arguments is None


@pytest.mark.asyncio
async def test_an_empty_tool_result_is_sent_unchanged() -> None:
    seen: list[httpx.Request] = []
    provider = _provider(
        _reply(
            seen,
            {
                "type": "message",
                "content": [{"type": "text", "text": "ok"}],
                "stop_reason": "end_turn",
                "usage": {"input_tokens": 3, "output_tokens": 1},
            },
        )
    )
    request = _request(
        ChatMessage(role=MessageRole.USER, content="Run it"),
        ChatMessage(
            role=MessageRole.ASSISTANT,
            tool_calls=[ToolCall(id="toolu_1", name="run", arguments={})],
        ),
        ChatMessage(role=MessageRole.TOOL, tool_call_id="toolu_1"),
    )

    await provider.infer(request, _model())

    payload = json.loads(seen[0].content)
    assert payload["messages"][2] == {
        "role": "user",
        "content": [{"type": "tool_result", "tool_use_id": "toolu_1", "content": ""}],
    }


@pytest.mark.asyncio
async def test_model_discovery_follows_the_cursor() -> None:
    seen: list[httpx.Request] = []

    def handle(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        if "after_id" in request.url.params:
            return httpx.Response(
                200,
                json={"data": [{"id": "claude-b"}], "has_more": False},
            )
        return httpx.Response(
            200,
            json={
                "data": [{"id": "claude-a"}],
                "has_more": True,
                "last_id": "claude-a",
            },
        )

    provider = _provider(handle)

    models = await provider.discover_models()

    assert [model.model_id for model in models] == ["claude-a", "claude-b"]
    assert seen[0].url.params["limit"] == "100"
    assert seen[1].url.params["after_id"] == "claude-a"


@pytest.mark.asyncio
async def test_a_system_only_request_is_rejected_locally() -> None:
    provider = _provider(lambda request: httpx.Response(200, json={}))

    with pytest.raises(InvalidRequestError):
        await provider.infer(
            _request(ChatMessage(role=MessageRole.SYSTEM, content="Be terse.")),
            _model(),
        )


@pytest.mark.asyncio
async def test_more_than_four_stop_sequences_are_rejected() -> None:
    provider = _provider(lambda request: httpx.Response(200, json={}))

    with pytest.raises(InvalidRequestError):
        await provider.infer(
            _request(
                ChatMessage(role=MessageRole.USER, content="Go"),
                stop=["a", "b", "c", "d", "e"],
            ),
            _model(),
        )


@pytest.mark.asyncio
async def test_top_k_zero_is_rejected_locally() -> None:
    provider = _provider(lambda request: httpx.Response(200, json={}))

    with pytest.raises(InvalidRequestError):
        await provider.infer(
            _request(ChatMessage(role=MessageRole.USER, content="Go"), top_k=0),
            _model(),
        )


def test_the_shipped_definition_registers_its_own_adapter() -> None:
    definition = _definition()

    assert definition.adapter == "anthropic"
    assert definition.endpoint is not None
    assert definition.endpoint.default == "https://api.anthropic.com"
    assert definition.auth.schemes == ("api-key-header",)
    assert ADAPTER_REGISTRY["anthropic"].spec is KNOWN_ADAPTERS["anthropic"]
    assert ADAPTER_REGISTRY["anthropic"].probe_headers is not None
    assert ADAPTER_REGISTRY["anthropic"].probe_headers("sk-ant-test") == {
        "anthropic-version": API_VERSION,
        "x-api-key": "sk-ant-test",
    }


@pytest.mark.asyncio
async def test_an_endpoint_test_sends_the_anthropic_headers() -> None:
    seen: list[httpx.Request] = []

    def handle(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(200, json={"data": []})

    await check_endpoint(
        base_url="https://anthropic.test",
        headers=ADAPTER_REGISTRY["anthropic"].probe_headers("sk-ant-test"),
        routes=ROUTES,
        provider_id="anthropic",
        provider_name="Anthropic",
        transport=httpx.MockTransport(handle),
    )

    assert seen[0].headers["x-api-key"] == "sk-ant-test"
    assert seen[0].headers["anthropic-version"] == API_VERSION
    assert "authorization" not in seen[0].headers
