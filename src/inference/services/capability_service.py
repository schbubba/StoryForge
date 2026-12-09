"""Capability aggregation and enforcement."""

from __future__ import annotations

from collections.abc import Iterable

from ..contracts.capabilities import Capability
from ..contracts.exceptions import CapabilityNotSupportedError
from ..contracts.models import ModelInfo
from ..contracts.responses import (
    CapabilityReport,
    MediaEngineAvailability,
    ModelCapabilityEntry,
    ProviderCapabilityEntry,
)
from ..media.service import MediaService
from ..providers.registry import ProviderRegistry
from .model_registry import ModelRegistry


class CapabilityService:
    def __init__(
        self,
        providers: ProviderRegistry,
        models: ModelRegistry,
        media: MediaService | None = None,
    ) -> None:
        self._providers = providers
        self._models = models
        self._media = media

    async def report(self) -> CapabilityReport:
        models = await self._models.list_models()
        providers: list[ProviderCapabilityEntry] = []
        for provider in self._providers.all():
            providers.append(
                ProviderCapabilityEntry(
                    provider_id=provider.provider_id,
                    capabilities=provider.capabilities(),
                    model_count=sum(
                        1 for model in models if model.provider_id == provider.provider_id
                    ),
                )
            )

        # Keep identifiers verbatim, including ones this service does not know.
        available: set[str] = set()
        for model in models:
            available.update(model.capabilities.values)

        return CapabilityReport(
            capabilities=sorted(available),
            providers=providers,
            models=[
                ModelCapabilityEntry(
                    provider_id=model.provider_id,
                    model_id=model.model_id,
                    capabilities=model.capabilities,
                )
                for model in models
            ],
            # Each optional engine says why it is absent, using the probe text
            # that was logged when the catalog was built.
            media_engines=[
                MediaEngineAvailability(
                    engine_id=engine_id, available=is_available, reason=reason
                )
                for engine_id, is_available, reason in (
                    self._media.availability() if self._media is not None else []
                )
            ],
        )

    def ensure(self, model: ModelInfo, required: Iterable[Capability]) -> None:
        missing = model.capabilities.missing(required)
        if not missing:
            return
        raise CapabilityNotSupportedError(
            (
                f"Model '{model.model_id}' on provider '{model.provider_id}' does not "
                f"support: {', '.join(missing)}"
            ),
            provider_id=model.provider_id,
            model_id=model.model_id,
            details={"missing": missing, "supported": model.capabilities.values},
        )
