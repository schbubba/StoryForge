"""Export, bundle and SVG packaging step handlers."""

from __future__ import annotations

import hashlib
import io
import json
import re
import zipfile
from datetime import UTC, datetime
from typing import Any

from .artifacts import ArtifactError
from .contracts import WorkflowStepRequest, WorkflowStepResult
from .step_support import BUNDLE_FILE_NAME, StepContext
from .step_support import artifact_value as _artifact_value
from .step_support import failed as _failed

# ---------------------------------------------------------------------------
# SVG
# ---------------------------------------------------------------------------

_SVG_PREFIX = r"(?:[A-Za-z_][A-Za-z0-9_.-]*:)?"
_SVG_SCRIPT = re.compile(
    rf"<{_SVG_PREFIX}script\b[^>]*>.*?</{_SVG_PREFIX}script\s*>", re.I | re.S
)
_SVG_SCRIPT_TAG = re.compile(rf"<{_SVG_PREFIX}script\b[^>]*>", re.I)
_SVG_LINK = re.compile(rf"<{_SVG_PREFIX}link\b[^>]*>", re.I)
_SVG_FOREIGN_OBJECT = re.compile(
    rf"<{_SVG_PREFIX}foreignObject\b[^>]*(?:/>|>.*?</{_SVG_PREFIX}foreignObject\s*>)",
    re.I | re.S,
)
_SVG_FOREIGN_OBJECT_OPEN = re.compile(
    rf"<{_SVG_PREFIX}foreignObject\b[^>]*>.*?(?=</svg\s*>|$)", re.I | re.S
)
_SVG_RESOURCE = re.compile(
    r"<(use|feImage|image|img)\b[^>]*(?:/>|>.*?</\1\s*>|>)", re.I | re.S
)
_SVG_ANCHOR = re.compile(r"<a\b[^>]*>(.*?)</a\s*>", re.I | re.S)
# A start tag, including quoted values that contain ``>``. The attribute
# scanner below handles malformed separators and removes every ``on*`` name.
_SVG_TAG = re.compile(
    r"""<[A-Za-z][A-Za-z0-9:_.-]*(?:[^<>"']|"[^"]*"|'[^']*')*>""", re.S
)
_SVG_HREF = re.compile(
    r"(?:xlink:)?href\s*=\s*(?:\"([^\"]*)\"|'([^']*)'|([^\s>]+))", re.I
)
_SVG_SRC = re.compile(
    r"\bsrc\s*=\s*(?:\"([^\"]*)\"|'([^']*)'|([^\s>]+))", re.I
)
_SVG_FONT_FACE = re.compile(r"@font-face\s*\{[^}]*\}", re.I | re.S)
_SVG_IMPORT = re.compile(
    r"@import\s+url\([^)]*\)\s*;?|@import\s+(?!url\b)[^;{}<\n]*;?", re.I
)
_SVG_SELF_CLOSING = re.compile(r"<svg\b[^>]*/>", re.I | re.S)
_SVG_URL = re.compile(r"url\(\s*(['\"]?)(.*?)\1\s*\)", re.I | re.S)
_SVG_STYLE_BLOCK = re.compile(
    r"(<style\b[^>]*>)(.*?)(</style\s*>)", re.I | re.S
)
_SVG_STYLE_ATTR = re.compile(r"(style\s*=\s*)(['\"])(.*?)\2", re.I | re.S)
_SVG_FONT_DECL = re.compile(r"(font-family\s*:\s*)([^;}]+)", re.I)
_SVG_FONT_ATTR = re.compile(
    r"(font-family\s*=\s*)(?:\"([^\"]*)\"|'([^']*)'|([^\s>]+))", re.I
)
_GENERIC_FONTS = {"serif", "sans-serif", "monospace", "cursive", "fantasy", "system-ui"}
_SERIF_FONTS = {
    "georgia",
    "times",
    "times new roman",
    "playfair display",
    "garamond",
    "merriweather",
    "book antiqua",
    "palatino",
}


def _is_external_reference(value: str) -> bool:
    """A fragment or data URI is local; every other URL leaves the document."""
    value = value.strip().lower()
    return bool(value) and not value.startswith(("#", "data:"))


def _attribute_value(match: re.Match[str]) -> str:
    """Return the first quoted or unquoted value from the last three groups."""
    for group in match.groups()[-3:]:
        if group is not None:
            return group
    return ""


def _strip_event_attributes(tag: str) -> tuple[str, int]:
    """Remove ``on*`` attributes from one start tag, preserving the rest."""
    name_match = re.match(r"<[A-Za-z][A-Za-z0-9:_.-]*", tag)
    if name_match is None or not tag.endswith(">"):
        return tag, 0
    end = len(tag) - 1
    index = name_match.end()
    pieces = [tag[:index]]
    removed = 0
    while index < end:
        separator_start = index
        while index < end and (tag[index].isspace() or tag[index] == "/"):
            index += 1
        if index >= end:
            pieces.append(tag[separator_start:index])
            break
        attr_start = index
        while index < end and not tag[index].isspace() and tag[index] not in "=/>":
            index += 1
        name = tag[attr_start:index]
        if not name:
            pieces.append(tag[separator_start : attr_start + 1])
            index = attr_start + 1
            continue
        cursor = index
        while cursor < end and tag[cursor].isspace():
            cursor += 1
        if cursor < end and tag[cursor] == "=":
            cursor += 1
            while cursor < end and tag[cursor].isspace():
                cursor += 1
            if cursor < end and tag[cursor] in "\"'":
                quote = tag[cursor]
                cursor += 1
                while cursor < end and tag[cursor] != quote:
                    cursor += 1
                if cursor < end:
                    cursor += 1
            else:
                while cursor < end and not tag[cursor].isspace() and tag[cursor] != ">":
                    cursor += 1
            attr_end = cursor
        else:
            attr_end = index
        if name[:2].lower() == "on" and len(name) > 2:
            removed += 1
        else:
            pieces.append(tag[separator_start:attr_end])
        index = attr_end
    pieces.append(tag[end:])
    return "".join(pieces), removed


def _generic_font_family(value: str) -> str:
    """Pick one generic family for a requested font list."""
    families = [part.strip().strip("'\"").lower() for part in value.split(",")]
    for family in families:
        if family in _GENERIC_FONTS:
            return family
    for family in families:
        if "mono" in family or family in {"courier", "consolas", "courier new"}:
            return "monospace"
        if "sans" in family:
            return "sans-serif"
        if family in _SERIF_FONTS or "serif" in family:
            return "serif"
    return "sans-serif"


def _rewrite_font_family(value: str, notes: list[str]) -> str:
    """Return the generic family and report a change."""
    generic = _generic_font_family(value)
    if value.strip().strip("'\"").lower() != generic:
        notes.append(f"font family '{value.strip()[:80]}' -> {generic}")
    return generic


async def svg_sanitize(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Remove external SVG references and map fonts to generic families."""
    svg = request.inputs.get("svg")
    if (
        not isinstance(svg, str)
        or "<svg" not in svg.lower()
        or (
            "</svg>" not in svg.lower()
            and _SVG_SELF_CLOSING.search(svg) is None
        )
    ):
        return _failed("svg.sanitize needs one complete SVG document.")

    notes: list[str] = []

    def drop_script(match: re.Match[str]) -> str:
        notes.append("removed a script element")
        return ""

    def drop_link(match: re.Match[str]) -> str:
        notes.append("removed a link element")
        return ""

    def drop_foreign_object(match: re.Match[str]) -> str:
        notes.append("removed a foreignObject element")
        return ""

    def drop_event_attributes(match: re.Match[str]) -> str:
        cleaned, count = _strip_event_attributes(match.group(0))
        if count:
            notes.append("removed an inline event handler")
        return cleaned

    def drop_resource(match: re.Match[str]) -> str:
        tag = match.group(0)
        reference = _SVG_HREF.search(tag) or _SVG_SRC.search(tag)
        value = _attribute_value(reference) if reference is not None else ""
        if _is_external_reference(value):
            notes.append(f"removed external {match.group(1)} {value.strip()[:80]}")
            return ""
        return tag

    def drop_anchor(match: re.Match[str]) -> str:
        tag = match.group(0)
        href = _SVG_HREF.search(tag)
        value = _attribute_value(href) if href is not None else ""
        if _is_external_reference(value):
            notes.append(f"removed external link {value.strip()[:80]}")
            return match.group(1)
        return tag

    def drop_font_face(match: re.Match[str]) -> str:
        block = match.group(0)
        if any(
            _is_external_reference(reference.group(2))
            for reference in _SVG_URL.finditer(block)
        ):
            notes.append("removed @font-face with an external font URL")
            return ""
        return block

    def drop_import(match: re.Match[str]) -> str:
        notes.append(f"removed {match.group(0).strip()[:100]}")
        return ""

    def drop_external_url(match: re.Match[str]) -> str:
        value = match.group(2).strip()
        if not _is_external_reference(value):
            return match.group(0)
        notes.append(f"removed external url({value[:80]})")
        return "none"

    def rewrite_declarations(value: str) -> str:
        return _SVG_FONT_DECL.sub(
            lambda match: match.group(1)
            + _rewrite_font_family(match.group(2), notes),
            value,
        )

    def replace_style_block(match: re.Match[str]) -> str:
        return match.group(1) + rewrite_declarations(match.group(2)) + match.group(3)

    def replace_style_attr(match: re.Match[str]) -> str:
        quote = match.group(2)
        value = rewrite_declarations(match.group(3))
        return f"{match.group(1)}{quote}{value}{quote}"

    def replace_attribute_font(match: re.Match[str]) -> str:
        family = _rewrite_font_family(_attribute_value(match), notes)
        return f'{match.group(1)}"{family}"'

    sanitized = _SVG_SCRIPT.sub(drop_script, svg)
    sanitized = _SVG_SCRIPT_TAG.sub(drop_script, sanitized)
    sanitized = _SVG_FOREIGN_OBJECT.sub(drop_foreign_object, sanitized)
    sanitized = _SVG_FOREIGN_OBJECT_OPEN.sub(drop_foreign_object, sanitized)
    sanitized = _SVG_LINK.sub(drop_link, sanitized)
    sanitized = _SVG_RESOURCE.sub(drop_resource, sanitized)
    sanitized = _SVG_ANCHOR.sub(drop_anchor, sanitized)
    sanitized = _SVG_FONT_FACE.sub(drop_font_face, sanitized)
    sanitized = _SVG_IMPORT.sub(drop_import, sanitized)
    sanitized = _SVG_URL.sub(drop_external_url, sanitized)
    sanitized = _SVG_TAG.sub(drop_event_attributes, sanitized)
    sanitized = _SVG_STYLE_BLOCK.sub(replace_style_block, sanitized)
    sanitized = _SVG_STYLE_ATTR.sub(replace_style_attr, sanitized)
    sanitized = _SVG_FONT_ATTR.sub(replace_attribute_font, sanitized)

    return WorkflowStepResult(
        status="succeeded",
        outputs={
            request.output_name: sanitized,
            "replacements": {"items": notes},
        },
        diagnostics=notes,
    )

# ---------------------------------------------------------------------------
# Export
# ---------------------------------------------------------------------------

_SAFE_FILE_NAME = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,119}$")


async def export_package(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Copy the rendered video and write the export manifest beside it."""
    video = request.inputs.get("video")
    if not isinstance(video, dict):
        return _failed("export.package needs a video artifact reference.")
    artifact_id = video.get("artifactId")
    if not isinstance(artifact_id, str) or not artifact_id:
        return _failed("export.package needs a video artifact id.")

    try:
        data = context.artifacts.path_for(artifact_id).read_bytes()
    except ArtifactError as exc:
        return _failed(f"The video artifact cannot be read: {exc}")
    except OSError as exc:
        return _failed(f"The video artifact cannot be read: {exc}")
    if not data:
        return _failed("The video artifact is empty.")

    try:
        video_stored = context.artifacts.put_bytes(data, "video/mp4")
        manifest: dict[str, Any] = {
            "schemaVersion": 1,
            "exportedAt": datetime.now(UTC).isoformat(),
            "workflowId": request.workflow_id,
            "workflowVersion": request.workflow_version,
            "runId": request.run_id,
            "stepId": request.step_id,
            "sourceArtifactId": artifact_id,
            "video": {
                "artifactId": video_stored.artifact_id,
                "sha256": video_stored.sha256,
                "mediaType": video_stored.media_type,
                "byteLength": video_stored.byte_length,
            },
        }
        file_name = request.configuration.get("fileName", "").strip()
        if file_name and _SAFE_FILE_NAME.fullmatch(file_name):
            manifest["fileName"] = file_name
        manifest_stored = context.artifacts.put_bytes(
            json.dumps(manifest, indent=2, ensure_ascii=False).encode("utf-8"),
            "application/json",
        )
    except ArtifactError as exc:
        return _failed(f"The export cannot be stored: {exc}")

    return WorkflowStepResult(
        status="succeeded",
        outputs={
            "video": _artifact_value(video_stored),
            "manifest": _artifact_value(manifest_stored),
        },
    )

# ---------------------------------------------------------------------------
# Bundle
# ---------------------------------------------------------------------------

def _bundle_entries(documents: Any) -> tuple[list[tuple[str, str, str]], str | None]:
    """Collect the named text files a bundle may contain."""
    if not isinstance(documents, dict):
        return [], "bundle.package needs a document set object."
    files = documents.get("files")
    if not isinstance(files, list) or not files:
        return [], "The document set needs a non-empty 'files' array."

    entries: list[tuple[str, str, str]] = []
    seen: set[str] = set()
    for index, item in enumerate(files):
        if not isinstance(item, dict):
            return [], f"Document file {index} is not an object."
        name = str(item.get("name") or "").strip()
        media_type = str(item.get("mediaType") or "text/markdown").strip().lower()
        text = item.get("text")
        if not BUNDLE_FILE_NAME.fullmatch(name):
            return [], (
                f"Document file {index} needs a safe name of letters, digits, "
                "dots, dashes or underscores."
            )
        if name.lower() == "manifest.json":
            return [], "The name 'manifest.json' is reserved for the bundle manifest."
        if name.lower() in seen:
            return [], f"Document name '{name}' is used more than once."
        if "/" not in media_type:
            return [], f"Document '{name}' needs a media type."
        if not isinstance(text, str) or not text.strip():
            return [], f"Document '{name}' has no text."
        seen.add(name.lower())
        entries.append((name, media_type, text))
    return entries, None


async def bundle_package(
    request: WorkflowStepRequest, context: StepContext
) -> WorkflowStepResult:
    """Write named text files, an optional README and cover, and a manifest into one zip."""
    entries, error = _bundle_entries(request.inputs.get("documents"))
    if error is not None:
        return _failed(error)

    names = {name.lower() for name, _, _ in entries}
    readme = request.inputs.get("readme")
    if readme is not None:
        if not isinstance(readme, str) or not readme.strip():
            return _failed("README text must be non-empty when supplied.")
        if "readme.md" in names:
            return _failed("The document set already contains README.md.")
        names.add("readme.md")
        entries.append(("README.md", "text/markdown", readme))

    cover = request.inputs.get("cover")
    if cover is not None:
        if not isinstance(cover, str) or not cover.strip():
            return _failed("Cover markup must be non-empty when supplied.")
        if "cover.svg" in names:
            return _failed("The document set already contains cover.svg.")
        names.add("cover.svg")
        entries.append(("cover.svg", "image/svg+xml", cover))

    manifest_files = [
        {
            "name": name,
            "mediaType": media_type,
            "sha256": hashlib.sha256(text.encode("utf-8")).hexdigest(),
            "byteLength": len(text.encode("utf-8")),
        }
        for name, media_type, text in entries
    ]
    manifest: dict[str, Any] = {
        "schemaVersion": 1,
        "createdAt": datetime.now(UTC).isoformat(),
        "workflowId": request.workflow_id,
        "workflowVersion": request.workflow_version,
        "runId": request.run_id,
        "stepId": request.step_id,
        # Content files only. The manifest itself is not counted.
        "fileCount": len(entries),
        "files": manifest_files,
    }
    file_name = request.configuration.get("fileName", "").strip()
    if file_name:
        if not BUNDLE_FILE_NAME.fullmatch(file_name):
            return _failed("fileName must be a safe archive file name.")
        manifest["fileName"] = file_name

    archive = io.BytesIO()
    try:
        with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED) as bundle:
            for name, _, text in entries:
                bundle.writestr(name, text.encode("utf-8"))
            bundle.writestr(
                "manifest.json",
                json.dumps(manifest, indent=2, ensure_ascii=False).encode("utf-8"),
            )
        stored = context.artifacts.put_bytes(archive.getvalue(), "application/zip")
        manifest_stored = context.artifacts.put_bytes(
            json.dumps(manifest, indent=2, ensure_ascii=False).encode("utf-8"),
            "application/json",
        )
    except ArtifactError as exc:
        return _failed(f"The bundle cannot be stored: {exc}")

    return WorkflowStepResult(
        status="succeeded",
        outputs={
            "bundle": _artifact_value(stored),
            "manifest": _artifact_value(manifest_stored),
        },
    )
