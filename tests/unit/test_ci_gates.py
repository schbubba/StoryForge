"""The repository's CI gates must actually run what they claim to.

These read the workflow and the tree offline. The workflow text is the contract
this repository relies on, and the Ruff check proves the gate is green today
rather than permanently red on a finding nobody fixed.
"""

from __future__ import annotations

import re
import subprocess
import sys
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parents[2]
CI = ROOT / ".github" / "workflows" / "ci.yml"


def _job(name: str) -> str:
    """Return one job's lines, from its two-space key to the next job."""
    lines = CI.read_text(encoding="utf-8").splitlines()
    assert f"  {name}:" in lines, f"ci.yml has no {name} job"
    body: list[str] = []
    for line in lines[lines.index(f"  {name}:") + 1 :]:
        if re.fullmatch(r"  [A-Za-z][\w-]*:", line):
            break
        body.append(line)
    return "\n".join(body)


def test_the_workflow_parses_as_yaml() -> None:
    # A malformed scalar makes GitHub fail the whole run at startup, before any
    # job exists, so no named check reports and the cause is easy to miss.
    document = yaml.safe_load(CI.read_text(encoding="utf-8"))

    assert isinstance(document, dict)
    assert document["jobs"]


def test_ci_lints_the_same_trees_the_repository_lints() -> None:
    job = _job("lint")

    assert "name: Ruff" in job
    assert "python -m ruff check src tests scripts" in job
    # The gate installs the same hashed set as the other Python jobs, so a Ruff
    # version change is a lockfile change instead of a silent CI upgrade.
    assert "--require-hashes" in job
    assert "requirements-ci.txt" in job


def test_ci_checks_documentation_links() -> None:
    job = _job("lint")

    assert "python scripts/check_docs_links.py" in job


def test_ci_runs_the_suite_on_windows() -> None:
    job = _job("windows")

    assert "runs-on: windows-latest" in job
    # The whole suite, so the launcher and path tests guarded by ``os.name``
    # actually execute instead of skipping on Linux.
    assert "python -m pytest -q" in job
    # Without ffmpeg the assembly tests skip, and they are the only tests that
    # build ffmpeg argv and paths on Windows.
    assert "choco install ffmpeg" in job


def test_ci_runs_the_python_advisory_gate() -> None:
    job = _job("security")

    assert "python scripts/check_vulnerable_python.py" in job
    assert "--require-hashes" in job
    assert "requirements-audit.txt" in job


def test_ci_gates_all_npm_dependencies_and_documents_the_command() -> None:
    job = _job("security")
    readme = (ROOT / "README.md").read_text(encoding="utf-8")
    cycle = (ROOT / "docs" / "design" / "weekly-review-cycle.md").read_text(
        encoding="utf-8"
    )

    assert "production and dev" in job
    assert "npm audit --audit-level=high" in job
    assert "--omit=dev" not in job
    assert "npm audit --audit-level=high" in readme
    assert "all npm packages (production and development)" in cycle
    assert "production npm packages" not in cycle


def test_ci_builds_and_smoke_installs_the_package() -> None:
    job = _job("package")

    assert "python -m build --sdist --wheel --no-isolation" in job
    assert "--require-hashes" in job
    assert "python -m pip install --require-hashes -r requirements-build.txt" in job
    assert job.index("requirements-build.txt") < job.index("python -m build --sdist")
    assert "requirements-runtime.txt" in job
    assert "dist/*.whl" in job
    assert "dotnet restore dotnet/InferencePlatform.sln" in job
    assert "--source-revision \"$GITHUB_SHA\"" in job
    assert "--artifact dist/*.whl" in job
    assert "--artifact dist/*.tar.gz" in job
    assert "name: release-evidence" in job
    assert "dist/supply-chain" in job
    assert "if-no-files-found: error" in job
    # The metadata check catches a wrong Requires-Dist, which --no-deps hides.
    assert "-m pip check" in job
    # Installing without the repository on ``sys.path`` is what proves the wheel
    # carries the package rather than tests importing the checked-out ``src``.
    assert "import inference" in job
    # The catalog is force-included in the wheel, so the installed package must
    # load it through the runtime path instead of falling back to the checkout.
    # The script fails on a missing, stale or empty catalog.
    assert 'scripts/check_shipped_catalog.py' in job


def test_ci_collects_checks_and_publishes_coverage() -> None:
    jobs = {
        "python": _job("tests"),
        "dotnet": _job("client"),
        "ui": _job("ui"),
    }
    for stack, job in jobs.items():
        assert f"--stack {stack}" in job
        assert "--baseline docs/quality/coverage-baseline.json" in job
        assert '--summary-file "$GITHUB_STEP_SUMMARY"' in job
        assert '--source-revision "$GITHUB_SHA"' in job
        assert f"name: coverage-{stack}" in job
        assert f"path: coverage/{stack}" in job
        assert "actions/upload-artifact@" in job
        assert "if: always()" in job
        assert "if-no-files-found: error" in job

    assert "python -m pytest -q --cov" in jobs["python"]
    assert "coverage/raw/python/coverage.json" in jobs["python"]
    assert "coverage/raw/python/junit.xml" in jobs["python"]
    assert "sudo apt-get install -y --no-install-recommends ffmpeg" in jobs["python"]
    assert '--collect:"XPlat Code Coverage"' in jobs["dotnet"]
    for name in ("client", "stub", "contract", "host"):
        assert f"coverage/raw/dotnet/{name}" in jobs["dotnet"]
        assert f"trx;LogFileName={name}.trx" in jobs["dotnet"]
    assert "npm run test:coverage" in jobs["ui"]
    assert "coverage/raw/ui" in jobs["ui"]


def test_coverage_policy_is_documented_and_linked() -> None:
    readme = (ROOT / "README.md").read_text(encoding="utf-8")
    ui_readme = (ROOT / "ui" / "README.md").read_text(encoding="utf-8")
    dotnet_readme = (ROOT / "dotnet" / "README.md").read_text(encoding="utf-8")
    policy = (ROOT / "docs" / "quality" / "coverage.md").read_text(
        encoding="utf-8"
    )

    assert "docs/quality/coverage.md" in readme
    assert "coverage-baseline.json" in policy
    assert "../docs/quality/coverage.md" in ui_readme
    assert "../docs/quality/coverage.md" in dotnet_readme
    assert "not a claim of full coverage" in policy.lower()
    assert "tolerance" in policy


def test_ci_generates_the_sbom_and_licence_inventory() -> None:
    job = _job("sbom")
    readme = (ROOT / "README.md").read_text(encoding="utf-8")

    assert "name: SBOM and licence inventory" in job
    assert "dotnet restore dotnet/InferencePlatform.sln" in job
    assert (
        'python scripts/generate_supply_chain_evidence.py --output-dir dist/supply-chain '
        '--source-revision "$GITHUB_SHA"'
    ) in job
    assert "--require-hashes" in job
    assert "requirements-runtime.txt" in job
    assert "actions/upload-artifact@" in job
    assert "name: supply-chain-evidence" in job
    assert "path: dist/supply-chain" in job
    assert "if-no-files-found: error" in job
    assert "docs/supply-chain/README.md" in readme


def test_ci_prepares_the_packaged_mcp_runtime() -> None:
    job = _job("package-smoke")

    assert "requirements-mcp.txt" in job
    assert "requirements-build.txt" in job
    assert "--require-hashes" in job
    assert "pip install --no-deps --no-build-isolation ." in job
    assert "scripts/smoke-package.sh" in job
    assert "scripts/smoke-package.ps1" in job


def test_the_required_checks_keep_their_names() -> None:
    # The ruleset requires these exact names, so a matrix rebuild or a rename
    # silently removes the required check instead of adding coverage.
    names = {}
    for job in ("tests", "contract", "client"):
        match = re.search(r"^    name: (.+)$", _job(job), re.MULTILINE)
        assert match is not None, f"{job} has no job-level name"
        names[job] = match.group(1)

    assert names == {
        "tests": "Python tests",
        "contract": "OpenAPI drift",
        "client": "C# client",
    }


def test_the_ruff_gate_passes_on_the_checked_in_tree() -> None:
    completed = subprocess.run(
        [sys.executable, "-m", "ruff", "check", "src", "tests", "scripts"],
        cwd=ROOT,
        capture_output=True,
        text=True,
    )

    assert completed.returncode == 0, f"{completed.stdout}\n{completed.stderr}"
