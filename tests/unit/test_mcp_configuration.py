"""Unit checks for the MCP stdio gateway configuration and helpers."""

from __future__ import annotations

import ast
from pathlib import Path

import httpx
import pytest

from inference.mcp.configuration import McpConfigurationError, load_settings
from inference.mcp.host import HostClient, HostError, redact
from inference.mcp.server import (
    ConfirmationError,
    ConfirmationManager,
    build_tool_definitions,
)

ROOT = Path(__file__).resolve().parents[2]
MCP_SOURCE = ROOT / "src" / "inference" / "mcp"


def test_load_settings_defaults_to_tokenless_loopback_http():
    settings = load_settings({})

    assert settings.host_url == "http://127.0.0.1:5180"
    assert settings.token is None
    assert settings.ca_bundle is None
    assert settings.max_artifact_bytes == 10 * 1024 * 1024
    assert settings.request_timeout_seconds == 30.0
    assert settings.artifact_timeout_seconds == 60.0


@pytest.mark.parametrize(
    "environment",
    [
        {"STORYFORGE_MCP_HOST_URL": "https://localhost:5180"},
        {"STORYFORGE_MCP_HOST_URL": "https://storyforge.example"},
    ],
)
def test_token_is_required_for_network_mode_and_non_loopback_hosts(environment):
    with pytest.raises(McpConfigurationError, match="STORYFORGE_MCP_TOKEN"):
        load_settings(environment)

    accepted = load_settings(
        {**environment, "STORYFORGE_MCP_TOKEN": "sf_svc_do_not_print_this"}
    )
    assert accepted.token == "sf_svc_do_not_print_this"


def test_non_loopback_http_is_rejected_even_with_a_token():
    with pytest.raises(McpConfigurationError, match="must use https"):
        load_settings(
            {
                "STORYFORGE_MCP_HOST_URL": "http://192.168.1.20:5180",
                "STORYFORGE_MCP_TOKEN": "token",
            }
        )



def test_loopback_http_accepts_an_optional_token_and_normalises_the_url():
    settings = load_settings(
        {
            "STORYFORGE_MCP_HOST_URL": "http://127.0.0.1:5199/prefix/",
            "STORYFORGE_MCP_TOKEN": "  local-token  ",
        }
    )

    assert settings.host_url == "http://127.0.0.1:5199/prefix"
    assert settings.token == "local-token"


def test_loopback_localhost_is_accepted_without_a_token():
    settings = load_settings({"STORYFORGE_MCP_HOST_URL": "http://localhost:5180"})
    assert settings.token is None


@pytest.mark.parametrize(
    "url",
    [
        "http://user:pass@127.0.0.1:5180",
        "http://127.0.0.1:5180/?x=1",
        "http://127.0.0.1:5180/#fragment",
        "ftp://127.0.0.1:5180",
        "127.0.0.1:5180",
        "http://127.0.0.1:99999",
    ],
)
def test_invalid_host_urls_are_rejected(url):
    with pytest.raises(McpConfigurationError):
        load_settings({"STORYFORGE_MCP_HOST_URL": url})


@pytest.mark.parametrize(
    ("name", "value"),
    [
        ("STORYFORGE_MCP_TOKEN", "line\nbreak"),
        ("STORYFORGE_MCP_TOKEN", "has space"),
        ("STORYFORGE_MCP_MAX_ARTIFACT_BYTES", "0"),
        ("STORYFORGE_MCP_MAX_ARTIFACT_BYTES", "many"),
        ("STORYFORGE_MCP_REQUEST_TIMEOUT_SECONDS", "-1"),
        ("STORYFORGE_MCP_REQUEST_TIMEOUT_SECONDS", "nan"),
        ("STORYFORGE_MCP_ARTIFACT_TIMEOUT_SECONDS", "inf"),
    ],
)
def test_invalid_environment_values_are_rejected_without_echoing_them(name, value):
    environment = {"STORYFORGE_MCP_HOST_URL": "http://127.0.0.1:5180", name: value}
    with pytest.raises(McpConfigurationError) as caught:
        load_settings(environment)
    assert value not in str(caught.value)


def test_ca_bundle_must_be_a_readable_file_and_is_not_echoed():
    with pytest.raises(McpConfigurationError) as caught:
        load_settings(
            {
                "STORYFORGE_MCP_HOST_URL": "http://127.0.0.1:5180",
                "STORYFORGE_MCP_CA_BUNDLE": str(MCP_SOURCE / "missing-ca.pem"),
            }
        )
    assert "missing-ca.pem" not in str(caught.value)

    accepted = load_settings(
        {
            "STORYFORGE_MCP_HOST_URL": "http://127.0.0.1:5180",
            "STORYFORGE_MCP_CA_BUNDLE": str(ROOT / "pyproject.toml"),
        }
    )
    assert accepted.ca_bundle == ROOT / "pyproject.toml"


def test_redact_removes_tokens_and_absolute_paths():
    text = (
        "Authorization: Bearer abc.def token=sf_svc_secret_value "
        "file C:\\Users\\owner\\project.yaml and /home/owner/workflow.yaml"
    )

    redacted = redact(text, "abc.def")

    assert "abc.def" not in redacted
    assert "sf_svc_secret_value" not in redacted
    assert "C:\\Users\\owner" not in redacted
    assert "/home/owner" not in redacted
    assert "<redacted>" in redacted
    assert "<path>" in redacted


def test_redact_keeps_plain_urls():
    assert redact("http://127.0.0.1:5180/api/workflows") == ("http://127.0.0.1:5180/api/workflows")


def test_confirmation_state_round_trips_and_rejects_changes():
    now = [1000.0]
    manager = ConfirmationManager(now=lambda: now[0], ttl_seconds=60)
    arguments = {"runId": "run-1"}

    token = manager.issue("cancel_run", arguments, idempotency_key="idem-1")
    state = manager.verify(token, "cancel_run", arguments)
    assert state.idempotency_key == "idem-1"

    with pytest.raises(ConfirmationError):
        manager.verify(token + "0", "cancel_run", arguments)
    with pytest.raises(ConfirmationError):
        manager.verify(token, "start_run", {"runId": "run-1"})
    with pytest.raises(ConfirmationError):
        manager.verify(token, "cancel_run", {"runId": "run-2"})

    now[0] = 1061.0
    with pytest.raises(ConfirmationError):
        manager.verify(token, "cancel_run", arguments)


def test_confirmation_state_issued_by_another_gateway_is_rejected():
    first = ConfirmationManager()
    second = ConfirmationManager()
    token = first.issue("cancel_run", {"runId": "run-1"})

    with pytest.raises(ConfirmationError):
        second.verify(token, "cancel_run", {"runId": "run-1"})


def test_tool_catalog_is_deterministic_and_has_no_decision_or_admin_tools():
    first = build_tool_definitions()
    second = build_tool_definitions()

    assert [tool.name for tool in first] == [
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
    assert [tool.model_dump(by_alias=True, exclude_none=True) for tool in first] == [
        tool.model_dump(by_alias=True, exclude_none=True) for tool in second
    ]
    names = {tool.name for tool in first}
    for forbidden in ("approve", "reject", "decision", "review", "admin", "retry", "resume"):
        assert not any(forbidden in name for name in names)

    for tool in first:
        assert tool.input_schema["type"] == "object"
        assert tool.input_schema["additionalProperties"] is False
        if tool.name in (
            "list_workflows",
            "get_workflow",
            "list_projects",
            "get_project",
            "list_runs",
            "get_run",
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
        ):
            assert tool.annotations.read_only_hint is True
        else:
            assert tool.annotations.read_only_hint is False
    start = next(tool for tool in first if tool.name == "start_run")
    assert start.input_schema["required"] == ["workflowId", "version", "projectId"]
    assert start.input_schema["properties"]["inputs"]["additionalProperties"] is True


def test_gateway_source_cannot_import_a_database_or_call_admin_routes():
    forbidden_imports = {"sqlite3", "psycopg", "psycopg2", "sqlalchemy", "pymysql"}
    forbidden_routes = ("/api/auth", "/api/settings", "/api/organizations", "/api/admin")

    for path in sorted(MCP_SOURCE.glob("*.py")):
        text = path.read_text(encoding="utf-8")
        tree = ast.parse(text)
        for node in ast.walk(tree):
            if isinstance(node, ast.Import):
                names = {alias.name.split(".")[0] for alias in node.names}
                assert not names & forbidden_imports, path.name
            elif isinstance(node, ast.ImportFrom) and node.module:
                assert node.module.split(".")[0] not in forbidden_imports, path.name
        for route in forbidden_routes:
            assert route not in text, f"{path.name} references {route}"


async def test_host_client_enforces_the_artifact_cap_without_content_length():
    settings = load_settings({"STORYFORGE_MCP_HOST_URL": "http://127.0.0.1:5180"})

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(
            200,
            headers={"content-type": "application/octet-stream"},
            content=b"x" * 100,
        )

    client = HostClient(settings, transport=httpx.MockTransport(handler))
    try:
        with pytest.raises(HostError) as caught:
            await client.get_artifact_content("project-1", "artifact-1", 1, max_bytes=10)
        assert caught.value.code == "artifact_too_large"
    finally:
        await client.aclose()


async def test_host_client_does_not_follow_redirects():
    settings = load_settings({"STORYFORGE_MCP_HOST_URL": "http://127.0.0.1:5180"})

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(302, headers={"location": "http://example.test/elsewhere"})

    client = HostClient(settings, transport=httpx.MockTransport(handler))
    try:
        with pytest.raises(HostError) as caught:
            await client.get_json("/api/workflows")
        assert caught.value.code == "host_redirect"
    finally:
        await client.aclose()
