"""Open one weekly review cycle and report its state.

The scheduled workflow runs this script in ``open`` mode on Thursday and in
``check`` mode on Thursday night. Opening is idempotent for one cycle: a retry
reuses the issues that already exist instead of creating duplicates. It sends
the hand-off only after all tracking issues exist or are found. Checking reports
the closed and open tracks, an earlier open cycle, and any week with no tracking
issues.

The hand-off is one ``repository_dispatch`` event plus one recorded marker
comment on each tracking issue. The repository has no machine-to-machine
Freebuff endpoint and no listener, so a person or agent picks the issues up
manually; the marker proves the dispatch was sent. See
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
from datetime import UTC, date, datetime, timedelta
from typing import Any, Protocol

API_URL = "https://api.github.com"
API_VERSION = "2022-11-28"
DISPATCH_EVENT = "storyforge-review-cycle"
HANDOFF_MARKER_PREFIX = "<!-- storyforge-review-handoff:"
TIMEOUT_SECONDS = 30.0
PAGE_SIZE = 100
# The issue list is bounded so an unexpected repository state fails loudly
# instead of scanning without end. 2,000 issues is many years of cycles.
MAX_ISSUE_PAGES = 20
CYCLE_PATTERN = re.compile(r"^\d{4}-W\d{2}$")
TITLE_PREFIX = "[review-cycle "
CYCLE_IN_TITLE = re.compile(r"^\[review-cycle (\d{4}-W\d{2})\]")
SHA_PATTERN = re.compile(r"^[0-9a-f]{7,40}$")
# The gap scan is bounded so an old repository cannot produce a huge report.
GAP_LOOKBACK_WEEKS = 52
NUMBER_WORDS = {5: "five", 6: "six"}


def _count_word(count: int) -> str:
    """Return a readable count for the cycle's prose."""
    return NUMBER_WORDS.get(count, str(count))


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
    closed: bool = False


@dataclass(frozen=True)
class TrackStatus:
    """One review track of one cycle, and the issue that carries it."""

    review: Review
    issue: Issue | None

    @property
    def closed(self) -> bool:
        return self.issue is not None and self.issue.closed

    @property
    def open(self) -> bool:
        return self.issue is not None and not self.issue.closed

    @property
    def missing(self) -> bool:
        return self.issue is None


@dataclass(frozen=True)
class CycleStatus:
    """The review tracks of one cycle and their issue states."""

    cycle: str
    tracks: tuple[TrackStatus, ...]

    @property
    def closed_count(self) -> int:
        return sum(1 for track in self.tracks if track.closed)

    @property
    def open_count(self) -> int:
        return sum(1 for track in self.tracks if track.open)

    @property
    def missing_count(self) -> int:
        return sum(1 for track in self.tracks if track.missing)

    @property
    def complete(self) -> bool:
        return self.missing_count == 0 and self.open_count == 0


@dataclass(frozen=True)
class StatusReport:
    """What one status check knows: the cycle, the hand-off, earlier cycles and gaps."""

    current: CycleStatus
    earlier_open: tuple[CycleStatus, ...]
    missed_weeks: tuple[str, ...]
    handoff: bool = False

    @property
    def missing_handoff(self) -> bool:
        """The issues exist but no hand-off marker was recorded."""
        return self.current.missing_count == 0 and not self.handoff

    @property
    def out_of_order_documentation(self) -> bool:
        """The documentation track closed while an audit track is still open."""
        documentation = next(
            track for track in self.current.tracks if track.review.key == "documentation"
        )
        audits = (
            track for track in self.current.tracks if track.review.key != "documentation"
        )
        return documentation.closed and any(track.open for track in audits)

    @property
    def needs_attention(self) -> bool:
        return bool(self.problems())

    def problems(self) -> list[str]:
        """What the Thursday night check fails on, in a stable order."""
        messages: list[str] = []
        if self.current.missing_count > 0:
            missing = self.current.missing_count
            messages.append(
                f"cycle {self.current.cycle} has {missing} missing tracking issue(s)"
            )
        elif self.missing_handoff:
            messages.append(f"cycle {self.current.cycle} has no hand-off record")
        if self.out_of_order_documentation:
            messages.append(
                f"cycle {self.current.cycle} documentation track closed before the audit tracks"
            )
        return messages


REVIEWS: tuple[Review, ...] = (
    Review(
        key="code",
        title="Code review",
        scope=(
            "Review the Python service under `src/`, the Core and Conductor libraries, the App "
            "host and the Ops scripts for correctness, regressions, contract behavior and "
            "test gaps. Leave long-term maintainability and architecture consistency to the "
            "maintainability track."
        ),
        output="Record each actionable finding as a new backlog issue.",
        restrictions="Do not change source code in this pass. Do not duplicate an open issue.",
    ),
    Review(
        key="maintainability",
        title="Maintainability review",
        scope=(
            "Review the repository for long-term maintainability: complexity, duplication, "
            "coupling, responsibility boundaries, dead or redundant code, inconsistent "
            "patterns, testability and fixtures, configuration and API extensibility, and "
            "architecture or documentation drift. Use the checklist, evidence rules and "
            "finding format in `docs/design/review-cadence.md`, and start from the active "
            "findings in the latest nightly maintainability report."
        ),
        output=(
            "Record each actionable finding as a new backlog issue in the format in "
            "`docs/design/review-cadence.md`. Include the nightly fingerprint when one "
            "exists. State path or location, evidence, impact, recommendation and severity."
        ),
        restrictions=(
            "Do not change source code in this pass. Do not duplicate an open issue. Do not "
            "report style preferences without evidence. Do not repeat the code correctness "
            "or security tracks."
        ),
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
            "Start after all audit tracks close. Review the same snapshot, and record a "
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

    def all_cycles(self) -> dict[str, dict[str, Issue]]: ...

    def create_issue(self, title: str, body: str) -> Issue: ...

    def dispatch(self, payload: dict[str, Any]) -> None: ...

    def handoff_recorded(self, cycle: str, issues: Sequence[Issue]) -> bool: ...

    def record_handoff(self, cycle: str, sha: str, issues: Sequence[Issue]) -> None: ...


def cycle_for(day: date) -> str:
    """Return the ISO-8601 week id for one UTC day."""
    year, week, _ = day.isocalendar()
    return f"{year}-W{week:02d}"


def issue_title(cycle: str, review: Review) -> str:
    return f"{TITLE_PREFIX}{cycle}] {review.title}"


def handoff_marker(cycle: str) -> str:
    """The hidden marker that proves the hand-off for one cycle was sent."""
    return f"{HANDOFF_MARKER_PREFIX}{cycle} -->"


def handoff_comment(cycle: str, sha: str) -> str:
    """The marker comment added to each tracking issue after the dispatch."""
    return "\n".join(
        [
            handoff_marker(cycle),
            f"Cycle `{cycle}` hand-off: sent `{DISPATCH_EVENT}` for snapshot `{sha}`.",
            "",
            "No listener subscribes to the event yet. A person or agent picks the "
            "tracking issues up from the queue.",
        ]
    )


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
            f"- The other {_count_word(len(REVIEWS) - 1)} tracks review the same snapshot. "
            "Do not wait for their results unless this track needs them.",
            "- Report a failure or an unfinished area in this issue. Do not call the cycle "
            "complete while work remains.",
            (
                "- Gate: start this documentation review only after the "
                f"{_count_word(len(REVIEWS) - 1)} audit tracks are closed. Closing this "
                "issue early fails the Thursday night check."
                if review.key == "documentation"
                else "- The documentation track starts after the "
                f"{_count_word(len(REVIEWS) - 1)} audit tracks close."
            ),
            "",
        ]
    )


def open_cycle(backend: Backend, cycle: str, sha: str) -> CycleOutcome:
    """Create or reuse the review issues, then send the hand-off.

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
        # that plainly so an operator can retry without recreating them. No
        # marker is recorded, so the Thursday night check reports the missing hand-off.
        count = _count_word(len(REVIEWS))
        raise CycleError(f"the {count} issues exist, but the hand-off failed: {exc}") from exc
    try:
        backend.record_handoff(cycle, sha, issues)
    except CycleError as exc:
        count = _count_word(len(REVIEWS))
        raise CycleError(
            f"the hand-off was sent, but its record on the {count} issues failed: {exc}"
        ) from exc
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
            f"Hand-off: `{DISPATCH_EVENT}` repository dispatch sent and recorded on the issues."
            if outcome.dispatched
            else "Hand-off: not sent.",
        ]
    )
    return "\n".join(lines) + "\n"


def status_for(cycle: str, issues: dict[str, Issue]) -> CycleStatus:
    """Pair each review track with the issue that carries it, if any."""
    return CycleStatus(
        cycle=cycle,
        tracks=tuple(
            TrackStatus(review=review, issue=issues.get(issue_title(cycle, review)))
            for review in REVIEWS
        ),
    )


def monday_of(cycle: str) -> date:
    """Return the Monday that starts one ISO-8601 week."""
    year, week = cycle.split("-W")
    return date.fromisocalendar(int(year), int(week), 1)


def _earliest_cycle(tracked: set[str], target: date) -> date:
    """Return the start of the earliest tracked week before ``target``."""
    start = target
    for cycle in tracked:
        try:
            monday = monday_of(cycle)
        except ValueError:
            continue
        if monday < start:
            start = monday
    return start


def missed_weeks(tracked: set[str], cycle: str) -> tuple[str, ...]:
    """Return weeks before ``cycle`` that have no tracking issues.

    The scan stops at the earliest tracked cycle and at ``GAP_LOOKBACK_WEEKS``,
    so an old repository cannot produce an endless report.
    """
    target = monday_of(cycle)
    start = max(target - timedelta(weeks=GAP_LOOKBACK_WEEKS), _earliest_cycle(tracked, target))
    gaps: list[str] = []
    day = start
    while day < target:
        week = cycle_for(day)
        if week not in tracked:
            gaps.append(week)
        day += timedelta(weeks=1)
    return tuple(gaps)


def collect_status(backend: Backend, cycle: str) -> StatusReport:
    """Read every cycle and report the current one, open cycles and gaps."""
    cycles = backend.all_cycles()
    current = status_for(cycle, cycles.get(cycle, {}))
    issues = [track.issue for track in current.tracks if track.issue is not None]
    return StatusReport(
        current=current,
        earlier_open=tuple(
            status_for(other, issues)
            for other, issues in sorted(cycles.items())
            if other < cycle and any(not issue.closed for issue in issues.values())
        ),
        missed_weeks=missed_weeks(set(cycles), cycle),
        handoff=bool(issues) and backend.handoff_recorded(cycle, issues),
    )


def render_status(report: StatusReport) -> str:
    """Return the Markdown status block for the log and the step summary."""
    current = report.current
    lines = [f"## Review cycle {current.cycle} status", ""]
    if current.missing_count == len(REVIEWS):
        lines.extend(["Status: no tracking issues. The weekly run did not open this cycle.", ""])
    elif current.complete and report.handoff:
        lines.extend([f"Status: complete. All {len(REVIEWS)} tracks are closed.", ""])
    elif current.complete:
        lines.extend(
            [
                f"Status: all {len(REVIEWS)} tracks are closed, hand-off not recorded.",
                "",
            ]
        )
    else:
        lines.extend(
            [
                f"Status: {current.closed_count} of {len(REVIEWS)} tracks closed, "
                f"{current.open_count} open, {current.missing_count} missing.",
                "",
            ]
        )

    lines.extend(["| Track | Issue | State |", "|---|---|---|"])
    for track in current.tracks:
        if track.issue is None:
            lines.append(f"| {track.review.title} | - | missing |")
            continue
        state = "closed" if track.closed else "open"
        lines.append(
            f"| {track.review.title} | [#{track.issue.number}]({track.issue.url}) | {state} |"
        )

    if current.missing_count < len(REVIEWS):
        handoff = "recorded" if report.handoff else "not recorded"
        lines.extend(["", f"Hand-off: {handoff}."])
    if report.out_of_order_documentation:
        lines.extend(
            [
                "",
                "The documentation track closed while the audit tracks are still open. "
                f"It must start after the {_count_word(len(REVIEWS) - 1)} audit tracks close.",
            ]
        )

    if report.earlier_open:
        lines.extend(["", "### Earlier cycles still open", ""])
        for earlier in report.earlier_open:
            lines.append(
                f"- {earlier.cycle}: {earlier.open_count} open, "
                f"{earlier.closed_count} closed, {earlier.missing_count} missing."
            )

    if report.missed_weeks:
        lines.extend(["", "### Weeks with no tracking issues", ""])
        for week in report.missed_weeks:
            lines.append(f"- {week}: no tracking issues.")

    if report.needs_attention:
        lines.extend(["", "A missing track, a missing hand-off record or an early "
                      "documentation track fails the Thursday night check."])
    return "\n".join(lines) + "\n"


def report_status(backend: Backend, cycle: str, *, strict: bool = True) -> int:
    """Print the status, write the summary and annotate what needs attention.

    ``strict`` is the Thursday night check: a missing track fails the run. The
    open run passes ``strict=False`` because a skipped cycle is a known state,
    not a defect in that run.
    """
    report = collect_status(backend, cycle)
    text = render_status(report)
    print(text)
    write_step_summary(text)

    # An open track is the normal state during the week. Only the Thursday night
    # check warns about it; the open run would warn about the issues it just made.
    if strict:
        for track in report.current.tracks:
            if track.open:
                print(f"::warning::cycle {cycle} track {track.review.title} is still open")
    for week in report.missed_weeks:
        print(f"::warning::cycle {week} has no tracking issues")
    for earlier in report.earlier_open:
        print(f"::warning::cycle {earlier.cycle} still has {earlier.open_count} open track(s)")
    problems = report.problems()
    for detail in problems:
        if strict:
            print(f"::error::{detail}")
        else:
            print(f"::warning::{detail}")
    return 1 if strict and problems else 0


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
        return self.all_cycles().get(cycle, {})

    def all_cycles(self) -> dict[str, dict[str, Issue]]:
        """Group every tracking issue by cycle, open and closed."""
        cycles: dict[str, dict[str, Issue]] = {}
        for issue in self._issues("all"):
            title = issue.get("title") or ""
            number = issue.get("number")
            match = CYCLE_IN_TITLE.match(title)
            if match is None or not isinstance(number, int):
                continue
            cycles.setdefault(match.group(1), {}).setdefault(
                title,
                Issue(
                    number=number,
                    url=issue.get("html_url") or self._issue_url(number),
                    closed=issue.get("state") == "closed",
                ),
            )
        return cycles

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

    def _comments(self, number: int) -> list[dict[str, Any]]:
        """Every comment on one issue."""
        comments: list[dict[str, Any]] = []
        for page in range(1, MAX_ISSUE_PAGES + 1):
            batch = (
                self._request(
                    "GET",
                    f"/repos/{self.repository}/issues/{number}/comments"
                    f"?per_page={PAGE_SIZE}&page={page}",
                )
                or []
            )
            comments.extend(batch)
            if len(batch) < PAGE_SIZE:
                return comments
        raise CycleError(
            f"issue {number} has more than {MAX_ISSUE_PAGES * PAGE_SIZE} comments"
        )

    def handoff_recorded(self, cycle: str, issues: Sequence[Issue]) -> bool:
        """True when every tracking issue carries the hand-off marker for the cycle."""
        if not issues:
            return False
        marker = handoff_marker(cycle)
        for issue in issues:
            if not self._has_marker(issue.number, marker):
                return False
        return True

    def _has_marker(self, number: int, marker: str) -> bool:
        return any(
            marker in (comment.get("body") or "")
            for comment in self._comments(number)
        )

    def record_handoff(self, cycle: str, sha: str, issues: Sequence[Issue]) -> None:
        """Add the hand-off marker comment to each issue that lacks it."""
        marker = handoff_marker(cycle)
        body = handoff_comment(cycle, sha)
        for issue in issues:
            if self._has_marker(issue.number, marker):
                continue
            self._request(
                "POST",
                f"/repos/{self.repository}/issues/{issue.number}/comments",
                {"body": body},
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
        "--mode",
        choices=("open", "check"),
        default="open",
        help="open creates the issues; check only reports their state",
    )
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
    try:
        monday_of(cycle)
    except ValueError:
        print(f"::error::cycle {cycle!r} is not a valid ISO week", file=sys.stderr)
        return 2
    if not SHA_PATTERN.fullmatch(args.sha):
        print("::error::sha is not a commit SHA", file=sys.stderr)
        return 2
    if "/" not in args.repository:
        print("::error::repository must be owner/repo", file=sys.stderr)
        return 2

    if args.dry_run:
        print(f"mode {args.mode}, cycle {cycle}, snapshot {args.sha}")
        if args.mode == "open":
            for index, review in enumerate(REVIEWS, start=1):
                print(f"{index}. {issue_title(cycle, review)}")
            print(f"hand-off: {DISPATCH_EVENT}")
        else:
            print("check only: report the cycle state and create nothing")
        return 0

    token = os.environ.get("GITHUB_TOKEN")
    if not token:
        print("::error::GITHUB_TOKEN is not set", file=sys.stderr)
        return 2

    backend = GitHubBackend(args.repository, token, args.api_url)

    if args.mode == "check":
        try:
            return report_status(backend, cycle)
        except CycleError as exc:
            print(f"::error::{exc}", file=sys.stderr)
            return 1

    try:
        outcome = open_cycle(backend, cycle, args.sha)
    except CycleError as exc:
        print(f"::error::{exc}", file=sys.stderr)
        return 1

    summary = render_summary(outcome)
    print(summary)
    write_step_summary(summary)

    # The issues exist and the hand-off is sent. A failure to read the status
    # back is a warning, not a reason to make the open run look failed.
    try:
        report_status(backend, cycle, strict=False)
    except CycleError as exc:
        print(f"::warning::the cycle status report failed: {exc}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
