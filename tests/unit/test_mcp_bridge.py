"""Unit checks for the loopback MCP bridge configuration and HTTP validation."""

from __future__ import annotations

import asyncio
import json
from dataclasses import replace
from typing import Any

import pytest

from inference.mcp.__main__ import main
from inference.mcp.bridge import MAX_BRIDGE_BODY_BYTES, McpBridgeApp
from inference.mcp.configuration import (
    McpConfigurationError,
    load_bridge_secret,
    load_bridge_settings,
)
from tests.integration.mcp_fake_host import FakeHost

SECRET = "bridge-secret-value"


def base_settings_for(host_url: str):
    return replace(load_bridge_settings({"STORYFORGE_MCP_HOST_URL": host_url}), token=None)


async def asgi_request(
    app: McpBridgeApp,
    method: str,
    path: str,
    *,
    headers: dict[str, str] | None = None,
    body: bytes = b"",
    content_length: str | None = None,
) -> tuple[int, dict[str, str], bytes]:
    merged = {key.lower(): value for key, value in (headers or {}).items()}
    merged.setdefault("host", "127.0.0.1:5000")
    if content_length is not None:
        merged["content-length"] = content_length
    scope: dict[str, Any] = {
        "type": "http",
        "method": method,
        "path": path,
        "raw_path": path.encode("ascii"),
        "scheme": "http",
        "http_version": "1.1",
        "query_string": b"",
        "root_path": "",
        "headers": [
            (key.encode("latin-1"), value.encode("latin-1"))
            for key, value in merged.items()
        ],
        "client": ("127.0.0.1", 12345),
        "server": ("127.0.0.1", 5000),
    }
    messages: list[dict[str, Any]] = []
    delivered = False
    disconnected = asyncio.Event()

    async def receive() -> dict[str, Any]:
        nonlocal delivered
        if not delivered:
            delivered = True
            return {"type": "http.request", "body": body, "more_body": False}
        await disconnected.wait()
        return {"type": "http.disconnect"}

    async def send(message: dict[str, Any]) -> None:
        messages.append(message)

    await app(scope, receive, send)
    start = next(message for message in messages if message["type"] == "http.response.start")
    response_headers = {
        key.decode("latin-1").lower(): value.decode("latin-1")
        for key, value in start.get("headers", [])
    }
    response_body = b"".join(
        message.get("body", b"")
        for message in messages
        if message["type"] == "http.response.body"
    )
    return int(start["status"]), response_headers, response_body


def auth_headers() -> dict[str, str]:
    return {
        "x-storyforge-bridge-secret": SECRET,
        "x-storyforge-delegation": "sf_del_unit_token",
    }


def modern_body(method: str, params: dict[str, Any]) -> bytes:
    return json.dumps(
        {
            "jsonrpc": "2.0",
            "id": 1,
            "method": method,
            "params": {
                **params,
                "_meta": {
                    "io.modelcontextprotocol/protocolVersion": "2026-07-28",
                    "io.modelcontextprotocol/clientCapabilities": {},
                },
            },
        }
    ).encode("utf-8")


def modern_headers(method: str, *, accept: str = "application/json, text/event-stream"):
    return {
        **auth_headers(),
        "mcp-protocol-version": "2026-07-28",
        "mcp-method": method,
        "accept": accept,
        "content-type": "application/json",
    }


def test_bridge_settings_allow_no_fixed_token_and_require_loopback_or_https():
    settings = load_bridge_settings(
        {
            "STORYFORGE_MCP_HOST_URL": "https://192.168.1.20:5180",
            "STORYFORGE_MCP_TOKEN": "ignored-fixed-token",
        }
    )
    assert settings.token is None
    assert settings.host_url == "https://192.168.1.20:5180"

    with pytest.raises(McpConfigurationError, match="must use https"):
        load_bridge_settings({"STORYFORGE_MCP_HOST_URL": "http://192.168.1.20:5180"})


@pytest.mark.parametrize("value", [None, "", "   ", "has space", "line\nbreak"])
def test_bridge_secret_is_required_and_not_echoed(value):
    environment = {} if value is None else {"STORYFORGE_MCP_BRIDGE_SECRET": value}
    with pytest.raises(McpConfigurationError) as caught:
        load_bridge_secret(environment)
    if value and value.strip():
        assert value.strip() not in str(caught.value)


def test_bridge_secret_valid_value():
    assert load_bridge_secret({"STORYFORGE_MCP_BRIDGE_SECRET": "  abc123  "}) == "abc123"


def test_bridge_cli_rejects_non_loopback_host_and_unknown_args():
    assert main(["--bridge", "--host", "0.0.0.0"]) == 2
    assert main(["--bridge", "--nope"]) == 2
    assert main(["--unknown"]) == 2


def test_bridge_body_cap_constant_is_one_mebibyte():
    assert MAX_BRIDGE_BODY_BYTES == 1024 * 1024


@pytest.mark.asyncio
async def test_bridge_health_and_request_validation():
    with FakeHost() as host:
        app = McpBridgeApp(base_settings_for(host.url), SECRET)
        status, _, body = await asgi_request(app, "GET", "/bridge/health")
        assert status == 401
        assert SECRET.encode() not in body

        status, _, body = await asgi_request(
            app,
            "GET",
            "/bridge/health",
            headers={"x-storyforge-bridge-secret": "wrong"},
        )
        assert status == 401

        status, headers, body = await asgi_request(
            app,
            "GET",
            "/bridge/health",
            headers={"x-storyforge-bridge-secret": SECRET},
        )
        assert status == 200
        assert headers["content-type"] == "application/json"
        assert json.loads(body) == {"status": "ok"}
        assert SECRET.encode() not in body

        status, _, _ = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers={**auth_headers(), "host": "attacker.example"},
            body=b"{}",
        )
        assert status == 403

        status, _, _ = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers={**auth_headers(), "origin": "https://attacker.example"},
            body=b"{}",
        )
        assert status == 403

        status, _, _ = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers={"x-storyforge-delegation": "sf_del_unit_token"},
            body=b"{}",
        )
        assert status == 401

        status, _, _ = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers={"x-storyforge-bridge-secret": SECRET},
            body=b"{}",
        )
        assert status == 401

        status, _, _ = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers={**auth_headers(), "x-storyforge-delegation": "bad token"},
            body=b"{}",
        )
        assert status == 401

        status, headers, _ = await asgi_request(
            app,
            "GET",
            "/mcp",
            headers=auth_headers(),
        )
        assert status == 405
        assert headers.get("allow") == "POST"


@pytest.mark.asyncio
async def test_bridge_rejects_oversized_bodies_by_header_and_stream():
    with FakeHost() as host:
        app = McpBridgeApp(base_settings_for(host.url), SECRET, max_body_bytes=32)
        status, _, _ = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers={**auth_headers(), "content-length": "64"},
            body=b"x" * 64,
        )
        assert status == 413

        status, _, _ = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers=auth_headers(),
            body=b"x" * 64,
        )
        assert status == 413


@pytest.mark.asyncio
async def test_bridge_negotiates_mcp_json_response_without_session_header():
    with FakeHost() as host:
        app = McpBridgeApp(base_settings_for(host.url), SECRET)
        body = modern_body("tools/list", {})
        status, headers, response = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers=modern_headers("tools/list"),
            body=body,
        )
        assert status == 200
        assert headers["content-type"].startswith("application/json")
        assert "mcp-session-id" not in headers
        payload = json.loads(response)
        assert payload["jsonrpc"] == "2.0"
        assert any(tool["name"] == "list_workflows" for tool in payload["result"]["tools"])

        status, _, _ = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers=modern_headers("tools/list", accept="application/json"),
            body=body,
        )
        assert status == 406


@pytest.mark.asyncio
async def test_bridge_serves_sse_after_deferral_window(monkeypatch):
    import mcp.server._streamable_http_modern as modern

    monkeypatch.setattr(modern, "_SSE_PING_INTERVAL", 0.05)
    with FakeHost() as host:
        host.state.delay_seconds = 0.2
        app = McpBridgeApp(base_settings_for(host.url), SECRET)
        body = modern_body("tools/call", {"name": "list_workflows", "arguments": {}})
        status, headers, response = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers={
                **modern_headers("tools/call"),
                "mcp-name": "list_workflows",
            },
            body=body,
        )
        assert status == 200
        assert headers["content-type"].startswith("text/event-stream")
        assert b"data:" in response
        assert b"workflow-alpha" in response
        assert "mcp-session-id" not in headers


@pytest.mark.asyncio
async def test_bridge_does_not_forward_secret_headers_to_host():
    with FakeHost() as host:
        host.state.require_token = True
        host.state.valid_tokens.add("sf_del_unit_token")
        app = McpBridgeApp(base_settings_for(host.url), SECRET)
        body = modern_body("tools/call", {"name": "list_workflows", "arguments": {}})
        status, _, response = await asgi_request(
            app,
            "POST",
            "/mcp",
            headers={
                **modern_headers("tools/call"),
                "mcp-name": "list_workflows",
            },
            body=body,
        )
        assert status == 200
        assert b"workflow-alpha" in response
        requests = host.state.snapshot_requests()
        assert requests
        headers = requests[-1]["headers"]
        assert headers["authorization"] == "Bearer sf_del_unit_token"
        assert not any("bridge-secret" in name for name in headers)
        assert not any(SECRET in value for value in headers.values())
