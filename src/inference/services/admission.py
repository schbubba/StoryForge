"""Bounded admission control in front of single-generation engines.

Providers advertise ``max_concurrency``; this controller is what actually
enforces it. Waiting is bounded twice — by queue depth and by a wait timeout —
so a stuck generation produces a fast 429 with ``Retry-After`` instead of a pile
of requests that each time out behind it.

One gate exists per provider. Capacity is read from the provider's advertised
capabilities when its gate is first created; it is not resized afterwards because
replacing a live semaphore would lose the in-flight count.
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

    def __init__(self, controller: AdmissionController, provider_id: str) -> None:
        self._controller = controller
        self._provider_id = provider_id
        self._released = False

    def release(self) -> None:
        if not self._released:
            self._released = True
            self._controller._release(self._provider_id)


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

    def _gate(self, provider_id: str, capacity: int) -> _Gate:
        gate = self._gates.get(provider_id)
        if gate is None:
            gate = _Gate(semaphore=asyncio.Semaphore(capacity), capacity=capacity)
            self._gates[provider_id] = gate
        return gate

    def _release(self, provider_id: str) -> None:
        gate = self._gates.get(provider_id)
        if gate is not None:
            gate.semaphore.release()

    def _reject(
        self, provider: InferenceProvider, gate: _Gate, reason: str
    ) -> AdmissionRejectedError:
        return AdmissionRejectedError(
            f"provider '{provider.provider_id}' is at capacity "
            f"(max_concurrency={gate.capacity}); {reason}",
            provider_id=provider.provider_id,
            details={
                "reason": reason,
                "queue_depth": self._queue_depth,
                "retry_after": self._retry_after_seconds,
            },
            retry_after_seconds=self._retry_after_seconds,
        )

    async def acquire(self, provider: InferenceProvider) -> AdmissionLease:
        capacity = max(1, provider.capabilities().max_concurrency)
        gate = self._gate(provider.provider_id, capacity)
        if gate.semaphore.locked():
            if gate.waiting >= self._queue_depth:
                raise self._reject(provider, gate, "queue_full")
            gate.waiting += 1
            try:
                await asyncio.wait_for(
                    gate.semaphore.acquire(), timeout=self._wait_seconds
                )
            except TimeoutError as exc:
                raise self._reject(provider, gate, "wait_timeout") from exc
            finally:
                gate.waiting -= 1
        else:
            await gate.semaphore.acquire()
        return AdmissionLease(self, provider.provider_id)


__all__ = ["AdmissionController", "AdmissionLease"]
