import asyncio

import pytest

from inference.contracts import ModelState
from inference.contracts.exceptions import (
    InvalidRequestError,
    ModelNotFoundError,
    ProviderUnavailableError,
)
from inference.providers.registry import ProviderRegistry
from inference.services.model_registry import ModelRegistry
from tests.mocks.providers import MockProvider, make_model


class ControlledDiscoveryProvider(MockProvider):
    """Mock provider whose second discovery can be held open by a test.

    The first discovery seeds the cache with a cold model. The second snapshots
    that state and blocks, so the test can load the model and invalidate the
    cache while the stale snapshot is still in flight. The third discovery
    observes the loaded state and completes immediately.
    """

    def __init__(self) -> None:
        super().__init__(
            provider_id="controlled",
            models=[
                make_model(
                    "cold",
                    provider_id="controlled",
                    state=ModelState.NOT_LOADED,
                )
            ],
        )
        self.second_discovery_started = asyncio.Event()
        self.release_second_discovery = asyncio.Event()

    async def discover_models(self):
        self.discovery_calls += 1
        snapshot = [
            model.model_copy(
                update={
                    "state": (
                        ModelState.LOADED
                        if model.model_id in self.loaded
                        else ModelState.NOT_LOADED
                    )
                }
            )
            for model in self._models
        ]
        if self.discovery_calls == 2:
            self.second_discovery_started.set()
            await self.release_second_discovery.wait()
        return snapshot


def _registry(*providers: MockProvider) -> ProviderRegistry:
    registry = ProviderRegistry()
    for provider in providers:
        registry.register(provider)
    return registry


@pytest.mark.asyncio
async def test_models_are_cached_until_ttl_expires_and_refresh_bypasses_cache():
    provider = MockProvider()
    clock = {"now": 100.0}
    models = ModelRegistry(
        _registry(provider), cache_ttl_seconds=30.0, clock=lambda: clock["now"]
    )

    await models.models_for(provider)
    await models.models_for(provider)
    assert provider.discovery_calls == 1

    clock["now"] = 200.0
    await models.models_for(provider)
    assert provider.discovery_calls == 2

    await models.models_for(provider, refresh=True)
    assert provider.discovery_calls == 3


@pytest.mark.asyncio
async def test_concurrent_model_discovery_is_single_flight():
    provider = MockProvider()
    models = ModelRegistry(_registry(provider), cache_ttl_seconds=30.0)

    results = await asyncio.gather(*(models.models_for(provider) for _ in range(8)))

    assert provider.discovery_calls == 1
    assert all(len(result) == 1 for result in results)


@pytest.mark.asyncio
async def test_concurrent_model_discovery_is_single_flight_without_cache():
    provider = MockProvider()
    models = ModelRegistry(_registry(provider), cache_ttl_seconds=0.0)

    await asyncio.gather(*(models.models_for(provider) for _ in range(8)))

    assert provider.discovery_calls == 1


@pytest.mark.asyncio
async def test_inflight_discovery_cannot_overwrite_invalidation_after_model_load():
    provider = ControlledDiscoveryProvider()
    models = ModelRegistry(_registry(provider), cache_ttl_seconds=30.0)

    initial = await models.models_for(provider)
    assert initial[0].state is ModelState.NOT_LOADED

    stale_discovery = asyncio.create_task(models.models_for(provider, refresh=True))
    await asyncio.wait_for(provider.second_discovery_started.wait(), timeout=1.0)

    await provider.load_model("cold")
    models.invalidate(provider.provider_id)

    # A refresh after invalidation must start a new discovery instead of
    # joining the stale one that is still blocked.
    refreshed = await asyncio.wait_for(
        models.models_for(provider, refresh=True), timeout=1.0
    )
    assert refreshed[0].state is ModelState.LOADED
    assert provider.discovery_calls == 3

    provider.release_second_discovery.set()
    stale = await asyncio.wait_for(stale_discovery, timeout=1.0)
    assert stale[0].state is ModelState.NOT_LOADED

    # The stale discovery may finish for its waiter, but it must not replace
    # the cache entry created after the model load.
    assert (await models.models_for(provider))[0].state is ModelState.LOADED
    assert provider.discovery_calls == 3


@pytest.mark.asyncio
async def test_qualified_reference_forms_resolve():
    alpha = MockProvider(provider_id="alpha", models=[make_model("shared", "alpha")])
    beta = MockProvider(provider_id="beta", models=[make_model("shared", "beta")])
    models = ModelRegistry(_registry(alpha, beta))

    for reference in ("alpha:shared", "alpha/shared"):
        provider, model = await models.get(reference)
        assert provider.provider_id == "alpha"
        assert model.model_id == "shared"


@pytest.mark.asyncio
async def test_bare_model_id_is_ambiguous_across_providers():
    alpha = MockProvider(provider_id="alpha", models=[make_model("shared", "alpha")])
    beta = MockProvider(provider_id="beta", models=[make_model("shared", "beta")])
    models = ModelRegistry(_registry(alpha, beta))

    with pytest.raises(InvalidRequestError) as excinfo:
        await models.get("shared")

    candidates = excinfo.value.details["candidates"]
    assert sorted(candidates) == ["alpha:shared", "beta:shared"]


@pytest.mark.asyncio
async def test_bare_model_id_resolves_when_unique():
    provider = MockProvider(models=[make_model("only-model")])
    models = ModelRegistry(_registry(provider))

    resolved_provider, resolved_model = await models.get("only-model")
    assert resolved_provider is provider
    assert resolved_model.model_id == "only-model"


@pytest.mark.asyncio
async def test_unknown_model_raises_not_found():
    models = ModelRegistry(_registry(MockProvider()))
    with pytest.raises(ModelNotFoundError):
        await models.get("does-not-exist")


@pytest.mark.asyncio
async def test_unavailable_provider_surfaces_provider_error_not_model_not_found():
    models = ModelRegistry(_registry(MockProvider(healthy=False)))
    with pytest.raises(ProviderUnavailableError):
        await models.get("mock-7b")


@pytest.mark.asyncio
async def test_list_models_skips_failing_providers():
    healthy = MockProvider(provider_id="healthy", models=[make_model("m1", "healthy")])
    broken = MockProvider(provider_id="broken", healthy=False)
    models = ModelRegistry(_registry(healthy, broken))

    listed = await models.list_models()
    assert [model.model_id for model in listed] == ["m1"]


@pytest.mark.asyncio
async def test_explicit_provider_error_propagates_for_model_listing():
    broken = MockProvider(provider_id="broken", healthy=False)
    models = ModelRegistry(_registry(broken))

    with pytest.raises(ProviderUnavailableError):
        await models.list_models(provider_id="broken")


@pytest.mark.asyncio
async def test_unknown_provider_prefix_is_reported():
    models = ModelRegistry(_registry(MockProvider()))
    with pytest.raises(InvalidRequestError):
        await models.get("unknownprovider:model")
