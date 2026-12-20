"""MCP stdio gateway handlers for StoryForge host APIs."""

from __future__ import annotations

import logging
import uuid
from collections.abc import Awaitable, Callable
from typing import Any

from mcp.server.lowlevel import Server
from mcp.server.stdio import stdio_server
from mcp_types import (
    CallToolResult,
    GetPromptResult,
    InputRequiredResult,
    ListPromptsResult,
    ListResourcesResult,
    ListResourceTemplatesResult,
    ListToolsResult,
    ReadResourceResult,
)

from inference import __version__

from .artifacts import (
    ARTIFACT_TOO_LARGE_MESSAGE,
    ArtifactAdapter,
    ArtifactTooLargeError,
    artifact_blocks,
)
from .configuration import McpConfigurationError, McpSettings
from .confirmations import (
    CONFIRMATION_TTL_SECONDS,
    ConfirmationError,
    ConfirmationManager,
    ConfirmationState,
    run_confirmed,
)
from .errors import (
    ToolArgumentError,
    error_result,
    host_error_result,
    json_result,
    optional_bool,
    optional_int,
    optional_str,
    require_str,
)
from .host import HostClient, HostError, redact
from .resources import ResourceService
from .tools import TOOL_NAMES, build_tool_definitions
from .uri import quote_segment

logger = logging.getLogger(__name__)

SERVER_NAME = "storyforge"


class StoryForgeGateway:
    """Implements MCP tools, resources and prompts over one host client."""

    def __init__(
        self,
        settings: McpSettings,
        host: HostClient,
        *,
        confirmations: ConfirmationManager | None = None,
    ) -> None:
        self.settings = settings
        self.host = host
        self.confirmations = confirmations or ConfirmationManager()
        self.artifacts = ArtifactAdapter(host, max_bytes=settings.max_artifact_bytes)
        self.resources = ResourceService(host, self.artifacts)

    async def on_list_tools(self, ctx: Any, params: Any) -> ListToolsResult:
        return ListToolsResult(tools=build_tool_definitions())

    async def on_call_tool(self, ctx: Any, params: Any) -> Any:
        name = getattr(params, "name", "")
        arguments = getattr(params, "arguments", None) or {}
        if not isinstance(name, str):
            return error_result("unknown_tool", "The tool name is invalid.")
        if name not in TOOL_NAMES:
            return error_result("unknown_tool", f"Unknown tool '{name}'.")
        try:
            if not isinstance(arguments, dict):
                raise ToolArgumentError("Tool arguments must be a JSON object.")
            handlers: dict[str, Callable[..., Awaitable[Any]]] = {
                "list_workflows": lambda _arguments: self._list_workflows(),
                "get_workflow": self._get_workflow,
                "list_projects": self._list_projects,
                "get_project": self._get_project,
                "list_runs": self._list_runs,
                "get_run": self._get_run,
                "create_project": self._create_project,
                "start_run": lambda value: self._start_run(ctx, params, value),
                "cancel_run": lambda value: self._cancel_run(ctx, params, value),
                "list_run_artifacts": self._list_run_artifacts,
                "get_artifact": self._get_artifact,
            }
            handler = handlers.get(name)
            if handler is None:
                return error_result("unknown_tool", f"Unknown tool '{name}'.")
            return await handler(arguments)
        except ToolArgumentError as exc:
            return error_result("invalid_arguments", str(exc))
        except HostError as exc:
            return host_error_result(exc)
        except Exception as exc:
            logger.error("Tool %s failed cleanly: %s", name, type(exc).__name__)
            return error_result(
                "internal_error",
                "The MCP gateway could not complete the tool call.",
            )

    async def _list_workflows(self) -> CallToolResult:
        return json_result(await self.host.get_json("/api/workflows"))

    async def _get_workflow(self, arguments: dict[str, Any]) -> CallToolResult:
        workflow_id = require_str(arguments, "workflowId")
        version = require_str(arguments, "version")
        data = await self.host.get_json(
            f"/api/workflows/{quote_segment(workflow_id)}/{quote_segment(version)}"
        )
        return json_result(data)

    async def _list_projects(self, arguments: dict[str, Any]) -> CallToolResult:
        params: dict[str, Any] = {}
        include_archived = optional_bool(arguments, "includeArchived")
        if include_archived is not None:
            params["includeArchived"] = "true" if include_archived else "false"
        limit = optional_int(arguments, "limit", minimum=1)
        if limit is not None:
            params["limit"] = limit
        offset = optional_int(arguments, "offset", minimum=0)
        if offset is not None:
            params["offset"] = offset
        return json_result(await self.host.get_json("/api/projects", params=params))

    async def _get_project(self, arguments: dict[str, Any]) -> CallToolResult:
        project_id = require_str(arguments, "projectId")
        data = await self.host.get_json(f"/api/projects/{quote_segment(project_id)}")
        return json_result(data)

    async def _list_runs(self, arguments: dict[str, Any]) -> CallToolResult:
        params: dict[str, Any] = {}
        for key in ("projectId", "status", "workflowId", "workflowVersion"):
            value = optional_str(arguments, key)
            if value is not None:
                params[key] = value
        limit = optional_int(arguments, "limit", minimum=1)
        if limit is not None:
            params["limit"] = limit
        offset = optional_int(arguments, "offset", minimum=0)
        if offset is not None:
            params["offset"] = offset
        return json_result(await self.host.get_json("/api/runs", params=params))

    async def _get_run(self, arguments: dict[str, Any]) -> CallToolResult:
        run_id = require_str(arguments, "runId")
        data = await self.host.get_json(f"/api/runs/{quote_segment(run_id)}")
        return json_result(data)

    async def _create_project(self, arguments: dict[str, Any]) -> CallToolResult:
        name = require_str(arguments, "name")
        description = optional_str(arguments, "description")
        payload: dict[str, Any] = {"name": name}
        if description is not None:
            payload["description"] = description
        data = await self.host.post_json(
            "/api/projects",
            payload,
            idempotency_key=uuid.uuid4().hex,
        )
        return json_result(data)

    async def _start_run(
        self, ctx: Any, params: Any, arguments: dict[str, Any]
    ) -> CallToolResult | InputRequiredResult:
        workflow_id = require_str(arguments, "workflowId")
        version = require_str(arguments, "version")
        project_id = require_str(arguments, "projectId")
        raw_inputs = arguments.get("inputs")
        if raw_inputs is None:
            inputs: dict[str, Any] = {}
        elif isinstance(raw_inputs, dict):
            inputs = raw_inputs
        else:
            raise ToolArgumentError("'inputs' must be a JSON object.")
        normalised = {
            "workflowId": workflow_id,
            "version": version,
            "projectId": project_id,
            "inputs": inputs,
        }

        async def execute(state: ConfirmationState) -> CallToolResult:
            payload = {
                "projectId": project_id,
                "workflowId": workflow_id,
                "version": version,
                "inputs": inputs,
            }
            data = await self.host.post_json(
                "/api/runs",
                payload,
                idempotency_key=state.idempotency_key,
            )
            return json_result(data)

        return await self._confirmed(
            ctx,
            params,
            action="start_run",
            arguments=normalised,
            execute=execute,
        )

    async def _cancel_run(
        self, ctx: Any, params: Any, arguments: dict[str, Any]
    ) -> CallToolResult | InputRequiredResult:
        run_id = require_str(arguments, "runId")
        normalised = {"runId": run_id}

        async def execute(state: ConfirmationState) -> CallToolResult:
            data = await self.host.post_json(f"/api/runs/{quote_segment(run_id)}/cancel")
            return json_result(data if data is not None else {"runId": run_id})

        return await self._confirmed(
            ctx,
            params,
            action="cancel_run",
            arguments=normalised,
            execute=execute,
        )

    async def _confirmed(
        self,
        ctx: Any,
        params: Any,
        *,
        action: str,
        arguments: dict[str, Any],
        execute: Callable[[ConfirmationState], Awaitable[CallToolResult]],
    ) -> CallToolResult | InputRequiredResult:
        return await run_confirmed(
            self.confirmations,
            ctx,
            params,
            action=action,
            arguments=arguments,
            execute=execute,
        )

    async def _list_run_artifacts(self, arguments: dict[str, Any]) -> CallToolResult:
        run_id = require_str(arguments, "runId")
        return json_result(await self.artifacts.list_run_artifacts(run_id))

    async def _get_artifact(self, arguments: dict[str, Any]) -> CallToolResult:
        project_id = require_str(arguments, "projectId")
        artifact_id = require_str(arguments, "artifactId")
        version = optional_int(arguments, "version", minimum=1)
        if version is None:
            raise ToolArgumentError("'version' must be an integer of at least 1.")
        try:
            artifact = await self.artifacts.read_artifact(project_id, artifact_id, version)
        except ArtifactTooLargeError as exc:
            return error_result(
                "artifact_too_large",
                ARTIFACT_TOO_LARGE_MESSAGE,
                metadata=exc.metadata,
            )
        return CallToolResult(
            content=artifact_blocks(
                artifact.uri,
                artifact.metadata,
                artifact.content,
                artifact.media_type,
            )
        )

    async def on_list_resources(self, ctx: Any, params: Any) -> ListResourcesResult:
        return await self.resources.list_resources(ctx, params)

    async def on_list_resource_templates(
        self, ctx: Any, params: Any
    ) -> ListResourceTemplatesResult:
        return await self.resources.list_resource_templates(ctx, params)

    async def on_read_resource(self, ctx: Any, params: Any) -> ReadResourceResult:
        return await self.resources.read_resource(ctx, params)

    async def on_list_prompts(self, ctx: Any, params: Any) -> ListPromptsResult:
        return await self.resources.list_prompts(ctx, params)

    async def on_get_prompt(self, ctx: Any, params: Any) -> GetPromptResult:
        return await self.resources.get_prompt(ctx, params)


def create_server(
    settings: McpSettings,
    *,
    host: HostClient | None = None,
    confirmations: ConfirmationManager | None = None,
) -> Server:
    """Create the low-level MCP server bound to one host client."""
    gateway = StoryForgeGateway(
        settings,
        host or HostClient(settings),
        confirmations=confirmations,
    )
    return Server(
        name=SERVER_NAME,
        version=__version__,
        instructions=(
            "StoryForge MCP gateway. Use the tools to inspect workflows, projects "
            "and runs. Start and cancel require explicit user confirmation. "
            "Approval decisions stay in the StoryForge UI."
        ),
        on_list_tools=gateway.on_list_tools,
        on_call_tool=gateway.on_call_tool,
        on_list_resources=gateway.on_list_resources,
        on_read_resource=gateway.on_read_resource,
        on_list_resource_templates=gateway.on_list_resource_templates,
        on_list_prompts=gateway.on_list_prompts,
        on_get_prompt=gateway.on_get_prompt,
    )


def configure_logging(token: str | None = None) -> None:
    """Send redacted gateway logs to stderr only."""
    handler = logging.StreamHandler()
    handler.setFormatter(logging.Formatter("%(asctime)s %(levelname)s %(name)s: %(message)s"))

    class _RedactingFilter(logging.Filter):
        def filter(self, record: logging.LogRecord) -> bool:
            try:
                message = record.getMessage()
            except Exception:
                message = str(record.msg)
            record.msg = redact(message, token)
            record.args = ()
            return True

    handler.addFilter(_RedactingFilter())
    root = logging.getLogger()
    root.handlers[:] = [handler]
    root.setLevel(logging.WARNING)
    for name in ("httpx", "httpcore", "mcp"):
        logging.getLogger(name).setLevel(logging.WARNING)


async def run_stdio(settings: McpSettings) -> None:
    """Run the gateway over MCP stdio until the client closes the stream."""
    configure_logging(settings.token)
    host = HostClient(settings)
    try:
        server = create_server(settings, host=host)
        async with stdio_server() as (read_stream, write_stream):
            await server.run(
                read_stream,
                write_stream,
                server.create_initialization_options(),
            )
    finally:
        await host.aclose()


__all__ = [
    "CONFIRMATION_TTL_SECONDS",
    "ConfirmationError",
    "ConfirmationManager",
    "ConfirmationState",
    "McpConfigurationError",
    "SERVER_NAME",
    "StoryForgeGateway",
    "TOOL_NAMES",
    "build_tool_definitions",
    "configure_logging",
    "create_server",
    "run_stdio",
]
