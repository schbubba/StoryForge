"""Loopback-only HTTP bridge between the .NET host and the MCP SDK gateway.

The host owns TLS, public authentication, authorization, request limits and the
public ``/mcp`` route. This bridge accepts only loopback requests that carry a
shared bridge secret and a short-lived per-request ``/api`` delegation token.
The public MCP credential never reaches this process.
"""

from __future__ import annotations

import hmac
import ipaddress
import json
import logging
from collections.abc import Awaitable, Callable, Mapping
from dataclasses import replace
from typing import Any
from urllib.parse import urlsplit

import uvicorn
from mcp.server.streamable_http_manager import StreamableHTTPSessionManager
from mcp.server.transport_security import TransportSecuritySettings

from .configuration import (
    McpConfigurationError,
    McpSettings,
    load_bridge_secret,
    load_bridge_settings,
)
from .confirmations import ConfirmationManager
from .host import HostClient
from .server import configure_logging, create_server

BRIDGE_SECRET_HEADER = b"x-storyforge-bridge-secret"
DELEGATION_HEADER = b"x-storyforge-delegation"
MAX_BRIDGE_BODY_BYTES = 1024 * 1024
_MAX_TOKEN_LENGTH = 4096

logger = logging.getLogger(__name__)

Scope = dict[str, Any]
Receive = Callable[[], Awaitable[dict[str, Any]]]
Send = Callable[[dict[str, Any]], Awaitable[None]]


def _header_values(scope: Scope, name: bytes) -> list[bytes]:
    wanted = name.lower()
    return [value for key, value in scope.get("headers", []) if key.lower() == wanted]


def _first_header(scope: Scope, name: bytes) -> str | None:
    values = _header_values(scope, name)
    if not values:
        return None
    try:
        return values[0].decode("latin-1")
    except UnicodeDecodeError:  # pragma: no cover - latin-1 always decodes
        return None


def _is_loopback_host(value: str | None) -> bool:
    if not value:
        return False
    try:
        parsed = urlsplit(f"//{value}")
        host = parsed.hostname
        port = parsed.port
    except ValueError:
        return False
    if not host or parsed.username is not None or parsed.password is not None:
        return False
    if parsed.path or parsed.query or parsed.fragment:
        return False
    if port is not None and not (1 <= port <= 65535):
        return False
    if host.lower().rstrip(".") == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


def _valid_delegation(value: str | None) -> bool:
    return (
        isinstance(value, str)
        and 0 < len(value) <= _MAX_TOKEN_LENGTH
        and all(
            character.isascii()
            and character.isprintable()
            and not character.isspace()
            for character in value
        )
    )


async def _send_json(send: Send, status: int, payload: dict[str, Any]) -> None:
    body = json.dumps(payload, separators=(",", ":")).encode("utf-8")
    await send(
        {
            "type": "http.response.start",
            "status": status,
            "headers": [
                (b"content-type", b"application/json"),
                (b"content-length", str(len(body)).encode("ascii")),
                (b"cache-control", b"no-store"),
            ],
        }
    )
    await send({"type": "http.response.body", "body": body})


async def _read_body(receive: Receive, limit: int) -> bytes | None:
    chunks: list[bytes] = []
    total = 0
    while True:
        message = await receive()
        if message.get("type") != "http.request":
            return None
        chunk = message.get("body", b"")
        total += len(chunk)
        if total > limit:
            return None
        chunks.append(chunk)
        if not message.get("more_body", False):
            return b"".join(chunks)


def _replay_receive(body: bytes, original: Receive) -> Receive:
    sent = False

    async def receive() -> dict[str, Any]:
        nonlocal sent
        if not sent:
            sent = True
            return {"type": "http.request", "body": body, "more_body": False}
        # Keep the disconnect watcher blocked until the real client leaves.
        return await original()

    return receive


class McpBridgeApp:
    """ASGI application for the loopback-only MCP bridge."""

    def __init__(
        self,
        base_settings: McpSettings,
        secret: str,
        *,
        confirmations: ConfirmationManager | None = None,
        max_body_bytes: int = MAX_BRIDGE_BODY_BYTES,
    ) -> None:
        if not secret:
            raise ValueError("A bridge secret is required.")
        self.base_settings = base_settings
        self._secret = secret
        self._confirmations = confirmations or ConfirmationManager()
        self._max_body_bytes = max_body_bytes

    def _valid_secret(self, scope: Scope) -> bool:
        values = _header_values(scope, BRIDGE_SECRET_HEADER)
        if len(values) != 1:
            return False
        return hmac.compare_digest(values[0], self._secret.encode("utf-8"))

    async def __call__(self, scope: Scope, receive: Receive, send: Send) -> None:
        if scope.get("type") == "lifespan":
            await self._lifespan(receive, send)
            return
        if scope.get("type") != "http":
            return

        path = scope.get("path", "/")
        method = scope.get("method", "GET").upper()

        if not _is_loopback_host(_first_header(scope, b"host")):
            await _send_json(send, 403, {"error": "Forbidden."})
            return
        if _header_values(scope, b"origin"):
            await _send_json(send, 403, {"error": "Forbidden."})
            return
        if not self._valid_secret(scope):
            await _send_json(send, 401, {"error": "Unauthorized."})
            return

        if path == "/bridge/health":
            if method != "GET":
                await _send_json(send, 405, {"error": "Method not allowed."})
                return
            await _send_json(send, 200, {"status": "ok"})
            return

        if path != "/mcp":
            await _send_json(send, 404, {"error": "Not found."})
            return
        if method != "POST":
            await self._send_method_not_allowed(send)
            return

        delegation = _first_header(scope, DELEGATION_HEADER)
        if not _valid_delegation(delegation):
            await _send_json(send, 401, {"error": "Unauthorized."})
            return

        if not await self._content_length_ok(scope, send):
            return

        body = await _read_body(receive, self._max_body_bytes)
        if body is None:
            await _send_json(send, 413, {"error": "Request body is too large."})
            return

        settings = replace(self.base_settings, token=delegation)
        host = HostClient(settings)
        server = create_server(settings, host=host, confirmations=self._confirmations)
        manager = StreamableHTTPSessionManager(
            app=server,
            json_response=False,
            stateless=True,
            security_settings=TransportSecuritySettings(
                enable_dns_rebinding_protection=False
            ),
            max_request_body_size=self._max_body_bytes,
        )
        inner_scope = dict(scope)
        inner_scope["headers"] = [
            (key, value)
            for key, value in scope.get("headers", [])
            if key.lower()
            not in {
                BRIDGE_SECRET_HEADER,
                DELEGATION_HEADER,
                b"authorization",
                b"cookie",
                b"origin",
            }
        ]
        response_started = False

        async def tracked_send(message: dict[str, Any]) -> None:
            nonlocal response_started
            if message.get("type") == "http.response.start":
                response_started = True
            await send(message)

        try:
            async with manager.run():
                await manager.handle_request(
                    inner_scope, _replay_receive(body, receive), tracked_send
                )
        except Exception:
            logger.error("The MCP bridge request failed safely.")
            # The SDK owns the response once it starts; do not write a second
            # response when headers were already committed.
            if not response_started:
                await _send_json(send, 500, {"error": "The MCP bridge failed."})
        finally:
            await host.aclose()

    @staticmethod
    async def _send_method_not_allowed(send: Send) -> None:
        await send(
            {
                "type": "http.response.start",
                "status": 405,
                "headers": [
                    (b"allow", b"POST"),
                    (b"content-type", b"application/json"),
                    (b"cache-control", b"no-store"),
                ],
            }
        )
        await send(
            {
                "type": "http.response.body",
                "body": b'{"error":"Method not allowed."}',
            }
        )

    async def _content_length_ok(self, scope: Scope, send: Send) -> bool:
        content_length = _first_header(scope, b"content-length")
        if content_length is None:
            return True
        try:
            declared = int(content_length)
        except ValueError:
            await _send_json(send, 400, {"error": "Invalid Content-Length."})
            return False
        if declared < 0:
            await _send_json(send, 400, {"error": "Invalid Content-Length."})
            return False
        if declared > self._max_body_bytes:
            await _send_json(send, 413, {"error": "Request body is too large."})
            return False
        return True

    @staticmethod
    async def _lifespan(receive: Receive, send: Send) -> None:
        while True:
            message = await receive()
            if message.get("type") == "lifespan.startup":
                await send({"type": "lifespan.startup.complete"})
            elif message.get("type") == "lifespan.shutdown":
                await send({"type": "lifespan.shutdown.complete"})
                return


def run_bridge(
    host: str = "127.0.0.1",
    port: int = 0,
    *,
    environ: Mapping[str, str] | None = None,
) -> None:
    """Run the loopback-only bridge with uvicorn."""
    if host.lower().rstrip(".") != "localhost":
        try:
            loopback = ipaddress.ip_address(host.strip("[]")).is_loopback
        except ValueError:
            loopback = False
        if not loopback:
            raise McpConfigurationError("The MCP bridge must bind to a loopback address.")
    bind_host = "127.0.0.1" if host.lower() == "localhost" else host
    base_settings = load_bridge_settings(environ)
    secret = load_bridge_secret(environ)
    configure_logging(secret)
    app = McpBridgeApp(base_settings, secret)
    config = uvicorn.Config(
        app,
        host=bind_host,
        port=port,
        log_level="warning",
        access_log=False,
        lifespan="on",
        server_header=False,
        proxy_headers=False,
    )
    uvicorn.Server(config).run()


def create_bridge_app(
    base_settings: McpSettings,
    secret: str,
    *,
    confirmations: ConfirmationManager | None = None,
) -> McpBridgeApp:
    """Create a bridge ASGI app for callers that own the server lifecycle."""
    return McpBridgeApp(base_settings, secret, confirmations=confirmations)
