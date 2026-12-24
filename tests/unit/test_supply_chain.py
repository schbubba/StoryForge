"""Keep the build inputs pinned: hashed Python locks, NuGet locks, action SHAs.

CI installs the lock files rather than resolving `pyproject.toml`, and a
committed pin alone still lets a substituted or re-uploaded artifact through.
These checks read only repository files, so they need no network and cannot pass
on a file whose contents do not actually carry the guarantee.
"""

from __future__ import annotations

import re
from pathlib import Path

import pytest

from scripts import check_vulnerable_python
from tests.unit._lockfile import lock_entries

ROOT = Path(__file__).resolve().parents[2]
LOCKS = (
    ROOT / "requirements-ci.txt",
    ROOT / "requirements-runtime.txt",
    ROOT / "requirements-mcp.txt",
    ROOT / "requirements-build.txt",
    ROOT / "requirements-audit.txt",
)
WORKFLOWS = sorted((ROOT / ".github" / "workflows").glob("*.yml"))
DOTNET = ROOT / "dotnet"

# owner/repo@<40 hex>, optionally followed by a comment naming the release.
PINNED_ACTION = re.compile(
    r"^\s*(?:-\s+)?uses:\s*[\w.-]+/[\w.-]+@[0-9a-f]{40}\s*(?:#.*)?$"
)
HASH = re.compile(r"^--hash=sha256:[0-9a-f]{64}$")


def test_every_python_lock_entry_carries_artifact_hashes():
    problems = []
    for lock in LOCKS:
        for tokens in lock_entries(lock):
            hashes = [token for token in tokens[1:] if token.startswith("--hash=")]
            if not hashes:
                problems.append(f"{lock.name}: {tokens[0]} has no hash")
                continue
            if not all(HASH.match(token) for token in hashes):
                problems.append(f"{lock.name}: {tokens[0]} has a malformed hash")
            if len(set(hashes)) != len(hashes):
                problems.append(f"{lock.name}: {tokens[0]} repeats a hash")
    assert problems == [], (
        "every requirement needs artifact hashes so a substituted release cannot "
        "install; regenerate with `python scripts/lock_requirements.py`: "
        + "; ".join(problems)
    )


def test_ci_installs_the_python_lock_with_require_hashes():
    installs = [
        line.strip()
        for line in (ROOT / ".github" / "workflows" / "ci.yml")
        .read_text(encoding="utf-8")
        .splitlines()
        if "pip install" in line and "requirements-ci.txt" in line
    ]
    assert installs, "ci.yml no longer installs requirements-ci.txt"
    for line in installs:
        assert "--require-hashes" in line, (
            "installing requirements-ci.txt without --require-hashes ignores its "
            f"hashes: {line}"
        )
    for lock in (
        "requirements-runtime.txt",
        "requirements-mcp.txt",
        "requirements-build.txt",
        "requirements-audit.txt",
    ):
        lock_installs = [
            line.strip()
            for line in (ROOT / ".github" / "workflows" / "ci.yml")
            .read_text(encoding="utf-8")
            .splitlines()
            if "pip install" in line and lock in line
        ]
        for line in lock_installs:
            assert "--require-hashes" in line, (
                f"installing {lock} without --require-hashes ignores its hashes: {line}"
            )


def test_nuget_restore_uses_committed_lock_files():
    props = (DOTNET / "Directory.Build.props").read_text(encoding="utf-8")
    assert re.search(
        r"<RestorePackagesWithLockFile>\s*true\s*</RestorePackagesWithLockFile>", props
    ), (
        "dotnet/Directory.Build.props must enable RestorePackagesWithLockFile so "
        "restore records every package version"
    )
    assert re.search(
        r"<RestoreLockedMode Condition=\"[^\"]*CI[^\"]*\">\s*true\s*</RestoreLockedMode>",
        props,
    ), (
        "restore must run in locked mode in CI, or a stale lock file is silently "
        "rewritten instead of failing the build"
    )

    projects = sorted(DOTNET.rglob("*.csproj"))
    assert projects, "no .NET projects found"
    missing = [
        str(project.relative_to(ROOT))
        for project in projects
        if not (project.parent / "packages.lock.json").is_file()
    ]
    assert missing == [], (
        "each project needs a committed packages.lock.json; run "
        "`dotnet restore dotnet/InferencePlatform.sln` and commit the files: "
        + ", ".join(missing)
    )


def test_workflow_actions_are_pinned_to_commit_shas():
    mutable = []
    seen = 0
    for workflow in WORKFLOWS:
        for line in workflow.read_text(encoding="utf-8").splitlines():
            if "uses:" not in line:
                continue
            seen += 1
            if not PINNED_ACTION.match(line):
                mutable.append(f"{workflow.name}: {line.strip()}")
    assert seen, "no actions found in the workflows"
    assert mutable == [], (
        "pin every action to a commit SHA (a tag can be moved): " + "; ".join(mutable)
    )


def test_python_audit_keeps_high_critical_and_unknown_severities() -> None:
    report = {
        "dependencies": [
            {
                "name": "demo",
                "version": "1.0",
                "vulns": [
                    {"id": "LOW", "aliases": []},
                    {"id": "MODERATE", "aliases": []},
                    {"id": "HIGH", "aliases": ["GHSA-high"]},
                    {"id": "HIGH", "aliases": ["GHSA-high"]},
                    {"id": "CRITICAL", "aliases": []},
                    {"id": "UNKNOWN", "aliases": []},
                ],
            }
        ]
    }
    severities = {
        "LOW": "low",
        "MODERATE": "moderate",
        "HIGH": "high",
        "CRITICAL": "critical",
        "UNKNOWN": "unknown",
    }

    findings = check_vulnerable_python.findings_for(
        "requirements-ci.txt", report, lambda vuln: severities[str(vuln["id"])]
    )

    assert findings == [
        "requirements-ci.txt: demo 1.0 high: HIGH (GHSA-high)",
        "requirements-ci.txt: demo 1.0 critical: CRITICAL",
        "requirements-ci.txt: demo 1.0 unknown: UNKNOWN",
    ]


def test_python_audit_defaults_to_all_five_lock_files() -> None:
    assert [path.name for path in check_vulnerable_python.DEFAULT_TARGETS] == [
        "requirements-runtime.txt",
        "requirements-mcp.txt",
        "requirements-build.txt",
        "requirements-ci.txt",
        "requirements-audit.txt",
    ]


def test_python_audit_checks_audit_lock_for_synthetic_advisories(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    report = {
        "dependencies": [
            {
                "name": "pip-audit",
                "version": "2.10.1",
                "vulns": [
                    {"id": "AUDIT-LOW", "aliases": []},
                    {"id": "AUDIT-MODERATE", "aliases": []},
                    {"id": "AUDIT-HIGH", "aliases": ["GHSA-audit-high"]},
                    {"id": "AUDIT-CRITICAL", "aliases": []},
                    {"id": "AUDIT-UNKNOWN", "aliases": []},
                ],
            }
        ]
    }
    severities = {
        "AUDIT-LOW": "low",
        "AUDIT-MODERATE": "moderate",
        "AUDIT-HIGH": "high",
        "AUDIT-CRITICAL": "critical",
        "AUDIT-UNKNOWN": "unknown",
    }
    audited: list[str] = []

    def fake_audit_requirements(target: Path) -> dict:
        audited.append(target.name)
        return report if target.name == "requirements-audit.txt" else {"dependencies": []}

    monkeypatch.setattr(
        check_vulnerable_python, "audit_requirements", fake_audit_requirements
    )
    monkeypatch.setattr(
        check_vulnerable_python.SeverityLookup,
        "severity",
        lambda self, vuln: severities[str(vuln["id"])],
    )

    exit_code = check_vulnerable_python.main([])
    output = capsys.readouterr().out

    assert exit_code == 1
    assert audited == [path.name for path in check_vulnerable_python.DEFAULT_TARGETS]
    assert (
        "requirements-audit.txt: pip-audit 2.10.1 high: AUDIT-HIGH "
        "(GHSA-audit-high)" in output
    )
    assert (
        "requirements-audit.txt: pip-audit 2.10.1 critical: AUDIT-CRITICAL" in output
    )
    assert (
        "requirements-audit.txt: pip-audit 2.10.1 unknown: AUDIT-UNKNOWN" in output
    )
    assert "AUDIT-LOW" not in output
    assert "AUDIT-MODERATE" not in output


def test_python_audit_resolves_severity_from_an_osv_alias(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    details = {
        "PYSEC-1": {"database_specific": {}},
        "GHSA-1": {"database_specific": {"severity": "HIGH"}},
    }
    monkeypatch.setattr(check_vulnerable_python, "_fetch_osv", details.get)

    lookup = check_vulnerable_python.SeverityLookup()

    assert lookup.severity({"id": "PYSEC-1", "aliases": ["GHSA-1"]}) == "high"
