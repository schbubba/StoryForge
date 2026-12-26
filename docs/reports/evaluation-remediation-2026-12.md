# Evaluation remediation report — December 2026

Date: 2026-12-26

Baseline: `origin/main` at `f8c78d8` (25–26 December 2026).

Prior evaluation: [StoryForge full-platform valuation, revision 4](storyforge-full-platform-valuation-2026-12-25.md) (`e8bf555`, 25 December 2026).

Scope: baseline assessment, documentation and maintainability remediation, and
reconciled evidence. No application behavior, database schema or CI gate was
changed in this documentation PR. Focused feature proposals are in
[No-paid-dependency feature opportunities](no-paid-dependency-feature-opportunities-2026-12.md)
and their issues; broad feature implementation was not started.

## 1. Current baseline

### 1.1 Repository and CI

- **Commit:** `f8c78d896055d7fede8ba1e837aa20b87ded590c` (`f8c78d8`), the merge
  of PR #1123. The prior valuation baseline was `e8bf555`; **12 commits** and
  **180 changed files** (`+55,323/-1,396`) landed since then, mainly platform
  calendar C1–C10 (`c8887cc` through `89ce670`) and managed-vault Google
  Calendar wiring (`f8c78d8`).
- **CI:** all **18 of 18 checks passed** on `f8c78d8` in the automatic `main`
  push run. There were no open pull requests when this work started.
- **Test counts on `f8c78d8` (from the CI job logs):**
  - Python Ubuntu: **1,542 passed, 8 skipped**.
  - Python Windows: **1,539 passed, 11 skipped**.
  - .NET: **1,174 passed** (1,092 `StoryForge.Tests`, 69 client, 6 stub, 7
    contract).
  - UI: **545 passed in 82 files**.
  - Browser E2E: **22 passed**.
  - Primary tests total **3,261**, plus **22 browser E2E** tests.
- **Repository shape:** 90 Markdown files under `docs/` before these two new
  reports (92 including them); 28 design documents remain under `docs/design/`.
  The documentation categories remain broad and overlapping; the audit below
  records the corrections made rather than a document rewrite.

### 1.2 Maintainability baseline

The nightly dry run on `f8c78d8` reports:

| Measure | Count |
| --- | ---: |
| Active findings | **14** |
| Baselined findings matched | **24** |
| Expired suppressions | 0 |

The open rolling issue `#641` last reported snapshot `3d58256` with 4 active
findings and 24 baselined findings. Revision 4 of the valuation stated 5 active
findings and 24 baselined findings, but did not name the fifth; a dry run on
`e8bf555` gives 2 active and 24 baselined (`_media_case` and `verify_connection`).
The extra active findings on `f8c78d8` are new calendar modules and the calendar
overlay in `OperationDetailPage.tsx`.

The checked-in baseline had **25 suppressions**. One,
`typescript-module-size:ui/src/pages/ProjectPage.tsx`, no longer matches because
the file is 352 lines, below the 500-line threshold. That stale entry was
removed; the file now has 24 valid suppressions.

### 1.3 Existing issues and duplicate check

- The only open issue before this work was **#641**, the rolling maintainability
  report. No open issue covered the current calendar module-size fingerprints.
- Calendar issues **#1102 and #1104–#1113 are closed and implemented** on
  `main`. They must not be recreated as proposed work.
- The external-dependency register in [docs/backlog/README.md](../backlog/README.md)
  remains the record for externally blocked acceptance items (#971, #975, #979,
  #980, #985, #986, #997 and trackers #961–#963). Those items were not closed
  as completed.
- Twelve new issues were created for the remediation and zero-paid backlog:
  **#1124–#1135**. They are listed in §4 and in the feature opportunities report.

### 1.4 Capabilities the evaluation understated

Revision 4 was prepared on 25 December 2026, before the calendar implementation
merged. The current repository contains more platform capability than that
report describes:

- `StoryForge.Calendar` with `calendar.db`, migrations 1–3, organization-scoped
  single-writer storage, retention and purge hooks, backup/restore validation and
  lease-guarded outbox claims.
- Human-only calendar and event API with `calendar.read`, `calendar.write` and
  `calendar.manage`; personal, organization and project calendars; daily/weekly
  recurrence; exceptions; idempotency; ETag checks; private-event busy projection;
  `.ics` export and calendar audit events.
- Unified read-only operational overlays for commitments, work items, standalone
  decisions, reservations and automation triggers, plus the Calendar page with
  day/week/month/agenda views and a sharing/sync panel.
- Local-first capability-URL subscription feeds with rotation, revocation,
  rate limits, ETag/304 and privacy filtering.
- Optional Google Calendar OAuth/connection lifecycle, one-way outbound sync and
  gated two-way sync with conflict resolution, using the managed runtime vault
  adapter added in `f8c78d8`. Live Google OAuth, live sync and manual subscriber
  checks are still unverified.

Document reporting was already included in revision 4; its implemented status
and limits are preserved.

## 2. Documentation audit

Documents were classified against the current code and reports. Historical
assessment records were kept as snapshots with dated correction notes rather
than rewritten.

| Document | Classification before fix | Action |
| --- | --- | --- |
| `README.md` | Current but incomplete in places; **contradictory** calendar row said “no calendar UI, feeds or external provider connections yet”. | Updated calendar, reporting, UI/API, architecture, backup and documentation sections; added the implemented reporting row and links. |
| `docs/design/platform-calendar.md` | **Superseded proposal status**: said no calendar module exists and C1–C10 had not started. | Added implementation status and preserved the original proposal and baseline inventory as historical record; updated C1–C10 tracking. |
| `docs/design/document-reporting-services.md` | **Superseded proposal status**: said it added no code and follow-ups were unopened. | Added implemented first-slice status and evidence links; marked the follow-up table as historical decomposition. |
| `docs/design/document-reporting-phase0-decisions.md` | Historical decision record; **stale open-gate** status for PDF packaging. | Recorded that the R9/R10 owner gate is resolved; kept remaining open limits (confidential field grants, scheduled/triggered generation). |
| `docs/design/architecture.md` | Current but incomplete; backup section **inaccurate** (“Backups are manual … follow-up”). | Updated current-state date, UI/API/storage rows, added Reporting and Calendar rows, and corrected partial versus full-instance backup text. |
| `docs/design/business-operations-layer.md` | **Partly contradictory**: top status listed only Phases 1–4 while §10 says Phases 1–7 complete; old “no webhook/inbound event log” baseline text read as current. | Updated top status and marked the old baseline statements as pre-M12; preserved the deferred public outbound webhook limitation. |
| `docs/design/organization-rbac.md` | Current but incomplete: “planned reporting routes” wording. | Changed to implemented reporting route policy and named the policy file. |
| `docs/design/mcp-server.md` | **Stale** “host has no general rate limit outside `/mcp`” statements contradicted #968. | Updated to the implemented general `/api` limiter and persistent login/pairing limits, retaining the in-memory per-process limitation. |
| `docs/design/security-audit.md` | Current and accurate; one ambiguous backup row. | Clarified standalone audit backup encryption versus encrypted full-instance backup. |
| `docs/install-and-upgrade.md` | Current and largely accurate; data-directory and partial-backup lists **incomplete**. | Added `reporting.db` and named `reporting.db`/`calendar.db` in partial-backup exclusions; verified rate-limit, full-backup, PDF and signing/update sections. |
| `docs/handover.md` | Draft record; **incomplete** ownership map and stale #990 reference. | Added Reporting/Calendar paths, roles and module notes; changed active maintainability reference to #641; clarified partial backup exclusions. |
| `docs/backlog/README.md` | Current external register; not a place for internal work. | Added the new internal zero-paid issue list and a separate calendar live-acceptance external entry; kept the external register rule. |
| `docs/README.md` | Current but incomplete (no remediation/opportunity reports). | Updated index date and report links; labelled revision 4 as a dated snapshot. |
| `docs/reports/storyforge-full-platform-valuation-2026-12-25.md` | Historical snapshot with **duplicate connector-gap statements** and a non-reproducible active count. | Added a post-snapshot note, consolidated the connector gap in §2.3, made §2.4/§7.3 refer to it, and reconciled maintainability counts without removing limitations. |
| `docs/reports/storyforge-valuation-improvement-roadmap-2026-12.md` | Historical plan with **stale calendar status** saying C1–C10 had not started. | Added a dated correction note while preserving the original roadmap table. |
| `docs/design/document-reporting-phase0-decisions.md`, platform calendar C11–C13, business-operations outbound webhooks, architecture target gaps | Planned but not implemented. | Left as explicit proposals/limits; not counted as shipped behavior. |
| `archive/workflows/` story packages, milestone summaries, earlier valuation revisions | Historical/reference or abandoned for default distribution. | Kept as records; no archive moves or deletions. |

No documentation was deleted. Historical and superseded material is labelled
in place so that older design and valuation evidence remains available.

### 2.1 Evaluation consistency

The connector gap was repeated in the capability table, weaknesses list and
asset-value table. The canonical statement now lives in §2.3 of the valuation
report:

> No CRM, ERP, payment, email or generic database connectors; no live vendor
> connectors or public outbound webhooks. Google Calendar is the only external
> business connector and live provider acceptance is not recorded.

The other locations now point to that statement instead of repeating a
different list. The limitations remain intact: the platform does not claim CRM,
ERP, payment, email, generic database, live vendor connector or public outbound
webhook support. The platform calendar is recorded separately as an implemented
local-first module with optional Google sync and unverified live acceptance.

## 3. Maintainability review

### 3.1 Active findings (14)

All 14 active findings were reproduced on `f8c78d8`. They are valid. They were
not fixed in this documentation PR because the calendar findings require
cohesive code splits with their own focused tests. They are grouped into
appropriately sized follow-up issues (`#1124`–`#1127`) rather than hidden behind
new baseline entries.

| Finding | Current / threshold | Disposition |
| --- | ---: | --- |
| `dotnet/src/StoryForge.App/Web/Calendar/CalendarConnectionEndpoints.cs` | 1810 / 800 | Split connection/OAuth, sync status/conflicts and mapping helpers — #1125. |
| `dotnet/src/StoryForge.App/Web/Calendar/CalendarEventEndpoints.cs` | 804 / 800 | Small extraction with host endpoint split — #1125. |
| `dotnet/src/StoryForge.App/Web/Calendar/CalendarFeedsEndpoints.cs` | 865 / 800 | Separate public feed serving from authenticated feed management — #1125. |
| `dotnet/src/StoryForge.App/Web/Calendar/CalendarSyncWorker.cs` | 1972 / 800 | Highest-risk split: outbound, inbound, reconciliation and conflicts — #1125. |
| `dotnet/src/StoryForge.Calendar/CalendarStore.Events.cs` | 883 / 800 | Extract event persistence/rollback units — #1124. |
| `dotnet/src/StoryForge.Calendar/CalendarStore.Sync.cs` | 1548 / 800 | Split sync mappings/outbox from conflict persistence — #1124. |
| `scripts/live_provider_acceptance.py:_media_case` | 110 / 100 | Extract result/usage helpers — #1127. |
| `src/inference/api/routes.py:verify_connection` | 111 / 100 | Extract request/verification helpers — #1127. |
| `ui/src/api/calendarApi.ts` | 564 / 500 | Split API wrappers by domain — #1126. |
| `ui/src/lib/calendarDates.ts` | 530 / 500 | Split date arithmetic from display formatting — #1126. |
| `ui/src/pages/CalendarPage.tsx` | 1072 / 500 | Extract page state/view hooks and overlays — #1126. |
| `ui/src/pages/OperationDetailPage.tsx` | 543 / 500 | Extract calendar overlay component/hook — #1126. |
| `ui/src/pages/calendar/CalendarEventForm.tsx` | 1316 / 500 | Split form state/validation and recurrence sections — #1126. |
| `ui/src/pages/calendar/CalendarSharingPanel.tsx` | 573 / 500 | Split feed sharing from Google sync/conflict UI — #1126. |

Cause: twelve findings are new calendar modules or a calendar overlay; the two
Python findings predate the calendar batch. None of the active findings indicates
a correctness defect, and no tests were weakened.

Even the smallest overages touch runtime verification or calendar route code.
Mixing those code and test changes into this wide documentation/backlog PR would
make review less focused and would not provide new test evidence for the
calendar modules. They remain in small, independently reviewable issues
(#1125, #1127) with the required focused tests named in their acceptance
criteria; the deferral is a scope choice, not a claim that code changes are
impossible.

### 3.2 Baselined findings (24)

All 24 matched suppressions remain valid on `f8c78d8`; each expires 2027-03-31.
They have generic rollout reasons and should stay baselined for weekly triage
until their files are next changed. No new baseline entries were added.

| Baselined finding | Current / threshold |
| --- | ---: |
| `dotnet/src/StoryForge.App/Web/WebCommand.cs` | 1654 / 800 |
| `dotnet/src/StoryForge.App/WorkflowCommand.cs` | 885 / 800 |
| `dotnet/src/StoryForge.Conductor/Projects/ProjectStore.cs` | 865 / 800 |
| `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunService.cs` | 2183 / 800 |
| `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunStore.cs` | 2898 / 800 |
| `scripts/check_integration_docs.py:check_readme` | 114 / 100 |
| `src/inference/api/routes.py:verify_integration` | 193 / 100 |
| `src/inference/main.py:create_app` | 400 / 100 |
| `src/inference/media/assembly.py:build_command` | 148 / 100 |
| `src/inference/media/registry.py:media_catalog_and_availability` | 174 / 100 |
| `src/inference/providers/anthropic/adapter.py:AnthropicProvider.stream` | 128 / 100 |
| `src/inference/providers/openai_compatible/adapter.py:OpenAICompatibleProvider._normalise` | 156 / 100 |
| `src/inference/providers/openai_compatible/adapter.py:OpenAICompatibleProvider.stream` | 119 / 100 |
| `src/inference/services/inference_service.py:InferenceService.stream` | 138 / 100 |
| `src/inference/services/model_selection.py:ModelSelectionService.rank` | 112 / 100 |
| `src/inference/workflow/media_handlers.py:media_generate` | 134 / 100 |
| `src/inference/workflow/packaging_handlers.py:svg_sanitize` | 116 / 100 |
| `src/inference/workflow/text_handlers.py:_text_step` | 188 / 100 |
| `src/inference/workflow/timeline_handlers.py:timeline_build` | 124 / 100 |
| `src/inference/workflow/timeline_render_handlers.py:timeline_render` | 149 / 100 |
| `src/inference/api/routes.py` module | 2007 / 800 |
| `src/inference/configuration/settings.py` module | 940 / 800 |
| `src/inference/integrations/loader.py` module | 1273 / 800 |
| `src/inference/providers/openai_compatible/adapter.py` module | 1003 / 800 |

### 3.3 Resolved suppression

| Entry | Evidence | Action |
| --- | --- | --- |
| `typescript-module-size:ui/src/pages/ProjectPage.tsx` | 352 lines at `e8bf555`, `3d58256` and `f8c78d8`; below the 500-line threshold. | Removed from `.github/nightly-review-baseline.json`. |

### 3.4 Findings still open and risks

- 14 active findings remain open and are assigned to #1124–#1127. The largest
  new code sits in calendar sync and calendar host/store modules, so those
  splits are the highest maintainability priority.
- 24 baselined findings remain valid; all generic suppressions expire
  2027-03-31 and need triage before expiry. None were closed without evidence.
- Documentation remains large (90 existing Markdown files under `docs/` plus
  these two reports). This audit corrected current contradictions, but future
  feature PRs must update status notes and evidence links to prevent drift.
- `openapi.app.json` lists native calendar/event and reporting routes but not
  the host-mapped calendar feed, connection and sync routes; the architecture
  now states that boundary and issue #1135 tracks adding the missing contract
  paths in a separately scoped change.
- No live Google OAuth/sync, manual feed subscriber, independent penetration
  test, production signing, physical-device or clean-environment acceptance was
  performed here. Those limits remain in the external-dependency register.

## 4. Remediation and backlog changes

- Corrected 15 existing documents, including the documentation index and
  external backlog register; added two reports.
- Removed one resolved nightly baseline suppression.
- Preserved historical snapshots and design proposals with dated notes.
- Consolidated duplicate connector-gap wording in revision 4 and added a
  post-snapshot calendar note.
- Created maintainability issues:
  - #1124 — split calendar store event and sync partials.
  - #1125 — split calendar host endpoints and sync worker.
  - #1126 — split calendar UI modules and `OperationDetailPage` overlay.
  - #1127 — extract small Python helpers in live acceptance and
    `verify_connection`.
- Created zero-paid-dependency feature and verification issues:
  - #1128 — wire Operations integration secrets to the managed runtime vault.
  - #1129 — design spike for generic platform webhooks.
  - #1130 — design spike for scheduled and workflow/Operations-triggered report
    generation.
  - #1131 — design spike for dated source records for milestones, approval
    deadlines and scheduled deliverables.
  - #1132 — expose Google Calendar enablement and two-way sync through host
    configuration.
  - #1133 — design spike for email integration.
  - #1134 — design spike for read-only database connectivity adapters.
  - #1135 — add calendar feed, connection and sync routes to `openapi.app.json`.
- Added calendar live Google OAuth/sync and feed-subscriber acceptance to
  [docs/backlog/README.md](../backlog/README.md) as an external-dependent item.
  It is not a completion claim and is not closed.

## 5. Verification performed and remaining evidence

- Ran the nightly maintainability scan on `f8c78d8`: 14 active, 24 baselined,
  0 expired after removing the stale `ProjectPage.tsx` suppression.
- Reviewed all 14 active and 24 baselined findings against file line counts and
  code paths; checked no open issue duplicates the new fingerprints.
- Verified current CI logs for `f8c78d8`: 18 of 18 checks passed; extracted the
  test counts in §1.1.
- Ran `scripts/check_docs_links.py` and `scripts/check_integration_docs.py`
  locally; both passed. Searched current documents for the stale status phrases
  found in the audit and reviewed the edited windows. No application tests or
  behavior were changed by this documentation PR.
- Independent review is recorded in the PR. Any review findings are fixed or
  stated in the PR before squash merge.

Remaining risks are the open active findings, the expiring baseline entries,
unverified live calendar/Google and external acceptance items, and the normal
drift risk of a large documentation and design footprint.
