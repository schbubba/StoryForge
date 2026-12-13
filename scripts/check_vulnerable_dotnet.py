"""Fail when a .NET package has a high or critical advisory.

CI runs this so the next vulnerable transitive package cannot arrive silently.
It reads the JSON form of ``dotnet list package --vulnerable`` and names every
finding, including the advisory URL. An optional argument selects a different
solution or project, which makes the gate testable against a temporary pin.
"""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_TARGET = ROOT / "dotnet" / "InferencePlatform.sln"
SEVERITIES = frozenset({"critical", "high"})


def main() -> int:
    target = Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_TARGET
    process = subprocess.run(
        [
            "dotnet",
            "list",
            str(target),
            "package",
            "--vulnerable",
            "--include-transitive",
            "--format",
            "json",
        ],
        capture_output=True,
        text=True,
        check=True,
    )
    output = process.stdout
    report = json.loads(output[output.index("{") :])
    findings: list[str] = []
    for project in report.get("projects", []):
        for framework in project.get("frameworks", []):
            for section in ("topLevelPackages", "transitivePackages"):
                for package in framework.get(section, []):
                    for advisory in package.get("vulnerabilities", []):
                        severity = str(advisory.get("severity", ""))
                        if severity.lower() in SEVERITIES:
                            findings.append(
                                f"{package.get('id')} "
                                f"{package.get('resolvedVersion')} {severity}: "
                                f"{advisory.get('advisoryurl')}"
                            )

    for finding in findings:
        print(f"::error::{finding}")
    if findings:
        print(f"{len(findings)} high or critical .NET advisory(ies) found.")
        return 1

    print("No high or critical .NET advisories.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
