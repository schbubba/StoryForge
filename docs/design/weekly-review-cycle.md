# Weekly review cycle

Status: implemented as a scheduled workflow and a script. The repository has no
machine-to-machine Freebuff endpoint, so the last step is a GitHub
`repository_dispatch` event and a listener is still required. Read §6 before you
rely on the hand-off.

`.github/workflows/weekly-review.yml` runs `scripts/weekly_review.py`. The
script opens the five tracking issues for one cycle and sends the hand-off.

## 1. Schedule

| Item | Value |
|---|---|
| Workflow | `Weekly review cycle` |
| Cron | `0 22 * * 4` (Thursday 22:00 UTC) |
| Timezone | UTC. GitHub schedules use UTC and ignore daylight saving. |
| Goal | The reviews are ready for review on Friday morning. |
| Manual run | `workflow_dispatch`, optional cycle id, from `main`. |

A manual run from a branch reviews that branch's commit. Run it from `main` for
a normal cycle. A scheduled run uses the tip of the default branch, which is the
snapshot commit.

## 2. Cycle id and snapshot

The cycle id is the ISO-8601 week: `2026-W51`. The ISO year can differ from the
calendar year at the turn of the year, so the id comes from
`date.isocalendar()`, not from the month or the day.

The snapshot is one commit SHA. All five issues record the same SHA. A review
must use that commit, not a later tip, so two tracks cannot review different
code. The SHA is written in each issue body and in the run summary.

## 3. The five tracks

| Key | Title | Output |
|---|---|---|
| `code` | Code review | Actionable findings as new backlog issues. |
| `security` | Security review | Actionable findings as new backlog issues. |
| `python-packages` | Python package security review | Actionable findings as new backlog issues. |
| `node-packages` | Node package review | Actionable findings as new backlog issues. |
| `documentation` | Documentation review | Documentation edits only; no new issues. |

The four audit tracks may run independently. The documentation track starts
after they close, compares the same snapshot and records each change that was
accepted after the snapshot and its effect on the documentation. A discrepancy
that needs a code change is written in the documentation issue, not opened as an
issue from that pass.

The package reviews assess dependency posture, lockfiles, provenance, health and
whether a dependency is still needed. They do not repeat the `Dependency audit`
CI job, which already runs the automated advisory checks.

## 4. Ordering and gates

The script acts in this order:

1. Read the open tracking issues. If a cycle other than the current one is
   still open, stop: two cycles must not overlap.
2. Find the issues for the current cycle, open or closed, by their exact title.
3. Create each missing issue, one per track. A create failure stops the run
   before the hand-off.
4. Send the hand-off with the cycle id, the SHA and the five issue numbers.
   This step is reached only when all five issues exist or were found.

A retry for the same cycle reuses the existing issues. It never creates a
duplicate, and it does not reopen a closed review.

## 5. Failure visibility

- A failed GitHub call exits non-zero and adds an `::error::` annotation.
- A skipped run prints the open earlier cycle, writes it to the step summary and
  exits 0. The open issues are the visible signal; the run is not a failure.
- The step summary lists all five issue links, the snapshot and whether the
  hand-off was sent.
- Each issue says to keep it open until the review is done or reported as
  incomplete. A cycle is not complete while an issue is open.

The workflow has a 10-minute timeout and a `weekly-review` concurrency group
with `cancel-in-progress: false`, so a second run waits instead of replacing the
first.

## 6. Hand-off

After all five issues exist, the script sends
`repository_dispatch` with event type `storyforge-review-cycle` and payload
`{cycle, sha, issues}`.

This repository has no Freebuff API endpoint, token or listener. The dispatch is
the repository-native notification point, not proof that Freebuff started. Until
a listener subscribes to the event, the five issues are the queue and a person
or agent picks them up from the issues. Do not record a cycle as dispatched to
Freebuff when no listener exists.

A later listener must be idempotent per cycle id and issue number: a manual
retry sends the same event again.

## 7. Permissions and secrets

The workflow uses the built-in `GITHUB_TOKEN` with `contents: write` (for the
dispatch) and `issues: write` (for the issues). It reads no provider key and
stores no new secret.

## 8. Not automated

- Starting a Freebuff run. See §6.
- Closing the tracking issues. The reviews close their own issue.
- Checking that a review produced good findings. A human review of the cycle
  results remains the gate.

## Open questions

- Which Freebuff listener will subscribe to `storyforge-review-cycle`?
- Should a missed cycle (no run for a week) raise an alert?
- Should the cycle record its completion in one place instead of five issue states?
