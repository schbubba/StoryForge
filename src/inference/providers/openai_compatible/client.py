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

OPENAI_BASE_URL_ENV = "INFERENCE_OPENAI_BASE_URL"
OPENAI_API_KEY_ENV = "INFERENCE_OPENAI_API_KEY"

_SSE_DONE = "[DONE]"


def _parse_sse_line(line: str) -> str | None:
    line = line.strip()
    if not line or line.startswith(":"):
        return None
    if not line.startswith("data:"):
        return None
    return line[len("data:") :].strip()


class OpenAIHTTPClient(ProviderHTTPClient):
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
        self._chat_path = chat_path
        self._models_path = models_path
        self._health_path = health_path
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
        return {"Authorization": f"Bearer {api_key}"} if api_key else {}

    def _response_body_limit(self) -> int:
        return MAX_RESPONSE_BODY_BYTES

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
        async with self._stream_request(self._chat_path, payload) as response:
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
