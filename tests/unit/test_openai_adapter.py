"""The hosted OpenAI-compatible adapter, driven by a stub server.

Every test runs against ``httpx.MockTransport`` so no network and no key are
needed. The adapter must map the OpenAI chat contract into the common inference
contract, and must fail loudly on a reply it cannot interpret.
"""

import json

import httpx
import pytest

from inference.configuration.settings import OpenAISettings
from inference.contracts import (
    Capability,
    ChatMessage,
    FinishReason,
    GenerationParameters,
    HealthStatus,
    InferenceRequest,
    Locality,
    MessageRole,
    ModelState,
    ResponseFormat,
    ResponseFormatType,
)
from inference.contracts.exceptions import (
    CapabilityNotSupportedError,
    InvalidRequestError,
    ProviderAuthenticationError,
    ProviderExecutionError,
    ProviderProtocolError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from inference.integrations import KNOWN_ADAPTERS, load_file, shipped_catalog
from inference.providers.openai_compatible import OpenAICompatibleProvider
from inference.providers.openai_compatible.client import OpenAIHTTPClient
from tests.support import OPENAI_ROUTES, make_client

MODELS = {
    "object": "list",
    "data": [
        {"id": "gpt-4.1", "object": "model", "owned_by": "openai", "created": 1},
        {"id": "o4-mini", "object": "model", "owned_by": "openai", "created": 2},
        {"id": "text-embedding-3-small", "object": "model", "owned_by": "openai"},
        {"id": "whisper-1", "object": "model", "owned_by": "openai"},
        {"id": "tts-1", "object": "model", "owned_by": "openai"},
        {"id": "dall-e-3", "object": "model", "owned_by": "openai"},
        {"id": "omni-moderation-latest", "object": "model", "owned_by": "openai"},
        {"id": "computer-use-preview", "object": "model", "owned_by": "openai"},
        {"id": "sora-2", "object": "model", "owned_by": "openai"},
        {"id": "gpt-4o-diarize", "object": "model", "owned_by": "openai"},
        {"id": "gpt-3.5-turbo-instruct", "object": "model", "owned_by": "openai"},
        {"id": "gpt-5-codex", "object": "model", "owned_by": "openai"},
        {"id": "o3-deep-research", "object": "model", "owned_by": "openai"},
        {"id": "o1-pro", "object": "model", "owned_by": "openai"},
    ],
}

COMPLETION = {
    "choices": [
        {"message": {"content": "Paris"}, "finish_reason": "stop"}
    ],
    "usage": {"prompt_tokens": 4, "completion_tokens": 1, "total_tokens": 5},
}


def _openai_exclusions() -> list[str]:
    """The shipped definition's exclusion list, read from the file itself."""
    path = shipped_catalog() / "inference" / "openai" / "integration.yaml"
    definition = load_file(path, adapters=KNOWN_ADAPTERS).definition
    default = next(
        field.default
        for field in definition.config
        if field.name == "excluded_model_patterns"
    )
    return list(default)


def _provider(
    handler,
    *,
    api_key: str | None = "sk-test",
    base_url: str = "https://openai.test/v1",
    **overrides,
) -> OpenAICompatibleProvider:
    settings = OpenAISettings(
        _env_file=None,
        enabled=True,
        base_url=base_url,
        api_key=api_key,
        max_tokens_field="max_completion_tokens",
        json_schema_supported=True,
        degraded_on_503=False,
        per_model_capabilities=False,
        excluded_model_patterns=_openai_exclusions(),
        **overrides,
    )
    client = OpenAIHTTPClient(
        base_url=settings.base_url,
        api_key=settings.api_key,
        chat_path=OPENAI_ROUTES.chat,
        models_path=OPENAI_ROUTES.models,
        health_path=OPENAI_ROUTES.health,
        transport=httpx.MockTransport(handler),
    )
    return OpenAICompatibleProvider(
        settings, client=client, routes=OPENAI_ROUTES
    )


def _request(model: str = "gpt-4.1", **parameters) -> InferenceRequest:
    return InferenceRequest(
        model=model,
        messages=[ChatMessage(role=MessageRole.USER, content="Capital of France?")],
        parameters=GenerationParameters(**parameters),
    )


def _router(request: httpx.Request) -> httpx.Response:
    if request.url.path == "/v1/models":
        return httpx.Response(200, json=MODELS)
    if request.url.path == "/v1/chat/completions":
        return httpx.Response(200, json=COMPLETION)
    return httpx.Response(404, json={"error": {"message": "not found"}})


def _serving(handler):
    """Answer discovery from the model list, and everything else from ``handler``."""

    def route(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        return handler(request)

    return route


async def _model(provider: OpenAICompatibleProvider, model_id: str = "gpt-4.1"):
    return next(
        item for item in await provider.discover_models() if item.model_id == model_id
    )


@pytest.mark.asyncio
async def test_health_probes_the_model_list_and_sends_the_key():
    seen: dict[str, str | None] = {}

    def handler(request: httpx.Request) -> httpx.Response:
        seen["authorization"] = request.headers.get("authorization")
        return _router(request)

    provider = _provider(handler)

    report = await provider.health()

    assert report.status is HealthStatus.HEALTHY
    assert seen["authorization"] == "Bearer sk-test"


@pytest.mark.asyncio
async def test_an_unconfigured_provider_never_touches_the_network():
    def handler(request: httpx.Request) -> httpx.Response:
        raise AssertionError(f"unexpected request to {request.url}")

    provider = _provider(handler, api_key=None)

    report = await provider.health()

    assert report.status is HealthStatus.UNHEALTHY
    assert report.details["setting"] == "openai.api_key"
    with pytest.raises(ProviderUnavailableError):
        await provider.discover_models()


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("status", "expected", "message"),
    [
        (401, HealthStatus.UNHEALTHY, "credentials"),
        (403, HealthStatus.UNHEALTHY, "credentials"),
        (429, HealthStatus.DEGRADED, "rate limited"),
        (500, HealthStatus.UNHEALTHY, "HTTP 500"),
    ],
)
async def test_health_reports_rejected_keys_rate_limits_and_server_errors(
    status: int, expected: HealthStatus, message: str
):
    provider = _provider(
        lambda request: httpx.Response(status, json={"error": {"message": "no"}})
    )

    report = await provider.health()

    assert report.status is expected
    assert message in (report.message or "")


@pytest.mark.asyncio
async def test_discovery_maps_the_model_list_and_its_contract():
    provider = _provider(_router)

    models = {model.model_id: model for model in await provider.discover_models()}

    # Non-chat catalogue entries are hidden instead of being offered as chat.
    assert set(models) == {"gpt-4.1", "o4-mini"}
    assert provider.capabilities().max_concurrency == 8

    gpt = models["gpt-4.1"]
    assert gpt.provider_id == "openai"
    assert gpt.family == "openai"
    assert gpt.state is ModelState.UNMANAGED
    assert gpt.format == "provider-managed"
    assert gpt.metadata["engine"] == "openai"
    for capability in (
        Capability.CHAT,
        Capability.STREAMING,
        Capability.TOOL_CALLING,
        Capability.STRUCTURED_OUTPUT,
        Capability.STOP_SEQUENCES,
        Capability.SEED,
        Capability.PENALTIES,
        Capability.LOGPROBS,
    ):
        assert gpt.capabilities.supports(capability) is True
    for capability in (
        Capability.REASONING,
        Capability.TOP_K,
        Capability.MESSAGE_NAMES,
        Capability.MODEL_LOADING,
    ):
        assert gpt.capabilities.supports(capability) is False


@pytest.mark.asyncio
async def test_a_failed_refresh_keeps_the_previous_capabilities():
    failing = False

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            if failing:
                return httpx.Response(
                    503, json={"error": {"message": "engine restarting"}}
                )
            return httpx.Response(
                200,
                json={"object": "list", "data": [{"id": "gpt-4.1"}]},
            )
        return _router(request)

    provider = _provider(handler)
    await provider.discover_models()
    before = provider.capabilities().values
    assert Capability.CHAT.value in before

    failing = True
    with pytest.raises(ProviderUnavailableError):
        await provider.discover_models()

    assert provider.capabilities().values == before


@pytest.mark.asyncio
async def test_provider_capabilities_follow_a_changed_model_set():
    served = {"models": [{"id": "gpt-4.1"}]}

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json={"object": "list", "data": served["models"]})
        return _router(request)

    provider = _provider(handler)
    assert provider.capabilities().values == []

    await provider.discover_models()
    assert Capability.CHAT.value in provider.capabilities().values

    served["models"] = []
    assert await provider.discover_models() == []
    assert provider.capabilities().values == []


@pytest.mark.asyncio
async def test_inference_is_normalised_to_the_common_contract():
    provider = _provider(_router)
    model = await _model(provider)

    response = await provider.infer(_request(), model)

    assert response.output.text == "Paris"
    assert response.finish_reason is FinishReason.STOP
    assert response.usage.total_tokens == 5
    assert response.provider_id == "openai"
    assert response.metadata["engine"] == "openai"
    assert response.metadata["usage_reported_by_provider"] is True


@pytest.mark.asyncio
async def test_the_payload_uses_current_openai_fields():
    captured: dict = {}

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/chat/completions":
            captured.update(json.loads(request.content))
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
        return _router(request)

    provider = _provider(handler)
    model = await _model(provider)
    tools = [{"name": "lookup", "description": "look up", "parameters": {}}]

    await provider.infer(
        _request(
            max_tokens=64,
            temperature=0.2,
            seed=7,
            presence_penalty=0.1,
            frequency_penalty=0.2,
            stop=["\n\n"],
            tools=tools,
            response_format=ResponseFormat(
                type=ResponseFormatType.JSON_SCHEMA,
                json_schema={
                    "type": "object",
                    "properties": {"answer": {"type": "string"}},
                },
            ),
        ),
        model,
    )

    assert captured["model"] == "gpt-4.1"
    assert captured["max_completion_tokens"] == 64
    assert "max_tokens" not in captured
    assert captured["seed"] == 7
    assert captured["presence_penalty"] == 0.1
    assert captured["frequency_penalty"] == 0.2
    assert captured["stop"] == ["\n\n"]
    assert captured["tools"][0]["function"]["name"] == "lookup"
    # The contract carries the bare schema; OpenAI needs the named envelope.
    assert captured["response_format"] == {
        "type": "json_schema",
        "json_schema": {
            "name": "response",
            "schema": {
                "type": "object",
                "properties": {"answer": {"type": "string"}},
            },
        },
    }


@pytest.mark.asyncio
async def test_a_tool_call_reply_with_null_content_is_parsed():
    body = {
        "choices": [
            {
                "message": {
                    "content": None,
                    "tool_calls": [
                        {
                            "id": "call_1",
                            "type": "function",
                            "function": {"name": "lookup", "arguments": '{"q": 1}'},
                        }
                    ],
                },
                "finish_reason": "tool_calls",
            }
        ]
    }
    provider = _provider(_serving(lambda request: httpx.Response(200, json=body)))
    model = await _model(provider)

    response = await provider.infer(_request(), model)

    assert response.output.text == ""
    assert response.output.tool_calls[0].name == "lookup"
    assert response.output.tool_calls[0].arguments == {"q": 1}
    assert response.finish_reason is FinishReason.TOOL_CALLS


@pytest.mark.asyncio
@pytest.mark.parametrize(
    "response_format",
    [
        ResponseFormat(type=ResponseFormatType.JSON_OBJECT),
        ResponseFormat(
            type=ResponseFormatType.JSON_SCHEMA,
            json_schema={"type": "object", "properties": {}},
        ),
    ],
)
async def test_structured_output_is_parsed(response_format: ResponseFormat):
    body = {
        "choices": [
            {
                "message": {"content": '{"name": "Ada"}'},
                "finish_reason": "stop",
            }
        ]
    }
    provider = _provider(_serving(lambda request: httpx.Response(200, json=body)))
    model = await _model(provider)

    response = await provider.infer(_request(response_format=response_format), model)

    assert response.output.structured == {"name": "Ada"}


@pytest.mark.asyncio
async def test_structured_output_inside_a_code_fence_is_parsed():
    body = {
        "choices": [
            {
                "message": {"content": 'Here is the object:\n```json\n{"name": "Ada"}\n```'},
                "finish_reason": "stop",
            }
        ]
    }
    provider = _provider(_serving(lambda request: httpx.Response(200, json=body)))
    model = await _model(provider)

    response = await provider.infer(
        _request(response_format=ResponseFormat(type=ResponseFormatType.JSON_OBJECT)),
        model,
    )

    assert response.output.structured == {"name": "Ada"}


@pytest.mark.asyncio
async def test_structured_output_that_is_not_json_is_rejected():
    body = {
        "choices": [{"message": {"content": "not json"}, "finish_reason": "stop"}]
    }
    provider = _provider(_serving(lambda request: httpx.Response(200, json=body)))
    model = await _model(provider)

    with pytest.raises(ProviderProtocolError):
        await provider.infer(
            _request(response_format=ResponseFormat(type=ResponseFormatType.JSON_OBJECT)),
            model,
        )


@pytest.mark.asyncio
async def test_a_model_refusal_is_an_error_not_an_empty_completion():
    body = {
        "choices": [
            {
                "message": {"content": None, "refusal": "I cannot help with that."},
                "finish_reason": "stop",
            }
        ]
    }
    provider = _provider(_serving(lambda request: httpx.Response(200, json=body)))
    model = await _model(provider)

    with pytest.raises(ProviderExecutionError) as excinfo:
        await provider.infer(_request(), model)
    assert "I cannot help with that." in excinfo.value.message


def test_the_wire_says_the_model_claim_is_provider_wide():
    # The list reports no per-model features, so the entry cannot prove them.
    listing = {
        "object": "list",
        "data": [
            {"id": "mystery-chat-model", "object": "model"},
            {"id": "text-embedding-3-small", "object": "model"},
        ],
    }
    provider = _provider(lambda request: httpx.Response(200, json=listing))

    with make_client([provider]) as client:
        models = client.get("/v1/providers/openai/models").json()["models"]
        provider_notes = client.get("/v1/providers/openai").json()["capabilities"][
            "notes"
        ]

    # A known non-chat model stays hidden, so it never claims the set.
    assert [model["model_id"] for model in models] == ["mystery-chat-model"]
    model_notes = models[0]["capabilities"]["notes"]
    assert any("not a per-model probe" in note for note in model_notes)
    assert any("not a per-model probe" in note for note in provider_notes)


@pytest.mark.asyncio
async def test_parameters_outside_the_contract_are_rejected():
    provider = _provider(_router)
    model = await _model(provider)

    with pytest.raises(CapabilityNotSupportedError) as top_k:
        await provider.infer(_request(top_k=5), model)
    assert top_k.value.details["unsupported"] == "top_k"

    with pytest.raises(CapabilityNotSupportedError) as reasoning:
        await provider.infer(_request(include_reasoning=True), model)
    assert reasoning.value.details["unsupported"] == "reasoning"

    named = InferenceRequest(
        model="gpt-4.1",
        messages=[ChatMessage(role=MessageRole.USER, content="hi", name="bob")],
    )
    with pytest.raises(InvalidRequestError) as names:
        await provider.infer(named, model)
    assert names.value.details["unsupported"] == "message_names"


@pytest.mark.asyncio
async def test_streaming_tools_are_refused_before_the_request():
    provider = _provider(_router)
    model = await _model(provider)

    with pytest.raises(InvalidRequestError):
        _ = [chunk async for chunk in provider.stream(_request(tools=[{"name": "lookup"}]), model)]


@pytest.mark.asyncio
async def test_streaming_maps_deltas_usage_and_finish():
    body = (
        'data: {"choices":[{"delta":{"content":"Par"}}]}\n\n'
        'data: {"choices":[{"delta":{"content":"is"}}]}\n\n'
        'data: {"choices":[{"delta":{},"finish_reason":"stop"}],'
        '"usage":{"prompt_tokens":4,"completion_tokens":2,"total_tokens":6}}\n\n'
        "data: [DONE]\n\n"
    )
    provider = _provider(
        _serving(
            lambda request: httpx.Response(
                200, text=body, headers={"content-type": "text/event-stream"}
            )
        )
    )
    model = await _model(provider)

    chunks = [chunk async for chunk in provider.stream(_request(), model)]

    assert "".join(chunk.delta for chunk in chunks) == "Paris"
    assert chunks[-1].finish_reason is FinishReason.STOP
    assert chunks[-1].usage is not None
    assert chunks[-1].usage.completion_tokens == 2


@pytest.mark.asyncio
async def test_streaming_a_filtered_reply_ends_with_its_reason():
    body = (
        'data: {"choices":[{"delta":{},"finish_reason":"content_filter"}]}\n\n'
        'data: {"choices":[],"usage":{"prompt_tokens":3,"completion_tokens":0}}\n\n'
        "data: [DONE]\n\n"
    )
    provider = _provider(
        _serving(
            lambda request: httpx.Response(
                200, text=body, headers={"content-type": "text/event-stream"}
            )
        )
    )
    model = await _model(provider)

    chunks = [chunk async for chunk in provider.stream(_request(), model)]

    # No delta, but the reason still reaches the caller in a chunk of its own.
    assert "".join(chunk.delta for chunk in chunks) == ""
    assert any(chunk.finish_reason is FinishReason.CONTENT_FILTER for chunk in chunks)


@pytest.mark.asyncio
async def test_streaming_without_done_is_an_error():
    body = (
        'data: {"choices":[{"delta":{"content":"Par"}}]}\n\n'
        'data: {"choices":[{"delta":{},"finish_reason":"stop"}]}\n\n'
    )
    provider = _provider(
        _serving(
            lambda request: httpx.Response(
                200, text=body, headers={"content-type": "text/event-stream"}
            )
        )
    )
    model = await _model(provider)

    with pytest.raises(ProviderProtocolError):
        _ = [chunk async for chunk in provider.stream(_request(), model)]


@pytest.mark.asyncio
async def test_streaming_surfaces_an_error_frame():
    body = 'data: {"error": {"message": "engine exploded", "code": "server_error"}}\n\n'
    provider = _provider(
        _serving(
            lambda request: httpx.Response(
                200, text=body, headers={"content-type": "text/event-stream"}
            )
        )
    )
    model = await _model(provider)

    with pytest.raises(ProviderExecutionError) as excinfo:
        _ = [chunk async for chunk in provider.stream(_request(), model)]
    assert "engine exploded" in excinfo.value.message


@pytest.mark.asyncio
@pytest.mark.parametrize(
    "body",
    [
        {"choices": "nope"},
        {"choices": [{"message": "Paris", "finish_reason": "stop"}]},
        {"choices": [{"message": {"content": 42}, "finish_reason": "stop"}]},
        {"choices": [{"message": {"content": None}, "finish_reason": "stop"}]},
    ],
)
async def test_a_malformed_completion_is_rejected(body):
    provider = _provider(_serving(lambda request: httpx.Response(200, json=body)))
    model = await _model(provider)

    with pytest.raises(ProviderProtocolError):
        await provider.infer(_request(), model)


@pytest.mark.asyncio
@pytest.mark.parametrize("content", ["", None])
async def test_a_length_capped_reply_is_a_completion(content):
    body = {
        "choices": [{"message": {"content": content}, "finish_reason": "length"}],
        "usage": {"prompt_tokens": 4, "completion_tokens": 16, "total_tokens": 20},
    }
    provider = _provider(_serving(lambda request: httpx.Response(200, json=body)))
    model = await _model(provider)

    response = await provider.infer(_request(max_tokens=16), model)

    assert response.finish_reason is FinishReason.LENGTH
    assert response.output.text == ""
    assert response.output.tool_calls == []
    assert response.metadata["finish_reason_raw"] == "length"
    assert response.usage.completion_tokens == 16


@pytest.mark.asyncio
@pytest.mark.parametrize("content", ["", None])
async def test_a_content_filtered_reply_is_a_completion(content):
    body = {
        "choices": [
            {"message": {"content": content}, "finish_reason": "content_filter"}
        ],
        "usage": {"prompt_tokens": 4, "completion_tokens": 0, "total_tokens": 4},
    }
    provider = _provider(_serving(lambda request: httpx.Response(200, json=body)))
    model = await _model(provider)

    response = await provider.infer(_request(), model)

    # A filtered completion is a real outcome, not a protocol error.
    assert response.finish_reason is FinishReason.CONTENT_FILTER
    assert response.output.text == ""
    assert response.output.tool_calls == []
    assert response.metadata["finish_reason_raw"] == "content_filter"


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("status", "expected"),
    [
        (400, InvalidRequestError),
        (401, ProviderAuthenticationError),
        (429, ResourceExhaustedError),
        (500, ProviderExecutionError),
    ],
)
async def test_http_errors_keep_their_contract_type(status: int, expected: type):
    provider = _provider(
        _serving(
            lambda request: httpx.Response(
                status, json={"error": {"message": "no"}}
            )
        )
    )
    model = await _model(provider)

    with pytest.raises(expected):
        await provider.infer(_request(), model)


@pytest.mark.asyncio
async def test_model_lifecycle_is_not_owned_by_this_service():
    provider = _provider(_router)
    model = await _model(provider)

    with pytest.raises(CapabilityNotSupportedError):
        await provider.load_model(model.model_id)
    with pytest.raises(CapabilityNotSupportedError):
        await provider.unload_model(model.model_id)


@pytest.mark.asyncio
async def test_a_loopback_provider_runs_without_a_key_or_authorization_header():
    seen: list[str | None] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request.headers.get("authorization"))
        return _router(request)

    provider = _provider(
        handler,
        api_key=None,
        base_url="http://127.0.0.1:1234/v1",
        locality=Locality.LOCAL,
    )

    assert provider.locality is Locality.LOCAL
    assert (await provider.health()).status is HealthStatus.HEALTHY
    model = await _model(provider)
    assert model.provider_id == "openai"
    response = await provider.infer(_request(), model)

    assert response.output.text == "Paris"
    assert seen
    assert all(value is None for value in seen)


@pytest.mark.asyncio
async def test_a_rejected_key_is_not_echoed_in_the_error():
    provider = _provider(
        _serving(
            lambda request: httpx.Response(
                401, json={"error": {"message": "invalid key"}}
            )
        ),
        api_key="sk-must-not-leak",
    )
    model = await _model(provider)

    with pytest.raises(ProviderAuthenticationError) as caught:
        await provider.infer(_request(), model)

    rendered = f"{caught.value} {json.dumps(caught.value.details, default=str)}"
    assert "sk-must-not-leak" not in rendered


def test_a_loopback_url_does_not_make_the_provider_local():
    provider = _provider(
        _router,
        api_key=None,
        base_url="http://127.0.0.1:1234/v1",
        locality=Locality.CLOUD,
    )

    assert provider.locality is Locality.CLOUD


@pytest.mark.asyncio
async def test_a_definition_id_becomes_the_provider_id():
    settings = OpenAISettings(
        _env_file=None,
        enabled=True,
        base_url="http://127.0.0.1:1234/v1",
        locality=Locality.LOCAL,
    )
    client = OpenAIHTTPClient(
        base_url=settings.base_url,
        api_key=None,
        chat_path=OPENAI_ROUTES.chat,
        models_path=OPENAI_ROUTES.models,
        health_path=OPENAI_ROUTES.health,
        transport=httpx.MockTransport(_router),
    )
    provider = OpenAICompatibleProvider(
        settings, client=client, provider_id="lmstudio", routes=OPENAI_ROUTES
    )

    assert provider.provider_id == "lmstudio"
    assert provider.locality is Locality.LOCAL
    model = await _model(provider)
    response = await provider.infer(_request(), model)

    assert model.metadata["engine"] == "lmstudio"
    assert response.provider_id == "lmstudio"
    assert response.metadata["engine"] == "lmstudio"
