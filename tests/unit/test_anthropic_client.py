"""Bounds on untrusted Anthropic response bodies and event streams."""

import httpx
import pytest

from inference.contracts.exceptions import ProviderProtocolError
from inference.providers.anthropic import client as anthropic_client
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
async def test_an_oversized_response_body_is_rejected(monkeypatch):
    monkeypatch.setattr(anthropic_client, "MAX_RESPONSE_BODY_BYTES", 10)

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
    monkeypatch.setattr(anthropic_client, "MAX_SSE_LINE_BYTES", 10)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text='data: {"type":"message_stop"}\n\n')

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            _ = [frame async for frame in client.stream_messages({})]
    finally:
        await client.aclose()


@pytest.mark.asyncio
async def test_an_oversized_model_list_is_rejected(monkeypatch):
    monkeypatch.setattr(anthropic_client, "MAX_MODEL_ENTRIES", 1)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={"data": [{"id": "one"}, {"id": "two"}], "has_more": False},
        )

    client = _client(handler)
    try:
        with pytest.raises(ProviderProtocolError):
            await client.list_models()
    finally:
        await client.aclose()


@pytest.mark.asyncio
async def test_a_legal_model_list_still_succeeds():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={"data": [{"id": "claude-test"}], "has_more": False},
        )

    client = _client(handler)
    try:
        assert await client.list_models() == [{"id": "claude-test"}]
    finally:
        await client.aclose()
