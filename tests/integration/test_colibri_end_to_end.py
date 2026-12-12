"""Colibri adapter exercised through the API against a mock HTTP transport."""

from __future__ import annotations

import json

import httpx

from inference.configuration.settings import ColibriSettings
from inference.providers.openai_compatible.adapter import OpenAICompatibleProvider
from inference.providers.openai_compatible.client import OpenAIHTTPClient
from tests.support import COLIBRI_ROUTES, make_client


def _handler(request: httpx.Request) -> httpx.Response:
    if request.url.path == "/health":
        return httpx.Response(200, json={"status": "ok", "max_tokens": 1024})
    if request.url.path == "/v1/models":
        return httpx.Response(
            200,
            json={
                "object": "list",
                "data": [
                    {
                        "id": "glm-5.2-colibri",
                        "object": "model",
                        "owned_by": "colibri",
                        "context_length": 65536,
                    }
                ],
            },
        )
    if request.url.path == "/v1/chat/completions":
        payload = json.loads(request.content)
        if payload.get("stream"):
            body = (
                'data: {"choices":[{"delta":{"content":"Paris"},"index":0}]}\n\n'
                'data: {"choices":[{"delta":{},"finish_reason":"stop","index":0}]}\n\n'
                "data: [DONE]\n\n"
            )
            return httpx.Response(
                200, text=body, headers={"content-type": "text/event-stream"}
            )
        return httpx.Response(
            200,
            json={
                "choices": [{"message": {"content": "Paris"}, "finish_reason": "stop"}],
                "usage": {"prompt_tokens": 4, "completion_tokens": 1, "total_tokens": 5},
            },
        )
    return httpx.Response(404, json={"error": {"message": "not found"}})


def _colibri() -> OpenAICompatibleProvider:
    settings = ColibriSettings(_env_file=None, base_url="http://127.0.0.1:8000")
    client = OpenAIHTTPClient(
        base_url="http://127.0.0.1:8000",
        api_key=None,
        chat_path=COLIBRI_ROUTES.chat,
        models_path=COLIBRI_ROUTES.models,
        health_path=COLIBRI_ROUTES.health,
        health_timeout=settings.health_timeout_seconds,
        provider_id="colibri",
        provider_name=settings.display_name,
        transport=httpx.MockTransport(_handler),
    )
    return OpenAICompatibleProvider(
        settings, client=client, provider_id="colibri", routes=COLIBRI_ROUTES
    )


def test_colibri_is_discovered_inferred_and_streamed_through_the_api():
    with make_client([_colibri()]) as client:
        health = client.get("/v1/health")
        assert health.status_code == 200
        assert health.json()["providers"][0]["health"]["status"] == "healthy"
        descriptors = client.get("/v1/providers").json()["providers"]
        assert descriptors[0]["version"] == "external"

        models = client.get("/v1/models").json()
        assert models["count"] == 1
        model = models["models"][0]
        assert model["model_id"] == "glm-5.2-colibri"
        assert model["context_window"] == 65536
        assert model["state"] == "unmanaged"

        response = client.post(
            "/v1/inference",
            json={
                "model": "glm-5.2-colibri",
                "messages": [{"role": "user", "content": "Capital of France?"}],
            },
        )
        assert response.status_code == 200
        assert response.json()["output"]["text"] == "Paris"

        streamed = client.post(
            "/v1/inference/stream",
            json={
                "model": "glm-5.2-colibri",
                "messages": [{"role": "user", "content": "Capital of France?"}],
            },
        )
        assert streamed.status_code == 200
        assert '"delta":"Paris"' in streamed.text
