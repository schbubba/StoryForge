"""OpenAI-compatible wire behavior."""

import json

import httpx
import pytest

from inference.contracts.exceptions import ProviderProtocolError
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
async def test_malformed_sse_frame_is_a_protocol_error():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text="data: {not json}\n\n")

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            _ = [frame async for frame in client.stream_chat_completion({"model": "gpt-4.1"})]
    finally:
        await client.aclose()


def test_sse_line_parser_ignores_comments_and_events():
    assert _parse_sse_line(": comment") is None
    assert _parse_sse_line("event: delta") is None
    assert _parse_sse_line("") is None
    assert _parse_sse_line('data: {"a": 1}') == '{"a": 1}'
