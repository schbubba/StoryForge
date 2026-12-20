"""StoryForge MCP resource URI builders."""

from __future__ import annotations

from urllib.parse import quote

RESOURCE_SCHEME = "storyforge"


def quote_segment(value: str) -> str:
    return quote(value, safe="")


def workflow_uri(workflow_id: str, version: str) -> str:
    return f"{RESOURCE_SCHEME}://workflows/{quote_segment(workflow_id)}/{quote_segment(version)}"


def artifact_uri(project_id: str, artifact_id: str, version: int) -> str:
    return (
        f"{RESOURCE_SCHEME}://projects/{quote_segment(project_id)}/artifacts/"
        f"{quote_segment(artifact_id)}/versions/{version}"
    )
