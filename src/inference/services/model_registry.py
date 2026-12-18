"""Model registry.

Caches each provider's model list and resolves model references across
providers. Ambiguous bare model ids are reported rather than guessed, because
the same Hugging Face id may legitimately exist on two providers.
"""

from __future__ import annotations

import asyncio
import time
from collections.abc import Callable
from dataclasses import dataclass

from ..contracts.exceptions import (
    InferenceError,
    InvalidRequestError,
    ModelNotFoundError,
    ProviderUnavailableError,
)
from ..contracts.models import ModelInfo
from ..monitoring.diagnostics import build_occurrence, occurrence_log_extra
from ..monitoring.logging import get_logger
from ..providers.base import InferenceProvider
from ..providers.registry import ProviderRegistry

logger = get_logger(__name__)


@dataclass(slots=True)
class _CacheEntry:
    models: list[ModelInfo]
    fetched_at: float


class ModelRegistry:
    def __init__(
        self,
        providers: ProviderRegistry,
        *,
        cache_ttl_seconds: float = 30.0,
        clock: Callable[[], float] = time.monotonic,
        occurrence_store: object | None = None,
    ) -> None:
        self._providers = providers
        self._ttl = cache_ttl_seconds
        self._clock = clock
        self._occurrence_store = occurrence_store
        self._entries: dict[str, _CacheEntry] = {}
        self._inflight: dict[str, asyncio.Task[list[ModelInfo]]] = {}
        self._discovery_warned: dict[str, tuple[str, str]] = {}

    def _record_discovery_failure(
        self,
        provider: InferenceProvider,
        *,
        code: str,
        message: str,
        operation: str,
        severity: str = "warning",
        exception_type: str | None = None,
    ) -> None:
        key = (code, message)
        if severity == "warning" and self._discovery_warned.get(provider.provider_id) == key:
            return
        if severity == "warning":
            self._discovery_warned[provider.provider_id] = key
        occurrence = build_occurrence(
            severity=severity,
            code=code,
            operation=operation,
            message=message,
            source_boundary="inference.service",
            provider_id=provider.provider_id,
            integration_id=provider.provider_id,
            exception_type=exception_type,
        )
        logger.warning(
            "%s",
            message,
            extra={
                "provider_id": provider.provider_id,
                **occurrence_log_extra(occurrence),
            },
        )
        recorder = getattr(self._occurrence_store, "record", None)
        if callable(recorder):
            recorder(occurrence)

    def invalidate(self, provider_id: str | None = None) -> None:
        """Drop cached models and discard the current discovery marker.

        Clearing the in-flight entry makes an older discovery discard its
        result instead of repopulating the cache after invalidation.
        """
        if provider_id is None:
            self._entries.clear()
            self._inflight.clear()
        else:
            self._entries.pop(provider_id, None)
            self._inflight.pop(provider_id, None)

    def cached_count(self) -> int:
        """Count cached models without triggering another provider discovery."""
        return sum(len(entry.models) for entry in self._entries.values())

    async def models_for(
        self, provider: InferenceProvider, *, refresh: bool = False
    ) -> list[ModelInfo]:
        """Return a provider's models, coalescing discovery work.

        ``refresh=False`` serves a cache entry inside the TTL and otherwise
        joins the current discovery. ``refresh=True`` ignores cached data but
        still joins a discovery already running for the current cache state.
        Invalidation removes that discovery marker: an older discovery may
        finish for its waiters, but it cannot repopulate the cache, and later
        callers start a new discovery.
        """
        provider_id = provider.provider_id
        entry = self._entries.get(provider_id)
        if (
            not refresh
            and entry is not None
            and self._clock() - entry.fetched_at < self._ttl
        ):
            return list(entry.models)

        task = self._inflight.get(provider_id)
        if task is None or task.done():
            task = asyncio.create_task(self._discover(provider))
            self._inflight[provider_id] = task

            def _forget(done: asyncio.Task, provider_id: str = provider_id) -> None:
                if self._inflight.get(provider_id) is done:
                    self._inflight.pop(provider_id, None)
                if not done.cancelled():
                    done.exception()

            task.add_done_callback(_forget)
        return list(await asyncio.shield(task))

    async def _discover(self, provider: InferenceProvider) -> list[ModelInfo]:
        current_task = asyncio.current_task()
        models = list(await provider.discover_models())
        if self._inflight.get(provider.provider_id) is not current_task:
            logger.info(
                "Discarding model discovery superseded by cache invalidation",
                extra={"provider_id": provider.provider_id},
            )
            return models
        # Stamp after the await: a slow discovery must not be born expired.
        self._entries[provider.provider_id] = _CacheEntry(
            models=models, fetched_at=self._clock()
        )
        self._discovery_warned.pop(provider.provider_id, None)
        return models

    async def list_models(
        self, *, provider_id: str | None = None, refresh: bool = False
    ) -> list[ModelInfo]:
        if provider_id is not None:
            provider = self._providers.get(provider_id)
            return await self.models_for(provider, refresh=refresh)

        models: list[ModelInfo] = []
        for provider in self._providers.all():
            try:
                models.extend(await self.models_for(provider, refresh=refresh))
            except InferenceError as exc:
                # One unavailable provider must not hide the others' models.
                self._record_discovery_failure(
                    provider,
                    code="provider.health-degraded",
                    message=f"Model discovery failed: {exc.message}",
                    operation="provider.models",
                )
        models.sort(key=lambda model: (model.provider_id, model.model_id))
        return models

    async def refresh_all(self) -> dict[str, str | None]:
        """Refresh every provider; returns ``provider_id -> error code or None``."""
        results: dict[str, str | None] = {}
        for provider in self._providers.all():
            try:
                await self.models_for(provider, refresh=True)
                results[provider.provider_id] = None
            except InferenceError as exc:
                results[provider.provider_id] = exc.code
                self._record_discovery_failure(
                    provider,
                    code="provider.health-degraded",
                    message=f"Initial model discovery failed: {exc.message}",
                    operation="provider.models",
                )
            except Exception as exc:  # noqa: BLE001 - startup must not fail
                results[provider.provider_id] = type(exc).__name__
                self._record_discovery_failure(
                    provider,
                    code="provider.health-degraded",
                    message=(
                        "Initial model discovery crashed: "
                        f"{type(exc).__name__}"
                    ),
                    operation="provider.models",
                    severity="error",
                    exception_type=type(exc).__name__,
                )
        return results

    async def get(
        self, reference: str, provider_id: str | None = None
    ) -> tuple[InferenceProvider, ModelInfo]:
        """Resolve ``model_id``, ``provider/model_id`` or ``provider:model_id``."""
        provider_hint, model_ref = self._split(reference, provider_id)

        if provider_hint is not None:
            candidates: list[InferenceProvider] = [self._providers.get(provider_hint)]
        else:
            candidates = self._providers.all()

        matches: list[tuple[InferenceProvider, ModelInfo]] = []
        failures: list[InferenceError] = []
        for provider in candidates:
            try:
                models = await self.models_for(provider)
            except InferenceError as exc:
                if provider_hint is not None:
                    raise
                failures.append(exc)
                logger.debug(
                    "Skipping provider during model resolution",
                    extra={"provider_id": provider.provider_id, "error": exc.code},
                )
                continue
            for model in models:
                if model.model_id == model_ref or model.qualified_id == reference:
                    matches.append((provider, model))

        if not matches:
            # Every searched provider failed: report why, not "model not found".
            if failures and len(failures) == len(candidates):
                raise ProviderUnavailableError(
                    f"No provider could be queried for '{reference}'",
                    provider_id=provider_hint,
                    model_id=model_ref,
                    details={
                        "providers": {
                            failure.provider_id or "unknown": failure.code
                            for failure in failures
                        }
                    },
                )
            raise ModelNotFoundError(
                f"No provider exposes model '{reference}'",
                provider_id=provider_hint,
                model_id=model_ref,
                details={
                    "reference": reference,
                    "searched_providers": [
                        provider.provider_id for provider in candidates
                    ],
                },
            )
        unique = {
            (provider.provider_id, model.model_id): (provider, model)
            for provider, model in matches
        }
        if len(unique) > 1:
            raise InvalidRequestError(
                f"Model reference '{reference}' is ambiguous across providers",
                provider_id=provider_hint,
                model_id=model_ref,
                details={
                    "candidates": [model.qualified_id for _, model in unique.values()]
                },
            )
        return next(iter(unique.values()))

    def _split(self, reference: str, provider_id: str | None) -> tuple[str | None, str]:
        reference = reference.strip()
        if not reference:
            raise InvalidRequestError("Model reference must not be blank")

        if provider_id and reference.startswith(f"{provider_id}:"):
            return provider_id, reference[len(provider_id) + 1 :]
        if ":" in reference:
            head, _, tail = reference.partition(":")
            if head in self._providers:
                return head, tail
            if provider_id is None:
                raise InvalidRequestError(
                    f"Unknown provider prefix in model reference '{reference}'",
                    details={"known_providers": self._providers.ids()},
                )
        if provider_id is None and "/" in reference:
            head, _, tail = reference.partition("/")
            if head in self._providers and tail:
                return head, tail
        return provider_id, reference
