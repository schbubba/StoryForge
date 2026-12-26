# Unified platform calendar and external calendar interoperability

**Status:** Design record for issue #1102 (25 December 2026). The first
release C1–C10 is now implemented on `main` (issues #1104–#1113 closed); see
[Platform calendar interoperability verification](../reports/platform-calendar-interoperability-verification.md)
and the [evaluation remediation report](../reports/evaluation-remediation-2026-12.md).
Local-first calendars, events, operational overlays, UI, `.ics` export and
capability-URL feeds are implemented. Google OAuth and sync are implemented but
disabled by default; live Google OAuth, secondary-calendar sync and manual
feed-subscriber checks remain unverified. The original design text below is
kept as the 25 December proposal record; where it says "proposed", read the
implementation state above unless a later update says otherwise. C11–C13
remain unopened proposals.

**Scope:** Define a platform-level calendar experience that combines native
personal and shared events with read-only operational overlays, and define
local-first `.ics` export and read-only subscription feeds plus staged options
for Google and Apple ecosystem interoperability. The design preserves the
existing Business Operations calendar as an availability and business-hours
definition; it does not overload or replace it.

**Primary constraint:** StoryForge must remain useful without any external
provider connection. Export, subscription feeds, native events and operational
overlays belong to the local-first release. Google or Apple connections are
optional later layers.

## 1. Summary and proposed direction

StoryForge already has strong scheduling primitives inside Business Operations:
one organization default IANA time zone, named availability calendars with
weekly windows, date overrides, dated exceptions, closures and DST-safe
resolution; commitments with fixed or business-day/hour deadlines and service
windows; work items and standalone decisions with due dates; resources with
availability rules, buffers and conflicts; reservations with lifecycle
commands; and scheduled automation triggers backed by durable rules and an
event log. It also has organization RBAC, a hash-chained security audit,
idempotency and ETag conventions, integration outbox patterns, a managed vault,
full-instance backup, a responsive React UI and a Capacitor mobile shell.

It does not have a general event calendar, a unified calendar view, project
milestones, due dates on workflow approvals, scheduled deliverables, iCalendar
export, calendar subscription feeds, or any Google, Apple, CalDAV or EventKit
integration. The Operations calendar answers "when is this business or resource
available to serve?" It is not a container for meetings, appointments,
reminders or invitations.

The proposed direction has six parts:

1. **A separate `StoryForge.Calendar` host module and `calendar.db`.** It owns
   only general calendars, native events, recurrence exceptions, participants,
   reminders, publication metadata and sync state. It does not own operational
   records or business availability. A separate store is justified because
   general events have different ownership, permissions, data lifecycle and
   synchronization concerns from `operations.db`.
2. **Read-only operational overlays through providers.** The host composes
   permission-checked query providers over existing stores for commitments, work
   items, standalone decisions, reservations and automation triggers. The
   calendar module never reads another module's SQLite database directly and
   never copies operational records into its own tables or becomes a second
   system of record.
3. **A unified query and actionable-entry contract.** One bounded, filtered
   query returns native entries plus operational entries for the caller's
   active organization. Every entry includes its source, authoritative id,
   status, deep link, server-computed allowed actions and `editableInCalendar`.
   Operational entries are always read-only in the calendar; edits go through
   the owning module's API and permissions.
4. **Native personal and shared events.** Personal calendars are private to
   their owner. Organization and project calendars provide shared events inside
   one organization. Events support timed and all-day times, IANA zones, plain
   text details, visibility, reminders stored for export, and a bounded
   daily/weekly recurrence subset with single-occurrence exceptions. External
   email invitations and iTIP messaging are deferred.
5. **Local-first `.ics` export and read-only subscription feeds.** A selected
   native event can be downloaded as `.ics`. A user can publish a native
   calendar through a per-feed capability URL after an explicit preview and
   field selection. Feeds support ETag, conditional requests, refresh hints,
   bounded ranges, rate limits, immediate revocation and rotation. A capability
   URL is a bearer secret and is treated as one.
6. **Staged external provider paths.** Google Calendar is the first feasible
   server-side provider: use OAuth 2.0 with the narrowest
   `calendar.app.created` scope, a dedicated StoryForge-created secondary
   calendar, polling-first incremental sync, and outbox/idempotency/conflict
   rules. Apple has no generic server-side iCloud Calendar REST API. Apple paths
   are the Calendar app subscription feed, an optional future on-device
   EventKit integration in a native app, and a deferred CalDAV feasibility
   decision. Provider sync is never required for local-first use.

The design intentionally keeps the first release smaller than the full
interoperability vision: all native `.ics` export and subscription feeds work
without external connections; one-way Google outbound sync precedes two-way
Google sync; recurring-event provider sync and Apple CalDAV are deferred until
their own decisions.

## 2. Current-state inventory

This section is a historical evidence inventory from the design spike, not a
current-state claim. Paths are relative to the repository root at `origin/main`
`80909ab` (25 December 2026). At that baseline, no calendar interoperability
code was found: a repository search for `webcal`, `text/calendar`, `VCALENDAR`,
`iCalendar`, `.ics`, `CalDAV`, `Google Calendar` and `Apple Calendar` outside
generated files and documentation returned no matches. C1–C10 were implemented
in the following merge sequence.

### 2.1 Operations business calendars and time zones

| Item | Current implementation | Behavior and limit |
| --- | --- | --- |
| Organization default time zone | `dotnet/src/StoryForge.Operations/OperationsCalendarModels.cs`, `OperationsCalendarTimeZones.cs`, `OperationsStore.Calendars.cs`; routes `GET/PUT /api/operations/organization-time-zone` in `OperationsEndpoints.Calendars.cs` | One IANA default per organization in `operations.db` (`organization_time_zones`, migration 11), UTC when absent. Invalid names and Windows ids are rejected. `operations.read` reads; `operations.resources.manage` (human-only) writes with idempotency, ETag/If-Match and `organization.time_zone.changed` audit. |
| Availability calendars | `OperationsCalendarModels.cs`, `OperationsCalendarResolver.cs`, `OperationsStore.Calendars.cs`; routes `/api/operations/calendars` and `/api/operations/calendars/{calendarId}` | Organization-owned business/service availability only: IANA zone, bounded weekly windows (`mon`..`sun`, local `HH:mm`), date overrides, dated exceptions and closures. `operations.read` reads; `operations.resources.manage` human-only writes; versioned, ETag/If-Match, idempotency, `calendar.changed` audit. Used by commitments and resource availability. |
| DST-safe resolution | `OperationsCalendarResolver.cs`; tests in `OperationsFoundationTests.cs`, `OperationsPhase4ExitProofTests.cs`, and related Operations tests | Uses only explicit IANA zones, never the host zone. Nonexistent spring-forward wall time resolves to the first valid instant at or after it; repeated fall-back time resolves to the first occurrence; continuous windows retain their resolved wall-clock end. Provides open windows, `IsOpenAt`, `IsWithinOpenHours`, `AddBusinessDays` and `AddBusinessHours`, bounded to 3,660 days. |
| Existing UI | `ui/src/pages/OperationsCalendarsPage.tsx`; API wrapper `ui/src/api/operations/calendars.ts` | Minimal settings form for organization time zone, availability calendars and commitment risk policy. It is not an event calendar. |

The Operations calendar is explicitly approved as availability/business hours,
not a general appointment or event store: `docs/design/business-operations-layer.md`
§4.4 and §8.1, and `docs/design/business-operations-phase0-decisions.md` Phase 4
gate decisions ("Calendars constrain commitment deadlines and service windows;
they do not start automations"). Phase 4 and Phase 5 gate decisions explicitly
list external calendar synchronization as out of scope.

### 2.2 Commitments, work items, decisions, resources and reservations

| Source | Model and time fields | Current routes and permissions | Tests |
| --- | --- | --- | --- |
| Commitments | `OperationsModels.cs` `CommitmentRecord`: `kind`, `title`, optional `dueAt`, `serviceWindowStart`, `serviceWindowEnd`, `timeZone`, states `promised`/`in_progress`/`at_risk`/`fulfilled`/`breached`/`cancelled`, governing `calendarId`, `deadlineKind` (`fixed`, `business_days`, `business_hours`), `deadlineAmount`, `deadlineAnchorAt`, `effectiveDueAt`, `breachedAt`. | `GET/POST /api/operations/{operationId}/commitments`; `GET/PATCH /api/operations/{operationId}/commitments/{commitmentId}`; `/cancel` and `/fulfill`; reads require `operations.read`, commitment writes use `operations.write` as mapped in `RbacAuthorization.cs`; human-only decisions/actions follow existing endpoints. Views: `/api/operations/today`, `/overdue`, `/views/at-risk`, `/views/bottlenecks`. | `OperationsPhase4ExitProofTests.cs`, `OperationsApiTests.cs`, `OperationsDomainTests.cs`, `OperationsWorkTests.cs`. |
| Work items | `OperationsWorkModels.cs` `WorkItemRecord`: status, priority, optional `dueAt`, queue/assignee, completion criteria, version, timestamps. Indexed by `(organization_id, due_at, status)` in migration 4. | `/api/operations/work-items`, `/{workItemId}`, `/assign`, `/reassign`, `/transition`, `/complete`, `/cancel`; reads use `operations.read`; writes use `operations.work.write`/`operations.work.assign` as mapped in `RbacAuthorization.cs`. | `OperationsPhase1Tests.cs`, `OperationsWorkTests.cs`, `OperationsApiTests.cs`. |
| Standalone decisions (approval deadlines) | `WorkItemDecisionRecord`: `prompt`, optional `dueAt`, status `open`/`recorded`, outcome, decider. `operations` index on `work_item_decisions` supports open/due queries. | `GET /api/operations/decisions` and `GET /api/operations/work-items/{workItemId}/decisions`; `POST /api/operations/work-items/{workItemId}/decision`; reads use `operations.read`; deciding is human-only and requires `operations.decision.review`. | `OperationsPhase1Tests.cs`, `OperationsWorkTests.cs`, `OperationsPhase7ApiTests.cs`. |
| Resources and availability | `OperationsResourceModels.cs` `ResourceRecord`: type, capacity shape (`calendar_time`, `quantity`, `external_slot`), IANA zone, optional P4.1 calendar, recurring weekly windows, bounded exceptions (`vacation`, `maintenance`, `closure`, `unavailable`), buffers, minimum gap, capacity. `ResourceAvailabilityRecord` returns computed windows, conflicts and exceptions with explicit `from`, `to`, `asOf`. | `/api/operations/resources` and `/resource-types`; `/resources/{resourceId}/availability` and `/alternatives`; reads use `operations.read`; writes use human-only `operations.resources.manage`. Availability range is at most 93 days. | `OperationsPhase5ExitProofTests.cs`, `OperationsApiTests.cs`, `OperationsWorkTests.cs`. |
| Reservations | `ReservationSetRecord`/`ReservationRecord`: set states `held`, `confirmed`, `cancelled`, `fulfilled`, `no_show`, `expired`; UTC `startAt`, `endAt`, blocked interval with buffer/gap snapshots, optional links to operation, commitment and work item; hold expiry. | `GET/POST /api/operations/reservations`; `/confirm`, `/move`, `/cancel`, `/fulfill`, `/mark-no-show`; reads use `operations.read`; commands require `operations.reservations.write` with `Idempotency-Key` and `If-Match`. | `OperationsPhase5ExitProofTests.cs`, `OperationsApiTests.cs`. |

All of these records are organization-scoped. Their cross-store references are
plain opaque ids, not cross-database foreign keys (`docs/design/business-operations-layer.md`
§5.1-§5.3). Operational views compute state from current rows and an explicit
`asOf`, with no second analytics store.

### 2.3 Automation schedules, rules, business events and notifications

| Item | Current implementation | Behavior and limit |
| --- | --- | --- |
| Rules and triggers | `dotnet/src/StoryForge.Operations/Rules.cs`; `Rules.DefinitionValidator*.cs`; `RuleTimeSchedules.cs`; `OperationsStore.Rules*.cs`; `OperationsStore.TimeTriggers*.cs`; `OperationsEndpoints.Rules*.cs`, `OperationsEndpoints.Triggers.cs` | Closed rule catalogue `phase3-v1`. Trigger kinds are `event` (typed business event filter) and `time` (fixed at, fixed interval, weekly days/local time with IANA zone, or relative offset before/after a referenced time). Runtime trigger rows have `nextDueAt`, `lastFiredAt`, catch-up policies (`latest`, `skip`, `all`), retries, lease/fencing and statuses `scheduled`/`due`/`running`/`succeeded`/`failed`/`disabled`/`cancelled`. Time references include commitment due/service window and work-item due. |
| Routes and permissions | `OperationsEndpoints.Triggers.cs`, `OperationsEndpoints.Rules.cs`; `RbacAuthorization.cs` | `GET /api/operations/rules`, `/rules/{ruleId}`, `/triggers`, `/triggers/{triggerId}` require `operations.rules.read`; trigger changes require human-only `operations.rules.manage`. Trigger state supports durable retries and visible failures. |
| Rule actions | `Rules.cs` `RuleCatalogue.ActionKinds`; `OperationsStore.RuleActions*.cs` | Closed actions include work-item and commitment changes, `event.emit` (only `notification.requested`), `workflow.run.request` and `reservation.request`. Rules can schedule a workflow run by combining a time trigger with `workflow.run.request`. There is no package-level workflow schedule separate from automation triggers. |
| Business events | `BusinessEvents.cs`; `OperationsStore.Events.cs`; `OperationsEndpoints.Events.cs` | Append-only organization event log with stable dotted types (including `commitment.at_risk`, `commitment.breached`, `reservation.created/changed/cancelled`, `run.*`, `trigger.fired/slot_skipped/failed`, `notification.requested`), safe payload limits (4,096 bytes, depth 2, 24 keys, no free text or personal content), `GET /api/operations/events` and SSE `/events/stream` under `operations.read`. Historical events are facts, not dated calendar entries. |
| Notifications | `OperationsStore.RuleRuns.Notifications.cs`; `OperationsStore.Integrations*.cs`; `OperationsIntegrationService.cs`; `OperationsOutboxDispatcher.cs` | `notification.requested` business events can queue `notification.deliver` integration outbox actions for active Operations integration connections with a rule grant. Adapter kinds are `webhook` and `signed_webhook`; dispatch uses leases, retries and unknown-outcome exceptions. There is no general user in-app reminder scheduler or email invitation delivery product. |
| Tests | `OperationsTimeTriggersTests.cs`, `OperationsEventsTests.cs`, `OperationsRulesTests.cs`, `OperationsRuleRunsTests.cs`, `OperationsPhase3ExitProofTests.cs`, `OperationsPhase6ExitProofTests.cs`, `tests/unit/test_mcp_operations.py` | Cover time-trigger scheduling and replay, rule validation/runs, event safety, notification delivery through fake adapters, and read-only MCP tools (`list_calendars`, `get_resource_availability`, `list_events`, etc.). |

### 2.4 Projects, runs, approvals, reporting and deliverables

| Item | Current implementation | Calendar-relevant fact |
| --- | --- | --- |
| Projects | `dotnet/src/StoryForge.Conductor/Projects/ProjectStore.cs`; `dotnet/src/StoryForge.App/Web/Projects/ProjectModels.cs`, `dotnet/src/StoryForge.App/Web/Projects/ProjectEndpoints.cs`; `ui/src/pages/ProjectPage.tsx` | Organization-owned project container. No milestone entity, milestone date, project due date or target date exists in the current models or UI. |
| Runs and workflow approvals | `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs`; `dotnet/src/StoryForge.App/Web/Projects/ProjectApi.cs` `Approvals`; `dotnet/src/StoryForge.App/Web/Projects/ProjectModels.cs` `ProjectApprovalDto`; `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunStore.cs` approvals table; `/api/projects/{projectId}/approvals` requires `project.read` | A pending workflow approval is `runId`, `stepId`, `attempt`, `ageSeconds`, `runLink`. Workflow approval records store decision, actor, note, decided time and round, but no due date or deadline. The `/approvals` UI lists waiting approvals; it does not compute an approval deadline. |
| Run and batch schedules | `WorkflowRunRecord`: created/updated/finished timestamps, optional project and request key. `dotnet/src/StoryForge.App/Web/Batches/BatchModels.cs`, `dotnet/src/StoryForge.App/Web/Batches/BatchEndpoints.cs`: `/api/batches` starts a group of runs immediately; `/cancel` cancels. | Runs and batches have no scheduled start time. A timer-scheduled workflow run exists only through an Operations time trigger and rule action. |
| Reporting and deliverables | `docs/design/document-reporting-services.md`; `dotnet/src/StoryForge.Reporting/`; `dotnet/src/StoryForge.Reporting/ReportCatalogDefaults.cs`; reporting UI and generated report records | Reporting generates on request and records generation timestamps. No scheduled report generation, delivery schedule or due date exists; scheduled reporting automation was explicitly left out of the first reporting slice. Project deliverables are a derived view of declared workflow outputs and artifact versions; they have no due date. |
| Artifacts and exports | `ProjectArtifactRecord`/`ArtifactRevisionRecord` in `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs`; project export/reporting routes | Artifact versions and report documents are time-stamped content, not calendar entries. They can be deep-linked, but no due or scheduled date is stored. |

**Consequence:** the requested operational overlays are not all available in
the current data model. Commitments, work items, standalone decisions,
reservations and scheduled automation triggers have dates that can be projected.
Project milestones, workflow approval deadlines, scheduled deliverables and
scheduled reporting do not exist. The design must show a gap, not invent a date
by using `createdAt` or `updatedAt` as if it were a deadline.

### 2.5 UI, navigation and accessibility

- `ui/src/components/Layout.tsx` defines the primary desktop navigation:
  Workflows, Projects, Artifacts, Runs, Approvals, Operations, Reports, Batches,
  Organizations, Settings. The navigation has a collapsible menu below 800 px
  and closes after navigation; CSS breakpoints also cover 600 px, 900 px and
  950 px. `ui/src/App.tsx` defines `/operations`, `/operations/work-items`,
  `/operations/work-items/:workItemId`, `/operations/queues`,
  `/operations/decisions`, `/operations/definitions`, `/operations/rules`,
  `/operations/calendars`, `/operations/resources`,
  `/operations/integrations`, `/operations/reports` and
  `/operations/:operationId`.
- Existing calendar-related UI is the minimal `/operations/calendars` settings
  page, `/operations/resources` (resource types, availability and reservations)
  and `/operations/reports` (summary, saved views and export). There is no
  calendar grid, calendar destination, event editor or feed screen.
- Existing UI tests for these surfaces include
  `OperationsPages.test.tsx`, `OperationsPages.pilot.test.tsx`,
  `OperationsPhase7Ui.test.tsx`, `OperationsReportsPage.test.tsx`,
  `OperationsResourcesPage` helpers and `ui/e2e/operations.spec.ts`. Shared
  accessibility evidence is recorded in
  `docs/reports/accessibility-verification.md`; the UI uses semantic headings,
  labelled forms, keyboard-operable controls, visible focus and reduced-motion
  CSS (`ui/src/styles.css`). A new calendar grid must not be drag-only or
  mouse-only.
- The UI is a responsive web app. `ui/native/capacitor-native` is a first-party
  Capacitor plugin wrapper for host pairing/pinning; native Android and iOS
  projects are generated locally and are not built in CI. Device verification
  remains open in `docs/research/mobile-shell-device-verification.md`. No
  EventKit, CalendarContract or native calendar permission code exists.

### 2.6 Permissions, audit, storage, backup and integration controls

| Shared control | Current implementation | Reuse requirement for a platform calendar |
| --- | --- | --- |
| Organization and RBAC | `dotnet/src/StoryForge.App/Security/RbacCatalog.cs`, `RbacAuthorization.cs`, `RbacService.cs`, `RbacAccess.cs`; `docs/design/organization-rbac.md` | Every route has a default-deny route-map entry. Organization roles apply across the organization; project roles are additional for one project. Cross-organization ids return 404. Do not add a second identity, role or permission framework. New calendar permission names, if approved, extend this catalog and route map. |
| API conventions | `OperationsEndpointSupport.cs` and other host endpoints; `docs/design/business-operations-layer.md` §6.1 | JSON camelCase, UTC ISO 8601, Problem Details, `Idempotency-Key` for create/commands, `ETag`/`If-Match` for versioned updates, explicit `asOf` for derived views, bounded filters and limits. No client-supplied organization authority; active organization comes from the authenticated principal. |
| Security audit | `docs/design/security-audit.md`; `dotnet/src/StoryForge.App/Audit/`; `dotnet/src/StoryForge.Operations/Audit/OperationsAuditEvents.cs`, `OperationsAuditContract.cs`, `OperationsAuditRecorder.cs` | Append-only hash-chained `audit.db`, closed category/event registry, preflight and fail-closed mandatory events, safe metadata allowlist that rejects unknown keys and free text. Reporting added an additive `reporting` category; a calendar category can follow the same pattern. Existing Operations `calendar.changed` is the business-calendar audit event and must not be redefined. |
| Operations audit events | `OperationsAuditEvents.cs` | Existing events include `calendar.changed`, `organization.time_zone.changed`, `commitment.risk_policy.changed`, `resource.changed`, `reservation.created/changed/cancelled`, integration events, rules/triggers and `operations.data.exported`. New platform event names must be distinct from these. |
| Operations storage | `OperationsStore.cs`, `OperationsStore.Schema.cs`, `docs/design/business-operations-layer.md` §5 | `operations.db` currently has migrations 1-14, including `calendars` (business availability) in migration 11 and saved views in migration 14. One store writer, immediate SQLite transactions, organization-scoped rows, opaque prefixed ids. No cross-database foreign keys. |
| Integration patterns | `OperationsIntegrationModels.cs`, `OperationsStore.Integrations*.cs`, `OperationsIntegrationService.cs`, `OperationsOutboxDispatcher.cs`, `WebhookDestinationPolicy.cs`; Phase 6 gate decisions | Organization-owned connections with `vault://` secret references, explicit grants, closed adapter catalogue, outbox with deterministic idempotency, leases, retries, unknown-outcome exception work items, mandatory audit. Adapter kinds and grants are Operations-specific; a calendar sync connection needs its own provider model, not a silent widening of this closed catalogue. |
| Vault and credentials | `docs/design/provider-credentials.md`; host secret resolver boundary used by `OperationsIntegrationService` | Secrets resolve through the managed encrypted vault/secret boundary at runtime and never go into SQLite, API responses, logs, audit, diagnostics or exports. A future Google OAuth refresh token must use a `vault://` reference and the existing vault boundary, not a new plaintext store. |
| Full-instance backup and reset | `FullInstanceBackupService.cs` (snapshot databases `runs.db`, `app.db`, `operations.db`, `reporting.db`, `audit.db`, `inference.db`, `rate-limits.db`); `docs/reports/full-instance-backup.md`; `RbacEndpoints.Lifecycle.cs` calls `operations.PurgeOrganization` on organization removal | A new store must be added to full-instance backup/restore, retention/reset and organization purge. Partial host backup explicitly scrubs connection tables and excludes the vault; vault files are included only inside the encrypted full-instance archive. Do not claim a calendar backup is complete until restore tests include it. |

### 2.7 External calendar interoperability and mobile shell

- No `.ics` export, feed, webcal, CalDAV, EventKit, Google Calendar or Apple
  Calendar integration exists in the repository. Existing "integrations" are
  declarative inference/media provider definitions under `integrations/` and
  Operations webhook/signed-webhook connections; neither is a calendar client.
- Existing outbound notification delivery is Operations rule-event delivery to
  webhook adapters. It is not email invitation delivery, push notification
  delivery or calendar synchronization.
- Apple Calendar subscriptions on iOS/iPadOS and macOS accept a calendar web
  address and let the user choose an account/location and auto-refresh interval
  (Apple Support 102301 and Calendar User Guide). Apple EventKit accesses events
  only inside an app running on an Apple device, with user permission; iOS 17+
  offers add-only UI, write-only event access and full event access, and cannot
  request read-only event access (Apple Developer EventKit documentation).
- Google Calendar exposes OAuth 2.0 scopes for calendar data and separate
  Calendar API operations for incremental sync, push notification channels and
  event import/insert. Google Calendar's user-facing "From URL" subscription is
  added on a computer and requires a public calendar address (Google Calendar
  Help 37100); a local-only host is not reachable by Google's servers without a
  reachable HTTPS route.
- There is no generic hosted Apple Calendar REST API. Server-side access to an
  iCloud calendar account is through CalDAV (RFC 4791) with an Apple account
  authorization or app-specific password flow; Apple Support documents both
  third-party app authorization and app-specific passwords. This is a provider
  path, not EventKit, and it needs its own feasibility and security review.

### 2.8 Reuse and genuine gaps

| Capability | Reuse | Genuine gap |
| --- | --- | --- |
| Organization identity, membership, roles | Existing `app.db` RBAC and active-organization handling | Calendar permission identifiers and route-map entries for general events, feeds and sync connections |
| Time zones and DST | Existing `OperationsTimeZones` validation and `OperationsCalendarResolver` policy; share/extract pure time resolution without changing Operations behavior | General event recurrence expansion, all-day local dates, single-occurrence exceptions, per-user calendar time-zone display choice |
| Availability, resources, reservations | Existing Operations calculations; read-only projection of reservations into calendar entries | General calendar as an availability source; native events do not block resources or change reservation conflicts |
| Commitments, work items, decisions | Existing indexed due queries and owning permissions; read-only projection | No project milestones, workflow approval deadlines or scheduled deliverables |
| Automation triggers | Existing trigger rows with `nextDueAt`; project only when a user has `operations.rules.read` | No unified schedule presentation; no calendar subscription of triggers |
| Security audit and idempotency | Existing audit service/category extension pattern; host Problem Details, ETag/If-Match, idempotency patterns | Calendar audit events and safe metadata; feed capability tokens; OAuth connection state/audit |
| Backup/restore/purge | Existing full-instance backup service and organization purge path | Add `calendar.db` and prove restore, purge and revision compatibility |
| External interoperability | Existing vault, secret-reference and outbound outbox patterns | iCalendar writer/parser subset, capability feed service, provider OAuth connection, external mappings/conflicts/tombstones |

## 3. Architecture decision record (proposed)

Each decision below is a proposal for review. "Decision" means the proposed
choice for follow-up design and implementation; no item is implemented by #1102.

### 3.1 ADR-1: separate platform calendar module and store

**Context.** Operations owns business availability and operational records.
It has no general events, and its Phase 4/5 decisions explicitly exclude
external calendar synchronization. General events need different access rules
(personal owner privacy, shared event editing), lifecycle (recurrence
occurrences, feeds, sync mappings and conflicts) and retention. Putting them in
`operations.db` or overloading `calendars` would make availability and events
share one meaning, schema and permission story.

**Proposed decision.** Add a `StoryForge.Calendar` host module with its own
`calendar.db` store. It depends only on `StoryForge.Core`. `StoryForge.App`
composes it and implements provider adapters over existing stores/services.
`StoryForge.Calendar` must not reference `StoryForge.Operations`,
`StoryForge.Conductor` or `StoryForge.Reporting`, and must never open their
SQLite files directly. Operations, Conductor and Reporting do not reference the
calendar module.

```text
StoryForge.App -> StoryForge.Calendar -> StoryForge.Core
StoryForge.App -> StoryForge.Operations -> StoryForge.Core
StoryForge.App -> StoryForge.Conductor -> StoryForge.Core
StoryForge.App -> StoryForge.Reporting -> StoryForge.Core
StoryForge.Calendar -/-> Operations, Conductor, Reporting, App
```

Use one `CalendarStore` writer per host, matching the Operations store pattern:
opaque prefixed ids (`cal_`, `cevt_`, `feed_`, `cconn_`), organization-scoped
rows, immediate SQLite transactions, additive migrations, and no cross-database
foreign keys. The host resolves cross-store ids by calling the owning service
or a narrow read port.

**Consequences.** A new database must be added to full-instance backup,
restore, retention/reset, organization purge and diagnostics coverage. There is
no data migration from `operations.db`: existing Operations availability
calendars, resources, reservations and triggers stay where they are. Existing
Operations behavior and tests remain the compatibility baseline.

### 3.2 ADR-2: ownership and source-of-truth rules

**Proposed decision.** Ownership is explicit and disjoint:

| Data | Sole writer | Calendar behavior |
| --- | --- | --- |
| Users, organizations, roles, project membership, user timezone display preference | Existing security store in `app.db` | Read identity/permission facts through `RbacService`; never write them; use their active organization. |
| Projects, runs, workflow approvals, artifacts, batches | Existing Conductor/runs store | Read-only projection only when a dated field exists; currently no project milestones or approval deadlines, so no entries are invented. |
| Commitments, work items, standalone decisions, Operations business calendars, resources, reservations, automation triggers, rules, business events | `OperationsStore` in `operations.db` | Read-only operational overlays through host provider ports; never copy, mutate or delete these rows from the calendar module. |
| Reporting definitions, generations, organization/project documents | `ReportingStore`/artifact owner | No dated generation or delivery schedule exists; no calendar overlay is claimed now. Future dated fields would need their own provider. |
| General calendars, native events, recurrence exceptions, participants, reminders, feed publication metadata, sync bindings/mappings/conflicts/outbox | `CalendarStore` in `calendar.db` | Calendar owns these rows and their lifecycle. |
| Provider OAuth tokens and client secrets | Existing managed vault through the host secret boundary | `calendar.db` stores only a `vault://` reference and safe metadata. Never store tokens, authorization codes or secrets in calendar rows, API responses, logs, audit or exports. |
| Security audit | Existing audit service in `audit.db` | Calendar submits approved events through the audit boundary; it never writes audit tables. |

Rules that preserve the boundary:

1. **Operational entries are read-only in the calendar.** The unified query
   returns source metadata, status, time, deep link and server-computed allowed
   action names. The calendar API has no endpoint that mutates a commitment,
   work item, decision, reservation or trigger.
2. **Calendar edits go through the owning service.** For an operational entry,
   an allowed action in the UI calls the owning module's existing route with its
   existing permission, idempotency and `If-Match` checks, then refreshes the
   calendar query. Native events are edited through the calendar API.
3. **A calendar view is not a second system of record.** Native events never
   change commitment deadlines, work-item status, reservation capacity,
   resource availability, business hours or rule triggers. Operational records
   never copy their full payload into `calendar.db`.
4. **No second availability engine.** Existing Operations calendars/resources
   remain authoritative for service windows, business-day/hour deadlines,
   availability and reservation conflicts. A native event does not block a
   resource or become a reservation in the first release. Adding native-event
   busy-time as an availability input is a separate product decision.
5. **No implicit automation.** Native event creation/update does not fire
   Operations business events, rules or workflow runs in the first release.
   That avoids a new automation trigger surface and unexpected side effects.
6. **Permissions are checked at the source.** A calendar route cannot bypass
   source permissions: the host provider re-checks the caller's permission for
   each overlay and resolves project access before returning entries.
7. **Deep links are internal and server-built.** They use allowlisted route
   templates and opaque ids. No user-supplied URL, `javascript:` URL, open
   redirect or external resource fetch is accepted as an event location or deep
   link.

### 3.3 ADR-3: proposed calendar domain model

Tables below are a design-level schema family, not an implementation
commitment. Existing Operations tables are untouched.

| Table family | Purpose and key fields | Limits and constraints |
| --- | --- | --- |
| `platform_calendars` | Native calendar: `calendarId`, `organizationId`, `scope` (`personal`, `organization`, `project`), `ownerUserId` (personal), `projectId` (project), name, description, IANA `timeZone`, status (`active`, `archived`), version, timestamps. | Name/description bounded and control-character free; one organization id always; project calendar requires project in the same organization; personal calendar requires an active user in the organization. |
| `platform_events` | Native event master: `eventId`, `calendarId`, `organizationId`, organizer/creator user id, title, nullable plain-text description/location, nullable validated HTTPS `meetingUrl`, `visibility` (`default`, `private`), `status` (`tentative`, `confirmed`, `cancelled`), timed UTC `startAt`/`endAt` or all-day local `startDate`/`endDateExclusive`, IANA `timeZone`, canonical recurrence rule fields, `sequence`, `version`, timestamps, `cancelledAt`. | Timed end after start; all-day end date after start date; bounded strings; no HTML; recurrence subset as defined in §5.3; cancel is soft status with tombstone retention. |
| `platform_event_occurrences` | Per-occurrence override/exception: `occurrenceId`, `eventId`, original occurrence key, action (`modified`, `cancelled`), replacement UTC/date values, replacement fields, version, timestamps. | Keyed by event plus original occurrence start in the event's zone; only single-occurrence modify/cancel in first release; no split "this and following". |
| `platform_event_participants` | Internal participants on shared-calendar events only in the first release: event id, organization user id, role (`organizer`, `attendee`), response status (`pending`, `accepted`, `tentative`, `declined`). | Same-organization active users; personal events reject participants; no external email or guest token in first release; participant access never grants RBAC authority. |
| `platform_event_reminders` | Relative reminder offsets before start (for example 0, 10, 60, 1440 minutes), display method. | Bounded count and range; emitted in `.ics` as `VALARM`; no server-side reminder delivery in first release. |
| `platform_feeds` | Publication feed: `feedId`, organization id, publisher user id, calendar/scope selection, field-selection JSON, token selector and hash, token version, status (`active`, `revoked`), created/rotated/revoked times, version. | Never store plaintext capability token; hash plus selector only; feed publisher must still be active and permitted at fetch time. |
| `platform_connections` | Google OAuth connection: `connectionId`, organization id, owner user id, provider (`google`), status (`connected`, `needs_reauth`, `disabled`, `revoked`), `vault://` secret reference, granted scope names, safe account label if approved, version, timestamps. | No token or authorization code in any column; one provider adapter in the first provider slice; user-owned and organization-managed ownership recorded explicitly. |
| `platform_sync_bindings` | Explicit grant binding a connection to one native StoryForge calendar and one app-created external calendar: direction (`outbound`, `two_way`), status, sync token, channel metadata, last success/error code, timestamps. | Only calendars the connecting principal can edit; unique per connection and calendar; external calendar must be the StoryForge-created secondary calendar. |
| `platform_sync_mappings` | Link between native event and external event: StoryForge event id, external calendar id/event id, iCal UID, external etag/updated time, last synced local version/hash, tombstone timestamps. | Unique mapping per binding/event; prevents duplicates and loops; retains tombstones for bounded deletion propagation. |
| `platform_sync_conflicts` | Open/resolved conflict: event, fields, local version/hash, external etag/hash, state (`open`, `resolved_local`, `resolved_external`), created/resolved metadata. | Bounded field snapshot; untrusted external text is validated and sanitized; resolved conflicts retained for audit/troubleshooting window. |
| `platform_sync_outbox` | Pending/attempted external change: event version, operation (`upsert`, `delete`), deterministic idempotency key, status (`pending`, `dispatching`, `succeeded`, `failed`, `unknown`), attempts, lease, next attempt, safe last error, external event id. | Same failure discipline as Operations integration outbox: no blind retry after unknown outcome; reconcile first. |

Indexes are required by query shape: events by `(organization_id, calendar_id, start_at, end_at)`, all-day by
`(organization_id, calendar_id, start_date, end_date_exclusive)`, occurrences by event, feeds by selector,
mappings/bindings by connection/calendar and unique keys, and due outbox rows by status/next attempt.

### 3.4 ADR-4: time, recurrence, DST and all-day semantics

- **Storage:** timed instants are stored in UTC; all-day events are stored as
  local dates (`startDate`, `endDateExclusive`) plus the event/calendar IANA
  time zone. Do not represent an all-day event as a UTC midnight instant, which
  can shift a day across zones and DST. `DTEND`/end date is exclusive, matching
  iCalendar DATE semantics.
- **Time zone source:** every native calendar and event has an explicit IANA
  zone. The user's existing display timezone preference is used only for
  presentation and date grouping; fallback order is user preference, then the
  organization default, then UTC. A calendar query response states its display
  zone. The host operating-system zone is never used.
- **DST:** reuse the tested Operations policy: a nonexistent spring-forward
  local time resolves to the first valid instant at or after the requested wall
  time; a repeated fall-back local time resolves to the first occurrence; a
  continuous window crossing a transition keeps its resolved wall-clock end.
  Extract or share the pure time-zone resolution helper with
  `OperationsCalendarResolver` and keep the existing Operations DST tests as
  regression tests; do not create a second divergent DST policy.
- **Recurrence:** first release supports single events and `DAILY`/`WEEKLY`
  rules with interval 1-52, optional `BYDAY` for weekly, and bounded `COUNT`
  or `UNTIL`; series start and rule are interpreted in the event's IANA zone.
  Monthly/yearly/hourly/minutely rules and complex `BYSETPOS`/`BYMONTHDAY` forms
  are deferred. Expansion is bounded by the query window and caps in §4.5.
  Each occurrence has a deterministic key (original occurrence start in the
  event zone); an explicit override can move or cancel only that occurrence.
  Splitting a series into "this and following" is deferred.
- **Operational timestamps:** commitments use `serviceWindowStart`/
  `serviceWindowEnd` or `effectiveDueAt`/`dueAt`; work items and standalone
  decisions use `dueAt`; reservations use `startAt`/`endAt`; triggers use
  `nextDueAt`. They already carry UTC plus owning zone/calendar. The calendar
  converts them only for display; it does not recalculate business hours or
  effective deadlines. For a commitment with a governing calendar, the owning
  store's effective deadline is the projection input.
- **Audit/replay:** updates increment event `sequence` and version; `SEQUENCE`
  in iCalendar export is monotonic per event. Deterministic rendering uses the
  event's stored timestamps and version, not a random feed generation time.

### 3.5 ADR-5: proposed permissions, scopes and visibility

All calendar routes are proposed as human-only in the first release; no agent,
service-token or MCP permission expansion is proposed. The permission catalog
and default-deny route map in `RbacCatalog.cs` and `RbacAuthorization.cs` remain
the only authority mechanism. API responses never grant authority; the server
checks permission and object scope on every request.

| Proposed permission | Meaning | Built-in roles | Constraints |
| --- | --- | --- | --- |
| `calendar.read` | Read native calendars/events the caller may access and query permitted operational overlays. | Owner, Administrator, Manager, Contributor, Viewer | Human-only route; organization active; personal calendars are owner-only regardless of organization role; project calendars also require project access. |
| `calendar.write` | Create/edit/cancel personal events and events in shared calendars the caller can access; manage the caller's own personal calendar metadata/delete and event reminders; publish/rotate/revoke feeds for the caller's personal calendar. | Owner, Administrator, Manager, Contributor | Human-only; Viewer cannot write; shared calendar writes also require calendar scope/project access; cannot bypass operational permissions. |
| `calendar.manage` | Create/archive organization and project calendars; manage shared calendar metadata; publish/change/rotate/revoke feeds for shared calendars. | Owner, Administrator, Manager | Human-only; organization scope; project calendar management still requires project access; not granted to Contributor or Viewer. |
| `calendar.connections.manage` | Create, inspect, disable or revoke organization-managed external calendar connections and bindings. | Owner, Administrator | Human-only; least-privilege provider scopes; no agent/service identity group receives it. A user connecting their own Google account for a personal calendar uses `calendar.write` and owns that connection; an admin may disable it for organization security. |

**Proposed access rules:**

- **Personal calendar:** readable and writable only by its owner, who manages
  its metadata/delete and publishes its feed with `calendar.write`. No other
  user (including organization Owner or Administrator) gets a backdoor, and
  personal events do not accept participants in the first release. Personal
  calendars are visible in the owner's calendar query under the active
  organization.
- **Organization calendar:** readable by active organization members with
  `calendar.read`; writable by members with `calendar.write`; metadata,
  archival and feed publication require `calendar.manage`. Private events on a
  shared calendar show only a `Busy` block to other readers in the app, without
  title, description, location, attendees or link. Feeds omit all stored-private
  events completely (no Busy placeholder).
- **Project calendar:** readable with `calendar.read` plus project access;
  writable with `calendar.write` plus project access; managed with
  `calendar.manage` plus project access. Archived projects make their calendar
  read-only; retention follows project lifecycle rules.
- **Operational overlays:** the query additionally requires the owning
  permission: `operations.read` for commitments, work items, decisions and
  reservations; `operations.rules.read` for automation triggers. Source
  permissions are checked server-side even if a filter names another project or
  resource. Cross-organization ids return 404.
- **Feed fetch:** the public feed endpoint has no session; it resolves the feed
  by token selector and checks that the publisher is still an active user with
  the permission required for that calendar scope. Intentionally archiving a
  calendar (personal owner using `calendar.write`; shared manager using
  `calendar.manage`) makes it read-only for future edits and stops serving its
  feeds (the archive action revokes them with audit; archived calendars can be
  unarchived by the owner/manager, but feeds must be recreated with a new
  token).
  Deleting a calendar revokes its feeds immediately. If the publisher is
  disabled, removed, or loses permission, the feed returns 404 and is
  revoked/disabled with audit. Expanding a feed's published selection rotates
  its token; see §7.2.
- **Credential scopes:** existing runtime `read`/`run`/`approve`/agent scopes
  do not grant calendar permissions. No new broad token scope is proposed.

### 3.6 ADR-6: audit and sensitive data

Use the existing `storyforge.audit/v1` hash-chained service and add an additive
closed `calendar` category, following the Reporting precedent in
`docs/design/security-audit.md`. Existing Operations audit event names,
including `calendar.changed`, remain unchanged and keep their availability
meaning.

Proposed mandatory events (fail closed when audit is unavailable, matching
host preflight/rollback practice):

| Proposed event | When | Required safe metadata (allowlist) |
| --- | --- | --- |
| `calendar.event.created` | Native event created. | `eventId`, `calendarId`, `scope`, `version`; optional `hasRecurrence`, `visibility`, `hasParticipants`, `hasReminders`. |
| `calendar.event.updated` | Native event or single occurrence changed. | `eventId`, `calendarId`, `changeType`, `changedFields`, `version`; optional `occurrenceId`. |
| `calendar.event.cancelled` | Native event or occurrence cancelled. | `eventId`, `calendarId`, `version`; optional `occurrenceId`, `reasonCode`. |
| `calendar.feed.created` | Read-only feed created. | `feedId`, `calendarId`, `scope`, `publisherUserId`, `fieldSelectionCount`; never the URL or token. |
| `calendar.feed.changed` | Feed selection/metadata changed. | `feedId`, `changedFields`, `version`; optional `rotated` boolean. |
| `calendar.feed.rotated` | Feed token rotated. | `feedId`, `calendarId`, `tokenVersion`; never old/new tokens. |
| `calendar.feed.revoked` | Feed revoked or disabled after permission loss/deletion. | `feedId`; optional `reasonCode`. |
| `calendar.connection.connected` | Google OAuth connection completed and vault reference stored. | `connectionId`, `provider`, `ownerType`, `scopeCount`; no email, token, code or vault value. |
| `calendar.connection.changed` | Connection disabled, re-auth needed, binding changed or grant narrowed. | `connectionId`, `changedFields`, `status`, `version`; optional `bindingId`, `calendarId`. |
| `calendar.connection.disconnected` | User/admin disconnects; includes local token revoke/removal result. | `connectionId`, `provider`, `remoteRevokeAttempted`; optional `reasonCode`. |
| `calendar.sync.conflict_detected` | Local and external edits conflict. | `conflictId`, `connectionId`, `bindingId`, `eventId`, `fieldCount`, `localVersion`; no values. |
| `calendar.sync.conflict_resolved` | Conflict resolved by a human. | `conflictId`, `eventId`, `resolution` (`local` or `external`), `fieldsResolved`; no values. |
| `calendar.sync.disabled` | Sync paused/disabled on permission loss, revoked scope or missing calendar. | `connectionId`, `bindingId`, `reasonCode`; optional `eventId`. |

Routine successful event sync and feed fetches are not individual audit events;
record bounded counters/status instead. Safe metadata must reject titles,
descriptions, location, meeting URL, attendee identities/emails, prompts,
external account labels, feed URLs/tokens, OAuth values, ICS bodies, file paths,
secrets and free text. API errors, logs, diagnostics and audit records use safe
reason codes and ids only. Reading personal events is not logged as a security
audit event; feed publication/sync actions are the security-relevant events.

### 3.7 ADR-7: integration boundaries and reuse

- Reuse `RbacService`, `AuditTrail`, the host Problem Details/idempotency helper
  patterns, active-organization resolution, vault secret resolution and outbox
  lease/retry/unknown-outcome discipline. Do not create a second vault,
  permission system, audit store or organization model.
- Reuse the existing Operations read methods and indexes for overlays rather
  than copying rows. The App layer owns provider adapters because it composes
  modules and can pass permission-checked results into the calendar query.
- Reuse the existing vault reference format (`vault://...`) and runtime-only
  secret resolution. Google OAuth is a new provider connection concern; the
  existing Operations integration catalogue remains closed to
  `webhook`/`signed_webhook` and `notification.deliver`/`webhook.post`. Do not
  widen it silently; calendar sync needs its own connection/binding tables and
  provider adapter.
- Do not reuse the Operations `calendar.changed` audit name, the
  `operations.db.calendars` table or the Operations `calendars` API for general
  events. New route namespace is `/api/calendar`; new UI route is `/calendar`.
- No MCP tools are exposed by the first release. A later read/write tool must
  pass a separate scope and security review, especially because personal event
  content is sensitive.

### 3.8 ADR-8: backup, retention, reset and deletion

- Add `calendar.db` to the full-instance `SnapshotDatabases` list in
  `FullInstanceBackupService` and its restore validation, and to the host
  reset/upgrade paths. Full-instance backup includes the encrypted vault, so a
  restored same-machine instance can reconnect; partial host backup and
  portability rules remain as documented for credentials (no plaintext tokens).
- Organization removal calls the Calendar store purge alongside
  `operations.PurgeOrganization`, deleting organization rows, feeds, bindings,
  outbox rows, mappings and conflicts, and revoking/removing vault secret
  references for that organization. Audit history remains in `audit.db` as
  required by the existing audit lifecycle.
- **Tombstone retention (proposed):** a cancelled native event remains as a
  tombstone for 30 days so subscription feeds and provider sync can emit
  cancellation/deletion updates; queries hide it unless `includeCancelled=true`
  is explicitly requested by an authorized caller. After 30 days it is purged
  under the normal retention job. Resolved sync conflicts are retained for 30
  days; revoked feed hash rows for 30 days then purge; connection failure logs
  and outbox history are bounded. Cancelling an event removes it from a feed's
  active content immediately: the next fetch sees a cancelled tombstone (with
  original UID and increased sequence) until retention, then nothing. Deleting
  or archiving a calendar revokes its feeds immediately as described in §3.5.
  Revocation, cancellation and deletion cannot erase copies already downloaded
  or cached by external clients or providers; state this in the UI.
- **Archive versus delete:** archiving a personal calendar needs owner
  `calendar.write`; archiving an organization/project calendar needs
  `calendar.manage`. Archiving stops edits and revokes feeds as described in
  §3.5. Deleting a calendar is permanent after confirmation and revokes feeds
  and bindings. A cancelled event remains recoverable only as soft-cancelled data
  within the 30-day tombstone window; a deleted calendar or hard-purged event
  cannot be restored by an admin. No undelete is claimed for external copies.

### 3.9 Alternatives considered and rejected

| Alternative | Why rejected for this design |
| --- | --- |
| Store general events in `operations.db` and reuse Operations calendars | Overloads an availability definition with appointment/meeting meaning, couples two different lifecycles and permissions, and risks breaking commitments/resource availability semantics. |
| Treat the Operations calendar as the unified calendar and add a grid UI | Still has no general events, attendees, recurrence exceptions, feeds or sync; UI-only work would hide missing ownership and storage rules. |
| Copy operational records into a calendar projection table | Creates stale data and a second system of record; can bypass owning-module permissions and update rules. Permission-checked live read providers are safer and simpler at this scale. |
| Build a CalDAV server or Google/Apple sync first | Large protocol, consent, conflict and security surface; delays a useful local-first release. Local-first export/feeds come first. |
| Store generated `.ics` files for feeds | Risks stale/private files on disk and complicates revocation; generate bounded feeds on request from current data and hashed capability tokens. |
| Use one broad Google `calendar` scope | Grants access to all calendars and sharing/deletion; a dedicated secondary calendar and `calendar.app.created` are narrower and testable. |
| Rely on EventKit for server sync | EventKit is on-device only and cannot run on the StoryForge host; an Apple path must be subscription, on-device native app, or separately assessed CalDAV. |

## 4. Unified calendar query and API contract (proposed)

All routes below are proposed, follow host conventions, and require an active
organization plus the permissions in §3.5. They are human-only in the first
release. They return Problem Details on failure, use camelCase JSON and UTC ISO
8601 timestamps, and reject unknown fields. Cross-organization ids return 404.

### 4.1 Unified query

`GET /api/calendar/entries` returns native and operational entries for a
bounded range. It is a read-only query; it has no mutation side effects.

| Parameter | Rule |
| --- | --- |
| `from`, `to` | Required UTC instants, `from` inclusive and `to` exclusive. `to > from`; maximum span 93 days. The UI derives day/week/month UTC boundaries from the display zone. Agenda can page beyond 93 days with a later cursor, not in one request. |
| `timeZone` | Optional IANA display zone. Default: caller's user timezone preference, then organization default, then UTC. Invalid zone is 400; host zone is never used. |
| `sources` | Optional comma list from `native_event`, `commitment`, `work_item`, `decision`, `reservation`, `automation_trigger`. Default: every source the caller is permitted to see. Unknown value is 400; missing permission yields no entries for that source, not a permission-bypass error. |
| `calendarIds` | Optional native calendar ids. Returned entries are still permission-filtered; unknown, cross-organization or inaccessible ids return 404 to avoid enumeration. |
| `projectId`, `operationId`, `resourceId` | Optional narrowing filters within the caller's organization and permissions; cross-organization or inaccessible id returns 404. `projectId` narrows project calendars and operational entries linked to that project where the owning provider supports the relation; it never grants project access. |
| `includeCancelled` | Optional boolean, default false. If true, authorized native cancelled tombstones may appear; operational terminal/fulfilled/cancelled records remain excluded from overlays. |
| `asOf` | Optional UTC instant for operational derived state, default current UTC. It does not time-travel historical rows; it controls risk/overdue/state evaluation for the current records, matching existing views. |
| `limit`, `cursor` | `limit` default 200, maximum 500 entries per response; `cursor` is an opaque server cursor for the next page. No client-composed SQL sort. Response includes `nextCursor` when more entries exist. |

Response shape (fields proposed): `asOf`, `generatedAt`, `displayTimeZone`, `range
{from,to}`, `entries[]`, `nextCursor`, `truncated` (boolean when a source cap is
hit), and `sourceStatus[]` with `{source, status: ok|forbidden|unavailable|truncated,
count, reasonCode}`. A failure in one source does not erase other sources; the
UI shows a partial-result warning. If no source is readable or all providers
fail, return the permitted empty result plus source status, not fake entries.

**Permission and visibility filtering:**

- Native personal entries appear only for their owner; personal events do not
  accept participants in the first release. Shared calendar entries follow
  §3.5. A private shared-calendar event appears to non-organizer, non-participant
  readers as a `Busy` entry with no title, location, link or attendees.
- Commitments, work items, standalone decisions and reservations require
  `operations.read`; triggers require `operations.rules.read`. Organization
  scope and any project/resource filter restrictions are checked server-side.
  The query never returns a work item or commitment belonging to another
  organization or a project the caller cannot read.
- Overlay entries omit free-text notes/descriptions/prompts, assignee personal
  fields, contact data, business-event payloads, attachment content and secret
  values. They use a safe title from the owning record's normal visible read
  shape and expose detail through the owning record/deep link.

### 4.2 Entry contract and actionable entries

Every entry uses the same envelope so the UI can render one view without
copying source logic:

| Field | Meaning |
| --- | --- |
| `entryId` | Opaque stable id for this entry occurrence; generated by the server. Clients never parse it. |
| `entryType` | `native_event`, `commitment`, `work_item`, `decision`, `reservation`, `automation_trigger`. |
| `source` | Object with `sourceType`, `sourceId`, optional `calendarId`, `reservationSetId`, `operationId`, `projectId`, `resourceId`; only ids the caller may see. |
| `title` | Safe display title; omitted/replaced with `Busy` for private shared events visible to others. |
| `startAt`, `endAt` | UTC instants for timed entries. Point deadlines have `endAt == startAt` and `pointInTime: true`; service windows/reservations have real spans. |
| `allDay`, `startDate`, `endDateExclusive` | Present for all-day native entries; dates are local in `timeZone`; end is exclusive. |
| `timeZone` | Originating IANA zone for display and all-day meaning. Display-zone conversion uses top-level `displayTimeZone`. |
| `status`, `category` | Safe source status and category label; no arbitrary free text. |
| `visibility` | Projected `details` or `busy`. Stored `default` maps to `details` for permitted readers; stored `private` maps to `details` for organizer/participants (or owner personal) and `busy` for other shared-calendar readers. Authenticated export may include an authorized viewer's private event; feeds never include stored-private entries. |
| `deepLink` | Server-built internal route using an allowlisted template; opens the authoritative record/event. No external URLs. |
| `editableInCalendar` | `true` only for native events the caller may edit; always `false` for operational entries. |
| `allowedActions` | Ordered action names from the closed first-release vocabulary: `open`, `edit_in_calendar` (native only), `edit_in_owner`, `fulfill_commitment`, `cancel_commitment`, `complete_work_item`, `cancel_work_item`, `assign_work_item`, `decide`, `confirm_reservation`, `move_reservation`, `cancel_reservation`, `fulfill_reservation`, `mark_no_show`, `retry_trigger`, `toggle_trigger`. Computed from owning permissions and state machine. The calendar API never executes owning-module writes. |
| `sourceVersion` | Optional owning version/ETag hint for opening the source; the owning endpoint remains authoritative and re-checks `If-Match`. |

Rules for actions:

1. The unified response lists only actions the caller could perform at query
   time. The UI must still handle a `403`, `404` or `409` from the owning API
   when permissions, state, hold expiry or version changed after the query.
2. The UI maps action names to existing owning API calls; it does not execute
   arbitrary routes or trust a client-supplied URL. After an action succeeds the
   UI refetches the bounded query. Operational writes keep the owning API's
   idempotency key and version check.
3. The calendar detail panel shows the source, status, time zone, allowed
   actions and a link to open the authoritative record. It does not copy a
   second editable form for operational data.
4. Native event entries use the calendar event API for create/edit/cancel;
   editing an occurrence applies only to that occurrence unless the caller
   explicitly chooses series edit, which remains a separate action.

### 4.3 Native event and calendar API

Proposed route surface (subject to OpenAPI/generated-client work in a follow-up):

| Route | Purpose | Permission and checks |
| --- | --- | --- |
| `GET /api/calendar/calendars` | List accessible native calendars. | `calendar.read`; returns personal/shared/project calendars the caller may access. |
| `POST /api/calendar/calendars` | Create personal or shared calendar. | Personal with `calendar.write`; organization/project with `calendar.manage`; `Idempotency-Key`; active organization. |
| `GET/PATCH/DELETE /api/calendar/calendars/{calendarId}` | Read, update metadata/archive/delete. | Read with calendar access under `calendar.read`; personal calendar metadata/archive/delete requires owner `calendar.write`; organization/project calendar metadata/archive requires `calendar.manage` plus project access where applicable; `If-Match` and `Idempotency-Key` on writes; delete revokes feeds/bindings first or rejects while active sync exists. |
| `GET /api/calendar/events/{eventId}` | Read one native event/series and its exceptions. | `calendar.read` plus calendar scope; shared-calendar participant/private projection rules apply. |
| `POST /api/calendar/events` | Create a native event or recurrence series. | `calendar.write` plus calendar scope; `Idempotency-Key`; validates fields and recurrence. |
| `PATCH /api/calendar/events/{eventId}` | Edit series fields; increments sequence/version. | `calendar.write` plus calendar scope; `If-Match`; `Idempotency-Key`; does not silently mutate operational records. |
| `POST /api/calendar/events/{eventId}/cancel` | Cancel series (soft tombstone). | `calendar.write` plus calendar scope; `If-Match`; audit; sync outbox if bound. |
| `PATCH /api/calendar/events/{eventId}/occurrences/{occurrenceKey}` | Modify one occurrence of a series. | `calendar.write`; `If-Match`; creates/replaces override; bounded; rejects unknown occurrence. |
| `DELETE /api/calendar/events/{eventId}/occurrences/{occurrenceKey}` | Cancel one occurrence. | `calendar.write`; `If-Match`; creates cancelled exception. |
| `GET /api/calendar/events/{eventId}/export.ics` | Download a selected native event/series as `.ics`. | `calendar.read` plus same scope as event; `Content-Disposition: attachment`; exported union respects visibility; no feed token required. |
| `GET/POST /api/calendar/feeds` | List/create read-only feed publication for a native calendar. | Own personal with `calendar.write`; shared with `calendar.manage`; explicit preview/field selection; audit; token shown once at creation. |
| `PATCH/DELETE /api/calendar/feeds/{feedId}`; `POST .../rotate` | Change publication selection; revoke; rotate token. | Same publication permission; `If-Match`; expanding selection rotates token; audit; never returns old token. |
| `GET /calendar/feeds/{token}.ics` | Public read-only feed fetch. | No session; capability token; HTTPS (except loopback development); bounded/cached/rate-limited; returns 404 for unknown/revoked/permission-lost; never logs token. |
| `POST /api/calendar/connections/google/start` | Begin user-authorized Google OAuth connection. | Human-only with `calendar.write` for own connection or `calendar.connections.manage` for organization connection; PKCE/state; explicit consent screen. |
| `GET /api/calendar/connections/google/callback` | Complete OAuth and store vault reference. | State/PKCE validation; loopback/configured HTTPS redirect; no token in URL/log; audit connected. |
| `GET /api/calendar/connections`; `DELETE /api/calendar/connections/{connectionId}` | List status; disconnect/revoke. | Owner with permission or organization manager; remote revoke best effort; vault reference removal; audit; no blind event deletion. |
| `POST /api/calendar/connections/{connectionId}/sync` | Request bounded manual reconciliation. | Same owner/manager permission; schedules worker; does not bypass enabled/active checks. |
| `GET /api/calendar/sync/status` | Connection/binding status, last success, pending count and safe error codes. | Same connection view permission; no external content or secrets. |

**Proposed validation limits (bounded, not configurable upward without review):**

- Calendar name 1-160 characters; description at most 1,000; title at most
  200; description at most 4,000 plain text; location at most 500; meeting URL
  only HTTPS at most 2,048 and rendered as text/link, never fetched or embedded.
  All strings reject control characters (except normalized newlines in plain
  text), NUL and invalid Unicode where the host rejects it.
- Timed duration at least 1 minute and at most 366 days; all-day range at most
  366 days; event start/end within a bounded storage horizon (proposed: 2 years
  past to 10 years future relative to write time, with existing data readable).
- Maximum 100 internal participants per event; maximum 5 reminders, offsets
  0-10,080 minutes before start; maximum 500 occurrences per series per query
  expansion; maximum 500 entries per response and 2,000 per feed generation.
- Reject recurrence rule strings outside the closed subset; store normalized
  fields, not arbitrary RRULE text. Reject HTML/script content. No attachments,
  external images, video-conference creation or arbitrary URLs in the first
  release.

### 4.4 Deep links and owning-record navigation

| Source | Proposed deep link (internal route) |
| --- | --- |
| Native event | `/calendar?event={eventId}` (or `/calendar?occurrence={occurrenceKey}`) |
| Commitment | `/operations/{operationId}?commitment={commitmentId}` |
| Work item | `/operations/work-items/{workItemId}` |
| Standalone decision | `/operations/decisions?decision={decisionId}` |
| Reservation | `/operations/resources?reservationSetId={reservationSetId}` |
| Automation trigger | `/operations/rules?trigger={triggerId}` |

The owning pages currently show these records without all query-parameter
anchors. Follow-up implementation must add safe anchor/scroll handling in the
existing pages; the calendar must not create fake routes or duplicate detail
forms. Deep-link paths are built on the server from allowlisted templates and
ids. External feed events include a `URL` only when the deployment has a safe
configured canonical base URL; otherwise the property is omitted or local.

### 4.5 Performance, pagination and operational limits

- Use indexed bounded queries from each owner; do not load all history and
  filter in memory. Migration 4 creates the due indexes for work items,
  decisions and commitments (`OperationsStore.Schema.cs`); verify reservation
  and trigger indexes in the implementation issue. Native events use the
  indexes in §3.3.
- Resolve providers in parallel with independent timeouts and per-provider
  caps; preserve deterministic ordering by start time, entry type and id. A
  provider failure returns partial source status, not a silent missing source.
- Proposed target on reference CI hardware: a 42-day grid query over 2,000
  native event occurrences and 1,000 operational items returns the first 500
  entries with p95 under 500 ms and no provider query above 300 ms. This is a
  proposed acceptance target for follow-up tests, not a measured current result.
- Feeds are generated per request or short-lived bounded cache, never scanned
  across an unbounded history. Recurrence expansion is capped; a cap sets
  `X-STORYFORGE-TRUNCATED: true` and the publication preview shows the truncation
  before the user subscribes. No unbounded background calendar sync loop is
  started by a read query; sync jobs are durable outbox/binding work.

## 5. Native events, recurrence, invitations and operational overlays

### 5.1 Personal, organization and project calendar scopes

The proposed native calendar has exactly three scopes in the first release:

- **Personal:** owned by one organization user. Private by default; only the
  owner can read/edit/cancel, manage, or publish it. An organization role does
  not grant access to another user's personal calendar. Personal events do not
  accept participants or external sharing in the first release.
- **Organization:** shared calendar owned by the organization. Active members
  with `calendar.read` can view it; members with `calendar.write` can add/edit
  events; `calendar.manage` manages metadata/publication/archival. It is for
  shared team/company events, not business availability windows.
- **Project:** shared calendar attached to one project in the same
  organization. Access requires `calendar.read` plus project access; writes use
  `calendar.write` plus project access; management uses `calendar.manage` plus
  project access. Archiving the project makes the calendar read-only.

No team, resource, customer or cross-organization calendar object is added in
this release. Teams are routing/assignment groups in Operations and do not gain
permissions from calendar membership. Resources are represented by Operations
reservations/availability overlays, not by creating a second resource event
calendar.

### 5.2 Event lifecycle, fields and visibility

- **Identity and lifecycle:** native event has organizer/creator, calendar,
  `tentative`/`confirmed`/`cancelled`, version, `sequence`, timestamps and
  optional recurrence. Delete/cancel is a soft cancellation for 30 days; it is
  hidden from default queries immediately and remains for tombstones. A series
  cancel cancels the series and its future occurrences; existing detached
  exceptions are cancelled or left per explicit rule (proposed: future cancelled,
  past retained as history within retention).
- **Visibility:** stored `default` events are visible to readers of that
  calendar; stored `private` events on shared calendars are visible in detail to
  organizer and invited internal participants, and show a `Busy` block to other
  readers. Private personal events are visible only to their owner. **Feeds
  always omit stored-private events in the first release, including in a
  personal feed**; authenticated query/export can show a private event only to
  a caller authorized to see its details. On a personal calendar, stored
  `default` means the owner has marked that event eligible for a feed the owner
  explicitly publishes; the event is still readable only by the owner in
  StoryForge.
- **Location/meeting:** location is free-form plain text; `meetingUrl` is an
  optional validated HTTPS URL. No auto-embedding, link preview, geocoding,
  dialing or meeting creation occurs. Plain text is escaped for iCalendar and
  rendered as text in the UI.
- **Reminders:** stored as relative offsets; they produce `VALARM` components
  in `.ics` export and, when selected, in read-only feeds. They do not currently
  trigger in-app notification delivery; see §5.5.
- **No attachments or rich content:** attachments, HTML descriptions, images,
  conferencing creation and arbitrary external resources are deferred. This
  limits injection and privacy risk.

### 5.3 Recurrence and exceptions (first-release subset)

Supported first-release rules:

- Single timed event, single all-day event; start/end stored as in §3.4.
- `DAILY` or `WEEKLY` frequency with `interval` 1-52. Weekly may specify one or
  more weekdays (`mon`..`sun`), interpreted in the event's IANA zone. Optional
  `COUNT` must be 1-500; optional `UNTIL` must be a UTC/local date within two
  years of the series start and must not be earlier than the first occurrence.
  If neither is given, the rule is open-ended but every read/feed expansion is
  still bounded to its query/feed window and instance cap.
- Per-occurrence exceptions: one occurrence can be moved (replacement start/end
  and allowed editable fields) or cancelled. `occurrenceKey` is the original
  occurrence start in the event's zone; a moved occurrence keeps that key.
- Unsupported first release: `SECONDLY`, `MINUTELY`, `HOURLY`, `MONTHLY`,
  `YEARLY`, `BYSETPOS`, `BYMONTHDAY`, `BYWEEKNO`, `RDATE`, arbitrary RRULE text,
  "this and following" series splits, and recurrence-aware external sync.
- Expansion enforces the DST policy in §3.4, deduplicates overridden instances,
  sorts and caps results, and never executes unbounded loops. The same pure
  expander feeds the query, `.ics` export, feed and future provider payloads so
  they cannot disagree about occurrences.

### 5.4 Participants and invitations

- The proposed model stores internal participants (same organization, active
  users, optional organizer/attendee role, response status). An internal
  participant gains visibility of that event only; participation never grants a
  role, calendar permission or access to operational records.
- **First release:** only shared calendar events may list internal participants
  as metadata; personal events reject participants. No email, SMS, push,
  external guest, calendar invitation file (`METHOD:REQUEST`) or RSVP workflow
  is sent. The detail panel shows the participant list only to users who can see
  event details; private/busy entries hide it.
- **Later phase:** in-app invitation/RSVP with explicit user consent and
  reminder delivery; external invitations and iTIP/iMIP or provider attendee
  invitations require a separate messaging, deliverability, abuse and consent
  review. Do not use Google `events.insert` attendee notifications or default
  `sendUpdates` as an invitation system.
- **External guest identities:** deferred. The first release never accepts or
  stores external email addresses for calendar events, avoiding a second
  personal-data surface and accidental disclosure.

### 5.5 Reminders and notifications

- Stored reminder offsets are descriptive and generate iCalendar `VALARM`
  entries for export/feeds (bounds in §4.3). Client support for alarms and
  subscription refresh timing varies; do not promise delivery from external
  calendar apps.
- Server-side reminder delivery is deferred. The existing Operations
  `notification.requested` event and webhook outbox are not reused directly
  because they belong to Operations integrations and do not implement in-app
  user reminders. A future reminder delivery design needs an explicit scheduler,
  quiet hours/preferences, delivery channels and audit; it is not part of this
  spike's local-first release.
- Operational overlays do not create notifications unless the owning module
  already does so (for example, commitments already have at-risk/breach business
  events). The calendar only displays current state.

### 5.6 Operational overlay mapping

Overlays are live, permission-checked reads in the query range. They are never
stored in `calendar.db`; terminal or fulfilled/cancelled records are omitted
from the calendar grid. Only entries with an actual time field are projected.

| Overlay | Time field used | Eligibility and visibility | Deep link / allowed actions | Notes |
| --- | --- | --- | --- | --- |
| Commitment | If `serviceWindowStart`/`End` exist, span those instants; otherwise point marker at `effectiveDueAt ?? dueAt`. | `operations.read`; organization scope. Exclude fulfilled/cancelled; include promised/in_progress/at_risk/breached. Governing-calendar effective due comes from the owning store, not recalculated here. | `/operations/{operationId}?commitment={id}`; `open`, `edit_in_owner` when caller has `operations.write`, `fulfill_commitment`/`cancel_commitment` when state and permission allow. | Show state, due/effective due and risk status; omit notes/responsible party personal data. |
| Work item | `dueAt` point marker. | `operations.read`; exclude done/cancelled. | `/operations/work-items/{id}`; `open`, `edit_in_owner`, `complete_work_item`/`cancel_work_item`/`assign_work_item` only when owning state and permissions permit. | Priority/status only; no description/assignee personal fields in entry. |
| Standalone decision | `dueAt` point marker. | `operations.read`; open decisions only. | `/operations/decisions?decision={id}`; `open`, `decide` only with `operations.decision.review` and open state. | Do not expose prompt/note free text in the overlay; owner detail remains authoritative. |
| Reservation | `startAt` to `endAt` span; optional blocked interval not shown as a second entry. | `operations.read`; include blocking held/confirmed and relevant recent history only if `includeCancelled`; exclude terminal expired/cancelled/fulfilled/no_show by default. | `/operations/resources?reservationSetId={setId}`; `open`, and `confirm_reservation`/`move_reservation`/`cancel_reservation`/`fulfill_reservation`/`mark_no_show` only for permitted `operations.reservations.write` and valid transitions. | One entry per reservation item; link set id; omit notes/personal data; resource name is already Operations-visible. |
| Automation trigger | `nextDueAt` point marker. | `operations.rules.read`; time triggers with status `scheduled` or `due` and non-null `nextDueAt`; not event-trigger rules or historical fires. | `/operations/rules?trigger={id}`; `open`, `toggle_trigger`/`retry_trigger` only with human-only `operations.rules.manage`. | Represents the next scheduled evaluation, not a business event or guaranteed workflow run. |
| Resource availability/exceptions | Not a first-release overlay. | Existing `/api/operations/resources/{id}/availability` and `/alternatives` remain the availability tools. | N/A. | Future optional resource-context overlay; do not turn availability windows into events. |
| Business events | Not projected. | Existing `/api/operations/events` is the historical event stream. | N/A. | No date semantics for deadlines; avoid copying event history into calendar. |
| Project milestones | Not available. | No milestone model/date exists in current code. | N/A. | Gap, not inferred from project `createdAt`/`updatedAt`. |
| Workflow approval deadline | Not available. | `ProjectApprovalDto` has age only; approval records have no due date. | N/A. | Gap; workflow approval UI/API remains authoritative. |
| Scheduled deliverables/reporting | Not available. | Reporting has no schedule/due fields; batches start immediately. | N/A. | Gap; do not imply scheduled report delivery exists. |

If the caller lacks one source permission, that source is omitted and reported
in `sourceStatus`; the calendar does not reveal its count or title. `sourceStatus`
itself must not leak existence of inaccessible records.

## 6. User experience proposal

### 6.1 Navigation and calendar views

- Add one first-class **Calendar** destination at `/calendar` in the primary
  navigation, placed after Operations (or after Reports, subject to a small
  usability check). It is one shared calendar experience, not one page per
  source module. Existing Operations pages stay in place; when an Operations
  record has a date, its detail view can offer an "Open in calendar" link.
- Provide **Day**, **Week**, **Month** and **Agenda/list** views. Desktop opens
  on Week and Agenda is always one click away; narrow/mobile screens open on
  Agenda to avoid a cramped grid. Month is a 42-day grid with overflow counts
  and an agenda list beneath it for accessibility and density.
- Controls: previous/next period, Today, date picker, view switch, an explicit
  display-zone label ("Times in America/New_York" with change link to user
  preferences), refresh/reload, and a clear partial-result/truncated notice.
  Date navigation updates URL query parameters so reload and browser Back work.
- A visible "New event" primary action opens the event form only when the
  caller has `calendar.write` and an accessible calendar; otherwise it is
  hidden and the API remains authoritative.
- Loading uses a labelled busy state; empty periods explain how to change
  filters or add an event; errors show a short plain-language message with a
  retry action and source name, never raw server/internals or data values.

### 6.2 Filters, overlays and visual distinction

- A left sidebar (desktop) or filter sheet (mobile) has separate groups:
  **My calendars**, **Shared calendars**, and **Operational overlays**.
  Each native calendar has a checkbox/color swatch; operational overlays have
  toggles for Commitments, Work items, Decisions, Reservations and Automation
  schedules. Toggles reflect only sources the caller can read, and reset per
  active organization. Filters include project, operation and resource where
  relevant; active filter chips can be cleared individually.
- Native events use distinct calendar color and a solid event style. Operational
  entries use source-specific icon/text badges, a dashed or tinted border and a
  small read-only marker; color alone never communicates source, status or
  editability. Private shared events render as `Busy` blocks without details.
- Selecting an entry opens a side panel (desktop) or bottom sheet (mobile) with
  source, title/status, start/end in display zone and original zone, deep link
  to the authoritative record, and only server-allowed action buttons. The
  panel states "Changes are made in Operations" for operational entries.
- Overlay actions display the source API error safely (for example, a changed
  version or expired reservation hold) and refresh the calendar; they never
  optimistically pretend an owning record changed.

### 6.3 Event editing, recurrence and actionable details

- Event form fields: calendar/scope, title, plain-text description, location,
  optional HTTPS meeting URL, all-day toggle, start/end in the event's IANA
  zone, visibility, reminders, recurrence controls, and internal participant
  selection only on shared calendars in the first release. The form uses a
  time-zone-aware date/time input with text fallback and shows the zone beside
  each time field.
- Creating/editing validates before submit, shows inline field errors, disables
  duplicate submits and keeps unsaved edits only in memory (warn on navigation).
  Edit series by default; editing a single occurrence opens a clear choice to
  "Edit this occurrence" or "Edit series" where the caller has permission.
  Cancel asks confirmation and explains external subscribers may retain a copy
  until their client refreshes.
- Read-only details for presets: a native event has Edit/Cancel actions when
  permitted; operational entries have Open in Operations plus the allowed
  owning actions. The detail panel must show actual source status (for example,
  `waiting_for_decision`, `at_risk`, `confirmed`, `held` with expiry) and source
  version/time where useful.
- Reminder, recurrence and participant controls show only proposed first-release
  values; no drag-to-create/resize is required. Drag may be an optional pointer
  enhancement later, never the only way to edit.

### 6.4 Feed and connection management

- **Publish read-only feed:** available from a calendar's menu and a dedicated
  "Calendar feeds" section (personal and shared). The dialog shows the exact
  published range (proposed rolling 30 days past through 366 days future),
  field selection (title required; description/location/reminders optional),
  a preview of entries with private/operational data visibly marked as excluded
  (meeting URL, attendee identities and operational notes are not selectable in
  the first release), and a warning that anyone with the URL can read the
  published calendar. Creating the
  feed shows the URL once with a copy button and a clear "store this now"
  message; it is never shown in logs or audit.
- Feed list shows calendar, status, created/rotated time, last safe fetch
  status/count (not token), and Rotate/Revoke buttons. Rotation explains that
  existing subscribers must re-add the new URL; revocation explains cached
  copies may remain. Expanding the published selection auto-rotates the token
  with a clear confirmation.
- **Google Calendar connection:** a separate "Connected calendars" section
  shows consent text before leaving StoryForge: what calendar is connected, that
  StoryForge creates a dedicated secondary Google calendar, that only selected
  native StoryForge calendar events sync, whether the direction is one-way or
  two-way, and that disconnecting stops sync but does not silently delete
  copies. After OAuth callback, show channel/binding status, last success,
  pending changes, safe error codes and Disconnect. Provide a "Sync now" button
  with a queued state; never show OAuth tokens or raw provider responses.
- Sync status shows `connected`, `syncing`, `needs_reauth`, `paused`, `error`,
  `disabled` with plain-language next steps (for example, re-authorize or
  reconnect after Google credential/scope loss). A conflict opens a bounded
  side-by-side local vs external field summary with "Keep StoryForge" and
  "Keep Google" choices; no silent overwrite.
- Destructive choices (revoke feed, disconnect, remove mirrored Google events)
  require confirmation text explaining the external effect. No external copy
  is deleted from Google merely by disconnecting unless the user chooses an
  explicit "remove mirrored calendar/events" action with confirmation.

### 6.5 Responsive and mobile behavior

- Follow existing CSS breakpoints (800 px nav collapse, 600 px compact cards,
  coarse-pointer targets, reduced motion). On narrow screens the grid becomes a
  scrollable day/agenda list; event details open as a bottom sheet; filter
  controls become a dismissible sheet; primary actions remain reachable at
  320 px without horizontal page scroll. Touch targets meet the existing
  coarse-pointer sizing; no hover-only controls or drag-only interactions.
- The web app remains the first delivery surface, including inside the existing
  Capacitor shell. No native iOS/Android calendar permission or EventKit/
  CalendarContract plugin is added by the local-first release. Native device
  calendar integration is a separate issue after an app-distribution decision;
  external `.ics` subscription is the device-neutral path until then.
- Do not claim native mobile calendar access works until physical device
  verification; the existing mobile-shell device verification remains an open
  external backlog item.

### 6.6 Accessibility acceptance requirements

- **Keyboard:** every control, view switch, calendar entry, day cell with
  events, filter and detail action is reachable in logical tab order; no
  keyboard trap. Day/week/month grids use semantic buttons/grid roles with
  accessible names including date, event count and source; arrow keys move
  within the grid only when the grid has focus, with a documented "Go to agenda"
  escape. Enter/Space opens an entry. Dialogs trap focus, restore focus on
  close and close with Escape. This is verified by automated keyboard tests and
  one manual keyboard pass.
- **Screen reader:** labels and headings identify the calendar, viewed range,
  display zone, filter groups, overlay source badges and busy/loading state.
  Date changes and result counts announce through an `aria-live="polite"`
  region without reading the whole grid. Icon-only buttons have accessible
  names; color is not the only status cue; private Busy blocks have an accessible
  "Private event, Busy" label. Manual screen-reader checks remain required and
  are recorded, not assumed.
- **Visual and motor:** text and controls meet the existing contrast baseline,
  reflow at 200% zoom and narrow widths, support reduced motion and visible
  focus, and use at least the existing coarse-pointer target size. No essential
  information is conveyed only by color, hover or position. No motion is needed
  for navigation or editing.
- **Validation:** add component tests for permission-hidden controls and
  private-event redaction, browser E2E for day/week/month/agenda navigation,
  event create/edit/cancel, single-occurrence edit, feed preview/rotate/revoke,
  keyboard action flow and mobile viewport; update the existing accessibility
  verification report only with observed results. No new accessibility claim is
  made by this spike.

## 7. External calendar interoperability design

All external paths are optional. The local-first release must work with no
Google account, no Apple device API and no outbound internet access beyond the
host itself. External clients are treated as untrusted readers and writers of
plain data; StoryForge validates and escapes everything it sends and receives.

### 7.1 Individual `.ics` export

`GET /api/calendar/events/{eventId}/export.ics` (authenticated, `calendar.read`,
scope checked) returns a single-event VCALENDAR as `text/calendar; charset=utf-8`
with `Content-Disposition: attachment; filename="storyforge-<safe-id>.ics"` and
`Cache-Control: private, no-store`. It is generated from the same event/occurrence
model as the feed and query.

Proposed content rules:

- Required VCALENDAR fields: `VERSION:2.0`, `PRODID:-//StoryForge//Platform
  Calendar 1.0//EN`, `CALSCALE:GREGORIAN`, `METHOD:PUBLISH`; one `VEVENT` with
  stable opaque `UID` based on `eventId` (`cevt_...@storyforge`), incrementing
  `SEQUENCE`, `DTSTAMP` from the stored update/cancel time, `DTSTART`/`DTEND`
  with `TZID` for timed events or DATE values for all-day events, `SUMMARY`,
  optional `DESCRIPTION`, optional `LOCATION`, optional validated `URL` to the
  StoryForge deep link, `STATUS`, and `CLASS:PRIVATE` when the event is private.
  Recurring series export includes the RRULE subset and `EXDATE`/overridden
  `RECURRENCE-ID` components for exceptions; single-occurrence selection exports
  a one-off occurrence with its own stable UID suffix.
- Optional reminders become `VALARM` `ACTION:DISPLAY` with bounded `TRIGGER`.
  Export includes details visible to the requesting user only; it never embeds
  attendee email addresses, secret material, operational notes or external
  attachments. `ORGANIZER`/`ATTENDEE` are omitted in the first release because
  external invitations/iTIP are not implemented.
- **Text safety:** escape backslash, semicolon, comma and newline per RFC 5545;
  strip/normalize control characters; reject or replace invalid line endings;
  fold content lines at 75 octets with CRLF continuation; use CRLF line endings
  and UTF-8; cap title/description/location and total size; never include
  unvalidated HTML. The output is parsed by a conformance test before release.
- Export is read-only and does not create a feed, token or subscription. Opening
  the file in Apple Calendar, Google Calendar, Outlook or Android calendar apps
  is a user-initiated one-event import; no server sync state is created.

### 7.2 Read-only subscription feeds

**Model and selection.** A feed publishes one native calendar (personal,
organization or project) with an explicit selection of allowed native entries
and fields. First-release feeds publish native calendar events only. Publishing
operational overlays in a feed is deferred pending a separate privacy review;
if approved later, only explicitly selected allowlisted overlays with current
publisher permissions and no operational free text would be added. The feed is
always read-only: it has no write method and no URL that mutates state.

**Token and URL:**

- Format proposal: an opaque capability token with a public selector and a
  high-entropy secret (for example, 12-16 URL-safe selector characters plus at
  least 256 bits of random secret, base64url encoded), presented in a URL such
  as `https://<host>/calendar/feeds/<selector>.<secret>.ics`. Only a hash of the
  secret plus selector and a token version are stored. Lookup is by selector,
  comparison is constant-time, and the token never appears in access logs,
  error messages, audit, diagnostics, screenshots or API list responses.
- The URL is shown once when created or rotated. A feed is listed and managed by
  its non-secret `feedId`; an operator cannot recover an old secret from the
  server. HTTPS with a trusted certificate is required outside loopback
  development. A local-only host is reachable to a calendar client only on a
  network/address the client can use; Apple Calendar on another device may
  need a trusted local certificate/network path, and Google Calendar's servers
  need a publicly reachable HTTPS URL. This is a deployment limit, not a bug to
  hide.
- **Selection:** default fields: calendar name, event UID, start/end, all-day,
  title, status, sequence, optional location/description/reminders only when
  the publisher opts in. The first release never includes stored-private events,
  participant identities, email addresses, meeting URL, operational notes or
  hidden free text; adding any field needs a new approved policy and rotates the
  token. A user exporting their own private event can still use authenticated
  `.ics` export.
- **Feed generation lifecycle:** generate on request (or bounded short cache)
  from current rows. Rolling window proposed: past 30 days through future 366
  days; include active events overlapping the window and cancelled tombstones
  in the past 30 days with `STATUS:CANCELLED`, incremented `SEQUENCE` and
  original `UID` so clients can remove or mark deleted entries. If a calendar
  event is permanently purged after tombstone retention, clients that ignored
  cancellation may still show stale content; the UI warns subscribers may need
  to remove/re-add the feed.
- **HTTP behavior:** `GET` only; `Content-Type:
text/calendar; charset=utf-8`; `Content-Disposition: inline;
filename="storyforge-<feedId>.ics"`; `X-Content-Type-Options: nosniff`;
`Referrer-Policy: no-referrer`; `Cache-Control: private, max-age=300` (no shared
cache; capability URL); `ETag` from a deterministic hash of the rendered
publication + range, and `Last-Modified`; support `If-None-Match`/
`If-Modified-Since` returning `304`; optional gzip with `Vary: Accept-Encoding`;
`X-Robots-Tag: noindex`; `REFRESH-INTERVAL;VALUE=DURATION:PT1H` and
`X-PUBLISHED-TTL:PT1H` as hints. Clients may ignore refresh hints or cache
longer; StoryForge cannot force refresh.
- **Limits and abuse resistance:** maximum feed range 366 days forward/30 past;
  maximum 2,000 entries and bounded bytes (proposed 2 MB uncompressed);
  expansion cap per series; rate limits per token and source address; `429` with
  `Retry-After`; unknown, revoked, permission-lost and malformed tokens all
  return a generic `404` (no validity oracle); no session cookie or CSRF token
  is accepted; no CORS wildcard is added. Validate publisher active status and
  current permission on every fetch; if lost, disable/revoke with audit.
- **Revocation and rotation:** revoke is immediate (next fetch returns 404);
  token rotation creates a new secret and invalidates the old one immediately
  by default, so subscribers must re-add the URL. There is no silent second
  active token; the UI explains the breakage. Changing publication selection to
  include more calendars/fields rotates automatically to prevent existing
  subscribers from silently receiving newly published data. Feed deletion
  revokes the token and removes pending metadata; cached/downloaded copies
  remain outside StoryForge control.
- **Authentication alternatives considered:** per-user OAuth/basic headers are
  not usable by common subscription clients (notably Apple Calendar and Google
  Calendar's URL subscription flow), so capability URL is the compatible
  path. A future app-hosted subscription with user sign-in is a different
  product; do not assume headers are sent by calendar clients.

### 7.3 Google Calendar option

**Feasibility and constraints.** Google Calendar has a REST API and works
server-side, so it is the most viable first external sync provider. It is still
optional and requires internet, OAuth client configuration, user consent and
Google's OAuth verification for sensitive/restricted scopes where applicable.
OAuth client secrets and refresh tokens need the existing vault; the redirect
URL must be registered and HTTPS outside loopback development. A local-only host
needs outbound internet for API calls (sync can poll); inbound push webhooks
need a public HTTPS route and are not available on a purely local-only host.

**Scope proposal:** use `calendar.app.created` for the story's dedicated
app-created secondary calendar and its events, rather than broad `calendar` or
`calendar.events` access. That scope is limited to calendars the app creates
and is the narrowest fit for a dedicated StoryForge mirror calendar. The user
must still consent; if Google verification/review for the app is not complete,
keep sync behind an explicit experimental/self-hosted consent path and never
claim broad availability. Any request to use broader scopes requires a new
security and product review.

**Connection and storage model:**

- A connection is owned by a user (`calendar.write` for their own personal
  calendar) or an organization manager (`calendar.connections.manage` for a
  shared calendar). Use OAuth 2.0 authorization code with PKCE and a random,
  single-use state bound to session/user/org/return route. Store only the vault
  reference, granted scope names, safe connection status and timestamps in
  `platform_connections`; never store authorization codes or tokens in
  `calendar.db`, logs, audit or client storage.
- A sync binding explicitly selects one native calendar and one dedicated
  Google secondary calendar created by StoryForge. Do not import arbitrary
  existing Google calendars or write to a user's primary calendar in the first
  release. Do not request calendar list/sharing scopes beyond what the chosen
  scope and app-created calendar require.
- Create the secondary calendar through `calendars.insert`; map its Google
  calendar id and binding in `platform_sync_bindings`. Store Google event ids
  and `iCalUID` in mappings. Use a deterministic UID per native series/event and
  link mappings; never rely on title/time heuristics to match events.

**Outbound (one-way) sync semantics — first provider slice:**

- Native StoryForge event changes enqueue outbox rows with the event version,
  operation (`upsert`/`delete`), deterministic idempotency key
  (`bindingId:eventId:version:operation`), and no tokens. A worker claims due
  rows under a lease, resolves the vault secret at dispatch time, calls Google
  and records safe outcome. One binding has one active worker lease; multiple
  hosts are not supported for the same writable `calendar.db` (use the existing
  single-host ownership model).
- Create/update Google events with `events.insert`/`events.update` (or patch
  only for fields StoryForge owns) and explicit `sendUpdates=none`; never send
  external invitations. The payload sets summary, plain-text description,
  location, validated HTTPS location/description as appropriate, start/end in
  the event's IANA zone or UTC plus `timeZone`, visibility/transparency mapping,
  status, sequence and reminders as overrides only if supported; do not copy
  attendee emails in the first release. `events.import` may be used only for a
  private copy with `iCalUID`; if used, never request attendee notifications or
  modify original external invitation state. Prefer insert/update on the
  app-created calendar so StoryForge remains the mirror owner.
- On create success, persist mapping with Google event id/etag/updated. Retry a
  known retryable failure with bounded exponential backoff and jitter. If the
  HTTP result is unknown (timeout, reset after send, 5xx with ambiguous commit),
  mark `unknown`, then reconcile by reading the app-created calendar/events
  (using mapping/iCalUID) before deciding whether to retry or mark success; do
  not blindly POST a duplicate. A 401/403 with revoked scope or invalid grant
  moves the connection to `needs_reauth`/disabled, pauses bindings and audits a
  safe reason; do not retry forever. Respect Google quota guidance (per-project
  and per-user limits) with a background queue; never burst from a UI query.
- Cancels enqueue delete/tombstone; if the Google event is already missing,
  treat as success and clear mapping after retention. Local disconnect stops
  queued sync; it does not automatically delete the Google calendar or events.
  An explicit confirmed "remove StoryForge mirror" action can delete the
  app-created secondary calendar/events and then remove mapping rows.

**Inbound and two-way sync — only after outbound correctness is proven:**

Inbound requires better-grade conflict handling than a naive last-write-wins.
The proposed correctness rules in §7.6 and the staged decision in §7.7 apply.
Use Google's sync protocol: initial full sync, then incremental requests with
`nextSyncToken`; every page must be consumed before token advancement and
tokens are not portable across bindings or credentials. Incremental responses
include changed and deleted entries; `410 fullSyncRequired` triggers a full
resync with reconciliation, not a silent wipe. Do not use deprecated
`modifiedSince` as the sync cursor. All-day date semantics, timezone changes,
cancelled events and recurring instances need explicit mapping tests; recurring
native-to-Google/two-way sync is deferred beyond single/all-day events.

**Push notifications:** optional later enhancement only. `events.watch` needs a
verified public HTTPS webhook, channel expiration/renewal, a token verifier
header and secure token validation; the notification body has no change payload,
so it only wakes the incremental sync worker. A local-first deployment must
retain polling/manual sync as a fallback and must not require a public inbound
route for basic outbound sync. Channel state is stored per binding; expired or
failed channels are renewed or disabled with safe status.

**Google Calendar as a subscriber to a StoryForge feed:** the "From URL"
subscription is configured on a computer and Google's servers fetch a publicly
reachable calendar address. It is not an option for a purely local host or a
private network feed. Use Google API sync or a public HTTPS deployment for that
case; do not promise it works with localhost.

### 7.4 Apple Calendar and iOS options

Three distinct Apple paths exist; they must not be conflated:

1. **Read-only subscription (recommended first Apple path).** On iPhone/iPad
   and Mac, the user adds a calendar subscription from a web address (`.ics`
   URL), chooses an account (for example iCloud) and refresh behavior. This uses
   the same capability-URL feed as any client; no Apple developer entitlement,
   native plugin or OAuth is needed. Requirements and limits: the device must
   reach the feed URL with a trusted TLS certificate (a local LAN hostname may
   require a trusted certificate/network setup; plain localhost works only on
   that machine); iOS/macOS may ask whether to trust the source; refresh is
   controlled by the client and can be delayed; subscription is read-only, so
   edits happen in StoryForge; cancellation handling depends on client refresh
   and tombstone retention. Keep the URL secret and warn that removing the feed
   or revoking the token stops future updates but does not erase already cached
   copies.
2. **Future on-device native app integration (EventKit).** EventKit runs only on
   the user's Apple device and requires user permission; iOS 17+ distinguishes
   full access, write-only and add-only levels, and reading/editing existing
   events requires full access. There is no server-side EventKit API. This means
   StoryForge cannot use EventKit in its host process; an iOS app plus native
   Capacitor/EventKit plugin, permission UI, conflict/reconciliation design and
   App Store/privacy review would be required. Choosing one-way device write
   (StoryForge -> local calendar) can use add-only/write-only where enough;
   reading device calendars or two-way sync requires full access and a separate
   consent/privacy review. This is deferred until a native app distribution
   decision and is not part of the local-first release.
3. **CalDAV / iCloud server-side integration (deferred feasibility spike).**
   Apple exposes iCloud Calendar via CalDAV, not a general hosted Apple Calendar
   REST API. Third-party CalDAV access typically uses an app-specific password
   with two-factor authentication (or an approved app-specific authorization
   mechanism/MDM profile depending on the account and policy). Building a
   CalDAV client/server means implementing or adopting WebDAV/CalDAV discovery,
   ETags, sync-tokens, XML, event resources, collection management, auth and
   conflict handling, and handling Apple's account/security requirements and
   credential storage in the vault. It is substantially larger than an `.ics`
   subscription and is not justified for the first release. A later feasibility
   spike must test real iCloud accounts on supported OS versions, credential/
   MFA flows, app-review/policy constraints, refresh/sync tokens, conflicts,
   rate limits and revocation before any implementation. Do not claim
   server-side iCloud sync is supported today.

On macOS, a user can also import an exported `.ics`; on any Apple device a
subscription is the lowest-friction read-only path. Two-way Apple sync is
deferred in all forms until device/CalDAV feasibility and privacy review are
complete. No Apple credentials, app-specific passwords or EventKit permission
requests are added by this spike.

### 7.5 Proposed capability matrix

| Capability | Local-first release | Later Google slice | Later Apple path |
| --- | --- | --- | --- |
| General events/recurrence/DST | Yes (native) | Yes via sync subset | Yes via subscription/device path |
| Operational read-only overlays | Yes (Web UI/API only) | Not published by default | Not published by default |
| One-event `.ics` export | Yes | N/A | User can import file |
| Read-only subscription feed | Yes (native events; HTTPS-capable host needed) | Google may fetch only if public HTTPS | Apple Calendar usable on reachable HTTPS host |
| Google server sync | No | Staged: one-way outbound first, two-way single/all-day later | N/A |
| Google recurring sync | No | Deferred | N/A |
| Google push webhooks | No | Deferred optional optimization; polling/manual first | N/A |
| Apple EventKit device integration | No | N/A | Deferred after native app decision |
| Apple iCloud CalDAV | No | N/A | Deferred feasibility spike; no claim |
| Invitations/RSVP via external provider | No | No (`sendUpdates=none`); invitations separate | No |
| Server-side reminder delivery | No | No | No |

### 7.6 Two-way sync correctness and security requirements (before provider sync code)

No two-way synchronization may ship until every rule below has a design owner,
a persistence/lease implementation, tests and a dry-run/disable path. The
first Google slice is one-way outbound; two-way is a later issue.

1. **Explicit binding and ownership.** Sync exists only for an explicit binding
   between one native calendar and one dedicated provider secondary calendar
   created for StoryForge. Never discover and mirror arbitrary external
   calendars. Record direction, bound calendar id, provider calendar id,
   connection owner and creation time. Disable sync if the binding is missing,
   mismatched or revoked.
2. **Stable identity and idempotency.** One native event has at most one mapping
   per binding. Mapping stores native event id, provider event id, `iCalUID`,
   provider etag/updated, last synced native version/hash and tombstones. Every
   outbox write has a deterministic idempotency key; retries reuse it. Inbound
   lookup uses mapping/provider event id, never fuzzy title/time matching.
3. **Incremental cursor discipline.** Initial sync is full paginated listing;
   persist the final sync token only after all pages are applied atomically with
   the cursor update. Incremental sync includes deletions; a `410
   fullSyncRequired` clears the cursor, performs a fresh full listing into a
   staging reconciliation, diffs against mappings and then advances. Never treat
   an empty page or failed refresh as "delete everything". Bound pages, time and
   item counts; pause with a safe error on repeated failures.
4. **Unknown outcomes and duplicates.** Network timeout/5xx after dispatch is
   `unknown`, not failure. Reconcile by reading provider state using mapping/id
   or iCalUID before retrying; if a created event is found, mark success and
   adopt id; if not found, retry with the same idempotency semantics. Prevent
   two workers from dispatching one binding/event at once with a lease and
   compare-and-set on outbox status. A crashed worker's lease expires and a
   reconcile runs before the queued action is replayed.
5. **Conflict detection and field ownership.** Two-way sync is field-aware.
   Track a canonical local snapshot/hash and provider etag plus provider
   `updated`. When both sides changed since the last synced snapshot, open a
   conflict instead of last-write-wins. First-release field ownership: local
   owns title/description/location/visibility/recurrence/reminders/meeting URL
   (except calendar choice); provider may be allowed to edit the documented
   sync subset (start/end/all-day, title, description, location, cancel) only
   if that is explicitly enabled. Provider-managed fields (etag, recurring
   overrides, attendee/guest metadata, conference data, provider reminders we
   do not own) never overwrite local fields. A conflict stores safe field names
   and versions, not unbounded private content; user resolves in UI; resolution
   updates the winning snapshot and queues the other side. If conflicts are out
   of scope for the specific slice (recommended: first two-way is user-resolved
   only, no auto-merge beyond disjoint field edits), reject overlapping edits
   with a visible conflict.
6. **Loop prevention.** Every applied inbound change records the provider
   version/etag and local version in the same transaction as the update, so the
   resulting outbox row is marked as already reflected and not re-sent. Ignore
   webhook wake-ups with no actual change. Never echo a provider-originated
   change back as a new local revision unless the local data actually differs.
   Use a single canonical normalizer for timestamps/timezones/plain text before
   hashing; do not compare provider HTML formatting to local plain text as a
   change loop.
7. **Timezones and all-day.** Preserve IANA zone and all-day local dates as
   defined in §3.4; compare instants plus date semantics, not rendered strings.
   Provider changes to timezone or all-day must be validated and explicitly
   mapped; unknown zones pause the binding/conflict rather than silently
   shifting a day. Recurring provider events are out of scope for two-way sync
   until an explicit expansion/exception mapping design exists.
8. **Deletes, restores and tombstones.** Local cancellation enqueues provider
   delete/cancel; remote cancellation creates a local cancellation/tombstone,
   never a silent hard purge needed for other clients. If both cancel, converge
   idempotently. Deletes for unmapped events are ignored/logged safely. A
   provider delete followed by a local edit is a conflict (do not resurrect
   silently). Retain mapping tombstones at least as long as provider sync
   requires and local retention policy allows; purge only after both sides
   converge or the binding is removed.
9. **Permissions and consent.** On every dispatch/receive, verify the connection
   owner still has permission, connection is connected with required scopes,
   binding is active and the target bounded calendar exists. A disabled user,
   removed role, revoked token, scope downgrade, missing calendar or failed
   refresh pauses the binding and audits a safe reason without retry storms.
   A user can pause/disable a binding; pause stops both directions and reports
   pending changes. Reconnecting requires fresh OAuth consent and a new
   reconciliation; never reuse a stale cursor across credentials. A user cannot
   bind a calendar they cannot edit.
10. **Provider content and injection.** Treat provider strings as untrusted
    plain text: bound lengths, reject control chars/HTML, validate URLs as
    HTTPS only, do not fetch external links or images, never execute provider
    descriptions as HTML. Escape `.ics` rendering. Provider invitations,
    attendee lists and emails are not imported/sent in the first two-way slice;
    events with external attendees are skipped or synced with attendees
    stripped only after explicit review (proposed: unsupported and flagged).
11. **Observability and failure isolation.** Per binding show last successful
    sync, last attempt, pending/unknown/failed counts, last safe error code and
    next retry; no event content or tokens. Bound retries and backoff; trip a
    circuit breaker/disable on repeated auth/quota/malformed-data failures.
    Rate-limit manual sync. Metrics use connection/binding ids and outcome
    labels only. An external failure never makes local events unavailable.
12. **Testing and acceptance.** Unit tests for mapping/idempotency/field
    conflict/loop suppression/timezone/all-day/tombstone; contract tests with a
    fake provider covering paginated initial sync, incremental updates/deletes,
    `410` resync, unknown commit and lease expiry; fault injection for crash
    between outbox dispatch and mapping write; live provider verification only
    in a separately approved environment with dedicated test accounts and
    documented manual results. Do not claim live sync passed from fake tests.

### 7.7 Recommended staged external path

1. **Local-first (this design's first release):** native events, unified
   permission-checked overlays, accessible UI, individual `.ics` export and
   capability-URL subscription feeds. No OAuth, no external writes, no Apple
   account credentials, no server reminder delivery.
2. **Google one-way outbound sync:** OAuth PKCE + vault, explicit app-created
   secondary calendar binding, one-way native -> Google for single and all-day
   events, manual/polling dispatch, delete propagation, quota/retry/unknown
   reconciliation, disconnect and disable, audit and tests. Recurring events
   and attendees are excluded.
3. **Google two-way sync for single/all-day events:** field-aware conflict
   handling with explicit UI resolution, incremental sync tokens, reconcile
   before retry, loop suppression, tombstone convergence, permission loss
   handling, fault-injection tests and live verification on dedicated accounts.
   Recurring provider sync remains deferred until a separate recurrence mapping
   design passes review.
4. **Apple:** subscription feeds are part of local-first. On-device EventKit
   integration is considered only after a native iOS app distribution/privacy
   decision and physical-device tests. Server-side iCloud CalDAV is a separate
   feasibility spike with real-account credential/MFA/policy checks; no
   implementation or promise follows from this document.

## 8. Threat and privacy model

| Risk | Scenario | Required mitigation and residual risk |
| --- | --- | --- |
| Capability URL leakage | Feed URL copied from clipboard, browser history, proxy log, screenshot, support chat or referrer; anyone with URL reads published calendar. | 256-bit secret, selector lookup/constant-time compare, hash at rest, no token in logs/audit/UI lists, `Referrer-Policy: no-referrer`, `no-store`/private cache, TLS, explicit publication warning and preview, one-time display, rotate/revoke. Residual: a leaked URL remains usable until revoked; cached copies remain; no per-subscriber identity or audit of who read it. Treat URL as a bearer secret. |
| Accidental publication | User publishes private events, meeting URLs, descriptions or future expanded scope without realizing. | Feeds publish native events only in first release; stored-private events are excluded unconditionally in the first release; field opt-in with safe defaults; preview shows exact entries/fields; changing selection to broader data auto-rotates; confirmation text; no operational overlay feeds until privacy review. Residual: user can still publish content they chose; UI warning must be clear. |
| Feed enumeration/DoS | Attackers guess selectors or spam feed fetches/range expansion to exhaust CPU. | High-entropy secret makes guessing infeasible; unknown/revoked/malformed all 404; fixed bounded feed window, 2,000 entry cap, expansion cap, rate limits, `Retry-After`, no unbounded range parameter; failures do not reveal validity. Residual: distributed fetch load is bounded by infrastructure rate limits; no auth means abuse cannot be attributed to a user. |
| OAuth/token theft or leakage | Malicious page/extension, XSS, logs, backup or misconfigured redirect steals Google tokens; attacker reads/writes mirrored calendar. | PKCE + single-use state bound to session; registered redirect; minimal `calendar.app.created` scope; vault storage only; runtime secret resolution; no tokens in calendar rows, audit, logs or front end; strict CSP and output escaping; connection owner/manager restrictions; least-scope verification. Residual: token theft by full host compromise/vault compromise remains; disconnect/revoke from Google is required; full backup contains encrypted vault and must be protected as credentials. |
| Malicious external content | Provider event fields contain HTML/script, formula-like text, huge strings, invalid Unicode, `javascript:` URL, forged links, calendar spam. | Validate length/charset; render as plain text/escaped; only HTTPS URLs allowed and never fetched; no attachments/images/HTML import; iCalendar escaping; CSP; no markup injection via title/location/description; skip unsupported attendee events; rate/field-size limits; safe error codes. Residual: malicious text can still look misleading as plain text; user judgment needed; provider-originated invitations are unsupported. |
| Provider caching/retention | Google/iCloud/subscriber clients retain copies after revocation, local deletion, calendar disconnect or permission loss. | Warn on publish/disconnect/delete; tombstone cancellation on next refresh; revoke immediately on server; document that StoryForge cannot erase external copies or force refresh. Residual: client cache/offline copies and provider backups remain outside control; tombstone purge after 30 days can leave stale copies if client never refreshed. |
| Permission loss/revocation | User loses role, is disabled, project access removed, connection owner removed, or feed publisher cannot read calendar. | Re-check permissions at every query, action, feed fetch and sync dispatch; feeds 404/disable when publisher/calendar access lost; bindings pause on revoked scope; API actions re-check source routes; audit revoke/disable with safe reason. Residual: brief window between access change and worker processing is bounded by small leases and re-check at dispatch/apply. |
| CSRF/consent phishing | Attacker creates feed/connection on behalf of victim or tricks OAuth callback to attach attacker account. | Same-site/session CSRF protection and Origin checks on human mutation routes; OAuth state/PKCE/session binding; explicit consent screen and return-route allowlist; no GET mutations; strict CSP; user confirms publication/disconnect. Residual: shared-host session compromise is out of scope for this feature. |
| Sync loops/duplicates/conflicts | Echo between local/provider creates duplicate events or endless updates; simultaneous edit overwrites data; unknown timeout duplicates. | Deterministic mapping/idempotency, snapshot hashes, field ownership, explicit user-resolved conflicts, sync-token discipline, reconcile-before-retry, circuit breakers, logs free of content, fault-injection tests and live verification before enabling two-way. Residual: complex provider changes (recurrence/attendees/conference) remain unsupported; conflicts need user action. |
| Cross-organization or internal disclosure | Query/feed/deep link/path id reveals another organization's or project's data; private event leaks; admin backdoor. | Organization-scoped rows and queries; 404 for cross-org/inaccessible ids; per-source RBAC re-check; project access check; personal privacy explicit; private shared events become `Busy` in the app only; feeds publish only publisher-visible non-private native calendar content and omit stored-private events completely; audit safe metadata; tests for org isolation and visibility. Residual: users who can see a shared event may copy its content outside the system. |
| Unauthorized agent/automation changes | Agent token or service scope reads personal events or creates events; calendar event triggers rules and causes side effects. | All calendar routes human-only first release; no MCP expansion; default-deny route map; no calendar-triggered Operations rules/business events; operational writes only through owner APIs with permission. Residual: future agent/MCP access needs explicit design and review; do not assume existing runtime scopes grant it. |
| Resource exhaustion on unified query | Huge range or many concurrent recurrence expansions blocks the host. | Required bounded range (93 days), per-page limit 500, per-provider caps/timeouts and parallel isolate; recurrence expansion cap; no unbounded history scan; sync workers separate from request path. Residual: legitimate large organizations may see truncation and need Agenda paging/filtering; document partial result. |
| Data loss on calendar store | New `calendar.db` omitted from backup/restore/migration; sync outbox lost causing divergence. | Add store/migrations to backup/restore/schema verification, organization purge and diagnostics; durable outbox/binding/mapping; reconcile after restore; test restore/retention paths. Residual: restoring a backup may require provider reconciliation/reauth; external changes during outage need sync token/full resync handling. |

Privacy baseline: collect only event fields needed for calendar behavior; no phone/email/guest addresses or free-form external payload storage in the first release; no analytics or content logging; personal calendars are owner-private by default; operational overlays respect owning permissions and omit sensitive free text; audit excludes content and secrets. Recorded decisions in §11 govern C1–C10; future field expansion or overlay feeds need a new decision.

## 9. End-to-end proof-of-concept and testable contract proposal

The spike does not implement the POC. A follow-up implementation issue should
build a narrow local-first vertical slice and test it with the scenario below
before any external provider connection. This makes the contract concrete and
reviewable without introducing a broad calendar subsystem in #1102.

### 9.1 Fixture scenario

One organization `org_demo`, one active user `usr_owner` (Owner and
Contributor in the fixture via separate role grants), one project
`prj_demo`, one operation `op_demo`, one resource `res_demo`, one Operations
business calendar `ocal_demo` (America/New_York), one native personal calendar
`cal_personal` (America/New_York), and these records inside the query window:

| Fixture record | Date/state |
| --- | --- |
| Native personal event `cevt_demo` “Design review” | 2026-06-15 10:00-11:30 America/New_York, recurrence `FREQ=WEEKLY;INTERVAL=1;BYDAY=MO;COUNT=4`, one moved occurrence, two reminders, default visibility. A second private event is included only to assert it never appears in a feed. |
| Commitment `cmt_demo` | Service window 2026-06-16 09:00-12:00 America/New_York, state `in_progress`, linked to `op_demo`. |
| Work item `owk_demo` | `dueAt` 2026-06-17 17:00 America/New_York, state `in_progress`, priority `high`. |
| Standalone decision `dsc_demo` | Open, `dueAt` 2026-06-18 12:00 America/New_York. |
| Reservation `rsv_demo` (set `ors_demo`) | 2026-06-19 14:00-15:00 America/New_York, resource `res_demo`, state `confirmed`. |
| Automation trigger `trg_demo` | Next due 2026-06-20 08:00 America/New_York, status `scheduled`, belonging to an enabled rule. |

A second organization `org_other` has a commitment in the same range. The
caller querying `org_demo` must never see it. A Viewer in `org_demo` can read the
org/shared native calendar and operational overlays but gets no
`edit_in_owner`/reservation-mutating actions and no management routes.

### 9.2 Unified response contract example (illustrative, not live data)

Request: `GET /api/calendar/entries?from=2026-06-15T04:00:00Z&to=2026-06-22T04:00:00Z&timeZone=America/New_York`

```json
{
  "asOf": "2026-06-14T12:00:00Z",
  "generatedAt": "2026-06-14T12:00:01Z",
  "displayTimeZone": "America/New_York",
  "range": { "from": "2026-06-15T04:00:00Z", "to": "2026-06-22T04:00:00Z" },
  "entries": [
    {
      "entryId": "cal_ent_01",
      "entryType": "native_event",
      "source": { "sourceType": "native_event", "sourceId": "cevt_demo", "calendarId": "cal_personal" },
      "title": "Design review",
      "startAt": "2026-06-15T14:00:00Z",
      "endAt": "2026-06-15T15:30:00Z",
      "allDay": false,
      "pointInTime": false,
      "timeZone": "America/New_York",
      "status": "confirmed",
      "category": "event",
      "visibility": "details",
      "deepLink": "/calendar?event=cevt_demo",
      "editableInCalendar": true,
      "allowedActions": ["open", "edit_in_calendar"],
      "sourceVersion": "7"
    },
    {
      "entryId": "cal_ent_02",
      "entryType": "commitment",
      "source": { "sourceType": "commitment", "sourceId": "cmt_demo", "operationId": "op_demo" },
      "title": "Commitment service window",
      "startAt": "2026-06-16T13:00:00Z",
      "endAt": "2026-06-16T16:00:00Z",
      "allDay": false,
      "pointInTime": false,
      "timeZone": "America/New_York",
      "status": "in_progress",
      "category": "commitment",
      "visibility": "details",
      "deepLink": "/operations/op_demo?commitment=cmt_demo",
      "editableInCalendar": false,
      "allowedActions": ["open", "edit_in_owner"],
      "sourceVersion": "3"
    },
    {
      "entryId": "cal_ent_03",
      "entryType": "work_item",
      "source": { "sourceType": "work_item", "sourceId": "owk_demo" },
      "title": "Work item due",
      "startAt": "2026-06-17T21:00:00Z",
      "endAt": "2026-06-17T21:00:00Z",
      "allDay": false,
      "pointInTime": true,
      "timeZone": "America/New_York",
      "status": "in_progress",
      "category": "work_item",
      "visibility": "details",
      "deepLink": "/operations/work-items/owk_demo",
      "editableInCalendar": false,
      "allowedActions": ["open", "complete_work_item"],
      "sourceVersion": "4"
    },
    {
      "entryId": "cal_ent_04",
      "entryType": "reservation",
      "source": { "sourceType": "reservation", "sourceId": "rsv_demo", "reservationSetId": "ors_demo", "resourceId": "res_demo" },
      "title": "Resource reservation",
      "startAt": "2026-06-19T18:00:00Z",
      "endAt": "2026-06-19T19:00:00Z",
      "allDay": false,
      "pointInTime": false,
      "timeZone": "America/New_York",
      "status": "confirmed",
      "category": "reservation",
      "visibility": "details",
      "deepLink": "/operations/resources?reservationSetId=ors_demo",
      "editableInCalendar": false,
      "allowedActions": ["open", "cancel_reservation"],
      "sourceVersion": "2"
    },
    {
      "entryId": "cal_ent_05",
      "entryType": "decision",
      "source": { "sourceType": "decision", "sourceId": "dsc_demo" },
      "title": "Decision due",
      "startAt": "2026-06-18T16:00:00Z",
      "endAt": "2026-06-18T16:00:00Z",
      "allDay": false,
      "pointInTime": true,
      "timeZone": "America/New_York",
      "status": "open",
      "category": "decision",
      "visibility": "details",
      "deepLink": "/operations/decisions?decision=dsc_demo",
      "editableInCalendar": false,
      "allowedActions": ["open", "decide"],
      "sourceVersion": "1"
    },
    {
      "entryId": "cal_ent_06",
      "entryType": "automation_trigger",
      "source": { "sourceType": "automation_trigger", "sourceId": "trg_demo" },
      "title": "Automation schedule",
      "startAt": "2026-06-20T12:00:00Z",
      "endAt": "2026-06-20T12:00:00Z",
      "allDay": false,
      "pointInTime": true,
      "timeZone": "America/New_York",
      "status": "scheduled",
      "category": "automation_trigger",
      "visibility": "details",
      "deepLink": "/operations/rules?trigger=trg_demo",
      "editableInCalendar": false,
      "allowedActions": ["open", "toggle_trigger"],
      "sourceVersion": "1"
    }
  ],
  "nextCursor": null,
  "truncated": false,
  "sourceStatus": [
    { "source": "native_event", "status": "ok", "count": 4 },
    { "source": "commitment", "status": "ok", "count": 1 },
    { "source": "work_item", "status": "ok", "count": 1 },
    { "source": "decision", "status": "ok", "count": 1 },
    { "source": "reservation", "status": "ok", "count": 1 },
    { "source": "automation_trigger", "status": "ok", "count": 1 }
  ]
}
```

This example shows one native occurrence plus five operational overlays for the
fixture; `sourceStatus` counts are illustrative and the implementation computes
actual visible counts per source. The example action lists are role-dependent; a
Viewer receives only `open`, and an automation trigger entry requires
`operations.rules.read` and human-only `operations.rules.manage`. The
implementation contract tests must assert exact permission-derived action sets
rather than hard-code this example.

### 9.3 Create, recurrence and feed contract examples

Create request (Owner with `calendar.write`; new calendar id is illustrative):

```http
POST /api/calendar/events
Idempotency-Key: 6a7c2f7e-fixture
Content-Type: application/json

{
  "calendarId": "cal_personal",
  "title": "Design review",
  "description": "Weekly review; join with the HTTPS link in the details.",
  "location": "Studio A",
  "meetingUrl": "https://meet.example.test/design-review",
  "startAt": "2026-06-15T14:00:00Z",
  "endAt": "2026-06-15T15:30:00Z",
  "timeZone": "America/New_York",
  "visibility": "default",
  "recurrence": { "frequency": "WEEKLY", "interval": 1, "byDay": ["MO"], "count": 4 },
  "reminders": [ { "minutesBefore": 10, "method": "display" }, { "minutesBefore": 60, "method": "display" } ]
}
```

A successful response returns `201` with the event id, version, sequence, the
canonical recurrence fields and occurrence expansion links; an
`Idempotency-Key` replay returns the same event without creating a duplicate.
`PATCH /api/calendar/events/cevt_demo/occurrences/<key>` with `If-Match` moves
only the second occurrence; the series master stays unchanged and expansion
reflects the override. Invalid rules (`MONTHLY`, `BYSETPOS`, `COUNT=501`, `interval=53`), control
characters and `javascript:` URLs return `400` Problem Details with field
errors, not a stored event.

Feed example (token is fake; actual secret is shown only once at creation):

```http
GET /calendar/feeds/AbCdEfGh123456.<redacted-secret>.ics HTTP/1.1
Host: storyforge.example.test

HTTP/1.1 200 OK
Content-Type: text/calendar; charset=utf-8
Content-Disposition: inline; filename="storyforge-feed_demo.ics"
Cache-Control: private, max-age=300
ETag: "f-7b2c..."
Last-Modified: Sun, 14 Jun 2026 12:00:00 GMT
X-Content-Type-Options: nosniff
Referrer-Policy: no-referrer
X-Robots-Tag: noindex

BEGIN:VCALENDAR
VERSION:2.0
PRODID:-//StoryForge//Platform Calendar 1.0//EN
CALSCALE:GREGORIAN
METHOD:PUBLISH
REFRESH-INTERVAL;VALUE=DURATION:PT1H
X-PUBLISHED-TTL:PT1H
BEGIN:VEVENT
UID:cevt_demo@storyforge
DTSTAMP:20260614T120000Z
DTSTART;TZID=America/New_York:20260615T100000
DTEND;TZID=America/New_York:20260615T113000
RRULE:FREQ=WEEKLY;INTERVAL=1;BYDAY=MO;COUNT=4
SUMMARY:Design review
DESCRIPTION:Weekly review\; join with the HTTPS link in the details.
LOCATION:Studio A
STATUS:CONFIRMED
SEQUENCE:7
BEGIN:VALARM
ACTION:DISPLAY
TRIGGER:-PT10M
DESCRIPTION:Design review
END:VALARM
END:VEVENT
END:VCALENDAR
```

The fixture's second, private event is omitted from this feed in all cases,
including the owner's personal feed; authenticated owner export can still
include it with `CLASS:PRIVATE`. If the publisher opted into
description/location/reminders, the escaped values above appear. A request with
a stale/revoked/malformed token
returns `404`; a fetch with matching `If-None-Match` returns `304` without a
body. An all-day series uses `DTSTART;VALUE=DATE` and exclusive `DTEND;VALUE=DATE`
and is tested across a DST change and a timezone change for the viewer.

### 9.4 Contract assertions for the follow-up vertical slice

1. **Unified query:** fixture response includes native events and each permitted
   overlay type; Viewer lacks mutating actions; Contributor can create native
   events; a user without `operations.read` gets no operational entries and
   no leaked count; cross-organization project/operation/resource ids return
   404; `from`/`to` over 93 days, unknown source, invalid zone or `limit > 500`
   return 400; private shared events become Busy for non-organizers; no
   operational overlay returns description/prompt/notes/assignee fields.
2. **No bypass:** calling a calendar route with an operational record action
   does not exist; allowed actions are recomputed after state/permission change;
   calling the owning route still enforces its own permission and version; a
   calendar event never creates a reservation, commitment, rule fire or
   availability block.
3. **Recurrence/DST:** weekly count-4 series expands to four occurrences, a
   single moved occurrence changes only that occurrence, all-day end is
   exclusive, spring-forward/fall-back behavior matches the shared Operations
   test vectors, and invalid/huge rules are rejected before expansion.
4. **ICS/feed:** export parses cleanly with a standards parser; CRLF, 75-octet
   folding, escaping, stable UID, incrementing SEQUENCE, CANCELLED tombstone,
   `304`, rotation invalidating old token, revoked/unknown 404 and permission
   loss revoke behavior pass. No private event, participant email, token, or
   operational overlay appears in the feed. Output size/count/truncation headers
   are asserted at cap boundaries.
5. **Audit/log hygiene:** mandatory audit events exist for create/update/
   cancel/feed/connection/sync conflict/disable; exact closed action vocabulary
   is enforced in response schemas; captured logs, audit metadata,
   errors and API responses contain no titles, descriptions, tokens, OAuth
   values, attendee identities or URLs with secrets. A failing audit preflight
   prevents the mutation and leaves data unchanged.
6. **Backup/lifecycle:** `calendar.db` is included in backup/restore and
   organization purge; restored store passes integrity/schema checks; retention
   hides cancelled entries immediately while retaining tombstones for the
   documented window.

For external sync, the contract assertions are the fake-provider tests in
§7.6 rule 12; live Google/Apple results are separate evidence and must not be
simulated or claimed from this spike.

## 10. Proposed phased implementation backlog

The issues below are proposals for after this spike is reviewed and approved;
#1102 created none of them. Each phase should be independently reviewable,
have its own acceptance tests and land behind disabled/off-by-default routes or
UI until its prerequisites are ready. No phase is implemented by this spike.

> **Tracking update (2026-12-26):** C1–C10 were implemented and their issues
> [#1104](https://github.com/schbubba/StoryForge/issues/1104) through
> [#1113](https://github.com/schbubba/StoryForge/issues/1113) are closed. The
> batch is linked from the
> [valuation improvement roadmap](../reports/storyforge-valuation-improvement-roadmap-2026-12.md#14-platform-calendar-follow-up-roadmap-proposed)
> and recorded in the
> [interoperability verification report](../reports/platform-calendar-interoperability-verification.md).
> C11–C13 remain unopened proposals below. Live Google OAuth, secondary-calendar
> sync and manual feed-subscriber checks are still unverified; see the report's
> live and manual evidence table.

| Proposed issue | Scope | Depends on | Exit criteria |
| --- | --- | --- | --- |
| **C0 — spike/design decision** (this #1102) | Review ADR, contract, threat model and staging decisions; record §11 decisions needed before build. | None | Design accepted with decisions recorded; no production code. |
| **C1 — Calendar domain/time/recurrence core** | Pure models, field validation, canonical recurrence subset, occurrence keys, all-day/date semantics, shared/extracted DST resolution, ICS escaping/rendering primitives; no host/routes. | C0 | Unit/property tests for validation, recurrence caps, single-occurrence overrides, DST vectors matching Operations, CRLF folding/escaping; no arbitrary RRULE input. |
| **C2 — `calendar.db` store, migrations and lifecycle** | `CalendarStore` single-writer schema for calendars/events/occurrences/participants/reminders/feeds/connections/bindings/mappings/conflicts/outbox; migration runner; backup restore list and organization purge hooks; retention job; schema/integrity checks. | C1 | Migration create/upgrade tests; store boundary tests (no cross-db access); backup/restore contains calendar.db; purge and 30-day tombstone tests; concurrency/lease tests. |
| **C3 — Calendar RBAC and audit** | Add `calendar.*` permissions to the catalog/role defaults, human-only default-deny route map, org/project/calendar scope checks, audit `calendar` category and safe metadata, fail-closed preflight tests. | C2 | Permission matrix tests per role/scope; default-deny and human-only tests; audit event/forbidden-field tests; no existing role/route weakened. |
| **C4 — Native event/calendar API** | Native calendar CRUD/archive and event/occurrence CRUD/cancel/export endpoint wiring, idempotency, ETag/If-Match, validation, search/list, feed CRUD separately in C7; no operational overlays yet. | C2, C3 | Contract tests for create/edit/cancel, single occurrence edit, privacy/busy projection, version conflicts, idempotent replay, RBAC/org isolation, audit and safe errors; OpenAPI drift/client generation green. |
| **C5 — Unified query and operational providers** | `/api/calendar/entries` orchestrator; App-layer read-only provider adapters for commitments, work items, standalone decisions, reservations and automation triggers; permission filtering; deep links; allowed actions; partial-source handling; source status; performance/query-index checks; owner-page deep-link anchors. | C4, existing Operations read APIs | Fixture/contract assertions in §9.4 items 1-2; Viewer/Contributor/manager permissions; cross-org isolation; no operational mutation path in calendar; provider-failure isolation; performance test at proposed dataset. |
| **C6 — Calendar UI core** | `/calendar` nav/destination, day/week/month/agenda views, overlays/filters, event editor, single-occurrence flow, read-only detail panel with owner actions, responsive/mobile, accessibility tests and manual evidence. Feed/connection UI is deferred to C7/C8 so this issue has no circular dependency. | C5 | Component/E2E tests for views, create/edit/cancel, private Busy, permission-hidden actions, keyboard/zoom/mobile, accessible names/live announcements; existing accessibility report updated with observed results. No new native-device claim. |
| **C7 — Local-first `.ics` export and subscription feeds** | Export endpoint finalized; feed table/token hashing/lookup, deterministic renderer, ETag/304, headers, rolling range/caps/truncation, rate limits, rotation/revocation, permission-loss disable, feed UI preview/create/rotate/revoke, audit and security tests. | C3, C4, C6 | Feed security tests (token leakage, 404 parity, spoofed range, revoked/stale, permission loss), ICS parse tests, cache/304 header tests, preview/visible-field tests, UI tests; works with no external provider. This completes a useful local-first release. |
| **C8 — Google connection/OAuth/vault foundation** | Decide/implement Google OAuth client config, PKCE/state/callback, vault reference storage, connection CRUD/status, disconnect, audit, consent UI; app-created secondary calendar creation/binding; no event sync yet. | C3, C7, approved Google scope/verification plan | Fake-provider OAuth/state/PKCE tests; no token/code in DB/log/audit/API; vault failure/cleanup tests; connection permission tests; live OAuth verification only in approved dedicated environment and recorded honestly. |
| **C9 — Google one-way outbound sync** | Durable outbox/worker/lease, mapping/idempotency, create/update/delete of single/all-day events on app-created secondary calendar, `sendUpdates=none`, retries/backoff/unknown reconciliation, quota handling, needs-reauth/disable, pause/disconnect, explicit mirror-removal action, sync status UI, fake-provider fault tests. | C8, C4 | All §7.6 rules applicable to one-way pass fake-provider tests (including crash/unknown/duplicate/lease/quota/revoked); manual sync and status UI; live verification documented if approved; recurring/attendee events excluded and tested as skipped. |
| **C10 — Google two-way single/all-day sync** | Incremental sync token/full-resync reconciliation, inbound updates/deletes, field ownership/conflict records and UI resolution, loop suppression, tombstone convergence, permission loss handling, circuit breakers, live-account verification plan. | C9 | Full §7.6 rule-12 fault-injection/contract tests; explicit conflict UI flow; no silent overwrite; reconciliation on `410`/restore/reconnect; live provider evidence recorded separately; recurring sync still out of scope. |
| **C11 — Native device calendar integration feasibility** | Decide native app distribution/privacy first; if approved, prototype EventKit (iOS) / CalendarContract (Android) plugin in existing Capacitor shell, permission/consent UX, one-way write subset vs full read/write, device tests. | C6, native-app product decision, physical device test plan | Feasibility report and explicit scope decision; no production promise until physical-device permission, privacy, conflict and app-store review pass. Apple/Google store compliance checked. |
| **C12 — Apple iCloud CalDAV feasibility spike** | Time-boxed investigation with real test accounts: app-specific password/authorization and MFA policy, discovery/sync-token/etag, event/all-day/recurrence/conflict behavior, rate limits, revocation, vault handling, client vs server role. | C1-C3, explicit product approval, test accounts | Written go/no-go with measured constraints and risks; no CalDAV implementation unless a later issue is approved. EventKit remains separate. |
| **C13 — Deferred extras (do not schedule yet)** | External invitations/iTIP, server-side reminder delivery, operational-overlay feeds, native event-as-availability, provider push webhooks, recurring provider sync, MCP/agent calendar tools, resource-context overlay. | Separate approved design per item | Each needs its own threat/privacy/consent review and tests; not implied by C0-C12. |

Dependency summary: C1 -> C2 -> C3 -> C4 -> C5 -> C6 -> C7; local-first
release = C0-C7. Google = C8 -> C9 -> C10. Apple device/CalDAV = C11/C12 only
after their own decisions. C13 items are deliberately outside the first
release.

## 11. Recorded product decisions and deferred capabilities

These recommended answers were recorded on 26 December 2026 as decision inputs
for C1–C10. They do not start implementation or add scope. Each item states the
decision and the issue gate where it applies. Any future expansion beyond these
answers needs a new decision.

1. **Private events on shared calendars — recorded 2026-12-26:** organizer and
   invited internal participants see details; other readers see only a busy
   block in the app; managers and admins get no backdoor; feeds omit private
   events completely. Gate: C3/C4 and C6 projection.
2. **Shared-calendar write policy — recorded 2026-12-26:** any member with
   `calendar.write` (Contributor or higher) can write events on organization and
   project calendars; Viewer stays read-only; personal calendars stay owner-only;
   no per-calendar access lists in the first release. Gate: C3/C4.
3. **Tombstone/conflict retention — recorded 2026-12-26:** use 30 days for
   cancelled events, revoked feed records and resolved conflicts. Keep sync
   mapping tombstones until both sides agree or the connection is removed, and
   for at least 30 days. Use named constants; legal can confirm later without
   changing this baseline. Gate: C2; review again before C9/C10.
4. **Feed publication scope and lifetime — recorded 2026-12-26:** publish native
   events only. Never include stored-private events or meeting URLs in the first
   release. Default fields are title, calendar name, UID, time, all-day flag,
   status and sequence; description, location and reminders require opt-in.
   Keep the rolling 30 days past and 366 days future window. Use one active token;
   rotation invalidates the old token at once, and adding fields rotates it
   automatically. A future policy that allows private events or meeting URLs
   needs a new decision. Gate: C7.
5. **Operational feeds — recorded 2026-12-26:** do not publish operational
   overlays in C1–C10. Keep them in the web app and API only. Any future overlay
   feed needs a separate privacy review and a fixed field allowlist. Gate:
   C5/C7.
6. **Google one-way vs two-way — recorded 2026-12-26:** approve C8 and C9 as
   one-way outbound sync only. Defer C10 two-way sync until C9 has passed
   fake-provider tests and live verification and two-way scope gets explicit
   approval. If C10 is approved, resolve conflicts at field level with "Keep
   StoryForge" or "Keep Google"; no silent overwrite. Use `calendar.app.created`
   only. Support outbound polling/manual sync first; no Google push webhook or
   "From URL" for local hosts. Name one owner for OAuth verification, legal
   review and public hosting decisions before C8. Gate: C8/C9; C10 separately.
7. **Native Apple app/EventKit — recorded 2026-12-26:** keep it out of C1–C10.
   Apple Calendar reads the subscription feed. If pursued later, start with
   one-way device write and physical-device tests. Gate: C11; not blocking
   C1–C10.
8. **Apple iCloud CalDAV — recorded 2026-12-26:** do not start it as part of
   C1–C10. Keep it as a separate funded C12 feasibility spike with real test
   accounts. Gate: C12; not blocking C1–C10.
9. **Reminder delivery — recorded 2026-12-26:** no server-side delivery in
   C1–C10. Store reminder offsets and export `VALARM` only; calendar clients
   show alarms. Email, push or in-app reminders need their own design and
   consent. Gate: C4/C7.
10. **Events as availability input — recorded 2026-12-26:** keep the non-goal.
    Native events never block resources or business hours. Operations
    availability remains the only availability source. Gate: C5.
11. **External invitations/RSVP — recorded 2026-12-26:** no external guests,
    email, iTIP/iMIP or RSVP in C1–C10. Shared events may store internal
    participant metadata only. Google calls must use `sendUpdates=none`. Gate:
    C4/C8–C10.
12. **Agent/MCP calendar access — recorded 2026-12-26:** no agent or MCP access
    in C1–C10. All calendar routes stay human-only. A future tool needs a
    separate least-privilege and privacy review for personal events. Gate:
    C3/C4.
13. **Mobile native projects — recorded 2026-12-26:** do not block C1–C10. C6
    delivers responsive web UI inside the existing shell only. Make no native
    device calendar claim until physical-device verification exists. Gate: C6.
14. **Project milestone/approval deadline/report schedule overlays — recorded
    2026-12-26:** do not invent dates. Do not add these overlays in C1–C10. Add
    a provider only after the owning module stores a real date. Gate: C5/C6.

These answers clear the product-decision gate for C1–C10 when the work is
scheduled; none of the issues has started. The local-first issues C1–C7 remain
the first planned set, and C8–C10 remain behind the Google gates above.

## 12. Issue acceptance-criteria traceability

| #1102 checklist item | Where addressed |
| --- | --- |
| Existing Operations calendar and related scheduling fully inventoried; reuse vs missing identified. | §2.1-§2.8 (models, routes, permissions, DST policy, resources/reservations, triggers, UI gaps and reuse/gaps table). |
| General events clearly distinguished from business availability, workflow triggers, commitments, reservations and business events. | §1, §3.2 rules 3-5, §5.1, §5.6 overlay table and explicit non-goals; ADR-1 rejected alternatives. |
| Ownership/source-of-truth prevents calendar views/edits bypassing owning module permissions/rules. | §3.2 ownership/write rules, §4.1-§4.2 permission/action rules, §5.6, delegated owner APIs, §9.4 item 2. |
| Personal/shared scope, visibility, lifecycle, recurrence, timezone/DST, actionable deep links specified. | §3.4, §3.5, §4.3, §4.4, §5.1-§5.3, §5.6, §6.3. |
| Unified query/API, filtering, performance, org isolation, RBAC, audit, accessibility specified. | §3.5-§3.6, §4.1-§4.5, §6.6, §8 threat rows, §9 contract assertions. |
| `.ics` export and read-only subscription design address consent, feed security, revocation, refresh, privacy, mobile compatibility. | §7.1-§7.2, §7.4-§7.5, §8, §6.4; mobile limitations in §6.5/§7.4 and §11. |
| Google and Apple options/limitations evaluated; two-way sync correctness/security specified before provider code. | §7.3-§7.7 (Google OAuth scope/sync/push/import/From URL constraints; Apple EventKit/subscription/CalDAV split; 12 sync rules; staged path). |
| Useful local-first release possible without external provider connections. | §1, §7.2, §7.7 stage 1, §10 C0-C7 and local-first release definition; no OAuth/native credentials needed. |
| Phased plan and independently reviewable follow-up issues included. | §10 C0-C13 with dependencies and exit criteria; §11 recorded decisions and gates. |
| No broad implementation or duplicate calendar subsystem introduced by spike. | This document plus `docs/README.md` link only; no code/schema/permissions/routes/tests/UI changed; no duplicate operational engine or copied data proposed. |

## 13. Sources reviewed

Repository sources and documentation (accessed 25 Dec 2026):

- Operations models/services/store/routes/tests: `dotnet/src/StoryForge.Operations/OperationsCalendarModels.cs`,
  `OperationsCalendarResolver.cs`, `OperationsCalendarTimeZones.cs`,
  `OperationsStore.Calendars.cs`, `OperationsEndpoints.Calendars.cs`,
  `OperationsModels.cs`, `OperationsWorkModels.cs`, `OperationsResourceModels.cs`,
  `Rules.cs`, `BusinessEvents.cs`, `OperationsStore.Schema.cs`,
  `OperationsStore.Triggers*`, `OperationsAuditEvents.cs`, and related
  `tests/` coverage.
- Existing design/security/backup docs: `docs/design/business-operations-layer.md`
  (§§4.4, 8.1 and external calendar sync exclusion),
  `docs/design/business-operations-phase0-decisions.md` (Phases 4-7),
  `docs/design/organization-rbac.md`, `docs/design/security-audit.md`,
  `docs/design/document-reporting-services.md`, `docs/design/provider-credentials.md`,
  `docs/design/deployment-topologies.md`, `docs/reports/full-instance-backup.md`,
  `docs/research/mobile-shell-device-verification.md`,
  `docs/reports/accessibility-verification.md`.
- Host/UI/security references: `Projects/ProjectModels.cs`,
  `Workflows/Runs/WorkflowRunRecords.cs`, `Security/RbacCatalog.cs`,
  `RbacAuthorization.cs`, `Web/Operations/OperationsEndpointSupport.cs`,
  `Web/Settings/FullInstanceBackupService.cs`, `RbacEndpoints.Lifecycle.cs`,
  `ui/src/components/Layout.tsx`, `ui/src/App.tsx`, Operations pages,
  `ui/native/capacitor-native/`, `tests/unit/test_docs_and_compatibility.py`,
  `tests/unit/test_provenance.py`.

External official references (accessed 25 Dec 2026):

- Google Calendar API authorization/scopes: https://developers.google.com/workspace/calendar/api/auth
- Google Calendar API calendars.insert: https://developers.google.com/workspace/calendar/api/v3/reference/calendars/insert
- Google Calendar API events.insert: https://developers.google.com/workspace/calendar/api/v3/reference/events/insert
- Google Calendar API events.import: https://developers.google.com/workspace/calendar/api/v3/reference/events/import
- Google Calendar sync guide: https://developers.google.com/workspace/calendar/api/guides/sync
- Google Calendar errors (410 fullSyncRequired): https://developers.google.com/workspace/calendar/api/guides/errors
- Google Calendar push notifications: https://developers.google.com/workspace/calendar/api/guides/push
- Google Calendar attendee invitations: https://developers.google.com/workspace/calendar/api/concepts/inviting-attendees-to-events
- Google Calendar API quotas: https://developers.google.com/workspace/calendar/api/guides/quota
- Google Calendar add from URL / get calendar address: https://support.google.com/calendar/answer/37100 and https://support.google.com/calendar/answer/37083
- Apple EventKit event-store access: https://developer.apple.com/documentation/EventKit/accessing-the-event-store
- Apple TN3152 calendar access levels: https://developer.apple.com/documentation/technotes/tn3152-migrating-to-the-latest-calendar-access-levels
- Apple Calendar subscription on iPhone/iPad: https://support.apple.com/en-us/102301
- Apple Calendar add subscription on Mac: https://support.apple.com/guide/calendar/add-calendars-and-calendar-accounts-icl4308d6701/mac
- Apple iCloud third-party app access: https://support.apple.com/en-us/102654
- Apple app-specific passwords: https://support.apple.com/en-us/121539
- Apple device-management CalDAV payload reference: https://developer.apple.com/documentation/devicemanagement/caldav
- RFC 5545 iCalendar: https://www.rfc-editor.org/info/rfc5545
- RFC 4791 CalDAV: https://www.rfc-editor.org/rfc/rfc4791.html
- RFC 9073 Event Publishing Extensions to iCalendar (includes URI/security considerations): https://www.ietf.org/rfc/rfc9073.html

No live Google OAuth, Google API, iCloud CalDAV or physical mobile-device test was
run for this spike; external-provider and device behavior remains future
verification as stated in §7 and §10.

<!-- END OF DOCUMENT -->
