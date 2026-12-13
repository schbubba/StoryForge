"""Byte storage for workflow steps.

A step never returns media bytes through the run contract. It writes the file
here once and returns an artifact reference: id, hash, media type, byte length
and a path relative to the store root.
"""

from __future__ import annotations

import hashlib
import json
import os
import re
from datetime import UTC, datetime
from pathlib import Path

from pydantic import BaseModel, Field

#: Generated ids are content hashes; a caller-supplied id must be a safe name.
_ID_PATTERN = re.compile(r"^[0-9a-f]{64}$")

_EXTENSIONS = {
    "image/png": ".png",
    "image/jpeg": ".jpg",
    "image/webp": ".webp",
    "audio/wav": ".wav",
    "audio/x-wav": ".wav",
    "audio/mpeg": ".mp3",
    "audio/flac": ".flac",
    "audio/ogg": ".ogg",
    "video/mp4": ".mp4",
    "video/webm": ".webm",
    "text/plain": ".txt",
    "application/json": ".json",
    "application/zip": ".zip",
}


class ArtifactError(Exception):
    """A stored artifact is missing or cannot be read."""


class ArtifactReference(BaseModel):
    """The identity and location of one stored file."""

    artifact_id: str
    sha256: str = Field(pattern=r"^[0-9a-f]{64}$")
    media_type: str
    path: str
    byte_length: int = Field(gt=0)


class WorkflowArtifactStore:
    """A content-addressed directory of artifacts and their manifests."""

    def __init__(self, root: str | Path) -> None:
        self.root = Path(root).expanduser()
        self._ready = False

    def _ensure(self) -> None:
        if not self._ready:
            self.root.mkdir(parents=True, exist_ok=True)
            self._ready = True

    def put_bytes(
        self,
        data: bytes,
        media_type: str,
        *,
        artifact_id: str | None = None,
    ) -> ArtifactReference:
        """Write one file and return its reference, reusing equal content."""
        if not data:
            raise ArtifactError("An artifact must contain at least one byte")
        media_type = media_type.strip().lower()
        if not media_type or "/" not in media_type:
            raise ArtifactError(f"Unsupported media type '{media_type}'")
        self._ensure()

        sha256 = hashlib.sha256(data).hexdigest()
        identifier = artifact_id or sha256
        if artifact_id is not None and not _ID_PATTERN.fullmatch(artifact_id):
            raise ArtifactError("An artifact id must be a 64-character hex hash")

        extension = _EXTENSIONS.get(media_type, ".bin")
        file_name = f"{sha256}{extension}"
        # A JSON file would share its content path with its own artifact
        # manifest (both "<hash>.json"), so keep the content beside it.
        if file_name == f"{identifier}.json":
            file_name = f"{sha256}.data{extension}"
        target = self.root / file_name
        if not target.exists():
            temporary = target.with_suffix(target.suffix + ".tmp")
            temporary.write_bytes(data)
            os.replace(temporary, target)

        manifest = {
            "artifactId": identifier,
            "sha256": sha256,
            "mediaType": media_type,
            "byteLength": len(data),
            "fileName": file_name,
            "createdAt": datetime.now(UTC).isoformat(),
        }
        (self.root / f"{identifier}.json").write_text(
            json.dumps(manifest, indent=2), encoding="utf-8"
        )
        return ArtifactReference(
            artifact_id=identifier,
            sha256=sha256,
            media_type=media_type,
            path=file_name,
            byte_length=len(data),
        )

    def put_text(self, text: str, *, artifact_id: str | None = None) -> ArtifactReference:
        """Write UTF-8 text as ``text/plain``."""
        return self.put_bytes(
            text.encode("utf-8"), "text/plain", artifact_id=artifact_id
        )

    def get(self, artifact_id: str) -> ArtifactReference:
        """Read one manifest, refusing anything that is not a generated id."""
        if not _ID_PATTERN.fullmatch(artifact_id):
            raise ArtifactError("An artifact id must be a 64-character hex hash")
        manifest_path = self.root / f"{artifact_id}.json"
        try:
            manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        except FileNotFoundError as exc:
            raise ArtifactError(f"Artifact '{artifact_id}' was not found") from exc
        except (OSError, ValueError) as exc:
            raise ArtifactError(f"Artifact '{artifact_id}' cannot be read") from exc
        return ArtifactReference(
            artifact_id=manifest["artifactId"],
            sha256=manifest["sha256"],
            media_type=manifest["mediaType"],
            path=manifest["fileName"],
            byte_length=manifest["byteLength"],
        )

    def path_for(self, artifact_id: str) -> Path:
        """The absolute file path, proven to stay inside the store root."""
        reference = self.get(artifact_id)
        path = (self.root / reference.path).resolve()
        root = self.root.resolve()
        if not path.is_relative_to(root):
            raise ArtifactError(f"Artifact '{artifact_id}' resolves outside the store")
        if not path.is_file():
            raise ArtifactError(f"Artifact '{artifact_id}' file is missing")
        return path


__all__ = [
    "ArtifactError",
    "ArtifactReference",
    "WorkflowArtifactStore",
]
