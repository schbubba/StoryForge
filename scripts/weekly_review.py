"""Open one weekly review cycle: five tracking issues and a hand-off.

The scheduled workflow runs this script on the default branch. The script is
idempotent for one cycle: a retry reuses the issues that already exist instead
of creating duplicates. It sends the hand-off only after all five issues exist
or are found.

The hand-off is one ``repository_dispatch`` event. The repository has no
machine-to-machine Freebuff endpoint, so a listener must subscribe to the event;
until one does, the five issues are the queue. See
``docs/design/weekly-review-cycle.md``.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
import urllib.error
import urllib.request
from collections.abc import Sequence
from dataclasses import dataclass
from datetime import UTC, date, datetime
from typing import Any, Protocol

API_URL = "https://api.github.com"
API_VERSION = "2022-11-28"
DISPATCH_EVENT = "storyforge-review-cycle"
TIMEOUT_SECONDS = 30.0
PAGE_SIZE = 100
# The issue list is bounded so an unexpected repository state fails loudly
# instead of scanning without end. 2,000 issues is many years of cycles.
MAX_ISSUE_PAGES = 20
CYCLE_PATTERN = re.compile(r"^\d{4}-W\d{2}$")
TITLE_PREFIX = "[review-cycle "
CYCLE_IN_TITLE = re.compile(r"^\[review-cycle (\d{4}-W\d{2})\]")
SHA_PATTERN = re.compile(r"^[0-9a-f]{7,40}$")


class CycleError(RuntimeError):
    """The cycle cannot be opened or is not safe to open."""


@dataclass(frozen=True)
class Review:
    """One review track of a cycle."""

    key: str
    title: str
    scope: str
    output: str
    restrictions: str


@dataclass(frozen=True)
class Issue:
    number: int
    url: str


REVIEWS: tuple[Review, ...] = (
    Review(
        key="code",
        title="Code review",
        scope=(
            "Review the Python service under `src/`, the Core and Conductor libraries, the App "
            "host and the Ops scripts for correctness, maintainability, architecture consistency, "
            "test gaps and regressions."
        ),
        output="Record each actionable finding as a new backlog issue.",
        restrictions="Do not change source code in this pass. Do not duplicate an open issue.",
    ),
    Review(
        key="security",
        title="Security review",
        scope=(
            "Review the application security boundaries and controls: authentication, "
            "authorization, secrets handling, data protection, network exposure and threat-model "
            "changes."
        ),
        output="Record each actionable finding as a new backlog issue.",
        restrictions="Do not change source code in this pass. Do not duplicate an open issue.",
    ),
    Review(
        key="python-packages",
        title="Python package security review",
        scope=(
            "Review the Python runtime, development and build dependencies: direct and transitive "
            "vulnerabilities, package health, version constraints and lockfiles, provenance and "
            "integrity, and whether each dependency is still needed."
        ),
        output=(
            "Record each actionable finding as a new backlog issue. Assess the dependency "
            "posture and the coverage of the automated audit, not the audit rows again."
        ),
        restrictions=(
            "Do not repeat the `Dependency audit` CI job. Do not change dependencies in this pass."
        ),
    ),
    Review(
        key="node-packages",
        title="Node package review",
        scope=(
            "Review the UI, build and test dependencies in the Node ecosystem: direct and "
            "transitive vulnerabilities, outdated or abandoned packages, dependency bloat, "
            "lockfile consistency, licensing and provenance, and unnecessary dependencies."
        ),
        output="Record each actionable finding as a new backlog issue.",
        restrictions="Do not change dependencies in this pass.",
    ),
    Review(
        key="documentation",
        title="Documentation review",
        scope=(
            "Compare `docs/` and the two README files with the implementation. Update the "
            "documentation where it is wrong, stale or missing."
        ),
        output=(
            "Start after the four audit tracks close. Review the same snapshot, and record a "
            "change accepted after the snapshot and its effect on the documentation. Update "
            "documentation only. Do not open backlog issues from this pass. Write a discrepancy "
            "that needs a code change in this issue, without opening an issue."
        ),
        restrictions="Documentation only: no source changes, no dependency changes, no new issues.",
    ),
)


@dataclass(frozen=True)
class CycleOutcome:
    """What one run did, for the log and the workflow summary."""

    cycle: str
    sha: str
    issues: tuple[Issue, ...]
    created: tuple[int, ...]
    reused: tuple[int, ...]
    skipped: str | None = None
    dispatched: bool = False


class Backend(Protocol):
    """The GitHub operations one cycle needs."""

    def open_cycles(self) -> set[str]: ...

    def cycle_issues(self, cycle: str) -> dict[str, Issue]: ...

    def create_issue(self, title: str, body: str) -> Issue: ...

    def dispatch(self, payload: dict[str, Any]) -> None: ...


def cycle_for(day: date) -> str:
    """Return the ISO-8601 week id for one UTC day."""
    year, week, _ = day.isocalendar()
    return f"{year}-W{week:02d}"


def issue_title(cycle: str, review: Review) -> str:
    return f"{TITLE_PREFIX}{cycle}] {review.title}"


def issue_body(cycle: str, sha: str, review: Review, index: int) -> str:
    return "\n".join(
        [
            f"<!-- storyforge-review-cycle:{cycle}:{review.key} -->",
            f"# {review.title} — review cycle {cycle}",
            "",
            f"- Cycle: `{cycle}`",
            f"- Snapshot commit: `{sha}`",
            f"- Track: {index} of {len(REVIEWS)}",
            "",
            "## Scope",
            "",
            review.scope,
            "",
            "## Expected output",
            "",
            review.output,
            "",
            "## Restrictions",
            "",
            review.restrictions,
            "",
            "## Cycle rules",
            "",
            f"- Review the recorded snapshot commit `{sha}`. Do not review a moving branch.",
            "- Keep this issue open until the review is done. Close it when the work "
            "is complete or reported as incomplete.",
            "- The other four tracks review the same snapshot. Do not wait for their "
            "results unless this track needs them.",
            "- Report a failure or an unfinished area in this issue. Do not call the cycle "
            "complete while work remains.",
            "",
        ]
    )


def open_cycle(backend: Backend, cycle: str, sha: str) -> CycleOutcome:
    """Create or reuse the five issues, then send the hand-off.

    An open issue from another cycle blocks the new cycle: two cycles must not
    run at the same time. A retry for the same cycle reuses its issues.
    """
    earlier = sorted(other for other in backend.open_cycles() if other != cycle)
    if earlier:
        return CycleOutcome(
            cycle=cycle,
            sha=sha,
            issues=(),
            created=(),
            reused=(),
            skipped=", ".join(earlier),
        )

    existing = backend.cycle_issues(cycle)
    issues: list[Issue] = []
    created: list[int] = []
    reused: list[int] = []
    for index, review in enumerate(REVIEWS, start=1):
        title = issue_title(cycle, review)
        known = existing.get(title)
        if known is not None:
            issues.append(known)
            reused.append(known.number)
            continue
        issue = backend.create_issue(title, issue_body(cycle, sha, review, index))
        issues.append(issue)
        created.append(issue.number)

    try:
        backend.dispatch(
            {
                "cycle": cycle,
                "sha": sha,
                "issues": [issue.number for issue in issues],
            }
        )
    except CycleError as exc:
        # The issues exist and are the queue; only the notification failed. Say
        # that plainly so an operator can retry without recreating them.
        raise CycleError(f"the five issues exist, but the hand-off failed: {exc}") from exc
    return CycleOutcome(
        cycle=cycle,
        sha=sha,
        issues=tuple(issues),
        created=tuple(created),
        reused=tuple(reused),
        dispatched=True,
    )


def render_summary(outcome: CycleOutcome) -> str:
    """Return the Markdown that the run prints and adds to the step summary."""
    lines = [
        f"## Review cycle {outcome.cycle}",
        "",
        f"Snapshot commit: `{outcome.sha}`",
        "",
    ]
    if outcome.skipped is not None:
        lines.extend(
            [
                f"Status: skipped. Cycle {outcome.skipped} still has open tracking issues.",
                "",
                "Close the open tracking issues of that cycle, then run this workflow again.",
            ]
        )
        return "\n".join(lines) + "\n"

    lines.extend(
        [
            f"Status: {len(outcome.issues)} tracking issues ready "
            f"({len(outcome.created)} created, {len(outcome.reused)} reused).",
            "",
            "| Track | Issue |",
            "|---|---|",
        ]
    )
    for review, issue in zip(REVIEWS, outcome.issues, strict=True):
        lines.append(f"| {review.title} | [#{issue.number}]({issue.url}) |")
    lines.extend(
        [
            "",
            f"Hand-off: `{DISPATCH_EVENT}` repository dispatch sent."
            if outcome.dispatched
            else "Hand-off: not sent.",
        ]
    )
    return "\n".join(lines) + "\n"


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
                "User-Agent": "storyforge-weekly-review",
                "X-GitHub-Api-Version": API_VERSION,
            },
        )
        try:
            with urllib.request.urlopen(request, timeout=TIMEOUT_SECONDS) as response:
                raw = response.read()
        except urllib.error.HTTPError as exc:
            detail = exc.read().decode("utf-8", "replace")[:500]
            raise CycleError(f"{method} {path} failed: HTTP {exc.code} {detail}") from exc
        except urllib.error.URLError as exc:
            raise CycleError(f"{method} {path} failed: {exc.reason}") from exc
        if not raw:
            return None
        try:
            return json.loads(raw.decode("utf-8"))
        except ValueError as exc:
            raise CycleError(f"{method} {path} returned invalid JSON") from exc

    def _issues(self, state: str) -> list[dict[str, Any]]:
        """List issues in one state, newest first, without pull requests."""
        issues: list[dict[str, Any]] = []
        for page in range(1, MAX_ISSUE_PAGES + 1):
            batch = (
                self._request(
                    "GET",
                    f"/repos/{self.repository}/issues"
                    f"?state={state}&per_page={PAGE_SIZE}&page={page}",
                )
                or []
            )
            issues.extend(issue for issue in batch if "pull_request" not in issue)
            if len(batch) < PAGE_SIZE:
                return issues
        raise CycleError(
            f"the repository has more than {MAX_ISSUE_PAGES * PAGE_SIZE} issues in state {state}"
        )

    def open_cycles(self) -> set[str]:
        cycles: set[str] = set()
        for issue in self._issues("open"):
            match = CYCLE_IN_TITLE.match(issue.get("title") or "")
            if match is not None:
                cycles.add(match.group(1))
        return cycles

    def cycle_issues(self, cycle: str) -> dict[str, Issue]:
        # Closed issues are included, so a retry after a finished review reuses
        # its issue instead of creating a second one. The exact title is the
        # key, because a title cannot change without breaking that match.
        wanted = f"{TITLE_PREFIX}{cycle}]"
        found: dict[str, Issue] = {}
        for issue in self._issues("all"):
            self._remember(found, issue, wanted)
        return found

    def _remember(self, found: dict[str, Issue], issue: dict[str, Any], wanted: str) -> None:
        title = issue.get("title") or ""
        number = issue.get("number")
        if "pull_request" in issue or not title.startswith(wanted) or not isinstance(number, int):
            return
        found.setdefault(
            title,
            Issue(number=number, url=issue.get("html_url") or self._issue_url(number)),
        )

    def _issue_url(self, number: int) -> str:
        return f"https://github.com/{self.repository}/issues/{number}"

    def create_issue(self, title: str, body: str) -> Issue:
        created = self._request(
            "POST", f"/repos/{self.repository}/issues", {"title": title, "body": body}
        )
        number = created["number"]
        return Issue(number=int(number), url=created.get("html_url") or self._issue_url(number))

    def dispatch(self, payload: dict[str, Any]) -> None:
        self._request(
            "POST",
            f"/repos/{self.repository}/dispatches",
            {"event_type": DISPATCH_EVENT, "client_payload": payload},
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
    parser.add_argument("--sha", required=True, help="snapshot commit the reviews use")
    parser.add_argument("--cycle", default=None, help="cycle id to retry; default is current week")
    parser.add_argument("--api-url", default=API_URL, help="GitHub API base URL")
    parser.add_argument(
        "--dry-run", action="store_true", help="print the plan and change nothing"
    )
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    args = build_parser().parse_args(argv)

    cycle = args.cycle or cycle_for(datetime.now(UTC).date())
    if not CYCLE_PATTERN.fullmatch(cycle):
        print(f"::error::cycle {cycle!r} is not YYYY-Www", file=sys.stderr)
        return 2
    if not SHA_PATTERN.fullmatch(args.sha):
        print("::error::sha is not a commit SHA", file=sys.stderr)
        return 2
    if "/" not in args.repository:
        print("::error::repository must be owner/repo", file=sys.stderr)
        return 2

    if args.dry_run:
        print(f"cycle {cycle}, snapshot {args.sha}")
        for index, review in enumerate(REVIEWS, start=1):
            print(f"{index}. {issue_title(cycle, review)}")
        print(f"hand-off: {DISPATCH_EVENT}")
        return 0

    token = os.environ.get("GITHUB_TOKEN")
    if not token:
        print("::error::GITHUB_TOKEN is not set", file=sys.stderr)
        return 2

    backend = GitHubBackend(args.repository, token, args.api_url)
    try:
        outcome = open_cycle(backend, cycle, args.sha)
    except CycleError as exc:
        print(f"::error::{exc}", file=sys.stderr)
        return 1

    summary = render_summary(outcome)
    print(summary)
    write_step_summary(summary)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
