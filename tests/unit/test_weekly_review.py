"""The weekly review cycle is idempotent and ordered."""

from __future__ import annotations

import re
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
        self.fail_at: int | None = None
        self.fail_dispatch = False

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


def test_cycle_id_uses_the_iso_week_and_year() -> None:
    assert weekly_review.cycle_for(date(2026, 1, 1)) == "2026-W01"
    assert weekly_review.cycle_for(date(2025, 12, 29)) == "2026-W01"
    assert weekly_review.cycle_for(date(2026, 12, 13)) == "2026-W50"


def test_the_five_titles_are_stable() -> None:
    assert [weekly_review.issue_title(CYCLE, review) for review in weekly_review.REVIEWS] == [
        "[review-cycle 2026-W51] Code review",
        "[review-cycle 2026-W51] Security review",
        "[review-cycle 2026-W51] Python package security review",
        "[review-cycle 2026-W51] Node package review",
        "[review-cycle 2026-W51] Documentation review",
    ]


def test_all_five_issues_record_the_same_snapshot() -> None:
    backend = FakeBackend()

    outcome = weekly_review.open_cycle(backend, CYCLE, SHA)

    assert len(backend.titles) == 5
    assert len(set(backend.titles)) == 5
    assert all(CYCLE in body for body in backend.bodies)
    assert all(set(re.findall(r"\b[0-9a-f]{40}\b", body)) == {SHA} for body in backend.bodies)
    assert len(outcome.issues) == 5
    assert outcome.created == (100, 101, 102, 103, 104)
    assert outcome.dispatched is True


def test_the_hand_off_comes_after_all_five_issues() -> None:
    backend = FakeBackend()

    weekly_review.open_cycle(backend, CYCLE, SHA)

    assert backend.calls == ["list", "create", "create", "create", "create", "create", "dispatch"]
    assert len(backend.payloads) == 1
    assert backend.payloads[0]["cycle"] == CYCLE
    assert backend.payloads[0]["sha"] == SHA
    assert backend.payloads[0]["issues"] == [100, 101, 102, 103, 104]


def test_a_failed_create_sends_no_hand_off() -> None:
    backend = FakeBackend()
    backend.fail_at = 2

    with pytest.raises(weekly_review.CycleError, match="create failed"):
        weekly_review.open_cycle(backend, CYCLE, SHA)

    assert "dispatch" not in backend.calls


def test_a_failed_hand_off_says_the_issues_exist() -> None:
    backend = FakeBackend()
    backend.fail_dispatch = True

    with pytest.raises(weekly_review.CycleError, match="the five issues exist"):
        weekly_review.open_cycle(backend, CYCLE, SHA)

    assert len(backend.titles) == 5


def test_a_retry_reuses_existing_issues() -> None:
    backend = FakeBackend()
    weekly_review.open_cycle(backend, CYCLE, SHA)
    backend.calls.clear()

    outcome = weekly_review.open_cycle(backend, CYCLE, SHA)

    assert "create" not in backend.calls
    assert outcome.created == ()
    assert outcome.reused == (100, 101, 102, 103, 104)
    assert backend.payloads[-1]["issues"] == [100, 101, 102, 103, 104]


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
    assert len(backend.titles) == 5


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


def test_main_needs_a_token(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    monkeypatch.delenv("GITHUB_TOKEN", raising=False)

    assert weekly_review.main(["--repository", "o/r", "--sha", SHA]) == 2
    assert "GITHUB_TOKEN" in capsys.readouterr().err


def test_a_dry_run_changes_nothing(capsys: pytest.CaptureFixture[str]) -> None:
    assert weekly_review.main(["--repository", "o/r", "--sha", SHA, "--dry-run"]) == 0

    output = capsys.readouterr().out
    assert output.count("[review-cycle ") == 5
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


def test_reviews_are_five_distinct_tracks() -> None:
    assert len(weekly_review.REVIEWS) == 5
    assert len({review.key for review in weekly_review.REVIEWS}) == 5
    assert all(isinstance(review, Review) for review in weekly_review.REVIEWS)


def seed_cycle(backend: FakeBackend, cycle: str, closed: int) -> None:
    for index, review in enumerate(weekly_review.REVIEWS):
        number = 200 + index
        backend.existing[weekly_review.issue_title(cycle, review)] = Issue(
            number=number,
            url=f"https://example.test/issues/{number}",
            closed=index < closed,
        )


def test_status_counts_closed_open_and_missing_tracks() -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=3)

    status = weekly_review.collect_status(backend, CYCLE).current

    assert status.closed_count == 3
    assert status.open_count == 2
    assert status.missing_count == 0
    assert status.complete is False


def test_a_complete_cycle_is_reported(capsys: pytest.CaptureFixture[str]) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=5)

    assert weekly_review.report_status(backend, CYCLE) == 0
    assert "Status: complete" in capsys.readouterr().out


def test_an_open_cycle_is_reported_but_not_a_failure(
    capsys: pytest.CaptureFixture[str],
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=2)

    assert weekly_review.report_status(backend, CYCLE) == 0

    output = capsys.readouterr().out
    assert "2 of 5 tracks closed, 3 open, 0 missing" in output
    assert "::warning::cycle 2026-W51 track Documentation review is still open" in output


def test_a_missing_cycle_fails_the_check(capsys: pytest.CaptureFixture[str]) -> None:
    assert weekly_review.report_status(FakeBackend(), CYCLE) == 1

    output = capsys.readouterr().out
    assert "Status: no tracking issues" in output
    assert "::error::cycle 2026-W51 has 5 missing tracking issue(s)" in output


def test_the_open_run_does_not_fail_on_a_skipped_cycle(
    capsys: pytest.CaptureFixture[str],
) -> None:
    assert weekly_review.report_status(FakeBackend(), CYCLE, strict=False) == 0

    output = capsys.readouterr().out
    assert "::error::" not in output
    assert "::warning::cycle 2026-W51 has 5 missing tracking issue(s)" in output


def test_main_check_mode_fails_without_a_cycle(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    monkeypatch.setenv("GITHUB_TOKEN", "token")
    monkeypatch.setattr(weekly_review, "GitHubBackend", lambda *args: FakeBackend())

    code = weekly_review.main(
        ["--repository", "o/r", "--sha", SHA, "--cycle", CYCLE, "--mode", "check"]
    )

    assert code == 1
    assert "::error::cycle 2026-W51 has 5 missing tracking issue(s)" in capsys.readouterr().out


def test_main_check_mode_passes_a_complete_cycle(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=5)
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
    assert len(backend.titles) == 5
    output = capsys.readouterr().out
    assert "is still open" not in output
    assert "::warning::" not in output


def test_a_partial_cycle_fails_the_check(capsys: pytest.CaptureFixture[str]) -> None:
    backend = FakeBackend()
    seed_cycle(backend, CYCLE, closed=4)
    # Remove one track, as a failed create would leave it.
    backend.existing.pop(weekly_review.issue_title(CYCLE, weekly_review.REVIEWS[0]))

    assert weekly_review.report_status(backend, CYCLE) == 1
    assert "1 missing" in capsys.readouterr().out


def test_a_missed_week_is_reported(capsys: pytest.CaptureFixture[str]) -> None:
    backend = FakeBackend()
    seed_cycle(backend, "2026-W48", closed=5)
    seed_cycle(backend, CYCLE, closed=5)

    assert weekly_review.report_status(backend, CYCLE) == 0

    output = capsys.readouterr().out
    assert "- 2026-W49: no tracking issues." in output
    assert "- 2026-W50: no tracking issues." in output
    assert "::warning::cycle 2026-W49 has no tracking issues" in output


def test_an_earlier_open_cycle_is_reported(capsys: pytest.CaptureFixture[str]) -> None:
    backend = FakeBackend()
    seed_cycle(backend, "2026-W50", closed=2)
    seed_cycle(backend, CYCLE, closed=5)

    report = weekly_review.collect_status(backend, CYCLE)

    assert [status.cycle for status in report.earlier_open] == ["2026-W50"]
    assert weekly_review.report_status(backend, CYCLE) == 0
    assert "::warning::cycle 2026-W50 still has 3 open track(s)" in capsys.readouterr().out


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

    assert schedule == [{"cron": "0 22 * * 4"}, {"cron": "0 12 * * 5"}]
    assert '"0 12 * * 5"' in text
    assert "--mode" in text
    assert "mode=check" in text
