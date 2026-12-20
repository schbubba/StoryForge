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


def _optional_integer(description: str, *, minimum: int) -> dict[str, Any]:
    return {"type": "integer", "minimum": minimum, "description": description}


def build_tool_definitions() -> list[Tool]:
    """Build the deterministic read/write tool catalog."""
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
