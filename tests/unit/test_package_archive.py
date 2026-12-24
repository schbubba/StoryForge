"""The Windows package archive step retries a brief lock with a bound."""

from __future__ import annotations

import os
import shutil
import subprocess
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "scripts"
HELPER = SCRIPTS / "package-archive.ps1"
POWERSHELL = shutil.which("pwsh") or (
    shutil.which("powershell.exe") if os.name == "nt" else None
)

pytestmark = pytest.mark.skipif(
    POWERSHELL is None
    or not (os.name == "nt" or shutil.which("pwsh")),
    reason="requires Windows PowerShell or pwsh",
)

MKDIR = (
    "New-Item -ItemType Directory -Force "
    "-Path (Split-Path -Parent $DestinationPath) | Out-Null"
)
INVOKE = (
    "Compress-PackageArchive -Source $Stage -Destination $Archive "
    "-MaxAttempts 3 -RetryDelaySeconds 0"
)


def _run_script(tmp_path: Path, body: str) -> subprocess.CompletedProcess[str]:
    script = tmp_path / "archive-test.ps1"
    script.write_text(body, encoding="utf-8")
    command = [POWERSHELL, "-NoProfile"]
    if os.name == "nt":
        command += ["-ExecutionPolicy", "Bypass"]
    command += [
        "-File",
        str(script),
        str(HELPER),
        str(tmp_path / "stage"),
        str(tmp_path / "out" / "package.zip"),
    ]
    return subprocess.run(
        command,
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=False,
    )


def _script(mock: str, invoke: str) -> str:
    return "\n".join(
        [
            "param([string]$Helper, [string]$Stage, [string]$Archive)",
            ". $Helper",
            "$script:Calls = 0",
            "function Compress-Archive {",
            "    param($Path, $DestinationPath, $CompressionLevel)",
            "$script:Calls++",
            mock,
            "}",
            invoke,
        ]
    )


def test_package_archive_retries_a_transient_lock_and_cleans_partial_files(
    tmp_path: Path,
) -> None:
    body = _script(
        "\n".join(
            [
                MKDIR,
                'Set-Content -LiteralPath $DestinationPath -Value "partial" -NoNewline',
                "if ($script:Calls -lt 3) { throw 'simulated file lock' }",
                'Set-Content -LiteralPath $DestinationPath -Value "archive-ok" -NoNewline',
            ]
        ),
        "\n".join([INVOKE, 'Write-Output "calls=$script:Calls"']),
    )
    completed = _run_script(tmp_path, body)
    assert completed.returncode == 0, completed.stdout + completed.stderr
    assert "calls=3" in completed.stdout
    assert (tmp_path / "out" / "package.zip").read_text(encoding="utf-8") == "archive-ok"


def test_package_archive_stops_after_the_attempt_bound_and_cleans_up(
    tmp_path: Path,
) -> None:
    body = _script(
        "\n".join(
            [
                MKDIR,
                'Set-Content -LiteralPath $DestinationPath -Value "partial" -NoNewline',
                "throw 'simulated persistent lock'",
            ]
        ),
        "\n".join(
            [
                "try {",
                "    " + INVOKE,
                "    exit 4",
                "} catch {",
                '    Write-Output "calls=$script:Calls error=$($_.Exception.Message)"',
                "    exit 0",
                "}",
            ]
        ),
    )
    completed = _run_script(tmp_path, body)
    assert completed.returncode == 0, completed.stdout + completed.stderr
    assert "calls=3" in completed.stdout
    assert "simulated persistent lock" in completed.stdout
    assert not (tmp_path / "out" / "package.zip").exists()


def test_package_script_wires_the_bounded_archive_helper() -> None:
    package = (SCRIPTS / "package.ps1").read_text(encoding="utf-8")
    assert "package-archive.ps1" in package
    assert "Compress-PackageArchive -Source $stage -Destination $archive" in package
    assert "-MaxAttempts 3" in package
    assert "Compress-Archive -Path" not in package
