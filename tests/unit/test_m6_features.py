import httpx
import pytest

from inference.configuration.settings import ModelPricing, PricingSettings
from inference.contracts import (
    Capability,
    ModelScore,
    ModelSelectionCriteria,
    ModelState,
    SelectionObjective,
)
from inference.contracts.exceptions import ProviderUnavailableError
from inference.providers.openai_compatible.verification import verify_model
from inference.providers.registry import ProviderRegistry
from inference.services.model_registry import ModelRegistry
from inference.services.model_selection import ModelSelectionService
from tests.mocks.providers import MockProvider, make_model
from tests.support import make_client


def _selection(*providers: MockProvider) -> ModelSelectionService:
    registry = ProviderRegistry()
    for provider in providers:
        registry.register(provider)
    return ModelSelectionService(
        providers=registry, models=ModelRegistry(registry, cache_ttl_seconds=0)
    )


def test_load_and_unload_warm_and_release_a_model():
    provider = MockProvider(models=[make_model(state=ModelState.NOT_LOADED)])
    with make_client([provider], auto_load_models=True) as client:
        loaded = client.post("/v1/providers/mock/models/mock-7b/load", json={})
        assert loaded.status_code == 200
        assert loaded.json()["state"] == "loaded"
        assert provider.load_calls == 1

        unloaded = client.post("/v1/providers/mock/models/mock-7b/unload")
        assert unloaded.status_code == 204
        assert provider.unload_calls == 1

        inference = client.post(
            "/v1/inference",
            json={"model": "mock-7b", "messages": [{"role": "user", "content": "hi"}]},
        )
        assert inference.status_code == 200
        assert provider.load_calls == 2


def test_unprefetched_model_refusal_is_actionable_over_http():
    provider = MockProvider(models=[make_model(state=ModelState.NOT_LOADED)])
    with make_client([provider]) as client:
        response = client.post(
            "/v1/inference",
            json={"model": "mock-7b", "messages": [{"role": "user", "content": "hi"}]},
        )

    error = response.json()["error"]
    assert response.status_code == 502
    assert error["code"] == "model_load_failed"
    # The caller must be able to act without reading the service log.
    assert error["details"]["environment_variable"] == "INFERENCE_AUTO_LOAD_MODELS"
    assert "--download-models" in error["details"]["install"]
    assert provider.load_calls == 0


def test_load_returns_capability_error_for_unmanaged_engine():
    provider = MockProvider(load_on_demand=False)
    with make_client([provider]) as client:
        response = client.post("/v1/providers/mock/models/mock-7b/load", json={})
        assert response.status_code == 400
        assert response.json()["error"]["code"] == "capability_not_supported"


def test_pricing_adds_cost_and_pricing_source_to_usage():
    settings_pricing = PricingSettings(
        _env_file=None,
        models={
            "mock:mock-7b": ModelPricing(
                input_per_million_tokens=1.0, output_per_million_tokens=2.0
            )
        },
    )
    provider = MockProvider()
    with make_client([provider], pricing=settings_pricing) as client:
        response = client.post(
            "/v1/inference",
            json={"model": "mock-7b", "messages": [{"role": "user", "content": "one two three"}]},
        )
    assert response.status_code == 200
    usage = response.json()["usage"]
    expected = (usage["prompt_tokens"] + 2 * usage["completion_tokens"]) / 1_000_000
    assert usage["estimated_cost_usd"] == pytest.approx(expected)
    assert usage["pricing_model"] == "mock:mock-7b"


def test_missing_pricing_stays_null_not_zero():
    provider = MockProvider()
    with make_client([provider], pricing=PricingSettings(_env_file=None)) as client:
        response = client.post(
            "/v1/inference",
            json={"model": "mock-7b", "messages": [{"role": "user", "content": "hi"}]},
        )
    usage = response.json()["usage"]
    assert usage["estimated_cost_usd"] is None
    assert usage["pricing_model"] is None


@pytest.mark.asyncio
async def test_quality_objective_excludes_models_below_the_floor():
    provider = MockProvider(
        models=[make_model("cheap"), make_model("good"), make_model("unscored")]
    )
    selection = _selection(provider)

    _, model, candidate = await selection.select(
        ModelSelectionCriteria(
            objective=SelectionObjective.QUALITY,
            min_quality_score=0.8,
            model_scores={
                "mock:cheap": ModelScore(quality=0.4),
                "mock:good": ModelScore(quality=0.95),
            },
        )
    )
    assert model.model_id == "good"
    assert any("quality 0.950" in reason for reason in candidate.reasons)

    with pytest.raises(ProviderUnavailableError):
        await selection.select(
            ModelSelectionCriteria(
                objective=SelectionObjective.QUALITY,
                min_quality_score=0.9,
                model_scores={"mock:cheap": ModelScore(quality=0.4)},
            )
        )


@pytest.mark.asyncio
async def test_cost_and_latency_objectives_use_supplied_scores():
    provider = MockProvider(models=[make_model("slow"), make_model("fast")])
    selection = _selection(provider)

    _, model, _ = await selection.select(
        ModelSelectionCriteria(
            objective=SelectionObjective.LATENCY,
            model_scores={
                "mock:slow": ModelScore(latency_ms=4000),
                "mock:fast": ModelScore(latency_ms=200),
            },
        )
    )
    assert model.model_id == "fast"

    _, model, _ = await selection.select(
        ModelSelectionCriteria(
            objective=SelectionObjective.COST,
            model_scores={
                "mock:slow": ModelScore(input_cost_per_million=9),
                "mock:fast": ModelScore(input_cost_per_million=0.5),
            },
        )
    )
    assert model.model_id == "fast"


@pytest.mark.asyncio
async def test_capability_verification_records_each_result():
    class FakeClient:
        async def chat_completion(self, payload):
            if payload.get("tools"):
                return {"choices": [{"message": {"tool_calls": [{"id": "1"}]}}]}
            if "stop" in payload:
                return {"choices": [{"message": {"content": "1, 2"}, "finish_reason": "stop"}]}
            if payload.get("response_format"):
                return {"choices": [{"message": {"content": '{"ok": true}'}}]}
            if payload.get("logprobs"):
                return {
                    "choices": [
                        {
                            "message": {"content": "hello"},
                            "logprobs": {"content": [{"token": "hello", "logprob": -0.1}]},
                        }
                    ]
                }
            if payload.get("messages", [{}])[0].get("name"):
                return {"choices": [{"message": {"content": "ready"}}]}
            return {"choices": [{"message": {"content": "4", "reasoning_content": "2+2"}}]}

    verification = await verify_model(
        FakeClient(),
        "glm-test",
        engine_version="0.9.0",
        capabilities=(
            Capability.TOOL_CALLING,
            Capability.STOP_SEQUENCES,
            Capability.STRUCTURED_OUTPUT,
            Capability.MESSAGE_NAMES,
            Capability.LOGPROBS,
            Capability.REASONING,
        ),
    )
    assert verification.engine_version == "0.9.0"
    assert [result.capability for result in verification.results] == [
        "tool_calling",
        "stop_sequences",
        "structured_output",
        "message_names",
        "logprobs",
        "reasoning",
    ]
    assert all(result.passed for result in verification.results)


@pytest.mark.asyncio
async def test_capability_verification_marks_failures_without_raising():
    class FakeClient:
        async def chat_completion(self, payload):
            raise httpx.ConnectError("engine down")

    verification = await verify_model(
        FakeClient(), "glm-test", capabilities=(Capability.TOOL_CALLING,)
    )
    assert verification.results[0].passed is False
    assert "ConnectError" in verification.results[0].detail
