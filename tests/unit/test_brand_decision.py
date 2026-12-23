"""Brand retention decision and legacy compatibility guards (#988)."""

from __future__ import annotations

import json
import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DECISION = ROOT / "docs" / "design" / "brand-decision.md"
ALLOWLIST = ROOT / "docs" / "design" / "legacy-brand-identifiers.json"
CHANGED_DOCS = (
    ROOT / "README.md",
    ROOT / "docs" / "install-and-upgrade.md",
    ROOT / "docs" / "design" / "brand-decision.md",
    ROOT / "docs" / "design" / "rebrand-plan.md",
    ROOT / "docs" / "design" / "architecture.md",
    ROOT / "docs" / "design" / "deployment-topologies.md",
    ROOT / "docs" / "research" / "rebrand.md",
    ROOT / "ui" / "README.md",
    ROOT / "ui" / "AGENTS.md",
    ROOT / "docs" / "reports" / "storyforge-baseline-valuation-2026-12.md",
    ROOT / "docs" / "reports" / "storyforge-baseline-valuation-2026-12-revision-1.md",
    ROOT / "docs" / "reports" / "storyforge-valuation-improvement-roadmap-2026-12.md",
)
BINARY_SUFFIXES = {
    ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".woff", ".woff2",
    ".ttf", ".otf", ".pdf", ".zip", ".gz", ".dll", ".pdb", ".exe", ".so",
    ".dylib", ".pyc",
}


def _allowlist() -> dict:
    return json.loads(ALLOWLIST.read_text(encoding="utf-8"))


def _tracked_text_files() -> list[str]:
    completed = subprocess.run(
        ["git", "ls-files", "--cached", "--others", "--exclude-standard"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=True,
    )
    return [
        line
        for line in completed.stdout.splitlines()
        if line and (ROOT / line).is_file() and Path(line).suffix.lower() not in BINARY_SUFFIXES
    ]


def _identifier_values(data: dict) -> list[str]:
    return [entry["value"] for entry in data["identifiers"]]


def _historical_or_self_files(data: dict) -> tuple[str, ...]:
    return tuple(data["historicalReferencesAllowedIn"] + data["scanSelfReferenceFiles"])


def test_brand_decision_record_has_owner_date_and_legal_followup() -> None:
    text = DECISION.read_text(encoding="utf-8")
    assert "2026-12-23" in text
    assert "retain StoryForge" in text
    assert "A StrangeWave project" in text
    assert "Legal follow-up" in text
    assert "not a legal opinion" in text
    assert "not a trademark-clearance result" in text
    assert "Owner approval scope" in text
    assert "legacy-brand-identifiers.json" in text


def test_canonical_legacy_allowlist_is_valid_and_located() -> None:
    data = _allowlist()
    assert data["schema"] == "storyforge.legacy-brand-identifiers/v1"
    assert data["decisionDate"] == "2026-12-23"
    assert data["issue"] == 988
    assert data["productName"] == "StoryForge"

    entries = data["identifiers"]
    assert entries
    seen: set[str] = set()
    for entry in entries:
        value = entry["value"]
        assert value and value not in seen, value
        seen.add(value)
        assert entry["kind"], value
        assert entry["scope"], value
        locations = entry["locations"]
        assert locations, value
        for relative in locations:
            path = ROOT / relative
            assert path.is_file(), f"{value} location missing: {relative}"
            assert value in path.read_text(encoding="utf-8"), (
                f"{value} is not present in listed location: {relative}"
            )

    for relative in _historical_or_self_files(data):
        assert (ROOT / relative).is_file(), f"allowlist file missing: {relative}"


def test_every_storivara_occurrence_is_allowlisted_or_historical() -> None:
    data = _allowlist()
    identifiers = _identifier_values(data)
    exempt_files = set(_historical_or_self_files(data))
    violations: list[str] = []

    for relative in _tracked_text_files():
        try:
            text = (ROOT / relative).read_text(encoding="utf-8")
        except UnicodeDecodeError:
            continue
        if "\x00" in text:
            continue
        for number, line in enumerate(text.splitlines(), start=1):
            if "storivara" not in line.lower():
                continue
            if relative in exempt_files:
                continue
            if any(identifier in line for identifier in identifiers):
                continue
            violations.append(f"{relative}:{number}: {line.strip()}")

    assert violations == []


def test_ui_package_metadata_uses_storyforge_name() -> None:
    package = json.loads((ROOT / "ui" / "package.json").read_text(encoding="utf-8"))
    lock_text = (ROOT / "ui" / "package-lock.json").read_text(encoding="utf-8")
    lock = json.loads(lock_text)
    assert package["name"] == "storyforge-ui"
    assert lock["name"] == "storyforge-ui"
    assert lock["packages"][""]["name"] == "storyforge-ui"
    legacy_package = next(
        entry["value"] for entry in _allowlist()["identifiers"]
        if entry["kind"] == "historical-package-name"
    )
    assert legacy_package not in lock_text


def test_visible_product_surfaces_do_not_use_legacy_brand_name() -> None:
    readme = (ROOT / "README.md").read_text(encoding="utf-8")
    assert "storivara" not in readme.lower()

    data = _allowlist()
    install_roots = [
        entry["value"] for entry in data["identifiers"] if entry["kind"] == "install-root"
    ]
    install = (ROOT / "docs" / "install-and-upgrade.md").read_text(encoding="utf-8")
    for line in install.splitlines():
        if "storivara" in line.lower():
            assert any(root in line for root in install_roots), line
    assert "historical compatibility" in install


def test_attribution_is_limited_to_readme() -> None:
    assert "A StrangeWave project" in (ROOT / "README.md").read_text(encoding="utf-8")
    ui_sources = [
        path
        for path in (ROOT / "ui" / "src").rglob("*")
        if path.suffix in {".ts", ".tsx"}
    ]
    offenders = [
        path.relative_to(ROOT).as_posix()
        for path in ui_sources
        if "A StrangeWave project" in path.read_text(encoding="utf-8")
    ]
    assert offenders == []


def test_install_and_ui_docs_separate_product_name_from_legacy_paths() -> None:
    install = (ROOT / "docs" / "install-and-upgrade.md").read_text(encoding="utf-8")
    assert "StoryForge" in install
    ui_readme = (ROOT / "ui" / "README.md").read_text(encoding="utf-8")
    assert "StoryForge" in ui_readme
    assert "legacy" in ui_readme.lower()
    legacy_package = next(
        entry["value"] for entry in _allowlist()["identifiers"]
        if entry["kind"] == "historical-package-name"
    )
    assert legacy_package not in ui_readme


def test_changed_docs_links_resolve() -> None:
    link = re.compile(r"\[[^\]]+\]\(([^)\s]+)\)")
    missing: list[str] = []
    for document in CHANGED_DOCS:
        text = document.read_text(encoding="utf-8")
        for target in link.findall(text):
            if target.startswith(("http://", "https://", "mailto:")):
                continue
            path = target.split("#", 1)[0]
            if not path:
                continue
            if not (document.parent / path).resolve().exists():
                missing.append(f"{document.relative_to(ROOT).as_posix()}: {target}")
    assert missing == []
