"""HTTP client for a hosted OpenAI-compatible chat-completions API.

The only module that knows the wire format. It speaks the documented OpenAI
chat contract: ``GET {base}/models``, ``POST {base}/chat/completions`` and
server-sent events when ``stream`` is true. There is no separate health
endpoint on a hosted API, so the model list is the health probe.

Errors keep their OpenAI shape: ``{"error": {"message", "type", "code"}}``. A
quota or rate refusal (429) is a resource error, a rejected key (401 or 403) is
an authentication error, and anything else is mapped to the matching contract
error, never to an empty success.
"""

from __future__ import annotations

import json
from collections.abc import AsyncIterator
from dataclasses import dataclass, field
from typing import Any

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

OPENAI_BASE_URL_ENV = "INFERENCE_OPENAI_BASE_URL"
OPENAI_API_KEY_ENV = "INFERENCE_OPENAI_API_KEY"

_SSE_DONE = "[DONE]"


def _brief(text: str, limit: int = 300) -> str:
    text = text.strip().replace("\n", " ")
    return text[:limit] + ("..." if len(text) > limit else "")


def _parse_sse_line(line: str) -> str | None:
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


class OpenAIHTTPClient:
    def __init__(
        self,
        *,
        base_url: str,
        api_key: str | None,
        chat_path: str,
        models_path: str,
        health_path: str,
        timeout: float = 300.0,
        connect_timeout: float = 5.0,
        discovery_timeout: float = 10.0,
        verify_tls: bool = True,
        transport: httpx.AsyncBaseTransport | None = None,
    ) -> None:
        self._base_url = base_url.rstrip("/")
        self._chat_path = chat_path
        self._models_path = models_path
        self._health_path = health_path
        self._discovery_timeout = httpx.Timeout(
            discovery_timeout, connect=min(connect_timeout, discovery_timeout)
        )
        headers = {
            "Accept": "application/json",
            "User-Agent": "python-inference/0.1",
        }
        if api_key:
            headers["Authorization"] = f"Bearer {api_key}"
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

    # -- transport ---------------------------------------------------------
    async def _get(self, path: str) -> HTTPResult:
        try:
            response = await self._client.get(path, timeout=self._discovery_timeout)
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                f"OpenAI request to {path} timed out",
                provider_id="openai",
                details={"path": path},
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.warning(
                "OpenAI request failed",
                extra={
                    "base_url": self._base_url,
                    "path": path,
                    "error": type(exc).__name__,
                    "error_message": str(exc),
                },
            )
            raise ProviderUnavailableError(
                "OpenAI is unreachable",
                provider_id="openai",
                details={"path": path, "error": type(exc).__name__},
                cause=exc,
            ) from exc
        return self._result(response)

    async def _post(self, path: str, payload: dict[str, Any]) -> HTTPResult:
        try:
            response = await self._client.post(path, json=payload)
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                f"OpenAI request to {path} timed out",
                provider_id="openai",
                details={"path": path},
                cause=exc,
            ) from exc
        except httpx.HTTPError as exc:
            logger.warning(
                "OpenAI request failed",
                extra={
                    "base_url": self._base_url,
                    "path": path,
                    "error": type(exc).__name__,
                    "error_message": str(exc),
                },
            )
            raise ProviderUnavailableError(
                "OpenAI is unreachable",
                provider_id="openai",
                details={"path": path, "error": type(exc).__name__},
                cause=exc,
            ) from exc
        return self._result(response)

    # -- endpoints ---------------------------------------------------------
    async def health(self) -> HTTPResult:
        """Probe the key and the address over the declared health route."""
        return await self._get(self._health_path)

    async def list_models(self) -> list[dict[str, Any]]:
        result = await self._get(self._models_path)
        if result.status_code >= 400:
            self._raise_for_result(result)
        data = result.body.get("data")
        if not isinstance(data, list):
            raise ProviderProtocolError(
                "OpenAI /models did not return a 'data' array",
                provider_id="openai",
                details={"status_code": result.status_code},
            )
        return [entry for entry in data if isinstance(entry, dict)]

    async def chat_completion(self, payload: dict[str, Any]) -> dict[str, Any]:
        result = await self._post(self._chat_path, payload)
        if result.status_code >= 400:
            self._raise_for_result(result)
        if not result.body:
            raise ProviderProtocolError(
                "OpenAI returned an empty chat completion body",
                provider_id="openai",
                details={"status_code": result.status_code},
            )
        return result.body

    async def stream_chat_completion(
        self, payload: dict[str, Any]
    ) -> AsyncIterator[dict[str, Any]]:
        try:
            async with self._client.stream(
                "POST", self._chat_path, json=payload
            ) as response:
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
                            "OpenAI emitted a malformed SSE frame",
                            provider_id="openai",
                            details={"frame": _brief(event, 200)},
                            cause=exc,
                        ) from exc
                    if isinstance(frame, dict):
                        yield frame
        except httpx.TimeoutException as exc:
            raise ProviderTimeoutError(
                "OpenAI stream timed out", provider_id="openai", cause=exc
            ) from exc
        except httpx.HTTPError as exc:
            logger.warning(
                "OpenAI stream failed",
                extra={
                    "base_url": self._base_url,
                    "error": type(exc).__name__,
                    "error_message": str(exc),
                },
            )
            raise ProviderUnavailableError(
                "OpenAI stream failed",
                provider_id="openai",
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
            "OpenAI request rejected",
            extra={
                "upstream_status": status,
                "upstream_code": upstream_code or None,
                "upstream_message": message,
            },
        )

        if status in (401, 403):
            raise ProviderAuthenticationError(
                f"OpenAI rejected this service's credentials: {message}",
                provider_id="openai",
                details=details,
            )
        if status == 429:
            raise ResourceExhaustedError(
                f"OpenAI is saturated: {message}",
                provider_id="openai",
                details=details,
            )
        if status == 503:
            raise ProviderUnavailableError(
                f"OpenAI is unavailable: {message}",
                provider_id="openai",
                details=details,
            )
        if status == 504:
            raise ProviderTimeoutError(
                f"OpenAI timed out: {message}",
                provider_id="openai",
                details=details,
            )
        if status == 400 and upstream_code == "context_length_exceeded":
            raise ContextLengthExceededError(
                f"OpenAI rejected the prompt as too long: {message}",
                provider_id="openai",
                details=details,
            )
        if 400 <= status < 500:
            raise InvalidRequestError(
                f"OpenAI rejected the request: {message}",
                provider_id="openai",
                details=details,
            )
        raise ProviderExecutionError(
            f"OpenAI failed: {message}",
            provider_id="openai",
            details=details,
        )
