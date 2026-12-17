"""Provider retry headers and unavailable-model diagnostics."""

from __future__ import annotations

from datetime import UTC, datetime, timedelta
from email.utils import format_datetime

import httpx
import pytest

from inference.contracts.exceptions import (
    ModelNotFoundError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from inference.providers.anthropic.client import AnthropicHTTPClient
from inference.providers.openai_compatible.client import OpenAIHTTPClient
from tests.support import OPENAI_ROUTES


def _openai_client(handler) -> OpenAIHTTPClient:
    return OpenAIHTTPClient(
        base_url="https://openai.test/v1",
        chat_path=OPENAI_ROUTES.chat,
        models_path=OPENAI_ROUTES.models,
        health_path=OPENAI_ROUTES.health,
        api_key="sk-secret-test-key",
        provider_id="openai",
        provider_name="OpenAI",
        transport=httpx.MockTransport(handler),
    )


def _anthropic_client(handler) -> AnthropicHTTPClient:
    return AnthropicHTTPClient(
        base_url="https://anthropic.test",
        api_key="sk-ant-secret-test-key",
        messages_path="v1/messages",
        models_path="v1/models",
        health_path="v1/models",
        provider_id="anthropic",
        provider_name="Anthropic",
        transport=httpx.MockTransport(handler),
    )


@pytest.mark.asyncio
async def test_openai_429_captures_retry_after_seconds():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            429,
            headers={"Retry-After": "12"},
            json={"error": {"message": "rate limited", "code": "rate_limit"}},
        )

    client = _openai_client(handler)
    try:
        with pytest.raises(ResourceExhaustedError) as excinfo:
            await client.chat_completion({"model": "gpt-4.1", "messages": []})
    finally:
        await client.aclose()

    assert excinfo.value.retry_after_seconds == 12.0
    assert excinfo.value.details["retry_after"] == 12.0


@pytest.mark.asyncio
async def test_openai_503_carries_retry_after_seconds():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            503,
            headers={"Retry-After": "5"},
            json={"error": {"message": "high demand"}},
        )

    client = _openai_client(handler)
    try:
        with pytest.raises(ProviderUnavailableError) as excinfo:
            await client.chat_completion({"model": "gpt-4.1", "messages": []})
    finally:
        await client.aclose()

    assert excinfo.value.retry_after_seconds == 5.0
    assert excinfo.value.details["retry_after"] == 5.0


@pytest.mark.asyncio
async def test_openai_503_model_not_available_stays_retryable():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            503,
            headers={"Retry-After": "8"},
            json={"error": {"message": "The model is not available because of high demand"}},
        )

    client = _openai_client(handler)
    try:
        with pytest.raises(ProviderUnavailableError) as excinfo:
            await client.chat_completion({"model": "gpt-4.1", "messages": []})
    finally:
        await client.aclose()

    assert excinfo.value.retryable is True
    assert excinfo.value.retry_after_seconds == 8.0


@pytest.mark.asyncio
async def test_openai_429_without_retry_after_has_no_delay():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            429,
            json={"error": {"message": "rate limited", "code": "rate_limit"}},
        )

    client = _openai_client(handler)
    try:
        with pytest.raises(ResourceExhaustedError) as excinfo:
            await client.chat_completion({"model": "gpt-4.1", "messages": []})
    finally:
        await client.aclose()

    assert excinfo.value.retry_after_seconds is None
    assert "retry_after" not in excinfo.value.details


@pytest.mark.asyncio
async def test_openai_404_for_a_chat_model_is_model_not_found():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            404,
            json={
                "error": {
                    "message": "model gpt-old is not available to new users",
                    "code": "model_not_found",
                }
            },
        )

    client = _openai_client(handler)
    try:
        with pytest.raises(ModelNotFoundError) as excinfo:
            await client.chat_completion({"model": "gpt-old", "messages": []})
    finally:
        await client.aclose()

    assert excinfo.value.model_id == "gpt-old"
    assert "gpt-old" in excinfo.value.message
    assert "not available" in excinfo.value.message
    assert "sk-secret-test-key" not in excinfo.value.message
    assert "sk-secret-test-key" not in str(excinfo.value.details)


@pytest.mark.asyncio
async def test_anthropic_429_parses_retry_after_header():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            429,
            headers={"Retry-After": "7"},
            json={
                "type": "error",
                "error": {"type": "rate_limit_error", "message": "slow down"},
            },
        )

    client = _anthropic_client(handler)
    try:
        with pytest.raises(ResourceExhaustedError) as excinfo:
            await client.messages({"model": "claude-test", "messages": []})
    finally:
        await client.aclose()

    assert excinfo.value.retry_after_seconds == 7.0
    assert excinfo.value.details["retry_after"] == 7.0


@pytest.mark.asyncio
async def test_anthropic_429_parses_http_date_retry_after():
    retry_at = datetime.now(UTC) + timedelta(seconds=30)

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            429,
            headers={"Retry-After": format_datetime(retry_at, usegmt=True)},
            json={
                "type": "error",
                "error": {"type": "rate_limit_error", "message": "slow down"},
            },
        )

    client = _anthropic_client(handler)
    try:
        with pytest.raises(ResourceExhaustedError) as excinfo:
            await client.messages({"model": "claude-test", "messages": []})
    finally:
        await client.aclose()

    assert excinfo.value.retry_after_seconds is not None
    assert 0.0 <= excinfo.value.retry_after_seconds <= 35.0


@pytest.mark.asyncio
async def test_anthropic_404_for_a_message_model_is_model_not_found():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            404,
            json={
                "type": "error",
                "error": {"type": "not_found_error", "message": "model not found"},
            },
        )

    client = _anthropic_client(handler)
    try:
        with pytest.raises(ModelNotFoundError) as excinfo:
            await client.messages({"model": "claude-old", "messages": []})
    finally:
        await client.aclose()

    assert excinfo.value.model_id == "claude-old"
    assert "claude-old" in excinfo.value.message
    assert "sk-ant-secret-test-key" not in excinfo.value.message
    assert "sk-ant-secret-test-key" not in str(excinfo.value.details)


@pytest.mark.asyncio
async def test_anthropic_503_model_not_available_stays_retryable():
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            503,
            headers={"Retry-After": "8"},
            json={
                "type": "error",
                "error": {
                    "type": "overloaded_error",
                    "message": "The model is not available because of high demand",
                },
            },
        )

    client = _anthropic_client(handler)
    try:
        with pytest.raises(ProviderUnavailableError) as excinfo:
            await client.messages({"model": "claude-test", "messages": []})
    finally:
        await client.aclose()

    assert excinfo.value.retryable is True
    assert excinfo.value.retry_after_seconds == 8.0
