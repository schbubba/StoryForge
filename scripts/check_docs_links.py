"""Check relative links and heading anchors in repository Markdown docs.

    python scripts/check_docs_links.py

This is the lightweight documentation link gate for the Python tests and the
Ruff CI job. External URLs are out of scope; relative paths must resolve to a
file or directory in the checkout and ``#fragment`` targets must match a
Markdown heading in the target file (GitHub slug rules, duplicate suffixes
included). Links inside fenced code blocks and inline code spans are ignored.
"""

from __future__ import annotations

import re
import sys
from collections.abc import Iterator
from pathlib import Path
from urllib.parse import unquote

ROOT = Path(__file__).resolve().parents[1]

FENCE = re.compile(r"^\s*(```|~~~)")
HEADING = re.compile(r"^(#{1,6})\s+(.*?)\s*#*\s*$")
INLINE_CODE = re.compile(r"`[^`\n]*`")
LINK = re.compile(r"!?\[[^\]]*\]\(([^)\s]+)(?:\s+\"[^\"]*\")?\)")
SCHEME = re.compile(r"^[a-zA-Z][a-zA-Z0-9+.-]*:")
ANGLE_WRAP = re.compile(r"^<(.+)>$")


def _markdown_files(root: Path) -> list[Path]:
    files: set[Path] = set()
    for name in ("README.md", "CONTRIBUTING.md", "AGENTS.md", "CHANGELOG.md"):
        path = root / name
        if path.is_file():
            files.add(path)
    for pattern in (
        "docs/**/*.md",
        "workflows/**/*.md",
        "archive/workflows/**/*.md",
        "integrations/**/*.md",
    ):
        files.update(path for path in root.glob(pattern) if path.is_file())
    for extra in ("dotnet/README.md", "ui/README.md"):
        path = root / extra
        if path.is_file():
            files.add(path)
    return sorted(files)


def _lines_without_code(text: str) -> Iterator[tuple[int, str]]:
    in_fence = False
    for number, line in enumerate(text.splitlines(), start=1):
        if FENCE.match(line):
            in_fence = not in_fence
            continue
        if in_fence:
            continue
        yield number, INLINE_CODE.sub("", line)


def github_slug(heading: str) -> str:
    """Turn a Markdown heading into the GitHub anchor slug."""
    text = heading.strip()
    text = re.sub(r"\[([^\]]+)\]\([^)]*\)", r"\1", text)
    text = text.replace("`", "")
    text = text.lower()
    text = re.sub(r"[^\w\s-]", "", text, flags=re.UNICODE)
    text = re.sub(r"\s", "-", text)
    return text


def anchors(text: str) -> set[str]:
    seen: dict[str, int] = {}
    result: set[str] = set()
    for _, line in _lines_without_code(text):
        match = HEADING.match(line)
        if match is None:
            continue
        slug = github_slug(match.group(2))
        count = seen.get(slug, 0)
        seen[slug] = count + 1
        result.add(slug if count == 0 else f"{slug}-{count}")
    return result


def check_file(root: Path, path: Path) -> list[str]:
    problems: list[str] = []
    text = path.read_text(encoding="utf-8")
    relative = path.relative_to(root).as_posix()
    for number, line in _lines_without_code(text):
        for raw in LINK.findall(line):
            target = raw.strip()
            angle = ANGLE_WRAP.match(target)
            if angle:
                target = angle.group(1)
            if not target or SCHEME.match(target) or target.startswith("//"):
                continue
            target = unquote(target)
            path_part, _, fragment = target.partition("#")
            if path_part:
                if path_part.startswith("/"):
                    resolved = (root / path_part.lstrip("/")).resolve()
                else:
                    resolved = (path.parent / path_part).resolve()
                try:
                    resolved.relative_to(root.resolve())
                except ValueError:
                    problems.append(
                        f"{relative}:{number}: {raw} leaves the repository"
                    )
                    continue
                if not resolved.exists():
                    problems.append(
                        f"{relative}:{number}: {raw} does not exist"
                    )
                    continue
                target_file: Path | None = resolved
            else:
                target_file = path
            if fragment and target_file is not None and target_file.suffix == ".md":
                if target_file.is_file():
                    target_text = target_file.read_text(encoding="utf-8")
                    expected = unquote(fragment)
                    if expected not in anchors(target_text):
                        problems.append(
                            f"{relative}:{number}: {raw} has no heading anchor "
                            f"'{expected}' in {target_file.relative_to(root).as_posix()}"
                        )
    return problems


def check_repository(root: Path = ROOT) -> list[str]:
    problems: list[str] = []
    for path in _markdown_files(root):
        problems.extend(check_file(root, path))
    return problems


def main() -> int:
    problems = check_repository()
    if problems:
        for problem in problems:
            print(problem)
        print(f"{len(problems)} documentation link problem(s).", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
