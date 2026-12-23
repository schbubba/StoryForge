from __future__ import annotations

import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "scripts" / "deployment_acceptance.py"


def test_deployment_acceptance_runs_preflight_rotation_and_example_checks() -> None:
    completed = subprocess.run(
        [sys.executable, str(SCRIPT)],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=False,
    )
    output = completed.stdout + completed.stderr
    assert completed.returncode == 0, output
    assert "PASS: local preflight" in output
    assert "PASS: preflight secret handling" in output
    assert "PASS: network preflight" in output
    assert "PASS: certificate rotation" in output
    assert "PASS: reverse proxy example" in output
    assert "PASS: service supervision examples" in output
    assert "deployment-acceptance-secret-token" not in output
    assert "Deployment acceptance: 6 passed, 0 failed" in output


def test_deployment_acceptance_requires_python_runtime_for_package_smoke() -> None:
    completed = subprocess.run(
        [sys.executable, str(SCRIPT), "--package-smoke"],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=False,
    )
    assert completed.returncode == 2
    assert "--package-smoke requires --python-runtime" in completed.stderr
