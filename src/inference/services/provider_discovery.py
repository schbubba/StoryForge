"""Provider discovery.

Constructs the configured providers and turns them into descriptors. A provider
that cannot be constructed, or whose health probe fails, is still reported with
an unhealthy status instead of disappearing.
"""

from __future__ import annotations

import asyncio
import time
from collections.abc import Callable, Mapping, Sequence

from ..configuration.settings import ServiceSettings
from ..contracts.capabilities import ProviderCapabilities
from ..contracts.models import (
    HealthReport,
    HealthStatus,
    ProviderInfo,
    ProviderStatus,
)
from ..monitoring.logging import get_logger
from ..providers.airllm import create_airllm_provider
from ..providers.base import InferenceProvider
from ..providers.colibri import create_colibri_provider
from ..providers.openai_compatible import create_openai_provider

logger = get_logger(__name__)

ProviderFactory = Callable[[ServiceSettings], InferenceProvider | None]

DEFAULT_FACTORIES: Mapping[str, ProviderFactory] = {
    "airllm": create_airllm_provider,
    "colibri": create_colibri_provider,
    "openai": create_openai_provider,
}


class ProviderDiscoveryService:
    def __init__(
        self,
        settings: ServiceSettings,
        *,
        factories: Mapping[str, ProviderFactory] | None = None,
        health_clock: Callable[[], float] = time.monotonic,
    ) -> None:
        self._settings = settings
        self._factories: dict[str, ProviderFactory] = dict(
            DEFAULT_FACTORIES if factories is None else factories
        )
        self._health_ttl = settings.provider_health_cache_seconds
        self._clock = health_clock
        self._health_cache: dict[str, tuple[float, HealthReport]] = {}
        self._health_inflight: dict[str, asyncio.Task[HealthReport]] = {}

    @property
    def factories(self) -> Mapping[str, ProviderFactory]:
        return dict(self._factories)

    def build(self) -> list[InferenceProvider]:
        """Instantiate every enabled provider, isolating failures."""
        providers: list[InferenceProvider] = []
        for provider_id, factory in self._factories.items():
            try:
                provider = factory(self._settings)
            except Exception:  # noqa: BLE001 - a bad provider must not stop the service
                logger.exception(
                    "Provider could not be constructed", extra={"provider_id": provider_id}
                )
                continue
            if provider is not None:
                providers.append(provider)
        return providers

    async def health(self, provider: InferenceProvider) -> HealthReport:
        """Return a cached health report or coalesce one in-flight probe.

        The cache is optional (``provider_health_cache_seconds``), but concurrent
        callers always share one probe even when caching is disabled. A slow or
        hung provider probe therefore cannot fan out across metadata requests.
        """
        provider_id = provider.provider_id
        if self._health_ttl > 0:
            cached = self._health_cache.get(provider_id)
            if cached is not None and self._clock() - cached[0] < self._health_ttl:
                return cached[1]

        task = self._health_inflight.get(provider_id)
        if task is None:
            task = asyncio.create_task(self._probe_health(provider))
            self._health_inflight[provider_id] = task

            def _forget(done: asyncio.Task, provider_id: str = provider_id) -> None:
                if self._health_inflight.get(provider_id) is done:
                    self._health_inflight.pop(provider_id, None)
                if not done.cancelled():
                    done.exception()

            task.add_done_callback(_forget)
        return await asyncio.shield(task)

    async def _probe_health(self, provider: InferenceProvider) -> HealthReport:
        report = await provider.health()
        if self._health_ttl > 0:
            self._health_cache[provider.provider_id] = (self._clock(), report)
        return report

    def invalidate_health(self, provider_id: str | None = None) -> None:
        if provider_id is None:
            self._health_cache.clear()
        else:
            self._health_cache.pop(provider_id, None)

    async def describe(self, provider: InferenceProvider) -> ProviderInfo:
        try:
            health = await self.health(provider)
            return await provider.describe(health=health)
        except Exception as exc:  # noqa: BLE001 - report, never fail the listing
            logger.exception(
                "Provider description failed", extra={"provider_id": provider.provider_id}
            )
            try:
                capabilities = provider.capabilities()
            except Exception:  # noqa: BLE001
                capabilities = ProviderCapabilities()
            return ProviderInfo(
                provider_id=provider.provider_id,
                display_name=provider.display_name,
                transport=provider.transport,
                locality=provider.locality,
                status=ProviderStatus.ERROR,
                description=provider.description or None,
                capabilities=capabilities,
                health=HealthReport(
                    status=HealthStatus.UNHEALTHY,
                    message=f"Provider description failed: {type(exc).__name__}",
                    details={"error": type(exc).__name__},
                ),
            )

    async def describe_all(
        self, providers: Sequence[InferenceProvider]
    ) -> list[ProviderInfo]:
        return list(await asyncio.gather(*(self.describe(provider) for provider in providers)))
