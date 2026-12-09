"""Bounded admission control in front of single-generation engines.

Providers advertise ``max_concurrency``; this controller is what actually
enforces it. Waiting is bounded twice — by queue depth and by a wait timeout —
so a stuck generation produces a fast 429 with ``Retry-After`` instead of a pile
of requests that each time out behind it.

One gate exists per provider and per media engine. Capacity is read from the
provider's advertised capabilities or the engine's ``max_concurrency`` when its gate
is first created; it is not resized afterwards because replacing a live semaphore
would lose the in-flight count.
"""

from __future__ import annotations

import asyncio
from dataclasses import dataclass

from ..contracts.exceptions import AdmissionRejectedError
from ..providers.base import InferenceProvider


@dataclass(slots=True)
class _Gate:
    semaphore: asyncio.Semaphore
    capacity: int
    waiting: int = 0


class AdmissionLease:
    """One admitted slot. Releasing twice is safe."""

    def __init__(self, controller: AdmissionController, key: str) -> None:
        self._controller = controller
        self._key = key
        self._released = False

    def release(self) -> None:
        if not self._released:
            self._released = True
            self._controller._release(self._key)


class AdmissionController:
    def __init__(
        self,
        *,
        queue_depth: int,
        wait_seconds: float,
        retry_after_seconds: float,
    ) -> None:
        self._queue_depth = queue_depth
        self._wait_seconds = wait_seconds
        self._retry_after_seconds = retry_after_seconds
        self._gates: dict[str, _Gate] = {}

    def _gate(self, key: str, capacity: int) -> _Gate:
        gate = self._gates.get(key)
        if gate is None:
            gate = _Gate(semaphore=asyncio.Semaphore(capacity), capacity=capacity)
            self._gates[key] = gate
        return gate

    def _release(self, key: str) -> None:
        gate = self._gates.get(key)
        if gate is not None:
            gate.semaphore.release()

    def _reject(
        self,
        label: str,
        gate: _Gate,
        reason: str,
        *,
        provider_id: str | None,
        details: dict[str, str],
    ) -> AdmissionRejectedError:
        return AdmissionRejectedError(
            f"{label} is at capacity (max_concurrency={gate.capacity}); {reason}",
            provider_id=provider_id,
            details={
                **details,
                "reason": reason,
                "queue_depth": self._queue_depth,
                "retry_after": self._retry_after_seconds,
            },
            retry_after_seconds=self._retry_after_seconds,
        )

    async def _admit(
        self,
        *,
        key: str,
        capacity: int,
        label: str,
        provider_id: str | None,
        details: dict[str, str],
    ) -> AdmissionLease:
        # A cap below 1 would deadlock the gate, so it still means one slot.
        gate = self._gate(key, max(1, capacity))
        if gate.semaphore.locked():
            if gate.waiting >= self._queue_depth:
                raise self._reject(
                    label, gate, "queue_full", provider_id=provider_id, details=details
                )
            gate.waiting += 1
            try:
                await asyncio.wait_for(
                    gate.semaphore.acquire(), timeout=self._wait_seconds
                )
            except TimeoutError as exc:
                raise self._reject(
                    label, gate, "wait_timeout", provider_id=provider_id, details=details
                ) from exc
            finally:
                gate.waiting -= 1
        else:
            await gate.semaphore.acquire()
        return AdmissionLease(self, key)

    async def acquire(self, provider: InferenceProvider) -> AdmissionLease:
        """Admit one inference call against the provider's own capacity."""
        return await self._admit(
            key=f"provider:{provider.provider_id}",
            capacity=provider.capabilities().max_concurrency,
            label=f"provider '{provider.provider_id}'",
            provider_id=provider.provider_id,
            details={},
        )

    async def admit_media_engine(
        self, engine_id: str, capacity: int
    ) -> AdmissionLease:
        """Admit one media generation against the engine's own capacity.

        A local engine that loads one model or pipeline advertises one slot, so a
        second request waits or is rejected instead of loading a second copy.
        """
        return await self._admit(
            key=f"media:{engine_id}",
            capacity=capacity,
            label=f"media engine '{engine_id}'",
            provider_id=None,
            details={"engine_id": engine_id},
        )


__all__ = ["AdmissionController", "AdmissionLease"]
