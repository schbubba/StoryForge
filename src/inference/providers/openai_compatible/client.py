"""HTTP client for an OpenAI-compatible chat-completions API.

The only module that knows the wire format. It speaks the documented OpenAI
chat contract: a chat POST, a model list and server-sent events when ``stream``
is true. The definition names all three paths, so nothing here hard-codes a
route, and the same client serves a hosted API and a local engine.

Errors keep their OpenAI shape: ``{"error": {"message", "type", "code"}}``. A
quota or rate refusal (429) is a resource error, a rejected key (401 or 403) is
an authentication error, and anything else is mapped to the matching contract
error, never to an empty success.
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
    headers: dict[str, str] = field(default_factory=dict)
    retry_after_seconds: float | None = None


class OpenAIHTTPClient:
    def __init__(
        self,
        *,
        base_url: str,
        api_key: str | None,
        chat_path: str,
        api_key_provider: Callable[[], str | None] | None = None,
        models_path: str,
        health_path: str,
        timeout: float = 300.0,
        connect_timeout: float = 5.0,
        health_timeout: float = 10.0,
        discovery_timeout: float = 10.0,
        verify_tls: bool = True,
        provider_id: str = "openai",
        provider_name: str = "OpenAI",
        transport: httpx.AsyncBaseTransport | None = None,
        extra_headers: Mapping[str, str] | None = None,
    ) -> None:
        self._base_url = base_url.rstrip("/")
        self._chat_path = chat_path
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
        }
        self._api_key = api_key
        self._api_key_provider = api_key_provider
        # The endpoint test sends the headers its own adapter uses, so this
        # client can carry a credential header that is not a bearer token.
        if extra_headers:
            headers.update(extra_headers)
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
        return {"Authorization": f"Bearer {api_key}"} if api_key else {}

    # -- transport ---------------------------------------------------------
    async def _get(
        self, path: str, *, override: httpx.Timeout | None = None
    ) -> HTTPResult:
        try:
            async with self._client.stream(
                "GET",
                path,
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

        The probe uses its own short timeout, so a hung server cannot make the
        health route or provider metadata wait for the inference timeout.
        """
        return await self._get(self._health_path, override=self._health_timeout)

    async def list_models(self) -> list[dict[str, Any]]:
        result = await self._get(self._models_path)
        if result.status_code >= 400:
            self._raise_for_result(result)
        data = result.body.get("data")
        if not isinstance(data, list):
            raise ProviderProtocolError(
                f"{self._name} /models did not return a 'data' array",
                provider_id=self._provider_id,
                details={"status_code": result.status_code},
            )
        entries = [entry for entry in data if isinstance(entry, dict)]
        check_model_entries(
            entries,
            name=self._name,
            provider_id=self._provider_id,
            entry_limit=MAX_MODEL_ENTRIES,
            entry_bytes=MAX_MODEL_ENTRY_BYTES,
            total_entries=len(data),
        )
        return entries

    async def chat_completion(self, payload: dict[str, Any]) -> dict[str, Any]:
        result = await self._post(self._chat_path, payload)
        if result.status_code >= 400:
            self._raise_for_result(
                result, model_id=model_id_from_payload(payload)
            )
        if not result.body:
            raise ProviderProtocolError(
                f"{self._name} returned an empty chat completion body",
                provider_id=self._provider_id,
                details={"status_code": result.status_code},
            )
        return result.body

    async def stream_chat_completion(
        self, payload: dict[str, Any]
    ) -> AsyncIterator[dict[str, Any]]:
        try:
            async with self._client.stream(
                "POST",
                self._chat_path,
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
                    if event == _SSE_DONE:
                        return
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
                raise ProviderProtocolError(
                    f"{self._name} stream ended without {_SSE_DONE}",
                    provider_id=self._provider_id,
                    details={"expected": _SSE_DONE},
                )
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
        if result.retry_after_seconds is not None:
            details["retry_after"] = result.retry_after_seconds
        logger.warning(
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
        if status == 503:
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
        if status == 400 and upstream_code == "context_length_exceeded":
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
