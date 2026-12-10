"""The shipped llama.cpp definition, driven by a stub server.

The definition is data, so these tests prove its wire facts reach the shared
adapter: the health route, the model list, the output-token field and the
streaming shape. No llama.cpp binary, model or network is needed.
"""

from __future__ import annotations

import json

import httpx
import pytest

import inference.providers.openai_compatible.adapter as openai_adapter
from inference.configuration.settings import ServiceSettings
from inference.contracts import (
    Capability,
    ChatMessage,
    GenerationParameters,
    HealthStatus,
    InferenceRequest,
    Locality,
    MessageRole,
    ResponseFormat,
    ResponseFormatType,
)
from inference.contracts.exceptions import ProviderAuthenticationError
from inference.integrations import KNOWN_ADAPTERS, load_catalog, shipped_catalog
from inference.providers.registration import (
    ProviderConfig,
    build_openai_compatible,
    resolve_provider_configs,
)

MODEL = "../models/Meta-Llama-3.1-8B-Instruct-Q4_K_M.gguf"
EMBEDDING = "../models/nomic-embed-text-v1.5.Q8_0.gguf"

MODELS = {
    "object": "list",
    "data": [
        {"id": MODEL, "object": "model", "created": 1},
        {"id": EMBEDDING, "object": "model", "created": 2},
    ],
}

COMPLETION = {
    "choices": [{"message": {"content": "Paris"}, "finish_reason": "stop"}],
    "usage": {"prompt_tokens": 4, "completion_tokens": 1, "total_tokens": 5},
}


def _config() -> ProviderConfig:
    catalog = load_catalog(shipped_catalog(), adapters=KNOWN_ADAPTERS)
    configs = resolve_provider_configs(
        ServiceSettings(_env_file=None, providers={"llamacpp": True}),
        catalog,
        environ={},
    )
    return next(config for config in configs if config.definition_id == "llamacpp")


def _provider(monkeypatch, handler):
    real_client = openai_adapter.OpenAIHTTPClient

    def factory(**kwargs):
        return real_client(**kwargs, transport=httpx.MockTransport(handler))

    monkeypatch.setattr(openai_adapter, "OpenAIHTTPClient", factory)
    return build_openai_compatible(_config(), ServiceSettings(_env_file=None))


def _request(**parameters) -> InferenceRequest:
    return InferenceRequest(
        model=MODEL,
        messages=[ChatMessage(role=MessageRole.USER, content="Capital of France?")],
        parameters=GenerationParameters(**parameters),
    )


def test_the_definition_supplies_the_local_wire_profile() -> None:
    config = _config()

    assert config.enabled is True
    assert config.base_url == "http://127.0.0.1:9931/v1"
    assert config.locality is Locality.LOCAL
    assert config.tuning.max_tokens_field == "max_tokens"
    assert config.tuning.json_schema_supported is True
    assert config.tuning.degraded_on_503 is True
    assert config.tuning.per_model_capabilities is False
    assert config.tuning.excluded_model_patterns == ["*embed*"]


@pytest.mark.asyncio
async def test_a_loading_model_is_degraded_not_unhealthy(monkeypatch) -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        assert request.url.path == "/v1/health"
        return httpx.Response(
            503, json={"error": {"code": 503, "message": "Loading model"}}
        )

    report = await _provider(monkeypatch, handler).health()

    assert report.status is HealthStatus.DEGRADED


@pytest.mark.asyncio
async def test_discovery_lists_the_loaded_model_and_hides_embeddings(monkeypatch) -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json=MODELS)

    models = await _provider(monkeypatch, handler).discover_models()

    assert [model.model_id for model in models] == [MODEL]
    assert Capability.CHAT.value in models[0].capabilities.values


@pytest.mark.asyncio
async def test_chat_sends_max_tokens_and_returns_the_reply(monkeypatch) -> None:
    seen: dict[str, object] = {}

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        seen.update(json.loads(request.content))
        return httpx.Response(200, json=COMPLETION)

    provider = _provider(monkeypatch, handler)
    model = await provider.get_model(MODEL)

    response = await provider.infer(_request(max_tokens=16), model)

    assert seen["max_tokens"] == 16
    assert "max_completion_tokens" not in seen
    assert response.output.text == "Paris"


@pytest.mark.asyncio
async def test_a_json_schema_request_is_sent_and_parsed(monkeypatch) -> None:
    seen: dict[str, object] = {}

    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        seen.update(json.loads(request.content))
        return httpx.Response(
            200,
            json={
                "choices": [
                    {
                        "message": {"content": '{"name": "Ada"}'},
                        "finish_reason": "stop",
                    }
                ],
                "usage": {
                    "prompt_tokens": 4,
                    "completion_tokens": 1,
                    "total_tokens": 5,
                },
            },
        )

    provider = _provider(monkeypatch, handler)
    model = await provider.get_model(MODEL)
    request = _request(
        response_format=ResponseFormat(
            type=ResponseFormatType.JSON_SCHEMA,
            json_schema={
                "type": "object",
                "properties": {"name": {"type": "string"}},
            },
        )
    )

    response = await provider.infer(request, model)

    assert seen["response_format"]["type"] == "json_schema"
    assert "json_schema" in seen["response_format"]
    assert response.output.structured == {"name": "Ada"}


@pytest.mark.asyncio
async def test_streaming_yields_text_deltas(monkeypatch) -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.path == "/v1/models":
            return httpx.Response(200, json=MODELS)
        body = (
            'data: {"choices":[{"delta":{"content":"Pa"}}]}\n\n'
            'data: {"choices":[{"delta":{"content":"ris"},"finish_reason":"stop"}]}\n\n'
            "data: [DONE]\n\n"
        )
        return httpx.Response(
            200, text=body, headers={"content-type": "text/event-stream"}
        )

    provider = _provider(monkeypatch, handler)
    model = await provider.get_model(MODEL)

    chunks = [chunk async for chunk in provider.stream(_request(), model)]

    assert "".join(chunk.delta for chunk in chunks) == "Paris"


@pytest.mark.asyncio
async def test_a_rejected_key_keeps_its_error(monkeypatch) -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            401,
            json={"error": {"message": "Invalid API Key", "type": "authentication_error"}},
        )

    with pytest.raises(ProviderAuthenticationError):
        await _provider(monkeypatch, handler).discover_models()
