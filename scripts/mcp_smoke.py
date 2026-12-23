"""Packaged MCP acceptance smoke test against a real local StoryForge host.

This script is run by the packaged Python runtime. It publishes a deterministic
custom workflow through the host workflow builder, launches the stdio gateway
with the MCP SDK client, discovers the workflow, starts a confirmed run, waits
for success, and retrieves the output artifact. It needs no model provider and
prints no credential.
"""

from __future__ import annotations

import argparse
import asyncio
import base64
import io
import json
import os
import sys
import tempfile
import time
import zipfile
from pathlib import Path
from typing import Any

import httpx
from mcp import Client, StdioServerParameters
from mcp_types import ElicitResult, TextContent

WORKFLOW_ID = "mcp-smoke-render"
WORKFLOW_VERSION = "1.0.0"
INSTALLATION_WORKFLOW_ID = "example-story"
EXPECTED_MESSAGE = "Hello Ada from StoryForge."

WORKFLOW_FILES = {
    "workflow.yaml": """\
schema: storyforge.workflow/v2
id: mcp-smoke-render
name: MCP smoke render
version: 1.0.0
description: Deterministic render for the packaged MCP smoke test.
category: test
subcategory: smoke
runtime:
  contract: storyforge.workflow-runtime/v1
requirements:
  capabilities:
    - templating@1.0.0
inputs:
  - name: brief
    model: models/brief.yaml
    required: true
    description: Values for the deterministic message.
outputs:
  - name: message
    model: models/message.yaml
    from: render.text
models:
  - path: models/brief.yaml
  - path: models/message.yaml
steps:
  - id: render
    uses: template.render@1.0.0
    description: Render deterministic message text.
    config:
      template: "Hello {{data.name}} from {{data.place}}."
    inputs:
      - name: data
        model: models/brief.yaml
        from: inputs.brief
    outputs:
      - name: text
        model: models/message.yaml
""",
    "models/brief.yaml": """\
schema: storyforge.data-model/v1
id: smoke-brief
name: Smoke brief
version: 1.0.0
kind: object
description: Values for the deterministic smoke message.
fields:
  - name: name
    type: string
    required: true
    description: Name shown in the message.
    constraints:
      min-length: 1
      max-length: 80
  - name: place
    type: string
    required: true
    description: Place shown in the message.
    constraints:
      min-length: 1
      max-length: 80
""",
    "models/message.yaml": """\
schema: storyforge.data-model/v1
id: smoke-message
name: Smoke message
version: 1.0.0
kind: text
description: Rendered smoke message.
fields: []
""",
}


def workflow_archive() -> str:
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as archive:
        for name, content in WORKFLOW_FILES.items():
            archive.writestr(name, content)
    return base64.b64encode(buffer.getvalue()).decode("ascii")


async def publish_workflow(host_url: str) -> None:
    async with httpx.AsyncClient(
        base_url=host_url, timeout=30.0, trust_env=False, follow_redirects=False
    ) as client:
        health = await client.get("/api/health")
        if health.status_code != 200:
            raise RuntimeError(f"host health returned status {health.status_code}")
        imported = await client.post(
            "/api/workflow-builder/import",
            json={
                "fileName": "mcp-smoke-render.zip",
                "contentBase64": workflow_archive(),
            },
        )
        if imported.status_code not in (200, 201):
            raise RuntimeError(f"workflow import returned status {imported.status_code}")
        draft_id = imported.json().get("draftId")
        if not isinstance(draft_id, str) or not draft_id:
            raise RuntimeError("workflow import returned no draft id")
        published = await client.post(
            f"/api/workflow-builder/drafts/{draft_id}/publish"
        )
        if published.status_code != 201:
            raise RuntimeError(
                f"workflow publish returned status {published.status_code}"
            )
        data = published.json()
        if data.get("id") != WORKFLOW_ID or data.get("version") != WORKFLOW_VERSION:
            raise RuntimeError("workflow publish returned a different identity")


async def host_workflow_catalog(host_url: str) -> dict[str, Any]:
    async with httpx.AsyncClient(
        base_url=host_url, timeout=30.0, trust_env=False, follow_redirects=False
    ) as client:
        response = await client.get("/api/workflows")
        if response.status_code != 200:
            raise RuntimeError(
                f"host workflow catalog returned status {response.status_code}"
            )
        data = response.json()
        if not isinstance(data, dict) or not isinstance(data.get("packages"), list):
            raise RuntimeError("host workflow catalog has an unexpected shape")
        return data


def gateway_environment(host_url: str) -> dict[str, str]:
    environment = {
        key: value
        for key, value in os.environ.items()
        if not key.upper().startswith("STORYFORGE_MCP_")
    }
    environment.pop("PYTHONPATH", None)
    environment["STORYFORGE_MCP_HOST_URL"] = host_url
    return environment


async def call_json(client: Client, name: str, arguments: dict[str, Any]) -> Any:
    result = await client.call_tool(name, arguments)
    if result.is_error:
        raise RuntimeError(f"tool {name} returned an error result")
    content = result.content[0]
    if not isinstance(content, TextContent):
        raise RuntimeError(f"tool {name} returned non-text content")
    return json.loads(content.text)


def _assert_gateway_tools(tools: set[str]) -> None:
    required_tools = {
        "list_workflows",
        "get_workflow",
        "create_project",
        "start_run",
        "get_run",
        "list_run_artifacts",
        "get_artifact",
    }
    missing = required_tools - tools
    if missing:
        raise RuntimeError("gateway is missing tools: " + ", ".join(sorted(missing)))
    if any("approve" in name or "decision" in name for name in tools):
        raise RuntimeError("gateway exposes an approval decision tool")


async def _verify_workflow_catalog(client: Client, host_url: str) -> None:
    workflows = await call_json(client, "list_workflows", {})
    expected_catalog = await host_workflow_catalog(host_url)
    if workflows != expected_catalog:
        raise RuntimeError("MCP workflow catalog differs from the host catalog")
    packages = workflows.get("packages", [])
    if not any(
        package.get("id") == INSTALLATION_WORKFLOW_ID
        and package.get("scope") == "installation"
        for package in packages
    ):
        raise RuntimeError(
            "installation workflow is missing from organization-scoped MCP discovery"
        )
    published_package = next(
        (
            package
            for package in packages
            if package.get("id") == WORKFLOW_ID
            and package.get("version") == WORKFLOW_VERSION
        ),
        None,
    )
    if published_package is None:
        raise RuntimeError("published workflow is missing from MCP discovery")
    if published_package.get("scope") != "organization":
        raise RuntimeError("published workflow is not organization-scoped")
    expected_resources = {
        f"storyforge://workflows/{package.get('id')}/{package.get('version')}"
        for package in packages
        if isinstance(package.get("id"), str)
        and isinstance(package.get("version"), str)
    }
    resources = await client.list_resources()
    resource_uris = {resource.uri for resource in resources.resources}
    if resource_uris != expected_resources:
        raise RuntimeError(
            "MCP workflow resources differ from the organization-scoped host catalog"
        )
    detail = await call_json(
        client,
        "get_workflow",
        {"workflowId": WORKFLOW_ID, "version": WORKFLOW_VERSION},
    )
    input_schema = detail.get("inputSchema", {})
    output_schema = detail.get("outputSchema", {})
    if "brief" not in input_schema.get("properties", {}):
        raise RuntimeError("workflow inputSchema has no brief input")
    if "message" not in output_schema.get("properties", {}):
        raise RuntimeError("workflow outputSchema has no message output")
    resource = await client.read_resource(
        f"storyforge://workflows/{WORKFLOW_ID}/{WORKFLOW_VERSION}"
    )
    resource_detail = json.loads(resource.contents[0].text)
    if resource_detail.get("inputSchema") != input_schema:
        raise RuntimeError("workflow resource schema differs from workflow detail")


async def _wait_for_run(client: Client, run_id: str) -> dict[str, Any]:
    deadline = time.monotonic() + 90.0
    run: dict[str, Any] = {}
    while True:
        run = await call_json(client, "get_run", {"runId": run_id})
        status = run.get("status")
        if status in ("succeeded", "failed", "cancelled"):
            break
        if time.monotonic() > deadline:
            raise RuntimeError("workflow run did not finish before the timeout")
        await asyncio.sleep(0.25)
    if run.get("status") != "succeeded":
        raise RuntimeError(f"workflow run ended with status {run.get('status')}")
    if run.get("workflowVersion") != WORKFLOW_VERSION:
        raise RuntimeError("workflow run reports a different workflow version")
    return run


async def _find_message_artifact(
    client: Client, project_id: str, run_id: str
) -> tuple[str, int, str]:
    artifacts = await call_json(client, "list_run_artifacts", {"runId": run_id})
    if not artifacts:
        raise RuntimeError("the succeeded run returned no artifacts")
    for artifact in artifacts:
        artifact_id = artifact.get("artifactId")
        version = artifact.get("version")
        if not isinstance(artifact_id, str) or not isinstance(version, int):
            continue
        result = await client.call_tool(
            "get_artifact",
            {"projectId": project_id, "artifactId": artifact_id, "version": version},
        )
        if result.is_error:
            continue
        for block in result.content[1:]:
            if isinstance(block, TextContent) and EXPECTED_MESSAGE in block.text:
                return artifact_id, version, block.text
    raise RuntimeError("no run artifact contained the deterministic message")


async def _run_workflow_scenario(
    client: Client, confirmations: list[str]
) -> tuple[str, str, int]:
    project = await call_json(
        client, "create_project", {"name": "MCP packaged smoke project"}
    )
    project_id = project.get("projectId")
    if not isinstance(project_id, str) or not project_id:
        raise RuntimeError("create_project returned no project id")
    started = await call_json(
        client,
        "start_run",
        {
            "workflowId": WORKFLOW_ID,
            "version": WORKFLOW_VERSION,
            "projectId": project_id,
            "inputs": {"brief": {"name": "Ada", "place": "StoryForge"}},
        },
    )
    run_id = started.get("runId")
    if not isinstance(run_id, str) or not run_id:
        raise RuntimeError("start_run returned no run id")
    if len(confirmations) != 1:
        raise RuntimeError("start_run did not ask for user confirmation")
    if WORKFLOW_ID not in confirmations[0] or project_id not in confirmations[0]:
        raise RuntimeError("confirmation message lacks the workflow or project")
    await _wait_for_run(client, run_id)
    artifact_id, artifact_version, content_text = await _find_message_artifact(
        client, project_id, run_id
    )
    artifact_resource = await client.read_resource(
        f"storyforge://projects/{project_id}/artifacts/"
        f"{artifact_id}/versions/{artifact_version}"
    )
    if artifact_resource.contents[0].text != content_text:
        raise RuntimeError("artifact resource content differs from get_artifact")
    return run_id, artifact_id, artifact_version


async def run_gateway_scenario(host_url: str) -> None:
    await publish_workflow(host_url)
    confirmations: list[str] = []

    async def confirm(context: Any, params: Any) -> ElicitResult:
        del context
        confirmations.append(params.message)
        return ElicitResult(action="accept", content={"confirm": True})

    parameters = StdioServerParameters(
        command=sys.executable,
        args=["-m", "inference.mcp"],
        env=gateway_environment(host_url),
        cwd=Path(tempfile.gettempdir()),
    )
    async with Client(parameters, elicitation_callback=confirm) as client:
        if client.protocol_version != "2026-07-28":
            raise RuntimeError(
                f"gateway negotiated protocol {client.protocol_version!r}"
            )
        tools = {tool.name for tool in (await client.list_tools()).tools}
        _assert_gateway_tools(tools)
        await _verify_workflow_catalog(client, host_url)
        run_id, artifact_id, artifact_version = await _run_workflow_scenario(
            client, confirmations
        )

    print(
        "mcp smoke: ok "
        f"(workflow={WORKFLOW_ID}@{WORKFLOW_VERSION}, run={run_id}, "
        f"artifact={artifact_id}@{artifact_version})"
    )


def describe_failure(exc: Exception) -> str:
    if isinstance(exc, BaseExceptionGroup):
        return "; ".join(describe_failure(inner) for inner in exc.exceptions)
    return str(exc) or type(exc).__name__


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host-url", required=True, help="Local StoryForge host URL.")
    arguments = parser.parse_args(argv)
    try:
        asyncio.run(run_gateway_scenario(arguments.host_url.rstrip("/")))
    except Exception as exc:
        print(f"mcp smoke: failed: {describe_failure(exc)}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
