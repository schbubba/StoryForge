"""Basic model selection.

A transparent filter-and-rank pass over discovered models. It does not predict
performance or speculate about optimisation; every score component is listed in
:attr:`SelectionCandidate.reasons` so callers can see why a model won.
"""

from __future__ import annotations

from dataclasses import dataclass, field

from ..contracts.capabilities import Capability
from ..contracts.exceptions import (
    CapabilityNotSupportedError,
    InferenceError,
    InvalidRequestError,
    ProviderUnavailableError,
)
from ..contracts.models import HealthReport, ModelInfo, ModelState, ResourceInfo
from ..contracts.requests import (
    ModelScore,
    ModelSelectionCriteria,
    SelectionObjective,
)
from ..monitoring.logging import get_logger
from ..providers.base import InferenceProvider
from ..providers.registry import ProviderRegistry
from .model_registry import ModelRegistry
from .provider_discovery import ProviderDiscoveryService

logger = get_logger(__name__)


@dataclass(slots=True)
class SelectionCandidate:
    provider: InferenceProvider
    model: ModelInfo
    score: float
    reasons: list[str] = field(default_factory=list)


class ModelSelectionService:
    def __init__(
        self,
        *,
        providers: ProviderRegistry,
        models: ModelRegistry,
        discovery: ProviderDiscoveryService | None = None,
    ) -> None:
        self._providers = providers
        self._models = models
        self._discovery = discovery

    async def rank(
        self,
        criteria: ModelSelectionCriteria | None = None,
        *,
        provider_id: str | None = None,
    ) -> list[SelectionCandidate]:
        criteria = criteria or ModelSelectionCriteria()
        exclusions: list[str] = []
        candidates: list[SelectionCandidate] = []
        total_models = 0
        capability_blocked = 0
        missing_union: set[Capability] = set()

        providers = (
            [self._providers.get(provider_id)]
            if provider_id is not None
            else self._providers.all()
        )

        if provider_id is not None and criteria.required_locality is not None:
            pinned = providers[0]
            if pinned.locality is not criteria.required_locality:
                raise InvalidRequestError(
                    f"Provider '{provider_id}' is {pinned.locality.value}, not "
                    f"{criteria.required_locality.value}",
                    provider_id=provider_id,
                    details={
                        "required_locality": criteria.required_locality.value,
                        "provider_locality": pinned.locality.value,
                    },
                )

        for provider in providers:
            if (
                criteria.required_locality is not None
                and provider.locality is not criteria.required_locality
            ):
                exclusions.append(
                    f"{provider.provider_id}: locality {provider.locality.value} "
                    f"!= {criteria.required_locality.value}"
                )
                continue

            report: HealthReport | None = None
            if criteria.require_provider_availability:
                report = (
                    await self._discovery.health(provider)
                    if self._discovery is not None
                    else await provider.health()
                )
                if not report.is_available:
                    exclusions.append(
                        f"{provider.provider_id}: provider {report.status.value}"
                    )
                    continue
            try:
                models = await self._models.models_for(provider)
            except InferenceError as exc:
                exclusions.append(f"{provider.provider_id}: {exc.code}")
                continue

            for model in models:
                total_models += 1
                missing = model.capabilities.missing(criteria.required_capabilities)
                if missing:
                    capability_blocked += 1
                    missing_union.update(missing)
                    exclusions.append(
                        f"{model.qualified_id}: missing {', '.join(missing)}"
                    )
                    continue
                reason = self._rejection(model, provider, criteria)
                if reason is not None:
                    exclusions.append(reason)
                    continue
                score, notes = self._score(model, provider, criteria)
                candidates.append(
                    SelectionCandidate(
                        provider=provider, model=model, score=score, reasons=notes
                    )
                )

        candidates.sort(key=lambda c: (-c.score, c.provider.provider_id, c.model.model_id))

        if not candidates:
            details = {
                "exclusions": exclusions[:25],
                "criteria": criteria.model_dump(mode="json"),
            }
            # If capabilities alone excluded every model, the caller asked for
            # something no model supports: that is a 400, not an outage.
            if (
                total_models
                and capability_blocked == total_models
                and criteria.required_capabilities
            ):
                details["missing"] = sorted(missing_union)
                raise CapabilityNotSupportedError(
                    "No available model supports the required capabilities",
                    details=details,
                )
            raise ProviderUnavailableError(
                "No model satisfies the selection criteria", details=details
            )
        logger.debug(
            "Model selection completed",
            extra={
                "selected": candidates[0].model.qualified_id,
                "candidates": len(candidates),
            },
        )
        return candidates

    async def select(
        self,
        criteria: ModelSelectionCriteria | None = None,
        *,
        provider_id: str | None = None,
    ) -> tuple[InferenceProvider, ModelInfo, SelectionCandidate]:
        ranked = await self.rank(criteria, provider_id=provider_id)
        best = ranked[0]
        return best.provider, best.model, best

    # -- filtering ---------------------------------------------------------
    def _rejection(
        self,
        model: ModelInfo,
        provider: InferenceProvider,
        criteria: ModelSelectionCriteria,
    ) -> str | None:
        measured = self._measured_score(model, criteria)
        if (
            criteria.objective is SelectionObjective.QUALITY
            and criteria.min_quality_score is not None
        ):
            quality = measured.quality if measured is not None else None
            if quality is None:
                return (
                    f"{model.qualified_id}: no measured quality score for "
                    "the quality-first policy"
                )
            if quality < criteria.min_quality_score:
                return (
                    f"{model.qualified_id}: quality {quality:.3f} < "
                    f"{criteria.min_quality_score:.3f}"
                )

        if criteria.min_context_window is not None:
            if model.context_window is None or model.context_window < criteria.min_context_window:
                return (
                    f"{model.qualified_id}: context window {model.context_window} "
                    f"< {criteria.min_context_window}"
                )

        if (
            criteria.max_model_size_bytes is not None
            and model.size_bytes is not None
            and model.size_bytes > criteria.max_model_size_bytes
        ):
            return f"{model.qualified_id}: size {model.size_bytes} exceeds preference"

        if not criteria.allow_loading and model.state is ModelState.NOT_LOADED:
            return f"{model.qualified_id}: not loaded and loading is not allowed"

        if criteria.require_hardware_fit and not self._fits_hardware(model, provider):
            return (
                f"{model.qualified_id}: needs {model.memory_requirement_bytes} bytes, "
                "more than the reported free memory"
            )
        return None

    @staticmethod
    def _available_memory(resources: ResourceInfo | None) -> int | None:
        if resources is None:
            return None
        accelerators = [
            accelerator.memory_available_bytes
            for accelerator in resources.accelerators
            if accelerator.memory_available_bytes is not None
        ]
        if accelerators:
            return max(accelerators)
        return resources.system_memory_available_bytes

    def _fits_hardware(self, model: ModelInfo, provider: InferenceProvider) -> bool:
        required = model.memory_requirement_bytes
        if not required or model.state is ModelState.LOADED:
            return True
        available = self._available_memory(provider.resources())
        if available is None:
            # Unknown capacity is not evidence of a mismatch.
            return True
        return required <= available

    # -- scoring -----------------------------------------------------------
    def _score(
        self,
        model: ModelInfo,
        provider: InferenceProvider,
        criteria: ModelSelectionCriteria,
    ) -> tuple[float, list[str]]:
        score = 1.0
        reasons: list[str] = ["eligible"]

        if model.state is ModelState.LOADED:
            score += 1.5
            reasons.append("already loaded (+1.5)")

        preferred_models = set(criteria.preferred_models)
        if model.model_id in preferred_models or model.qualified_id in preferred_models:
            score += 3.0
            reasons.append("preferred model (+3.0)")

        if provider.provider_id in criteria.preferred_providers:
            score += 2.0
            reasons.append("preferred provider (+2.0)")

        if (
            criteria.preferred_locality is not None
            and provider.locality is criteria.preferred_locality
        ):
            score += 2.0
            reasons.append(f"preferred locality {provider.locality.value} (+2.0)")

        measured = self._measured_score(model, criteria)
        if measured is not None:
            if criteria.objective is SelectionObjective.QUALITY and measured.quality is not None:
                bonus = 5.0 * measured.quality
                score += bonus
                reasons.append(f"quality {measured.quality:.3f} (+{bonus:.2f})")
            elif criteria.objective is SelectionObjective.COST:
                total_cost = sum(
                    value
                    for value in (
                        measured.input_cost_per_million,
                        measured.output_cost_per_million,
                    )
                    if value is not None
                )
                if measured.input_cost_per_million is not None \
                        or measured.output_cost_per_million is not None:
                    bonus = 5.0 / (1.0 + total_cost)
                    score += bonus
                    reasons.append(f"cost {total_cost:.4f}/M (+{bonus:.2f})")
            elif criteria.objective is SelectionObjective.LATENCY \
                    and measured.latency_ms is not None:
                bonus = 5.0 / (1.0 + measured.latency_ms / 1000.0)
                score += bonus
                reasons.append(f"latency {measured.latency_ms:.0f}ms (+{bonus:.2f})")

        if (
            criteria.min_context_window is not None
            and model.context_window is not None
            and model.context_window > criteria.min_context_window
        ):
            headroom = model.context_window / criteria.min_context_window
            bonus = min(0.5, (headroom - 1.0) * 0.25)
            score += bonus
            reasons.append(f"context headroom (+{bonus:.2f})")

        # Deterministic tie-break: broader capability coverage wins slightly.
        breadth_bonus = 0.01 * len(model.capabilities.values)
        score += breadth_bonus
        reasons.append(f"capability breadth (+{breadth_bonus:.2f})")

        return round(score, 4), reasons

    @staticmethod
    def _measured_score(
        model: ModelInfo, criteria: ModelSelectionCriteria
    ) -> ModelScore | None:
        return criteria.model_scores.get(model.qualified_id) or criteria.model_scores.get(
            model.model_id
        )
