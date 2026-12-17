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
from dataclasses import dataclass, field
from typing import Any

import httpx

from ...contracts.exceptions import (
    ContextLengthExceededError,
    InvalidRequestError,
    ModelNotFoundError,
    ProviderAuthenticationError,
    ProviderExecutionError,
    ProviderProtocolError,
    ProviderTimeoutError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from ...monitoring.logging import get_logger
from ..client_support import (
    is_missing_model_error,
    model_id_from_payload,
    parse_retry_after,
)
from ..limits import (
    MAX_MODEL_ENTRIES,
    MAX_MODEL_ENTRY_BYTES,
    MAX_RESPONSE_BODY_BYTES,
    MAX_SSE_LINE_BYTES,
    MAX_STREAM_BYTES,
    check_model_entries,
    iter_sse_lines,
    read_response_body,
)

logger = get_logger(__name__)

#: The Messages API version this client sends. Anthropic refuses a request
#: without it, so it is not configurable per request.
API_VERSION = "2023-06-01"

#: The model list is paginated; 100 is the documented page size.
MODEL_PAGE_SIZE = 100
#: A bound that keeps a broken cursor from looping forever.
MODEL_PAGE_LIMIT = 20


def _brief(text: str, limit: int = 300) -> str:
    text = text.strip().replace("\n", " ")
    return text[:limit] + ("..." if len(text) > limit else "")


def _parse_sse_line(line: str) -> str | None:
    """The ``data:`` payload of one SSE line, or None for anything else."""
    line = line.strip()
    if not line or line.startswith(":"):
        return None
    if not line.startswith("data:"):
        return None
    return line[len("data:") :].strip()


@dataclass(frozen=True, slots=True)
class HTTPResult:
    status_code: int
    body: dict[str, Any] = field(default_factory=dict)
    text: str = ""
    headers: dict[str, str] = field(default_factory=dict)
    retry_after_seconds: float | None = None


class AnthropicHTTPClient:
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
        self._base_url = base_url.rstrip("/")
        self._messages_path = messages_path
        self._models_path = models_path
        self._health_path = health_path
        self._provider_id = provider_id
        self._name = provider_name
        self._health_timeout = httpx.Timeout(
            health_timeout, connect=min(connect_timeout, health_timeout)
        )
        self._discovery_timeout = httpx.Timeout(
            discovery_timeout, connect=min(connect_timeout, discovery_timeout)
        )
        headers = {
            "Accept": "application/json",
            "User-Agent": "python-inference/0.1",
            "anthropic-version": api_version,
        }
        self._api_key = api_key
        self._api_key_provider = api_key_provider
        self._client = httpx.AsyncClient(
            base_url=f"{self._base_url}/",
            headers=headers,
            timeout=httpx.Timeout(timeout, connect=connect_timeout),
            verify=verify_tls,
            transport=transport,
            follow_redirects=False,
        )

    @property
    def base_url(self) -> str:
        return self._base_url

    async def aclose(self) -> None:
        await self._client.aclose()

    def _auth_headers(self) -> dict[str, str]:
        """The current credential header, resolved for this request."""
        api_key = (
            self._api_key_provider()
            if self._api_key_provider is not None
            else self._api_key
        )
        return {"x-api-key": api_key} if api_key else {}

    # -- transport ---------------------------------------------------------
    async def _get(
        self,
        path: str,
        *,
        override: httpx.Timeout | None = None,
        params: Mapping[str, str | int] | None = None,
    ) -> HTTPResult:
        try:
            async with self._client.stream(
                "GET",
                path,
                params=params,
                headers=self._auth_headers(),
                timeout=override or self._discovery_timeout,
            ) as response:
                raw = await read_response_body(
                    response,
                    name=self._name,
                    provider_id=self._provider_id,
                    limit=MAX_RESPONSE_BODY_BYTES,
                )
                return self._result(response, raw)
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                f"{self._name} request to {path} timed out",
                provider_id=self._provider_id,
                details={"path": path},
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.warning(
                f"{self._name} request failed",
                extra={
                    "base_url": self._base_url,
                    "path": path,
                    "error": type(exc).__name__,
                    "error_message": str(exc),
                },
            )
            raise ProviderUnavailableError(
                f"{self._name} is unreachable",
                provider_id=self._provider_id,
                details={"path": path, "error": type(exc).__name__},
                cause=exc,
            ) from exc

    async def _post(self, path: str, payload: dict[str, Any]) -> HTTPResult:
        try:
            async with self._client.stream(
                "POST", path, json=payload, headers=self._auth_headers()
            ) as response:
                raw = await read_response_body(
                    response,
                    name=self._name,
                    provider_id=self._provider_id,
                    limit=MAX_RESPONSE_BODY_BYTES,
                )
                return self._result(response, raw)
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                f"{self._name} request to {path} timed out",
                provider_id=self._provider_id,
                details={"path": path},
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.warning(
                f"{self._name} request failed",
                extra={
                    "base_url": self._base_url,
                    "path": path,
                    "error": type(exc).__name__,
                    "error_message": str(exc),
                },
            )
            raise ProviderUnavailableError(
                f"{self._name} is unreachable",
                provider_id=self._provider_id,
                details={"path": path, "error": type(exc).__name__},
                cause=exc,
            ) from exc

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
        try:
            async with self._client.stream(
                "POST",
                self._messages_path,
                json=payload,
                headers=self._auth_headers(),
            ) as response:
                if response.status_code >= 400:
                    raw = await read_response_body(
                        response,
                        name=self._name,
                        provider_id=self._provider_id,
                        limit=MAX_RESPONSE_BODY_BYTES,
                    )
                    self._raise_for_result(
                        self._result(response, raw),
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
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                f"{self._name} stream timed out",
                provider_id=self._provider_id,
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.warning(
                f"{self._name} stream failed",
                extra={
                    "base_url": self._base_url,
                    "error": type(exc).__name__,
                    "error_message": str(exc),
                },
            )
            raise ProviderUnavailableError(
                f"{self._name} stream failed",
                provider_id=self._provider_id,
                details={"error": type(exc).__name__},
                cause=exc,
            ) from exc

    # -- error normalisation ----------------------------------------------
    def _result(self, response: httpx.Response, raw: bytes | None = None) -> HTTPResult:
        if raw is None:
            raw = response.content
        text = raw.decode("utf-8", errors="replace") if raw else ""
        body: dict[str, Any] = {}
        if text:
            try:
                parsed = json.loads(text)
                if isinstance(parsed, dict):
                    body = parsed
            except json.JSONDecodeError:
                body = {}
        headers = {key.lower(): value for key, value in response.headers.items()}
        return HTTPResult(
            status_code=response.status_code,
            body=body,
            text=text,
            headers=headers,
            retry_after_seconds=parse_retry_after(headers.get("retry-after")),
        )

    def _raise_for_result(
        self, result: HTTPResult, *, model_id: str | None = None
    ) -> None:
        status = result.status_code
        error = result.body.get("error") if isinstance(result.body, dict) else None
        if isinstance(error, dict):
            upstream_type = str(error.get("type") or "")
            message = str(error.get("message") or "") or _brief(result.text)
        elif isinstance(error, str):
            upstream_type = ""
            message = error
        else:
            upstream_type = ""
            message = _brief(result.text) or "no response body"

        details = {
            "upstream_status": status,
            "upstream_code": upstream_type or None,
        }
        if result.retry_after_seconds is not None:
            details["retry_after"] = result.retry_after_seconds
        logger.warning(
            f"{self._name} request rejected",
            extra={
                "upstream_status": status,
                "upstream_code": upstream_type or None,
                "upstream_message": message,
            },
        )

        if model_id and is_missing_model_error(status, upstream_type, message):
            raise ModelNotFoundError(
                f"{self._name} model '{model_id}' is not available: {message}",
                provider_id=self._provider_id,
                model_id=model_id,
                details=details,
                retryable=False,
            )
        if status in (401, 403):
            raise ProviderAuthenticationError(
                f"{self._name} rejected this service's credentials: {message}",
                provider_id=self._provider_id,
                details=details,
            )
        if status == 429:
            raise ResourceExhaustedError(
                f"{self._name} is saturated: {message}",
                provider_id=self._provider_id,
                details=details,
                retry_after_seconds=result.retry_after_seconds,
            )
        if status in (503, 529):
            raise ProviderUnavailableError(
                f"{self._name} is unavailable: {message}",
                provider_id=self._provider_id,
                details=details,
                retry_after_seconds=result.retry_after_seconds,
            )
        if status == 504:
            raise ProviderTimeoutError(
                f"{self._name} timed out: {message}",
                provider_id=self._provider_id,
                details=details,
                retry_after_seconds=result.retry_after_seconds,
            )
        # Anthropic reports an over-long prompt as a plain invalid request.
        if status == 400 and "prompt is too long" in message.lower():
            raise ContextLengthExceededError(
                f"{self._name} rejected the prompt as too long: {message}",
                provider_id=self._provider_id,
                details=details,
            )
        if 400 <= status < 500:
            raise InvalidRequestError(
                f"{self._name} rejected the request: {message}",
                provider_id=self._provider_id,
                details=details,
            )
        raise ProviderExecutionError(
            f"{self._name} failed: {message}",
            provider_id=self._provider_id,
            details=details,
            retryable=status >= 500,
            retry_after_seconds=result.retry_after_seconds,
        )


def probe_headers(api_key: str | None) -> Mapping[str, str]:
    """The headers an endpoint test sends for this adapter.

    The admin test route uses this instead of assuming a bearer token, so a
    definition is tested with the headers its adapter sends at work.
    """
    headers = {"anthropic-version": API_VERSION}
    if api_key:
        headers["x-api-key"] = api_key
    return headers
