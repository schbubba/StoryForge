"""End-to-end checks for the loopback Python MCP bridge."""

from __future__ import annotations

import asyncio
import json
import os
import socket
import subprocess
import sys
from pathlib import Path

import httpx2
import pytest
from mcp import Client
from mcp.client.streamable_http import streamable_http_client
from mcp_types import ElicitResult, TextContent

from tests.integration.mcp_fake_host import FakeHost, FakeHostState

ROOT = Path(__file__).resolve().parents[2]
BRIDGE_SECRET = "bridge-secret-integration-value"
DELEGATION_TOKEN = "sf_del_integration_token"


def free_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def bridge_env(host_url: str, secret: str, **values: str) -> dict[str, str]:
    environment = {
        key: value
        for key, value in os.environ.items()
        if not key.upper().startswith("STORYFORGE_MCP_")
    }
    source = str(ROOT / "src")
    existing = environment.get("PYTHONPATH", "")
    environment["PYTHONPATH"] = source + (os.pathsep + existing if existing else "")
    environment["STORYFORGE_MCP_HOST_URL"] = host_url
    environment["STORYFORGE_MCP_BRIDGE_SECRET"] = secret
    environment["STORYFORGE_MCP_MAX_ARTIFACT_BYTES"] = "128"
    environment.update(values)
    return environment


class BridgeProcess:
    def __init__(self, host_url: str, secret: str, **values: str) -> None:
        self.host_url = host_url
        self.secret = secret
        self.port = free_port()
        self.url = f"http://127.0.0.1:{self.port}"
        self.environment = bridge_env(host_url, secret, **values)
        self.process: subprocess.Popen[bytes] | None = None
        self.output: tuple[bytes, bytes] = (b"", b"")

    def start(self) -> BridgeProcess:
        self.process = subprocess.Popen(
            [
                sys.executable,
                "-m",
                "inference.mcp",
                "--bridge",
                "--host",
                "127.0.0.1",
                "--port",
                str(self.port),
            ],
            env=self.environment,
            cwd=ROOT,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
        )
        return self

    async def wait_ready(self) -> None:
        assert self.process is not None
        headers = {"X-StoryForge-Bridge-Secret": self.secret}
        async with httpx2.AsyncClient(base_url=self.url, timeout=2.0) as client:
            for _ in range(100):
                if self.process.poll() is not None:
                    stdout, stderr = self.process.communicate(timeout=5)
                    raise AssertionError(
                        "The bridge exited before it was ready: "
                        + stderr.decode("utf-8", "replace")
                        + stdout.decode("utf-8", "replace")
                    )
                try:
                    response = await client.get("/bridge/health", headers=headers)
                except httpx2.HTTPError:
                    await asyncio.sleep(0.1)
                    continue
                if response.status_code == 200:
                    return
                await asyncio.sleep(0.1)
        raise AssertionError("The bridge did not become ready.")

    def stop(self) -> None:
        if self.process is None:
            return
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.output = self.process.communicate(timeout=10)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.output = self.process.communicate(timeout=10)
        else:
            self.output = self.process.communicate(timeout=5)
        self.process = None

    def __enter__(self) -> BridgeProcess:
        return self.start()

    def __exit__(self, *exc_info: object) -> None:
        self.stop()

    @property
    def stdout(self) -> str:
        return self.output[0].decode("utf-8", "replace")

    @property
    def stderr(self) -> str:
        return self.output[1].decode("utf-8", "replace")


def modern_body(method: str, params: dict) -> dict:
    return {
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


def modern_headers(secret: str, method: str) -> dict[str, str]:
    return {
        "X-StoryForge-Bridge-Secret": secret,
        "X-StoryForge-Delegation": DELEGATION_TOKEN,
        "MCP-Protocol-Version": "2026-07-28",
        "Mcp-Method": method,
        "Accept": "application/json, text/event-stream",
        "Content-Type": "application/json",
    }


async def call_json(client: Client, name: str, arguments: dict | None = None):
    result = await client.call_tool(name, arguments or {})
    assert result.is_error is False, result.content
    assert isinstance(result.content[0], TextContent)
    return json.loads(result.content[0].text)


def accepting_callback(prompts: list[str]):
    async def callback(context, params):
        del context
        prompts.append(params.message)
        return ElicitResult(action="accept", content={"confirm": True})

    return callback


@pytest.mark.asyncio
async def test_bridge_http_validation_health_and_body_cap():
    with FakeHost() as host:
        with BridgeProcess(host.url, BRIDGE_SECRET) as bridge:
            await bridge.wait_ready()
            async with httpx2.AsyncClient(base_url=bridge.url, timeout=10.0) as client:
                health = await client.get("/bridge/health")
                assert health.status_code == 401
                assert BRIDGE_SECRET not in health.text

                wrong_health = await client.get(
                    "/bridge/health",
                    headers={"X-StoryForge-Bridge-Secret": "wrong"},
                )
                assert wrong_health.status_code == 401

                good_health = await client.get(
                    "/bridge/health",
                    headers={"X-StoryForge-Bridge-Secret": BRIDGE_SECRET},
                )
                assert good_health.status_code == 200
                assert good_health.json() == {"status": "ok"}
                assert BRIDGE_SECRET not in good_health.text

                body = modern_body("tools/list", {})
                missing_secret = await client.post(
                    "/mcp",
                    headers={
                        "X-StoryForge-Delegation": DELEGATION_TOKEN,
                        "MCP-Protocol-Version": "2026-07-28",
                        "Mcp-Method": "tools/list",
                        "Accept": "application/json, text/event-stream",
                        "Content-Type": "application/json",
                    },
                    json=body,
                )
                assert missing_secret.status_code == 401

                missing_delegation = await client.post(
                    "/mcp",
                    headers={
                        "X-StoryForge-Bridge-Secret": BRIDGE_SECRET,
                        "MCP-Protocol-Version": "2026-07-28",
                        "Mcp-Method": "tools/list",
                        "Accept": "application/json, text/event-stream",
                        "Content-Type": "application/json",
                    },
                    json=body,
                )
                assert missing_delegation.status_code == 401

                bad_delegation = await client.post(
                    "/mcp",
                    headers={
                        **modern_headers(BRIDGE_SECRET, "tools/list"),
                        "X-StoryForge-Delegation": "bad token",
                    },
                    json=body,
                )
                assert bad_delegation.status_code == 401

                cross_origin = await client.post(
                    "/mcp",
                    headers={
                        **modern_headers(BRIDGE_SECRET, "tools/list"),
                        "Origin": "https://attacker.example",
                    },
                    json=body,
                )
                assert cross_origin.status_code == 403

                get_stream = await client.get(
                    "/mcp",
                    headers={
                        "X-StoryForge-Bridge-Secret": BRIDGE_SECRET,
                        "X-StoryForge-Delegation": DELEGATION_TOKEN,
                    },
                )
                assert get_stream.status_code == 405
                assert get_stream.headers.get("allow") == "POST"

                unknown = await client.get(
                    "/unknown",
                    headers={"X-StoryForge-Bridge-Secret": BRIDGE_SECRET},
                )
                assert unknown.status_code == 404

                oversized = await client.post(
                    "/mcp",
                    headers=modern_headers(BRIDGE_SECRET, "tools/list"),
                    content=b"x" * (1024 * 1024 + 1),
                )
                assert oversized.status_code == 413

            bridge.stop()
            assert BRIDGE_SECRET not in bridge.stdout
            assert BRIDGE_SECRET not in bridge.stderr
            assert DELEGATION_TOKEN not in bridge.stdout
            assert DELEGATION_TOKEN not in bridge.stderr


@pytest.mark.asyncio
async def test_bridge_mcp_client_same_surface_and_confirmed_write():
    state = FakeHostState()
    state.require_token = True
    state.valid_tokens.add(DELEGATION_TOKEN)
    with FakeHost(state) as host:
        with BridgeProcess(host.url, BRIDGE_SECRET) as bridge:
            await bridge.wait_ready()
            base_headers = {
                "X-StoryForge-Bridge-Secret": BRIDGE_SECRET,
                "X-StoryForge-Delegation": DELEGATION_TOKEN,
            }
            async with httpx2.AsyncClient(
                base_url=bridge.url, headers=base_headers, timeout=20.0
            ) as raw:
                raw_response = await raw.post(
                    "/mcp",
                    headers=modern_headers(BRIDGE_SECRET, "tools/list"),
                    json=modern_body("tools/list", {}),
                )
                assert raw_response.status_code == 200
                assert raw_response.headers["content-type"].startswith("application/json")
                assert "mcp-session-id" not in {
                    key.lower() for key in raw_response.headers.keys()
                }
                raw_payload = raw_response.json()
                assert raw_payload["result"]["tools"]

                rejected = await raw.post(
                    "/mcp",
                    headers={
                        **modern_headers(BRIDGE_SECRET, "tools/list"),
                        "Accept": "application/json",
                    },
                    json=modern_body("tools/list", {}),
                )
                assert rejected.status_code == 406

            prompts: list[str] = []
            async with httpx2.AsyncClient(headers=base_headers, timeout=20.0) as http_client:
                transport = streamable_http_client(
                    f"{bridge.url}/mcp", http_client=http_client
                )
                async with Client(
                    transport,
                    elicitation_callback=accepting_callback(prompts),
                ) as client:
                    assert client.protocol_version == "2026-07-28"
                    tools = await client.list_tools()
                    names = [tool.name for tool in tools.tools]
                    assert names == [
                        "list_workflows",
                        "get_workflow",
                        "list_projects",
                        "get_project",
                        "list_runs",
                        "get_run",
                        "create_project",
                        "start_run",
                        "cancel_run",
                        "list_run_artifacts",
                        "get_artifact",
                        "list_operations",
                        "get_operation",
                        "list_work_items",
                        "get_work_item",
                        "list_queues",
                        "get_queue",
                        "list_calendars",
                        "get_resource_availability",
                        "list_events",
                        "create_work_item",
                        "update_work_item",
                        "request_reservation",
                    ]
                    resources = await client.list_resources()
                    uris = [resource.uri for resource in resources.resources]
                    assert "storyforge://workflows/workflow-alpha/1.0.0" in uris
                    templates = await client.list_resource_templates()
                    template_uris = [
                        template.uri_template
                        for template in templates.resource_templates
                    ]
                    assert "storyforge://workflows/{workflowId}/{version}" in template_uris
                    assert "storyforge://projects/{projectId}" in template_uris
                    assert "storyforge://runs/{runId}" in template_uris
                    prompts_list = await client.list_prompts()
                    assert [prompt.name for prompt in prompts_list.prompts] == [
                        "run_workflow"
                    ]

                    workflows = await call_json(client, "list_workflows")
                    assert workflows["packages"][0]["id"] == "workflow-alpha"

                    started = await call_json(
                        client,
                        "start_run",
                        {
                            "workflowId": "workflow-alpha",
                            "version": "1.0.0",
                            "projectId": "project-1",
                            "inputs": {"topic": {"subject": "bridge"}},
                        },
                    )
                    assert started["status"] == "queued"
                    assert started["runId"].startswith("run-new-")
                    assert len(prompts) == 1

            bridge.stop()
            requests = state.snapshot_requests()
            assert requests
            assert all(request["path"].startswith("/api/") for request in requests)
            assert all(
                request["headers"].get("authorization")
                == f"Bearer {DELEGATION_TOKEN}"
                for request in requests
            )
            assert not any(
                "bridge-secret" in name or "x-storyforge-delegation" in name
                for request in requests
                for name in request["headers"]
            )
            assert not any(
                BRIDGE_SECRET in value
                for request in requests
                for value in request["headers"].values()
            )
            run_requests = [
                request
                for request in requests
                if request["method"] == "POST" and request["path"] == "/api/runs"
            ]
            assert len(run_requests) == 1
            assert "idempotency-key" in run_requests[0]["headers"]
            assert BRIDGE_SECRET not in bridge.stdout
            assert BRIDGE_SECRET not in bridge.stderr
            assert DELEGATION_TOKEN not in bridge.stdout
            assert DELEGATION_TOKEN not in bridge.stderr
