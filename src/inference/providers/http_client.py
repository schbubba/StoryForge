"""Shared HTTP transport and upstream error mapping for provider clients.

Provider clients share client lifecycle, bounded response reads, request
timeouts, Retry-After parsing and status-to-contract-error mapping. Each
provider module keeps its authentication headers, paths, payload shapes, SSE
parsing and any wire-specific error hooks.
"""

from __future__ import annotations

import json
from collections.abc import AsyncIterator, Mapping
from contextlib import asynccontextmanager
from dataclasses import dataclass, field
from typing import Any

import httpx

from ..contracts.exceptions import (
    ContextLengthExceededError,
    InvalidRequestError,
    ModelNotFoundError,
    ProviderAuthenticationError,
    ProviderExecutionError,
    ProviderTimeoutError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from ..monitoring.logging import get_logger
from .client_support import is_missing_model_error, parse_retry_after
from .limits import MAX_RESPONSE_BODY_BYTES, read_response_body

logger = get_logger(__name__)


def brief(text: str, limit: int = 300) -> str:
    text = text.strip().replace("\n", " ")
    return text[:limit] + ("..." if len(text) > limit else "")


@dataclass(frozen=True, slots=True)
class HTTPResult:
    status_code: int
    body: dict[str, Any] = field(default_factory=dict)
    text: str = ""
    headers: dict[str, str] = field(default_factory=dict)
    retry_after_seconds: float | None = None


class ProviderHTTPClient:
    """Shared bounded HTTP transport for provider wire clients."""

    unavailable_statuses: tuple[int, ...] = (503,)

    def __init__(
        self,
        *,
        base_url: str,
        provider_id: str,
        provider_name: str,
        headers: Mapping[str, str],
        timeout: float = 300.0,
        connect_timeout: float = 5.0,
        health_timeout: float = 10.0,
        discovery_timeout: float = 10.0,
        verify_tls: bool = True,
        transport: httpx.AsyncBaseTransport | None = None,
    ) -> None:
        self._base_url = base_url.rstrip("/")
        self._provider_id = provider_id
        self._name = provider_name
        self._health_timeout = httpx.Timeout(
            health_timeout, connect=min(connect_timeout, health_timeout)
        )
        self._discovery_timeout = httpx.Timeout(
            discovery_timeout, connect=min(connect_timeout, discovery_timeout)
        )
        self._client = httpx.AsyncClient(
            base_url=f"{self._base_url}/",
            headers=dict(headers),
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
        raise NotImplementedError

    def _response_body_limit(self) -> int:
        return MAX_RESPONSE_BODY_BYTES

    def _upstream_code(self, error: dict[str, Any]) -> str:
        return str(error.get("code") or error.get("type") or "")

    def _is_context_length_error(
        self, status: int, upstream_code: str, message: str
    ) -> bool:
        return status == 400 and upstream_code == "context_length_exceeded"

    # -- transport ---------------------------------------------------------
    async def _request(
        self,
        method: str,
        path: str,
        *,
        payload: dict[str, Any] | None = None,
        params: Mapping[str, str | int] | None = None,
        request_timeout: httpx.Timeout | None = None,
    ) -> HTTPResult:
        request_kwargs: dict[str, Any] = {"headers": self._auth_headers()}
        if params is not None:
            request_kwargs["params"] = params
        if payload is not None:
            request_kwargs["json"] = payload
        if request_timeout is not None:
            request_kwargs["timeout"] = request_timeout
        try:
            async with self._client.stream(method, path, **request_kwargs) as response:
                return await self._read_result(response)
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                f"{self._name} request to {path} timed out",
                provider_id=self._provider_id,
                details={"path": path},
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.debug(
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

    async def _get(
        self,
        path: str,
        *,
        override: httpx.Timeout | None = None,
        params: Mapping[str, str | int] | None = None,
    ) -> HTTPResult:
        return await self._request(
            "GET",
            path,
            params=params,
            request_timeout=override or self._discovery_timeout,
        )

    async def _post(self, path: str, payload: dict[str, Any]) -> HTTPResult:
        return await self._request("POST", path, payload=payload)

    @asynccontextmanager
    async def _stream_request(
        self, path: str, payload: dict[str, Any]
    ) -> AsyncIterator[httpx.Response]:
        try:
            async with self._client.stream(
                "POST",
                path,
                json=payload,
                headers=self._auth_headers(),
            ) as response:
                yield response
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                f"{self._name} stream timed out",
                provider_id=self._provider_id,
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.debug(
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

    async def _read_result(self, response: httpx.Response) -> HTTPResult:
        raw = await read_response_body(
            response,
            name=self._name,
            provider_id=self._provider_id,
            limit=self._response_body_limit(),
        )
        return self._result(response, raw)

    # -- error normalisation ----------------------------------------------
    def _result(
        self, response: httpx.Response, raw: bytes | None = None
    ) -> HTTPResult:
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

    def _error_parts(self, result: HTTPResult) -> tuple[str, str]:
        error = result.body.get("error") if isinstance(result.body, dict) else None
        if isinstance(error, dict):
            upstream_code = self._upstream_code(error)
            message = str(error.get("message") or "") or brief(result.text)
        elif isinstance(error, str):
            upstream_code = ""
            message = error
        else:
            upstream_code = ""
            message = brief(result.text) or "no response body"
        return upstream_code, message

    def _raise_for_result(
        self, result: HTTPResult, *, model_id: str | None = None
    ) -> None:
        status = result.status_code
        upstream_code, message = self._error_parts(result)
        details = {
            "upstream_status": status,
            "upstream_code": upstream_code or None,
        }
        if result.retry_after_seconds is not None:
            details["retry_after"] = result.retry_after_seconds
        logger.debug(
            f"{self._name} request rejected",
            extra={
                "upstream_status": status,
                "upstream_code": upstream_code or None,
                "upstream_message": message,
            },
        )

        if model_id and is_missing_model_error(status, upstream_code, message):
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
        if status in self.unavailable_statuses:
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
        if self._is_context_length_error(status, upstream_code, message):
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

