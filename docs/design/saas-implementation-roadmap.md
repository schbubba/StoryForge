# CronusFlow SaaS implementation roadmap

Status: **planning and design record for issue #1290, updated 2027-01-02.**
Written against `main` at `bad348b5`. Planning only. This document does not
create implementation branches, code, schemas or dependencies. The owner
approved and created the Phase 1 and Phase 2 backlog issues on 2027-01-01 and
the Phase 4 backlog issues on 2027-01-02; see the
[Phase 1 and Phase 2 SaaS issue map](saas-phase1-phase2-issue-map.md) and
[Phase 4 SaaS issue map](saas-phase4-issue-map.md).
Follow-on issues for other phases remain proposed and require separate owner
approval. Phase 9 was added on 2027-01-02 to hold the AWS/Azure-gated
acceptance moved from closed Phase 1 issues #1359 and #1360.

Implementation status (2027-01-02): the Phase 1 implementation issues are
closed, with #1359 and #1360 closed as deferred to Phase 9; the Phase 2 issues
are closed after implementation; the Phase 3 data-plane implementation and
acceptance record (#1471–#1491) is complete. Phase 4 backlog issues are created
and tracked in #1511; implementation has not started. See the
[Phase 1/2 issue map](saas-phase1-phase2-issue-map.md),
[Phase 2 acceptance evidence](../reports/saas-phase2-acceptance-evidence-2027-01-02.md),
[Phase 3 acceptance evidence](../reports/saas-phase3-acceptance-evidence-2027-01-02.md)
and [Phase 4 issue map](saas-phase4-issue-map.md).
This roadmap remains the planning record; Phase 9 stays blocked and hosted
traffic, billing and pooled routes stay disabled.

Labels: **Existing** (present now, source named), **Proposed** (not built),
**Decision** (recommended), **Deferred** (outside the minimum SaaS release;
includes optional enterprise enhancements and future possibilities until
separately approved).

Related documents:
[SaaS architecture](saas-architecture.md) (executive summary),
[SaaS domain model](saas-domain-model.md),
[SaaS security model](saas-security-model.md),
[SaaS commercial model](saas-commercial-model.md),
[deployment topologies](deployment-topologies.md),
[CronusFlow.Data and EF Core](cronusflow-data-ef-core.md),
[shared database boundaries](cronusflow-data-shared-databases.md),
[security audit](security-audit.md),
[provider credentials](provider-credentials.md),
[full-instance backup](../reports/full-instance-backup.md),
[install and upgrade](../install-and-upgrade.md),
[support model](../support.md),
[compatibility policy](../compatibility.md).

## 1. Summary and estimate basis

### 1.1 Minimum commercially viable path

Phases 0–6, the Phase 8 launch gates and the final Phase 9 cloud-account gate
produce the pooled hosted minimum commercially viable SaaS release (MVSR)
described in [saas-architecture.md](saas-architecture.md) §1.3. Phase 9 is
part of the SaaS implementation and the final gate for pooled hosted
enablement; it holds the managed RDS/PITR and enablement acceptance moved from
closed issues #1359 and #1360. If the approved cloud account and budget are
not available, Phase 9 stays blocked and pooled hosted routes stay disabled;
self-hosted remains unchanged. Phase 7 contains optional enterprise
capabilities. A narrower, earlier **dedicated hosted pilot** track is an
optional risk-reduction path (§12).

### 1.2 Estimate assumptions and confidence

These are planning ranges in **productive person-months (PM)**: 160 hours of
useful engineering, QA, review and documentation work. They are not
commitments and have **Low-to-Medium confidence**.

Basis:

- Repository size and complexity observed at `bad348b5`: about 388,200 lines
  of handwritten production code, 25 .NET projects and 11 Data projects,
  12 host SQLite stores plus the Python runtime database `inference.db` and the
vault, 466 application
  API paths, 3,857 primary tests and 25 browser E2E tests across 17 CI checks.
  An earlier replacement-cost baseline was 194 productive PM with an effective
  loaded cost of $20,000 per productive PM; a separate coarse sensitivity line
  estimated full enterprise requirements (SSO/SAML, SCIM, SOC 2 Type II,
  multi-tenant cloud) as a separate 20–40 PM program. That sensitivity line
  predates this design; this roadmap's larger range reflects the actual work
  found in this repository (multi-host state, raw stores, RLS proof, billing
  and operations).
- Phases reuse existing module architecture, RBAC, audit, vault references,
  runtime and workflow code rather than rewriting the product.
- Ranges assume a small experienced team (2–4 engineers plus part-time
  architecture/security/QA/design) and normal review cycles. A single engineer
  doing all work in parallel would extend calendar duration significantly;
  AI assistance with strong human review may reduce effort by 15%–30%
  (valuation §3.4 sensitivity), but is not assumed in the ranges.
- Ranges exclude cloud infrastructure, provider usage, independent
  penetration test/audit fees, legal fees, code-signing certificates, sales
  and marketing, support staffing and working capital. Those are listed as
  external dependencies and launch costs.
- Phase estimates overlap in calendar time where dependencies allow; do not
  sum durations linearly.

### 1.3 Roadmap at a glance

| Phase | Outcome | Effort range (productive PM) | Confidence | Depends on |
|---|---|---:|---|---|
| 0 | Architecture validation, spikes, decisions and acceptance evidence | 1.5–2.5 | Medium | — |
| 1 | Platform control plane and customer/account/tenant domain | 4–6 | Medium | 0 |
| 2 | Hosted identity, authorization separation and tenant resolution | 5–8 | Low–Medium | 0, 1 |
| 3 | Multi-tenant data plane, RLS, storage, secrets and shared state | 16–24 | Low | 0, 1, 2 |
| 4 | Hosted runtime, public ingress, operations and DR | 8–12 | Low–Medium | 0, 3 |
| 5 | Commercial subscriptions, entitlements, metering and billing | 6–9 | Medium | 1, 3 |
| 6 | Customer onboarding, admin, support consent and export/delivery UI | 5–8 | Medium | 1, 2, 3, 5 |
| 7 | Optional enterprise enhancements (SSO/SAML, SCIM, SIEM, dedicated tiers/keys) | 10–16 | Low–Medium | 2, 3, 4, 5 |
| 8 | Security verification, DR proof, launch gates and GA readiness | 3–5 (+ external costs) | Low–Medium | 0–6 |
| 9 | Cloud-account-gated proof: managed SQL Server/RDS, PITR/restore, deletion reapply and pooled enablement gate | ≈0.05–0.1 PM (1–2 person-days; + approved cloud costs) | Low | 1, 3, 4, 8 and an approved AWS/Azure account |
| **MVSR (0–6 + 8 + 9 when cloud account exists)** | **Pooled hosted commercial service meeting launch gates; Phase 9 gates pooled hosted enablement** | **48.5–74.5 + 1–2 person-days (+ external)** | **Low–Medium** | |
| Optional dedicated pilot track | Early paid single-tenant hosted offer using current package | 8–14 incremental over phases 1–2 + partial 4 | Low–Medium | 0–2 |

Phase 9 is part of the SaaS implementation and the final cloud-account gate
for pooled hosted enablement, not post-launch work. It is listed last because
it needs an approved AWS/Azure account, budget and credentials. It holds the
acceptance moved out of closed Phase 1 issues #1359 and #1360. While Phase 9
is blocked, pooled hosted routes remain disabled and self-hosted SQLite
remains unchanged.

If Phase 3 reveals that raw `app.db`/`runs.db` or module SQL Server parity
(or PostgreSQL option parity) needs a larger boundary refactor, add 6–12 PM
and re-plan; this is the largest uncertainty in the roadmap.

### 1.4 Phase conventions

Each phase lists objectives, existing components to reuse, new components,
database/API/UI changes, security implications, tests and acceptance criteria,
external dependencies, risks and effort assumptions. A phase is complete only
when its acceptance criteria have observed evidence (tests, drill output,
review records), not when code is written.

## 2. Phase 0 — Architecture validation and decisions

**Objectives:** validate the riskiest assumptions with small prototypes and
written decisions before building the control plane.

**Existing components to reuse:** module schema initializer/validator
(`CronusFlowSchema.cs`), optional PostgreSQL host-store provider runner
(`CronusFlowPostgreSqlSchemaRunner.cs`), SQL Server read-only database
adapter (`SqlServerDatabaseAdapter.cs`), full-instance backup/restore
validation, audit chain, organization RBAC tests, architecture boundary tests
(`ArchitectureBoundaryTests`), CI pipeline.

**New components (prototype/spike only, not production):** none required in
the product; throwaway benchmarks and proof branches are allowed only under
separate approved investigation issues. This design creates none.

**Database/API/UI changes:** none.

**Security implications:** confirms which isolation model and identity
provider are feasible; updates the threat model with findings; confirms
secrets/KMS approach.

**Tests and acceptance criteria:**

1. Documented decision on hosting provider, managed SQL Server (default) or
   PostgreSQL option with object storage, secret manager/KMS, billing provider
   boundary, identity provider, region and data-residency direction; identity,
   billing, account, cost, security, legal and support outcomes are recorded
   in the decision log.
2. SQL Server viability report for at least one EF module store: model
   creation, schema validation, triggers, filtered indexes, CHECK
   constraints, collation, RLS security policy with non-owner application
   role and session-context reset, concurrent connections, and a live test
   plan. Include the PostgreSQL option parity gap (existing runner
   `CronusFlowPostgreSqlSchemaRunner.cs`; default CI skips live PostgreSQL:
   `PersistenceTestSupport.cs:176`) and confirm SQLite remains the self-hosted
   and single-tenant or dedicated option. The 2026-12-31 local Organization
   module proof recorded 46 passing checks and bounded blockers in the
   [SQL Server EF module viability report](../reports/sql-server-ef-module-viability-2026-12-31.md)
   (#1299). The local Organization stress proof (#1325,
   [report](../reports/sql-server-rls-stress-proof-2027-01-01.md)) passed on
   2027-01-01; it is not managed RDS evidence. The #1298 local raw-store slice
   proof recorded 45 PASS, 0 FAIL, 1 BLOCKED (key-width blocker) with
   conditional GO for the local isolation pattern and NO-GO for pooled hosted
   enablement ([report](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md)).
   The #1315 Organization collation audit records explicit `BIN2` rules and
   passing SQL Server/SQLite/architecture tests
   ([audit](organization-sqlserver-collation-audit.md)); the raw-store
   collation gap remains. The managed RDS target proof (#1323) remains blocked
   until an approved cloud account and budget are recorded; its remaining
   acceptance moved to Phase 9
   ([status report](../reports/managed-rds-sql-server-proof-status-2027-01-01.md)),
   and PostgreSQL is explicitly deferred under `P0-PG-1` (#1326).
3. Inventory and design decision for raw `app.db` and `runs.db` hosting
   boundary (do not split them without an approved boundary decision;
   D-SHARED-1, D-SHARED-2).
4. Cost model for per-tenant compute, database, storage, AI/provider usage
   and support; unit-economics assumptions recorded. **Recorded 2027-01-01:**
   `P0-COST-1` (#1303) records the hosted cost model and break-even scenarios;
   `P0-COM-1` approves packaging/provider-key/grace policy. Numeric prices,
   trial length, limits and overage rates remain `P0-COM-2` deferred until the
   named owner approves values.
5. Approved threat model, no-go criteria, legal/licence/terms scope and
   support staffing assumptions. **Recorded 2027-01-01:** T17–T22 and pooled
   no-go criteria under `P0-SEC-1`, legal/licence scope under `P0-LEGAL-1`,
   and support/SLA planning assumptions under `P0-SUPPORT-1`; controls,
   staffing and counsel clearance remain launch gates, not completed facts.
6. Backup/PITR and tenant export/deletion design validated with a paper
   walkthrough or restore drill using existing full-instance tooling.
   **Recorded 2027-01-01:** deletion cooling-off/evidence under `P0-DEL-1`
   (#1328); diagnostic/operational retention and project archive scope under
   `P0-RAW-2` and `P0-RAW-3` (#1306/#1304); backup/recovery under `P0-RAW-4`
   (#1305) with local validation evidence in the
   [backup validation report](../reports/backup-recovery-export-deletion-validation-2027-01-01.md).
   Hosted `.sfexport`/`DeletionJob` lifecycle implementation is in `main`
   (#1353–#1358); managed RDS PITR restore acceptance moved to Phase 9
   (#1359/#1360 closed as deferred).

**External dependencies:** cloud accounts/credits, billing/identity vendor
evaluation, legal review initiation, security advisor availability.

**Risks:** analysis paralysis; provider lock-in; discovering a blocker late
(raw stores, runtime state). Mitigate with time-boxed spikes and explicit
go/no-go at the end of the phase.

**Effort estimate:** **1.5–2.5 PM**, 2–4 calendar weeks for an architect plus
one engineer part-time. Assumes existing documentation and code are accurate
enough; **Medium confidence**.

## 3. Phase 1 — Control plane and tenant domain

**Backlog issues:** [Phase 1 tracker #1380](https://github.com/schbubba/CronusFlow/issues/1380)
and the [Phase 1 and Phase 2 SaaS issue map](saas-phase1-phase2-issue-map.md).

**Cloud-gate status (2027-01-02):** remaining AWS/Azure-gated acceptance from
`P1RAW-17` (#1359) and `P1RAW-18` (#1360) moved to Phase 9; both issues are
closed as deferred, not complete.

**Objectives:** build the hosted control plane and tenant/account domain with
lifecycle and provisioning foundations, without customer billing or hosted
traffic.

**Existing components to reuse:** `CronusFlow.Data` module pattern,
model-based schema initialization, EF-free contract style, organization
registry bridge/outbox (`OrganizationSecurityBridge.cs`), organization
creation and RBAC in `RbacEndpoints.Organizations.cs` /
`SecurityStore.Rbac*.cs`, audit service, module transaction patterns.

**New components:** `CronusFlow.Platform` and `CronusFlow.Platform.Data`
(operators, platform roles, `CustomerAccount`, `AccountMember`,
`AccountRoleAssignment`, `AccountOrganization`, `ProvisioningJob`,
`TenantLifecycleEvent`, `SupportAccessGrant`, `DataExportJob`, `DeletionJob`,
`DataRegion`), durable job runner/queue abstraction suitable for hosted
multi-instance use, operator
authentication bootstrap (initially admin/CLI or SSO-ready), tenant
provisioning API/contracts, module provisioning/purge hooks.

**Database/API/UI changes:**

- New control-plane database/schema with model-based descriptors, EF schema
  configurations, foreign keys/checks/partial unique indexes.
- Additive platform API for account/organization management, provisioning
  jobs, lifecycle state and health; no public customer UI yet (minimal
  operator CLI/API is enough for this phase).
- No customer business tables change ownership. Module purge/provisioning
  contracts are additive and module-owned.
- Self-hosted boot remains unchanged; hosted build starts without exposing
  shared `org_local` data.

**Security implications:** preserve platform/customer separation from day one;
platform operators have no organization RBAC rows; every lifecycle change
writes mandatory audit; provisioning is idempotent and cannot run under an
ambient tenant scope; tenant context fields are designed for Phase 2/3.

**Tests and acceptance criteria:**

1. Unit/repository tests for account, membership, account-organization link,
   role, lifecycle and provisioning state machines, including concurrency
   (`row_version`) and partial unique index behavior.
2. Idempotent provisioning tests: duplicate request, crash at each step,
   retry succeeds without duplicate organizations/memberships.
3. Lifecycle tests: disable/enable/suspend/resume/terminate transitions,
   invalid transition refusal, audit event and lifecycle event written,
   compensation/rollback behavior.
4. Contract/boundary tests proving no customer data tables moved into
   control plane and modules are accessed only through contracts.
5. Self-hosted regression: existing tests pass unchanged; hosted mode does
   not require the platform database for self-hosted startup.
6. Schema initialization tests for the new module (fresh, current idempotent,
   incompatible fail-closed) matching existing module coverage.

**Phase 1 foundation record (2027-01-01):** the first seven Phase 1 issues
(`P1CP-01` to `P1CP-07`, #1361–#1367) implement `CronusFlow.Platform` and
`CronusFlow.Platform.Data`, the operator runbook, ownership-transfer runbook,
module/object-storage contracts and boundary tests. Acceptance mapping and
local test evidence are in the
[Phase 1 control-plane acceptance evidence](../reports/saas-phase1-control-plane-evidence-2027-01-01.md).
Hosted identity, tenant authorization, hosted raw-store lifecycle adapters,
managed RDS/RLS and live IdP acceptance remain later work; hosted traffic,
billing and public customer UI remain disabled.

**External dependencies:** Phase 0 decisions on control-plane persistence and
hosting.

**Risks:** coupling control plane to raw `app.db` internals; over-building
generic workflow for provisioning; account/organization semantics diverging
from D-H2/D-OWG rules. Mitigate with contract boundaries and design review.

**Effort estimate:** **4–6 PM**, 6–8 calendar weeks for two engineers with
part-time review. Assumes `CronusFlow.Data` module scaffolding is reused and
no billing/identity UI is included; **Medium confidence**.

## 4. Phase 2 — Hosted identity, authorization and tenant resolution

**Backlog issues:** [Phase 2 tracker #1381](https://github.com/schbubba/CronusFlow/issues/1381)
and the [Phase 1 and Phase 2 SaaS issue map](saas-phase1-phase2-issue-map.md).

**Status (2027-01-02):** Phase 2 is complete for `P2ID-01`–`P2ID-12`
(#1368–#1379) and tracker #1381 is closed. The hosted identity service
foundation, `P2ID-11` (#1378) audit/rate-limit/IdP-outage hardening,
`P2ID-12` (#1379) acceptance checks, and `P2ID-03`–`P2ID-10` (#1370–#1377)
Network-mode host route and minimal auth/support UI integration are recorded in
the
[Phase 2 acceptance report](../reports/saas-phase2-acceptance-evidence-2027-01-02.md).
Hosted routes are disabled by default and require explicit configuration in
Network mode. This does not enable hosted traffic, billing or pooled routes;
multi-host shared stores, hosted organization-role projection and live
identity-provider acceptance remain deployment work.

**Objectives:** make hosted authentication and authorization safe for
untrusted users, while preserving self-hosted local auth and existing
organization RBAC.

**Existing components to reuse:** organization/project RBAC, five roles,
service identities, agent restrictions, human-only checks, default-deny route
map (`RbacAuthorization*.cs`, `RbacAccess.cs`, `RbacService.cs`), session/CSRF
handling, scoped tokens, auth event logging, rate-limit infrastructure.

**New components:** OIDC client via Authorization Code + PKCE for customers
and platform operators (separate issuer/audience/trust paths), hosted session
store suitable for multiple hosts, MFA enforcement check, account membership
provisioning from IdP claims/invitations, tenant resolution service and
`TenantContext`, platform-role route authorization, session/token revocation,
customer email verification/password-recovery through IdP, support-access
session issuance/revocation, audit events for sign-in/identity changes.
Enterprise SAML/SCIM is deferred to Phase 7.

**Database/API/UI changes:**

- Additive auth routes/configuration for hosted mode; keep existing local
  setup/login routes for self-hosted (`AuthEndpoints.cs`).
- Hosted sessions/cross-host state move to shared store; no auth change
  breaks local `LocalOwner` or `Network` modes.
- Update `GET /api/auth/me` semantics (identity, account memberships,
  organizations, permissions) additively; contract drift checked by existing
  OpenAPI/C# client gates.
- Minimal hosted login/consent/logout UI, platform operator sign-in and
  support-consent page skeleton.

**Security implications:** new public auth surface; protect against open
redirect, token replay, session fixation, CSRF, tenant confusion, stale
sessions and IdP outage; MFA mandatory for platform operators and privileged
customer roles by policy; no account/platform role grants customer business
data; rate limits for auth route abuse.

**Tests and acceptance criteria:**

1. OIDC sign-in tests with a test identity provider, state/nonce/PKCE
   validation, callback origin validation, session rotation, logout and
   revocation.
2. Authorization matrix tests: account/platform roles cannot pass
   organization data routes; existing five-role matrix and human-only/AI
   checks unchanged; default-deny remains for unknown routes.
3. Tenant resolution tests: verified membership only; cross-account or
   mismatched tenant selectors return 404/403; suspended/removed
   organizations/accounts behave per lifecycle policy.
4. Service identity and API token tests in hosted mode: organization binding,
   expiry/rotation/revocation, rejection by control-plane routes; agent token
   restrictions and approval denials preserved.
5. Rate limit and lockout tests for auth routes and abuse cases.
6. Self-hosted regression tests for local setup/login/pairing and Network
   mode; no mandatory IdP in self-hosted.
7. Audit coverage tests for sign-in, failed auth, membership/role changes,
   support sessions and cross-tenant denials.

**External dependencies:** identity provider(s), OIDC discovery/tenant
configuration, email verification delivery if IdP does not provide it, legal
privacy/terms text.

**Risks:** identity-provider mismatch with customer requirements; complex
account/org invitation flows; session store introduces new shared-state bugs;
regression in self-hosted auth. Mitigate with provider abstraction at the
protocol level (standard OIDC), comprehensive negative tests and staged
rollout.

**Effort estimate:** **5–8 PM**, 8–12 calendar weeks for two engineers plus
part-time security review. Assumes one OIDC provider for MVSR and no
SAML/SCIM; **Low–Medium confidence** because identity/security work expands
with edge cases.

## 5. Phase 3 — Multi-tenant data plane, isolation and shared state

**Status (2027-01-02):** Phase 3 data-plane implementation #1471–#1490
(`P3DP-01`–`P3DP-20`) and acceptance record #1491 (`P3DP-21`) are complete on
the shared
[module SQL Server provider foundation](module-sqlserver-provider.md): SQL
Server provider/schema parity and RLS for Platform, Workforce, Operations,
Calendar, Email, Databases, Reporting and Webhooks; the module
manifest/upgrade runner with lock, snapshot and validator gates; the bounded
tenant pool and `SESSION_CONTEXT` reset contract; explicit tenant scope and
hosted secrets; hosted object storage and per-tenant export/restore with
concrete module/raw-store providers; shared idempotency, rate-limit, OAuth
state, scheduler/merge/admission stores; leased job queue and default-off
worker loops; and tenant usage/storage snapshots. A default-off host
composition runtime and App seams wire shared stores and workers only when
explicitly enabled. Every hosted flag is disabled by default and no hosted
traffic, billing or pooled route is enabled. The first re-plan checkpoint is
recorded in the
[Phase 3 SQL Server re-plan report](../reports/phase3-sqlserver-replan-2027-01-02.md).
Phase 3 acceptance verification (#1491), including the known pre-existing
`Organization SQL Server schema` CI failure and remaining test gaps, is
recorded in the
[Phase 3 acceptance evidence report](../reports/saas-phase3-acceptance-evidence-2027-01-02.md).
Hosted rollout remains gated by Phase 4 and external Phase 9 items; managed
cloud object storage, PostgreSQL pooled RLS (#1326) and managed RDS proof
(#1323/#1359/#1360) stay deferred.

**Objectives:** move hosted customer data onto a verified pooled SQL Server
(default; PostgreSQL option) and object-storage data plane with server-side
isolation, keep SQLite as the self-hosted and single-tenant or dedicated
option, and remove single-host shared-state assumptions.

**Existing components to reuse:** module ownership and EF repositories;
`DataScope` and query filters (`DataScope.cs`,
`CronusFlowModuleDbContext.cs`); schema descriptors/coordinator
(`CronusFlowSchema.cs`); SQLite validator
(`CronusFlowSqliteSchemaValidator.cs`); PostgreSQL host-store runner
(`CronusFlowPostgreSqlSchemaRunner.cs`); SQL Server read-only adapter and
session patterns (`SqlServerDatabaseAdapter.cs`) as current references;
module outbox/lease/idempotency patterns; capability tokens; vault reference
rules; backup/restore validation code; `HostRateLimiting` semantics; full
backup membership lists.

**New components:** SQL Server host-store provider schemas and schema
extensions for all module stores (including triggers, filtered indexes,
CHECK and collation parity where required), with PostgreSQL provider
extensions when that option is offered; module-owned hosted schema
upgrade-step runner and manifest implementing the protocol in
[saas-domain-model.md](saas-domain-model.md) §7.1, validated before hosted
rollout; RLS security policies on organization-scoped tables and a non-owner
application role; connection-pool/tenant-context contract from
[saas-security-model.md](saas-security-model.md) §3.3 using SQL Server
`SESSION_CONTEXT` with reset as default and PostgreSQL transaction-local
`SET LOCAL` as the option, bounded pools, reset-on-return and per-tier
routing; scoped
repository coverage for raw `app.db`/`runs.db` paths (or an approved
decision to isolate them differently); shared idempotency store; shared
rate-limit store; database-backed job/outbox queue with leases and tenant
tags; object-storage adapter for host artifacts, uploads, reports, exports
and runtime artifacts; tenant-prefixed bucket policies and signed URLs;
tenant-aware secret manager adapter; tenant usage/storage snapshot hooks.

**Database/API/UI changes:**

- Hosted data plane uses SQL Server with module schemas/tables and RLS;
  PostgreSQL is an alternative hosted provider; SQLite remains the
  self-hosted default and single-tenant or dedicated option. Module
  descriptors expose the provider and schema versions; no reintroduction of
  migration-history APIs without an approved design (D8 in
  [cronusflow-data-ef-core.md](cronusflow-data-ef-core.md)).
- File paths/content-addressed blobs become object keys behind a storage
  contract; APIs return server-issued signed URLs or stream content.
- Background loops (run resume, operations/webhooks/email/reporting outboxes,
  calendar/org sync, diagnostics/retention, backup schedule) move to shared
  leased workers; new jobs carry explicit tenant context.
- Process-local state (idempotency, OAuth state, run scheduler locks, rate
  limiter, merge/event state) moves to shared stores; runtime admission and
  per-tenant concurrency are enforced.
- No public API shape change beyond additive storage/job behaviors; backup
  and restore include new storage/DB boundaries.

**Security implications:** the highest-risk phase. Pooled RLS (SQL Server
default; PostgreSQL option) must be verified as a non-owner role; every
repository path must set explicit scope;
raw store handlers, workers, CLI-like jobs and restore paths must not bypass
tenant checks; object keys and signed URLs must be tenant-bound; secrets use
managed storage with tenant namespaces; cross-tenant negative tests cover
all routes and jobs. Do not start hosted traffic before isolation tests pass.

**Tests and acceptance criteria:**

1. SQL Server schema parity tests for each module against real temporary
   SQL Server databases (live CI required for hosted readiness): tables,
   constraints, indexes, filtered indexes, triggers, telemetry behavior,
   row versions, leases and schema validation. Update CI so hosted SQL Server
   tests are required, not skipped by default. Add equivalent PostgreSQL
   option tests before offering it in pooled mode.
2. RLS tests as the application role for every tenant-scoped table:
   correct tenant sees rows; wrong/missing tenant gets zero rows or error;
   no runtime superuser/owner bypass; policy migration/schema tests fail if a
   new table lacks a policy. Cover SQL Server security policies with
   `SESSION_CONTEXT` reset and PostgreSQL forced RLS for the option.
3. Repository scope tests: every module operation and background path
   requires explicit organization/trusted scope; a wrong organization
   returns not found; add a code/test guard for new repositories.
4. Object storage tests: tenant prefixes, signed URL scope/expiry, path
   traversal refusal, quota enforcement, artifact/document/report/export
   round trips.
5. Shared-state tests: multi-process simulation for idempotency, rate limits,
   run leases, outbox dispatch, scheduler claims, OAuth state, tenant
   context propagation and duplicate-delivery safety.
6. Raw store decision tests: either scoped repository/RLS equivalent verified
   or documented isolation boundary enforced and tested.
7. Self-hosted regression: SQLite initialization/validation, backups and
   full test suite still pass; no hosted database dependency required.
8. Connection-context tests: tenant context is applied before queries, cannot
   be set by client input, does not leak across pooled connections or
   exception paths, connection reset clears SQL Server `SESSION_CONTEXT`
   (and PostgreSQL transaction-local settings apply when that option is
   used), per-service/per-tenant connection caps hold, and missing/wrong
   context fails closed under a non-owner role.
9. Hosted schema evolution tests: fresh, current-idempotent,
   upgrade-from-previous-version, incompatible/fail-closed and provider-parity
   cases (SQLite self-hosted, SQL Server hosted, PostgreSQL option) pass for
   real temporary databases; pre-change snapshot, schema initialization lock,
   validator gate and rollback/restore procedure are documented and
   exercised; application startup rejects older/newer schema versions.
10. Per-tenant export/restore tests for `.sfexport` format version 1:
    manifest hashes, complete content and secret exclusion, encrypted
    tenant-prefixed storage, signed URL expiry, job expiry, and successful
    verification/import into an isolated staging target.

**External dependencies:** managed SQL Server (default; PostgreSQL option),
object storage, secret manager/KMS, CI runners/services for integration
tests, hosted environment provisioning.

**Risks:** SQL Server parity gaps (triggers, filtered indexes, CHECK,
collation, session-context reset), PostgreSQL option parity gaps, RLS
misconfiguration, SQL Server licensing or provider limits, data migration
from SQLite for hosted accounts (if any), loss of self-hosted parity, large
diff across 8 modules and raw stores. Mitigate with module-by-module
conversion, schema validator tests, RLS test harness, feature flag per module
and Phase 0 spikes. This phase likely needs a re-plan after the first two
modules.

**Effort estimate:** **16–24 PM**, roughly 4–6 calendar months for a small
team; **Low confidence**. Assumes module EF models are mostly portable, no
raw store split, and object storage adapter is straightforward. If raw
stores need a boundary refactor or runtime/session redesign, add 6–12 PM.

## 6. Phase 4 — Hosted runtime, public ingress and operations

**Status (2027-01-02):** backlog created from this section as 15 issues
(#1496–#1510, `P4OPS-01`–`P4OPS-15`) plus tracker
[#1511](https://github.com/schbubba/CronusFlow/issues/1511). See the
[Phase 4 SaaS issue map](saas-phase4-issue-map.md). Implementation and
acceptance have not started; hosted traffic, billing, pooled routes and
managed RDS proof remain disabled or deferred.

**Objectives:** operate the hosted service safely and repeatedly: containers,
public ingress, runtime pools, observability, backup/PITR, DR and incident
readiness.

**Existing components to reuse:** `package.sh`/`package.ps1` staging,
self-contained host build, Python runtime package and FastAPI app,
existing health endpoints, diagnostics bundles, redaction, audit chain,
full-instance backup semantics, preflight script, upgrade/rollback scripts,
existing example systemd/nginx configs as reference only.

**New components:** container images/build pipeline for host, runtime and
migrations/initializers; infrastructure-as-code for hosting (compute,
managed SQL Server default with PostgreSQL option, object storage, secret
manager, queue, load balancer, WAF, DNS/TLS); deployment pipeline with staged
rollout and rollback;
trusted-proxy/public ingress configuration (the host currently ignores
`X-Forwarded-*` and `WebRequestGuard.cs` checks Host/Origin);
centralized metrics/logs/traces with tenant labels; alerting and on-call
runbooks; backup/PITR automation and restore drills; vulnerability/image
scanning; production code-signing key and signed release metadata (existing
hooks are unsigned by default); SLO/RTO/RPO definition; runtime service
roles/pools or per-tenant concurrency if needed; provider-key/cost
monitoring hooks.

**Database/API/UI changes:** minimal feature API change; operational admin
endpoints/metrics may be added behind platform auth; health/readiness
updated for hosted dependencies; backup/restore jobs run in control plane;
restore validates per-tenant exports.

**Security implications:** public internet boundary; WAF/DDoS and tenant
rate limiting; TLS/public cert lifecycle; trusted proxy headers only from
known proxies; container hardening/non-root/read-only filesystems; network
policies between ingress, host, runtime, DB, storage; least-privilege cloud
roles; no production data in non-production; audit/log shipping to
immutable sink; production signing key stored in KMS/HSM.

**Tests and acceptance criteria:**

1. Reproducible image build and deployment in a staging environment from
   the same commit; rollback tested; no manual snowflake config.
2. Hosted smoke and end-to-end tests through public TLS ingress for signup
   (once Phase 6 exists), login, org/project/run/artifact flows, SSE,
   webhooks and MCP.
3. Proxy/header tests: Host/Origin enforcement, trusted proxy parsing,
   HSTS/TLS scan, CORS absent by default, request size/rate limits.
4. Observability: dashboards and alerts for 5xx, latency, queue depth,
   worker failures, DB saturation, backup failures, provider errors and
   audit-pipeline gaps; logs redact secrets; tenant labels exist.
5. Backup/PITR drill restores into a clean environment within proposed
   targets (RPO ≤ 15 minutes, RTO ≤ 4 hours as planning assumptions) and
   evidence is retained. Validate per-tenant export/restore.
6. Runbook tabletop for outage, data incident, credential leak, provider
   outage and abuse response; on-call escalation agreed.
7. Production signing key, signed release metadata and dependency/image
   vulnerability gates verified.

**External dependencies:** hosting provider, DNS/domain, public certificate
service, monitoring/SIEM services, on-call staffing, production signing
certificate/key custody, legal/privacy review, penetration-test vendor.

**Risks:** hosting cost surprise, operational toil and alert noise, proxy/TLS
misconfiguration, slow restore, gaps in multi-host runtime behavior, key
management mistakes. Mitigate with IaC, staging drills, cost budgets/alerts
and staged rollout.

**Effort estimate:** **8–12 PM** for one platform/DevOps engineer plus
part-time backend engineer, 8–12 weeks; **Low–Medium confidence**. Excludes
24×7 staffing, provider services and compliance audit costs.

## 7. Phase 5 — Commercial subscriptions, entitlements and metering

**Objectives:** implement the commercial model in
[saas-commercial-model.md](saas-commercial-model.md): plans, subscriptions,
entitlements, usage ledger, billing-provider integration, grace/suspension
and billing UI/API.

**Existing components to reuse:** control-plane account/lifecycle from
Phase 1; runtime usage cost field (`usage.estimated_cost_usd` in
`src/inference/services/inference_service.py:464-470`, contract
`Inference.cs:238-240`); module limits/constants; host rate limiter; audit
service; module pattern and schema initialization.

**New components:** `CronusFlow.Commercial` and `.Data`; plan/version/
entitlement catalog; subscription and entitlement snapshot; usage ledger and
aggregators; storage/seat snapshot jobs; provider adapter (checkout session,
billing portal, subscription retrieval, webhook verification, reconciliation
pull); webhook inbox/idempotency; billing references; commercial exception
workflow; plan/entitlement admission service; error codes for plan limits;
usage reporting API; billing/usage admin UI; provider configuration and test
mode.

**Database/API/UI changes:**

- New commercial database/schema with plans, versions, subscriptions,
  entitlements, usage records, sync events and billing references. No
  payment instruments.
- Additive hosted billing routes (checkout session, portal link,
  subscription summary, usage, invoices, upgrade/downgrade/cancel) and UI.
- Admission checks at seat/org/project create, run start, upload/storage,
  runtime call and feature routes; stable error codes; OpenAPI/C#/UI drift
  gates updated.
- Lifecycle integration: provider events and policy timers drive
  `past_due`/`grace`/`suspended`/`canceled` and account/organization state;
  mandatory audit events.
- Self-hosted unaffected; commercial module not loaded.

**Security implications:** webhook signature/replay/out-of-order handling;
server-side enforcement after RBAC; client cannot set plan/usage/entitlement;
least-privilege provider API key in secret manager; no card data; PII/tax
references minimized; audited overrides; usage records contain no prompts
or secrets; suspension must not expose another tenant or delete data.

**Tests and acceptance criteria:**

1. Plan versioning tests: immutable published versions, new version changes,
   subscription references fixed version.
2. Subscription lifecycle tests with simulated provider events: trial,
   active, failed payment, grace, recovery, cancel at period end, immediate
   cancel, suspension, termination; idempotent/replayed/out-of-order events;
   webhook signature failures rejected.
3. Entitlement enforcement tests at every admission point for boolean,
   integer, decimal and allowlist entitlements; race/concurrency tests for
   limits; existing-data-over-limit remains readable/exportable.
4. Usage ledger tests: idempotent writes, outbox retry, duplicate run/step
   usage, storage/seat snapshots, aggregation totals, missing-usage
   reconciliation, no prompt/secret content.
5. Billing UI/API tests: roles (account owner/billing), invoice link,
   usage display, upgrade/downgrade/cancel flows, no card data stored.
6. Provider reconciliation tests with mocked provider state and mismatch
   reporting.
7. Self-hosted regression: no commercial checks, no outbound calls.

**External dependencies:** billing provider account/API keys and webhooks,
provider tax configuration, pricing decisions, legal terms/privacy/refund
policy, payment test environment.

**Risks:** metering inaccuracy, entitlement bypass, provider webhook
reliability, pricing changes, tax/legal gaps, edge cases in proration.
Mitigate with provider-hosted tax/invoicing, idempotency/reconciliation tests,
feature-flagged rollout and manual review for early exceptions.

**Effort estimate:** **6–9 PM**, 8–12 calendar weeks for two engineers plus
part-time QA/design; **Medium confidence** assuming provider handles tax,
proration and invoices and one currency at launch.

## 8. Phase 6 — Customer onboarding, administration and support experience

**Objectives:** deliver the customer-facing hosted journey and administration
surfaces so customers can sign up, onboard, manage members, understand usage
and billing, consent to support access and export/terminate data.

**Existing components to reuse:** existing Organizations page and
organization admin UI (members, invitations, roles, service identities,
agents, hierarchy, templates), Settings page, generated API client and UI
component/SCSS architecture, existing organization structure/workforce pages,
full-instance export/backup logic as a source for per-tenant export,
diagnostics bundle, audit export. Existing UI tests/E2E patterns.

**New components:** hosted signup/onboarding flow (account creation, email
verification handoff, organization provisioning status, checklist); account
settings and members/roles UI; billing/usage/invoice surfaces from Phase 5;
plan upgrade/downgrade/cancel UI with clear effective dates; tenant export
request UI/status/download; termination and deletion request UI with
cooling-off confirmation; support entry point and support-access consent
UI/history; customer audit view/export for authorized roles; hosted admin
notices for suspension/grace; accessibility and responsive treatment.

**Database/API/UI changes:** additive hosted UI routes and API endpoints for
account, subscription, usage, export, deletion request, support consent and
onboarding; update organization UI to show account context and hosted plan
limits without breaking self-hosted navigation; OpenAPI/C#/UI generated types
regenerated via existing gates.

**Security implications:** authorization for every account/billing/support
route; no tenant data leakage via onboarding/search; export download URLs
short-lived and tenant-bound; deletion confirmation prevents accidental
loss; support consent clearly states scope/duration and is auditable;
account roles cannot read business content; UI never displays secrets or
raw provider keys.

**Tests and acceptance criteria:**

1. E2E tests for signup/trial/checkout (provider test mode), onboarding,
   member invite/accept, organization create/select for multi-org accounts,
   role enforcement, upgrade/downgrade/cancel, payment-method portal link.
2. Usage/billing/audit/export/termination UI tests with accessibility checks
   and error/empty/loading states; responsive checks follow existing UI
   standards.
3. Support access flow tests: customer consent UI, active grant visibility,
   history, revoke.
4. Export package content/verification tests for one organization using
   `.sfexport` format version 1: manifest hashes, metadata, projects, runs,
   artifacts, reports, audit subset, secret exclusion, no other tenant data;
   download URL expiry/tenant checks; export expiry/deletion.
5. Deletion request tests: cooling-off, cancellation of request, confirmation,
   completion status; no data deletion before confirmation.
6. Self-hosted UI regression: organization/settings pages still work with no
   account/billing calls.

**External dependencies:** UI/UX design support, provider hosted checkout/
portal branding and test environment, legal terms/privacy/DPA text, email
delivery for verification/notifications.

**Risks:** UI scope expansion, onboarding friction, support-consent UX
ambiguity, inconsistent error handling across hosted routes. Mitigate with a
small MVSR information architecture, usability testing with design partners
and shared error components.

**Effort estimate:** **5–8 PM**, 8–12 calendar weeks for one frontend engineer
plus part-time backend/design; **Medium confidence** assuming existing UI
components are reused and no full redesign is undertaken.

## 9. Phase 7 — Optional enterprise enhancements (after MVSR)

**Objectives:** add enterprise features only when customer demand justifies
them. None are required for MVSR.

**Existing components to reuse:** account/organization model, organization
RBAC, audit export, policy/support grants, branding/reporting and workflow
assets; `organization_relationships` and templates are not a substitute for
enterprise account features.

**New components (each independent, approval-gated):**

- SAML 2.0 SSO per account, domain verification, IdP metadata management and
  enforced-SSO policy.
- SCIM 2.0 provisioning for users/groups mapped to account and organization
  roles by explicit admin configuration; group-to-role changes audited.
- Audit/SIEM streaming export with immutable delivery, retention selection
  and customer-managed storage destination.
- Database-per-organization and dedicated hosted environment provisioning
  automation, including customer-managed keys/BYOK and dedicated runtime
  pools for contracted customers.
- Multi-region data residency and customer-selected region with migration
  tooling.
- Enterprise contract/billing options supported by provider or manual
  invoicing; custom retention/legal hold controls.

**Database/API/UI changes:** account SSO/SCIM configuration and mappings,
SIEM destination settings, isolation tier/region allocation and lifecycle,
enterprise billing references; additive APIs/UI.

**Security implications:** federation metadata validation, SCIM token
scopes/rotation, group-to-role escalation risks, SIEM credential security,
BYOK key lifecycle and loss recovery, multi-region data movement and
residency enforcement. Each feature needs its own threat-model update and
independent security review.

**Tests and acceptance criteria:** per feature: federation/SCIM contract and
negative tests, role-mapping escalation tests, SIEM delivery tests, BYOK
rotation/revocation drills, regional isolation/residency tests, dedicated
environment provisioning/upgrade/restore tests, audited admin UI tests.
Enterprise onboarding has its own operator-led acceptance criteria (contract
and billing record, IdP/SSO/SCIM setup runbook with test user and deactivation,
isolation placement verification and restore test, DPA/security evidence and
contacts delivered, support tier and offboarding/export plan recorded) as
listed in [saas-commercial-model.md](saas-commercial-model.md) §7.1.

**External dependencies:** enterprise IdPs for interop tests, SIEM customer
environments, key-management infrastructure, legal/DPA review, enterprise
design partners.

**Risks:** scope explosion, maintenance of many integrations, compliance
claims without evidence. Mitigate by treating each as a separately priced,
approved project with a design partner and no broad platform rewrite.

**Effort estimate:** **10–16 PM total** for the listed MVSR-adjacent items
(roughly 3–5 PM SSO/SAML, 3–5 PM SCIM, 2–3 PM SIEM export, 4–8 PM dedicated
isolation/keys automation); **Low–Medium confidence**. Region/BYOK programs
may exceed this; re-estimate individually.

## 10. Phase 8 — Security verification, readiness and launch

**Objectives:** prove the hosted service meets its security, operational and
commercial launch gates before general availability.

**Existing components to reuse:** automated test suites (Python, .NET, UI,
browser E2E), CI workflow, audit/integrity checks, backup/restore acceptance
scripts, upgrade/rollback acceptance, preflight, diagnostics, accessibility
verification, documentation index/link checks.

**New components:** hosted threat-model update; isolation regression suite in
CI; independent penetration test scope and remediation tracking; DR/restore
drills; incident-response playbooks and on-call setup; security review of
support/break-glass; privacy/terms publication; support/SLA process and
status page; production readiness review; external acceptance evidence
reports following existing report conventions.

**Database/API/UI changes:** none required beyond fixes from verification.

**Security implications:** all launch gates in
[saas-security-model.md](saas-security-model.md) §7.3 must pass; no
"compliance" claim without audit; public ingress rules, tenant isolation,
secrets, backups and support access independently tested.

**Tests and acceptance criteria:**

1. Independent penetration test complete; all Critical/High findings fixed
   and retested; Medium findings have owners and dates.
2. Isolation regression suite green in CI on the release commit; RLS tested
   as non-owner role; cross-tenant tests for every route/module.
3. Local/operational restore/PITR and deletion/export drills pass with
   evidence; managed RDS/PITR/restore acceptance is gated in Phase 9.
   Production signing key and signed release verified.
4. Incident response tabletop and on-call rotation active; support process,
   severity targets, status page and terms/privacy published.
5. Billing end-to-end with provider test mode and limited live test
   (real payment/refund/cancel/trial) completed; finance/accounting handoff
   documented.
6. Privacy/legal review signed off; licence wording and terms confirmed.
7. Go/no-go review record with residual risks accepted by owner.

**External dependencies:** penetration-test vendor, legal counsel, privacy/
security advisors, production signing certificate/key custody, monitoring/
status-page vendors, support staffing, actual cloud spend.

**Risks:** findings requiring architecture change late, schedule pressure
skipping controls, support capacity, legal delays. Mitigate by running
security tests incrementally from Phase 3 and keeping a launch checklist
with no-go criteria.

**Effort estimate:** **3–5 PM internal** plus external costs (penetration
test, legal, audit readiness if pursued, certificates); **Low–Medium
confidence** because remediation effort depends on findings.

## 11. Phase 9 — AWS/Azure-gated managed cloud proof and pooled enablement

**Status (2027-01-02):** added at the end of the SaaS implementation to hold
the external cloud-account acceptance moved from the closed Phase 1 issues
#1359 (`P1RAW-17`) and #1360 (`P1RAW-18`). Closing those issues is a deferral,
not a completion claim. The current approved cloud target is AWS under
`P0-RAW-5`; an Azure target requires a new owner decision. Self-hosted SQLite
and Network mode are unchanged, and no pooled hosted route is enabled while
this phase is blocked. Repository-side port plan exit criteria 1–4 are
complete in `main` and recorded in the
[port plan §8](saas-phase1-raw-store-sqlserver-port-plan.md#8-exit-criteria-for-the-port-plan);
this phase holds only the cloud-account-gated acceptance.

**Objectives:** prove the hosted SQL Server/raw-store platform on an approved
managed cloud target, prove managed backup/PITR restore and deletion reapply,
and record the security review and pooled-enablement gate. Start this phase
only after an approved AWS or Azure account, budget and credentials exist and
the preceding phases have delivered the repository proof, lifecycle and
launch work.

**Existing components to reuse:** complete 47-table raw-store SQL Server
provider path and lifecycle jobs (#1343–#1358); local SQL Server 2022 proof
evidence (#1298, #1299, #1325); [managed RDS status report](../reports/managed-rds-sql-server-proof-status-2027-01-01.md);
`P0-RAW-4`/`P0-RAW-5` decisions; Phase 1 control-plane and Phase 2 identity
evidence; Phase 4 hosting/operations work; Phase 8 security/readiness gates.

**New components/evidence:** approved cloud account and budget record; pinned
managed target configuration; provider build and limits; TLS-required live
test run; managed PITR/encrypted snapshot configuration; isolated
restore/deletion-reapply drill; RPO/RTO measurements; security architecture
review; decision-log and Phase 0/Phase 1 enablement record.

**Database/API/UI changes:** none planned beyond provider configuration
evidence and enablement records; no schema, self-hosted or public API change
is required by this phase.

**Security implications:** the managed target must enforce private network
access, TLS, least-privilege application logins (not table owner, `db_owner`,
`sysadmin`, and no `ALTER ANY SECURITY POLICY`), RLS with `SESSION_CONTEXT`,
`sp_getapplock`, connection-context reset and pool ceilings; restored data
must not expose deleted tenants; temporary proof resources and customer data
must be removed unless a separate approved pilot decision keeps them.

**Tests and acceptance criteria:**

1. Approved AWS or Azure account, budget and credentials are recorded; the
   current AWS target from `P0-RAW-5` is pinned (RDS SQL Server 2022 Standard
   Edition major version 16.0, compatibility level 160, `us-east-1`,
   Multi-AZ, `db.m6i.xlarge`, 100 GiB encrypted storage with 1 TiB autoscaling
   cap, private VPC subnets, no public access, TLS required), including exact
   engine build and provider limits. Any different target (including Azure)
   is recorded as an owner decision and must provide equivalent managed SQL
   Server, RLS/`SESSION_CONTEXT`/`sp_getapplock`, private TLS connectivity,
   PITR and encrypted restore before use.
2. Provider feature support for RLS, `SESSION_CONTEXT` and `sp_getapplock` is
   confirmed on the pinned build; separate owner/migration and application
   logins are verified with no application login as table owner, `db_owner`
   or `sysadmin` and no login with `ALTER ANY SECURITY POLICY`.
3. The §6 live plan from the
   [SQL Server EF module viability report](../reports/sql-server-ef-module-viability-2026-12-31.md)
   passes on the managed target with TLS required: triggers, CHECK
   constraints, filtered/covered indexes, missing/invalid context, cross-tenant
   writes, context-reset paths, concurrent tenants, pool ceilings, concurrent
   initialization with `sp_getapplock`, lock waits and deadlocks; the #1298
   full raw-store proof is rerun on the complete 47-table path.
4. 7-day PITR and 30-day daily encrypted snapshots are configured; a restore
   to an isolated target passes schema and tenant-reference validation,
   deletion is reapplied before customer access, measured RPO/RTO is recorded
   against the 15-minute/8-hour targets with deviations, and no production
   infrastructure or customer data is left behind.
5. Security architecture review is complete; the decision log and Phase 0/1
   enablement record the outcome; pool enablement/wave 2 is enabled only if
   all gates and approvals pass, otherwise pooled routes remain disabled.

**External dependencies:** approved AWS (or separately approved Azure) cloud
account, budget and credentials; managed SQL Server provider capacity and
quotas; named owner (`schbubba`) for the account/budget and operations owner
for the target.

**Risks:** cloud account/budget delay or denial; provider build/limits or
feature mismatch (RLS, `SESSION_CONTEXT`, `sp_getapplock`); RTO/RPO miss or
restore validation failure; cost surprise. Mitigate by keeping pooled routes
disabled and this phase explicitly blocked until the external inputs exist,
pinning the build and limits first, and destroying temporary resources after
evidence capture.

**Effort estimate:** **1–2 person-days** plus approved cloud spend, after the
external account/budget exists (about 0.05–0.1 PM; tracking overhead
included); **Low confidence** because provider limits and restore drill
findings may require rework. If no account is approved, this phase stays
blocked and no pooled hosted enablement occurs.

## 12. Optional dedicated hosted pilot track

**Purpose:** offer an early, paid, single-tenant hosted service to design
partners before pooled multi-tenancy is complete, reducing commercial and
technical risk.

**Shape:** one isolated host/runtime/data directory per customer, built from
the existing package and single-host architecture, operated by the cronusflow
team. Requires Phase 0 decisions, Phase 1 account/provisioning records,
Phase 2 identity/tenant resolution (even if one tenant per instance), Phase 5
minimal billing/entitlements, a subset of Phase 4 (containers, public ingress,
monitoring, backup/restore, signing) and Phase 8 security gates. Public
exposure and hosted identity remain mandatory before accepting internet
traffic; local-mode port forwarding is not acceptable.

**Advantages:** validates pricing, onboarding, support and AI cost with real
customers; no pooled RLS/database migration required; uses existing
full-instance backup, restore and upgrade semantics per customer.

**Disadvantages:** higher per-customer cost and manual operations; must not
become a permanent fork. Define an exit plan to move customers to pooled
service or keep dedicated tier as a supported product.

**Effort estimate:** **8–14 PM** additional/re-scoped across phases 1, 2, 4,
5 and 8, depending on automation level; **Low–Medium confidence**. It does not
remove Phase 3 from the pooled roadmap.

**Phase 0 decision (`P0-PILOT-1`, #1324, 2027-01-01):** deferred. Reason: no
validated paid design-partner demand yet, and 8–14 PM additional cost plus
fork and operational risk before the pooled path is proven. Do not run a
dedicated hosted pilot before pooled MVSR unless a design partner commits to a
paid engagement and the gates, exit plan and 8–14 PM budget are approved.
Revisit after pooled pilot evidence; this does not change the pooled critical
path or Phase 0 go/no-go.

## 13. Dependencies, risks and classification

### 13.1 Dependency graph

```text
Phase 0 (decisions/spikes)
  ├──> Phase 1 (control plane/tenant domain)
  │      ├──> Phase 2 (identity/authorization/tenant resolution)
  │      │      └──> Phase 3 (data plane/isolation/shared state)
  │      │             ├──> Phase 4 (hosted runtime/operations)
  │      │             ├──> Phase 5 (commercial/metering/billing)
  │      │             └──> Phase 6 (customer UI/onboarding/support/export)
  │      │                    └──> Phase 8 (security verification/GA)
  │      │                           └──> Phase 9 (AWS/Azure-gated managed cloud proof and pooled enablement gate; deferred until cloud account exists)
  │      └──> Phase 5 (can start subscription model after Phase 1; enforcement needs Phase 3)
  └──> Phase 4 hosting choices
Phase 7 (enterprise) only after MVSR and separate approval
Dedicated pilot track: Phase 0 + 1 + 2 + partial 4 + minimal 5 + 8
```

Critical path for pooled MVSR: **Phase 0 → 1 → 2 → 3 → 4/5/6 → 8 → 9**. Phase 5 can
build the commercial domain and billing UI in parallel with Phase 3 once
Phase 1 is stable, but enforcement must land with or after tenant isolation.
Phase 9 follows Phase 8 and gates pooled hosted enablement; if no approved
cloud account exists, Phase 9 stays explicitly blocked and pooled hosted
routes stay disabled while self-hosted remains unaffected.

### 13.2 Risk register

| Id | Risk | Likelihood | Impact | Mitigation / trigger |
|---|---|---|---|---|
| R1 | SQL Server/module parity (or PostgreSQL option parity) or raw-store refactor expands Phase 3 | High | High | Phase 0 spikes; convert module-by-module; re-plan after first two modules; add 6–12 PM reserve. |
| R2 | Cross-tenant isolation defect reaches production | Medium | Critical | Defense in depth (RBAC + DataScope + RLS + storage prefixes), full route/job isolation tests, independent penetration test, staged rollout. |
| R3 | Multi-host shared-state race/duplicate work | Medium | High | Shared leases/idempotency/queue, duplicate-delivery and multi-process tests, kill-switch per worker type. |
| R4 | Commercial/metering inaccuracy or lost usage | Medium | High | Append-only idempotent ledger, outbox retry, provider reconciliation, cost dashboards, manual review for early accounts. |
| R5 | Pricing/cost margin fails | Medium | High | Design-partner pricing validation, AI budgets/quotas from first run, cost per tenant monitoring, easy plan version changes. |
| R6 | Identity/SSO/consent edge cases delay launch | Medium | Medium | One OIDC provider for MVSR, defer SAML/SCIM, security review from Phase 2. |
| R7 | Scope breadth (8 modules + reporting/calendar/email/webhooks/operations) slows isolation | High | High | `P0-LAUNCH-1` (#1322): progressive module gates behind hosted flags; all areas disabled by default; do not claim hosted support for a module until its isolation tests, security review and approvals pass. |
| R8 | Operations/support capacity insufficient | Medium | High | Runbooks/on-call, published support targets and hiring/contracting plan before GA; dedicated pilot only if `P0-PILOT-1` conditions are met. |
| R9 | Legal/licence/privacy terms delay sales | Medium | High | Start legal review in Phase 0; provisional terms before pilot; no paid GA without sign-off. |
| R10 | Compliance overclaim or audit scope creep | Medium | High | No compliance claims without audit; separate program, security controls documented as evidence only. |
| R11 | Production key/signing/secret compromise | Low–Medium | Critical | KMS/HSM, least privilege, rotation, separate environments, incident plan, no secrets in logs. |
| R12 | Self-hosted regressions from hosted changes | Medium | High | Keep self-hosted CI suite mandatory; provider abstractions; no mandatory cloud dependency; feature flags only for hosted modules. |
| R13 | Provider outage affects billing or AI calls | Medium | Medium | Grace/reconciliation, retries, customer-visible status, manual exception process; no silent plan changes. |
| R14 | Support access misuse | Low–Medium | High | Consent, time limits, scope, dual approval for break-glass, full audit, access review, customer-visible grant history. |
| R15 | Cost/time estimate optimism | High | Medium | Treat ranges as planning only; re-estimate at phase boundaries with observed velocity; stop after Phase 0 if no viable business case. |

### 13.3 Recommendation classification (canonical)

This is the canonical classification table; summaries in other documents
refer here. Rows marked **Optional enterprise enhancements** or **Future;
do not implement now** are Deferred from MVSR; no deferred item is a
delivery commitment.

| Recommendation | Class |
|---|---|
| One codebase, deployment-neutral planes; preserve self-hosted | Required for SaaS |
| Account/organization domain, provisioning, lifecycle, export/deletion | Required for SaaS |
| OIDC identity, MFA for privileged roles, tenant resolution, preserved org RBAC/AI authority separation | Required for SaaS |
| Pooled SQL Server with RLS (PostgreSQL option), explicit DataScope, object storage, managed secrets/KMS | Required for SaaS |
| Shared state/workers, containers, ingress/WAF/public TLS, observability, PITR/DR, production signing | Required for SaaS |
| Managed cloud account proof of RDS/SQL Server, PITR/restore, deletion reapply and pooled enablement gate | Required for SaaS; deferred to Phase 9 until an AWS/Azure account exists |
| Plan subscription, server-side entitlements, usage ledger/metering, billing provider integration | Required for SaaS |
| Consent-based support access and break-glass, customer-facing admin/onboarding/billing UI | Required for SaaS |
| Independent penetration test, launch gates, incident response and support process | Required for SaaS |
| Dedicated hosted pilot track before pooled GA (deferred under `P0-PILOT-1`) | Optional later; not in MVSR |
| Database-per-organization and dedicated hosted tier automation | Recommended for SaaS |
| SAML SSO, SCIM, SIEM export, BYOK, multi-region residency, enterprise contracts | Optional enterprise enhancements |
| Unit-level isolation, generic multi-tenant framework, in-app payment/tax engine, marketplace, self-hosted phone-home licensing, customer impersonation | Future; do not implement now |

## 14. Follow-on work (Phase 1 and Phase 2 created; other themes proposed)

Themes 2 and 3 were approved and created as the Phase 1 and Phase 2 backlog
issues in the [Phase 1 and Phase 2 SaaS issue map](saas-phase1-phase2-issue-map.md).
The remaining themes are candidate issue themes for later owner review only;
this document does not create or activate issues for them.

1. Hosted architecture decision records and Phase 0 spike reports (SQL Server
   parity/RLS with PostgreSQL option, raw store boundary, hosting/provider
   choices).
2. `CronusFlow.Platform` control plane, account/organization domain and
   idempotent provisioning/lifecycle jobs (created in Phase 1; see issue map).
3. Hosted OIDC authentication, MFA policy, tenant resolution and
   account/platform role separation (created in Phase 2; see issue map).
4. SQL Server provider parity, RLS (PostgreSQL option), scoped raw-store
   handling, object-storage adapter and shared worker/idempotency/rate-limit
   stores.
5. Container images, IaC, public ingress/WAF/TLS, observability, PITR/DR and
   production signing.
6. `CronusFlow.Commercial` plans/subscriptions/entitlements/usage ledger and
   billing-provider adapter.
7. Customer onboarding, billing/usage UI, support-consent UI, export and
   termination UI/API.
8. Hosted isolation regression suite, penetration-test readiness and DR
   drills.
9. Enterprise SSO/SAML, SCIM, SIEM export and dedicated isolation automation
   only after demand.

The remaining AWS/Azure-gated acceptance moved from closed Phase 1 issues
#1359 and #1360 is tracked in Phase 9, not here.

## 15. Consistency, unresolved decisions and acceptance mapping

### 15.1 Consistency review

- **Organization vs account:** organization remains the tenant and data
  boundary; customer account is a separate commercial container linked by
  first-class rows. Existing `parent_organization_id` metadata hierarchy is
  unchanged (D-H2, D-H12).
- **Units:** organizational units remain structure only and never an
  isolation tier (D-OWG-4/5/9).
- **Self-hosted parity:** every hosted capability either has a local
  equivalent or is an optional hosted module; self-hosted requires no cloud
  service.
- **Persistence:** the roadmap builds on model-based schema initialization
  and fail-closed validation from #1289; it does not reintroduce EF migration
  history APIs. A forward schema-upgrade path is explicitly called out as a
  prerequisite for hosted schema changes.
- **Database default:** SQL Server is the approved hosted default (`P0-RAW-5`:
  Amazon RDS SQL Server 2022 Standard Edition); PostgreSQL and SQLite are
  options, and SQLite remains the self-hosted default and single-tenant or
  dedicated option.
- **Commercial vs access:** plans gate features and limits; they never
  weaken security controls (audit, RBAC, human-only approvals, isolation).
- **Estimate basis:** the earlier enterprise-requirements sensitivity
  (20–40 PM) is treated as a coarse increment; this roadmap's higher MVSR
  range is driven by concrete repository gaps (see §1.2).
- **Stale sources:** earlier planning descriptions predate #1289 and name
  module migration files; `cronusflow-data-ef-core.md` status and
  `organization-workforce-governance.md` status are stale. The current code
  and this design are authoritative for planning.

### 15.2 Unresolved decisions (must be cleared before or during Phase 0)

1. Pricing, plans, trial length, overage and whether customer provider keys
   are allowed. **Policy recorded 2027-01-01:** `P0-COM-1` approves the small
   plan catalog, provider-key policy, feature-gating floor and grace policy
   (#1327); `P0-COST-1` (#1303) records the cost model; numeric prices, trial
   length, included limits and overage rates remain `P0-COM-2` deferred until
   the named owner approves values.
2. Final hosting region/data-residency commitments, identity and billing
   provider relationship (#1300). **Recorded 2027-01-01:** initial customer
   data stays single-region `us-east-1` with vendor metadata/backup disclosure
   (`P0-REG-1`); WorkOS AuthKit preferred with Auth0 fallback (`P0-ID-1`);
   Paddle preferred as MoR with Stripe Managed Payments + Metronome fallback
   (`P0-BILL-1`). These are directions subject to DPA/contract review; the
   pilot hosting target, managed SQL Server, object storage and secret
   manager/KMS remain approved under `P0-RAW-5`. No broader residency
   promise or vendor account exists.
3. Identity provider(s) and MFA method; SAML/SCIM timing. **Resolved as
   direction 2027-01-01 under `P0-ID-1`:** WorkOS AuthKit preferred, Auth0
   fallback, separate workforce OIDC with mandatory MFA for platform
   operators, MFA for account owners, SAML/SCIM in Phase 7 after a separate
   approval.
4. Whether to run a dedicated hosted pilot before pooled GA. **Deferred
   2027-01-01 under `P0-PILOT-1` (#1324):** do not run it before pooled
   MVSR; revisit only with a paid design-partner commitment, approved gates,
   exit plan and budget.
5. Support/SLA commitments, staffing and on-call model. **Planning assumptions
   recorded 2027-01-01 under `P0-SUPPORT-1` (#1302):** current best-effort
   GitHub-only support remains; no SLA or 24x7 is offered; hosted GA requires
   a named support lead, backup/on-call, published channel and funded plan.
6. Legal/licence, privacy, DPA and compliance scope. **Scope and launch gate
   recorded 2027-01-01 under `P0-LEGAL-1` (#1302):** counsel must review
   licence/terms/privacy/DPA/subprocessors/refunds/residency/support wording;
   `LICENSE` remains proprietary/all-rights-reserved; no legal clearance or
   compliance certification is claimed.
7. Which modules launch in hosted mode first if progressive enablement is
   needed. **Resolved 2027-01-01 under `P0-LAUNCH-1` (#1322):** progressive
   gates for Organization/account, the raw `runs.db` slice, then each
   remaining module; all hosted areas are disabled by default until their
   proof, security review and approvals pass.
8. How account roles and organization ownership transfer interact for
   multi-organization accounts. **Resolved 2027-01-01 under `P0-ACCT-1`
   (#1330):** account-level billing for multi-organization accounts, separate
   account roles with no implicit organization data access, account-only
   metadata visibility, and a platform-assisted consented/audited transfer
   runbook (self-service transfer after MVSR).
9. Retention, export window, cooling-off and deletion evidence policy.
   **Resolved 2027-01-01:** `P0-DEL-1` (#1328) records 30-day cooling-off/
   export and verified deletion certificate; `P0-RAW-2` (#1306) records
   diagnostic/operational retention and export scope; `P0-RAW-3` (#1304)
   records project archive membership and overwrite cleanup. Backup/restore
   validation and `P0-RAW-4` are recorded 2027-01-01 under #1305
   ([report](../reports/backup-recovery-export-deletion-validation-2027-01-01.md));
   hosted lifecycle implementation is in `main` (#1353–#1358); managed cloud
   restore drills moved to Phase 9 (#1359/#1360 closed as deferred).
10. Confirmation of the single-region initial-launch assumption and final DR
    targets. **Single-region initial customer data recorded 2027-01-01 under
    `P0-REG-1`:** AWS `us-east-1` with vendor metadata/backup disclosure and
    no broader residency promise. **Backup/DR targets recorded 2027-01-01
    under `P0-RAW-4` (#1305):** 7-day SQL Server PITR pilot window plus daily
    encrypted snapshots 30 days, pilot RPO 15 min / RTO 8 h (until measured),
    separate tenant tier same baseline with per-tenant restore, PostgreSQL
    equivalent when selected, SQLite file snapshots self-hosted/dedicated,
    per-organization logical export separate, self-hosted unchanged. Managed
    restore drill and provider settings moved to Phase 9; #1323 is closed and
    tracked in the external-dependency backlog, and the gate remains blocked
    until an approved cloud account exists.

### 15.3 Issue #1290 acceptance criteria mapping

| Acceptance criterion | Where addressed |
|---|---|
| Existing implementation and relevant design decisions reviewed and cited | All five documents cite code paths and design decisions; see architecture §2, domain §2, security §1, commercial §2. |
| Current SaaS readiness, partial capabilities, gaps and unverified assumptions distinguished | Architecture §2 and §2.1; roadmap §1.2 and §15.2; security §1.3 and §6.1. |
| Deployment and tenant-isolation options compared with justified recommendation | Architecture §3 and §5.4; domain §3; security §3. |
| Domain entities, ownership boundaries and lifecycle responsibilities defined | Domain model §3–§6. |
| Identity, authorization, support access and human/AI authority boundaries addressed | Security model §4–§5; domain §3–§4. |
| Subscription, entitlement, metering and billing responsibilities defined | Commercial model §3–§6. |
| Hosting, operations, backup, recovery and security requirements documented | Architecture §5–§7; security §3, §5, §7; roadmap Phase 4 and 8. |
| Threat model and security verification plan included | Security model §6–§7. |
| Phased roadmap with dependencies, risks, acceptance criteria, evidence-based estimates | Roadmap §1–§14. |
| Documents reviewed for consistency, contradictions, over-engineering, unresolved decisions | §15; each document's consistency notes. |
| No application code, schema, dependencies, implementation branches or implementation issues created | Only these five design documents and the documentation index entry are added; no product code, schema, dependencies or new issues. |

This roadmap is planning evidence, not a delivery commitment. Each phase
requires separately approved issues and independent review before any
implementation begins.
