"""HTTP client for the Anthropic Messages API.

The only module that knows the wire format. It sends the declared message and
model routes, speaks server-sent events when ``stream`` is true, and keeps the
Anthropic error shape: ``{"type": "error", "error": {"type", "message"}}``.

Anthropic authenticates with ``x-api-key`` and requires a version header on
every request. Both live here, next to the request they belong to, so no other
module repeats them.
"""

from __future__ import annotations

import json
from collections.abc import AsyncIterator, Callable, Mapping
from typing import Any

import httpx

from ...contracts.exceptions import ProviderProtocolError
from ..client_support import model_id_from_payload
from ..http_client import HTTPResult, ProviderHTTPClient
from ..http_client import brief as _brief
from ..limits import (
    MAX_MODEL_ENTRIES,
    MAX_MODEL_ENTRY_BYTES,
    MAX_RESPONSE_BODY_BYTES,
    MAX_SSE_LINE_BYTES,
    MAX_STREAM_BYTES,
    check_model_entries,
    iter_sse_lines,
)

#: The Messages API version this client sends. Anthropic refuses a request
#: without it, so it is not configurable per request.
API_VERSION = "2023-06-01"

#: The model list is paginated; 100 is the documented page size.
MODEL_PAGE_SIZE = 100
#: A bound that keeps a broken cursor from looping forever.
MODEL_PAGE_LIMIT = 20


def _parse_sse_line(line: str) -> str | None:
    """The ``data:`` payload of one SSE line, or None for anything else."""
    line = line.strip()
    if not line or line.startswith(":"):
        return None
    if not line.startswith("data:"):
        return None
    return line[len("data:") :].strip()


class AnthropicHTTPClient(ProviderHTTPClient):
    unavailable_statuses = (503, 529)

    def __init__(
        self,
        *,
        base_url: str,
        api_key: str | None,
        messages_path: str,
        api_key_provider: Callable[[], str | None] | None = None,
        models_path: str,
        health_path: str,
        api_version: str = API_VERSION,
        timeout: float = 300.0,
        connect_timeout: float = 5.0,
        health_timeout: float = 10.0,
        discovery_timeout: float = 10.0,
        verify_tls: bool = True,
        provider_id: str = "anthropic",
        provider_name: str = "Anthropic",
        transport: httpx.AsyncBaseTransport | None = None,
    ) -> None:
        self._messages_path = messages_path
        self._models_path = models_path
        self._health_path = health_path
        headers = {
            "Accept": "application/json",
            "User-Agent": "python-inference/0.1",
            "anthropic-version": api_version,
        }
        self._api_key = api_key
        self._api_key_provider = api_key_provider
        super().__init__(
            base_url=base_url,
            provider_id=provider_id,
            provider_name=provider_name,
            headers=headers,
            timeout=timeout,
            connect_timeout=connect_timeout,
            health_timeout=health_timeout,
            discovery_timeout=discovery_timeout,
            verify_tls=verify_tls,
            transport=transport,
        )

    def _auth_headers(self) -> dict[str, str]:
        """The current credential header, resolved for this request."""
        api_key = (
            self._api_key_provider()
            if self._api_key_provider is not None
            else self._api_key
        )
        return {"x-api-key": api_key} if api_key else {}

    def _response_body_limit(self) -> int:
        return MAX_RESPONSE_BODY_BYTES

    def _upstream_code(self, error: dict[str, Any]) -> str:
        return str(error.get("type") or "")

    def _is_context_length_error(
        self, status: int, upstream_code: str, message: str
    ) -> bool:
        # Anthropic reports an over-long prompt as a plain invalid request.
        return status == 400 and "prompt is too long" in message.lower()

    # -- endpoints ---------------------------------------------------------
    async def health(self) -> HTTPResult:
        """Probe the key and the address over the declared health route.

        The model list is the health route: it needs the key and the version
        header, so a 200 proves both, and it has its own short timeout.
        """
        return await self._get(self._health_path, override=self._health_timeout)

    async def list_models(self) -> list[dict[str, Any]]:
        """Every model on the account, following the cursor.

        The list is paginated. Reading one page would silently hide models an
        account can use, so the cursor is followed until ``has_more`` is false.
        """
        entries: list[dict[str, Any]] = []
        after: str | None = None
        for _ in range(MODEL_PAGE_LIMIT):
            params: dict[str, str | int] = {"limit": MODEL_PAGE_SIZE}
            if after is not None:
                params["after_id"] = after
            result = await self._get(self._models_path, params=params)
            if result.status_code >= 400:
                self._raise_for_result(result)
            data = result.body.get("data")
            if not isinstance(data, list):
                raise ProviderProtocolError(
                    f"{self._name} /models did not return a 'data' array",
                    provider_id=self._provider_id,
                    details={"status_code": result.status_code},
                )
            entries.extend(entry for entry in data if isinstance(entry, dict))
            check_model_entries(
                entries,
                name=self._name,
                provider_id=self._provider_id,
                entry_limit=MAX_MODEL_ENTRIES,
                entry_bytes=MAX_MODEL_ENTRY_BYTES,
                total_entries=len(data),
            )
            if not result.body.get("has_more"):
                return entries
            last = result.body.get("last_id")
            if not isinstance(last, str) or not last or last == after:
                # A cursor that does not advance cannot be followed; stopping
                # here would present a partial list as the whole account.
                raise ProviderProtocolError(
                    f"{self._name} /models pagination did not advance",
                    provider_id=self._provider_id,
                    details={"last_id": last, "after_id": after},
                )
            after = last
        raise ProviderProtocolError(
            f"{self._name} /models returned more than "
            f"{MODEL_PAGE_LIMIT * MODEL_PAGE_SIZE} models",
            provider_id=self._provider_id,
            details={"pages": MODEL_PAGE_LIMIT},
        )

    async def messages(self, payload: dict[str, Any]) -> dict[str, Any]:
        result = await self._post(self._messages_path, payload)
        if result.status_code >= 400:
            self._raise_for_result(
                result, model_id=model_id_from_payload(payload)
            )
        if not result.body:
            raise ProviderProtocolError(
                f"{self._name} returned an empty message body",
                provider_id=self._provider_id,
                details={"status_code": result.status_code},
            )
        return result.body

    async def stream_messages(
        self, payload: dict[str, Any]
    ) -> AsyncIterator[dict[str, Any]]:
        """Yield each SSE frame's JSON object, in order.

        Anthropic sends named events, but the payload always repeats its type,
        so the event name is not read. An ``error`` frame is yielded and the
        adapter reports it: ending the stream quietly would look like success.
        """
        async with self._stream_request(self._messages_path, payload) as response:
            if response.status_code >= 400:
                self._raise_for_result(
                    await self._read_result(response),
                    model_id=model_id_from_payload(payload),
                )
            async for line in iter_sse_lines(
                response,
                name=self._name,
                provider_id=self._provider_id,
                line_limit=MAX_SSE_LINE_BYTES,
                total_limit=MAX_STREAM_BYTES,
            ):
                event = _parse_sse_line(line)
                if event is None:
                    continue
                try:
                    frame = json.loads(event)
                except json.JSONDecodeError as exc:
                    raise ProviderProtocolError(
                        f"{self._name} emitted a malformed SSE frame",
                        provider_id=self._provider_id,
                        details={"frame": _brief(event, 200)},
                        cause=exc,
                    ) from exc
                if isinstance(frame, dict):
                    yield frame


def probe_headers(api_key: str | None) -> Mapping[str, str]:
    """The headers an endpoint test sends for this adapter.

    The admin test route uses this instead of assuming a bearer token, so a
    definition is tested with the headers its adapter sends at work.
    """
    headers = {"anthropic-version": API_VERSION}
    if api_key:
        headers["x-api-key"] = api_key
    return headers
