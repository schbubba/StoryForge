"""Sanitize coverage reports, record test counts and check the baseline.

Each stack's CI job writes raw collector output under ``coverage/raw/<stack>``.
This script reads that output, keeps only repo-relative source paths, writes a
sanitized report and Markdown summary under ``coverage/<stack>``, appends a
concise summary section to the GitHub step summary, and fails only when line coverage
drops below the committed baseline by more than the documented tolerance.

Usage:
    python scripts/coverage_summary.py --stack python \
        --input coverage/raw/python --output coverage/python \
        --baseline docs/quality/coverage-baseline.json

The output contains no local absolute paths. Raw collector files stay ignored
and are not uploaded as artifacts.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_BASELINE = ROOT / "docs" / "quality" / "coverage-baseline.json"

STACK_TOOLS = {
    "python": "pytest-cov 7.1.0 + coverage 7.18.0",
    "dotnet": "coverlet.collector 6.0.4",
    "ui": "@vitest/coverage-v8 4.1.12",
}

STACK_EXCLUSIONS = {
    "python": [
        "Measures production Python under src/inference only; tests and scripts are out of scope.",
        "Fake-only media engines in src/inference/media/fakes.py are excluded from "
        "production coverage claims.",
        "Optional speech engine packages (kokoro, soundfile), external model weights, "
        "device tests and live-provider runs are excluded.",
        "Integration YAML catalog data is data, not executable coverage.",
    ],
    "dotnet": [
        "Measures production C# under dotnet/src only; test projects and build output "
        "are excluded.",
        "Generated Kiota client code under InferencePlatform.Client.Generated is excluded.",
        "Opt-in LiveTests, device tests and package smoke tests are out of scope.",
    ],
    "ui": [
        "Measures handwritten TypeScript/TSX under ui/src only; tests, setup and declaration "
        "files are excluded.",
        "Generated API types under src/api/generated and build output under dist/ and "
        "dist-connect/ are excluded.",
        "jsdom component tests are measured; browser, device and live-host E2E tests are "
        "out of scope.",
    ],
}

DRIVE_PREFIX = re.compile(r"^[A-Za-z]:")


class CoverageError(RuntimeError):
    """A raw report is missing or not usable."""


def normalize_source_path(raw: str) -> str:
    """Return a repo-relative posix path and never a local absolute path."""
    value = raw.replace("\\", "/").strip().strip('"')
    if not value:
        raise CoverageError("empty source path in coverage report")
    root = ROOT.as_posix().rstrip("/")
    if value.lower().startswith(root.lower() + "/"):
        value = value[len(root) + 1 :]
    for anchor in ("dotnet/", "ui/", "src/", "tests/", "scripts/"):
        marker = "/" + anchor
        index = value.lower().find(marker)
        if index != -1:
            value = value[index + 1 :]
            break
    value = DRIVE_PREFIX.sub("", value).lstrip("/")
    value = re.sub(r"/\./+", "/", value)
    if not value or ".." in value.split("/"):
        raise CoverageError(f"unsupported source path in coverage report: {raw!r}")
    if not value.startswith(("dotnet/", "ui/", "src/", "tests/", "scripts/")):
        raise CoverageError(f"source path is outside the repository: {raw!r}")
    return value


def _percent(covered: int, total: int) -> float:
    return round(covered * 100.0 / total, 2) if total else 0.0


def _metric(files: dict[str, tuple[int, int]]) -> dict[str, Any]:
    total = sum(item[0] for item in files.values())
    covered = sum(item[1] for item in files.values())
    return {
        "linesTotal": total,
        "linesCovered": covered,
        "linePercent": _percent(covered, total),
    }


def _file_rows(files: dict[str, tuple[int, int]]) -> list[dict[str, Any]]:
    return [
        {
            "path": path,
            "linesTotal": total,
            "linesCovered": covered,
            "linePercent": _percent(covered, total),
        }
        for path, (total, covered) in sorted(files.items())
    ]


def _python_inputs(input_dir: Path) -> tuple[dict[str, tuple[int, int]], dict[str, int]]:
    coverage_path = input_dir / "coverage.json"
    if not coverage_path.is_file():
        raise CoverageError(f"missing Python coverage JSON: {coverage_path}")
    payload = json.loads(coverage_path.read_text(encoding="utf-8"))
    if not isinstance(payload, dict):
        raise CoverageError("Python coverage JSON is not an object")
    raw_files = payload.get("files") or {}
    if not isinstance(raw_files, dict):
        raise CoverageError("Python coverage JSON files is not an object")
    files: dict[str, tuple[int, int]] = {}
    for raw_path, entry in raw_files.items():
        path = normalize_source_path(str(raw_path))
        if not path.startswith("src/inference/"):
            continue
        if path.endswith("/fakes.py"):
            continue
        summary = entry.get("summary") if isinstance(entry, dict) else None
        if not isinstance(summary, dict):
            continue
        total = int(summary.get("num_statements") or 0)
        covered = int(summary.get("covered_lines") or 0)
        if total > 0:
            files[path] = (total, covered)
    if not files:
        raise CoverageError("Python coverage JSON has no src/inference files")

    junit_path = input_dir / "junit.xml"
    if not junit_path.is_file():
        raise CoverageError(f"missing Python JUnit XML: {junit_path}")
    suite = ET.parse(junit_path).getroot()
    suites = [item for item in suite.iter() if item.tag.endswith("testsuite")]
    tests = sum(int(item.attrib.get("tests", 0)) for item in suites)
    failures = sum(int(item.attrib.get("failures", 0)) for item in suites)
    errors = sum(int(item.attrib.get("errors", 0)) for item in suites)
    skipped = sum(int(item.attrib.get("skipped", 0)) for item in suites)
    if tests <= 0:
        raise CoverageError("Python JUnit XML has no tests")
    return files, {
        "total": tests,
        "passed": max(0, tests - failures - errors - skipped),
        "failures": failures,
        "errors": errors,
        "skipped": skipped,
    }


def _dotnet_inputs(input_dir: Path) -> tuple[dict[str, tuple[int, int]], dict[str, int]]:
    cobertura_paths = sorted(input_dir.rglob("coverage.cobertura.xml"))
    if not cobertura_paths:
        raise CoverageError(f"no Cobertura reports under {input_dir}")
    measured: dict[str, dict[int, int]] = {}
    seen_digests: set[str] = set()
    for path in cobertura_paths:
        raw = path.read_bytes()
        digest = hashlib.sha256(raw).hexdigest()
        if digest in seen_digests:
            continue
        seen_digests.add(digest)
        root = ET.fromstring(raw)
        base_source = ""
        sources = [
            item.text.strip()
            for item in root.iter()
            if item.tag.endswith("source") and item.text and item.text.strip()
        ]
        if sources:
            try:
                base_source = normalize_source_path(sources[0]).rstrip("/") + "/"
            except CoverageError:
                base_source = ""
        for element in root.iter():
            if not element.tag.endswith("class"):
                continue
            raw_filename = element.attrib.get("filename")
            if not raw_filename:
                continue
            combined = str(raw_filename)
            if (
                base_source
                and not DRIVE_PREFIX.match(combined)
                and not combined.startswith(("/", "dotnet/", "src/"))
            ):
                combined = base_source + combined
            try:
                filename = normalize_source_path(combined)
            except CoverageError:
                continue
            if filename.startswith("src/"):
                filename = "dotnet/" + filename
            if not filename.startswith("dotnet/src/"):
                continue
            if (
                "InferencePlatform.Client.Generated" in filename
                or "/obj/" in filename
                or "/bin/" in filename
                or filename.endswith(".g.cs")
            ):
                continue
            line_map = measured.setdefault(filename, {})
            for line in element.iter():
                if not line.tag.endswith("line"):
                    continue
                number = line.attrib.get("number")
                hits = line.attrib.get("hits")
                if number is None or hits is None:
                    continue
                line_number = int(number)
                line_map[line_number] = line_map.get(line_number, 0) + int(hits)
    files = {
        filename: (len(line_map), sum(1 for hits in line_map.values() if hits > 0))
        for filename, line_map in measured.items()
        if line_map
    }
    if not files:
        raise CoverageError("Cobertura reports have no production dotnet/src lines")

    trx_paths = sorted(input_dir.rglob("*.trx"))
    if not trx_paths:
        raise CoverageError(f"no TRX test reports under {input_dir}")
    totals = {"total": 0, "passed": 0, "failures": 0, "errors": 0, "skipped": 0}
    for path in trx_paths:
        root = ET.parse(path).getroot()
        counters = next(
            (item for item in root.iter() if item.tag.endswith("Counters")), None
        )
        if counters is None:
            raise CoverageError(f"TRX report has no Counters: {path.name}")
        totals["total"] += int(counters.attrib.get("total", 0))
        totals["passed"] += int(counters.attrib.get("passed", 0))
        totals["failures"] += sum(
            int(counters.attrib.get(name, 0)) for name in ("failed", "timeout", "aborted")
        )
        totals["errors"] += int(counters.attrib.get("error", 0))
        totals["skipped"] += int(counters.attrib.get("notExecuted", 0))
    if totals["total"] <= 0:
        raise CoverageError("TRX reports have no tests")
    return files, totals


def _ui_inputs(input_dir: Path) -> tuple[dict[str, tuple[int, int]], dict[str, int]]:
    summary_path = input_dir / "coverage-summary.json"
    if not summary_path.is_file():
        raise CoverageError(f"missing UI coverage summary: {summary_path}")
    payload = json.loads(summary_path.read_text(encoding="utf-8"))
    if not isinstance(payload, dict):
        raise CoverageError("UI coverage summary is not an object")
    files: dict[str, tuple[int, int]] = {}
    for raw_path, entry in payload.items():
        if raw_path == "total" or not isinstance(entry, dict):
            continue
        path = normalize_source_path(str(raw_path))
        if path.startswith("src/"):
            path = "ui/" + path
        if not path.startswith("ui/src/"):
            continue
        if (
            "/api/generated/" in path
            or "/test/" in path
            or re.search(r"\.test\.(ts|tsx)$", path)
            or path.endswith(".d.ts")
        ):
            continue
        lines = entry.get("lines")
        if not isinstance(lines, dict):
            continue
        total = int(lines.get("total") or 0)
        covered = int(lines.get("covered") or 0)
        if total > 0:
            files[path] = (total, covered)
    if not files:
        raise CoverageError("UI coverage summary has no ui/src files")

    results_path = input_dir / "vitest-results.json"
    if not results_path.is_file():
        raise CoverageError(f"missing Vitest JSON results: {results_path}")
    results = json.loads(results_path.read_text(encoding="utf-8"))
    if not isinstance(results, dict):
        raise CoverageError("Vitest JSON results is not an object")
    tests = int(results.get("numTotalTests") or 0)
    if tests <= 0:
        raise CoverageError("Vitest results have no tests")
    return files, {
        "total": tests,
        "passed": int(results.get("numPassedTests") or 0),
        "failures": int(results.get("numFailedTests") or 0),
        "errors": 0,
        "skipped": int(results.get("numPendingTests") or 0)
        + int(results.get("numTodoTests") or 0),
    }


def _validate_baseline(payload: Any, label: str) -> dict[str, Any]:
    if not isinstance(payload, dict) or payload.get("schemaVersion") != 1:
        raise CoverageError(f"unsupported coverage baseline schema: {label}")
    policy = payload.get("policy")
    if not isinstance(policy, dict):
        raise CoverageError(f"coverage baseline has no policy map: {label}")
    tolerance = policy.get("tolerancePoints")
    if (
        isinstance(tolerance, bool)
        or not isinstance(tolerance, (int, float))
        or tolerance < 0
    ):
        raise CoverageError(f"coverage baseline has no valid tolerancePoints: {label}")
    stacks = payload.get("stacks")
    if not isinstance(stacks, dict):
        raise CoverageError(f"coverage baseline has no stacks map: {label}")
    for name, entry in stacks.items():
        if not isinstance(entry, dict):
            raise CoverageError(f"coverage baseline stack {name} is not a map: {label}")
        line_percent = entry.get("linePercent")
        if (
            isinstance(line_percent, bool)
            or not isinstance(line_percent, (int, float))
            or not 0 <= line_percent <= 100
        ):
            raise CoverageError(
                f"coverage baseline stack {name} has no valid linePercent: {label}"
            )
    return payload


def _load_baseline(path: Path) -> dict[str, Any]:
    if not path.is_file():
        raise CoverageError(f"missing coverage baseline: {path}")
    payload = json.loads(path.read_text(encoding="utf-8"))
    return _validate_baseline(payload, str(path))


def _render_markdown(report: dict[str, Any], *, files: bool = True) -> str:
    metrics = report["lines"]
    tests = report["tests"]
    baseline = report["baseline"]
    lines = [
        f"# {report['stack']} coverage report",
        "",
        f"- Tool: {report['tool']}",
        f"- Source revision: {report.get('sourceRevision', 'not recorded')}",
        (
            f"- Line coverage: **{metrics['linePercent']:.2f}%** "
            f"({metrics['linesCovered']}/{metrics['linesTotal']} lines)"
        ),
        (
            f"- Baseline: {baseline['linePercent']:.2f}%; delta "
            f"{baseline['deltaPoints']:+.2f} points; tolerance "
            f"{baseline['tolerancePoints']:.2f} points; status **{baseline['status']}**"
        ),
        (
            f"- Tests: {tests['total']} total, {tests['passed']} passed, "
            f"{tests['failures']} failed, {tests['errors']} errors, "
            f"{tests['skipped']} skipped"
        ),
        (
            f"- Baseline tests recorded: {baseline['testsTotal']} total, "
            f"{baseline['testsSkipped']} skipped"
        ),
        "",
        "Coverage is line coverage from the automated suites in this stack. It is",
        "an engineering baseline, not a claim that the product is fully covered.",
        "",
        "## Scope and exclusions",
        "",
    ]
    for item in report["exclusions"]:
        lines.append(f"- {item}")
    lines.append("")
    if files:
        lines.extend(
            [
                "## Files",
                "",
                "| File | Lines | Covered | Percent |",
                "| --- | --- | --- | --- |",
            ]
        )
        for item in report["files"]:
            lines.append(
                f"| `{item['path']}` | {item['linesTotal']} | "
                f"{item['linesCovered']} | {item['linePercent']:.2f}% |"
            )
        lines.append("")
    return "\n".join(lines)


def summarize(
    stack: str,
    input_dir: Path,
    baseline: dict[str, Any],
    source_revision: str | None,
) -> dict[str, Any]:
    loaders = {
        "python": _python_inputs,
        "dotnet": _dotnet_inputs,
        "ui": _ui_inputs,
    }
    files, tests = loaders[stack](input_dir)
    metrics = _metric(files)
    validated = _validate_baseline(baseline, "baseline")
    stack_baseline = validated["stacks"].get(stack)
    if not isinstance(stack_baseline, dict):
        raise CoverageError(f"coverage baseline has no {stack} entry")
    baseline_percent = float(stack_baseline["linePercent"])
    tolerance = float(validated["policy"]["tolerancePoints"])
    delta = round(metrics["linePercent"] - baseline_percent, 2)
    status = "regressed" if metrics["linePercent"] < baseline_percent - tolerance else "ok"
    report: dict[str, Any] = {
        "schemaVersion": 1,
        "stack": stack,
        "tool": STACK_TOOLS[stack],
        "lines": metrics,
        "tests": tests,
        "baseline": {
            "linePercent": baseline_percent,
            "deltaPoints": delta,
            "tolerancePoints": tolerance,
            "status": status,
            "testsTotal": int(stack_baseline.get("tests", 0)),
            "testsSkipped": int(stack_baseline.get("skipped", 0)),
        },
        "exclusions": STACK_EXCLUSIONS[stack],
        "files": _file_rows(files),
    }
    if source_revision:
        report["sourceRevision"] = source_revision
    return report


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--stack", choices=sorted(STACK_TOOLS), required=True)
    parser.add_argument("--input", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--baseline", type=Path, default=DEFAULT_BASELINE)
    parser.add_argument("--summary-file", type=Path, default=None)
    parser.add_argument("--source-revision", default=None)
    arguments = parser.parse_args(argv)
    try:
        baseline = _load_baseline(arguments.baseline)
        report = summarize(
            arguments.stack,
            arguments.input,
            baseline,
            arguments.source_revision,
        )
    except (CoverageError, OSError, ET.ParseError, ValueError, KeyError) as error:
        print(f"::error::coverage report failed: {error}", file=sys.stderr)
        return 1

    arguments.output.mkdir(parents=True, exist_ok=True)
    (arguments.output / "coverage.json").write_text(
        json.dumps(report, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )
    (arguments.output / "summary.md").write_text(_render_markdown(report), encoding="utf-8")
    concise = _render_markdown(report, files=False)
    if arguments.summary_file:
        arguments.summary_file.parent.mkdir(parents=True, exist_ok=True)
        with arguments.summary_file.open("a", encoding="utf-8") as handle:
            handle.write("\n" + concise + "\n")
    metrics = report["lines"]
    print(
        f"{arguments.stack}: {metrics['linePercent']:.2f}% "
        f"({metrics['linesCovered']}/{metrics['linesTotal']} lines), "
        f"baseline {report['baseline']['linePercent']:.2f}%, "
        f"status {report['baseline']['status']}"
    )
    if report["baseline"]["status"] == "regressed":
        print(
            f"::error::{arguments.stack} line coverage dropped below the baseline "
            f"by more than {report['baseline']['tolerancePoints']:.2f} points",
            file=sys.stderr,
        )
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
