# SaaS Phase 3 data-plane acceptance evidence (2027-01-02)

Status: **acceptance evidence for `P3DP-21` (#1491) and Phase 3 tracker
[#1492](https://github.com/schbubba/CronusFlow/issues/1492).** This record maps
every roadmap §5 criterion to existing tests, design contracts and live SQL
Server CI evidence for the hosted data-plane foundation implemented under
`P3DP-01`–`P3DP-20` (#1471–#1490), and records the remaining test gaps. It does
not enable hosted traffic, billing or pooled routes. Self-hosted SQLite
behavior stays unchanged. The PostgreSQL pooled option (#1326) and managed RDS
proof (#1323/#1359/#1360) remain deferred.

Related records:
[module SQL Server provider foundation](../design/module-sqlserver-provider.md),
[hosted tenant scope and secrets](../design/hosted-tenant-scope-and-secrets.md),
[hosted object storage and tenant export](../design/hosted-object-storage-and-export.md),
[hosted shared state](../design/hosted-shared-state.md),
[hosted leased queue and usage snapshots](../design/hosted-queue-and-usage.md),
[raw-store SQL Server provider foundation](../design/raw-store-sqlserver-provider.md),
[Phase 3 SQL Server re-plan checkpoint](phase3-sqlserver-replan-2027-01-02.md),
[Phase 2 acceptance evidence](saas-phase2-acceptance-evidence-2027-01-02.md) and
[SaaS implementation roadmap](../design/saas-implementation-roadmap.md) §5.

## 1. Evidence baseline

- The Phase 3 implementation baseline is PR #1494, squash-merged to `main` as
  `2fe18e890995a9e0f06e000665fa053f9f9665e3` on 2027-01-02. It contains
  #1471–#1490 and the default-off host composition. This acceptance change
  starts from that commit.
- Implementation CI evidence is run
  [53348321783](https://github.com/schbubba/CronusFlow/actions/runs/53348321783)
  on PR #1494 head `1b71b1f7`. Required `Python tests`, `OpenAPI drift`,
  `C# client` and `Module SQL Server schema` passed, and `Raw store SQL Server
  schema` passed.
- `Module SQL Server schema` runs live temporary SQL Server 2022 databases for
  `Phase3SqlServerFoundationTests` and the hosted data-plane suites. Its gate
  fails when `executed = 0`, `skipped != 0`, `failed != 0` or any
  `NotExecuted` result is present. `Raw store SQL Server schema` applies the
  same no-skip, non-empty gate to `RawStoreSqlServerTests`,
  `RawStoreHostedLifecycleTests` and `RawStoreSqlServerCatalogueTests`.
- The same jobs rerun module and raw-store SQLite plus
  `ArchitectureBoundaryTests` regression suites. The `C# client` job runs the
  full offline `CronusFlow.Tests` suite and checks the .NET coverage baseline
  in [coverage-baseline.json](../quality/coverage-baseline.json).
- The separate `Organization SQL Server schema` job failed on the same run for
  the known pre-existing cause recorded in §4. This report does not claim that
  job passed.

## 2. Roadmap §5 acceptance criteria map

| # | Roadmap §5 criterion | Evidence | Result |
|---|---|---|---|
| 1 | SQL Server schema parity for each module on live temporary SQL Server, with required CI | `Phase3SqlServerFoundationTests` initializes and validates all eight module providers (Platform, Workforce, Operations, Calendar, Email, Databases, Reporting, Webhooks), checks triggers/filtered indexes/CHECK constraints/computed columns/collation and rejects schema tampering (grant option, identity change, foreign-key action change, computed-column change). `Module SQL Server schema` runs live SQL Server 2022 with the non-empty/no-skip gate. Provider boundaries are recorded in [module-sqlserver-provider.md](../design/module-sqlserver-provider.md). | **Passed with scope note:** schema/catalog/trigger/constraint parity is proven for all eight modules. No module EF schema defines a telemetry store, so telemetry behavior is not applicable. Row-version constraints are exercised in Databases version/trigger tests; module lease columns are schema-validated, and live lease semantics are covered under criterion 5. PostgreSQL option tests remain deferred with #1326. |
| 2 | RLS as the non-owner application role for every tenant-scoped table; missing policy fails schema validation; context reset tested | `Phase3SqlServerFoundationTests` proves the platform role boundary, module RLS isolation, seed rows and startup schema-policy validation. `RawStoreSqlServerTests` and `RawStoreSqlServerCatalogueTests` cover every raw-store tenant table, direct organization keys, non-owner role boundary and policy catalogue. `HostedSecretManagerTests` covers hosted-secret RLS. `HostedSecretHostTests` covers cross-tenant secret denial. Live SQL jobs passed. | Passed for module and raw-store tenant tables. |
| 3 | Repository scope tests and a code/test guard for new repositories | `HostedDataScopeTests` requires explicit organization/trusted scope and rejects missing, wrong and client-supplied scope. `HostedLoopHandlerTests` covers trusted/tenant scope fail-closed requirements. `RawStoreHostedLifecycleTests.New_hosted_raw_store_writers_require_the_scoped_writer_marker` fails new public writer/repository/service/worker types that lack explicit scope and rejects `HttpContext`/client scope use in the raw-store SQL project. `ArchitectureBoundaryTests` runs in the live jobs. | Passed. |
| 4 | Object storage tenant prefixes, signed URL scope/expiry, traversal refusal, quota and round trips | `HostedObjectStorageTests` covers tenant-prefix round trips, wrong-tenant and traversal refusal, secret refusal, quota, expiry and signed URL scope. `HostedUploadHostTests` covers hosted upload round trips and self-hosted local fallback. `HostedTenantExportTests` and `HostedExportProviderTests` cover encrypted tenant-prefixed export storage and provider round trips. Contracts are recorded in [hosted-object-storage-and-export.md](../design/hosted-object-storage-and-export.md). | Passed. No managed cloud object-storage proof is claimed. |
| 5 | Shared-state multi-process tests for idempotency, rate limits, leases, outbox dispatch, scheduler claims, OAuth state, tenant propagation and duplicate delivery | `HostedSharedStateTests` covers shared idempotency, rate limits, OAuth state, scheduler locks, merge/event state and runtime admission. `HostedJobQueueTests` covers tenant tags, idempotency, concurrent claims, lease expiry, heartbeat, retry/dead-letter, duplicate delivery and the generic leased worker. `HostedLoopHandlerTests` covers default-off worker behavior, scope mismatch/requirements, shared scheduler/merge/admission guards and idempotent job production. `HostedUsageSnapshotTests` covers leased idempotent snapshots. `HostedRouteSqlAcceptanceTests` proves shared SQL idempotency and rate-limit state survives a host restart. Concrete operations/webhooks/email/reporting outbox handlers are wired in `HostedLoopHandlers` and `WebCommand`, but no dedicated live multi-process test exercises their actual dispatch handoff. | **Partially verified with recorded gap:** shared stores, queue/lease mechanics and generic worker dispatch passed; concrete module outbox-handler dispatch is a recorded test gap in §4. |
| 6 | Raw-store isolation boundary decision is enforced and tested | `RawStoreSqlServerTests`, `RawStoreHostedLifecycleTests` and `RawStoreSqlServerCatalogueTests` cover SQL Server raw-store initialization, role boundary, RLS, organization keys, key widths, collation, pool reset, export catalogue membership and the scoped-writer guard. `Raw store SQL Server schema` passed its live gate and raw-store SQLite regression. Evidence is recorded in [raw-store-sqlserver-provider.md](../design/raw-store-sqlserver-provider.md). | Passed. |
| 7 | Self-hosted SQLite regression passes and hosted defaults remain disabled | The `C# client` offline suite passed. The live jobs passed module SQLite/architecture and raw-store SQLite/architecture regression. `HostedDataPlaneHostTests` proves the default-off host constructs no hosted components and keeps local stores; enabled configuration fails closed when incomplete. `HostedDataScopeTests` asserts hosted flags off by default. `HostedUploadHostTests` proves local-file fallback, `HostedSecretHostTests` keeps existing vaults without a hosted manager, and `RawStoreHostedLifecycleTests` keeps hosted raw-store areas disabled by default. | Passed. No hosted database dependency is required for self-hosted operation. |
| 8 | Connection context applied before queries, client cannot set it, no pool/exception leak, `SESSION_CONTEXT` reset, per-service/per-tenant caps and fail-closed missing/wrong context under the non-owner role | `Phase3SqlServerFoundationTests` covers bounded tenant-pool context set/clear on every exit path, client-scope rejection, same-tenant pool wait, pool exhaustion/concurrency caps and hosted-context integration. `RawStoreSqlServerTests` covers pooled session context reset. `HostedDataScopeTests` covers fail-closed scope. Live SQL jobs passed under non-owner roles. | Passed. |
| 9 | Hosted schema evolution: fresh/current/upgrade/incompatible/provider parity, pre-change snapshot, init lock, validator, rollback/restore and startup version gate | `Phase3SqlServerFoundationTests` covers manifests and ordered upgrade paths, provider mismatch, fresh/current idempotent initialization, Calendar 1→2 upgrade with restart/validator and newer-version rejection, initialization lock timeout/release, invalid-upgrade rollback, snapshot/restore to the pre-upgrade state and startup gate rejection of changed schema; startup and upgrade paths also reject older/newer versions. Self-hosted SQLite descriptors and regression remain unchanged; provider mismatch is rejected. | Passed for SQL Server and unchanged SQLite paths. PostgreSQL provider parity remains deferred with #1326. |
| 10 | Per-tenant `.sfexport` v1 export/restore: manifest hashes, complete content and secret exclusion, encrypted tenant-prefixed storage, signed URL/job expiry and verification/import into isolated staging | `HostedTenantExportTests` covers encrypted `.sfexport` round trips, manifest hashes, secret/platform/other-tenant exclusion, tamper verification, idempotent restore, wrong-tenant refusal, expiry and cancel, and default-off flags. `HostedExportProviderTests` covers Reporting, Organization and RawStore provider isolation and the Platform export runner. `HostedObjectStorageTests` covers tenant-prefixed storage and signed URL expiry. `RawStoreHostedLifecycleTests` verifies export catalogue/exclusion rules. | Passed. |

## 3. Cross-tenant negative coverage

Cross-tenant negative coverage is included in the criteria table above: module
and raw-store non-owner RLS and organization-key isolation, cross-tenant secret
route denial, job/worker scope mismatch and duplicate delivery, storage and
export traversal/wrong-tenant/tamper refusal, and secret/usage exclusion and
RLS.

## 4. Known gaps and follow-ups

- **Concrete module outbox-handler dispatch test gap:** the generic shared
  queue, lease, retry, duplicate-delivery and scoped-worker behavior is tested
  in `HostedJobQueueTests`, `HostedSharedStateTests` and
  `HostedLoopHandlerTests`, but no dedicated live SQL multi-process test
  exercises the concrete operations, webhooks, email or reporting outbox
  handler handoff in `HostedLoopHandlers`. No separate follow-up issue has been
  opened for this test gap yet; it should be added before those hosted loops
  are enabled in production.
- **Pre-existing `Organization SQL Server schema` CI failure:** on
  `main` and on run 53348321783, four `OrganizationSqlServerTestsRoleAccess`
  tests expect `dbo.cronusflow_schema`, while the Organization schema uses
  `dbo.storyforge_schema` (from main commit `28827b22`). A local reproduction
  gave 24 passed and 4 failed for that suite. Phase 3 did not modify the
  Organization schema and does not claim this job green. No separate
  follow-up issue has been opened yet; it needs a separate fix outside Phase 3.
- **Managed RDS proof remains deferred:** no approved AWS/Azure account,
  budget, credentials or restore drill exists. #1323 remains externally blocked
  and the remaining Phase 9 follow-ups are tracked under #1359/#1360. No
  managed RDS limits, restore drill or production readiness are claimed.
- **PostgreSQL pooled option remains deferred:** #1326 (`P0-PG-1`) stays out of
  scope; SQL Server forced RLS and non-owner evidence is the only pooled
  provider proof claimed here.
- **Hosted enablement stays gated:** all hosted data-plane flags remain
  disabled by default, with no hosted traffic, billing, plan enforcement or
  pooled routes enabled. Production ingress, runtime pools, observability,
  backup/PITR automation and deployment remain Phase 4 and Phase 9 work. No
  managed object-storage, KMS or secret-manager deployment proof is claimed;
  object storage and secret-manager evidence uses the tested adapters and
  local/test infrastructure.
