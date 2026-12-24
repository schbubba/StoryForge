"""Shared GitHub REST and step-summary helpers keep the review scripts aligned."""

from __future__ import annotations

import io
import json
import urllib.error
from pathlib import Path
from typing import Any

import pytest

from scripts import github_review


class ReviewError(RuntimeError):
    """A review-script error used to check the configurable wrapper."""


class FakeResponse:
    def __init__(self, body: bytes) -> None:
        self._body = body

    def __enter__(self) -> FakeResponse:
        return self

    def __exit__(self, *args: object) -> bool:
        return False

    def read(self) -> bytes:
        return self._body


def _json_response(payload: object) -> FakeResponse:
    return FakeResponse(json.dumps(payload).encode("utf-8"))


def test_request_json_builds_the_github_request_and_decodes_json(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    seen: dict[str, Any] = {}

    def fake_urlopen(request: Any, timeout: float) -> FakeResponse:
        seen["request"] = request
        seen["timeout"] = timeout
        return _json_response({"number": 7})

    monkeypatch.setattr(github_review.urllib.request, "urlopen", fake_urlopen)

    result = github_review.request_json(
        "https://api.example/",
        "secret-token",
        "POST",
        "/repos/o/r/issues",
        {"title": "Title"},
        user_agent="storyforge-test",
    )

    request = seen["request"]
    assert result == {"number": 7}
    assert seen["timeout"] == github_review.TIMEOUT_SECONDS
    assert request.full_url == "https://api.example/repos/o/r/issues"
    assert request.get_method() == "POST"
    assert request.data == b'{"title": "Title"}'
    assert request.get_header("Accept") == "application/vnd.github+json"
    assert request.get_header("Authorization") == "Bearer secret-token"
    assert request.get_header("Content-type") == "application/json"
    assert request.get_header("User-agent") == "storyforge-test"
    assert request.get_header("X-github-api-version") == github_review.API_VERSION


def test_request_json_returns_none_for_an_empty_response(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    monkeypatch.setattr(
        github_review.urllib.request,
        "urlopen",
        lambda request, timeout: FakeResponse(b""),
    )

    assert (
        github_review.request_json(
            "https://api.example", "token", "POST", "/path", user_agent="ua"
        )
        is None
    )


def test_request_json_wraps_http_errors_with_the_configured_type(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    def fail(request: Any, timeout: float) -> FakeResponse:
        raise urllib.error.HTTPError(
            request.full_url,
            403,
            "Forbidden",
            {},
            io.BytesIO(b"denied"),
        )

    monkeypatch.setattr(github_review.urllib.request, "urlopen", fail)

    with pytest.raises(
        ReviewError, match=r"GET /repos/o/r failed: HTTP 403 denied"
    ):
        github_review.request_json(
            "https://api.example",
            "token",
            "GET",
            "/repos/o/r",
            user_agent="ua",
            error_type=ReviewError,
        )


def test_request_json_wraps_url_errors_with_the_configured_type(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    def fail(request: Any, timeout: float) -> FakeResponse:
        raise urllib.error.URLError("offline")

    monkeypatch.setattr(github_review.urllib.request, "urlopen", fail)

    with pytest.raises(ReviewError, match="GET /path failed: offline"):
        github_review.request_json(
            "https://api.example",
            "token",
            "GET",
            "/path",
            user_agent="ua",
            error_type=ReviewError,
        )


def test_request_json_wraps_invalid_json_with_the_configured_type(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    monkeypatch.setattr(
        github_review.urllib.request,
        "urlopen",
        lambda request, timeout: FakeResponse(b"not json"),
    )

    with pytest.raises(ReviewError, match="GET /path returned invalid JSON"):
        github_review.request_json(
            "https://api.example",
            "token",
            "GET",
            "/path",
            user_agent="ua",
            error_type=ReviewError,
        )


def test_backend_base_uses_subclass_user_agent_and_error_type(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    seen: dict[str, Any] = {}

    def fail(request: Any, timeout: float) -> FakeResponse:
        seen["agent"] = request.get_header("User-agent")
        raise urllib.error.URLError("offline")

    monkeypatch.setattr(github_review.urllib.request, "urlopen", fail)

    class ReviewBackend(github_review.GitHubBackendBase):
        user_agent = "storyforge-test"
        error_type = ReviewError

    backend = ReviewBackend("o/r", "token", "https://api.example/")
    with pytest.raises(ReviewError, match="GET /path failed: offline"):
        backend._request("GET", "/path")

    assert seen["agent"] == "storyforge-test"
    assert backend._issue_url(7) == "https://github.com/o/r/issues/7"
    assert github_review.issue_url("o/r", 8) == "https://github.com/o/r/issues/8"


def test_issue_pages_follow_next_page_until_a_short_page() -> None:
    requested: list[tuple[str, str]] = []
    pages = {1: [{"number": 1}, {"number": 2}], 2: [{"number": 3}]}

    def request(method: str, path: str) -> list[dict[str, Any]]:
        requested.append((method, path))
        page = int(path.rsplit("page=", 1)[1])
        return pages[page]

    batches = list(
        github_review.iter_issue_pages(
            request,
            "o/r",
            "open",
            page_size=2,
            max_pages=5,
            error_type=ReviewError,
            overflow_message="too many",
        )
    )

    assert requested == [
        ("GET", "/repos/o/r/issues?state=open&per_page=2&page=1"),
        ("GET", "/repos/o/r/issues?state=open&per_page=2&page=2"),
    ]
    assert batches == [pages[1], pages[2]]


def test_issue_pages_fail_when_all_bounded_pages_are_full() -> None:
    def request(method: str, path: str) -> list[dict[str, Any]]:
        return [{"number": 1}, {"number": 2}]

    with pytest.raises(ReviewError, match="more than 4 issues in state open"):
        list(
            github_review.iter_issue_pages(
                request,
                "o/r",
                "open",
                page_size=2,
                max_pages=2,
                error_type=ReviewError,
            )
        )


def test_issue_pages_can_stop_early_without_fetching_more_pages() -> None:
    requested: list[str] = []

    def request(method: str, path: str) -> list[dict[str, Any]]:
        requested.append(path)
        return [{"number": 1}, {"number": 2}]

    pages = github_review.iter_issue_pages(
        request,
        "o/r",
        "open",
        page_size=2,
        max_pages=2,
        error_type=ReviewError,
    )

    assert next(pages) == [{"number": 1}, {"number": 2}]
    assert len(requested) == 1
    pages.close()


def test_comment_pages_use_the_issue_endpoint_and_stop_on_a_short_page() -> None:
    requested: list[str] = []
    pages = {1: [{"id": 1}], 2: []}

    def request(method: str, path: str) -> list[dict[str, Any]]:
        requested.append(path)
        page = int(path.rsplit("page=", 1)[1])
        return pages[page]

    batches = list(
        github_review.iter_comment_pages(
            request,
            "o/r",
            9,
            page_size=1,
            max_pages=5,
            error_type=ReviewError,
            overflow_message="too many comments",
        )
    )

    assert requested == [
        "/repos/o/r/issues/9/comments?per_page=1&page=1",
        "/repos/o/r/issues/9/comments?per_page=1&page=2",
    ]
    assert batches == [[{"id": 1}], []]


def test_write_step_summary_appends_only_when_configured(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    monkeypatch.delenv("GITHUB_STEP_SUMMARY", raising=False)
    github_review.write_step_summary("ignored\n")

    path = tmp_path / "summary.md"
    path.write_text("earlier\n", encoding="utf-8")
    monkeypatch.setenv("GITHUB_STEP_SUMMARY", str(path))

    github_review.write_step_summary("new\n")

    assert path.read_text(encoding="utf-8") == "earlier\nnew\n"
