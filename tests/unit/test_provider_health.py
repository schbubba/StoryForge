import asyncio

import pytest

from inference.services.provider_discovery import ProviderDiscoveryService
from tests.mocks.providers import MockProvider
from tests.support import make_client, make_settings


class CountingProvider(MockProvider):
    def __init__(self, *, health_delay: float = 0.02, **kwargs) -> None:
        super().__init__(**kwargs)
        self.health_calls = 0
        self._health_delay = health_delay

    async def health(self):
        self.health_calls += 1
        await asyncio.sleep(self._health_delay)
        return await super().health()


@pytest.mark.asyncio
async def test_concurrent_health_probes_are_single_flight_even_without_cache():
    provider = CountingProvider()
    discovery = ProviderDiscoveryService(
        make_settings(provider_health_cache_seconds=0.0)
    )

    reports = await asyncio.gather(
        *(discovery.health(provider) for _ in range(8))
    )

    assert provider.health_calls == 1
    assert all(report.is_available for report in reports)


@pytest.mark.asyncio
async def test_health_reports_are_cached_until_ttl_expires():
    provider = CountingProvider(health_delay=0.0)
    clock = {"now": 100.0}
    discovery = ProviderDiscoveryService(
        make_settings(provider_health_cache_seconds=5.0),
        health_clock=lambda: clock["now"],
    )

    await discovery.health(provider)
    await discovery.health(provider)
    assert provider.health_calls == 1

    clock["now"] = 106.0
    await discovery.health(provider)
    assert provider.health_calls == 2


@pytest.mark.asyncio
async def test_provider_description_reuses_cached_health():
    provider = CountingProvider(health_delay=0.0)
    discovery = ProviderDiscoveryService(
        make_settings(provider_health_cache_seconds=30.0)
    )

    first = await discovery.describe(provider)
    second = await discovery.describe(provider)

    assert provider.health_calls == 1
    assert first.health.status == second.health.status


def test_metadata_routes_share_cached_health():
    provider = CountingProvider(health_delay=0.0)
    with make_client([provider], provider_health_cache_seconds=30.0) as client:
        assert client.get("/v1/health").status_code == 200
        assert client.get("/v1/providers").status_code == 200
        assert client.get("/v1/providers/mock").status_code == 200

    assert provider.health_calls == 1
