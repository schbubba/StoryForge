"""Security audit producer for the workflow runtime.

The audit service is owned by the .NET host. This module is a small
service-to-service client: it builds ``storyforge.audit/v1`` events, submits
mandatory events synchronously before a sensitive operation proceeds, and
queues operational events on a bounded background queue with retries.
"""

from __future__ import annotations

import asyncio
import base64
import contextlib
import json
import uuid
from datetime import UTC, datetime
from typing import Any

import httpx

from .contracts.exceptions import AuditUnavailableError
from .monitoring.logging import get_logger

logger = get_logger(__name__)

CONTRACT_SERVICE = "workflow-runtime"
SCHEMA_VERSION = 1
QUEUE_LIMIT = 256
DEFAULT_TIMEOUT_SECONDS = 2.0


def _now() -> str:
    return datetime.now(UTC).isoformat()


def actor_for_principal(principal: Any) -> dict[str, Any]:
    """Represent an API key principal in the audit actor shape."""
    if principal is None or getattr(principal, "anonymous", True):
        return {"type": "anonymous", "id": None, "name": "anonymous"}
    return {
        "type": "service",
        "id": getattr(principal, "key_id", None),
        "name": getattr(principal, "name", None) or "api-key",
    }


def request_source(request: Any) -> dict[str, Any]:
    """Correlation fields from an HTTP request; never a credential or body."""
    state = getattr(request, "state", None)
    request_id = getattr(state, "request_id", None)
    correlation_id = None
    headers = getattr(request, "headers", None)
    if headers is not None:
        correlation_id = headers.get("x-correlation-id") or headers.get(
            "x-request-id"
        )
    source: dict[str, Any] = {"service": CONTRACT_SERVICE}
    if isinstance(request_id, str) and request_id:
        source["requestId"] = request_id[:128]
    if isinstance(correlation_id, str) and correlation_id:
        source["correlationId"] = correlation_id[:128]
    client = getattr(request, "client", None)
    if client is not None and getattr(client, "host", None):
        source["remoteAddress"] = str(client.host)[:128]
    return source


def delegation_from_request(request: Any) -> list[dict[str, Any]]:
    """Read advisory delegated actor metadata from a host-proxied request."""
    headers = getattr(request, "headers", None)
    if headers is None:
        return []
    raw = headers.get("x-storyforge-delegated-actor")
    if not isinstance(raw, str) or not raw:
        return []
    try:
        padding = "=" * (-len(raw) % 4)
        decoded = json.loads(
            base64.urlsafe_b64decode(raw + padding).decode("utf-8")
        )
    except (ValueError, json.JSONDecodeError, UnicodeDecodeError):
        return []
    if not isinstance(decoded, dict):
        return []
    actor_type = decoded.get("type")
    name = decoded.get("name")
    actor_id = decoded.get("id")
    if (
        actor_type not in {"human", "agent", "service"}
        or not isinstance(name, str)
        or not name.strip()
    ):
        return []
    actor: dict[str, Any] = {"type": actor_type, "name": name.strip()[:128]}
    if isinstance(actor_id, str) and actor_id.strip():
        actor["id"] = actor_id.strip()[:128]
    return [actor]


def build_event(
    event_type: str,
    category: str,
    action: str,
    *,
    actor: dict[str, Any] | None = None,
    target_type: str | None = None,
    target_id: str | None = None,
    outcome: str = "success",
    severity: str = "info",
    reason: str | None = None,
    metadata: dict[str, Any] | None = None,
    source: dict[str, Any] | None = None,
    delegation: list[dict[str, Any]] | None = None,
) -> dict[str, Any]:
    """Build one versioned audit event without secrets or prompt content."""
    event: dict[str, Any] = {
        "schemaVersion": SCHEMA_VERSION,
        "eventId": f"aud_{uuid.uuid4().hex}",
        "eventType": event_type,
        "category": category,
        "occurredAt": _now(),
        "outcome": outcome,
        "severity": severity,
        "actor": actor or {"type": "service", "id": None, "name": CONTRACT_SERVICE},
        "delegation": delegation or [],
        "action": action,
        "metadata": metadata or {},
        "source": source or {"service": CONTRACT_SERVICE},
    }
    if target_type is not None:
        event["target"] = {"type": target_type, "id": target_id}
    if reason is not None:
        event["reason"] = reason
    return event


class AuditEmitter:
    """Async audit producer with a bounded best-effort queue."""

    def __init__(
        self,
        base_url: str,
        token: str,
        *,
        transport: httpx.AsyncBaseTransport | None = None,
        timeout: float = DEFAULT_TIMEOUT_SECONDS,
        queue_limit: int = QUEUE_LIMIT,
        verify: bool | str = True,
    ) -> None:
        base = base_url.strip().rstrip("/")
        if not base:
            raise ValueError("An audit service URL is required")
        if not token.strip():
            raise ValueError("An audit service token is required")
        self._base = base
        self._token = token.strip()
        self._queue_limit = max(1, queue_limit)
        self._client = httpx.AsyncClient(
            transport=transport,
            timeout=httpx.Timeout(timeout),
            follow_redirects=False,
            verify=verify,
        )
        self._queue: asyncio.Queue[dict[str, Any]] | None = None
        self._worker: asyncio.Task[None] | None = None
        self._closed = False

    @classmethod
    def from_settings(cls, settings: Any) -> AuditEmitter | None:
        url = getattr(settings, "audit_service_url", None)
        token = getattr(settings, "audit_service_token", None)
        if not url or token is None:
            return None
        value = token.get_secret_value() if hasattr(token, "get_secret_value") else str(token)
        ca_file = getattr(settings, "audit_service_ca_file", None)
        return cls(url, value, verify=ca_file or True)

    async def start(self) -> None:
        if self._closed or self._worker is not None:
            return
        self._queue = asyncio.Queue(maxsize=self._queue_limit)
        self._worker = asyncio.create_task(
            self._drain(), name="inference-audit-worker"
        )

    async def aclose(self) -> None:
        self._closed = True
        worker = self._worker
        self._worker = None
        if worker is not None:
            worker.cancel()
            with contextlib.suppress(asyncio.CancelledError):
                await worker
        self._queue = None
        await self._client.aclose()

    async def flush(self) -> None:
        """Wait until queued best-effort events have been attempted."""
        if self._queue is not None:
            await self._queue.join()

    async def preflight(self, event: dict[str, Any]) -> None:
        """Validate producer identity, store and event before a mutation."""
        last_error: BaseException | None = None
        for delay in (0.0, 0.05, 0.2):
            if delay:
                await asyncio.sleep(delay)
            try:
                response = await self._client.post(
                    self._base + "/events/preflight",
                    json=event,
                    headers={"Authorization": f"Bearer {self._token}"},
                )
            except (httpx.HTTPError, OSError) as error:
                last_error = error
                continue
            if response.status_code in (200, 204):
                return
            last_error = RuntimeError(f"HTTP {response.status_code}")
            if response.status_code in (400, 401, 403, 409):
                break
        event_type = str(event.get("eventType") or "unknown")
        logger.error(
            "Mandatory audit preflight failed",
            extra={
                "event_type": event_type,
                "diagnostic_code": "audit.preflight-failed",
            },
        )
        raise AuditUnavailableError(
            "The security audit service is unavailable"
        ) from last_error

    async def emit_mandatory(self, event: dict[str, Any]) -> None:
        """Submit an event for a sensitive operation, raising 503 on failure."""
        await self._post_with_retries(event, delays=(0.0, 0.05, 0.2), mandatory=True)

    async def enqueue(self, event: dict[str, Any]) -> None:
        """Queue a best-effort operational event without blocking the caller."""
        if self._closed:
            return
        if self._worker is None:
            await self.start()
        assert self._queue is not None
        try:
            self._queue.put_nowait(event)
        except asyncio.QueueFull:
            logger.warning(
                "Audit event queue is full; dropping a best-effort event",
                extra={
                    "event_type": event.get("eventType"),
                    "diagnostic_code": "audit.queue-full",
                },
            )

    async def _drain(self) -> None:
        assert self._queue is not None
        while True:
            event = await self._queue.get()
            try:
                await self._post_with_retries(event, delays=(0.0, 0.05), mandatory=False)
            finally:
                self._queue.task_done()

    async def _post_with_retries(
        self,
        event: dict[str, Any],
        *,
        delays: tuple[float, ...],
        mandatory: bool,
    ) -> None:
        last_error: BaseException | None = None
        for delay in delays:
            if delay:
                await asyncio.sleep(delay)
            try:
                response = await self._client.post(
                    self._base + "/events",
                    json=event,
                    headers={"Authorization": f"Bearer {self._token}"},
                )
            except (httpx.HTTPError, OSError) as error:
                last_error = error
                continue
            if response.status_code in (200, 201):
                return
            last_error = RuntimeError(f"HTTP {response.status_code}")
            if response.status_code in (400, 401, 403, 409):
                # A rejected event will not become valid by retrying.
                break
        event_type = str(event.get("eventType") or "unknown")
        if mandatory:
            logger.error(
                "Mandatory audit event could not be recorded",
                extra={
                    "event_type": event_type,
                    "diagnostic_code": "audit.mandatory-failed",
                },
            )
            raise AuditUnavailableError(
                "The security audit service is unavailable"
            ) from last_error
        logger.warning(
            "Best-effort audit event was not recorded",
            extra={
                "event_type": event_type,
                "error_family": type(last_error).__name__ if last_error else None,
                "diagnostic_code": "audit.best-effort-failed",
            },
        )


__all__ = [
    "AuditEmitter",
    "CONTRACT_SERVICE",
    "SCHEMA_VERSION",
    "actor_for_principal",
    "build_event",
    "request_source",
]
