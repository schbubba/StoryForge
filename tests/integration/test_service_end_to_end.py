"""End-to-end flows over the composed FastAPI service with mock providers."""

from __future__ import annotations

from tests.mocks.providers import MockProvider, make_model
from tests.support import make_client


def _providers() -> list[MockProvider]:
    alpha = MockProvider(
        provider_id="alpha",
        models=[
            make_model("shared-model", "alpha"),
            make_model("alpha-large", "alpha", context_window=65536),
        ],
    )
    beta = MockProvider(
        provider_id="beta",
        models=[
            make_model("shared-model", "beta", tool_calling=True, context_window=4096)
        ],
    )
    return [alpha, beta]


def test_provider_and_model_discovery_across_providers():
    with make_client(_providers()) as client:
        providers = client.get("/v1/providers").json()["providers"]
        assert [provider["provider_id"] for provider in providers] == ["alpha", "beta"]

        models = client.get("/v1/models").json()
        assert models["count"] == 3
        assert {model["qualified_id"] for model in models["models"]} == {
            "alpha:shared-model",
            "alpha:alpha-large",
            "beta:shared-model",
        }

        filtered = client.get("/v1/models", params={"provider_id": "beta"}).json()
        assert filtered["count"] == 1


def test_capability_discovery_reflects_all_providers():
    with make_client(_providers()) as client:
        report = client.get("/v1/capabilities").json()
        assert "text_generation" in report["capabilities"]
        assert {entry["provider_id"] for entry in report["providers"]} == {
            "alpha",
            "beta",
        }
        assert len(report["models"]) == 3


def test_selection_routes_to_the_only_tool_capable_model():
    with make_client(_providers()) as client:
        response = client.post(
            "/v1/inference",
            json={
                "messages": [{"role": "user", "content": "hi"}],
                "selection": {"required_capabilities": ["tool_calling"]},
            },
        )
        assert response.status_code == 200
        body = response.json()
        assert body["provider_id"] == "beta"
        assert body["model_id"] == "shared-model"


def test_selection_honours_preferred_provider():
    with make_client(_providers()) as client:
        response = client.post(
            "/v1/inference",
            json={
                "messages": [{"role": "user", "content": "hi"}],
                "selection": {"preferred_providers": ["alpha"]},
            },
        )
        assert response.status_code == 200
        assert response.json()["provider_id"] == "alpha"


def test_ambiguous_model_reference_is_rejected_with_candidates():
    with make_client(_providers()) as client:
        response = client.post(
            "/v1/inference",
            json={
                "model": "shared-model",
                "messages": [{"role": "user", "content": "hi"}],
            },
        )
        assert response.status_code == 400
        error = response.json()["error"]
        assert error["code"] == "invalid_request"
        assert sorted(error["details"]["candidates"]) == [
            "alpha:shared-model",
            "beta:shared-model",
        ]


def test_qualified_model_reference_selects_one_provider():
    with make_client(_providers()) as client:
        response = client.post(
            "/v1/inference",
            json={
                "model": "alpha:alpha-large",
                "messages": [{"role": "user", "content": "hi"}],
            },
        )
        assert response.status_code == 200
        assert response.json()["provider_id"] == "alpha"


def test_one_failing_provider_does_not_hide_the_healthy_one():
    alpha = MockProvider(provider_id="alpha", models=[make_model("m", "alpha")])
    beta = MockProvider(provider_id="beta", healthy=False)
    with make_client([alpha, beta]) as client:
        models = client.get("/v1/models").json()
        assert models["count"] == 1

        health = client.get("/v1/health")
        assert health.status_code == 200
        assert health.json()["status"] == "degraded"


def test_streaming_across_the_composed_service():
    with make_client(_providers()) as client:
        response = client.post(
            "/v1/inference/stream",
            json={
                "model": "alpha:alpha-large",
                "messages": [{"role": "user", "content": "hi"}],
            },
        )
        assert response.status_code == 200
        assert "event: metadata" in response.text
        assert "event: delta" in response.text
        assert "event: done" in response.text
