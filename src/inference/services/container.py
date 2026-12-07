"""Composition root: the only place the object graph is wired together.

Tests and embedding applications can pass explicit provider instances, which is
how the full API is exercised without AirLLM or Colibri.
"""

from __future__ import annotations

from collections.abc import Sequence
from dataclasses import dataclass

from ..configuration.settings import ServiceSettings
from ..contracts.models import ModelInfo, ProviderInfo
from ..contracts.requests import LoadModelOptions
from ..media import MediaEngine, MediaEngineCatalog, MediaService, default_media_engines
from ..monitoring.metrics import MetricsRegistry
from ..providers.base import InferenceProvider
from ..providers.registry import ProviderRegistry
from ..security import AuthService
from ..storage.config import RuntimeConfigStore
from ..storage.keys import ApiKeyStore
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
    media: MediaService
    metrics: MetricsRegistry
    config_store: RuntimeConfigStore | None = None
    api_keys: ApiKeyStore | None = None
    auth: AuthService | None = None

    async def describe_providers(self) -> list[ProviderInfo]:
        return await self.discovery.describe_all(self.providers.all())

    async def describe_provider(self, provider_id: str) -> ProviderInfo:
        return await self.discovery.describe(self.providers.get(provider_id))

    async def load_model(
        self,
        provider_id: str,
        model_id: str,
        options: LoadModelOptions | None = None,
    ) -> ModelInfo:
        """Load a model through its provider and refresh the model cache."""
        provider = self.providers.get(provider_id)
        model = await provider.load_model(model_id, options)
        self.models.invalidate(provider_id)
        self.discovery.invalidate_health(provider_id)
        return model

    async def unload_model(self, provider_id: str, model_id: str) -> None:
        """Unload a model through its provider and refresh the model cache."""
        provider = self.providers.get(provider_id)
        await provider.unload_model(model_id)
        self.models.invalidate(provider_id)
        self.discovery.invalidate_health(provider_id)

    async def aclose(self) -> None:
        await self.providers.shutdown_all()


async def build_container(
    settings: ServiceSettings,
    providers: Sequence[InferenceProvider] | None = None,
    *,
    media_engines: Sequence[MediaEngine] | None = None,
    config_store: RuntimeConfigStore | None = None,
    api_keys: ApiKeyStore | None = None,
    auth: AuthService | None = None,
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
    media = MediaService(
        MediaEngineCatalog(
            media_engines if media_engines is not None else default_media_engines()
        )
    )
    container = ServiceContainer(
        settings=settings,
        providers=registry,
        discovery=discovery,
        models=models,
        capabilities=capabilities,
        selection=selection,
        inference=inference,
        media=media,
        metrics=metrics,
        config_store=config_store,
        api_keys=api_keys,
        auth=auth,
    )
    # Warm the model cache; failures are logged and surfaced per provider.
    await models.refresh_all()
    return container
