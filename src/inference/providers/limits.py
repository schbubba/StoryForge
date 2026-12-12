"""Bounds for untrusted provider responses and event streams.

Provider output is input from a remote process. These limits stop one hostile
or broken response from exhausting the service's memory. The limits match the
client-side envelope where one exists; they are deliberately generous for a
normal model list or completion.
"""

from __future__ import annotations

import json
from collections.abc import AsyncIterator
from typing import Any

import httpx

from ..contracts.exceptions import ProviderProtocolError

MAX_RESPONSE_BODY_BYTES = 64 * 1024 * 1024
MAX_SSE_LINE_BYTES = 1024 * 1024
MAX_STREAM_BYTES = 64 * 1024 * 1024
MAX_MODEL_ENTRIES = 2_000
MAX_MODEL_ENTRY_BYTES = 64 * 1024


def _too_large(
    name: str,
    provider_id: str,
    what: str,
    limit: int,
    *,
    observed: int | None = None,
) -> ProviderProtocolError:
    details: dict[str, Any] = {"limit_bytes": limit}
    if observed is not None:
        details["observed_bytes"] = observed
    return ProviderProtocolError(
        f"{name} returned a {what} larger than the supported {limit} bytes",
        provider_id=provider_id,
        details=details,
    )


async def read_response_body(
    response: httpx.Response,
    *,
    name: str,
    provider_id: str,
    limit: int = MAX_RESPONSE_BODY_BYTES,
) -> bytes:
    """Read a response body under a byte limit, before it is fully buffered."""
    declared = response.headers.get("content-length")
    if declared is not None:
        try:
            length = int(declared)
        except ValueError:
            length = None
        if length is not None and length > limit:
            raise _too_large(name, provider_id, "response body", limit, observed=length)

    body = bytearray()
    async for chunk in response.aiter_bytes():
        if len(body) + len(chunk) > limit:
            raise _too_large(
                name,
                provider_id,
                "response body",
                limit,
                observed=len(body) + len(chunk),
            )
        body.extend(chunk)
    return bytes(body)


async def iter_sse_lines(
    response: httpx.Response,
    *,
    name: str,
    provider_id: str,
    line_limit: int = MAX_SSE_LINE_BYTES,
    total_limit: int = MAX_STREAM_BYTES,
) -> AsyncIterator[str]:
    """Yield SSE lines while bounding one line and the whole stream.

    ``httpx``'s ``aiter_lines`` buffers a line before it can be checked, so a
    single huge line could exhaust memory first. This reader counts bytes and
    checks each completed line before it is returned.
    """
    declared = response.headers.get("content-length")
    if declared is not None:
        try:
            length = int(declared)
        except ValueError:
            length = None
        if length is not None and length > total_limit:
            raise _too_large(
                name, provider_id, "event stream", total_limit, observed=length
            )

    buffer = bytearray()
    total = 0
    async for chunk in response.aiter_bytes():
        if total + len(chunk) > total_limit:
            raise _too_large(
                name,
                provider_id,
                "event stream",
                total_limit,
                observed=total + len(chunk),
            )
        total += len(chunk)
        buffer.extend(chunk)
        while True:
            newline = -1
            for marker in (b"\n", b"\r"):
                index = buffer.find(marker)
                if index >= 0 and (newline < 0 or index < newline):
                    newline = index
            if newline < 0:
                break
            raw = bytes(buffer[:newline])
            if buffer[newline : newline + 2] == b"\r\n":
                del buffer[: newline + 2]
            else:
                del buffer[: newline + 1]
            if len(raw) > line_limit:
                raise _too_large(
                    name, provider_id, "event-stream line", line_limit, observed=len(raw)
                )
            yield raw.rstrip(b"\r").decode("utf-8", errors="replace")
        if len(buffer) > line_limit:
            raise _too_large(
                name,
                provider_id,
                "event-stream line",
                line_limit,
                observed=len(buffer),
            )

    if buffer:
        if len(buffer) > line_limit:
            raise _too_large(
                name, provider_id, "event-stream line", line_limit, observed=len(buffer)
            )
        yield bytes(buffer).rstrip(b"\r").decode("utf-8", errors="replace")


def check_model_entries(
    entries: list[dict[str, Any]],
    *,
    name: str,
    provider_id: str,
    entry_limit: int = MAX_MODEL_ENTRIES,
    entry_bytes: int = MAX_MODEL_ENTRY_BYTES,
    total_entries: int | None = None,
) -> None:
    """Reject an oversized model list or one oversized model entry.

    ``total_entries`` counts the raw list, including entries that are not
    objects. Those are dropped, but a page full of them is still an oversized
    response and must not pass the count bound.
    """
    observed = max(len(entries), total_entries or 0)
    if observed > entry_limit:
        raise ProviderProtocolError(
            f"{name} returned more than {entry_limit} models",
            provider_id=provider_id,
            details={"limit": entry_limit, "observed": observed},
        )
    for entry in entries:
        try:
            size = len(
                json.dumps(entry, ensure_ascii=False, separators=(",", ":")).encode(
                    "utf-8"
                )
            )
        except (TypeError, ValueError) as exc:
            raise ProviderProtocolError(
                f"{name} returned a model entry that is not JSON",
                provider_id=provider_id,
                details={"entry_keys": sorted(entry)},
                cause=exc,
            ) from exc
        if size > entry_bytes:
            raise ProviderProtocolError(
                f"{name} returned a model entry larger than {entry_bytes} bytes",
                provider_id=provider_id,
                details={"limit_bytes": entry_bytes, "observed_bytes": size},
            )
