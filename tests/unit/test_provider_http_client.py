"""Shared provider HTTP transport and error mapping tests."""

from __future__ import annotations

import httpx
import pytest

from inference.contracts.exceptions import (
    ContextLengthExceededError,
    InvalidRequestError,
    ModelNotFoundError,
    ProviderAuthenticationError,
    ProviderExecutionError,
    ProviderProtocolError,
    ProviderTimeoutError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from inference.providers.anthropic import client as anthropic_client
from inference.providers.anthropic.client import AnthropicHTTPClient
from inference.providers.openai_compatible import client as openai_client
from inference.providers.openai_compatible.client import OpenAIHTTPClient
from tests.support import OPENAI_ROUTES

ANTHROPIC = "anthropic"
OPENAI = "openai"


def _client(provider: str, handler) -> AnthropicHTTPClient | OpenAIHTTPClient:
    if provider == ANTHROPIC:
        return AnthropicHTTPClient(
            base_url="https://anthropic.test",
            api_key="sk-ant-test",
            messages_path="v1/messages",
            models_path="v1/models",
            health_path="v1/models",
            provider_id="anthropic",
            provider_name="Anthropic",
            transport=httpx.MockTransport(handler),
        )
    return OpenAIHTTPClient(
        base_url="https://openai.test/v1",
        api_key="sk-openai-test",
        chat_path=OPENAI_ROUTES.chat,
        models_path=OPENAI_ROUTES.models,
        health_path=OPENAI_ROUTES.health,
        provider_id="openai",
        provider_name="OpenAI",
        transport=httpx.MockTransport(handler),
    )


def _module(provider: str):
    return anthropic_client if provider == ANTHROPIC else openai_client


def _model(provider: str) -> str:
    return "claude-test" if provider == ANTHROPIC else "gpt-4.1"


def _secret(provider: str) -> str:
    return "sk-ant-test" if provider == ANTHROPIC else "sk-openai-test"


def _host(provider: str) -> str:
    return "anthropic.test" if provider == ANTHROPIC else "openai.test"


def _post_payload(provider: str, model: str | None = None) -> dict[str, str]:
    return {"model": model or _model(provider)}


async def _post(
    client: AnthropicHTTPClient | OpenAIHTTPClient, payload: dict[str, str]
) -> dict:
    if isinstance(client, AnthropicHTTPClient):
        return await client.messages(payload)
    return await client.chat_completion(payload)


async def _stream(
    client: AnthropicHTTPClient | OpenAIHTTPClient, payload: dict[str, str]
) -> list[dict]:
    if isinstance(client, AnthropicHTTPClient):
        return [frame async for frame in client.stream_messages(payload)]
    return [frame async for frame in client.stream_chat_completion(payload)]


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
async def test_oversized_response_body_is_rejected(provider, monkeypatch):
    monkeypatch.setattr(_module(provider), "MAX_RESPONSE_BODY_BYTES", 10)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, content=b"x" * 11)

    client = _client(provider, handler)
    try:
        with pytest.raises(ProviderProtocolError) as excinfo:
            await client.list_models()
    finally:
        await client.aclose()
    assert "larger than" in excinfo.value.message


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
async def test_oversized_sse_line_is_rejected(provider, monkeypatch):
    monkeypatch.setattr(_module(provider), "MAX_SSE_LINE_BYTES", 10)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text='data: {"type":"message_stop"}\n\n')

    client = _client(provider, handler)
    try:
        with pytest.raises(ProviderProtocolError) as excinfo:
            await _stream(client, _post_payload(provider))
    finally:
        await client.aclose()
    assert "larger than" in excinfo.value.message


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
async def test_oversized_stream_is_rejected(provider, monkeypatch):
    monkeypatch.setattr(_module(provider), "MAX_STREAM_BYTES", 10)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text='data: {"a": 1}\n\n')

    client = _client(provider, handler)
    try:
        with pytest.raises(ProviderProtocolError) as excinfo:
            await _stream(client, _post_payload(provider))
    finally:
        await client.aclose()
    assert "larger than" in str(excinfo.value)


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
async def test_oversized_model_entry_is_rejected(provider, monkeypatch):
    monkeypatch.setattr(_module(provider), "MAX_MODEL_ENTRY_BYTES", 10)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={"data": [{"id": "one", "padding": "x" * 20}], "has_more": False},
        )

    client = _client(provider, handler)
    try:
        with pytest.raises(ProviderProtocolError) as excinfo:
            await client.list_models()
    finally:
        await client.aclose()
    assert "larger than" in excinfo.value.message


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
async def test_oversized_model_list_is_rejected(provider, monkeypatch):
    monkeypatch.setattr(_module(provider), "MAX_MODEL_ENTRIES", 1)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={
                "data": [{"id": "one"}, {"id": "two"}],
                "has_more": False,
            },
        )

    client = _client(provider, handler)
    try:
        with pytest.raises(ProviderProtocolError):
            await client.list_models()
    finally:
        await client.aclose()


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
async def test_legal_model_list_below_limits_succeeds(provider, monkeypatch):
    monkeypatch.setattr(_module(provider), "MAX_RESPONSE_BODY_BYTES", 1024)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            json={
                "data": [{"id": "ok", "padding": "x" * 800}],
                "has_more": False,
            },
        )

    client = _client(provider, handler)
    try:
        assert (await client.list_models())[0]["id"] == "ok"
    finally:
        await client.aclose()


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
async def test_unreachable_endpoint_is_provider_unavailable(provider):
    def handler(request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("connection refused")

    client = _client(provider, handler)
    try:
        with pytest.raises(ProviderUnavailableError) as excinfo:
            await client.list_models()
    finally:
        await client.aclose()
    assert _host(provider) not in excinfo.value.message
    assert _host(provider) not in str(excinfo.value.details)


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
async def test_request_timeout_is_provider_timeout(provider):
    def handler(request: httpx.Request) -> httpx.Response:
        raise httpx.ReadTimeout("slow response")

    client = _client(provider, handler)
    try:
        with pytest.raises(ProviderTimeoutError) as excinfo:
            await client.list_models()
    finally:
        await client.aclose()
    assert excinfo.value.provider_id == provider
    assert "path" in excinfo.value.details


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
@pytest.mark.parametrize(
    ("status", "payload", "expected"),
    [
        (401, {"error": {"message": "bad key"}}, ProviderAuthenticationError),
        (403, {"error": {"message": "forbidden"}}, ProviderAuthenticationError),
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
        (504, {"error": {"message": "gateway timeout"}}, ProviderTimeoutError),
        (400, {"error": {"message": "bad field"}}, InvalidRequestError),
        (500, {"error": {"message": "boom"}}, ProviderExecutionError),
    ],
)
async def test_shared_http_errors_are_normalized(
    provider, status, payload, expected
):
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(status, json=payload)

    client = _client(provider, handler)
    try:
        with pytest.raises(expected) as excinfo:
            await _post(client, _post_payload(provider))
    finally:
        await client.aclose()
    assert excinfo.value.provider_id == provider
    if status == 500:
        assert excinfo.value.retryable is True


@pytest.mark.asyncio
@pytest.mark.parametrize("provider", [ANTHROPIC, OPENAI])
async def test_missing_model_error_does_not_leak_credentials(provider):
    model = "claude-old" if provider == ANTHROPIC else "gpt-old"
    payload = (
        {"error": {"type": "not_found_error", "message": f"model {model} is not available"}}
        if provider == ANTHROPIC
        else {
            "error": {
                "message": f"model {model} is not available",
                "code": "model_not_found",
            }
        }
    )

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(404, json=payload)

    client = _client(provider, handler)
    try:
        with pytest.raises(ModelNotFoundError) as excinfo:
            await _post(client, _post_payload(provider, model))
    finally:
        await client.aclose()
    assert excinfo.value.model_id == model
    assert _secret(provider) not in excinfo.value.message
    assert _secret(provider) not in str(excinfo.value.details)


@pytest.mark.asyncio
@pytest.mark.parametrize(
    ("provider", "payload"),
    [
        (
            ANTHROPIC,
            {
                "error": {
                    "type": "invalid_request_error",
                    "message": "prompt is too long: 250000 tokens",
                }
            },
        ),
        (
            OPENAI,
            {
                "error": {
                    "message": "too many tokens",
                    "code": "context_length_exceeded",
                }
            },
        ),
    ],
)
async def test_context_length_error_mapping(provider, payload):
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(400, json=payload)

    client = _client(provider, handler)
    try:
        with pytest.raises(ContextLengthExceededError):
            await _post(client, _post_payload(provider))
    finally:
        await client.aclose()
