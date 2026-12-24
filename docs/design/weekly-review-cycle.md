# Weekly review cycle

Status: implemented as a scheduled workflow and a script. The repository has no
machine-to-machine Freebuff endpoint and no listener, so the hand-off is a
GitHub `repository_dispatch` event plus one recorded marker comment on each
tracking issue, and a person or agent picks the six issues up manually. Read
§6 before you rely on the hand-off.

`.github/workflows/weekly-review.yml` runs `scripts/weekly_review.py`. The
script opens the six tracking issues for one cycle, sends the hand-off and
records it, and reports the cycle's state. The maintainability track and the
nightly report that feeds it are described in
[`review-cadence.md`](review-cadence.md).

## 1. Schedule

| Item | Value |
|---|---|
| Workflow | `Weekly review cycle` |
| Open run | `0 22 * * 4` (Thursday 22:00 UTC) |
| Check run | `59 23 * * 4` (Thursday 23:59 UTC) |
| Timezone | UTC. GitHub schedules use UTC and ignore daylight saving. |
| Goal | The reviews are ready for review on Friday morning. |
| Manual run | `workflow_dispatch`, mode `open` or `check`, optional cycle id, from `main`. |

A manual run from a branch is refused: the workflow exits 1 with an error when
`github.ref` is not `refs/heads/main`. Run it from `main` for a normal cycle. A
scheduled run uses the tip of the default branch, which is the snapshot commit.

The Thursday night check is the earliest automatic signal that this week has no
cycle. It reads the issues and their comments and does not create them. If the
open run failed before it created the six issues, the Thursday night run is red
and says which tracks are missing. The check also reads the hand-off marker: a
cycle with six issues and no marker is red on Thursday night.

## 2. Cycle id and snapshot

The cycle id is the ISO-8601 week: `2026-W51`. The ISO year can differ from the
calendar year at the turn of the year, so the id comes from
`date.isocalendar()`, not from the month or the day.

The snapshot is one commit SHA. All six issues record the same SHA. A review
must use that commit, not a later tip, so two tracks cannot review different
code. The SHA is written in each issue body and in the run summary.

## 3. The six tracks

| Key | Title | Output |
|---|---|---|
| `code` | Code review | Actionable findings as new backlog issues. |
| `maintainability` | Maintainability review | Actionable findings as new backlog issues, with evidence, impact, recommendation and severity. |
| `security` | Security review | Actionable findings as new backlog issues. |
| `python-packages` | Python package security review | Actionable findings as new backlog issues. |
| `node-packages` | Node package review | Actionable findings as new backlog issues. |
| `documentation` | Documentation review | Documentation edits only; no new issues. |

The code track checks correctness, regressions, contract behavior and test gaps.
The maintainability track checks long-term structure, boundaries, duplication,
testability, extensibility and architecture or documentation drift, using the
checklist, evidence rules, finding format and severity thresholds in
[`review-cadence.md`](review-cadence.md). It starts from the active findings in
the latest nightly maintainability report.

The five audit tracks may run independently. The documentation track starts
after they close, compares the same snapshot and records each change that was
accepted after the snapshot and its effect on the documentation. A discrepancy
that needs a code change is written in the documentation issue, not opened as an
issue from that pass.

The package reviews assess dependency posture, lockfiles, provenance, health and
whether a dependency is still needed. They do not repeat the `Dependency audit`
CI job, which runs the automated advisory checks for .NET packages, the Python
runtime, MCP, build, CI and audit locks, and all npm packages (production and
development). The Python check uses the pinned `pip-audit` from
`requirements-audit.txt` against `requirements-runtime.txt`,
`requirements-mcp.txt`, `requirements-build.txt`, `requirements-ci.txt` and
`requirements-audit.txt`, and fails on a high or critical advisory (or an
advisory
whose severity cannot be resolved). Run the same check locally with
`python scripts/check_vulnerable_python.py` after installing
`requirements-audit.txt`. The npm check fails on a high or critical
advisory and runs locally from `ui/` as `npm audit --audit-level=high`.

## 4. Ordering and gates

The script acts in this order:

1. Read the open tracking issues. If a cycle other than the current one is
   still open, stop: two cycles must not overlap.
2. Find the issues for the current cycle, open or closed, by their exact title.
3. Create each missing issue, one per track. A create failure stops the run
   before the hand-off.
4. Send the hand-off with the cycle id, the SHA and the six issue numbers,
   then add the hand-off marker comment to each issue. This step is reached
   only when all six issues exist or were found.

A dispatch failure records no marker, so the Thursday night check reports the
missing hand-off instead of a false green. A retry sends the dispatch again and
adds no second marker.

A retry for the same cycle reuses the existing issues. It never creates a
duplicate, and it does not reopen a closed review.

## 5. Failure visibility and completion

Every run writes a status block to the log and the step summary:

- the six tracks of the current cycle, each with its issue link and `open`,
  `closed` or `missing` state;
- the count of closed, open and missing tracks;
- every earlier cycle that still has an open track;
- every week with no tracking issues, from the earliest recorded cycle and at
  most 52 weeks back.

A cycle is complete when all six issues are closed. The check reports
`complete`, or the counts. Completion is not stored anywhere else: the six
issue states are the record.

| Situation | Check result |
|---|---|
| Six issues, all closed, hand-off recorded | `Status: complete`, exit 0. |
| Six issues, some open | Counts and a warning per open track; exit 0. |
| A track is missing | `::error::` with the count; exit 1 in check mode. The open run reports a warning, because a blocked cycle is expected. |
| Six issues, no hand-off marker | `::error::` saying the cycle has no hand-off record; exit 1 in check mode, warning in the open run. |
| The documentation track closed while an audit track is open | `::error::` saying the documentation track closed before the audit tracks; exit 1 in check mode, warning in the open run. |
| An earlier cycle is open | A warning and a summary row; exit 0. |
| A past week has no issues | A warning and a summary row; exit 0. |

- A failed GitHub call exits non-zero and adds an `::error::` annotation.
- A skipped open run prints the open earlier cycle, writes it to the step
  summary and exits 0. The Thursday night check reports the same cycle with
  detail.
- Each issue says to keep it open until the review is done or reported as
  incomplete.
- A run that never starts cannot report itself. The Thursday night check is the
  first signal. After the first recorded cycle, the next run reports the missed
  week in the gap list.
- A week before the earliest recorded cycle has no reference point. The gap list
  starts at the earliest cycle, so it cannot say whether that earlier week should
  have had a run. The Thursday night check covers a failed Thursday of the same
  week.

The workflow has a 10-minute timeout and a `weekly-review` concurrency group
with `cancel-in-progress: false`, so a second run waits instead of replacing the
first.

## 6. Hand-off

After all six issues exist, the script sends
`repository_dispatch` with event type `storyforge-review-cycle` and payload
`{cycle, sha, issues}`. When the dispatch succeeds it then adds one marker
comment, `<!-- storyforge-review-handoff:2026-W51 -->`, to each of the six
issues. The marker is the record that the hand-off was sent for that cycle.

This repository has no Freebuff API endpoint, token or listener, so the
hand-off is an explicit recorded manual trigger: the six issues are the queue,
the marker says the dispatch was sent, and a person or agent picks the issues up
from the queue. The dispatch is the repository-native notification point, not
proof that Freebuff started. Do not record a cycle as dispatched to Freebuff
when no listener exists.

- A dispatch failure records no marker. The open run fails with the six issue
  numbers, and the Thursday night check fails on the missing hand-off record.
- The marker is written once per issue. A retry adds no second comment and
  fills any issue that lacks the marker. A retry also sends the same dispatch
  event again, so a later listener must be idempotent per cycle id and issue
  number.
- The Thursday night check looks for the marker on all six issues of the
  current cycle. A cycle with an incomplete marker record fails the check.

## 6.1 Documentation track order

The documentation track starts after the five audit tracks close. The Thursday
night check enforces the order: a closed documentation issue while any audit
track is still open is an error, and the run names the late order. The issue
body also states the order.

## 7. Permissions and secrets

The workflow uses the built-in `GITHUB_TOKEN` with `contents: write` (for the
dispatch) and `issues: write` (for the issues). It reads no provider key and
stores no new secret.

## 8. Not automated

- Starting a Freebuff run. See §6.
- Closing the tracking issues. The reviews close their own issue.
- Checking that a review produced good findings. A human review of the cycle
  results remains the gate.
- A run that never reaches GitHub Actions, such as a disabled workflow. The
  Thursday night check covers a failed or skipped open run, not a disabled
  workflow.

## Open questions

- Should the cycle record its completion in one place instead of six issue states?
- Should a missing track fail a pull request check as well as the weekly run?
