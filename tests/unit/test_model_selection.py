import pytest

from inference.contracts import (
    AcceleratorInfo,
    Capability,
    ModelSelectionCriteria,
    ModelState,
    ResourceInfo,
)
from inference.contracts.exceptions import ProviderUnavailableError
from inference.providers.registry import ProviderRegistry
from inference.services.model_registry import ModelRegistry
from inference.services.model_selection import ModelSelectionService
from tests.mocks.providers import MockProvider, make_model


def _selection(*providers: MockProvider) -> ModelSelectionService:
    registry = ProviderRegistry()
    for provider in providers:
        registry.register(provider)
    return ModelSelectionService(
        providers=registry, models=ModelRegistry(registry, cache_ttl_seconds=0)
    )


@pytest.mark.asyncio
async def test_required_capabilities_filter_models():
    provider = MockProvider(
        models=[
            make_model("plain", tool_calling=False),
            make_model("tools", tool_calling=True),
        ]
    )
    selection = _selection(provider)

    _, model, candidate = await selection.select(
        ModelSelectionCriteria(required_capabilities=[Capability.TOOL_CALLING])
    )
    assert model.model_id == "tools"
    assert "eligible" in candidate.reasons


@pytest.mark.asyncio
async def test_minimum_context_window_is_enforced():
    provider = MockProvider(
        models=[
            make_model("small", context_window=2048),
            make_model("large", context_window=32768),
        ]
    )
    selection = _selection(provider)

    _, model, _ = await selection.select(ModelSelectionCriteria(min_context_window=8192))
    assert model.model_id == "large"


@pytest.mark.asyncio
async def test_preferred_model_and_provider_raise_the_score():
    alpha = MockProvider(provider_id="alpha", models=[make_model("a", "alpha")])
    beta = MockProvider(provider_id="beta", models=[make_model("b", "beta")])
    selection = _selection(alpha, beta)

    _, model, _ = await selection.select(ModelSelectionCriteria(preferred_models=["b"]))
    assert model.model_id == "b"

    _, model, _ = await selection.select(
        ModelSelectionCriteria(preferred_providers=["alpha"])
    )
    assert model.provider_id == "alpha"


@pytest.mark.asyncio
async def test_loaded_model_is_preferred_over_an_unloaded_one():
    provider = MockProvider(
        models=[
            make_model("cold", state=ModelState.NOT_LOADED),
            make_model("warm", state=ModelState.LOADED),
        ]
    )
    selection = _selection(provider)

    _, model, candidate = await selection.select()
    assert model.model_id == "warm"
    assert any("already loaded" in reason for reason in candidate.reasons)


@pytest.mark.asyncio
async def test_unavailable_provider_is_skipped_when_another_is_available():
    broken = MockProvider(provider_id="broken", healthy=False)
    healthy = MockProvider(provider_id="healthy", models=[make_model("m", "healthy")])
    selection = _selection(broken, healthy)

    _, model, _ = await selection.select()
    assert model.provider_id == "healthy"


@pytest.mark.asyncio
async def test_hardware_fit_excludes_models_that_cannot_fit():
    resources = ResourceInfo(
        accelerators=[
            AcceleratorInfo(
                kind="cuda",
                memory_total_bytes=8 * 1024**3,
                memory_available_bytes=6 * 1024**3,
            )
        ]
    )
    provider = MockProvider(
        models=[
            make_model(
                "huge",
                state=ModelState.NOT_LOADED,
                memory_requirement_bytes=64 * 1024**3,
            )
        ],
        resources=resources,
    )
    selection = _selection(provider)

    with pytest.raises(ProviderUnavailableError) as excinfo:
        await selection.select()
    assert "needs" in str(excinfo.value.details["exclusions"])


@pytest.mark.asyncio
async def test_unknown_hardware_capacity_does_not_reject_a_model():
    provider = MockProvider(models=[make_model("big", memory_requirement_bytes=10**12)])
    selection = _selection(provider)

    _, model, _ = await selection.select()
    assert model.model_id == "big"


@pytest.mark.asyncio
async def test_zero_free_accelerator_memory_rejects_oversized_model():
    gib = 1024**3
    resources = ResourceInfo(
        system_memory_available_bytes=64 * gib,
        accelerators=[
            AcceleratorInfo(
                kind="cuda",
                memory_total_bytes=8 * gib,
                memory_available_bytes=0,
            )
        ],
    )
    provider = MockProvider(
        models=[
            make_model(
                "oversized",
                state=ModelState.NOT_LOADED,
                memory_requirement_bytes=8 * gib,
            )
        ],
        resources=resources,
    )
    selection = _selection(provider)

    with pytest.raises(ProviderUnavailableError) as excinfo:
        await selection.select()
    assert "needs" in str(excinfo.value.details["exclusions"])


@pytest.mark.asyncio
async def test_free_accelerator_memory_allows_fitting_model():
    gib = 1024**3
    resources = ResourceInfo(
        system_memory_available_bytes=gib,
        accelerators=[
            AcceleratorInfo(
                kind="cuda",
                memory_total_bytes=16 * gib,
                memory_available_bytes=16 * gib,
            )
        ],
    )
    provider = MockProvider(
        models=[
            make_model(
                "fitting",
                state=ModelState.NOT_LOADED,
                memory_requirement_bytes=8 * gib,
            )
        ],
        resources=resources,
    )
    selection = _selection(provider)

    _, model, _ = await selection.select()
    assert model.model_id == "fitting"


@pytest.mark.asyncio
async def test_missing_accelerator_memory_falls_back_to_system_memory():
    gib = 1024**3
    resources = ResourceInfo(
        system_memory_available_bytes=64 * gib,
        accelerators=[AcceleratorInfo(kind="cuda", memory_total_bytes=8 * gib)],
    )
    provider = MockProvider(
        models=[
            make_model(
                "fitting",
                state=ModelState.NOT_LOADED,
                memory_requirement_bytes=8 * gib,
            )
        ],
        resources=resources,
    )
    selection = _selection(provider)

    _, model, _ = await selection.select()
    assert model.model_id == "fitting"


@pytest.mark.asyncio
async def test_missing_accelerator_memory_rejects_model_over_system_memory():
    gib = 1024**3
    resources = ResourceInfo(
        system_memory_available_bytes=gib,
        accelerators=[AcceleratorInfo(kind="cuda", memory_total_bytes=8 * gib)],
    )
    provider = MockProvider(
        models=[
            make_model(
                "oversized",
                state=ModelState.NOT_LOADED,
                memory_requirement_bytes=8 * gib,
            )
        ],
        resources=resources,
    )
    selection = _selection(provider)

    with pytest.raises(ProviderUnavailableError):
        await selection.select()


@pytest.mark.asyncio
async def test_missing_accelerator_and_system_memory_keeps_unknown_capacity():
    resources = ResourceInfo(
        accelerators=[AcceleratorInfo(kind="cuda", memory_total_bytes=8 * 1024**3)]
    )
    provider = MockProvider(
        models=[
            make_model(
                "big",
                state=ModelState.NOT_LOADED,
                memory_requirement_bytes=64 * 1024**3,
            )
        ],
        resources=resources,
    )
    selection = _selection(provider)

    _, model, _ = await selection.select()
    assert model.model_id == "big"


@pytest.mark.asyncio
async def test_no_accelerator_uses_system_memory_budget():
    gib = 1024**3
    provider = MockProvider(
        models=[
            make_model(
                "oversized",
                state=ModelState.NOT_LOADED,
                memory_requirement_bytes=8 * gib,
            )
        ],
        resources=ResourceInfo(system_memory_available_bytes=gib),
    )
    selection = _selection(provider)

    with pytest.raises(ProviderUnavailableError):
        await selection.select()


@pytest.mark.asyncio
async def test_missing_resource_report_keeps_unknown_capacity():
    provider = MockProvider(
        models=[
            make_model(
                "big",
                state=ModelState.NOT_LOADED,
                memory_requirement_bytes=64 * 1024**3,
            )
        ]
    )
    selection = _selection(provider)

    _, model, _ = await selection.select()
    assert model.model_id == "big"


@pytest.mark.asyncio
async def test_provider_scoped_selection_restricts_candidates():
    alpha = MockProvider(provider_id="alpha", models=[make_model("a", "alpha")])
    beta = MockProvider(provider_id="beta", models=[make_model("b", "beta")])
    selection = _selection(alpha, beta)

    provider, model, _ = await selection.select(provider_id="beta")
    assert provider.provider_id == "beta"
    assert model.model_id == "b"
