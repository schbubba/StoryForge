"""HTTP client for Colibri's ``coli serve`` API.

The only module that knows Colibri's wire protocol. Colibri is an external
process; nothing here starts it or reimplements its inference.

Observed API (colibri ``coli serve``):
  * ``GET /health``                       -> liveness / restarting (503)
  * ``GET /v1/models``                    -> OpenAI-style ``{"data": [...]}`` with
                                             ``context_length`` / ``max_model_len``
  * ``POST /v1/chat/completions``          -> OpenAI chat shape, SSE when ``stream``
  * ``Authorization: Bearer <key>`` or ``x-api-key``
  * Errors are OpenAI-shaped: ``{"error": {"message", "type", "code"}}``; 429 when
    the admission queue is saturated, 503 ``restarting`` while the engine reloads.
"""

from __future__ import annotations

import json
from collections.abc import AsyncIterator
from dataclasses import dataclass, field
from typing import Any
from urllib.parse import quote

import httpx

from ...contracts.exceptions import (
    ContextLengthExceededError,
    InvalidRequestError,
    ProviderAuthenticationError,
    ProviderExecutionError,
    ProviderProtocolError,
    ProviderTimeoutError,
    ProviderUnavailableError,
    ResourceExhaustedError,
)
from ...monitoring.logging import get_logger

logger = get_logger(__name__)

COLIBRI_BASE_URL_ENV = "INFERENCE_COLIBRI_BASE_URL"


@dataclass(frozen=True, slots=True)
class HTTPResult:
    status_code: int
    body: dict[str, Any] = field(default_factory=dict)
    text: str = ""


def _normalise_base_url(base_url: str | None) -> str | None:
    """Strip a trailing slash only. The definition owns every path.

    A ``/v1`` suffix is refused at registration instead of being removed here,
    because removing it would change the address the definition declares.
    """
    if not base_url:
        return None
    return base_url.strip().rstrip("/") or None


def _brief(text: str, limit: int = 300) -> str:
    text = text.strip().replace("\n", " ")
    return text[:limit] + ("..." if len(text) > limit else "")


class ColibriHTTPClient:
    def __init__(
        self,
        *,
        base_url: str | None,
        chat_path: str,
        models_path: str,
        health_path: str,
        api_key: str | None = None,
        timeout: float = 300.0,
        connect_timeout: float = 5.0,
        health_timeout: float = 2.0,
        discovery_timeout: float = 5.0,
        verify_tls: bool = True,
        transport: httpx.AsyncBaseTransport | None = None,
    ) -> None:
        self._base_url = _normalise_base_url(base_url)
        self._chat_path = chat_path
        self._models_path = models_path
        self._health_path = health_path
        self._api_key = api_key
        self._health_timeout = httpx.Timeout(
            health_timeout, connect=min(connect_timeout, health_timeout)
        )
        self._discovery_timeout = httpx.Timeout(
            discovery_timeout, connect=min(connect_timeout, discovery_timeout)
        )
        self._client: httpx.AsyncClient | None = None
        if self._base_url is None:
            return
        headers = {"Accept": "application/json", "User-Agent": "python-inference/0.1"}
        if api_key:
            headers["Authorization"] = f"Bearer {api_key}"
        self._client = httpx.AsyncClient(
            base_url=self._base_url,
            headers=headers,
            timeout=httpx.Timeout(timeout, connect=connect_timeout),
            verify=verify_tls,
            transport=transport,
            follow_redirects=False,
        )

    @property
    def configured(self) -> bool:
        return self._client is not None

    @property
    def base_url(self) -> str | None:
        return self._base_url

    async def aclose(self) -> None:
        if self._client is not None:
            await self._client.aclose()
            self._client = None

    def _require_client(self) -> httpx.AsyncClient:
        if self._client is None:
            raise ProviderUnavailableError(
                "Colibri endpoint is not configured",
                provider_id="colibri",
                details={"environment_variable": COLIBRI_BASE_URL_ENV},
            )
        return self._client

    # -- transport ---------------------------------------------------------
    async def _get(
        self, path: str, *, timeout_override: httpx.Timeout | None = None
    ) -> HTTPResult:
        client = self._require_client()
        try:
            response = await client.get(path, timeout=timeout_override)
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                f"Colibri request to {path} timed out",
                provider_id="colibri",
                details={"path": path},
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.warning(
                "Colibri request failed",
                extra={
                    "path": path,
                    "base_url": self._base_url,
                    "error": type(exc).__name__,
                    "error_message": str(exc),
                },
            )
            raise ProviderUnavailableError(
                "Colibri is unreachable",
                provider_id="colibri",
                details={"path": path, "error": type(exc).__name__},
                cause=exc,
            ) from exc
        return self._result(response)

    async def _post(self, path: str, payload: dict[str, Any]) -> HTTPResult:
        client = self._require_client()
        try:
            response = await client.post(path, json=payload)
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                f"Colibri request to {path} timed out",
                provider_id="colibri",
                details={"path": path},
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.warning(
                "Colibri request failed",
                extra={
                    "path": path,
                    "base_url": self._base_url,
                    "error": type(exc).__name__,
                    "error_message": str(exc),
                },
            )
            raise ProviderUnavailableError(
                "Colibri is unreachable",
                provider_id="colibri",
                details={"path": path, "error": type(exc).__name__},
                cause=exc,
            ) from exc
        return self._result(response)

    # -- endpoints ---------------------------------------------------------
    async def health(self) -> HTTPResult:
        """Never raises for 503: a restarting engine is a reportable state.

        This uses its own short timeout instead of the inference timeout, so a
        hung engine cannot make the declared health route or provider metadata
        wait for minutes.
        """
        return await self._get(self._health_path, timeout_override=self._health_timeout)

    async def list_models(self) -> list[dict[str, Any]]:
        result = await self._get(
            self._models_path, timeout_override=self._discovery_timeout
        )
        if result.status_code >= 400:
            self._raise_for_result(result)
        data = result.body.get("data")
        if not isinstance(data, list):
            raise ProviderProtocolError(
                "Colibri returned no 'data' array on its model list",
                provider_id="colibri",
                details={"status_code": result.status_code, "keys": sorted(result.body)},
            )
        return [item for item in data if isinstance(item, dict)]

    async def get_model(self, model_id: str) -> dict[str, Any]:
        result = await self._get(
            f"{self._models_path}/{quote(model_id, safe='')}",
            timeout_override=self._discovery_timeout,
        )
        if result.status_code >= 400:
            self._raise_for_result(result)
        body = result.body
        if isinstance(body.get("data"), dict):
            return body["data"]
        return body

    async def chat_completion(self, payload: dict[str, Any]) -> dict[str, Any]:
        result = await self._post(self._chat_path, payload)
        if result.status_code >= 400:
            self._raise_for_result(result)
        if not isinstance(result.body, dict) or not result.body:
            raise ProviderProtocolError(
                "Colibri returned an empty chat completion body",
                provider_id="colibri",
                details={"status_code": result.status_code},
            )
        return result.body

    async def stream_chat_completion(
        self, payload: dict[str, Any]
    ) -> AsyncIterator[dict[str, Any]]:
        client = self._require_client()
        try:
            async with client.stream("POST", self._chat_path, json=payload) as response:
                if response.status_code >= 400:
                    raw = await response.aread()
                    self._raise_for_result(self._result(response, raw))
                async for line in response.aiter_lines():
                    event = _parse_sse_line(line)
                    if event is None:
                        continue
                    if event == _SSE_DONE:
                        return
                    try:
                        frame = json.loads(event)
                    except json.JSONDecodeError as exc:
                        raise ProviderProtocolError(
                            "Colibri emitted a malformed SSE frame",
                            provider_id="colibri",
                            details={"frame": _brief(event, 200)},
                            cause=exc,
                        ) from exc
                    if isinstance(frame, dict):
                        yield frame
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                "Colibri stream timed out",
                provider_id="colibri",
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.warning(
                "Colibri stream failed",
                extra={
                    "base_url": self._base_url,
                    "error": type(exc).__name__,
                    "error_message": str(exc),
                },
            )
            raise ProviderUnavailableError(
                "Colibri stream failed",
                provider_id="colibri",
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
        return HTTPResult(status_code=response.status_code, body=body, text=text)

    def _raise_for_result(self, result: HTTPResult) -> None:
        status = result.status_code
        error = result.body.get("error") if isinstance(result.body, dict) else None
        if isinstance(error, dict):
            upstream_code = str(error.get("code") or error.get("type") or "")
            message = str(error.get("message") or "") or _brief(result.text)
        elif isinstance(error, str):
            upstream_code = ""
            message = error
        else:
            upstream_code = ""
            message = _brief(result.text) or "no response body"

        details = {
            "upstream_status": status,
            "upstream_code": upstream_code or None,
        }
        logger.warning(
            "Colibri request rejected",
            extra={
                "upstream_status": status,
                "upstream_code": upstream_code or None,
                "upstream_message": message,
            },
        )

        if status in (401, 403):
            raise ProviderAuthenticationError(
                f"Colibri rejected this service's credentials: {message}",
                provider_id="colibri",
                details=details,
            )
        if status == 429:
            raise ResourceExhaustedError(
                f"Colibri is saturated: {message}",
                provider_id="colibri",
                details=details,
            )
        if status == 503:
            raise ProviderUnavailableError(
                f"Colibri is unavailable: {message}",
                provider_id="colibri",
                details=details,
            )
        if status == 504:
            raise ProviderTimeoutError(
                f"Colibri timed out: {message}",
                provider_id="colibri",
                details=details,
            )
        if status == 400 and upstream_code == "context_length_exceeded":
            raise ContextLengthExceededError(
                f"Colibri rejected the prompt as too long: {message}",
                provider_id="colibri",
                details=details,
            )
        if 400 <= status < 500:
            raise InvalidRequestError(
                f"Colibri rejected the request: {message}",
                provider_id="colibri",
                details=details,
            )
        raise ProviderExecutionError(
            f"Colibri failed with HTTP {status}: {message}",
            provider_id="colibri",
            details=details,
            retryable=status >= 500,
        )


_SSE_DONE = object()


def _parse_sse_line(line: str) -> str | object | None:
    """Return the data payload of an SSE line, ``_SSE_DONE``, or ``None``."""
    if not line:
        return None
    stripped = line.strip()
    if not stripped or stripped.startswith(":") or stripped.startswith("event:"):
        return None
    if not stripped.startswith("data:"):
        return None
    data = stripped[len("data:") :].strip()
    if not data:
        return None
    if data == "[DONE]":
        return _SSE_DONE
    return data


__all__ = ["COLIBRI_BASE_URL_ENV", "ColibriHTTPClient", "HTTPResult"]
