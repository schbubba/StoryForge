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
from ..contracts.exceptions import ConfigurationError
from ..contracts.models import (
    HealthReport,
    HealthStatus,
    ProviderInfo,
    ProviderStatus,
)
from ..integrations.loader import IntegrationCatalog
from ..monitoring.logging import get_logger
from ..providers.base import InferenceProvider
from ..providers.registration import (
    ADAPTER_REGISTRY,
    AdapterFactory,
    ProviderConfig,
    resolve_provider_configs,
)
from ..storage.credentials import CredentialResolver
from ..storage.vault import SecretStore

logger = get_logger(__name__)


class ProviderDiscoveryService:
    def __init__(
        self,
        settings: ServiceSettings,
        *,
        adapter_factories: Mapping[str, AdapterFactory] | None = None,
        health_clock: Callable[[], float] = time.monotonic,
        secret_store: SecretStore | None = None,
        credential_resolver: CredentialResolver | None = None,
    ) -> None:
        self._settings = settings
        self._adapter_factories: dict[str, AdapterFactory] = dict(
            {name: entry.factory for name, entry in ADAPTER_REGISTRY.items()}
            if adapter_factories is None
            else adapter_factories
        )
        self._secret_store = secret_store
        self._credential_resolver = credential_resolver
        self._health_ttl = settings.provider_health_cache_seconds
        self._clock = health_clock
        self._health_cache: dict[str, tuple[float, HealthReport]] = {}
        self._health_inflight: dict[str, asyncio.Task[HealthReport]] = {}
        self._configs: list[ProviderConfig] = []
        self._resolved = False

    @property
    def configs(self) -> list[ProviderConfig] | None:
        """The definition settings from the last build, disabled ones included.

        An operator needs to see a definition the environment switched off, so
        the disabled ones stay here even though they build no provider. None
        means no catalog was resolved, so no definition settings exist to show.
        """
        return list(self._configs) if self._resolved else None

    def build(
        self,
        catalog: IntegrationCatalog | None,
        *,
        environ: Mapping[str, str] | None = None,
    ) -> list[InferenceProvider]:
        """Instantiate the enabled providers, isolating failures.

        One provider is built per enabled inference definition through its
        adapter. There is no second path: a provider that is not in the catalog
        does not exist, and the catalog is validated before this runs.
        """
        if catalog is None:
            raise ConfigurationError(
                "No integration catalog was loaded; providers cannot be registered"
            )
        return self._build_from_catalog(catalog, environ)

    def _build_from_catalog(
        self, catalog: IntegrationCatalog, environ: Mapping[str, str] | None
    ) -> list[InferenceProvider]:
        providers: list[InferenceProvider] = []
        configs = resolve_provider_configs(
            self._settings,
            catalog,
            environ=environ,
            secret_store=self._secret_store,
            credential_resolver=self._credential_resolver,
        )
        self._configs = list(configs)
        self._resolved = True
        for config in configs:
            if not config.enabled:
                logger.info(
                    "Integration provider disabled by configuration",
                    extra={"provider_id": config.definition_id},
                )
                continue
            factory = self._adapter_factories.get(config.adapter)
            if factory is None:
                raise ConfigurationError(
                    f"Integration '{config.definition_id}' names adapter "
                    f"'{config.adapter}', which has no registered factory",
                    details={
                        "definition": config.definition_id,
                        "adapter": config.adapter,
                    },
                )
            try:
                provider = factory(config, self._settings)
            except Exception:  # noqa: BLE001 - a bad provider must not stop the service
                logger.exception(
                    "Provider could not be constructed",
                    extra={
                        "provider_id": config.definition_id,
                        "adapter": config.adapter,
                    },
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
