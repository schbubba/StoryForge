"""The installers keep legacy builder-published workflows across an upgrade."""

from __future__ import annotations

import os
import subprocess
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]


def _package(root: Path, version: str, workflows: dict[str, str]) -> Path:
    package = root / f"package-{version}"
    (package / "workflows").mkdir(parents=True)
    (package / "VERSION").write_text(f"{version}\n", encoding="utf-8")
    for name, marker in workflows.items():
        directory = package / "workflows" / name
        directory.mkdir()
        (directory / "workflow.yaml").write_text(f"# {marker}\n", encoding="utf-8")
    return package


def _run_installer(
    script: Path, package: Path, root: Path, arguments: list[str]
) -> subprocess.CompletedProcess[str]:
    completed = subprocess.run(
        [*arguments, str(script),
         "-Package" if script.suffix == ".ps1" else "--package", str(package),
         "-Root" if script.suffix == ".ps1" else "--root", str(root),
         "-NoStart" if script.suffix == ".ps1" else "--no-start"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=False,
    )
    assert completed.returncode == 0, completed.stdout + completed.stderr
    return completed


def _assert_upgrade_preserves_legacy_workflows(
    tmp_path: Path, script: Path, arguments: list[str]
) -> None:
    root = tmp_path / "install"
    first = _package(tmp_path, "1.0.0", {"shipped-v1.0.0": "first install"})
    _run_installer(script, first, root, arguments)

    previous_workflows = root / "versions" / "1.0.0" / "workflows"
    legacy = previous_workflows / "legacy-builder-v1.0.0"
    (legacy / "models").mkdir(parents=True)
    (legacy / "workflow.yaml").write_text("# legacy builder package\n", encoding="utf-8")
    (legacy / "models" / "brief.yaml").write_text("# model\n", encoding="utf-8")
    collision = previous_workflows / "shared-v1.0.0"
    collision.mkdir()
    (collision / "workflow.yaml").write_text("# old shared\n", encoding="utf-8")

    second = _package(
        tmp_path,
        "2.0.0",
        {
            "shipped-v2.0.0": "second install",
            "shared-v1.0.0": "new package wins",
        },
    )
    completed = _run_installer(script, second, root, arguments)

    upgraded_workflows = root / "versions" / "2.0.0" / "workflows"
    assert (upgraded_workflows / "shipped-v2.0.0" / "workflow.yaml").is_file()
    assert (upgraded_workflows / "legacy-builder-v1.0.0" / "workflow.yaml").read_text(
        encoding="utf-8"
    ) == "# legacy builder package\n"
    assert (upgraded_workflows / "legacy-builder-v1.0.0" / "models" / "brief.yaml").is_file()
    assert (upgraded_workflows / "shared-v1.0.0" / "workflow.yaml").read_text(
        encoding="utf-8"
    ) == "# new package wins\n"
    assert (previous_workflows / "legacy-builder-v1.0.0" / "workflow.yaml").is_file()
    assert "preserved legacy workflow: legacy-builder-v1.0.0" in completed.stdout


@pytest.mark.skipif(os.name == "nt", reason="install.sh uses POSIX symbolic links and bash")
def test_bash_installer_preserves_legacy_workflows_on_upgrade(tmp_path: Path) -> None:
    script = ROOT / "scripts" / "install.sh"
    _assert_upgrade_preserves_legacy_workflows(tmp_path, script, ["bash"])


@pytest.mark.skipif(os.name != "nt", reason="install.ps1 runs with Windows PowerShell")
def test_powershell_installer_preserves_legacy_workflows_on_upgrade(tmp_path: Path) -> None:
    script = ROOT / "scripts" / "install.ps1"
    _assert_upgrade_preserves_legacy_workflows(
        tmp_path,
        script,
        ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File"],
    )
