"""The story packages are archived out of the default distribution (#989)."""

from __future__ import annotations

import os
import re
import stat
import subprocess
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
DEFAULT_PACKAGES = {
    "evaluate-retry-example",
    "example-story",
    "freelancer-onboarding-kit",
    "statement-of-work",
    "workflow-idea-research",
}
ARCHIVED_PACKAGES = {
    "short-drama-episode",
    "short-drama-production",
}
STORY_DOCS = (
    ROOT / "archive" / "workflows" / "README.md",
    ROOT / "archive" / "workflows" / "short-drama-episode" / "README.md",
    ROOT / "archive" / "workflows" / "short-drama-production" / "README.md",
    ROOT / "docs" / "design" / "story-production-scope.md",
)
CHANGED_DOCS = (
    ROOT / "README.md",
    *STORY_DOCS,
    ROOT / "workflows" / "README.md",
    ROOT / "docs" / "install-and-upgrade.md",
    ROOT / "docs" / "m9-media-production-summary.md",
    ROOT / "docs" / "design" / "architecture.md",
    ROOT / "docs" / "design" / "declarative-workflows.md",
    ROOT / "docs" / "design" / "label-taxonomy.md",
    ROOT / "docs" / "design" / "workflow-stages-plan.md",
    ROOT / "docs" / "reports" / "storyforge-valuation-improvement-roadmap-2026-12.md",
    ROOT / "docs" / "reports" / "storyforge-baseline-valuation-2026-12.md",
    ROOT / "docs" / "reports" / "storyforge-baseline-valuation-2026-12-revision-1.md",
)


def test_default_workflows_exclude_archived_story_packages() -> None:
    actual = {path.name for path in (ROOT / "workflows").iterdir() if path.is_dir()}
    assert actual == DEFAULT_PACKAGES
    assert not any(name.startswith("short-drama") for name in actual)


def test_archive_preserves_package_identity_and_version() -> None:
    for package_id in ARCHIVED_PACKAGES:
        manifest = ROOT / "archive" / "workflows" / package_id / "workflow.yaml"
        text = manifest.read_text(encoding="utf-8")
        assert re.search(rf"^id:\s*{package_id}\s*$", text, re.MULTILINE)
        assert re.search(r"^version:\s*1\.0\.0\s*$", text, re.MULTILINE)


def test_changed_docs_links_resolve() -> None:
    link = re.compile(r"\[[^\]]+\]\(([^)#]+)\)")
    missing: list[str] = []
    for document in CHANGED_DOCS:
        text = document.read_text(encoding="utf-8")
        for target in link.findall(text):
            if target.startswith(("http://", "https://", "mailto:")):
                continue
            resolved = (document.parent / target).resolve()
            if not resolved.exists():
                missing.append(f"{document.relative_to(ROOT).as_posix()}: {target}")
    assert missing == []


def _write(path: Path, text: str = "") -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


@pytest.mark.skipif(os.name == "nt", reason="package.sh requires bash")
def test_package_script_stages_only_default_workflows(tmp_path: Path) -> None:
    repo = tmp_path / "repo"
    scripts = repo / "scripts"
    _write(scripts / "package.sh", (ROOT / "scripts" / "package.sh").read_text(encoding="utf-8"))
    _write(scripts / "install.sh", "#!/usr/bin/env bash\n")
    _write(scripts / "install.ps1", "")
    template_name = "pdf-browser-evidence.template.json"
    _write(
        scripts / template_name,
        (ROOT / "scripts" / template_name).read_text(encoding="utf-8"),
    )
    _write(repo / "ui" / "dist" / "index.html", "<html></html>")
    _write(repo / "dotnet" / "src" / "StoryForge.App" / "StoryForge.App.csproj",
           "<Project><PropertyGroup><Version>1.2.3</Version></PropertyGroup></Project>\n")
    for name in DEFAULT_PACKAGES:
        _write(repo / "workflows" / name / "workflow.yaml", f"id: {name}\n")
    for name in ARCHIVED_PACKAGES:
        _write(repo / "archive" / "workflows" / name / "workflow.yaml", f"id: {name}\n")
    python_runtime = tmp_path / "python-runtime"
    _write(python_runtime / "bin" / "python3", "#!/usr/bin/env bash\n")

    stub_bin = tmp_path / "bin"
    stub_dotnet = stub_bin / "dotnet"
    _write(
        stub_dotnet,
        """#!/usr/bin/env bash
if [ "$1" = "--version" ]; then echo 8.0.0; exit 0; fi
output=''
while [ $# -gt 0 ]; do
  if [ "$1" = "--output" ]; then output="$2"; shift 2; else shift; fi
done
[ -n "$output" ] || exit 2
mkdir -p "$output"
printf '#!/usr/bin/env bash\\n' > "$output/StoryForge.App"
chmod +x "$output/StoryForge.App"
mkdir -p "$output/.playwright/node/linux-x64" "$output/.playwright/package"
printf '// driver\\n' > "$output/.playwright/package/cli.js"
printf 'MIT\\n' > "$output/.playwright/package/LICENSE"
printf 'NOTICE\\n' > "$output/.playwright/package/NOTICE"
printf 'THIRD PARTY\\n' > "$output/.playwright/package/ThirdPartyNotices.txt"
printf 'MIT\\n' > "$output/.playwright/node/LICENSE"
cat > "$output/.playwright/node/linux-x64/node" <<'NODE'
#!/usr/bin/env bash
BROWSER="$PLAYWRIGHT_BROWSERS_PATH/chromium_headless_shell-1260/chrome-headless-shell-linux64"
mkdir -p "$BROWSER"
printf '#!/usr/bin/env bash\\n' > "$BROWSER/chrome-headless-shell"
chmod +x "$BROWSER/chrome-headless-shell"
printf 'Chromium licence\\n' > "$BROWSER/LICENSE.headless_shell"
NODE
chmod +x "$output/.playwright/node/linux-x64/node"
""",
    )
    stub_dotnet.chmod(stub_dotnet.stat().st_mode | stat.S_IEXEC)

    env = dict(os.environ)
    env["PATH"] = f"{stub_bin}{os.pathsep}{env.get('PATH', '')}"
    completed = subprocess.run(
        [
            "bash",
            str(scripts / "package.sh"),
            "--runtime",
            "linux-x64",
            "--python-runtime",
            str(python_runtime),
            "--output",
            "dist",
        ],
        cwd=repo,
        env=env,
        capture_output=True,
        text=True,
        check=False,
    )
    assert completed.returncode == 0, completed.stdout + completed.stderr

    staged = repo / "dist" / "storyforge-1.2.3-linux-x64"
    staged_workflows = staged / "workflows"
    assert {path.name for path in staged_workflows.iterdir() if path.is_dir()} == DEFAULT_PACKAGES
    browser_evidence = staged / "app" / "playwright-browsers" / "pdf-browser-evidence.json"
    assert browser_evidence.is_file()
    assert '"browserRevision": 1260' in browser_evidence.read_text(encoding="utf-8")
    for name in ARCHIVED_PACKAGES:
        assert not (staged_workflows / name).exists()
