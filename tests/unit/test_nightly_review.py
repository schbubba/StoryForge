"""The nightly maintainability report is deterministic and idempotent."""

from __future__ import annotations

import json
from datetime import date, timedelta
from pathlib import Path
from typing import Any

import pytest
import yaml

from scripts import nightly_review
from scripts.nightly_review import BaselineEntry, Finding, Issue

SHA = "0123456789abcdef0123456789abcdef01234567"
TODAY = date(2026, 12, 15)
ROOT = Path(__file__).resolve().parents[2]
WORKFLOW = ROOT / ".github" / "workflows" / "nightly-review.yml"
BASELINE = ROOT / ".github" / "nightly-review-baseline.json"


class FakeBackend:
    def __init__(self, existing: Issue | None = None) -> None:
        self.existing = existing
        self.calls: list[tuple[Any, ...]] = []

    def find_open_report(self) -> Issue | None:
        self.calls.append(("find",))
        return self.existing

    def create_report(self, body: str) -> Issue:
        self.calls.append(("create", body))
        self.existing = Issue(
            number=7,
            url="https://example.test/issues/7",
            body=body,
        )
        return self.existing

    def update_report(self, number: int, body: str) -> Issue:
        self.calls.append(("update", number, body))
        self.existing = Issue(
            number=number,
            url=f"https://example.test/issues/{number}",
            body=body,
        )
        return self.existing


def _finding(
    fingerprint: str = "python-module-size:src/pkg/large.py",
    *,
    check: str = "python-module-size",
    metric: int = 900,
    threshold: int = 800,
) -> Finding:
    return Finding(
        check=check,
        path="src/pkg/large.py",
        line=1,
        fingerprint=fingerprint,
        metric=metric,
        threshold=threshold,
        message=f"`src/pkg/large.py` has {metric} lines (threshold {threshold}).",
    )


def _write(path: Path, line_count: int) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(
        "".join(f"line {index}\n" for index in range(1, line_count + 1)),
        encoding="utf-8",
    )


def test_scan_finds_python_module_and_function_signals(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr(nightly_review, "MAX_PYTHON_MODULE_LINES", 3)
    monkeypatch.setattr(nightly_review, "MAX_PYTHON_FUNCTION_LINES", 3)
    source = tmp_path / "src" / "pkg" / "large.py"
    source.parent.mkdir(parents=True)
    source.write_text(
        "def target():\n    value = 1\n    value += 1\n    return value\n",
        encoding="utf-8",
    )

    findings = nightly_review.scan(tmp_path)

    assert [finding.check for finding in findings] == [
        "python-function-size",
        "python-module-size",
    ]
    function, module = findings
    assert function.fingerprint == "python-function-size:src/pkg/large.py:target"
    assert function.metric == 4
    assert function.threshold == 3
    assert function.line == 1
    assert module.fingerprint == "python-module-size:src/pkg/large.py"
    assert module.metric == 4
    assert module.threshold == 3


def test_python_function_span_includes_decorators_and_qualified_name(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr(nightly_review, "MAX_PYTHON_MODULE_LINES", 100)
    monkeypatch.setattr(nightly_review, "MAX_PYTHON_FUNCTION_LINES", 2)
    source = tmp_path / "src" / "pkg" / "decorated.py"
    source.parent.mkdir(parents=True)
    source.write_text(
        "class Service:\n"
        "    @first\n"
        "    @second\n"
        "    def run(self):\n"
        "        return 1\n",
        encoding="utf-8",
    )

    findings = nightly_review.scan(tmp_path)

    assert len(findings) == 1
    finding = findings[0]
    assert finding.check == "python-function-size"
    assert finding.fingerprint == "python-function-size:src/pkg/decorated.py:Service.run"
    assert finding.line == 4
    assert finding.metric == 4


def test_scan_finds_csharp_and_typescript_modules_and_skips_excluded(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr(nightly_review, "MAX_CSHARP_MODULE_LINES", 2)
    monkeypatch.setattr(nightly_review, "MAX_TYPESCRIPT_MODULE_LINES", 2)
    _write(tmp_path / "dotnet" / "src" / "App" / "Large.cs", 3)
    _write(tmp_path / "dotnet" / "src" / "App" / "obj" / "Gen.cs", 4)
    _write(tmp_path / "dotnet" / "src" / "App" / "Generated" / "Gen.cs", 4)
    _write(tmp_path / "dotnet" / "src" / "App" / "Small.cs", 2)
    _write(tmp_path / "ui" / "src" / "pages" / "Large.tsx", 3)
    _write(tmp_path / "ui" / "src" / "pages" / "Large.test.tsx", 4)
    _write(tmp_path / "ui" / "src" / "pages" / "Large.spec.ts", 4)
    _write(tmp_path / "ui" / "src" / "pages" / "__tests__" / "helper.ts", 4)
    _write(tmp_path / "ui" / "src" / "generated" / "types.ts", 4)
    _write(tmp_path / "ui" / "src" / "small.ts", 2)

    findings = nightly_review.scan(tmp_path)

    assert [finding.fingerprint for finding in findings] == [
        "csharp-module-size:dotnet/src/App/Large.cs",
        "typescript-module-size:ui/src/pages/Large.tsx",
    ]


def test_fingerprint_does_not_change_when_code_moves(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.setattr(nightly_review, "MAX_PYTHON_MODULE_LINES", 100)
    monkeypatch.setattr(nightly_review, "MAX_PYTHON_FUNCTION_LINES", 2)
    source = tmp_path / "src" / "pkg" / "moved.py"
    source.parent.mkdir(parents=True)
    source.write_text("def target():\n    a = 1\n    return a\n", encoding="utf-8")
    first = nightly_review.scan(tmp_path)[0]

    source.write_text(
        "\n\n\ndef target():\n    a = 1\n    return a\n",
        encoding="utf-8",
    )
    second = nightly_review.scan(tmp_path)[0]

    assert first.fingerprint == second.fingerprint
    assert first.line == 1
    assert second.line == 4


def test_scan_is_deterministic(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(nightly_review, "MAX_CSHARP_MODULE_LINES", 2)
    _write(tmp_path / "dotnet" / "src" / "B" / "Z.cs", 3)
    _write(tmp_path / "dotnet" / "src" / "A" / "A.cs", 3)

    first = nightly_review.scan(tmp_path)
    second = nightly_review.scan(tmp_path)

    assert first == second
    assert [finding.fingerprint for finding in first] == [
        "csharp-module-size:dotnet/src/A/A.cs",
        "csharp-module-size:dotnet/src/B/Z.cs",
    ]


def test_python_syntax_error_fails_loudly(tmp_path: Path) -> None:
    source = tmp_path / "src" / "bad.py"
    source.parent.mkdir(parents=True)
    source.write_text("def broken(:\n", encoding="utf-8")

    with pytest.raises(nightly_review.NightlyError, match="cannot parse Python file"):
        nightly_review.scan(tmp_path)


def test_missing_baseline_is_empty(tmp_path: Path) -> None:
    assert nightly_review.load_baseline(tmp_path / "missing.json") == ()


def test_load_baseline_accepts_valid_entries(tmp_path: Path) -> None:
    path = tmp_path / "baseline.json"
    path.write_text(
        json.dumps(
            {
                "schema_version": 1,
                "suppressions": [
                    {
                        "fingerprint": "python-module-size:src/a.py",
                        "check": "python-module-size",
                        "path": "src/a.py",
                        "reason": "Accepted during rollout.",
                        "expires": "2027-03-31",
                    }
                ],
            }
        ),
        encoding="utf-8",
    )

    entries = nightly_review.load_baseline(path)

    assert entries == (
        BaselineEntry(
            fingerprint="python-module-size:src/a.py",
            check="python-module-size",
            path="src/a.py",
            reason="Accepted during rollout.",
            expires=date(2027, 3, 31),
        ),
    )


def _baseline_item() -> dict[str, str]:
    return {
        "fingerprint": "a",
        "check": "python-module-size",
        "path": "src/a.py",
        "reason": "Accepted.",
        "expires": "2027-03-31",
    }


@pytest.mark.parametrize(
    ("payload", "message"),
    [
        ({"schema_version": 2, "suppressions": []}, "schema_version 1"),
        ({"schema_version": 1, "suppressions": {}}, "suppressions list"),
        ({"schema_version": 1, "suppressions": ["bad"]}, "must be an object"),
        (
            {"schema_version": 1, "suppressions": [{**_baseline_item(), "reason": ""}]},
            "non-empty string 'reason'",
        ),
        (
            {"schema_version": 1, "suppressions": [{**_baseline_item(), "expires": "soon"}]},
            "not YYYY-MM-DD",
        ),
        (
            {"schema_version": 1, "suppressions": [_baseline_item(), _baseline_item()]},
            "repeats fingerprint",
        ),
    ],
)
def test_invalid_baseline_fails_loudly(
    tmp_path: Path, payload: dict[str, Any], message: str
) -> None:
    path = tmp_path / "baseline.json"
    path.write_text(json.dumps(payload), encoding="utf-8")

    with pytest.raises(nightly_review.NightlyError, match=message):
        nightly_review.load_baseline(path)


def test_invalid_baseline_json_fails_loudly(tmp_path: Path) -> None:
    path = tmp_path / "baseline.json"
    path.write_text("{broken", encoding="utf-8")

    with pytest.raises(nightly_review.NightlyError, match="cannot read baseline"):
        nightly_review.load_baseline(path)


def test_classify_reports_unexpired_expired_and_active_findings() -> None:
    unexpired = _finding("f1")
    expired = _finding("f2")
    fresh = _finding("f3")
    baseline = (
        BaselineEntry("f1", "python-module-size", "src/a.py", "Accepted.", TODAY),
        BaselineEntry(
            "f2",
            "python-module-size",
            "src/b.py",
            "Expired.",
            TODAY - timedelta(days=1),
        ),
        BaselineEntry(
            "f4",
            "python-module-size",
            "src/c.py",
            "Expired stale.",
            TODAY - timedelta(days=2),
        ),
    )

    active, baselined, expired_entries = nightly_review.classify(
        (unexpired, expired, fresh), baseline, TODAY
    )

    assert active == (expired, fresh)
    assert baselined == (unexpired,)
    assert [entry.fingerprint for entry in expired_entries] == ["f2", "f4"]


def test_checked_in_baseline_is_valid_and_has_reasons_and_expiry() -> None:
    entries = nightly_review.load_baseline(BASELINE)

    assert entries
    assert len({entry.fingerprint for entry in entries}) == len(entries)
    assert all(entry.reason.strip() for entry in entries)
    assert all(entry.expires == date(2027, 3, 31) for entry in entries)


def test_render_report_lists_active_findings_and_triage() -> None:
    active = _finding()
    baselined = _finding("python-module-size:src/old.py")
    expired = BaselineEntry(
        "python-module-size:src/expired.py",
        "python-module-size",
        "src/expired.py",
        "Expired.",
        date(2026, 1, 1),
    )
    report = nightly_review.Report(
        sha=SHA,
        report_date=TODAY,
        active=(active,),
        baselined=(baselined,),
        expired=(expired,),
    )

    text = nightly_review.render_report(report)

    assert text.startswith(nightly_review.REPORT_MARKER)
    assert f"Snapshot commit: `{SHA}`" in text
    assert "Report date: 2026-12-15 (UTC)" in text
    assert "Active findings: 1" in text
    assert "Baselined findings: 1" in text
    assert "Expired suppressions: 1" in text
    assert "### `python-module-size:src/pkg/large.py`" in text
    assert "- Severity: medium" in text
    assert "- Location: `src/pkg/large.py:1`" in text
    assert "- Evidence: `src/pkg/large.py` has 900 lines (threshold 800)." in text
    assert "- Impact:" in text
    assert "- Recommendation:" in text
    assert "1 finding(s) match unexpired baseline suppressions." in text
    assert "`python-module-size:src/expired.py`" in text
    assert "expired 2026-01-01" in text
    assert "search open issues for the fingerprint" in text
    assert "No per-finding issues are created here." in text


def test_render_report_without_active_findings_says_none() -> None:
    report = nightly_review.Report(
        sha=SHA,
        report_date=TODAY,
        active=(),
        baselined=(),
        expired=(),
    )

    text = nightly_review.render_report(report)

    assert "No active findings." in text
    assert "## Baselined findings" not in text
    assert "## Expired suppressions" not in text


def test_publish_report_creates_when_no_open_report_exists() -> None:
    backend = FakeBackend()

    outcome = nightly_review.publish_report(backend, "body\n")

    assert outcome.action == "created"
    assert outcome.issue.number == 7
    assert backend.calls == [("find",), ("create", "body\n")]


def test_publish_report_updates_an_existing_open_report() -> None:
    existing = Issue(number=11, url="https://example.test/issues/11", body="old\n")
    backend = FakeBackend(existing)

    outcome = nightly_review.publish_report(backend, "new\n")

    assert outcome.action == "updated"
    assert outcome.issue.number == 11
    assert backend.calls == [("find",), ("update", 11, "new\n")]


def test_publish_report_leaves_an_unchanged_body_alone() -> None:
    existing = Issue(number=11, url="https://example.test/issues/11", body="same\n")
    backend = FakeBackend(existing)

    outcome = nightly_review.publish_report(backend, "same\n")

    assert outcome.action == "unchanged"
    assert outcome.issue == existing
    assert backend.calls == [("find",)]


def test_publish_report_is_idempotent_on_a_second_run() -> None:
    backend = FakeBackend()

    first = nightly_review.publish_report(backend, "same\n")
    backend.calls.clear()
    second = nightly_review.publish_report(backend, "same\n")

    assert first.action == "created"
    assert second.action == "unchanged"
    assert backend.calls == [("find",)]


def test_render_summary_reports_the_issue_action() -> None:
    report = nightly_review.Report(
        sha=SHA,
        report_date=TODAY,
        active=(_finding(),),
        baselined=(),
        expired=(),
    )
    outcome = nightly_review.PublishOutcome(
        issue=Issue(number=7, url="https://example.test/issues/7", body="body"),
        action="updated",
    )

    summary = nightly_review.render_summary(outcome, report)

    assert "## Nightly maintainability review" in summary
    assert f"Snapshot commit: `{SHA}`" in summary
    assert "Active findings: 1" in summary
    assert "Report issue: [#7](https://example.test/issues/7) (updated)." in summary


def test_backend_finds_open_report_by_exact_title_and_skips_prs(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    backend = nightly_review.GitHubBackend("o/r", "token")
    monkeypatch.setattr(
        backend,
        "_request",
        lambda method, path, body=None: [
            {
                "number": 1,
                "title": nightly_review.REPORT_TITLE,
                "pull_request": {},
            },
            {"number": 2, "title": "other issue"},
            {
                "number": 3,
                "title": nightly_review.REPORT_TITLE,
                "html_url": "https://example.test/issues/3",
                "body": "report body",
            },
        ],
    )

    issue = backend.find_open_report()

    assert issue == Issue(
        number=3,
        url="https://example.test/issues/3",
        body="report body",
    )


def test_backend_paginates_open_reports_and_returns_none(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    monkeypatch.setattr(nightly_review, "PAGE_SIZE", 2)
    pages = {
        1: [{"number": 1, "title": "one"}, {"number": 2, "title": "two"}],
        2: [{"number": 3, "title": "three"}],
    }
    requested: list[str] = []
    backend = nightly_review.GitHubBackend("o/r", "token")

    def fake_request(method: str, path: str, body: Any = None) -> Any:
        requested.append(path)
        page = int(path.rsplit("page=", 1)[1])
        return pages[page]

    monkeypatch.setattr(backend, "_request", fake_request)

    assert backend.find_open_report() is None
    assert len(requested) == 2


def test_backend_creates_and_updates_the_report_issue(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    calls: list[tuple[str, str, dict[str, Any] | None]] = []
    backend = nightly_review.GitHubBackend("o/r", "token", "https://api.example")

    def fake_request(method: str, path: str, body: dict[str, Any] | None = None) -> Any:
        calls.append((method, path, body))
        if method == "POST":
            return {"number": 9, "html_url": "https://example.test/issues/9"}
        return {"number": 9, "html_url": "https://example.test/issues/9", "body": "updated"}

    monkeypatch.setattr(backend, "_request", fake_request)

    created = backend.create_report("new body")
    updated = backend.update_report(9, "updated body")

    assert created == Issue(
        number=9,
        url="https://example.test/issues/9",
        body="new body",
    )
    assert updated == Issue(
        number=9,
        url="https://example.test/issues/9",
        body="updated",
    )
    assert calls[0] == (
        "POST",
        "/repos/o/r/issues",
        {"title": nightly_review.REPORT_TITLE, "body": "new body"},
    )
    assert calls[1] == ("PATCH", "/repos/o/r/issues/9", {"body": "updated body"})


@pytest.mark.parametrize(
    ("args", "message"),
    [
        (["--repository", "o/r", "--sha", "not-a-sha"], "commit SHA"),
        (["--repository", "missing-slash", "--sha", SHA], "owner/repo"),
    ],
)
def test_main_refuses_invalid_input(
    tmp_path: Path,
    args: list[str],
    message: str,
    capsys: pytest.CaptureFixture[str],
) -> None:
    code = nightly_review.main([*args, "--root", str(tmp_path), "--dry-run"])

    assert code == 2
    assert message in capsys.readouterr().err


def test_main_refuses_a_missing_source_root(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    code = nightly_review.main(
        [
            "--repository",
            "o/r",
            "--sha",
            SHA,
            "--root",
            str(tmp_path / "missing"),
            "--dry-run",
        ]
    )

    assert code == 2
    assert "root is not a directory" in capsys.readouterr().err


def test_main_refuses_an_explicit_missing_baseline(
    tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    code = nightly_review.main(
        [
            "--repository",
            "o/r",
            "--sha",
            SHA,
            "--root",
            str(tmp_path),
            "--baseline",
            str(tmp_path / "missing.json"),
            "--dry-run",
        ]
    )

    assert code == 2
    assert "baseline not found" in capsys.readouterr().err


def test_main_dry_run_changes_nothing_and_writes_no_issue(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    capsys: pytest.CaptureFixture[str],
) -> None:
    source = tmp_path / "src" / "pkg" / "large.py"
    source.parent.mkdir(parents=True)
    source.write_text(
        "def target():\n    value = 1\n    value += 1\n    return value\n",
        encoding="utf-8",
    )
    monkeypatch.setattr(nightly_review, "MAX_PYTHON_MODULE_LINES", 3)
    monkeypatch.setattr(nightly_review, "MAX_PYTHON_FUNCTION_LINES", 3)
    monkeypatch.chdir(tmp_path)

    def fail_backend(*args: Any, **kwargs: Any) -> nightly_review.GitHubBackend:
        raise AssertionError("GitHub must not be called in a dry run")

    monkeypatch.setattr(nightly_review, "GitHubBackend", fail_backend)

    code = nightly_review.main(
        ["--repository", "o/r", "--sha", SHA, "--root", str(tmp_path), "--dry-run"]
    )

    output = capsys.readouterr().out
    assert code == 0
    assert nightly_review.REPORT_MARKER in output
    assert "python-function-size:src/pkg/large.py:target" in output
    assert "dry run: no GitHub issue updated" in output


def test_main_needs_a_token(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    capsys: pytest.CaptureFixture[str],
) -> None:
    monkeypatch.chdir(tmp_path)
    monkeypatch.delenv("GITHUB_TOKEN", raising=False)

    code = nightly_review.main(["--repository", "o/r", "--sha", SHA, "--root", str(tmp_path)])

    assert code == 2
    assert "GITHUB_TOKEN" in capsys.readouterr().err


def test_main_fails_on_invalid_baseline(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
    capsys: pytest.CaptureFixture[str],
) -> None:
    baseline = tmp_path / "bad.json"
    baseline.write_text("{}", encoding="utf-8")
    monkeypatch.chdir(tmp_path)

    code = nightly_review.main(
        [
            "--repository",
            "o/r",
            "--sha",
            SHA,
            "--root",
            str(tmp_path),
            "--baseline",
            str(baseline),
        ]
    )

    assert code == 1
    assert "::error::baseline" in capsys.readouterr().err


def test_main_publishes_and_writes_the_step_summary(
    tmp_path: Path,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    root = tmp_path / "checkout"
    root.mkdir()
    summary_path = tmp_path / "summary.md"
    summary_path.write_text("earlier\n", encoding="utf-8")
    backend = FakeBackend()
    monkeypatch.chdir(tmp_path)
    monkeypatch.setenv("GITHUB_TOKEN", "token")
    monkeypatch.setenv("GITHUB_STEP_SUMMARY", str(summary_path))
    monkeypatch.setattr(
        nightly_review,
        "GitHubBackend",
        lambda *args, **kwargs: backend,
    )

    code = nightly_review.main(["--repository", "o/r", "--sha", SHA, "--root", str(root)])

    summary = summary_path.read_text(encoding="utf-8")
    assert code == 0
    assert backend.calls[0] == ("find",)
    assert backend.calls[1][0] == "create"
    assert nightly_review.REPORT_MARKER in summary
    assert "Report issue: [#7](https://example.test/issues/7) (created)." in summary


def test_the_workflow_schedule_permissions_and_concurrency() -> None:
    text = WORKFLOW.read_text(encoding="utf-8")
    document = yaml.safe_load(text)

    assert document["name"] == "Nightly maintainability review"
    assert document[True]["schedule"] == [{"cron": "17 6 * * *"}]
    assert "workflow_dispatch" in document[True]
    assert document["permissions"] == {"contents": "read", "issues": "write"}
    assert document["concurrency"] == {
        "group": "nightly-review",
        "cancel-in-progress": False,
    }
    assert "contents: write" not in text
    assert "repository_dispatch" not in text
    assert "weekly_review.py" not in text


def test_the_workflow_refuses_branch_runs_and_passes_dynamic_values_through_env() -> None:
    document = yaml.safe_load(WORKFLOW.read_text(encoding="utf-8"))
    job = document["jobs"]["report"]
    steps = job["steps"]

    assert job["timeout-minutes"] == 10
    assert job["runs-on"] == "ubuntu-latest"
    for step in steps:
        script = step.get("run")
        if isinstance(script, str):
            assert "${{" not in script

    branch = next(
        step for step in steps if step.get("name") == "Refuse a manual run from a branch"
    )
    assert "github.event_name == 'workflow_dispatch'" in branch["if"]
    assert "github.ref != 'refs/heads/main'" in branch["if"]
    assert "exit 1" in branch["run"]

    report = next(
        step for step in steps if step.get("name") == "Scan and update the rolling report"
    )
    assert report["env"]["GITHUB_TOKEN"] == "${{ secrets.GITHUB_TOKEN }}"
    assert report["env"]["REPOSITORY"] == "${{ github.repository }}"
    assert report["env"]["API_URL"] == "${{ github.api_url }}"
    assert report["env"]["SHA"] == "${{ github.sha }}"
    assert 'python scripts/nightly_review.py \\' in report["run"]
    assert '--repository "$REPOSITORY"' in report["run"]
    assert '--api-url "$API_URL"' in report["run"]
    assert '--sha "$SHA"' in report["run"]
