"""Anthropic-specific wire behavior."""

import json

import httpx
import pytest

from inference.providers.anthropic.client import AnthropicHTTPClient


def _client(handler, **kwargs) -> AnthropicHTTPClient:
    return AnthropicHTTPClient(
        base_url="https://anthropic.test",
        api_key="sk-ant-test",
        messages_path="v1/messages",
        models_path="v1/models",
        health_path="v1/models",
        transport=httpx.MockTransport(handler),
        **kwargs,
    )


@pytest.mark.asyncio
async def test_list_models_sends_anthropic_headers_and_follows_cursor():
    requests: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        requests.append(request)
        assert request.method == "GET"
        assert request.url.path == "/v1/models"
        assert request.headers["x-api-key"] == "sk-ant-test"
        assert request.headers["anthropic-version"] == "2023-06-01"
        assert request.url.params["limit"] == "100"
        if len(requests) == 1:
            assert "after_id" not in request.url.params
            return httpx.Response(
                200,
                json={
                    "data": [{"id": "claude-one"}],
                    "has_more": True,
                    "last_id": "claude-one",
                },
            )
        assert request.url.params["after_id"] == "claude-one"
        return httpx.Response(
            200,
            json={"data": [{"id": "claude-two"}], "has_more": False},
        )

    client = _client(handler)
    try:
        models = await client.list_models()
    finally:
        await client.aclose()

    assert models == [{"id": "claude-one"}, {"id": "claude-two"}]
    assert len(requests) == 2


@pytest.mark.asyncio
async def test_messages_posts_payload_to_messages_path_and_reads_reply():
    def handler(request: httpx.Request) -> httpx.Response:
        assert request.method == "POST"
        assert request.url.path == "/v1/messages"
        assert request.headers["x-api-key"] == "sk-ant-test"
        assert request.headers["anthropic-version"] == "2023-06-01"
        assert json.loads(request.content) == {
            "model": "claude-test",
            "messages": [{"role": "user", "content": "hello"}],
        }
        return httpx.Response(
            200,
            json={
                "content": [{"type": "text", "text": "hi"}],
                "stop_reason": "end_turn",
            },
        )

    client = _client(handler)
    try:
        body = await client.messages(
            {
                "model": "claude-test",
                "messages": [{"role": "user", "content": "hello"}],
            }
        )
    finally:
        await client.aclose()

    assert body["content"][0]["text"] == "hi"
    assert body["stop_reason"] == "end_turn"
