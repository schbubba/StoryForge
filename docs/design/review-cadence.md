# Review cadence and maintainability review

Status: implemented for the first phase (#634, #638, #636, #637). The weekly
cycle opens the six tracks in §2 and the nightly workflow updates one rolling
report issue. The deferred candidates in §5 remain recommendations. See
[`weekly-review-cycle.md`](weekly-review-cycle.md) for the weekly workflow.

The repository review process has six weekly tracks: code, maintainability,
security, Python package security, Node package review, and documentation.
Those tracks use one snapshot commit, one tracking issue per track, and a
recorded hand-off. CI also runs correctness, contract, build, and advisory gates
on every pull request and on every merge to `main`.

This document recommends a distinct maintainability review, adds a cheap
nightly signal that feeds that review, and keeps the existing Friday cleanup
rhythm and CI gates unchanged.

## 1. Maintainability review

### 1.1 Boundary from code and security review

The three review types answer different questions. A finding goes to the track
that owns its primary risk.

| Review | Primary question | Examples |
|---|---|---|
| Code review | Does the code do the right thing? | Defect, wrong edge case, regression, missing contract test, broken error path. |
| Security review | Can this cross a trust boundary or leak data? | Missing authorization check, unsafe path handling, secret exposure, weak TLS rule. |
| Maintainability review | Will the next change be harder, riskier, or slower because of this structure? | Oversized module or function, duplicated rules, unclear ownership, dead branch, brittle fixture, special case that blocks extension, architecture or documentation drift. |

If a maintainability review finds a correctness defect, it records the defect as
a code review finding instead of hiding it in a structural issue. If it finds a
security weakness, the security track owns it. Style preferences without a
change-cost or failure-risk argument are not findings.

### 1.2 Scope

The maintainability review inspects:

- **Complexity and size:** modules, classes, and functions that exceed a stated
  threshold or contain too many unrelated decisions to test and change safely.
- **Duplication and coupling:** the same rule copied across files, modules that
  reach through another module's storage or transport details, and cycles or
  unclear ownership at a documented boundary.
- **Dead or redundant code:** unreachable branches, unused compatibility paths,
  duplicate helpers, and special cases kept after their cause disappeared.
- **Patterns and consistency:** an established repository pattern bypassed for
  one feature without a recorded reason, or two competing ways to do the same
  operation.
- **Testability and tests:** critical logic reachable only through a large
  fixture or integration path, brittle fixtures, missing boundary tests, and
  tests that prove implementation detail instead of behavior.
- **Configuration and API design:** a generic setting that needs a new branch
  for every provider or workflow, a host API that leaks storage detail, or a
  contract that is hard to extend without breaking clients.
- **Architecture and documentation drift:** code that does not match
  [`architecture.md`](architecture.md) or another accepted design, and design
  text that no longer matches the implementation.

The review does not re-run the existing CI gates or repeat the package advisory
rows. The package tracks assess dependency posture; the maintainability track
assesses how the code is organized.

### 1.3 Evidence requirements

Every finding must contain enough evidence for a different person to reproduce
it without reading the reviewer's mind:

1. **Location:** repository path and line or symbol. For a cross-file finding,
   list every location.
2. **Evidence:** a measured value, a threshold breach, a repeated pattern shown
   with at least two occurrences, or a concrete scenario that exposes the
   structural cost. A claim such as "this feels complex" is not evidence.
3. **Impact:** the change or failure mode the structure makes harder. Name the
   affected workflow, boundary, or class of future change.
4. **Recommendation:** the smallest reasonable change direction. A full rewrite
   is not the default.
5. **Severity:** one of the levels in §1.4.
6. **Fingerprint (when available):** the nightly report fingerprint, so a
   recurring signal and its backlog issue stay linked.

### 1.4 Severity thresholds

Severity describes the cost of leaving the finding open, not how hard it is to
fix.

| Severity | Threshold | Typical response |
|---|---|---|
| High | A documented ownership boundary is violated; critical logic cannot be tested without a broad fixture; the same structure has caused repeated defects; or a size threshold is exceeded by at least 2x with broad change impact. | Open a backlog issue with concrete evidence; consider the next Friday cleanup or sooner if a current change is blocked. |
| Medium | A stated threshold is exceeded, or duplication/coupling/dead code has a concrete, localized change cost. | Open a backlog issue unless an existing issue already covers it. |
| Low | Local cleanup with no current behavior risk and no compounding change cost. | Report only when it compounds a proposed change or during a focused cleanup. Do not create a standalone issue for taste alone. |

The weekly maintainability track converts each accepted finding into a new
backlog issue unless an open issue already covers the same fingerprint or
problem. Each issue keeps the location, evidence, impact, recommendation, and
severity from the finding.

### 1.5 Finding format

Use this shape in the tracking issue and in new backlog issues:

```text
Fingerprint: <stable id, or "none">
Severity: high | medium | low
Location: <path:line or symbol>; <other paths>
Evidence: <measured size/threshold, repeated pattern locations, or scenario>
Impact: <what future change or failure this makes harder>
Recommendation: <smallest reasonable change>
```

The weekly maintainability issue asks for this format and links to this
checklist. It is the sixth weekly track; the documentation track still starts
only after all five audit tracks close.

## 2. Review-track matrix

Cadence is based on value, cost, noise, and what an earlier gate already
covers. Runtime and cost are expected ranges for this repository, not measured
guarantees.

| Check or track | Cadence | Why | Expected cost and noise | Existing gate not repeated |
|---|---|---|---|---|
| Python tests, Ruff, OpenAPI drift, C# client, UI, package build, package smoke | CI-triggered on pull request and `main` push | A change must fail before merge; repeating these nightly adds no new signal. | Existing CI cost; no nightly addition. | Do not run nightly. |
| Supply-chain checks: hashed Python locks, NuGet locks, pinned action SHAs | CI-triggered (`test_supply_chain.py`) | A new unpinned action or lock drift must be caught on the change that introduces it. | Already covered by the Python test job. | Do not run nightly. |
| Dependency advisory audit (`.NET`, Python, npm high/critical) | CI-triggered on pull request and `main` push | Existing gates fail on a high or critical advisory when the change is tested. A new advisory after merge cannot fail a run until the next push, but a nightly rerun needs all three toolchains and increases cost. Revisit if the repository has long gaps between merges. | CI cost already paid; nightly would add a full toolchain install for low-frequency change. | Not repeated nightly in this phase. |
| Code review | Weekly, Thursday open, Friday triage | Correctness and regression judgment needs a stable snapshot and time; it is the core Friday cleanup input. | Medium-to-high reviewer time; findings create backlog issues. | CI gates stay in CI. |
| Maintainability review (new) | Weekly, with nightly signals | Architecture, coupling, testability, and API design need judgment across files. Nightly size signals give the reviewer a current shortlist without opening noise. | Medium reviewer time; low extra noise because nightly findings stay in one report. | Does not repeat CI or package audits. |
| Security review | Weekly | Threat-model and trust-boundary changes need a stable snapshot and deep reading. | High reviewer time; findings create backlog issues. | CI advisory and supply-chain checks stay in CI. |
| Python package security review | Weekly | Assesses dependency posture, health, provenance, and whether a dependency is still needed beyond audit rows. | Medium reviewer time. | Does not repeat the dependency audit job. |
| Node package review | Weekly | Same posture review for the Node ecosystem. | Medium reviewer time. | Does not repeat `npm audit`. |
| Documentation review | Weekly, after the five audit tracks close | Updates docs against the same snapshot and records late changes. | Low-to-medium reviewer time. | Does not open backlog issues. |
| Nightly maintainability scan | Nightly, plus manual dispatch | Size thresholds and structural drift can change on any merge. A cheap deterministic scan gives the weekly reviewer fresh candidates and catches growth between weekly cycles. | Low: one standard-library script, a checkout, and one report issue update; no per-finding notification. | Not a correctness, security, or dependency gate. |
| Nightly dependency advisory monitoring | Deferred candidate | Would detect a newly disclosed high or critical advisory after the last merge. Not selected now because the three toolchains are expensive nightly and no observed gap justifies it yet. | High relative to the other nightly checks; low noise if limited to high/critical. | Would duplicate CI advisory commands when run. |

### 2.1 Why a sixth weekly track instead of five

The other option is to keep the current five issues and send the nightly report to
the existing code review track. That keeps the issue count and hand-off payload
unchanged, but the code track already has the broadest scope and the report only
lists candidates; structural debt would keep competing with correctness work
and no track would own the evidence and severity rules in §1.

Adding the maintainability track costs one more weekly issue and one more
reviewer pass. It gives structural findings one owner and makes the code track
smaller: code review keeps correctness, regressions, contract behavior, and
test gaps, while maintainability review takes complexity, duplication,
coupling, dead code, patterns, testability, extensibility, and
architecture/documentation drift. The schedule, snapshot, retry, hand-off, and
documentation gate stay the same.

## 3. Nightly workflow design

### 3.1 Schedule and safeguards

The nightly workflow is `.github/workflows/nightly-review.yml`.

| Item | Value |
|---|---|
| Workflow | `Nightly maintainability review` |
| Schedule | `17 6 * * *` (daily at 06:17 UTC). The offset avoids top-of-hour scheduling delays. |
| Manual run | `workflow_dispatch` from `main` only. A branch run is refused before the script starts. |
| Concurrency | Group `nightly-review`, `cancel-in-progress: false`. One run waits for the active run; two runs do not race on the report issue. |
| Timeout | 10 minutes for the job. |
| Permissions | `contents: read`, `issues: write`. The workflow does not need `contents: write` because it does not dispatch a review cycle. |
| Secrets | Built-in `GITHUB_TOKEN` only. No provider key and no new secret. |
| Runtime | Python 3.11, no third-party packages. |

The nightly workflow does not open weekly tracking issues, does not send the
weekly hand-off, and does not fail on findings. It fails on an invalid input,
an invalid baseline, a scan error, or a GitHub API error so an operator sees a
red run and a clear annotation.

### 3.2 Deterministic checks

The first version scans production source files only. Tests stay in the manual
maintainability review because test structure needs context; generated files
and dependency trees are excluded.

| Check | Scope | Threshold | Fingerprint |
|---|---|---|---|
| `python-module-size` | `src/**/*.py`, `scripts/**/*.py` | More than 800 lines | `python-module-size:<path>` |
| `python-function-size` | Functions and methods in the same Python files | More than 100 lines, including decorators and body | `python-function-size:<path>:<qualified name>` |
| `csharp-module-size` | `dotnet/src/**/*.cs`, excluding generated projects | More than 800 lines | `csharp-module-size:<path>` |
| `typescript-module-size` | `ui/src/**/*.ts` and `ui/src/**/*.tsx`, excluding `*.test.ts`, `*.test.tsx`, test directories, and generated API types | More than 500 lines | `typescript-module-size:<path>` |

The thresholds are objective and reproducible. They find candidates; the
weekly maintainability reviewer decides whether a candidate is actionable and
sets the final severity. A size signal defaults to medium severity.

The script emits one finding per breached threshold with path, line range
where available, measured value, threshold, and fingerprint. Line numbers do
not change the fingerprint.

### 3.3 Report issue and weekly relationship

The script updates one consolidated GitHub issue titled
`[nightly-review] Rolling maintainability report`.

- On each run it looks for an open issue with that exact title. If one exists,
  it rewrites the issue body; it does not add a comment per run or per finding.
- If no open report issue exists, it creates one. If a person closed the report
  issue after triage, the next run creates a new open report; it does not
  reopen the closed one.
- The body contains the snapshot commit, the UTC report date, counts of active,
  baselined, and expired findings, the active findings in the §1.5 format, and
  a short triage note. Baselined findings are counted rather than listed; the
  baseline file is the record of them.
- The same Markdown goes to the Actions step summary and the log.
- The nightly workflow leaves the weekly cycle schedule and hand-off untouched.
  The weekly cycle still opens six tracking issues: five audit tracks (code,
  security, Python package security, Node package review, and maintainability)
  plus documentation. It keeps the same snapshot, retry, hand-off, and
  documentation gate.

The weekly maintainability reviewer starts from the active findings in the
report. It turns each accepted finding into a backlog issue unless an open
issue already covers it. The issue body includes the fingerprint so a later
search can match it. The reviewer leaves the report open for the next night.
The report is not a gate and does not interrupt Friday cleanup; findings
accumulate until the weekly review.

### 3.4 Baseline and suppression

`.github/nightly-review-baseline.json` records accepted existing findings. Each
entry has:

- `fingerprint`, `check`, and `path`;
- `reason`, which says why the current state is accepted;
- `expires`, an ISO date (`YYYY-MM-DD`).

A finding whose fingerprint matches an unexpired entry is baselined. If its
entry is expired, the finding is active again and the report names the expired
suppression. A malformed baseline stops the run with a nonzero exit. Baseline
changes land through a normal pull request, so suppression is reviewed like
code. A reviewer may remove an entry when the finding is resolved or no longer
accepted.

For a burn-down issue such as #990, any remaining finding from its frozen
snapshot needs an owner-approved rationale and an expiry no more than 90 days
away. Do not add a baseline entry only to make a snapshot look complete. New
findings outside that snapshot stay active in the rolling #641 report and feed
the normal weekly triage. Resolved findings disappear from the report
automatically. Recurring findings keep the same fingerprint, so the weekly
reviewer can find the earlier issue by fingerprint.

### 3.5 Deduplication and notifications

- **One nightly report:** exact-title lookup, one open issue, body replace, and
  a non-cancelling concurrency group prevent duplicate report issues and
  overlapping updates.
- **No nightly per-finding issue:** all signals accumulate in the report; only
  the weekly maintainability review opens backlog issues.
- **No weekly duplicate:** the reviewer searches open issues for the
  fingerprint and the named problem before creating a new issue.
- **No downstream hooks:** the nightly workflow does not send
  `repository_dispatch` and does not modify weekly tracking issues.
- **Quiet normal runs:** a clean scan updates the report count to zero active
  findings and prints a clear summary. It does not add comments or notifications
  beyond the report issue update.

## 4. Required changes

| Area | Change |
|---|---|
| `scripts/weekly_review.py` | Narrow the `code` track to correctness, regressions, contract behavior, and test gaps; add the `maintainability` track as the sixth track with the §1 checklist and nightly report link; keep the documentation gate over all five audit tracks; replace hard-coded "five" counts with the review list length. |
| `scripts/nightly_review.py` | Add the standard-library scanner, baseline loader, report renderer, GitHub report-issue backend, CLI validation, dry-run, and step summary writer. |
| `.github/nightly-review-baseline.json` | Record accepted existing findings with reason and expiry. |
| `.github/workflows/nightly-review.yml` | Add the scheduled and manual workflow with the safeguards in §3.1. |
| `.github/workflows/weekly-review.yml` | Update comments from five issues to six; keep both crons, concurrency, permissions, and hand-off unchanged. |
| `tests/unit/test_weekly_review.py` | Update counts, titles, hand-off payload, documentation gate, and issue body checks for six tracks. |
| `tests/unit/test_nightly_review.py` | Cover checks, exclusions, fingerprints, baseline validation and expiry, report rendering, backend reuse/create/update, CLI input checks, and workflow contract. |
| `docs/design/weekly-review-cycle.md` | Document six tracks, the maintainability track, and the link to the nightly report. |
| `docs/design/review-cadence.md` | The reviewed design and status for this implemented phase. |
| `README.md`, `docs/design/architecture.md` | Link the review cadence and maintainability recommendation. |
| Existing CI gates | No changes. Do not add nightly repeats of CI, and do not weaken existing checks. |

## 5. Phased implementation plan

The three phases touch one small review-automation subsystem and are related
enough to batch into one branch and pull request. Each phase keeps its own
issue and acceptance criteria.

| Phase | Issue | Scope | Acceptance |
|---|---|---|---|
| Plan | #634 | This document, links, and the implementation issue breakdown. | Reviewed design matches all six expected outcomes of #634. |
| 1 | #638 | Narrow the code track scope; add the sixth weekly maintainability track, checklist reference, issue body format, and updated tests/docs. | Weekly cycle opens six distinct issues; code and maintainability scopes do not overlap; documentation stays gated; snapshot and hand-off still hold. |
| 2 | #636 | Add the nightly scanner, fingerprinting, baseline, report rendering, backend update, and unit tests. | Re-running is idempotent and report output is deterministic; baseline expiry and malformed data behave as specified. |
| 3 | #637 | Add the nightly workflow, documentation updates, links, and workflow contract tests. | Nightly workflow runs safely; docs state cadence, severity, baseline, and triage ownership; all local checks pass. |

The phases are batched because they share tests, documentation, and the same
review automation boundary. Phase 1 can land without the nightly workflow, but
the maintainability issue body refers to the report that Phase 2 and Phase 3
provide, so the batch is the clean review unit.

### Deferred candidates

- **Nightly dependency advisory monitoring.** Deferred until the repository has
  a demonstrated gap between merges or CI advisory coverage changes. The
  existing `Dependency audit` job remains the gate for high and critical
  advisories.
- **Automatic per-finding backlog issue creation.** Deferred because it creates
  duplicates and notifications before weekly triage; the consolidated report
  is the queue.
- **Automated architecture or duplicate-code judgment.** Deferred because a
  reliable check needs semantic context that a cheap standard-library scan
  does not have. The weekly maintainability review covers it with evidence.
- **New GitHub labels.** Not changed by this design. Findings can use existing
  kinds and priorities until the label taxonomy is accepted.

## Open questions

- Should the baseline expiry default be one quarter or one release, after the
  first few weekly cycles show how often accepted debt changes? The first
  baseline entries expire on 2027-03-31; later re-reviews choose the next
  expiry date.
- Should a future nightly scan include test module sizes with a separate
  threshold? The first version leaves tests to the manual review because large
  tests often reflect fixture structure rather than production complexity.
