"""MCP tool catalog exposed by the StoryForge stdio gateway."""

from __future__ import annotations

from typing import Any

from mcp_types import Tool, ToolAnnotations

TOOL_NAMES = (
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
)


def _object_schema(
    properties: dict[str, Any],
    required: tuple[str, ...] = (),
) -> dict[str, Any]:
    schema: dict[str, Any] = {
        "type": "object",
        "properties": properties,
        "additionalProperties": False,
    }
    if required:
        schema["required"] = list(required)
    return schema


def _string_property(description: str) -> dict[str, Any]:
    return {"type": "string", "description": description}


def _optional_integer(
    description: str, *, minimum: int, maximum: int | None = None
) -> dict[str, Any]:
    schema: dict[str, Any] = {
        "type": "integer",
        "minimum": minimum,
        "description": description,
    }
    if maximum is not None:
        schema["maximum"] = maximum
    return schema


def _optional_string_list(description: str) -> dict[str, Any]:
    return {
        "type": "array",
        "items": {"type": "string"},
        "maxItems": 50,
        "description": description,
    }


def _read_annotations() -> ToolAnnotations:
    return ToolAnnotations(
        readOnlyHint=True,
        destructiveHint=False,
        idempotentHint=True,
        openWorldHint=False,
    )


def _write_annotations(
    *, destructive: bool = False, idempotent: bool = False
) -> ToolAnnotations:
    return ToolAnnotations(
        readOnlyHint=False,
        destructiveHint=destructive,
        idempotentHint=idempotent,
        openWorldHint=False,
    )


def _workflow_tools() -> list[Tool]:
    return [
        Tool(
            name="list_workflows",
            description="List workflow packages published on the StoryForge host.",
            inputSchema=_object_schema({}),
            annotations=ToolAnnotations(
                readOnlyHint=True,
                destructiveHint=False,
                idempotentHint=True,
                openWorldHint=False,
            ),
        ),
        Tool(
            name="get_workflow",
            description=("Get one workflow version, including its inputSchema and outputSchema."),
            inputSchema=_object_schema(
                {
                    "workflowId": _string_property("Workflow package identifier."),
                    "version": _string_property("Workflow package version."),
                },
                ("workflowId", "version"),
            ),
            annotations=ToolAnnotations(
                readOnlyHint=True,
                destructiveHint=False,
                idempotentHint=True,
                openWorldHint=False,
            ),
        ),
    ]


def _project_tools() -> list[Tool]:
    return [
        Tool(
            name="list_projects",
            description="List StoryForge projects visible to the caller.",
            inputSchema=_object_schema(
                {
                    "includeArchived": {
                        "type": "boolean",
                        "description": "Include archived projects when true.",
                    },
                    "limit": _optional_integer("Maximum projects to return.", minimum=1),
                    "offset": _optional_integer("Projects to skip.", minimum=0),
                }
            ),
            annotations=ToolAnnotations(
                readOnlyHint=True,
                destructiveHint=False,
                idempotentHint=True,
                openWorldHint=False,
            ),
        ),
        Tool(
            name="get_project",
            description="Get one StoryForge project.",
            inputSchema=_object_schema(
                {"projectId": _string_property("Project identifier.")},
                ("projectId",),
            ),
            annotations=ToolAnnotations(
                readOnlyHint=True,
                destructiveHint=False,
                idempotentHint=True,
                openWorldHint=False,
            ),
        ),
    ]


def _run_tools() -> list[Tool]:
    return [
        Tool(
            name="list_runs",
            description="List workflow runs, optionally filtered.",
            inputSchema=_object_schema(
                {
                    "projectId": _string_property("Filter by project identifier."),
                    "status": _string_property("Filter by run status."),
                    "workflowId": _string_property("Filter by workflow identifier."),
                    "workflowVersion": _string_property("Filter by workflow version."),
                    "limit": _optional_integer("Maximum runs to return.", minimum=1),
                    "offset": _optional_integer("Runs to skip.", minimum=0),
                }
            ),
            annotations=ToolAnnotations(
                readOnlyHint=True,
                destructiveHint=False,
                idempotentHint=True,
                openWorldHint=False,
            ),
        ),
        Tool(
            name="get_run",
            description="Get run status, inputs, outputs and pending approval state.",
            inputSchema=_object_schema(
                {"runId": _string_property("Run identifier.")},
                ("runId",),
            ),
            annotations=ToolAnnotations(
                readOnlyHint=True,
                destructiveHint=False,
                idempotentHint=True,
                openWorldHint=False,
            ),
        ),
        Tool(
            name="create_project",
            description="Create a StoryForge project. Uses an idempotency key.",
            inputSchema=_object_schema(
                {
                    "name": _string_property("Project name."),
                    "description": {
                        "type": ["string", "null"],
                        "description": "Optional project description.",
                    },
                },
                ("name",),
            ),
            annotations=ToolAnnotations(
                readOnlyHint=False,
                destructiveHint=False,
                idempotentHint=False,
                openWorldHint=False,
            ),
        ),
        Tool(
            name="start_run",
            description=(
                "Start a workflow run. Requires explicit user confirmation before "
                "the host request is sent."
            ),
            inputSchema=_object_schema(
                {
                    "workflowId": _string_property("Workflow package identifier."),
                    "version": _string_property("Workflow package version."),
                    "projectId": _string_property("Project identifier."),
                    "inputs": {
                        "type": "object",
                        "additionalProperties": True,
                        "description": ("Workflow inputs object. See the workflow inputSchema."),
                    },
                },
                ("workflowId", "version", "projectId"),
            ),
            annotations=ToolAnnotations(
                readOnlyHint=False,
                destructiveHint=False,
                idempotentHint=False,
                openWorldHint=False,
            ),
        ),
        Tool(
            name="cancel_run",
            description=(
                "Cancel a run. Requires explicit user confirmation before the host request is sent."
            ),
            inputSchema=_object_schema(
                {"runId": _string_property("Run identifier.")},
                ("runId",),
            ),
            annotations=ToolAnnotations(
                readOnlyHint=False,
                destructiveHint=True,
                idempotentHint=True,
                openWorldHint=False,
            ),
        ),
    ]


def _artifact_tools() -> list[Tool]:
    return [
        Tool(
            name="list_run_artifacts",
            description="List artifact metadata for a run's project.",
            inputSchema=_object_schema(
                {"runId": _string_property("Run identifier.")},
                ("runId",),
            ),
            annotations=ToolAnnotations(
                readOnlyHint=True,
                destructiveHint=False,
                idempotentHint=True,
                openWorldHint=False,
            ),
        ),
        Tool(
            name="get_artifact",
            description=(
                "Get artifact metadata and content. Text and JSON become text; binary "
                "becomes base64 data. Content over the configured cap returns metadata "
                "and an error."
            ),
            inputSchema=_object_schema(
                {
                    "projectId": _string_property("Project identifier."),
                    "artifactId": _string_property("Artifact identifier."),
                    "version": _optional_integer("Artifact version.", minimum=1),
                },
                ("projectId", "artifactId", "version"),
            ),
            annotations=ToolAnnotations(
                readOnlyHint=True,
                destructiveHint=False,
                idempotentHint=True,
                openWorldHint=False,
            ),
        ),
    ]


def _operations_read_tools() -> list[Tool]:
    return [
        Tool(
            name="list_operations",
            description="List operations in the active organization, optionally filtered.",
            inputSchema=_object_schema(
                {
                    "state": _string_property("Filter by operation state."),
                    "operationTypeKey": _string_property("Filter by operation type key."),
                    "limit": _optional_integer(
                        "Maximum operations to return.", minimum=1, maximum=100
                    ),
                    "offset": _optional_integer("Operations to skip.", minimum=0),
                }
            ),
            annotations=_read_annotations(),
        ),
        Tool(
            name="get_operation",
            description="Get one operation in the active organization.",
            inputSchema=_object_schema(
                {"operationId": _string_property("Operation identifier.")},
                ("operationId",),
            ),
            annotations=_read_annotations(),
        ),
        Tool(
            name="list_work_items",
            description="List work items in the active organization, optionally filtered.",
            inputSchema=_object_schema(
                {
                    "queueId": _string_property("Filter by queue identifier."),
                    "assigneeType": _string_property("Filter by assignee type."),
                    "assigneeId": _string_property("Filter by assignee identifier."),
                    "status": _string_property("Filter by work item status."),
                    "operationId": _string_property("Filter by operation identifier."),
                    "dueBefore": _string_property(
                        "Filter to items due before this ISO 8601 timestamp."
                    ),
                    "dueAfter": _string_property(
                        "Filter to items due after this ISO 8601 timestamp."
                    ),
                    "limit": _optional_integer(
                        "Maximum work items to return.", minimum=1, maximum=100
                    ),
                    "offset": _optional_integer("Work items to skip.", minimum=0),
                }
            ),
            annotations=_read_annotations(),
        ),
        Tool(
            name="get_work_item",
            description="Get one work item in the active organization.",
            inputSchema=_object_schema(
                {"workItemId": _string_property("Work item identifier.")},
                ("workItemId",),
            ),
            annotations=_read_annotations(),
        ),
    ]


def _queue_tools() -> list[Tool]:
    return [
        Tool(
            name="list_queues",
            description="List queues in the active organization.",
            inputSchema=_object_schema(
                {
                    "status": _string_property("Filter by queue status."),
                    "limit": _optional_integer(
                        "Maximum queues to return.", minimum=1, maximum=100
                    ),
                    "offset": _optional_integer("Queues to skip.", minimum=0),
                }
            ),
            annotations=_read_annotations(),
        ),
        Tool(
            name="get_queue",
            description="Get one queue in the active organization.",
            inputSchema=_object_schema(
                {"queueId": _string_property("Queue identifier.")},
                ("queueId",),
            ),
            annotations=_read_annotations(),
        ),
        Tool(
            name="list_calendars",
            description="List business calendars in the active organization.",
            inputSchema=_object_schema({}),
            annotations=_read_annotations(),
        ),
    ]


def _event_resource_tools() -> list[Tool]:
    return [
        Tool(
            name="get_resource_availability",
            description="Get computed availability for one resource in a bounded time range.",
            inputSchema=_object_schema(
                {
                    "resourceId": _string_property("Resource identifier."),
                    "from": _string_property("Range start as an ISO 8601 timestamp."),
                    "to": _string_property("Range end as an ISO 8601 timestamp."),
                    "asOf": _string_property("Optional ISO 8601 evaluation time."),
                },
                ("resourceId", "from", "to"),
            ),
            annotations=_read_annotations(),
        ),
        Tool(
            name="list_events",
            description="List business events in the active organization.",
            inputSchema=_object_schema(
                {
                    "type": _string_property("Filter by business event type."),
                    "subjectType": _string_property("Filter by subject type."),
                    "subjectId": _string_property("Filter by subject identifier."),
                    "source": _string_property("Filter by event source."),
                    "occurredAfter": _string_property(
                        "Filter to events after this ISO 8601 timestamp."
                    ),
                    "occurredBefore": _string_property(
                        "Filter to events before this ISO 8601 timestamp."
                    ),
                    "cursor": _string_property("Opaque page cursor from a prior list_events call."),
                    "limit": _optional_integer(
                        "Maximum events to return.", minimum=1, maximum=100
                    ),
                }
            ),
            annotations=_read_annotations(),
        ),
    ]


def _operations_write_tools() -> list[Tool]:
    return [
        Tool(
            name="create_work_item",
            description=(
                "Create an operations work item. Requires explicit user confirmation "
                "before the host request is sent."
            ),
            inputSchema=_object_schema(
                {
                    "title": _string_property("Work item title."),
                    "kind": _string_property("Work item kind, such as task."),
                    "description": _string_property("Optional work item description."),
                    "priority": _string_property("Optional priority: low, normal, high or urgent."),
                    "operationId": _string_property("Optional linked operation identifier."),
                    "queueId": _string_property("Optional queue identifier."),
                    "dueAt": _string_property("Optional ISO 8601 due timestamp."),
                    "completionCriteria": _optional_string_list(
                        "Optional completion criteria."
                    ),
                    "dependsOnWorkItemIds": _optional_string_list(
                        "Optional dependency work item ids."
                    ),
                },
                ("title",),
            ),
            annotations=_write_annotations(),
        ),
        Tool(
            name="update_work_item",
            description=(
                "Update an operations work item. Requires explicit user confirmation "
                "before the host request is sent."
            ),
            inputSchema=_object_schema(
                {
                    "workItemId": _string_property("Work item identifier."),
                    "title": _string_property("New title."),
                    "kind": _string_property("New work item kind."),
                    "description": _string_property("New description."),
                    "priority": _string_property("New priority."),
                    "queueId": _string_property("New queue identifier."),
                    "dueAt": _string_property("New ISO 8601 due timestamp."),
                    "completionCriteria": _optional_string_list(
                        "New completion criteria."
                    ),
                    "dependsOnWorkItemIds": _optional_string_list(
                        "New dependency work item ids."
                    ),
                    "expectedVersion": _optional_integer(
                        "Expected work item version for optimistic concurrency.",
                        minimum=1,
                    ),
                },
                ("workItemId",),
            ),
            annotations=_write_annotations(idempotent=True),
        ),
        Tool(
            name="request_reservation",
            description=(
                "Request a resource reservation hold. Requires explicit user confirmation "
                "before the host request is sent."
            ),
            inputSchema=_object_schema(
                {
                    "resourceId": _string_property("Resource identifier."),
                    "startAt": _string_property("Reservation start as an ISO 8601 timestamp."),
                    "endAt": _string_property("Reservation end as an ISO 8601 timestamp."),
                    "quantity": _optional_integer(
                        "Requested capacity quantity.", minimum=1, maximum=100000
                    ),
                    "operationId": _string_property("Optional linked operation identifier."),
                    "commitmentId": _string_property("Optional linked commitment identifier."),
                    "workItemId": _string_property("Optional linked work item identifier."),
                    "holdMinutes": _optional_integer(
                        "Optional hold duration in minutes.", minimum=1, maximum=1440
                    ),
                },
                ("resourceId", "startAt", "endAt"),
            ),
            annotations=_write_annotations(),
        ),
    ]


def build_tool_definitions() -> list[Tool]:
    """Build the deterministic read/write tool catalog."""
    return [
        *_workflow_tools(),
        *_project_tools(),
        *_run_tools(),
        *_artifact_tools(),
        *_operations_read_tools(),
        *_queue_tools(),
        *_event_resource_tools(),
        *_operations_write_tools(),
    ]
