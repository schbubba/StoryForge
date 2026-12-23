"""Licence, contribution terms and provenance register consistency (#981)."""

from __future__ import annotations

import json
import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

ASSET_SUFFIXES = {
    ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".svg",
    ".woff", ".woff2", ".ttf", ".otf", ".pdf", ".zip", ".gz",
    ".mp3", ".wav", ".mp4", ".ogg", ".webm",
}
MEDIA_AND_MODEL_SUFFIXES = {
    ".woff", ".woff2", ".ttf", ".otf",
    ".mp3", ".wav", ".mp4", ".ogg", ".webm",
    ".safetensors", ".gguf", ".onnx",
}
DOCUMENT_PATHS = (
    "README.md",
    "LICENSE",
    "NOTICE",
    "CONTRIBUTING.md",
    "docs/provenance.md",
    "docs/supply-chain/README.md",
    "docs/provenance-assets.json",
)


def _read(relative: str) -> str:
    return (ROOT / relative).read_text(encoding="utf-8")


def _norm(text: str) -> str:
    return " ".join(text.split())


def _markdown_links(path: Path) -> list[str]:
    return re.findall(r"\[[^\]]+\]\(([^)\s]+)\)", path.read_text(encoding="utf-8"))


def _working_files() -> list[str]:
    completed = subprocess.run(
        ["git", "ls-files", "--cached", "--others", "--exclude-standard"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=True,
    )
    return sorted(
        line
        for line in completed.stdout.splitlines()
        if line and (ROOT / line).is_file()
    )


def test_outbound_licence_documents_exist_and_agree() -> None:
    licence = _read("LICENSE")
    notice = _read("NOTICE")
    contributing = _read("CONTRIBUTING.md")
    readme = _read("README.md")
    register = _read("docs/provenance.md")

    normalized_licence = _norm(licence)
    normalized_notice = _norm(notice)
    normalized_contributing = _norm(contributing)
    normalized_readme = _norm(readme)

    assert "proprietary" in normalized_licence.lower()
    assert "All rights reserved." in normalized_licence
    assert "No open-source licence is granted" in normalized_licence
    assert "No open-source licence is granted" in normalized_notice
    assert "2026-12-23" in normalized_licence
    assert "2026-12-23" in normalized_notice
    assert "legal review" in normalized_licence.lower()
    assert "not legal advice" in normalized_licence.lower()
    assert "not a legal opinion" in normalized_notice.lower()
    assert "CLA-style" in normalized_contributing
    assert "2026-12-23" in normalized_contributing
    assert "proprietary" in normalized_contributing.lower()
    assert "legal review" in normalized_contributing.lower()
    assert "not legal advice" in normalized_contributing.lower()

    assert "## Licence and IP" in readme
    for path in (
        "LICENSE",
        "NOTICE",
        "CONTRIBUTING.md",
        "docs/provenance.md",
        "docs/supply-chain/README.md",
    ):
        assert path in readme
    assert "proprietary" in normalized_readme.lower()
    assert "All rights reserved." in normalized_readme
    assert "No open-source licence is granted" in normalized_readme
    assert "2026-12-23" in normalized_readme
    assert "not legal advice" in normalized_readme.lower()

    for required in (
        "LICENSE",
        "CONTRIBUTING.md",
        "docs/provenance.md",
        "docs/supply-chain/README.md",
    ):
        assert required in notice
    assert "Legal review" in register or "legal review" in register.lower()


def test_native_package_metadata_matches_proprietary_licence() -> None:
    package = json.loads(_read("ui/native/capacitor-native/package.json"))
    lock = json.loads(_read("ui/package-lock.json"))
    podspec = _read("ui/native/capacitor-native/StoryforgeCapacitorNative.podspec")
    assert package["license"] == "UNLICENSED"
    assert lock["packages"]["native/capacitor-native"]["license"] == "UNLICENSED"
    assert "Proprietary" in podspec
    assert "MIT" not in podspec


def test_provenance_register_covers_required_categories_and_decision() -> None:
    register = _norm(_read("docs/provenance.md"))
    required_phrases = (
        "2026-12-23",
        "proprietary",
        "All rights reserved",
        "CLA-style",
        "legal review",
        "not legal advice",
        "AI-assisted",
        "UI icons",
        "brand marks",
        "fonts",
        "Sample workflows",
        "Images",
        "audio",
        "Third-party dependencies",
        "Provider and model terms",
        "Imported code",
        "generated",
        "Open risks and replacement or removal plan",
        "Sign-off record",
        "pyproject.toml",
        "ui/package.json",
        "provenance-assets.json",
        "ui/src/api/generated/schema.d.ts",
        "io.ionic.sslpinning",
        "first-party",
    )
    register_lower = register.lower()
    for phrase in required_phrases:
        assert phrase.lower() in register_lower, f"missing provenance content: {phrase}"

    assert "no open-source licence is granted" in register_lower
    assert "no model weights are bundled" in register_lower


def test_document_links_resolve() -> None:
    documents = (
        ROOT / "README.md",
        ROOT / "CONTRIBUTING.md",
        ROOT / "docs" / "provenance.md",
        ROOT / "docs" / "supply-chain" / "README.md",
    )
    missing: list[str] = []
    for document in documents:
        for target in _markdown_links(document):
            if target.startswith(("http://", "https://", "mailto:")):
                continue
            path_part = target.split("#", 1)[0]
            if not path_part:
                continue
            resolved = (document.parent / path_part).resolve()
            if not resolved.exists():
                missing.append(f"{document.relative_to(ROOT).as_posix()}: {target}")
    assert missing == []


def test_notice_paths_resolve() -> None:
    notice = _read("NOTICE")
    candidates = {
        path.rstrip(".,;:")
        for path in re.findall(
            r"(?:LICENSE|NOTICE|CONTRIBUTING\.md|docs/[A-Za-z0-9_./-]+|"
            r"integrations/[A-Za-z0-9_./-]+)",
            notice,
        )
    }
    assert candidates
    missing = sorted(path for path in candidates if not (ROOT / path).exists())
    assert missing == []


def test_bundled_assets_match_manifest_and_register() -> None:
    manifest = json.loads(_read("docs/provenance-assets.json"))
    assert manifest["schema"] == "storyforge.provenance-assets/v1"
    assert manifest["issue"] == 981
    assert manifest["decisionDate"] == "2026-12-23"
    register = _read("docs/provenance.md")
    assert "provenance-assets.json" in register

    files = set(_working_files())
    covered: set[str] = set()
    seen_ids: set[str] = set()
    for category in manifest["categories"]:
        category_id = str(category["id"])
        assert category_id and category_id not in seen_ids
        seen_ids.add(category_id)
        assert category_id in register
        assert re.search(
            rf"\|\s*`{re.escape(category_id)}`\s*\|[^|]*\|\s*{category['fileCount']}\s*\|",
            register,
        ), f"register table count does not match manifest for {category_id}"

        matches: set[str] = set()
        for entry in category["paths"]:
            assert not entry.startswith("/") and ".." not in Path(entry).parts
            if entry.endswith("/"):
                matches |= {path for path in files if path.startswith(entry)}
            else:
                matches |= {path for path in files if path == entry}
        assert matches, f"asset category {category_id} matches no files"
        assert len(matches) == category["fileCount"], (
            f"{category_id}: manifest says {category['fileCount']} files, "
            f"found {len(matches)}; update docs/provenance-assets.json and docs/provenance.md"
        )
        assert not (covered & matches), f"asset categories overlap for {category_id}"
        covered |= matches

    asset_files = {
        path for path in files
        if Path(path).suffix.lower() in ASSET_SUFFIXES
    }
    uncovered = sorted(asset_files - covered)
    assert uncovered == [], f"uncovered bundled assets: {uncovered}"


def test_no_unreviewed_font_or_media_files_are_bundled() -> None:
    found = sorted(
        path
        for path in _working_files()
        if Path(path).suffix.lower() in MEDIA_AND_MODEL_SUFFIXES
    )
    assert found == [], f"record or remove bundled media assets: {found}"


def test_provenance_register_contains_no_secret_like_material() -> None:
    text = "\n".join(_read(relative) for relative in DOCUMENT_PATHS)
    patterns = (
        r"-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----",
        r"\bAKIA[0-9A-Z]{16}\b",
        r"\bsk-[A-Za-z0-9]{16,}\b",
        r"\bghp_[A-Za-z0-9]{20,}\b",
        r"\bxox[baprs]-[A-Za-z0-9-]{10,}\b",
    )
    for pattern in patterns:
        assert not re.search(pattern, text), f"secret-like material matches {pattern}"
    assert not re.search(
        r"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b",
        text,
    )
