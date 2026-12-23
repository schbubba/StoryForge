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
                "list_operations": self._list_operations,
                "get_operation": self._get_operation,
                "list_work_items": self._list_work_items,
                "get_work_item": self._get_work_item,
                "list_queues": self._list_queues,
                "get_queue": self._get_queue,
                "list_calendars": lambda _arguments: self._list_calendars(),
                "get_resource_availability": self._get_resource_availability,
                "list_events": self._list_events,
                "create_work_item": lambda value: self._create_work_item(ctx, params, value),
                "update_work_item": lambda value: self._update_work_item(ctx, params, value),
                "request_reservation": lambda value: self._request_reservation(ctx, params, value),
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

    @staticmethod
    def _bounded_limit(
        arguments: dict[str, Any], name: str, *, maximum: int = 100
    ) -> int | None:
        value = optional_int(arguments, name, minimum=1)
        if value is not None and value > maximum:
            raise ToolArgumentError(f"'{name}' must be at most {maximum}.")
        return value

    @staticmethod
    def _optional_string_list(arguments: dict[str, Any], name: str) -> list[str] | None:
        if name not in arguments or arguments[name] is None:
            return None
        value = arguments[name]
        if not isinstance(value, list) or len(value) > 50:
            raise ToolArgumentError(f"'{name}' must be an array of at most 50 strings.")
        if any(not isinstance(item, str) or not item.strip() for item in value):
            raise ToolArgumentError(f"'{name}' must contain non-empty strings.")
        return [item.strip() for item in value]

    @staticmethod
    def _copy_strings(
        arguments: dict[str, Any], names: tuple[str, ...]
    ) -> dict[str, Any]:
        payload: dict[str, Any] = {}
        for name in names:
            value = optional_str(arguments, name)
            if value is not None:
                payload[name] = value
        return payload

    async def _list_operations(self, arguments: dict[str, Any]) -> CallToolResult:
        params = self._copy_strings(arguments, ("state", "operationTypeKey"))
        limit = self._bounded_limit(arguments, "limit")
        if limit is not None:
            params["limit"] = limit
        offset = optional_int(arguments, "offset", minimum=0)
        if offset is not None:
            params["offset"] = offset
        return json_result(await self.host.get_json("/api/operations", params=params))

    async def _get_operation(self, arguments: dict[str, Any]) -> CallToolResult:
        operation_id = require_str(arguments, "operationId")
        data = await self.host.get_json(
            f"/api/operations/{quote_segment(operation_id)}"
        )
        return json_result(data)

    async def _list_work_items(self, arguments: dict[str, Any]) -> CallToolResult:
        params = self._copy_strings(
            arguments,
            (
                "queueId",
                "assigneeType",
                "assigneeId",
                "status",
                "operationId",
                "dueBefore",
                "dueAfter",
            ),
        )
        limit = self._bounded_limit(arguments, "limit")
        if limit is not None:
            params["limit"] = limit
        offset = optional_int(arguments, "offset", minimum=0)
        if offset is not None:
            params["offset"] = offset
        return json_result(
            await self.host.get_json("/api/operations/work-items", params=params)
        )

    async def _get_work_item(self, arguments: dict[str, Any]) -> CallToolResult:
        work_item_id = require_str(arguments, "workItemId")
        data = await self.host.get_json(
            f"/api/operations/work-items/{quote_segment(work_item_id)}"
        )
        return json_result(data)

    async def _list_queues(self, arguments: dict[str, Any]) -> CallToolResult:
        params = self._copy_strings(arguments, ("status",))
        limit = self._bounded_limit(arguments, "limit")
        if limit is not None:
            params["limit"] = limit
        offset = optional_int(arguments, "offset", minimum=0)
        if offset is not None:
            params["offset"] = offset
        return json_result(
            await self.host.get_json("/api/operations/queues", params=params)
        )

    async def _get_queue(self, arguments: dict[str, Any]) -> CallToolResult:
        queue_id = require_str(arguments, "queueId")
        data = await self.host.get_json(
            f"/api/operations/queues/{quote_segment(queue_id)}"
        )
        return json_result(data)

    async def _list_calendars(self) -> CallToolResult:
        return json_result(await self.host.get_json("/api/operations/calendars"))

    async def _get_resource_availability(
        self, arguments: dict[str, Any]
    ) -> CallToolResult:
        resource_id = require_str(arguments, "resourceId")
        params: dict[str, Any] = {
            "from": require_str(arguments, "from"),
            "to": require_str(arguments, "to"),
        }
        as_of = optional_str(arguments, "asOf")
        if as_of is not None and as_of.strip():
            params["asOf"] = as_of.strip()
        data = await self.host.get_json(
            f"/api/operations/resources/{quote_segment(resource_id)}/availability",
            params=params,
        )
        return json_result(data)

    async def _list_events(self, arguments: dict[str, Any]) -> CallToolResult:
        params = self._copy_strings(
            arguments,
            (
                "type",
                "subjectType",
                "subjectId",
                "source",
                "occurredAfter",
                "occurredBefore",
                "cursor",
            ),
        )
        limit = self._bounded_limit(arguments, "limit")
        if limit is not None:
            params["limit"] = limit
        return json_result(
            await self.host.get_json("/api/operations/events", params=params)
        )

    async def _create_work_item(
        self, ctx: Any, params: Any, arguments: dict[str, Any]
    ) -> CallToolResult | InputRequiredResult:
        payload = self._copy_strings(
            arguments,
            (
                "title",
                "kind",
                "description",
                "priority",
                "operationId",
                "queueId",
                "dueAt",
            ),
        )
        title = require_str(arguments, "title")
        payload["title"] = title
        for name in ("completionCriteria", "dependsOnWorkItemIds"):
            values = self._optional_string_list(arguments, name)
            if values is not None:
                payload[name] = values

        async def execute(state: ConfirmationState) -> CallToolResult:
            data = await self.host.post_json(
                "/api/operations/work-items",
                payload,
                idempotency_key=state.idempotency_key,
            )
            return json_result(data)

        return await self._confirmed(
            ctx,
            params,
            action="create_work_item",
            arguments=payload,
            execute=execute,
        )

    async def _update_work_item(
        self, ctx: Any, params: Any, arguments: dict[str, Any]
    ) -> CallToolResult | InputRequiredResult:
        work_item_id = require_str(arguments, "workItemId")
        payload = self._copy_strings(
            arguments,
            (
                "title",
                "kind",
                "description",
                "priority",
                "queueId",
                "dueAt",
            ),
        )
        for name in ("completionCriteria", "dependsOnWorkItemIds"):
            values = self._optional_string_list(arguments, name)
            if values is not None:
                payload[name] = values
        expected_version = optional_int(arguments, "expectedVersion", minimum=1)
        if expected_version is not None:
            payload["expectedVersion"] = expected_version
        if not payload:
            raise ToolArgumentError("At least one field to update is required.")
        normalised = {"workItemId": work_item_id, **payload}

        async def execute(state: ConfirmationState) -> CallToolResult:
            del state
            data = await self.host.patch_json(
                f"/api/operations/work-items/{quote_segment(work_item_id)}",
                payload,
            )
            return json_result(data)

        return await self._confirmed(
            ctx,
            params,
            action="update_work_item",
            arguments=normalised,
            execute=execute,
        )

    async def _request_reservation(
        self, ctx: Any, params: Any, arguments: dict[str, Any]
    ) -> CallToolResult | InputRequiredResult:
        payload = {
            "resourceId": require_str(arguments, "resourceId"),
            "startAt": require_str(arguments, "startAt"),
            "endAt": require_str(arguments, "endAt"),
        }
        payload.update(
            self._copy_strings(
                arguments, ("operationId", "commitmentId", "workItemId")
            )
        )
        quantity = optional_int(arguments, "quantity", minimum=1)
        if quantity is not None:
            if quantity > 100000:
                raise ToolArgumentError("'quantity' must be at most 100000.")
            payload["quantity"] = quantity
        hold_minutes = optional_int(arguments, "holdMinutes", minimum=1)
        if hold_minutes is not None:
            if hold_minutes > 1440:
                raise ToolArgumentError("'holdMinutes' must be at most 1440.")
            payload["holdMinutes"] = hold_minutes

        async def execute(state: ConfirmationState) -> CallToolResult:
            data = await self.host.post_json(
                "/api/operations/reservations",
                payload,
                idempotency_key=state.idempotency_key,
            )
            return json_result(data)

        return await self._confirmed(
            ctx,
            params,
            action="request_reservation",
            arguments=payload,
            execute=execute,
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
