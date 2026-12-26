# No-paid-dependency feature opportunities — December 2026

Date: 2026-12-26

Baseline: `origin/main` at `f8c78d8`.

Related reports:
[Evaluation remediation](evaluation-remediation-2026-12.md),
[Full-platform valuation revision 4](storyforge-full-platform-valuation-2026-12-25.md),
[Platform calendar interoperability verification](platform-calendar-interoperability-verification.md) and
[External-dependency backlog](../backlog/README.md).

Scope: evidence-driven candidate evaluation and a ranked backlog. No broad
feature implementation was started. New issues are proposals for review and
approval, not completion claims. External acceptance items stay in the external
backlog and are not closed.

## 1. Method and cost classification

Each candidate was checked against current code, tests, designs and issues at
`f8c78d8`. Repository evidence outweighs design text. Estimates are planning
ranges in productive person-months (PM), not commitments.

| Classification | Meaning |
| --- | --- |
| **No paid dependency** | Runs locally with existing dependencies; no paid service, subscription or new infrastructure is required. |
| **Optional free external dependency** | Local-first core works without it; an optional provider uses a free account/developer tier or customer-operated service. |
| **Paid external dependency** | A provider or subscription may charge the operator or customer; the feature must not require it for core use. |
| **External verification required** | Code can be built and tested locally, but claiming production acceptance needs live credentials, external accounts, devices or independent review. |

## 2. Candidate analysis

### 2.1 Generic inbound and outbound webhooks

**Existing reuse**

- Operations already has host-owned integration connections and grants,
  inbound endpoints with HMAC verification/rate/replay/dedupe, receipts, an
  action outbox, retries, unknown-outcome work items and mandatory audit in
  `dotnet/src/StoryForge.Operations/OperationsStore.Integrations*.cs`,
  `OperationsIntegrationService.cs`, `OperationsIntegrationAdapters.cs` and
  `OperationsEndpoints.Integrations*.cs`.
- Outbound `webhook`/`signed_webhook` adapters use
  `X-StoryForge-Timestamp`, `X-StoryForge-Signature` and idempotency headers.
  `WebhookDestinationPolicy.cs` blocks private/non-public addresses and refuses
  redirects.
- Operations rules can emit `notification.requested`, queue `webhook.post` and
  request workflow runs through the existing host bridge.

**Gaps**

- No organization/project event subscriptions, generic event catalogue,
  subscription management, delivery-history UI/API or direct inbound-to-workflow
  input mapping. An inbound event reaches a workflow only indirectly through an
  Operations rule.
- Operations secrets use `HostIntegrationSecretResolver` environment variables;
  the managed runtime vault is not wired for them.
- Public outbound webhooks remain explicitly deferred; no secret rotation API/UI
  or live external receiver evidence exists.

**Recommendation:** create one design spike, #1129, after #1128 wires secrets to
the managed vault. Reuse the Operations adapter/outbox/SSRF/audit boundary; do
not add webhook code inside individual workflow packages.

- Dependency class: **No paid dependency** (optional external receiver URL is
  customer-operated; external delivery evidence needs a receiver but no paid
  service).
- Estimate: 1–2 PM spike; estimated MVP implementation after design 4–8 PM.

### 2.2 Generic database connectivity

**Existing reuse**

- Host modules use SQLite with parameterized commands, migrations, transactions
  and single-writer locks. Organization scoping, RBAC, audit, managed vault,
  idempotency and bounded output patterns already exist.
- Reporting already demonstrates allowlisted data providers with no SQL from
  templates.

**Gaps**

- No business database connector abstraction, saved-query model or PostgreSQL/
  SQL Server client code exists.
- Arbitrary database access would create a major security boundary: credentials,
  network egress, schema/data exposure, query limits, timeouts, audit and
  read-only enforcement must be designed first.

**Recommendation:** create design spike #1134. Start with saved read-only
parameterized queries or allowlisted templates and a SQLite slice; add
PostgreSQL and SQL Server adapters only after the boundary is approved.

- Dependency class: **No paid dependency** for the connector code and SQLite;
  PostgreSQL is optional/self-hosted; SQL Server production licensing is a
  customer cost (Express/Developer limits are not production-equivalent).
- Estimate: 1–2 PM spike; estimated read-only SQLite implementation 3–6 PM;
  each additional adapter 2–4 PM.

### 2.3 Unified calendar

**Existing reuse — already implemented**

- C1–C10 are implemented and closed (#1102, #1104–#1113): `StoryForge.Calendar`,
  `calendar.db`, RBAC/audit, native calendar/event API, read-only operational
  overlay providers, the Calendar page, `.ics` export, capability-URL feeds,
  Google OAuth, outbound sync and gated two-way sync.
- The host-managed vault adapter (`RuntimeCalendarSecretVault.cs`) and the
  runtime admin-only calendar secret routes were added in `f8c78d8`.
- Existing overlays cover commitments, work items, standalone decisions,
  reservations and automation triggers.

**Gaps**

- Project milestones, workflow approval deadlines, deliverable due dates and
  report schedules do not exist in the owning modules; the calendar must not
  invent dates or create a second scheduler.
- `CalendarGoogleOptions` has no documented CLI/appsettings binder; Google and
  two-way sync are disabled by default.
- Live Google OAuth/sync, manual feed-subscriber import and browser visual
  review are unverified. C11–C13 (native device calendar feasibility, Apple
  CalDAV feasibility and deferred extras) remain proposals.

**Recommendations:** do not rebuild C1–C10. Create #1132 for host configuration
of the existing Google options and #1131 for a design spike on dated source
records in the owning modules. Record live acceptance in the external backlog.

- Dependency class: local features **No paid dependency**; Google path
  **Optional free external dependency** (Google Cloud/OAuth account; consent and
  verification review may apply); live acceptance **External verification
  required**.
- Estimate: #1132 0.5–1.5 PM; #1131 1–2 PM spike.

### 2.4 Reporting improvements

**Existing reuse**

- `StoryForge.Reporting` already has versioned definitions/templates, allowlisted
  project and Operations data providers, preview, durable generation jobs with
  snapshots, idempotency, leases, cancellation, refresh/regenerate, lineage,
  XLSX/DOCX/PDF renderers, audit outbox, organization documents, reporting UI and
  local download routes.
- Operations has time triggers, rules and a workflow-run bridge. A generation
  worker already runs in `WebCommand.cs`.

**Gaps**

- Generation is on demand only: no schedule, workflow-triggered generation,
  Operations rule action or report-generation workflow step. Snapshot cleanup is
  manual; external delivery is not built.

**Recommendation:** create design spike #1130 to choose one trigger boundary
(Operations rule action, workflow step or both) and reuse the existing reporting
worker, snapshots, lineage and local artifact/document delivery. Do not rebuild
renderers or add a second scheduler.

- Dependency class: **No paid dependency**; local delivery first. External
  delivery is out of scope for this recommendation.
- Estimate: 0.5–1 PM spike; estimated implementation after design 2.5–5 PM.

### 2.5 Email integration foundation

**Existing reuse**

- No email provider adapter exists. The reusable pieces are the host-owned
  OAuth/PKCE connection lifecycle (calendar), managed runtime vault secret
  references, durable workflow approvals, Operations outbox/idempotency/audit/RBAC
  and organization/project scoping.

**Gaps and decisions**

- Provider choice (Gmail API, Microsoft Graph/Outlook or operator-run
  SMTP/IMAP), consent/scopes, token refresh/revocation, business-record
  associations, attachment/body retention, workflow-generated drafts, mandatory
  human approval before send, incoming processing, email-triggered workflows and
  auditable delivery are unresolved.
- Email providers are systems of record; StoryForge should store context and
  orchestration, not replace a mailbox.

**Recommendation:** create separate design spike #1133. No implementation issue
until provider, privacy and approval decisions are approved.

- Dependency class: **Optional free external dependency** for local SMTP/IMAP or
  free developer tiers; **Paid external dependency** may apply for Workspace/M365
  or production provider access; **External verification required** for live
  sending/receiving, app verification and admin consent.
- Estimate: 1.5–3 PM spike; first-provider implementation roughly 6–12+ PM before
  scope approval.

### 2.6 Additional opportunities found in the repository

- **Operations integration/webhook secrets to managed vault (#1128):** the
  calendar path proves the pattern; env-only Operations secrets are a security
  and consistency gap. Highest value per unit effort. **No paid dependency;**
  0.5–1.5 PM implementation.
- **Calendar Google configuration (#1132):** implemented code is disabled and
  has no operator binder; adding documented fail-closed configuration is small
  and increases usable completeness. **Optional free external dependency** for
  live Google acceptance; 0.5–1.5 PM.
- **Dated source records (#1131):** the calendar UI already renders overlays,
  but milestones/approval deadlines/report schedules lack source dates. Design in
  the owning modules first; do not treat created/updated timestamps as deadlines.
  **No paid dependency;** 1–2 PM spike.
- **Reusable API adapter or generic HTTP workflow step:** the webhook/Operations
  design should settle host-mediated outbound HTTP boundaries first. Creating a
  separate generic API step now would risk duplicating SSRF, vault, retry and
  audit logic. Not recommended as a separate issue yet.
- **Report local delivery/retention:** existing local download and lineage work;
  extend them through #1130 rather than building a new document service.
- **Application OpenAPI contract coverage (#1135):** `openapi.app.json` covers
  native calendar/event and reporting routes but not the calendar feed,
  connection and sync routes mapped in the host; adding them improves generated
  clients and drift verification. **No paid dependency;** 0.5–1.5 PM. Related to
  the calendar host split #1125 and platform calendar verification report.

## 3. Ranked recommendations

Ranking weighs business value, product completeness, buyer value, effort,
architectural reuse, security/operational risk, external dependency and
independent verifiability. Maintainability issues #1124–#1127 are separate
prerequisites tracked in the remediation report.

| Rank | Recommendation | Issue | Value / outcome | Effort | Reuse | Risk and dependency | Independent verification |
| ---: | --- | --- | --- | --- | --- | --- | --- |
| 1 | Wire Operations integration/webhook secrets to the managed runtime vault | #1128 | Removes env-only secrets for inbound/outbound webhooks; raises security consistency and is a prerequisite for generic webhooks. | 0.5–1.5 PM | Calendar managed-vault adapter/runtime routes, Operations connection model. | Medium security boundary; **No paid dependency**. Preserve compatibility with an explicit migration path. | Python/C# vault round-trip, unavailable/corrupt fail-closed, no-plaintext, org scope, audit and integration route tests. |
| 2 | Design scheduled/workflow/Operations-triggered report generation | #1130 | Turns existing reporting jobs into repeatable business automation without external delivery; high product completeness. | 0.5–1 PM spike (2.5–5 PM implementation estimated after design) | Reporting worker/snapshots/lineage/local documents, Operations triggers/rules, workflow steps. | Medium design risk; **No paid dependency**. Avoid duplicate scheduler and permission bypass. | Design decisions and follow-up issues; later implementation tests for idempotency, retries, permissions, audit, retention and local download. |
| 3 | Design generic platform webhook capability | #1129 | Reusable inbound triggers and outbound subscriptions for workflows and Operations; avoids package-specific duplicate code. | 1–2 PM spike (4–8 PM MVP after design) | Operations inbound/outbox/HMAC/SSRF/audit patterns, managed vault after #1128. | Higher security/design risk; **No paid dependency**; optional customer receiver URL. | Design record/threat model and split follow-up issues; later signed/replay/dedupe/retry/audit tests. |
| 4 | Expose Google Calendar enablement and two-way sync through host configuration | #1132 | Makes already implemented optional Google path operable by a host without code changes; keeps defaults safe. | 0.5–1.5 PM | `CalendarGoogleOptions`, host composition, managed-vault runtime adapter, verification report. | Low-medium config risk; **Optional free external dependency** for live OAuth; **External verification required** for live acceptance. | Config binding/default/invalid-value tests, fail-closed errors, no-secret tests, docs; live Google remains separate external evidence. |
| 5 | Add calendar feed/connection/sync routes to the application OpenAPI contract | #1135 | Aligns generated clients, contract tests and docs with host-mapped calendar routes; closes a contract completeness gap. | 0.5–1.5 PM | Existing OpenAPI export/drift gates, generated contract artifacts, host route mappings. | Low-medium compatibility risk; **No paid dependency**. No route/RBAC behavior changes. | OpenAPI drift and C#/UI contract checks, path-set contract tests, schema redaction review. |
| 6 | Design dated source records for project milestones, approval deadlines and scheduled deliverables | #1131 | Completes unified calendar's actionable overlay scope while preserving owning modules as source of truth. | 1–2 PM spike | Platform calendar providers/UI, Conductor project/run models, workflow approvals, reporting schedules. | Medium cross-module/migration risk; **No paid dependency**. Must not create a second scheduler. | Design record maps fields/APIs/migrations; follow-up issues split by owning module; later calendar overlay tests. |
| 7 | Design email integration foundation | #1133 | Opens audited email context and workflow orchestration while keeping mailbox as system of record. | 1.5–3 PM spike (6–12+ PM implementation before scope approval) | Calendar OAuth/PKCE/vault pattern, workflow approvals, Operations outbox/audit/RBAC. | High privacy/security/provider risk; **Optional free external dependency** to **Paid external dependency** depending on provider; **External verification required**. | Design provider/cost/privacy/approval decisions and split issues; no live send claim without external evidence. |
| 8 | Design read-only database connectivity adapters | #1134 | Adds reusable read-only business data access with SQLite first, then PostgreSQL/SQL Server. | 1–2 PM spike (3–6 PM SQLite; 2–4 PM per extra adapter) | Organization credentials/vault, RBAC/audit, bounded providers, workflow step boundaries. | High security/SSRF/schema risk; **No paid dependency** for SQLite/PostgreSQL; SQL Server production licensing is customer-paid; optional external DB. | Design threat/query model and split issues; later read-only, parameterization, limits, cancellation, secret and audit tests. |

## 4. Created GitHub issues

All are open, appropriately sized and not duplicates of #641 or the
external-dependency register. The new externally blocked calendar acceptance
item is recorded in `docs/backlog/README.md` instead of creating an issue that
cannot be completed from the repository.

| Issue | Title | Class | Effort |
| --- | --- | --- | ---: |
| [#1124](https://github.com/schbubba/StoryForge/issues/1124) | Split calendar store event and sync partials | Maintainability | 1.0–1.5 PM |
| [#1125](https://github.com/schbubba/StoryForge/issues/1125) | Split calendar host endpoints and sync worker | Maintainability | 2.0–3.0 PM |
| [#1126](https://github.com/schbubba/StoryForge/issues/1126) | Split calendar UI modules and OperationDetailPage overlay | Maintainability | 1.5–2.5 PM |
| [#1127](https://github.com/schbubba/StoryForge/issues/1127) | Extract helper functions in live_provider_acceptance and verify_connection | Maintainability | 0.25–0.5 PM |
| [#1128](https://github.com/schbubba/StoryForge/issues/1128) | Wire Operations integration secrets to the managed runtime vault | No paid dependency | 0.5–1.5 PM |
| [#1129](https://github.com/schbubba/StoryForge/issues/1129) | Design generic platform webhook capability | No paid dependency; optional external receiver | 1–2 PM |
| [#1130](https://github.com/schbubba/StoryForge/issues/1130) | Design scheduled and workflow/Operations-triggered report generation | No paid dependency | 0.5–1 PM |
| [#1131](https://github.com/schbubba/StoryForge/issues/1131) | Design dated source records for milestones, approval deadlines and scheduled deliverables | No paid dependency | 1–2 PM |
| [#1132](https://github.com/schbubba/StoryForge/issues/1132) | Expose Google Calendar enablement and two-way sync through host configuration | No paid dependency; optional free Google; external verification | 0.5–1.5 PM |
| [#1133](https://github.com/schbubba/StoryForge/issues/1133) | Design email integration foundation | Optional free/paid provider; external verification | 1.5–3 PM |
| [#1134](https://github.com/schbubba/StoryForge/issues/1134) | Design read-only database connectivity adapters | No paid dependency; optional customer DB/SQL Server licence | 1–2 PM |
| [#1135](https://github.com/schbubba/StoryForge/issues/1135) | Add calendar feed, connection and sync routes to the application OpenAPI contract | No paid dependency | 0.5–1.5 PM |

## 5. Recommended next implementation batch

For review and approval before implementation begins:

1. Start #1128 (managed vault for Operations secrets), because it is small,
   security-relevant and unblocks #1129.
2. Start the calendar maintainability splits in order #1125, #1124, #1126 and
   #1127 after or alongside #1128; they reduce risk before new calendar or
   webhook features touch those modules.
3. Approve #1130 and #1129 design spikes next; implement only after their
   decisions are recorded.
4. Approve #1132 and #1135 as small operator/contract-readiness follow-ups;
   record live Google acceptance separately.
5. Keep #1131, #1133 and #1134 as design spikes until product scope and security
   decisions are approved. No paid dependency should be introduced for core
   functionality.
