"""HTTP client for StoryForge host API calls made by the MCP gateway."""

from __future__ import annotations

import logging
import re
from typing import Any
from urllib.parse import quote

import httpx

from .configuration import McpSettings

logger = logging.getLogger(__name__)

#: Absolute paths are removed from errors and logs. The lookbehind leaves URLs
#: and API route fragments intact.
_PATH_PATTERN = re.compile(r'(?<![A-Za-z0-9:/])(?:[A-Za-z]:[\\/]|/)(?:[^\s"\'<>]*)')
_BEARER_PATTERN = re.compile(r"(?i)\bbearer\s+[A-Za-z0-9._~+/=-]+")
_TOKEN_PATTERN = re.compile(r"\bsf_[A-Za-z0-9._~+/=-]{6,}")


def redact(text: str, token: str | None = None) -> str:
    """Remove credentials and absolute paths from a message."""
    value = str(text)
    if token:
        value = value.replace(token, "<redacted>")
    value = re.sub(
        r"(?i)(authorization\s*[:=]\s*bearer\s+)\S+",
        r"\1<redacted>",
        value,
    )
    value = _BEARER_PATTERN.sub("Bearer <redacted>", value)
    value = _TOKEN_PATTERN.sub("<redacted>", value)
    return _PATH_PATTERN.sub("<path>", value)


def _sanitize_diagnostics(value: Any, token: str | None) -> list[dict[str, str]]:
    if not isinstance(value, list):
        return []
    result: list[dict[str, str]] = []
    for item in value:
        if not isinstance(item, dict):
            continue
        cleaned: dict[str, str] = {}
        for key in ("code", "message", "file", "package"):
            if isinstance(item.get(key), str):
                cleaned[key] = redact(item[key], token)
        if cleaned:
            result.append(cleaned)
    return result


class HostError(Exception):
    """A stable host or transport failure mapped for MCP clients."""

    def __init__(
        self,
        code: str,
        message: str,
        *,
        status: int | None = None,
        diagnostics: list[dict[str, str]] | None = None,
    ) -> None:
        self.code = code
        self.message = message
        self.status = status
        self.diagnostics = diagnostics or []
        super().__init__(f"{code}: {message}")


class HostClient:
    """Calls only the configured StoryForge host `/api` routes."""

    def __init__(
        self,
        settings: McpSettings,
        *,
        transport: httpx.AsyncBaseTransport | None = None,
    ) -> None:
        self.settings = settings
        headers = {
            "Accept": "application/json",
            "User-Agent": "storyforge-mcp",
        }
        if settings.token:
            headers["Authorization"] = f"Bearer {settings.token}"
        verify: bool | str = str(settings.ca_bundle) if settings.ca_bundle is not None else True
        self._client = httpx.AsyncClient(
            headers=headers,
            verify=verify,
            timeout=settings.request_timeout_seconds,
            follow_redirects=False,
            trust_env=False,
            transport=transport,
        )

    async def aclose(self) -> None:
        await self._client.aclose()

    def _url(self, path: str) -> str:
        if not path.startswith("/api/"):
            raise HostError("invalid_route", "The gateway requested a non-API host route.")
        return f"{self.settings.host_url}{path}"

    def _error_from_response(self, response: httpx.Response, body: Any) -> HostError:
        status = response.status_code
        message = ""
        diagnostics: list[dict[str, str]] = []
        if isinstance(body, dict):
            for key in ("error", "message", "detail", "title"):
                value = body.get(key)
                if isinstance(value, str) and value.strip():
                    message = redact(value.strip(), self.settings.token)
                    break
            diagnostics = _sanitize_diagnostics(body.get("diagnostics"), self.settings.token)

        if status == 401:
            return HostError(
                "authentication_required",
                "Authentication is missing or invalid for the StoryForge host.",
                status=status,
            )
        if status == 403:
            return HostError(
                "forbidden",
                "The StoryForge credential does not have permission for this operation.",
                status=status,
            )
        if status == 404:
            return HostError(
                "not_found",
                message or "The requested resource was not found.",
                status=status,
                diagnostics=diagnostics,
            )
        if status == 409:
            return HostError(
                "conflict",
                message or "The host refused the request because of a state conflict.",
                status=status,
                diagnostics=diagnostics,
            )
        if status in (400, 422):
            return HostError(
                "validation_error",
                message or "The host rejected the request as invalid.",
                status=status,
                diagnostics=diagnostics,
            )
        if status >= 500:
            return HostError(
                "host_unavailable",
                "The StoryForge host is unavailable.",
                status=status,
            )
        return HostError(
            "host_error",
            message or f"The StoryForge host answered with status {status}.",
            status=status,
            diagnostics=diagnostics,
        )

    @staticmethod
    def _parse_body(response: httpx.Response) -> Any:
        if not response.content:
            return None
        try:
            return response.json()
        except ValueError:
            return None

    async def _send(
        self,
        method: str,
        path: str,
        *,
        params: dict[str, Any] | None = None,
        payload: dict[str, Any] | None = None,
        idempotency_key: str | None = None,
        request_timeout: float | None = None,
    ) -> Any:
        url = self._url(path)
        headers: dict[str, str] = {}
        if idempotency_key is not None:
            headers["Idempotency-Key"] = idempotency_key
        kwargs: dict[str, Any] = {
            "params": params,
            "headers": headers or None,
            "timeout": request_timeout or self.settings.request_timeout_seconds,
        }
        if payload is not None:
            kwargs["json"] = payload
        try:
            response = await self._client.request(method, url, **kwargs)
        except httpx.TimeoutException:
            raise HostError(
                "host_timeout", "The StoryForge host did not respond in time."
            ) from None
        except httpx.HTTPError as exc:
            logger.debug("Host transport error: %s", redact(str(exc), self.settings.token))
            raise HostError(
                "host_unavailable", "The StoryForge host could not be reached."
            ) from None

        body = self._parse_body(response)
        if response.status_code >= 400:
            raise self._error_from_response(response, body)
        if response.status_code >= 300:
            raise HostError(
                "host_redirect",
                "The StoryForge host returned an unexpected redirect.",
                status=response.status_code,
            )
        if body is None and response.content:
            raise HostError(
                "host_invalid_response",
                "The StoryForge host returned an invalid JSON response.",
            )
        return body

    async def get_json(
        self,
        path: str,
        *,
        params: dict[str, Any] | None = None,
        request_timeout: float | None = None,
    ) -> Any:
        return await self._send("GET", path, params=params, request_timeout=request_timeout)

    async def post_json(
        self,
        path: str,
        payload: dict[str, Any] | None = None,
        *,
        idempotency_key: str | None = None,
        request_timeout: float | None = None,
    ) -> Any:
        return await self._send(
            "POST",
            path,
            payload=payload,
            idempotency_key=idempotency_key,
            request_timeout=request_timeout,
        )

    async def patch_json(
        self,
        path: str,
        payload: dict[str, Any] | None = None,
        *,
        idempotency_key: str | None = None,
        request_timeout: float | None = None,
    ) -> Any:
        return await self._send(
            "PATCH",
            path,
            payload=payload,
            idempotency_key=idempotency_key,
            request_timeout=request_timeout,
        )

    async def get_artifact_content(
        self,
        project_id: str,
        artifact_id: str,
        version: int,
        *,
        max_bytes: int,
    ) -> tuple[bytes, str]:
        url = self._url(f"/api/artifacts/{_quote(artifact_id)}/versions/{version}/content")
        try:
            async with self._client.stream(
                "GET",
                url,
                params={"projectId": project_id},
                timeout=self.settings.artifact_timeout_seconds,
            ) as response:
                if response.status_code >= 400:
                    await response.aread()
                    body = self._parse_body(response)
                    raise self._error_from_response(response, body)
                if response.status_code >= 300:
                    raise HostError(
                        "host_redirect",
                        "The StoryForge host returned an unexpected redirect.",
                        status=response.status_code,
                    )
                content_type = response.headers.get("content-type", "application/octet-stream")
                media_type = (
                    content_type.split(";", 1)[0].strip().lower() or "application/octet-stream"
                )
                length = response.headers.get("content-length", "")
                if length.isdigit() and int(length) > max_bytes:
                    raise HostError(
                        "artifact_too_large",
                        "The artifact is larger than the configured content limit.",
                    )
                chunks: list[bytes] = []
                total = 0
                async for chunk in response.aiter_bytes():
                    total += len(chunk)
                    if total > max_bytes:
                        raise HostError(
                            "artifact_too_large",
                            "The artifact is larger than the configured content limit.",
                        )
                    chunks.append(chunk)
                return b"".join(chunks), media_type
        except HostError:
            raise
        except httpx.TimeoutException:
            raise HostError(
                "host_timeout", "The StoryForge host did not respond in time."
            ) from None
        except httpx.HTTPError as exc:
            logger.debug(
                "Host artifact transport error: %s",
                redact(str(exc), self.settings.token),
            )
            raise HostError(
                "host_unavailable", "The StoryForge host could not be reached."
            ) from None


def _quote(value: str) -> str:
    return quote(value, safe="")
