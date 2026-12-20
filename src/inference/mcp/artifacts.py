"""Artifact identity translation and content helpers for the MCP gateway."""

from __future__ import annotations

import base64
from dataclasses import dataclass
from typing import Any

from mcp_types import BlobResourceContents, EmbeddedResource, TextContent, TextResourceContents

from .errors import json_payload
from .host import HostClient, HostError
from .uri import artifact_uri, quote_segment

ARTIFACT_TOO_LARGE_MESSAGE = (
    "The artifact content is over the configured limit. "
    "Its metadata is returned instead; download the content in StoryForge."
)
ARTIFACT_TOO_LARGE_RESOURCE_MESSAGE = "The artifact content is over the configured limit."


def is_text_media_type(media_type: str) -> bool:
    normalized = media_type.split(";", 1)[0].strip().lower()
    return (
        normalized.startswith("text/")
        or normalized == "application/json"
        or normalized.endswith("+json")
    )


def artifact_blocks(
    uri: str,
    metadata: dict[str, Any],
    content: bytes,
    media_type: str,
) -> list[TextContent | EmbeddedResource]:
    blocks: list[TextContent | EmbeddedResource] = [
        TextContent(type="text", text=json_payload(metadata))
    ]
    if is_text_media_type(media_type):
        try:
            text = content.decode("utf-8")
        except UnicodeDecodeError:
            text = None
        if text is not None:
            blocks.append(TextContent(type="text", text=text))
            return blocks
    blocks.append(
        EmbeddedResource(
            type="resource",
            resource=BlobResourceContents(
                uri=uri,
                mimeType=media_type,
                blob=base64.b64encode(content).decode("ascii"),
            ),
        )
    )
    return blocks


def artifact_resource_contents(
    uri: str,
    content: bytes,
    media_type: str,
) -> TextResourceContents | BlobResourceContents:
    if is_text_media_type(media_type):
        try:
            text = content.decode("utf-8")
        except UnicodeDecodeError:
            text = None
        if text is not None:
            return TextResourceContents(uri=uri, mimeType=media_type, text=text)
    return BlobResourceContents(
        uri=uri,
        mimeType=media_type,
        blob=base64.b64encode(content).decode("ascii"),
    )



class ArtifactTooLargeError(Exception):
    """Raised when artifact metadata shows or content exceeds the cap."""

    def __init__(self, metadata: dict[str, Any]) -> None:
        self.metadata = metadata
        super().__init__(ARTIFACT_TOO_LARGE_MESSAGE)


@dataclass(frozen=True)
class ArtifactContent:
    metadata: dict[str, Any]
    content: bytes
    media_type: str
    uri: str


class ArtifactAdapter:
    """Bridge host run artifact ids to project artifact family ids."""

    def __init__(self, host: HostClient, *, max_bytes: int) -> None:
        self.host = host
        self.max_bytes = max_bytes

    async def project_artifact_versions(self, project_id: str) -> list[dict[str, Any]]:
        """List project artifact versions so run artifacts map to family ids."""
        versions: list[dict[str, Any]] = []
        offset = 0
        while True:
            data = await self.host.get_json(
                f"/api/projects/{quote_segment(project_id)}/artifacts",
                params={"limit": 500, "offset": offset},
            )
            if not isinstance(data, dict) or not isinstance(data.get("families"), list):
                raise HostError(
                    "host_invalid_response",
                    "The StoryForge host returned invalid project artifact data.",
                )
            page_versions = 0
            for family in data["families"]:
                if not isinstance(family, dict):
                    continue
                family_id = family.get("artifactId")
                items = family.get("versions")
                if not isinstance(family_id, str) or not isinstance(items, list):
                    continue
                for item in items:
                    if not isinstance(item, dict):
                        continue
                    entry = dict(item)
                    entry["familyArtifactId"] = family_id
                    versions.append(entry)
                    page_versions += 1
            if not data.get("hasMore") or page_versions == 0:
                break
            offset += page_versions
        return versions

    @staticmethod
    def _hash_matches(
        versions: list[dict[str, Any]], content_hash: Any
    ) -> list[dict[str, Any]]:
        return [version for version in versions if version.get("contentHash") == content_hash]

    @staticmethod
    def matching_project_artifact(
        run_id: str,
        artifact: dict[str, Any],
        versions: list[dict[str, Any]],
    ) -> dict[str, Any] | None:
        step_id = artifact.get("stepId")
        attempt = artifact.get("attempt")
        content_hash = artifact.get("artifactId")
        candidates = [
            version
            for version in versions
            if version.get("runId") == run_id
            and version.get("stepId") == step_id
            and version.get("attempt") == attempt
        ]
        hash_matches = ArtifactAdapter._hash_matches(candidates, content_hash)
        if len(hash_matches) == 1:
            return hash_matches[0]
        if hash_matches:
            return None
        if len(candidates) == 1 and content_hash in {
            candidates[0].get("artifactId"),
            candidates[0].get("familyArtifactId"),
        }:
            return candidates[0]
        return None

    async def list_run_artifacts(self, run_id: str) -> list[dict[str, Any]]:
        run = await self.host.get_json(f"/api/runs/{quote_segment(run_id)}")
        if not isinstance(run, dict) or not isinstance(run.get("projectId"), str):
            raise HostError(
                "host_invalid_response",
                "The StoryForge host returned run data without a project identifier.",
            )
        project_id = run["projectId"]
        data = await self.host.get_json(
            f"/api/runs/{quote_segment(run_id)}/artifacts",
            params={"projectId": project_id},
        )
        if not isinstance(data, list):
            raise HostError(
                "host_invalid_response",
                "The StoryForge host returned invalid run artifact data.",
            )
        versions = await self.project_artifact_versions(project_id)
        normalised: list[dict[str, Any]] = []
        for item in data:
            if not isinstance(item, dict):
                raise HostError(
                    "host_invalid_response",
                    "The StoryForge host returned an invalid run artifact entry.",
                )
            artifact = dict(item)
            match = self.matching_project_artifact(run_id, artifact, versions)
            if match is not None:
                artifact["contentHash"] = item.get("artifactId")
                family_id = match.get("familyArtifactId")
                version = match.get("version")
                if isinstance(family_id, str):
                    artifact["artifactId"] = family_id
                if isinstance(version, int):
                    artifact["version"] = version
            normalised.append(artifact)
        return normalised

    async def artifact_metadata(
        self, project_id: str, artifact_id: str, version: int
    ) -> dict[str, Any]:
        data = await self.host.get_json(
            f"/api/artifacts/{quote_segment(artifact_id)}/versions/{version}",
            params={"projectId": project_id},
        )
        if not isinstance(data, dict):
            raise HostError(
                "host_invalid_response",
                "The StoryForge host returned invalid artifact metadata.",
            )
        return data

    async def resolve_artifact(
        self, project_id: str, artifact_id: str, version: int
    ) -> tuple[dict[str, Any], str, int]:
        try:
            metadata = await self.artifact_metadata(project_id, artifact_id, version)
            return metadata, artifact_id, version
        except HostError as exc:
            if exc.code != "not_found":
                raise
            versions = await self.project_artifact_versions(project_id)
            same_version = [
                item
                for item in versions
                if item.get("version") == version
                and isinstance(item.get("artifactId"), str)
            ]
            matches = self._hash_matches(same_version, artifact_id)
            if len(matches) > 1:
                raise HostError(
                    "conflict",
                    "The artifact content hash matches more than one project artifact; "
                    "use the project artifact identifier and version.",
                    status=409,
                ) from None
            if not matches:
                raise
            resolved_id = matches[0]["artifactId"]
            metadata = await self.artifact_metadata(project_id, resolved_id, version)
            return metadata, resolved_id, version

    async def read_artifact(
        self, project_id: str, artifact_id: str, version: int
    ) -> ArtifactContent:
        metadata, resolved_id, resolved_version = await self.resolve_artifact(
            project_id, artifact_id, version
        )
        byte_length = metadata.get("byteLength")
        if isinstance(byte_length, int) and byte_length > self.max_bytes:
            raise ArtifactTooLargeError(metadata)
        try:
            content, media_type = await self.host.get_artifact_content(
                project_id,
                resolved_id,
                resolved_version,
                max_bytes=self.max_bytes,
            )
        except HostError as exc:
            if exc.code == "artifact_too_large":
                raise ArtifactTooLargeError(metadata) from None
            raise
        return ArtifactContent(
            metadata=metadata,
            content=content,
            media_type=media_type,
            uri=artifact_uri(project_id, resolved_id, resolved_version),
        )


__all__ = [
    "ARTIFACT_TOO_LARGE_MESSAGE",
    "ARTIFACT_TOO_LARGE_RESOURCE_MESSAGE",
    "ArtifactAdapter",
    "ArtifactContent",
    "ArtifactTooLargeError",
    "artifact_blocks",
    "artifact_resource_contents",
    "is_text_media_type",
]
