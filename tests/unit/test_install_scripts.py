"""The installers keep legacy workflows and data compatible across upgrades."""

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


def _run_rollback(
    script: Path, root: Path, arguments: list[str]
) -> subprocess.CompletedProcess[str]:
    completed = subprocess.run(
        [*arguments, str(script),
         "-Root" if script.suffix == ".ps1" else "--root", str(root),
         "-NoStart" if script.suffix == ".ps1" else "--no-start",
         "-Rollback" if script.suffix == ".ps1" else "--rollback"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=False,
    )
    assert completed.returncode == 0, completed.stdout + completed.stderr
    return completed


def test_installers_preserve_legacy_default_data_roots() -> None:
    bash = (ROOT / "scripts" / "install.sh").read_text(encoding="utf-8")
    powershell = (ROOT / "scripts" / "install.ps1").read_text(encoding="utf-8")
    assert "${XDG_DATA_HOME:-$HOME/.local/share}/storivaraos" in bash
    assert r"%LOCALAPPDATA%\StorivaraOS" in powershell
    assert "'StorivaraOS'" in powershell


def _assert_upgrade_and_rollback_preserve_workflows_and_data(
    tmp_path: Path, script: Path, arguments: list[str]
) -> None:
    root = tmp_path / "install"
    first = _package(tmp_path, "1.0.0", {"shipped-v1.0.0": "first install"})
    _run_installer(script, first, root, arguments)

    data = root / "data"
    (data / "runs.db").write_text("runs-sentinel\n", encoding="utf-8")
    project = data / "projects" / "p1"
    project.mkdir(parents=True)
    (project / "marker.txt").write_text("project-sentinel\n", encoding="utf-8")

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

    assert (data / "runs.db").read_text(encoding="utf-8") == "runs-sentinel\n"
    assert (project / "marker.txt").read_text(encoding="utf-8") == "project-sentinel\n"
    assert (root / "current" / "VERSION").read_text(encoding="utf-8").strip() == "2.0.0"
    assert (root / "versions" / "1.0.0" / "workflows" / "shipped-v1.0.0").is_dir()

    _run_rollback(script, root, arguments)
    assert (root / "current" / "VERSION").read_text(encoding="utf-8").strip() == "1.0.0"
    assert (data / "runs.db").read_text(encoding="utf-8") == "runs-sentinel\n"
    assert (project / "marker.txt").read_text(encoding="utf-8") == "project-sentinel\n"


@pytest.mark.skipif(os.name == "nt", reason="install.sh uses POSIX symbolic links and bash")
def test_bash_installer_preserves_legacy_workflows_and_data(tmp_path: Path) -> None:
    script = ROOT / "scripts" / "install.sh"
    _assert_upgrade_and_rollback_preserve_workflows_and_data(tmp_path, script, ["bash"])


@pytest.mark.skipif(os.name != "nt", reason="install.ps1 runs with Windows PowerShell")
def test_powershell_installer_preserves_legacy_workflows_and_data(tmp_path: Path) -> None:
    script = ROOT / "scripts" / "install.ps1"
    _assert_upgrade_and_rollback_preserve_workflows_and_data(
        tmp_path,
        script,
        ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File"],
    )


def _run_installer_failure(
    script: Path, package: Path, root: Path, arguments: list[str]
) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [*arguments, str(script),
         "-Package" if script.suffix == ".ps1" else "--package", str(package),
         "-Root" if script.suffix == ".ps1" else "--root", str(root),
         "-NoStart" if script.suffix == ".ps1" else "--no-start"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=False,
    )


def _assert_failed_install_keeps_current_and_data(
    tmp_path: Path, script: Path, arguments: list[str]
) -> None:
    root = tmp_path / "install"
    first = _package(tmp_path, "1.0.0", {"shipped-v1.0.0": "first install"})
    _run_installer(script, first, root, arguments)

    data = root / "data"
    (data / "runs.db").write_text("runs-sentinel\n", encoding="utf-8")
    current = root / "current" / "VERSION"

    missing = tmp_path / "missing-version"
    (missing / "workflows").mkdir(parents=True)
    completed = _run_installer_failure(script, missing, root, arguments)
    assert completed.returncode != 0
    assert "no VERSION file" in completed.stdout + completed.stderr
    assert current.read_text(encoding="utf-8").strip() == "1.0.0"
    assert (data / "runs.db").read_text(encoding="utf-8") == "runs-sentinel\n"

    invalid = tmp_path / "invalid-version"
    (invalid / "workflows").mkdir(parents=True)
    (invalid / "VERSION").write_text("..bad\n", encoding="utf-8")
    completed = _run_installer_failure(script, invalid, root, arguments)
    assert completed.returncode != 0
    assert "invalid version" in completed.stdout + completed.stderr
    assert current.read_text(encoding="utf-8").strip() == "1.0.0"
    assert (data / "runs.db").read_text(encoding="utf-8") == "runs-sentinel\n"
    assert not (root / "versions" / "..bad").exists()

    repeated = _run_installer_failure(script, first, root, arguments)
    assert repeated.returncode != 0
    assert "already installed" in repeated.stdout + repeated.stderr
    assert current.read_text(encoding="utf-8").strip() == "1.0.0"
    assert (data / "runs.db").read_text(encoding="utf-8") == "runs-sentinel\n"


@pytest.mark.skipif(os.name == "nt", reason="install.sh uses POSIX symbolic links and bash")
def test_bash_installer_failed_install_keeps_current_and_data(tmp_path: Path) -> None:
    script = ROOT / "scripts" / "install.sh"
    _assert_failed_install_keeps_current_and_data(tmp_path, script, ["bash"])


@pytest.mark.skipif(os.name != "nt", reason="install.ps1 runs with Windows PowerShell")
def test_powershell_installer_failed_install_keeps_current_and_data(
    tmp_path: Path,
) -> None:
    script = ROOT / "scripts" / "install.ps1"
    _assert_failed_install_keeps_current_and_data(
        tmp_path,
        script,
        ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File"],
    )
