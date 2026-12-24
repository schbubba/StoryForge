"""Fail when a Python lock file has a high or critical advisory.

CI runs this with ``pip-audit`` from the hashed audit lock. It audits the
runtime, MCP, build, CI and audit locks, resolves each advisory's severity from
OSV, and fails on high, critical or unknown-severity findings. Pass requirement
files to audit a different lock.
"""

from __future__ import annotations

import json
import subprocess
import sys
import urllib.error
import urllib.request
from collections.abc import Callable
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_TARGETS = (
    ROOT / "requirements-runtime.txt",
    ROOT / "requirements-mcp.txt",
    ROOT / "requirements-build.txt",
    ROOT / "requirements-ci.txt",
    ROOT / "requirements-audit.txt",
)
SEVERITIES = frozenset({"critical", "high"})
OSV_URL = "https://api.osv.dev/v1/vulns/"
TIMEOUT_SECONDS = 30.0


def _fetch_osv(identifier: str) -> dict[str, Any] | None:
    try:
        with urllib.request.urlopen(f"{OSV_URL}{identifier}", timeout=TIMEOUT_SECONDS) as response:
            value = json.load(response)
    except (OSError, ValueError):
        return None
    return value if isinstance(value, dict) else None


class SeverityLookup:
    """Resolve an advisory severity from its OSV identifiers and aliases."""

    def __init__(self) -> None:
        self._cache: dict[str, str | None] = {}

    def severity(self, vulnerability: dict[str, Any]) -> str:
        identifiers = [vulnerability.get("id")]
        aliases = vulnerability.get("aliases", [])
        if isinstance(aliases, list):
            identifiers.extend(aliases)
        for identifier in identifiers:
            if not isinstance(identifier, str):
                continue
            if identifier in self._cache:
                cached = self._cache[identifier]
                if cached is not None:
                    return cached
                continue
            detail = _fetch_osv(identifier)
            severity: str | None = None
            if detail is not None:
                specific = detail.get("database_specific")
                if isinstance(specific, dict) and isinstance(specific.get("severity"), str):
                    severity = specific["severity"].lower()
            self._cache[identifier] = severity
            if severity is not None:
                return severity
        return "unknown"


def audit_requirements(target: Path) -> dict[str, Any]:
    """Run pip-audit against one hashed lock file and return its JSON report."""
    process = subprocess.run(
        [
            sys.executable,
            "-m",
            "pip_audit",
            "--requirement",
            str(target),
            "--format",
            "json",
            "--disable-pip",
            "--vulnerability-service",
            "osv",
        ],
        capture_output=True,
        text=True,
        check=False,
    )
    if process.returncode not in (0, 1):
        raise RuntimeError(
            f"pip-audit failed for {target.name} with exit code {process.returncode}: "
            f"{process.stderr.strip()}"
        )
    try:
        report = json.loads(process.stdout)
    except ValueError as exception:
        raise RuntimeError(
            f"pip-audit returned invalid JSON for {target.name}: {process.stderr.strip()}"
        ) from exception
    if not isinstance(report, dict):
        raise RuntimeError(f"pip-audit returned an unexpected report for {target.name}")
    return report


def findings_for(
    audit_file: str,
    report: dict[str, Any],
    severity_lookup: Callable[[dict[str, Any]], str],
) -> list[str]:
    """Return the findings at or above the gate threshold in one report."""
    findings: list[str] = []
    seen: set[tuple[str, str, str]] = set()
    for dependency in report.get("dependencies", []):
        if not isinstance(dependency, dict):
            continue
        name = str(dependency.get("name", "unknown"))
        version = str(dependency.get("version", "unknown"))
        vulnerabilities = dependency.get("vulns", [])
        if not isinstance(vulnerabilities, list):
            continue
        for vulnerability in vulnerabilities:
            if not isinstance(vulnerability, dict):
                continue
            identifier = str(vulnerability.get("id", "unknown"))
            key = (name, version, identifier)
            if key in seen:
                continue
            seen.add(key)
            severity = severity_lookup(vulnerability)
            if severity not in SEVERITIES and severity != "unknown":
                continue
            aliases = vulnerability.get("aliases", [])
            alias_text = (
                ", ".join(alias for alias in aliases if isinstance(alias, str))
                if isinstance(aliases, list)
                else ""
            )
            suffix = f" ({alias_text})" if alias_text else ""
            findings.append(
                f"{audit_file}: {name} {version} {severity}: {identifier}{suffix}"
            )
    return findings


def main(argv: list[str] | None = None) -> int:
    arguments = sys.argv[1:] if argv is None else argv
    targets = tuple(Path(value) for value in arguments) or DEFAULT_TARGETS
    lookup = SeverityLookup()
    findings: list[str] = []
    for target in targets:
        if not target.is_file():
            print(f"::error::requirements file {target} was not found.", file=sys.stderr)
            return 1
        try:
            report = audit_requirements(target)
        except RuntimeError as exception:
            print(f"::error::{exception}", file=sys.stderr)
            return 1
        findings.extend(findings_for(target.name, report, lookup.severity))

    for finding in findings:
        print(f"::error::{finding}")
    if findings:
        print(f"{len(findings)} high, critical or unknown Python advisory(ies) found.")
        return 1

    print("No high or critical Python advisories.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
