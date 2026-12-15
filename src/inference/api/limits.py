"""Transport-level request size limit.

An oversized body is rejected before it can consume memory in JSON decoding or
reach a provider. ``Content-Length`` covers ordinary clients; for chunked uploads
that declare no length the received bytes are counted.

Raising from the receive callable does not work here: FastAPI catches any
exception raised while parsing the body and reports it as a 400. Instead, the
limit cuts the body off with ``http.disconnect``, swallows whatever response the
application produces, and sends the 413 envelope itself.

This has to be pure ASGI rather than an ``InferenceError``: it sits outside the
application's exception handlers, so it builds the error envelope directly.
"""

from __future__ import annotations

from collections.abc import Callable

from starlette.responses import JSONResponse
from starlette.types import ASGIApp, Message, Receive, Scope, Send

from ..contracts.responses import ErrorDetail, ErrorResponse

REQUEST_TOO_LARGE = "request_too_large"


def _declared_length(scope: Scope) -> int | None:
    for name, value in scope["headers"]:
        if name == b"content-length":
            try:
                return int(value)
            except ValueError:
                return None
    return None


class BodySizeLimitMiddleware:
    """Reject request bodies larger than ``max_bytes`` with 413."""

    def __init__(
        self,
        app: ASGIApp,
        *,
        max_bytes: int | Callable[[], int],
        overrides: dict[str, int | Callable[[], int]] | None = None,
    ) -> None:
        self.app = app
        self.max_bytes = max_bytes
        self.overrides = overrides or {}

    @property
    def limit(self) -> int:
        return self.max_bytes() if callable(self.max_bytes) else self.max_bytes

    def limit_for(self, scope: Scope) -> int:
        override = self.overrides.get(scope.get("path", ""))
        if override is None:
            return self.limit
        return override() if callable(override) else override

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        if scope["type"] != "http":
            await self.app(scope, receive, send)
            return

        max_bytes = self.limit_for(scope)
        declared = _declared_length(scope)
        if declared is not None and declared > max_bytes:
            await self._reject(scope, receive, send, max_bytes)
            return

        received = 0
        exceeded = False
        sent = False

        async def limited_receive() -> Message:
            nonlocal received, exceeded
            message = await receive()
            if message["type"] == "http.request":
                received += len(message.get("body", b""))
                if received > max_bytes:
                    exceeded = True
                    return {"type": "http.disconnect"}
            return message

        async def guarded_send(message: Message) -> None:
            nonlocal sent
            if exceeded:
                # Drop the application's own error response; ours replaces it.
                return
            if message["type"] == "http.response.start":
                sent = True
            await send(message)

        try:
            await self.app(scope, limited_receive, guarded_send)
        except BaseException:
            if not exceeded:
                raise
        if exceeded and not sent:
            await self._reject(scope, receive, send, max_bytes)

    async def _reject(
        self, scope: Scope, receive: Receive, send: Send, max_bytes: int
    ) -> None:
        payload = ErrorResponse(
            error=ErrorDetail(
                code=REQUEST_TOO_LARGE,
                message="The request body exceeds the configured maximum size",
                details={"max_bytes": max_bytes},
            )
        )
        response = JSONResponse(
            status_code=413,
            content=payload.model_dump(mode="json"),
            headers={"Connection": "close"},
        )
        await response(scope, receive, send)


__all__ = ["BodySizeLimitMiddleware", "REQUEST_TOO_LARGE"]
