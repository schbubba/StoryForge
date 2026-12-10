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
from inference.providers.colibri.client import ColibriHTTPClient, _parse_sse_line
from tests.support import COLIBRI_ROUTES


def _client(handler, **kwargs) -> ColibriHTTPClient:
    return ColibriHTTPClient(
        base_url="http://colibri.test",
        chat_path=COLIBRI_ROUTES.chat,
        models_path=COLIBRI_ROUTES.models,
        health_path=COLIBRI_ROUTES.health,
        api_key="secret",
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
                "data": [{"id": "glm-5.2-colibri", "context_length": 65536}],
            },
        )

    client = _client(handler)
    try:
        models = await client.list_models()
    finally:
        await client.aclose()

    assert models == [{"id": "glm-5.2-colibri", "context_length": 65536}]


@pytest.mark.asyncio
async def test_chat_completion_returns_json_body():
    def handler(request: httpx.Request) -> httpx.Response:
        assert json.loads(request.content)["model"] == "glm"
        return httpx.Response(
            200,
            json={
                "choices": [{"message": {"content": "Paris"}, "finish_reason": "stop"}],
                "usage": {"prompt_tokens": 4, "completion_tokens": 1, "total_tokens": 5},
            },
        )

    client = _client(handler)
    try:
        body = await client.chat_completion({"model": "glm", "messages": []})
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
        frames = [frame async for frame in client.stream_chat_completion({"model": "glm"})]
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
            await client.chat_completion({"model": "glm"})
    finally:
        await client.aclose()

    assert excinfo.value.provider_id == "colibri"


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

    assert "colibri.test" not in excinfo.value.message
    assert "colibri.test" not in str(excinfo.value.details)


@pytest.mark.asyncio
async def test_malformed_sse_frame_is_a_protocol_error():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text="data: {not json}\n\n")

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            _ = [frame async for frame in client.stream_chat_completion({"model": "glm"})]
    finally:
        await client.aclose()


@pytest.mark.asyncio
async def test_unconfigured_client_raises_with_env_hint():
    client = ColibriHTTPClient(
        base_url=None,
        chat_path=COLIBRI_ROUTES.chat,
        models_path=COLIBRI_ROUTES.models,
        health_path=COLIBRI_ROUTES.health,
    )
    with pytest.raises(ProviderUnavailableError) as excinfo:
        await client.list_models()
    assert excinfo.value.details["environment_variable"] == "INFERENCE_COLIBRI_BASE_URL"


def test_sse_line_parser_ignores_comments_and_events():
    assert _parse_sse_line(": comment") is None
    assert _parse_sse_line("event: delta") is None
    assert _parse_sse_line("") is None
    assert _parse_sse_line('data: {"a": 1}') == '{"a": 1}'
