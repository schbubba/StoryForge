"""The weekly review cycle is idempotent and ordered."""

from __future__ import annotations

import re
from dataclasses import replace
from datetime import date
from pathlib import Path
from typing import Any

import pytest
import yaml

from scripts import weekly_review
from scripts.weekly_review import Issue, Review

SHA = "0123456789abcdef0123456789abcdef01234567"
CYCLE = "2026-W51"
WORKFLOW = (
    Path(__file__).resolve().parents[2] / ".github" / "workflows" / "weekly-review.yml"
)


class FakeBackend:
    def __init__(self) -> None:
        self.existing: dict[str, Issue] = {}
        self.open: set[str] = set()
        self.calls: list[str] = []
        self.titles: list[str] = []
        self.bodies: list[str] = []
        self.payloads: list[dict[str, Any]] = []
        self.handoffs: set[str] = set()
        self.markers: list[tuple[int, str]] = []
        self.fail_at: int | None = None
        self.fail_dispatch = False
        self.fail_handoff_record = False

    def open_cycles(self) -> set[str]:
        return set(self.open)

    def cycle_issues(self, cycle: str) -> dict[str, Issue]:
        self.calls.append("list")
        return dict(self.existing)

    def all_cycles(self) -> dict[str, dict[str, Issue]]:
        cycles: dict[str, dict[str, Issue]] = {}
        for title, issue in self.existing.items():
            match = weekly_review.CYCLE_IN_TITLE.match(title)
            if match is not None:
                cycles.setdefault(match.group(1), {})[title] = issue
        return cycles

    def create_issue(self, title: str, body: str) -> Issue:
        if self.fail_at is not None and len(self.titles) == self.fail_at:
            raise weekly_review.CycleError("create failed")
        self.calls.append("create")
        number = 100 + len(self.titles)
        self.titles.append(title)
        self.bodies.append(body)
        issue = Issue(number=number, url=f"https://example.test/issues/{number}")
        self.existing[title] = issue
        return issue

    def dispatch(self, payload: dict[str, Any]) -> None:
        if self.fail_dispatch:
            raise weekly_review.CycleError("HTTP 403")
        self.calls.append("dispatch")
        self.payloads.append(payload)

    def handoff_recorded(self, cycle: str, issues: list[Issue]) -> bool:
        return cycle in self.handoffs

    def record_handoff(self, cycle: str, sha: str, issues: list[Issue]) -> None:
        if self.fail_handoff_record:
            raise weekly_review.CycleError("HTTP 500")
        if cycle in self.handoffs:
            return
        self.calls.append("handoff")
        self.handoffs.add(cycle)
        for issue in issues:
            self.markers.append((issue.number, weekly_review.handoff_marker(cycle)))


def test_cycle_id_uses_the_iso_week_and_year() -> None:
    assert weekly_review.cycle_for(date(2026, 1, 1)) == "2026-W01"
    assert weekly_review.cycle_for(date(2025, 12, 29)) == "2026-W01"
    assert weekly_review.cycle_for(date(2026, 12, 13)) == "2026-W50"


def test_the_six_titles_are_stable() -> None:
    assert [weekly_review.issue_title(CYCLE, review) for review in weekly_review.REVIEWS] == [
        "[review-cycle 2026-W51] Code review",
        "[review-cycle 2026-W51] Maintainability review",
        "[review-cycle 2026-W51] Security review",
        "[review-cycle 2026-W51] Python package security review",
        "[review-cycle 2026-W51] Node package review",
        "[review-cycle 2026-W51] Documentation review",
    ]


def test_all_six_issues_record_the_same_snapshot() -> None:
    backend = FakeBackend()

    outcome = weekly_review.open_cycle(backend, CYCLE, SHA)

    assert len(backend.titles) == 6
    assert len(set(backend.titles)) == 6
    assert all(CYCLE in body for body in backend.bodies)
    assert all(set(re.findall(r"\b[0-9a-f]{40}\b", body)) == {SHA} for body in backend.bodies)
    assert len(outcome.issues) == 6
    assert outcome.created == (100, 101, 102, 103, 104, 105)
    assert outcome.dispatched is True


def test_the_hand_off_comes_after_all_six_issues() -> None:
    backend = FakeBackend()

    weekly_review.open_cycle(backend, CYCLE, SHA)

    assert backend.calls == [
        "list",
        "create",
        "create",
        "create",
        "create",
        "create",
        "create",
        "dispatch",
        "handoff",
    ]
    assert len(backend.payloads) == 1
    assert backend.payloads[0]["cycle"] == CYCLE
    assert backend.payloads[0]["sha"] == SHA
    assert backend.payloads[0]["issues"] == [100, 101, 102, 103, 104, 105]


def test_a_failed_create_sends_no_hand_off() -> None:
    backend = FakeBackend()
    backend.fail_at = 2

    with pytest.raises(weekly_review.CycleError, match="create failed"):
        weekly_review.open_cycle(backend, CYCLE, SHA)

    assert "dispatch" not in backend.calls
    assert "handoff" not in backend.calls


def test_a_failed_hand_off_says_the_issues_exist() -> None:
    backend = FakeBackend()
    backend.fail_dispatch = True

    with pytest.raises(weekly_review.CycleError, match="the six issues exist"):
        weekly_review.open_cycle(backend, CYCLE, SHA)

    assert len(backend.titles) == 6
    # No marker is recorded, so the Thursday night check reports the missing
    # hand-off.
    assert backend.markers == []


def test_the_open_run_records_the_hand_off_on_every_issue() -> None:
    backend = FakeBackend()

    weekly_review.open_cycle(backend, CYCLE, SHA)

    assert [number for number, _ in backend.markers] == [100, 101, 102, 103, 104, 105]
    assert all(marker == weekly_review.handoff_marker(CYCLE) for _, marker in backend.markers)
    assert backend.calls.index("dispatch") < backend.calls.index("handoff")


def test_a_retry_does_not_record_a_second_hand_off() -> None:
    backend = FakeBackend()
    weekly_review.open_cycle(backend, CYCLE, SHA)
    first = list(backend.markers)
    backend.calls.clear()

    weekly_review.open_cycle(backend, CYCLE, SHA)

    assert backend.markers == first
    assert "handoff" not in backend.calls


def test_a_failed_hand_off_record_is_reported() -> None:
    backend = FakeBackend()
    backend.fail_handoff_record = True

    with pytest.raises(weekly_review.CycleError, match="was sent, but its record"):
        weekly_review.open_cycle(backend, CYCLE, SHA)


def test_the_check_fails_without_a_hand_off_record(
    capsys: pytest.CaptureFixture[str],
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=0, handoff=False)

    assert weekly_review.report_status(backend, CYCLE) == 1

    output = capsys.readouterr().out
    assert "Hand-off: not recorded." in output
    assert f"::error::cycle {CYCLE} has no hand-off record" in output


def test_a_closed_cycle_without_a_hand_off_is_not_called_complete(
    capsys: pytest.CaptureFixture[str],
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=6, handoff=False)

    assert weekly_review.report_status(backend, CYCLE) == 1

    output = capsys.readouterr().out
    assert "Status: all 6 tracks are closed, hand-off not recorded." in output
    assert "Status: complete" not in output


def test_the_check_passes_with_a_hand_off_record(
    capsys: pytest.CaptureFixture[str],
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=0)

    assert weekly_review.report_status(backend, CYCLE) == 0

    output = capsys.readouterr().out
    assert "Hand-off: recorded." in output
    assert "no hand-off record" not in output


def test_the_open_run_warns_but_does_not_fail_on_a_missing_hand_off(
    capsys: pytest.CaptureFixture[str],
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=0, handoff=False)

    assert weekly_review.report_status(backend, CYCLE, strict=False) == 0
    assert f"::warning::cycle {CYCLE} has no hand-off record" in capsys.readouterr().out


def test_the_documentation_track_cannot_close_before_the_audit_tracks(
    capsys: pytest.CaptureFixture[str],
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=0)
    title = weekly_review.issue_title(CYCLE, weekly_review.REVIEWS[-1])
    backend.existing[title] = replace(backend.existing[title], closed=True)

    assert weekly_review.report_status(backend, CYCLE) == 1

    output = capsys.readouterr().out
    assert f"::error::cycle {CYCLE} documentation track closed before the audit tracks" in output
    assert "must start after the five audit tracks close" in output


def test_the_documentation_track_may_close_after_the_audit_tracks(
    capsys: pytest.CaptureFixture[str],
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=5)

    assert weekly_review.report_status(backend, CYCLE) == 0
    assert "documentation track closed before" not in capsys.readouterr().out


def test_a_retry_reuses_existing_issues() -> None:
    backend = FakeBackend()
    weekly_review.open_cycle(backend, CYCLE, SHA)
    backend.calls.clear()

    outcome = weekly_review.open_cycle(backend, CYCLE, SHA)

    assert "create" not in backend.calls
    assert outcome.created == ()
    assert outcome.reused == (100, 101, 102, 103, 104, 105)
    assert backend.payloads[-1]["issues"] == [100, 101, 102, 103, 104, 105]


def test_an_open_earlier_cycle_blocks_the_new_one() -> None:
    backend = FakeBackend()
    backend.open = {"2026-W49"}

    outcome = weekly_review.open_cycle(backend, CYCLE, SHA)

    assert outcome.skipped == "2026-W49"
    assert backend.calls == []
    assert outcome.dispatched is False


def test_the_same_cycle_is_not_seen_as_an_earlier_cycle() -> None:
    backend = FakeBackend()
    backend.open = {CYCLE}

    outcome = weekly_review.open_cycle(backend, CYCLE, SHA)

    assert outcome.skipped is None
    assert len(backend.titles) == 6


def test_the_documentation_track_does_not_open_issues() -> None:
    backend = FakeBackend()

    weekly_review.open_cycle(backend, CYCLE, SHA)

    documentation = backend.bodies[-1]
    assert "Documentation only" in documentation
    assert "Do not open backlog issues" in documentation
    assert "Record each actionable finding as a new backlog issue" not in documentation


def test_the_summary_lists_every_issue_and_the_hand_off() -> None:
    backend = FakeBackend()
    outcome = weekly_review.open_cycle(backend, CYCLE, SHA)

    summary = weekly_review.render_summary(outcome)

    for issue in outcome.issues:
        assert f"#{issue.number}" in summary
    assert CYCLE in summary
    assert SHA in summary
    assert weekly_review.DISPATCH_EVENT in summary


def test_a_skipped_summary_says_which_cycle_is_open() -> None:
    backend = FakeBackend()
    backend.open = {"2026-W49"}

    summary = weekly_review.render_summary(weekly_review.open_cycle(backend, CYCLE, SHA))

    assert "skipped" in summary
    assert "2026-W49" in summary


def test_the_step_summary_is_appended(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    path = tmp_path / "summary.md"
    path.write_text("earlier\n", encoding="utf-8")
    monkeypatch.setenv("GITHUB_STEP_SUMMARY", str(path))

    weekly_review.write_step_summary("new\n")

    assert path.read_text(encoding="utf-8") == "earlier\nnew\n"


@pytest.mark.parametrize(
    ("args", "message"),
    [
        (["--cycle", "2026-51"], "YYYY-Www"),
        (["--sha", "not-a-sha"], "commit SHA"),
        (["--repository", "missing-slash"], "owner/repo"),
    ],
)
def test_main_refuses_invalid_input(
    args: list[str], message: str, capsys: pytest.CaptureFixture[str]
) -> None:
    assert weekly_review.main(["--repository", "o/r", "--sha", SHA, *args]) == 2
    assert message in capsys.readouterr().err


@pytest.mark.parametrize("cycle", ["2026-W00", "2026-W60"])
@pytest.mark.parametrize("mode", ["open", "check"])
def test_main_rejects_an_impossible_iso_week_before_github(
    cycle: str,
    mode: str,
    monkeypatch: pytest.MonkeyPatch,
    capsys: pytest.CaptureFixture[str],
) -> None:
    monkeypatch.setenv("GITHUB_TOKEN", "token")

    def fail_backend(*args: Any, **kwargs: Any) -> weekly_review.GitHubBackend:
        raise AssertionError("GitHub must not be called for an invalid week")

    monkeypatch.setattr(weekly_review, "GitHubBackend", fail_backend)

    code = weekly_review.main(
        ["--repository", "o/r", "--sha", SHA, "--cycle", cycle, "--mode", mode]
    )

    captured = capsys.readouterr()
    assert code == 2
    assert captured.out == ""
    assert captured.err.splitlines() == [
        f"::error::cycle {cycle!r} is not a valid ISO week"
    ]


def test_main_needs_a_token(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    monkeypatch.delenv("GITHUB_TOKEN", raising=False)

    assert weekly_review.main(["--repository", "o/r", "--sha", SHA]) == 2
    assert "GITHUB_TOKEN" in capsys.readouterr().err


def test_a_dry_run_changes_nothing(capsys: pytest.CaptureFixture[str]) -> None:
    assert weekly_review.main(["--repository", "o/r", "--sha", SHA, "--dry-run"]) == 0

    output = capsys.readouterr().out
    assert output.count("[review-cycle ") == 6
    assert weekly_review.DISPATCH_EVENT in output


def test_the_backend_reads_all_states_for_cycle_issues(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    seen: list[str] = []
    backend = weekly_review.GitHubBackend("o/r", "token")

    def fake_issues(state: str) -> list[dict[str, Any]]:
        seen.append(state)
        return []

    monkeypatch.setattr(backend, "_issues", fake_issues)

    backend.cycle_issues(CYCLE)

    assert seen == ["all"]


def test_open_cycles_ignores_pull_requests_and_other_titles(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    backend = weekly_review.GitHubBackend("o/r", "token")
    monkeypatch.setattr(
        backend,
        "_request",
        lambda method, path, body=None: [
            {"number": 1, "title": "[review-cycle 2026-W50] Code review"},
            {"number": 2, "title": "[review-cycle 2026-W51] Code review", "pull_request": {}},
            {"number": 3, "title": "An ordinary issue"},
        ],
    )

    assert backend.open_cycles() == {"2026-W50"}


def test_the_backend_pages_and_skips_pull_requests(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    monkeypatch.setattr(weekly_review, "PAGE_SIZE", 2)
    pages = {
        1: [
            {"number": 1, "title": "a pull request", "pull_request": {}},
            {"number": 2, "title": "[review-cycle 2026-W50] Code review"},
        ],
        2: [
            {
                "number": 3,
                "title": "[review-cycle 2026-W51] Security review",
                "html_url": "https://example.test/issues/3",
            }
        ],
    }
    requested: list[str] = []
    backend = weekly_review.GitHubBackend("o/r", "token")

    def fake_request(method: str, path: str, body: Any = None) -> Any:
        requested.append(path)
        page = int(path.rsplit("page=", 1)[1])
        return pages[page]

    monkeypatch.setattr(backend, "_request", fake_request)

    issues = backend.cycle_issues("2026-W51")

    assert len(requested) == 2
    assert issues == {
        "[review-cycle 2026-W51] Security review": Issue(
            number=3, url="https://example.test/issues/3"
        )
    }


def test_the_backend_sends_the_issue_and_dispatch_bodies(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    calls: list[tuple[str, str, dict[str, Any] | None]] = []
    backend = weekly_review.GitHubBackend("o/r", "token", "https://api.example")

    def fake_request(method: str, path: str, body: dict[str, Any] | None = None) -> Any:
        calls.append((method, path, body))
        if method == "POST" and path == "/repos/o/r/issues":
            return {"number": 9, "html_url": "https://example.test/issues/9"}
        return None

    monkeypatch.setattr(backend, "_request", fake_request)

    issue = backend.create_issue("a title", "a body")
    backend.dispatch({"cycle": CYCLE})

    assert issue == Issue(number=9, url="https://example.test/issues/9")
    assert calls[0][2] == {"title": "a title", "body": "a body"}
    assert calls[1] == (
        "POST",
        "/repos/o/r/dispatches",
        {"event_type": weekly_review.DISPATCH_EVENT, "client_payload": {"cycle": CYCLE}},
    )


def test_the_backend_records_and_reads_the_handoff_marker(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    posted: list[tuple[str, dict[str, Any] | None]] = []
    comments: dict[int, list[dict[str, Any]]] = {1: [], 2: []}
    backend = weekly_review.GitHubBackend("o/r", "token", "https://api.example")

    def fake_request(method: str, path: str, body: dict[str, Any] | None = None) -> Any:
        if method == "GET" and "/comments?" in path:
            number = int(path.split("/issues/", 1)[1].split("/", 1)[0])
            return comments.get(number, [])
        if method == "POST" and "/comments" in path:
            posted.append((path, body))
            number = int(path.split("/issues/", 1)[1].split("/", 1)[0])
            comments.setdefault(number, []).append(body)
            return {"id": len(posted)}
        raise AssertionError(f"unexpected call {method} {path}")

    monkeypatch.setattr(backend, "_request", fake_request)
    issues = [Issue(number=1, url="https://example.test/issues/1"), Issue(number=2, url="https://example.test/issues/2")]

    assert backend.handoff_recorded(CYCLE, issues) is False
    backend.record_handoff(CYCLE, SHA, issues)

    assert len(posted) == 2
    assert all(
        body is not None and weekly_review.handoff_marker(CYCLE) in body["body"]
        for _, body in posted
    )
    assert all("No listener subscribes" in (body or {}).get("body", "") for _, body in posted)
    assert backend.handoff_recorded(CYCLE, issues) is True

    # A second record call sees the marker and adds no comment.
    posted.clear()
    backend.record_handoff(CYCLE, SHA, issues)
    assert posted == []


def test_a_partial_handoff_record_is_completed_on_retry(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    posted: list[str] = []
    comments: dict[int, list[dict[str, Any]]] = {
        1: [{"body": weekly_review.handoff_marker(CYCLE)}],
        2: [],
    }
    backend = weekly_review.GitHubBackend("o/r", "token", "https://api.example")

    def fake_request(method: str, path: str, body: dict[str, Any] | None = None) -> Any:
        number = int(path.split("/issues/", 1)[1].split("/", 1)[0])
        if method == "GET":
            return comments.get(number, [])
        posted.append(path)
        comments.setdefault(number, []).append(body)
        return {"id": len(posted)}

    monkeypatch.setattr(backend, "_request", fake_request)
    issues = [
        Issue(number=1, url="https://example.test/issues/1"),
        Issue(number=2, url="https://example.test/issues/2"),
    ]

    # One issue is missing the marker, so the record is incomplete.
    assert backend.handoff_recorded(CYCLE, issues) is False

    backend.record_handoff(CYCLE, SHA, issues)

    assert len(posted) == 1
    assert "/issues/2/comments" in posted[0]
    assert backend.handoff_recorded(CYCLE, issues) is True


def test_a_marker_for_another_cycle_is_not_this_cycles_handoff(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    backend = weekly_review.GitHubBackend("o/r", "token")
    monkeypatch.setattr(
        backend,
        "_comments",
        lambda number: [{"body": weekly_review.handoff_marker("2026-W50")}],
    )

    assert backend.handoff_recorded(CYCLE, [Issue(number=1, url="u")]) is False


def test_issue_bodies_state_the_documentation_gate() -> None:
    documentation = weekly_review.issue_body(
        CYCLE, SHA, weekly_review.REVIEWS[-1], len(weekly_review.REVIEWS)
    )
    code = weekly_review.issue_body(CYCLE, SHA, weekly_review.REVIEWS[0], 1)

    assert "start this documentation review only after the five audit" in documentation
    assert "Closing this issue early fails the Thursday night check." in documentation
    assert "Closing this issue early fails the Thursday night check." not in code


def test_the_maintainability_track_requires_evidence_and_a_fingerprint() -> None:
    review = next(review for review in weekly_review.REVIEWS if review.key == "maintainability")
    body = weekly_review.issue_body(CYCLE, SHA, review, 2)

    assert "docs/design/review-cadence.md" in review.scope
    assert "nightly maintainability report" in review.scope
    assert "nightly fingerprint" in review.output
    assert "evidence" in review.output
    assert "severity" in review.output
    assert "style preferences without evidence" in review.restrictions
    assert "docs/design/review-cadence.md" in body


def test_code_and_maintainability_scopes_do_not_overlap() -> None:
    reviews = {review.key: review for review in weekly_review.REVIEWS}
    code = reviews["code"].scope
    maintainability = reviews["maintainability"].scope

    assert "for correctness, regressions, contract behavior and test gaps" in code
    assert "complexity" not in code
    assert "duplication" not in code
    assert "Leave long-term maintainability and architecture consistency" in code
    assert "complexity, duplication" in maintainability
    assert "architecture or documentation drift" in maintainability


def test_reviews_are_six_distinct_tracks() -> None:
    assert len(weekly_review.REVIEWS) == 6
    assert len({review.key for review in weekly_review.REVIEWS}) == 6
    assert all(isinstance(review, Review) for review in weekly_review.REVIEWS)


def seed_cycle(
    backend: FakeBackend, cycle: str, closed: int, handoff: bool = True
) -> None:
    for index, review in enumerate(weekly_review.REVIEWS):
        number = 200 + index
        backend.existing[weekly_review.issue_title(cycle, review)] = Issue(
            number=number,
            url=f"https://example.test/issues/{number}",
            closed=index < closed,
        )
    if handoff:
        backend.handoffs.add(cycle)


def test_status_counts_closed_open_and_missing_tracks() -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=3)

    status = weekly_review.collect_status(backend, CYCLE).current

    assert status.closed_count == 3
    assert status.open_count == 3
    assert status.missing_count == 0
    assert status.complete is False


def test_a_complete_cycle_is_reported(capsys: pytest.CaptureFixture[str]) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=6)

    assert weekly_review.report_status(backend, CYCLE) == 0
    assert "Status: complete" in capsys.readouterr().out


def test_an_open_cycle_is_reported_but_not_a_failure(
    capsys: pytest.CaptureFixture[str],
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=2)

    assert weekly_review.report_status(backend, CYCLE) == 0

    output = capsys.readouterr().out
    assert "2 of 6 tracks closed, 4 open, 0 missing" in output
    assert "::warning::cycle 2026-W51 track Documentation review is still open" in output


def test_a_missing_cycle_fails_the_check(capsys: pytest.CaptureFixture[str]) -> None:
    assert weekly_review.report_status(FakeBackend(), CYCLE) == 1

    output = capsys.readouterr().out
    assert "Status: no tracking issues" in output
    assert "::error::cycle 2026-W51 has 6 missing tracking issue(s)" in output


def test_the_open_run_does_not_fail_on_a_skipped_cycle(
    capsys: pytest.CaptureFixture[str],
) -> None:
    assert weekly_review.report_status(FakeBackend(), CYCLE, strict=False) == 0

    output = capsys.readouterr().out
    assert "::error::" not in output
    assert "::warning::cycle 2026-W51 has 6 missing tracking issue(s)" in output


def test_main_check_mode_fails_without_a_cycle(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    monkeypatch.setenv("GITHUB_TOKEN", "token")
    monkeypatch.setattr(weekly_review, "GitHubBackend", lambda *args: FakeBackend())

    code = weekly_review.main(
        ["--repository", "o/r", "--sha", SHA, "--cycle", CYCLE, "--mode", "check"]
    )

    assert code == 1
    assert "::error::cycle 2026-W51 has 6 missing tracking issue(s)" in capsys.readouterr().out


def test_main_check_mode_passes_a_complete_cycle(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=6)
    monkeypatch.setenv("GITHUB_TOKEN", "token")
    monkeypatch.setattr(weekly_review, "GitHubBackend", lambda *args: backend)

    code = weekly_review.main(
        ["--repository", "o/r", "--sha", SHA, "--cycle", CYCLE, "--mode", "check"]
    )

    assert code == 0
    output = capsys.readouterr().out
    assert "Status: complete" in output
    assert "is still open" not in output


def test_a_fresh_open_run_is_quiet_about_its_new_tracks(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    backend = FakeBackend()
    monkeypatch.setenv("GITHUB_TOKEN", "token")
    monkeypatch.setattr(weekly_review, "GitHubBackend", lambda *args: backend)

    code = weekly_review.main(["--repository", "o/r", "--sha", SHA])

    assert code == 0
    assert len(backend.titles) == 6
    output = capsys.readouterr().out
    assert "is still open" not in output
    assert "::warning::" not in output


def test_a_partial_cycle_fails_the_check(capsys: pytest.CaptureFixture[str]) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=5)
    # Remove one track, as a failed create would leave it.
    backend.existing.pop(weekly_review.issue_title(CYCLE, weekly_review.REVIEWS[0]))

    assert weekly_review.report_status(backend, CYCLE) == 1
    assert "1 missing" in capsys.readouterr().out


def test_a_missed_week_is_reported(capsys: pytest.CaptureFixture[str]) -> None:
    backend = FakeBackend()
    seed_cycle(backend, "2026-W48", closed=6)
    seed_cycle(backend, CYCLE, closed=6)

    assert weekly_review.report_status(backend, CYCLE) == 0

    output = capsys.readouterr().out
    assert "- 2026-W49: no tracking issues." in output
    assert "- 2026-W50: no tracking issues." in output
    assert "::warning::cycle 2026-W49 has no tracking issues" in output


def test_an_earlier_open_cycle_is_reported(capsys: pytest.CaptureFixture[str]) -> None:
    backend = FakeBackend()
    seed_cycle(backend, "2026-W50", closed=2)
    seed_cycle(backend, CYCLE, closed=6)

    report = weekly_review.collect_status(backend, CYCLE)

    assert [status.cycle for status in report.earlier_open] == ["2026-W50"]
    assert weekly_review.report_status(backend, CYCLE) == 0
    assert "::warning::cycle 2026-W50 still has 4 open track(s)" in capsys.readouterr().out


def test_the_gap_scan_is_bounded() -> None:
    gaps = weekly_review.missed_weeks({"2020-W01"}, CYCLE)

    assert len(gaps) == weekly_review.GAP_LOOKBACK_WEEKS
    assert CYCLE not in gaps


def test_a_malformed_tracked_week_is_ignored() -> None:
    assert weekly_review.missed_weeks({"2026-W99", "2026-W50"}, CYCLE) == ()


def test_all_cycles_reads_the_issue_state(monkeypatch: pytest.MonkeyPatch) -> None:
    backend = weekly_review.GitHubBackend("o/r", "token")
    monkeypatch.setattr(
        backend,
        "_issues",
        lambda state: [
            {
                "number": 1,
                "title": "[review-cycle 2026-W51] Code review",
                "state": "closed",
                "html_url": "https://example.test/issues/1",
            },
            {
                "number": 2,
                "title": "[review-cycle 2026-W51] Security review",
                "state": "open",
                "html_url": "https://example.test/issues/2",
            },
        ],
    )

    issues = backend.cycle_issues(CYCLE)

    assert issues["[review-cycle 2026-W51] Code review"].closed is True
    assert issues["[review-cycle 2026-W51] Security review"].closed is False


def test_the_workflow_opens_and_checks() -> None:
    document = yaml.safe_load(WORKFLOW.read_text(encoding="utf-8"))
    schedule = document[True]["schedule"]
    text = WORKFLOW.read_text(encoding="utf-8")

    assert schedule == [{"cron": "0 22 * * 4"}, {"cron": "59 23 * * 4"}]
    assert '"59 23 * * 4"' in text
    assert 'if [ "$SCHEDULE" = "59 23 * * 4" ]; then' in text
    assert "--mode" in text
    assert "mode=check" in text


def test_the_workflow_passes_dynamic_values_through_env() -> None:
    document = yaml.safe_load(WORKFLOW.read_text(encoding="utf-8"))
    steps = document["jobs"]["review-cycle"]["steps"]

    for step in steps:
        script = step.get("run")
        if isinstance(script, str):
            assert "${{" not in script

    choose = next(step for step in steps if step.get("id") == "mode")
    assert choose["env"]["SCHEDULE"] == "${{ github.event.schedule }}"
    assert choose["env"]["INPUT_MODE"] == "${{ inputs.mode || 'open' }}"
    assert '"$SCHEDULE"' in choose["run"]
    assert '"$INPUT_MODE"' in choose["run"]

    open_step = next(
        step for step in steps if step.get("name") == "Open the cycle or check its status"
    )
    assert open_step["env"]["CYCLE"] == "${{ inputs.cycle }}"
    assert "--cycle \"$CYCLE\"" in open_step["run"]
    assert "--mode \"$MODE\"" in open_step["run"]


@pytest.mark.parametrize("cycle", ["2026 W51", "2026-W51'; echo touched"])
def test_main_rejects_a_cycle_with_shell_characters_before_github(
    cycle: str,
    monkeypatch: pytest.MonkeyPatch,
    capsys: pytest.CaptureFixture[str],
) -> None:
    monkeypatch.setenv("GITHUB_TOKEN", "token")

    def fail_backend(*args: Any, **kwargs: Any) -> weekly_review.GitHubBackend:
        raise AssertionError("GitHub must not be called for a malformed week")

    monkeypatch.setattr(weekly_review, "GitHubBackend", fail_backend)

    code = weekly_review.main(
        ["--repository", "o/r", "--sha", SHA, "--cycle", cycle, "--mode", "check"]
    )

    captured = capsys.readouterr()
    assert code == 2
    assert captured.out == ""
    assert captured.err.startswith("::error::cycle ")
