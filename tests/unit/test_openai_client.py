import json

import httpx
import pytest

from inference.contracts.exceptions import (
    ContextLengthExceededError,
    InvalidRequestError,
    ProviderAuthenticationError,
    ProviderExecutionError,
    ProviderProtocolError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from inference.providers.openai_compatible import client as openai_client
from inference.providers.openai_compatible.client import (
    OpenAIHTTPClient,
    _parse_sse_line,
)
from tests.support import OPENAI_ROUTES


def _client(handler, **kwargs) -> OpenAIHTTPClient:
    return OpenAIHTTPClient(
        base_url="https://openai.test/v1",
        chat_path=OPENAI_ROUTES.chat,
        models_path=OPENAI_ROUTES.models,
        health_path=OPENAI_ROUTES.health,
        api_key="secret",
        provider_id="openai",
        provider_name="OpenAI",
        transport=httpx.MockTransport(handler),
        **kwargs,
    )


@pytest.mark.asyncio
async def test_list_models_sends_bearer_token_and_parses_data():
    def handler(request: httpx.Request) -> httpx.Response:
        assert request.url.path == "/v1/models"
        assert request.headers["authorization"] == "Bearer secret"
        return httpx.Response(
            200,
            json={
                "object": "list",
                "data": [{"id": "gpt-4.1", "context_length": 65536}],
            },
        )

    client = _client(handler)
    try:
        models = await client.list_models()
    finally:
        await client.aclose()

    assert models == [{"id": "gpt-4.1", "context_length": 65536}]


@pytest.mark.asyncio
async def test_chat_completion_returns_json_body():
    def handler(request: httpx.Request) -> httpx.Response:
        assert json.loads(request.content)["model"] == "gpt-4.1"
        return httpx.Response(
            200,
            json={
                "choices": [{"message": {"content": "Paris"}, "finish_reason": "stop"}],
                "usage": {"prompt_tokens": 4, "completion_tokens": 1, "total_tokens": 5},
            },
        )

    client = _client(handler)
    try:
        body = await client.chat_completion({"model": "gpt-4.1", "messages": []})
    finally:
        await client.aclose()

    assert body["choices"][0]["message"]["content"] == "Paris"


@pytest.mark.asyncio
async def test_streaming_parses_sse_frames_and_stops_at_done():
    body = (
        'data: {"choices":[{"delta":{"content":"Hel"},"index":0}]}\n\n'
        ": keepalive\n\n"
        "event: message\n"
        'data: {"choices":[{"delta":{"content":"lo"},"index":0}]}\n\n'
        'data: {"choices":[],"usage":{"prompt_tokens":3,'
        '"completion_tokens":2,"total_tokens":5}}\n\n'
        "data: [DONE]\n\n"
    )

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200, text=body, headers={"content-type": "text/event-stream"}
        )

    client = _client(handler)
    try:
        frames = [frame async for frame in client.stream_chat_completion({"model": "gpt-4.1"})]
    finally:
        await client.aclose()

    assert [frame["choices"][0]["delta"]["content"] for frame in frames[:2]] == ["Hel", "lo"]
    assert frames[2]["usage"]["completion_tokens"] == 2


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("status", "payload", "expected"),
    [
        (401, {"error": {"message": "bad key"}}, ProviderAuthenticationError),
        (
            429,
            {"error": {"message": "queue full", "code": "queue_full"}},
            ResourceExhaustedError,
        ),
        (
            503,
            {"error": {"message": "restarting", "code": "engine_restarting"}},
            ProviderUnavailableError,
        ),
        (
            400,
            {"error": {"message": "too long", "code": "context_length_exceeded"}},
            ContextLengthExceededError,
        ),
        (400, {"error": {"message": "bad field"}}, InvalidRequestError),
        (500, {"error": {"message": "boom"}}, ProviderExecutionError),
    ],
)
async def test_http_errors_are_normalized(status, payload, expected):
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(status, json=payload)

    client = _client(handler)
    try:
        with pytest.raises(expected) as excinfo:
            await client.chat_completion({"model": "gpt-4.1"})
    finally:
        await client.aclose()

    assert excinfo.value.provider_id == "openai"


@pytest.mark.asyncio
async def test_unreachable_endpoint_is_provider_unavailable():
    def handler(request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("connection refused")

    client = _client(handler)
    try:
        with pytest.raises(ProviderUnavailableError) as excinfo:
            await client.list_models()
    finally:
        await client.aclose()

    assert "openai.test" not in excinfo.value.message
    assert "openai.test" not in str(excinfo.value.details)


@pytest.mark.asyncio
async def test_malformed_sse_frame_is_a_protocol_error():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text="data: {not json}\n\n")

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            _ = [frame async for frame in client.stream_chat_completion({"model": "gpt-4.1"})]
    finally:
        await client.aclose()


@pytest.mark.asyncio
async def test_an_oversized_response_body_is_rejected(monkeypatch):
    monkeypatch.setattr(openai_client, "MAX_RESPONSE_BODY_BYTES", 10)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, content=b"x" * 11)

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            await client.list_models()
    finally:
        await client.aclose()


@pytest.mark.asyncio
async def test_an_oversized_sse_line_is_rejected(monkeypatch):
    monkeypatch.setattr(openai_client, "MAX_SSE_LINE_BYTES", 10)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text="data: 12345678901\n\n")

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            _ = [frame async for frame in client.stream_chat_completion({"model": "gpt-4.1"})]
    finally:
        await client.aclose()


@pytest.mark.asyncio
async def test_an_oversized_stream_is_rejected(monkeypatch):
    monkeypatch.setattr(openai_client, "MAX_STREAM_BYTES", 10)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text="data: a\n\ndata: b\n\ndata: [DONE]\n\n")

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            _ = [frame async for frame in client.stream_chat_completion({"model": "gpt-4.1"})]
    finally:
        await client.aclose()


@pytest.mark.asyncio
async def test_an_oversized_model_entry_is_rejected(monkeypatch):
    monkeypatch.setattr(openai_client, "MAX_MODEL_ENTRY_BYTES", 10)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={"object": "list", "data": [{"id": "one", "padding": "x" * 20}]},
        )

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            await client.list_models()
    finally:
        await client.aclose()


@pytest.mark.asyncio
async def test_a_legal_body_below_the_limit_succeeds(monkeypatch):
    monkeypatch.setattr(openai_client, "MAX_RESPONSE_BODY_BYTES", 1024)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={"object": "list", "data": [{"id": "ok", "padding": "x" * 800}]},
        )

    client = _client(handler)
    try:
        assert (await client.list_models())[0]["id"] == "ok"
    finally:
        await client.aclose()


@pytest.mark.asyncio
async def test_an_oversized_model_list_is_rejected(monkeypatch):
    monkeypatch.setattr(openai_client, "MAX_MODEL_ENTRIES", 1)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={"object": "list", "data": [{"id": "one"}, {"id": "two"}]},
        )

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            await client.list_models()
    finally:
        await client.aclose()


def test_sse_line_parser_ignores_comments_and_events():
    assert _parse_sse_line(": comment") is None
    assert _parse_sse_line("event: delta") is None
    assert _parse_sse_line("") is None
    assert _parse_sse_line('data: {"a": 1}') == '{"a": 1}'
