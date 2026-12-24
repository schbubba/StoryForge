"""Shared GitHub REST and Actions step-summary helpers for review scripts.

The weekly and nightly review scripts use the same GitHub API transport,
pagination bounds, issue URLs and step-summary writer. Keeping those rules here
means an API-version, timeout, auth-header or pagination change applies to both
scripts at once.
"""

from __future__ import annotations

import json
import os
import urllib.error
import urllib.request
from collections.abc import Callable, Iterator
from typing import Any

API_URL = "https://api.github.com"
API_VERSION = "2022-11-28"
TIMEOUT_SECONDS = 30.0
PAGE_SIZE = 100
# The issue list is bounded so an unexpected repository state fails loudly
# instead of scanning without end. 2,000 issues is many years of cycles.
MAX_ISSUE_PAGES = 20

Request = Callable[..., Any]
ErrorType = type[Exception]


def request_json(
    api_url: str,
    token: str,
    method: str,
    path: str,
    body: dict[str, Any] | None = None,
    *,
    user_agent: str,
    error_type: ErrorType = RuntimeError,
) -> Any:
    """Send one GitHub REST request and decode its optional JSON response."""
    request = urllib.request.Request(
        f"{api_url.rstrip('/')}{path}",
        method=method,
        data=None if body is None else json.dumps(body).encode("utf-8"),
        headers={
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {token}",
            "Content-Type": "application/json",
            "User-Agent": user_agent,
            "X-GitHub-Api-Version": API_VERSION,
        },
    )
    try:
        with urllib.request.urlopen(request, timeout=TIMEOUT_SECONDS) as response:
            raw = response.read()
    except urllib.error.HTTPError as exc:
        detail = exc.read().decode("utf-8", "replace")[:500]
        raise error_type(f"{method} {path} failed: HTTP {exc.code} {detail}") from exc
    except urllib.error.URLError as exc:
        raise error_type(f"{method} {path} failed: {exc.reason}") from exc
    if not raw:
        return None
    try:
        return json.loads(raw.decode("utf-8"))
    except ValueError as exc:
        raise error_type(f"{method} {path} returned invalid JSON") from exc


def issue_url(repository: str, number: int) -> str:
    """Return the browser URL for one issue in the repository."""
    return f"https://github.com/{repository}/issues/{number}"


def _paginated_pages(
    request: Request,
    path_for_page: Callable[[int], str],
    *,
    page_size: int,
    max_pages: int,
    error_type: ErrorType,
    overflow_message: str,
) -> Iterator[list[dict[str, Any]]]:
    for page in range(1, max_pages + 1):
        batch = request("GET", path_for_page(page)) or []
        yield batch
        if len(batch) < page_size:
            return
    raise error_type(overflow_message)


def iter_issue_pages(
    request: Request,
    repository: str,
    state: str,
    *,
    page_size: int = PAGE_SIZE,
    max_pages: int = MAX_ISSUE_PAGES,
    error_type: ErrorType = RuntimeError,
    overflow_message: str | None = None,
) -> Iterator[list[dict[str, Any]]]:
    """Yield raw issue-list pages for one state until the last page."""
    message = overflow_message or (
        f"the repository has more than {max_pages * page_size} issues in state {state}"
    )
    yield from _paginated_pages(
        request,
        lambda page: (
            f"/repos/{repository}/issues"
            f"?state={state}&per_page={page_size}&page={page}"
        ),
        page_size=page_size,
        max_pages=max_pages,
        error_type=error_type,
        overflow_message=message,
    )


def iter_comment_pages(
    request: Request,
    repository: str,
    number: int,
    *,
    page_size: int = PAGE_SIZE,
    max_pages: int = MAX_ISSUE_PAGES,
    error_type: ErrorType = RuntimeError,
    overflow_message: str | None = None,
) -> Iterator[list[dict[str, Any]]]:
    """Yield comment pages for one issue until the last page."""
    message = overflow_message or (
        f"issue {number} has more than {max_pages * page_size} comments"
    )
    yield from _paginated_pages(
        request,
        lambda page: (
            f"/repos/{repository}/issues/{number}/comments"
            f"?per_page={page_size}&page={page}"
        ),
        page_size=page_size,
        max_pages=max_pages,
        error_type=error_type,
        overflow_message=message,
    )


class GitHubBackendBase:
    """Shared REST backend; review scripts set the user agent and error type."""

    user_agent = "storyforge-review"
    error_type: ErrorType = RuntimeError

    def __init__(self, repository: str, token: str, api_url: str = API_URL) -> None:
        self.repository = repository
        self.api_url = api_url.rstrip("/")
        self._token = token

    def _request(
        self,
        method: str,
        path: str,
        body: dict[str, Any] | None = None,
    ) -> Any:
        return request_json(
            self.api_url,
            self._token,
            method,
            path,
            body,
            user_agent=self.user_agent,
            error_type=self.error_type,
        )

    def _issues(
        self,
        state: str,
        *,
        overflow_message: str | None = None,
    ) -> list[dict[str, Any]]:
        """List issues in one state, newest first, without pull requests."""
        issues: list[dict[str, Any]] = []
        for batch in iter_issue_pages(
            self._request,
            self.repository,
            state,
            page_size=PAGE_SIZE,
            max_pages=MAX_ISSUE_PAGES,
            error_type=self.error_type,
            overflow_message=overflow_message,
        ):
            issues.extend(issue for issue in batch if "pull_request" not in issue)
        return issues

    def _comments(self, number: int) -> list[dict[str, Any]]:
        """Every comment on one issue."""
        comments: list[dict[str, Any]] = []
        for batch in iter_comment_pages(
            self._request,
            self.repository,
            number,
            page_size=PAGE_SIZE,
            max_pages=MAX_ISSUE_PAGES,
            error_type=self.error_type,
        ):
            comments.extend(batch)
        return comments

    def _issue_url(self, number: int) -> str:
        return issue_url(self.repository, number)


def write_step_summary(markdown: str) -> None:
    """Append the summary to the Actions step summary, when one is configured."""
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if not path:
        return
    with open(path, "a", encoding="utf-8") as handle:
        handle.write(markdown)
