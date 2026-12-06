"""Provider registry: the only place providers are looked up by id."""

from __future__ import annotations

from ..contracts.exceptions import ProviderAlreadyRegisteredError, ProviderNotFoundError
from ..monitoring.logging import get_logger
from .base import InferenceProvider

logger = get_logger(__name__)


class ProviderRegistry:
    """In-memory registry of provider instances.

    Registration is synchronous and side-effect free; lifecycle calls happen
    explicitly so the registry stays usable in tests.
    """

    def __init__(self) -> None:
        self._providers: dict[str, InferenceProvider] = {}

    def register(self, provider: InferenceProvider) -> None:
        provider_id = provider.provider_id
        if not provider_id:
            raise ValueError("Cannot register a provider without a provider_id")
        if provider_id in self._providers:
            raise ProviderAlreadyRegisteredError(
                f"Provider '{provider_id}' is already registered",
                provider_id=provider_id,
            )
        self._providers[provider_id] = provider
        logger.info("Registered provider", extra={"provider_id": provider_id})

    def unregister(self, provider_id: str) -> None:
        if provider_id not in self._providers:
            raise ProviderNotFoundError(
                f"Unknown provider '{provider_id}'", provider_id=provider_id
            )
        del self._providers[provider_id]

    def get(self, provider_id: str) -> InferenceProvider:
        try:
            return self._providers[provider_id]
        except KeyError as exc:
            raise ProviderNotFoundError(
                f"Unknown provider '{provider_id}'",
                provider_id=provider_id,
                details={"registered": sorted(self._providers)},
            ) from exc

    def maybe_get(self, provider_id: str) -> InferenceProvider | None:
        return self._providers.get(provider_id)

    def all(self) -> list[InferenceProvider]:
        return [self._providers[key] for key in sorted(self._providers)]

    def ids(self) -> list[str]:
        return sorted(self._providers)

    async def startup_all(self) -> None:
        for provider in self.all():
            try:
                await provider.startup()
            except Exception:  # noqa: BLE001 - one broken provider must not stop the service
                logger.exception(
                    "Provider startup failed", extra={"provider_id": provider.provider_id}
                )

    async def shutdown_all(self) -> None:
        for provider in self.all():
            try:
                await provider.shutdown()
            except Exception:  # noqa: BLE001 - best-effort shutdown
                logger.exception(
                    "Provider shutdown failed", extra={"provider_id": provider.provider_id}
                )

    def __len__(self) -> int:
        return len(self._providers)

    def __contains__(self, provider_id: object) -> bool:
        return provider_id in self._providers

    def __iter__(self):
        return iter(self.all())
