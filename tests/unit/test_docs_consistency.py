"""Documentation must match the implemented authentication and milestones.

The inference service gained opt-in Bearer API-key authentication and the .NET
client sends a configured token, but the docs kept saying neither had any
authentication. Two separate milestones also carried the M8 label, so prose
could not tell them apart.
"""

from __future__ import annotations

import re
from collections.abc import Iterator
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DOCS = (
    ROOT / "README.md",
    ROOT / "dotnet" / "README.md",
    *sorted((ROOT / "docs").glob("*.md")),
)
TOOLS = ROOT / "docs" / "m8-tools-and-distribution-summary.md"
SECURITY = ROOT / "docs" / "m8-security-and-runtime-configuration-summary.md"

STALE = re.compile(
    r"\b(?:has|have|had) no auth(?:entication)?\b"
    r"|\b(?:with|offers?|provides?) no authentication\b"
    r"|\bthere is no authentication\b"
    r"|\bthe client has none\b"
    r"|\bwithout authentication\b",
    re.IGNORECASE,
)
# The only true "without authentication" predicates: the bind and remote-client
# refusals, the mock harness, and the local review UI.
ALLOWED = re.compile(
    r"mock harness|refused without authentication|bind without authentication"
    r"|review UI|page has no authentication|workflow API has no authentication",
    re.IGNORECASE,
)


def _matches() -> Iterator[tuple[Path, int, str]]:
    for path in DOCS:
        lines = path.read_text(encoding="utf-8").splitlines()
        for number, line in enumerate(lines, start=1):
            if STALE.search(line):
                yield path, number, line


def test_docs_describe_the_authentication_that_exists() -> None:
    stale: list[str] = []
    allowed: list[str] = []
    for path, number, line in _matches():
        entry = f"{path.relative_to(ROOT).as_posix()}:{number}: {line.strip()}"
        (allowed if ALLOWED.search(line) else stale).append(entry)

    assert stale == []
    # Pin the exceptions by location so the allowlist cannot quietly grow.
    assert [entry.split(":")[0] for entry in allowed] == [
        "README.md",
        "dotnet/README.md",
        "dotnet/README.md",
        "docs/inference-service.md",
        "docs/m7-packaging-and-interface-summary.md",
    ], "\n".join(allowed)


def test_the_required_rule_matches_the_loader() -> None:
    text = (ROOT / "docs" / "inference-service.md").read_text(encoding="utf-8")

    # The old exemption described a rule the loader now refuses: a setting the
    # adapter's settings model owns cannot carry a meaningful `required` flag.
    assert "settings group holds counts as supplied" not in text
    assert "any name the adapter's settings model owns" in text
    assert "for example `verify_tls`" in text


def test_the_two_m8_milestones_are_numbered() -> None:
    assert "milestone #8" in TOOLS.read_text(encoding="utf-8").splitlines()[0]
    assert "milestone #9" in SECURITY.read_text(encoding="utf-8").splitlines()[0]

    readme = (ROOT / "README.md").read_text(encoding="utf-8")
    assert "milestone #8, closed" in readme
    assert readme.index("m8-tools-and-distribution-summary.md") < readme.index(
        "m8-security-and-runtime-configuration-summary.md"
    )
