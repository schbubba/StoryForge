"""Scan production sources for maintainability signals and update one report.

The nightly workflow runs this script on the tip of ``main``. It scans Python,
C#, and TypeScript production sources for objective size thresholds, applies
the checked-in baseline, and updates one open GitHub issue titled
``[nightly-review] Rolling maintainability report``. It does not create one
issue per finding and does not fail a run because findings exist.

The scan is deterministic and uses only the standard library. A finding's
fingerprint is its check and path (plus qualified name for a function), not a
line number, so line movement keeps the same identity. See
``docs/design/review-cadence.md`` for the review process and the weekly
maintainability track.
"""

from __future__ import annotations

import argparse
import ast
import json
import os
import re
import sys
import urllib.error
import urllib.request
from collections.abc import Sequence
from dataclasses import dataclass
from datetime import UTC, date, datetime
from pathlib import Path
from typing import Any, Protocol

API_URL = "https://api.github.com"
API_VERSION = "2022-11-28"
TIMEOUT_SECONDS = 30.0
PAGE_SIZE = 100
MAX_ISSUE_PAGES = 20
REPORT_TITLE = "[nightly-review] Rolling maintainability report"
REPORT_MARKER = "<!-- storyforge-nightly-review:report -->"
DEFAULT_BASELINE = ".github/nightly-review-baseline.json"
SHA_PATTERN = re.compile(r"^[0-9a-f]{7,40}$")

MAX_PYTHON_MODULE_LINES = 800
MAX_PYTHON_FUNCTION_LINES = 100
MAX_CSHARP_MODULE_LINES = 800
MAX_TYPESCRIPT_MODULE_LINES = 500

PYTHON_ROOTS = ("src", "scripts")
CSHARP_ROOT = "dotnet/src"
TYPESCRIPT_ROOT = "ui/src"
EXCLUDED_PARTS = frozenset({"__pycache__", "bin", "obj", "node_modules", "dist", "build"})
TYPE_SCRIPT_SUFFIXES = frozenset({".ts", ".tsx"})
TEST_SUFFIXES = (".test.ts", ".test.tsx", ".spec.ts", ".spec.tsx")


class NightlyError(RuntimeError):
    """The nightly report cannot be built or published."""


@dataclass(frozen=True)
class Finding:
    """One deterministic maintainability signal."""

    check: str
    path: str
    line: int
    fingerprint: str
    metric: int
    threshold: int
    message: str
    severity: str = "medium"


@dataclass(frozen=True)
class BaselineEntry:
    """One accepted finding, with its reason and expiry date."""

    fingerprint: str
    check: str
    path: str
    reason: str
    expires: date


@dataclass(frozen=True)
class Report:
    """The current scan after baseline classification."""

    sha: str
    report_date: date
    active: tuple[Finding, ...]
    baselined: tuple[Finding, ...]
    expired: tuple[BaselineEntry, ...]


@dataclass(frozen=True)
class Issue:
    number: int
    url: str
    body: str = ""


@dataclass(frozen=True)
class PublishOutcome:
    """What happened to the rolling report issue."""

    issue: Issue
    action: str


class Backend(Protocol):
    """The GitHub operations the nightly report needs."""

    def find_open_report(self) -> Issue | None: ...

    def create_report(self, body: str) -> Issue: ...

    def update_report(self, number: int, body: str) -> Issue: ...


def _normalise(path: str) -> str:
    return path.replace("\\", "/")


def _has_excluded_part(relative: Path) -> bool:
    return any(part in EXCLUDED_PARTS for part in relative.parts)


def _is_generated(relative: Path) -> bool:
    return any("generated" in part.lower() for part in relative.parts)


def _line_count(path: Path) -> int:
    return len(path.read_text(encoding="utf-8").splitlines())


def _python_fingerprint(path: str, symbol: str | None = None) -> str:
    fingerprint = f"python-module-size:{path}"
    return fingerprint if symbol is None else f"python-function-size:{path}:{symbol}"


def _module_finding(
    check: str,
    path: str,
    metric: int,
    threshold: int,
    fingerprint: str,
    kind: str,
) -> Finding:
    return Finding(
        check=check,
        path=path,
        line=1,
        fingerprint=fingerprint,
        metric=metric,
        threshold=threshold,
        message=f"`{path}` has {metric} {kind} (threshold {threshold}).",
    )


def _python_function_findings(path: str, source: str, full_path: Path) -> list[Finding]:
    try:
        tree = ast.parse(source, filename=str(full_path))
    except SyntaxError as exc:
        raise NightlyError(f"cannot parse Python file {path}: {exc}") from exc

    findings: list[Finding] = []

    def visit(node: ast.AST, parents: tuple[str, ...]) -> None:
        for child in ast.iter_child_nodes(node):
            if isinstance(child, ast.ClassDef):
                visit(child, (*parents, child.name))
                continue
            if isinstance(child, (ast.FunctionDef, ast.AsyncFunctionDef)):
                qualified = ".".join((*parents, child.name))
                decorators = [decorator.lineno for decorator in child.decorator_list]
                start = min([child.lineno, *decorators])
                end = child.end_lineno or child.lineno
                span = end - start + 1
                if span > MAX_PYTHON_FUNCTION_LINES:
                    finding_path = path
                    findings.append(
                        Finding(
                            check="python-function-size",
                            path=finding_path,
                            line=child.lineno,
                            fingerprint=_python_fingerprint(finding_path, qualified),
                            metric=span,
                            threshold=MAX_PYTHON_FUNCTION_LINES,
                            message=(
                                f"`{finding_path}:{child.lineno}` `{qualified}` spans "
                                f"{span} lines (threshold {MAX_PYTHON_FUNCTION_LINES})."
                            ),
                        )
                    )
                visit(child, (*parents, child.name))
                continue
            visit(child, parents)

    visit(tree, ())
    return findings


def _python_findings(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    for base in PYTHON_ROOTS:
        directory = root / base
        if not directory.is_dir():
            continue
        for full_path in sorted(directory.rglob("*.py")):
            relative = full_path.relative_to(root)
            if _has_excluded_part(relative) or _is_generated(relative):
                continue
            path = _normalise(relative.as_posix())
            source = full_path.read_text(encoding="utf-8")
            lines = len(source.splitlines())
            if lines > MAX_PYTHON_MODULE_LINES:
                findings.append(
                    _module_finding(
                        "python-module-size",
                        path,
                        lines,
                        MAX_PYTHON_MODULE_LINES,
                        _python_fingerprint(path),
                        "lines",
                    )
                )
            findings.extend(_python_function_findings(path, source, full_path))
    return findings


def _csharp_findings(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    directory = root / CSHARP_ROOT
    if not directory.is_dir():
        return findings
    for full_path in sorted(directory.rglob("*.cs")):
        relative = full_path.relative_to(root)
        if _has_excluded_part(relative) or _is_generated(relative):
            continue
        path = _normalise(relative.as_posix())
        lines = _line_count(full_path)
        if lines > MAX_CSHARP_MODULE_LINES:
            findings.append(
                _module_finding(
                    "csharp-module-size",
                    path,
                    lines,
                    MAX_CSHARP_MODULE_LINES,
                    f"csharp-module-size:{path}",
                    "lines",
                )
            )
    return findings


def _is_typescript_test(relative: Path) -> bool:
    name = relative.name
    if name.endswith(TEST_SUFFIXES):
        return True
    return any(part.lower() in {"test", "tests", "__tests__"} for part in relative.parts)


def _typescript_findings(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    directory = root / TYPESCRIPT_ROOT
    if not directory.is_dir():
        return findings
    for full_path in sorted(directory.rglob("*")):
        if not full_path.is_file() or full_path.suffix not in TYPE_SCRIPT_SUFFIXES:
            continue
        relative = full_path.relative_to(root)
        if (
            _has_excluded_part(relative)
            or _is_generated(relative)
            or _is_typescript_test(relative)
        ):
            continue
        path = _normalise(relative.as_posix())
        lines = _line_count(full_path)
        if lines > MAX_TYPESCRIPT_MODULE_LINES:
            findings.append(
                _module_finding(
                    "typescript-module-size",
                    path,
                    lines,
                    MAX_TYPESCRIPT_MODULE_LINES,
                    f"typescript-module-size:{path}",
                    "lines",
                )
            )
    return findings


def scan(root: Path) -> tuple[Finding, ...]:
    """Return every threshold signal in production sources, sorted by identity."""
    if not root.is_dir():
        raise NightlyError(f"source root is not a directory: {root}")
    findings = [
        *_python_findings(root),
        *_csharp_findings(root),
        *_typescript_findings(root),
    ]
    return tuple(sorted(findings, key=lambda finding: finding.fingerprint))


def load_baseline(path: Path) -> tuple[BaselineEntry, ...]:
    """Read and validate the suppression file. A missing default file is empty."""
    if not path.exists():
        return ()
    try:
        raw = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        raise NightlyError(f"cannot read baseline {path}: {exc}") from exc
    if not isinstance(raw, dict) or raw.get("schema_version") != 1:
        raise NightlyError(f"baseline {path} must be an object with schema_version 1")
    suppressions = raw.get("suppressions")
    if not isinstance(suppressions, list):
        raise NightlyError(f"baseline {path} must have a suppressions list")

    entries: list[BaselineEntry] = []
    seen: set[str] = set()
    required = ("fingerprint", "check", "path", "reason", "expires")
    for index, item in enumerate(suppressions):
        where = f"baseline {path} suppression {index}"
        if not isinstance(item, dict):
            raise NightlyError(f"{where} must be an object")
        for key in required:
            if not isinstance(item.get(key), str) or not item[key].strip():
                raise NightlyError(f"{where} needs a non-empty string {key!r}")
        fingerprint = item["fingerprint"]
        if fingerprint in seen:
            raise NightlyError(f"{where} repeats fingerprint {fingerprint!r}")
        seen.add(fingerprint)
        try:
            expires = date.fromisoformat(item["expires"])
        except ValueError as exc:
            raise NightlyError(f"{where} expires is not YYYY-MM-DD: {item['expires']!r}") from exc
        entries.append(
            BaselineEntry(
                fingerprint=fingerprint,
                check=item["check"],
                path=item["path"],
                reason=item["reason"],
                expires=expires,
            )
        )
    return tuple(sorted(entries, key=lambda entry: entry.fingerprint))


def classify(
    findings: Sequence[Finding],
    baseline: Sequence[BaselineEntry],
    today: date,
) -> tuple[tuple[Finding, ...], tuple[Finding, ...], tuple[BaselineEntry, ...]]:
    """Split findings into active and baselined, and report expired suppressions."""
    entries = {entry.fingerprint: entry for entry in baseline}
    active: list[Finding] = []
    baselined: list[Finding] = []
    for finding in findings:
        entry = entries.get(finding.fingerprint)
        if entry is not None and entry.expires >= today:
            baselined.append(finding)
        else:
            active.append(finding)
    expired = tuple(sorted(
        (entry for entry in baseline if entry.expires < today),
        key=lambda entry: entry.fingerprint,
    ))
    return tuple(active), tuple(baselined), expired


def build_report(
    root: Path,
    baseline_path: Path,
    sha: str,
    today: date,
) -> Report:
    findings = scan(root)
    baseline = load_baseline(baseline_path)
    active, baselined, expired = classify(findings, baseline, today)
    return Report(
        sha=sha,
        report_date=today,
        active=active,
        baselined=baselined,
        expired=expired,
    )


def _finding_impact(finding: Finding) -> tuple[str, str]:
    if finding.check == "python-function-size":
        return (
            "The function is long enough that local state, branches, and failure paths "
            "are hard to inspect or test in isolation.",
            "Extract cohesive helpers or simplify branches, or record an unexpired "
            "baseline entry with a reason.",
        )
    return (
        "The module exceeds the size threshold, which makes responsibility boundaries, "
        "review, and focused tests harder to keep clear.",
        "Extract a cohesive unit or record an unexpired baseline entry with a reason.",
    )


def render_report(report: Report) -> str:
    """Return the Markdown that goes to the report issue, log, and step summary."""
    lines = [
        REPORT_MARKER,
        "# Nightly maintainability report",
        "",
        f"- Snapshot commit: `{report.sha}`",
        f"- Report date: {report.report_date.isoformat()} (UTC)",
        f"- Active findings: {len(report.active)}",
        f"- Baselined findings: {len(report.baselined)}",
        f"- Expired suppressions: {len(report.expired)}",
        "",
        "## Active findings",
        "",
    ]
    if not report.active:
        lines.append("No active findings.")
    for finding in report.active:
        impact, recommendation = _finding_impact(finding)
        lines.extend(
            [
                f"### `{finding.fingerprint}`",
                "",
                f"- Severity: {finding.severity}",
                f"- Check: `{finding.check}`",
                f"- Location: `{finding.path}:{finding.line}`",
                f"- Evidence: {finding.message}",
                f"- Impact: {impact}",
                f"- Recommendation: {recommendation}",
                "",
            ]
        )
    if report.baselined:
        lines.extend(
            [
                "## Baselined findings",
                "",
                f"{len(report.baselined)} finding(s) match unexpired baseline suppressions.",
                "",
            ]
        )
    if report.expired:
        lines.extend(
            [
                "## Expired suppressions",
                "",
                "These entries no longer hide findings; each matching finding is active again.",
                "",
            ]
        )
        for entry in report.expired:
            lines.append(
                f"- `{entry.fingerprint}` (`{entry.check}`, `{entry.path}`): "
                f"expired {entry.expires.isoformat()}."
            )
        lines.append("")
    lines.extend(
        [
            "## Triage",
            "",
            "This report feeds the weekly Maintainability review track. It is not a gate, "
            "and findings do not fail this run. Before opening a backlog issue, search open "
            "issues for the fingerprint. No per-finding issues are created here.",
        ]
    )
    return "\n".join(lines) + "\n"


def publish_report(backend: Backend, body: str) -> PublishOutcome:
    """Create, update, or leave the single open rolling report issue."""
    existing = backend.find_open_report()
    if existing is None:
        return PublishOutcome(issue=backend.create_report(body), action="created")
    if existing.body == body:
        return PublishOutcome(issue=existing, action="unchanged")
    return PublishOutcome(issue=backend.update_report(existing.number, body), action="updated")


def render_summary(outcome: PublishOutcome, report: Report) -> str:
    """Return the short status block for the log and step summary."""
    action = {
        "created": "created",
        "updated": "updated",
        "unchanged": "unchanged",
    }[outcome.action]
    return "\n".join(
        [
            "## Nightly maintainability review",
            "",
            f"Snapshot commit: `{report.sha}`",
            "",
            f"Active findings: {len(report.active)}",
            f"Baselined findings: {len(report.baselined)}",
            f"Expired suppressions: {len(report.expired)}",
            "",
            f"Report issue: [#{outcome.issue.number}]({outcome.issue.url}) ({action}).",
            "",
        ]
    )


class GitHubBackend:
    """The GitHub REST calls, with no third-party client."""

    def __init__(self, repository: str, token: str, api_url: str = API_URL) -> None:
        self.repository = repository
        self.api_url = api_url.rstrip("/")
        self._token = token

    def _request(self, method: str, path: str, body: dict[str, Any] | None = None) -> Any:
        request = urllib.request.Request(
            f"{self.api_url}{path}",
            method=method,
            data=None if body is None else json.dumps(body).encode("utf-8"),
            headers={
                "Accept": "application/vnd.github+json",
                "Authorization": f"Bearer {self._token}",
                "Content-Type": "application/json",
                "User-Agent": "storyforge-nightly-review",
                "X-GitHub-Api-Version": API_VERSION,
            },
        )
        try:
            with urllib.request.urlopen(request, timeout=TIMEOUT_SECONDS) as response:
                raw = response.read()
        except urllib.error.HTTPError as exc:
            detail = exc.read().decode("utf-8", "replace")[:500]
            raise NightlyError(f"{method} {path} failed: HTTP {exc.code} {detail}") from exc
        except urllib.error.URLError as exc:
            raise NightlyError(f"{method} {path} failed: {exc.reason}") from exc
        if not raw:
            return None
        try:
            return json.loads(raw.decode("utf-8"))
        except ValueError as exc:
            raise NightlyError(f"{method} {path} returned invalid JSON") from exc

    def find_open_report(self) -> Issue | None:
        """Find the open issue with the exact rolling report title."""
        for page in range(1, MAX_ISSUE_PAGES + 1):
            batch = (
                self._request(
                    "GET",
                    f"/repos/{self.repository}/issues"
                    f"?state=open&per_page={PAGE_SIZE}&page={page}",
                )
                or []
            )
            for issue in batch:
                if "pull_request" in issue:
                    continue
                if issue.get("title") != REPORT_TITLE:
                    continue
                number = issue.get("number")
                if not isinstance(number, int):
                    continue
                return Issue(
                    number=number,
                    url=issue.get("html_url") or self._issue_url(number),
                    body=issue.get("body") or "",
                )
            if len(batch) < PAGE_SIZE:
                return None
        raise NightlyError(
            f"the repository has more than {MAX_ISSUE_PAGES * PAGE_SIZE} open issues"
        )

    def _issue_url(self, number: int) -> str:
        return f"https://github.com/{self.repository}/issues/{number}"

    def create_report(self, body: str) -> Issue:
        created = self._request(
            "POST",
            f"/repos/{self.repository}/issues",
            {"title": REPORT_TITLE, "body": body},
        )
        number = int(created["number"])
        return Issue(
            number=number,
            url=created.get("html_url") or self._issue_url(number),
            body=body,
        )

    def update_report(self, number: int, body: str) -> Issue:
        updated = self._request(
            "PATCH",
            f"/repos/{self.repository}/issues/{number}",
            {"body": body},
        )
        if not isinstance(updated, dict):
            updated = {}
        return Issue(
            number=number,
            url=updated.get("html_url") or self._issue_url(number),
            body=updated.get("body") or body,
        )


def write_step_summary(markdown: str) -> None:
    """Append the summary to the Actions step summary, when one is configured."""
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if not path:
        return
    with open(path, "a", encoding="utf-8") as handle:
        handle.write(markdown)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repository", required=True, help="owner/repo")
    parser.add_argument("--sha", required=True, help="snapshot commit to record")
    parser.add_argument("--root", default=".", help="repository checkout to scan")
    parser.add_argument(
        "--baseline",
        default=DEFAULT_BASELINE,
        help="baseline suppression file",
    )
    parser.add_argument("--api-url", default=API_URL, help="GitHub API base URL")
    parser.add_argument(
        "--dry-run", action="store_true", help="print the report and change nothing"
    )
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    args = build_parser().parse_args(argv)

    if not SHA_PATTERN.fullmatch(args.sha):
        print("::error::sha is not a commit SHA", file=sys.stderr)
        return 2
    if "/" not in args.repository:
        print("::error::repository must be owner/repo", file=sys.stderr)
        return 2
    root = Path(args.root)
    if not root.is_dir():
        print(f"::error::root is not a directory: {args.root}", file=sys.stderr)
        return 2
    baseline_path = Path(args.baseline)
    if args.baseline != DEFAULT_BASELINE and not baseline_path.is_file():
        print(f"::error::baseline not found: {args.baseline}", file=sys.stderr)
        return 2

    today = datetime.now(UTC).date()
    try:
        report = build_report(root, baseline_path, args.sha, today)
        body = render_report(report)
    except NightlyError as exc:
        print(f"::error::{exc}", file=sys.stderr)
        return 1

    if args.dry_run:
        print(body)
        print("dry run: no GitHub issue updated")
        return 0

    token = os.environ.get("GITHUB_TOKEN")
    if not token:
        print("::error::GITHUB_TOKEN is not set", file=sys.stderr)
        return 2

    backend = GitHubBackend(args.repository, token, args.api_url)
    try:
        outcome = publish_report(backend, body)
        summary = render_summary(outcome, report)
    except NightlyError as exc:
        print(f"::error::{exc}", file=sys.stderr)
        return 1

    print(body)
    print(summary)
    write_step_summary(body + "\n" + summary)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
