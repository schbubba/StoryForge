"""Composition root: the only place the object graph is wired together.

Tests and embedding applications can pass explicit provider instances, which is
how the full API is exercised without AirLLM or Colibri.
"""

from __future__ import annotations

from collections.abc import Sequence
from dataclasses import dataclass

from ..configuration.settings import ServiceSettings
from ..contracts.models import ProviderInfo
from ..monitoring.metrics import MetricsRegistry
from ..providers.base import InferenceProvider
from ..providers.registry import ProviderRegistry
from .capability_service import CapabilityService
from .inference_service import InferenceService
from .model_registry import ModelRegistry
from .model_selection import ModelSelectionService
from .provider_discovery import ProviderDiscoveryService


@dataclass(slots=True)
class ServiceContainer:
    settings: ServiceSettings
    providers: ProviderRegistry
    discovery: ProviderDiscoveryService
    models: ModelRegistry
    capabilities: CapabilityService
    selection: ModelSelectionService
    inference: InferenceService
    metrics: MetricsRegistry

    async def describe_providers(self) -> list[ProviderInfo]:
        return await self.discovery.describe_all(self.providers.all())

    async def describe_provider(self, provider_id: str) -> ProviderInfo:
        return await self.discovery.describe(self.providers.get(provider_id))

    async def aclose(self) -> None:
        await self.providers.shutdown_all()


async def build_container(
    settings: ServiceSettings,
    providers: Sequence[InferenceProvider] | None = None,
) -> ServiceContainer:
    metrics = MetricsRegistry()
    registry = ProviderRegistry()
    discovery = ProviderDiscoveryService(settings)

    resolved = list(providers) if providers is not None else discovery.build()
    for provider in resolved:
        registry.register(provider)
    await registry.startup_all()

    models = ModelRegistry(registry, cache_ttl_seconds=settings.model_cache_ttl_seconds)
    capabilities = CapabilityService(registry, models)
    selection = ModelSelectionService(
        providers=registry, models=models, discovery=discovery
    )
    inference = InferenceService(
        providers=registry,
        models=models,
        selection=selection,
        capabilities=capabilities,
        metrics=metrics,
        settings=settings,
    )
    container = ServiceContainer(
        settings=settings,
        providers=registry,
        discovery=discovery,
        models=models,
        capabilities=capabilities,
        selection=selection,
        inference=inference,
        metrics=metrics,
    )
    # Warm the model cache; failures are logged and surfaced per provider.
    await models.refresh_all()
    return container
