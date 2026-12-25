"""Composition root: the only place the object graph is wired together.

Tests and embedding applications can pass explicit provider instances, which is
how the full API is exercised without a real engine.
"""

from __future__ import annotations

from collections.abc import Sequence
from dataclasses import dataclass

from ..audit import AuditEmitter
from ..configuration.settings import ServiceSettings
from ..contracts.models import ModelInfo, ProviderInfo
from ..contracts.requests import LoadModelOptions
from ..integrations.loader import IntegrationCatalog
from ..media import (
    MediaEngine,
    MediaEngineCatalog,
    MediaService,
    media_catalog_and_availability,
    media_engine_availability,
)
from ..monitoring.metrics import MetricsRegistry
from ..providers.base import InferenceProvider
from ..providers.registry import ProviderRegistry
from ..security import AuthService
from ..security.capabilities import WorkflowCapabilityVerifier
from ..storage.config import RuntimeConfigStore
from ..storage.credentials import CredentialResolver
from ..storage.database import Database
from ..storage.diagnostics import DiagnosticOccurrenceStore
from ..storage.keys import ApiKeyStore
from ..storage.vault import SecretStore
from ..storage.verification import IntegrationVerificationStore
from ..workflow import WorkflowArtifactStore, WorkflowStepService
from .admission import AdmissionController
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
    workflow: WorkflowStepService
    metrics: MetricsRegistry
    config_store: RuntimeConfigStore | None = None
    api_keys: ApiKeyStore | None = None
    auth: AuthService | None = None
    verifications: IntegrationVerificationStore | None = None
    credential_resolver: CredentialResolver | None = None
    capability_verifier: WorkflowCapabilityVerifier | None = None
    diagnostic_occurrences: DiagnosticOccurrenceStore | None = None
    audit: AuditEmitter | None = None

    @property
    def secret_store(self):
        """The writable managed credential store, when one is available."""
        resolver = self.credential_resolver
        return resolver.secret_store if resolver is not None else None

    def __post_init__(self) -> None:
        # Credential resolution has one container channel; the composition
        # root derives it from the vault store when building the container.
        if self.credential_resolver is None:
            self.credential_resolver = CredentialResolver()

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
    catalog: IntegrationCatalog | None = None,
    media_engines: Sequence[MediaEngine] | None = None,
    config_store: RuntimeConfigStore | None = None,
    api_keys: ApiKeyStore | None = None,
    auth: AuthService | None = None,
    verifications: IntegrationVerificationStore | None = None,
    secret_store: SecretStore | None = None,
    credential_resolver: CredentialResolver | None = None,
    capability_verifier: WorkflowCapabilityVerifier | None = None,
    diagnostic_store: DiagnosticOccurrenceStore | None = None,
    database: Database | None = None,
    audit: AuditEmitter | None = None,
) -> ServiceContainer:
    metrics = MetricsRegistry()
    if diagnostic_store is None and database is not None:
        diagnostic_store = DiagnosticOccurrenceStore(database)
    resolved_diagnostic_store = diagnostic_store
    resolver = credential_resolver or CredentialResolver(
        secret_store, occurrence_store=resolved_diagnostic_store
    )
    resolved_secret_store = resolver.secret_store
    if capability_verifier is None and settings.capability_public_key_file:
        capability_verifier = WorkflowCapabilityVerifier.from_file(
            settings.capability_public_key_file
        )
    discovery = ProviderDiscoveryService(
        settings,
        secret_store=resolved_secret_store,
        credential_resolver=resolver,
        occurrence_store=resolved_diagnostic_store,
        verifications=verifications,
    )
    registry = await _build_providers(
        providers,
        catalog=catalog,
        discovery=discovery,
        occurrence_store=resolved_diagnostic_store,
    )
    models = ModelRegistry(
        registry,
        cache_ttl_seconds=settings.model_cache_ttl_seconds,
        occurrence_store=resolved_diagnostic_store,
    )
    media, admission = _build_media(
        settings,
        catalog=catalog,
        media_engines=media_engines,
        credential_resolver=resolver,
    )
    capabilities = CapabilityService(registry, models, media)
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
        admission=admission,
    )
    workflow = WorkflowStepService(
        inference=inference,
        media=media,
        artifacts=WorkflowArtifactStore(
            settings.artifact_root,
            max_bytes=settings.artifact_max_bytes,
            max_total_bytes=settings.artifact_store_max_bytes,
        ),
        secret_store=resolved_secret_store,
        capabilities=capability_verifier,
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
        workflow=workflow,
        metrics=metrics,
        config_store=config_store,
        api_keys=api_keys,
        auth=auth,
        verifications=verifications,
        credential_resolver=resolver,
        capability_verifier=capability_verifier,
        diagnostic_occurrences=resolved_diagnostic_store,
        audit=audit,
    )
    # Warm the model cache; failures are logged and surfaced per provider.
    await models.refresh_all()
    return container


async def _build_providers(
    providers: Sequence[InferenceProvider] | None,
    *,
    catalog: IntegrationCatalog | None,
    discovery: ProviderDiscoveryService,
    occurrence_store: DiagnosticOccurrenceStore | None = None,
) -> ProviderRegistry:
    """Register and start explicit providers or build them from the catalog."""
    registry = ProviderRegistry(occurrence_store=occurrence_store)
    # A caller that passes no explicit providers is registered from the catalog;
    # discovery refuses a missing one, so that rule has one owner.
    resolved = (
        list(providers) if providers is not None else discovery.build(catalog)
    )
    for provider in resolved:
        registry.register(provider)
    await registry.startup_all()
    return registry


def _build_media(
    settings: ServiceSettings,
    *,
    catalog: IntegrationCatalog | None,
    media_engines: Sequence[MediaEngine] | None,
    credential_resolver: CredentialResolver,
) -> tuple[MediaService, AdmissionController]:
    """Wire media engines, availability refresh and the shared admission controller."""
    media_availability = None
    availability_provider = None
    if media_engines is not None:
        # Explicit engines are a test or embedding decision: all can run.
        media_catalog = MediaEngineCatalog(media_engines)
    else:
        resolved_engines, media_availability = media_catalog_and_availability(
            catalog=catalog,
            credential_resolver=credential_resolver,
            live_credentials=True,
        )
        media_catalog = MediaEngineCatalog(resolved_engines)
        availability_provider = lambda: media_engine_availability(  # noqa: E731
            resolved_engines,
            catalog=catalog,
            credential_resolver=credential_resolver,
            base=media_availability,
        )
    # Text inference and media share one controller, so one pair of settings
    # controls the queue in front of both kinds of engine.
    admission = AdmissionController(
        queue_depth=settings.admission_queue_depth,
        wait_seconds=settings.admission_wait_seconds,
        retry_after_seconds=settings.admission_retry_after_seconds,
    )
    media = MediaService(
        media_catalog,
        media_availability,
        admission=admission,
        availability_provider=availability_provider,
    )
    return media, admission
