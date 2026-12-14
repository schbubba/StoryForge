# Project instructions

These instructions define the required development process for this repository. They apply to every agent and every change, including documentation, tests, configuration, scripts, and application code.

## Source of truth and scope

- GitHub issues and approved milestone/phase plans are the authoritative record of planned work, scope, and acceptance criteria.
- This file defines how authorized work is performed; it does not authorize new product work by itself.
- Do not implement undocumented, untracked, or self-invented work. Do not silently expand an issue's scope because an improvement seems useful.
- Before implementation, identify the issue or issues being addressed and confirm their requirements and acceptance criteria. If requirements are unclear or conflict, stop and ask for clarification rather than guessing.
- Work necessary to satisfy an issue's acceptance criteria may be included when reasonably within that issue's scope. Record material scope decisions in the issue or pull request.
- When additional work is discovered that is not required for the current issue, create or update a GitHub backlog issue before implementing it.
- For unexpected security, data-loss, architectural, or other serious concerns, stop the affected work and report the concern. Do not independently undertake a broader redesign.

## Issue selection, status, and batching

- Every implementation task must be associated with one or more existing GitHub issues before work begins.
- Before touching implementation, mark every selected issue as Active using the repository's established labels/status convention. Do this individually for every issue in a batch.
- Keep each issue open and Active while its work is underway, under review, in a pull request, or waiting for CI.
- Batching is permitted when issues are related, compatible, or explicitly grouped in an authorized milestone phase. Batching is an efficiency technique, not a waiver of the normal process.
- For each issue in a batch, preserve its own scope, acceptance criteria, and traceability. Track which changes satisfy which issues.
- Do not combine unrelated changes merely for convenience. If issues have conflicting requirements, dependencies, or cannot be safely reviewed together, explain the specific conflict and propose splitting or sequencing the work.
- Do not declare batching categorically unsafe without identifying a concrete reason.
- If a batch grows beyond its authorized scope or becomes too large to review coherently, pause and report the situation.
- A phase may contain multiple batches. Complete and report each batch before moving to the next unless the user explicitly authorizes a different sequence.

## Implementation discipline

- Follow the architecture, conventions, and documentation already established in the repository.
- Prefer focused changes that satisfy the issue over broad refactors.
- Keep changes within the selected issues' scope.
- Add or update tests and documentation where required.
- Run relevant local checks before requesting review.
- Never claim a test, audit, build, or validation passed unless it was actually run and its result observed.
- If a required check cannot be run, report exactly what was not run and why.

## Mandatory independent code review

Every change gets an independent review. This is a standing rule, not a per-task choice.

- Run an independent review of the complete diff (freebuff-auditor) before committing, pushing, or merging.
- Include all changes in the batch and consider the requirements of every issue addressed.
- Quote or summarize what the auditor actually verified and report its findings.
- If the auditor is unavailable, say the independent review did not run. Do not substitute self-review or another implementation agent's inspection and call it independent review.
- Do not proceed to commit or push until the required review has run successfully.
- No exceptions for small, mechanical, documentation-only, or behaviour-preserving changes.
- Review changes end to end, including both sides of boundaries and contracts. For example, C# that emits a timeline must be checked against what src/inference/media accepts, not just against the C# tests.
- Fix every actionable finding and run the independent review again against the updated diff. Repeat until the auditor reports clean.
- If a finding is disputed or cannot be fixed safely, stop and report the finding and rationale. Do not characterize the review as clean or bypass the gate.

## Commit, pull request, CI, and merge

Changes land through the repository's documented branch and pull-request workflow (see README "Contributing" and docs/inference-service.md, section "Branch and pull request workflow").

1. Start from an up-to-date main and use an appropriately named working branch. Do not commit directly to main.
2. Complete implementation, local validation, and the mandatory clean independent review before committing or pushing.
3. Commit the reviewed changes with a clear, descriptive message, then push the branch.
4. Open a pull request against main. Reference every issue addressed using GitHub closing references where appropriate.
5. Describe the changes, tests and validation performed, independent review outcome, and any known limitations.
6. Wait for CI to finish. Do not merge while checks are pending or running.
7. The required checks are Python tests, OpenAPI drift, and C# client. All must pass.
8. Also inspect other CI checks, including Ruff, Python tests (Windows), and Package build. Investigate failures; do not dismiss them as harmless without evidence.
9. If CI fails, diagnose and fix the failure, update the branch, and wait for the relevant checks to pass again.
10. Re-run the independent review whenever the diff changes after review. The final diff must have a clean review.
11. Squash merge only after the independent review is clean and all CI checks have completed successfully.
12. Verify that the PR was actually merged and that every addressed issue has the correct resulting state.

The independent review rule is an agent operating requirement, not a GitHub ruleset requirement. The ruleset does not require an approving review; this does not waive the independent auditor requirement above.

## Completion and reporting

- An issue is not complete when implementation is finished, when a review is clean, when a branch is pushed, or when a PR is opened.
- It is complete only after the change is merged and GitHub reflects the resulting issue state.
- After merge, verify that each addressed issue is closed. If an issue remains open, determine why and correct its status when appropriate; otherwise report the reason it remains open.
- After each batch, provide a concise report listing: issues addressed and their status; branch and pull request; merge result; independent review outcome; CI results; tests run; deferred or blocked issues; new backlog issues created.
- At the end of an authorized phase, provide a phase summary showing all issues in the phase and whether each was merged, deferred, or blocked.
- Include deviations from the authorized plan and explain them.
- Before starting the next batch or phase, ensure the previous batch's GitHub tracking and report are up to date.

## Changes to this process

- Do not silently skip, weaken, reinterpret, or replace these instructions.
- Do not unilaterally decide that a review, issue-status update, pull request, CI check, or merge step is unnecessary.
- If a rule appears unsafe, inefficient, contradictory, or impossible to follow in a particular situation, explain the concrete circumstances and propose a specific adjustment.
- Ask the user for direction when a proposed change would alter the established process.
- A user-authorized exception applies only to the scope explicitly authorized. It does not permanently change this file or the general process unless the user explicitly requests that change.
