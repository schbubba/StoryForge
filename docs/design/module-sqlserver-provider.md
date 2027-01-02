# Module SQL Server provider foundation

Status: implemented for all eight Phase 3 module hosts on 2027-01-02
(#1471–#1482). This record describes the shared hosted SQL Server provider
boundary and the per-module schema, RLS, upgrade and tenant-pool contracts.
It does not enable hosted traffic, billing or pooled routes. Verification is
recorded in the [Phase 3 acceptance evidence report](../reports/saas-phase3-acceptance-evidence-2027-01-02.md).

## Provider boundary

- `CronusFlow.Data.SqlServer` holds the reusable provider base, options,
  dialect, model customizer, schema definition/applicator/validator, schema
  manifest and upgrade runner, role provisioning, tenant context and bounded
  tenant pool. It reuses the `CronusFlow.Data` module descriptor and schema
  initialization contracts and does not change the self-hosted SQLite path.
- Each optional host module project keeps its EF model in the existing
  provider-neutral `*.Data` project and adds a thin provider project:
  `CronusFlow.Platform.Data.SqlServer`, `CronusFlow.Workforce.Data.SqlServer`,
  `CronusFlow.Operations.Data.SqlServer`,
  `CronusFlow.Calendar.Data.SqlServer`, `CronusFlow.Email.Data.SqlServer`,
  `CronusFlow.Databases.Data.SqlServer`, `CronusFlow.Reporting.Data.SqlServer`
  and `CronusFlow.Webhooks.Data.SqlServer`.
- A module provider exposes its module name, schema version, descriptor
  (`Provider = SqlServer`), manifest, schema initialization, validation,
  role provisioning, startup version gate and upgrade entry points. Module
  startup fails closed for an unsupported provider, a mismatched module or
  schema version, an older or newer stored schema version, or an invalid
  upgrade chain.
- The existing `CronusFlow.Organization.Data.SqlServer` path and the raw-store
  SQL Server port remain separate reference paths. Reporting and Webhooks use
  the same foundation through `P3DP-11` and `P3DP-12`.

## Schema parity

The shared model customizer translates SQLite check expressions, bounds
SQL Server key/index and timestamp columns, applies explicit binary collation
and falls back to `nvarchar(128)` for unbound indexed strings. Wide primary
keys switch to nonclustered primary keys. Module customizers add computed
columns, filtered/unique indexes and explicit case-insensitive collations:

- Platform initializes the control-plane tables and idempotent `data_regions`
  seed rows. It has no tenant RLS; the platform role gets DML and the tenant
  role is denied.
- Workforce adds two append-only lifecycle triggers and an
  organization-leading index for `workforce_bridge_runs`.
- Operations adds seven triggers, an unscoped `business_event_maintenance`
  table, computed/expression indexes and case-insensitive name collations.
- Calendar keeps schema version 2 and the manifest step
  `calendar_v1_to_v2_org_binding_external`, which creates the
  tenant/binding/external event lookup index.
- Email adds case-insensitive unique name indexes and replaces the too-wide
  provider-message identity index with a bounded SHA-256 computed column
  `provider_message_id_hash` (`varbinary(32)`), keeping the full provider
  message id on the row.
- Databases adds filtered unique name indexes and four triggers for
  published-query and saved-query version immutability.
- Reporting adds published-version immutability triggers, tenant keys and the
  unscoped `reporting_cleanup_state` table.
- Webhooks adds case-insensitive unique active-name indexes; its schema
  includes tenant-keyed subscription, inbound-receipt, delivery and idempotency
  constraints validated by the shared schema validator.

The validator compares the live SQL Server catalog with the EF design-time
model and fails closed on missing, extra or changed tables, columns, defaults,
keys, indexes, key widths, foreign keys, checks, triggers, RLS policies,
organization-leading access paths, role grants and identifier lengths. It
also refuses to run under a non-owner runtime role.

## RLS, roles and tenant context

- `dbo.fn_cronusflow_tenant_predicate` is schema-bound and compares
  `organization_id` with `SESSION_CONTEXT(N'organization_id')`; it returns no
  row for missing, empty or wrong context.
- `dbo.TenantIsolationPolicy` adds `FILTER`, `AFTER INSERT BLOCK` and
  `AFTER UPDATE BLOCK` predicates for every organization-scoped table.
- `storyforge_module_owner` is the owner/migration role; `storyforge_tenant_app`
  is the non-owner tenant application role; `storyforge_platform` is the
  platform role. Runtime roles cannot alter schema, grant permissions or
  reach platform tables.
- `CronusFlowSqlServerTenantPool` bounds service and per-tenant connections,
  requires a verified scope (client-supplied organization IDs are rejected),
  sets `SESSION_CONTEXT` inside the transaction and clears it on commit,
  rollback, exception, cancellation and disposal with a non-cancelled token.
  `TenantContext` supplies the verified ambient scope when present.

## Hosted schema upgrade procedure

Each module has a `CronusFlowSqlServerSchemaManifest` with provider
`sqlserver`, schema version and ordered one-version upgrade steps. Each step
id and SQL body has a checksum; the manifest has a deterministic hash. There
is no migration-history API (D8).

`UpgradeAsync` takes the session-scoped `sp_getapplock` schema lock, checks
the owner/migration role, reads `storyforge_schema`, rejects provider,
newer-version and unrecognized-schema mismatches, and requires an ordered step
path. It creates a `CronusFlowSqlServerBackupSnapshotProvider` pre-change
backup, runs all steps and the schema-version update inside one transaction and
validates the upgraded schema before commit. A failed validation or SQL step
rolls back the transaction; startup and `InitializeAsync` reject an older
schema until the approved upgrade is applied.

Rollback/restore procedure (exercised by the Phase 3 SQL Server tests):

1. Stop the host or keep it in the startup-gate failure state.
2. Restore the snapshot recorded in `SnapshotReference` with
   `RESTORE DATABASE [<database>] FROM DISK = N'<snapshot>' WITH REPLACE` after
   switching the database to `SINGLE_USER`; return it to `MULTI_USER`.
3. Set the module feature flag only for the intended deployment, then run the
   module's `ValidateStartupAsync` and `ValidateCurrentSchemaAsync` under the
   owner/migration role and confirm the expected schema version and validation
   result before resuming traffic.

## Feature flags and guardrails

The eight module hosts are disabled by default through
`CRONUSFLOW_HOSTED_MODULE_<MODULE>_ENABLED` (`platform`, `workforce`,
`operations`, `calendar`, `email`, `databases`, `reporting`, `webhooks`).
Only an explicit `true` or
`1` enables one module; unknown modules, unrelated variables and unset values
fail closed. Each module's `ValidateStartupAsync` checks its flag before it
opens a connection, then checks the schema version and revalidates the current
schema (columns and types, defaults, checks, computed columns, indexes,
triggers, security policy, permissions and role membership). No host route is
wired to these providers and global hosted traffic/billing remain disabled.
Self-hosted SQLite never reads these flags.

Managed RDS proof is not claimed (#1359/#1360 remain deferred), PostgreSQL
pooled RLS remains deferred under #1326, and no hosted traffic, billing or
pooled route enablement is part of this work.

## CI coverage

The required `Module SQL Server schema` CI job runs
`Phase3SqlServerFoundationTests` against a disposable SQL Server 2022 service
on port 14333, fails on skipped/failed/zero tests through the TRX counter gate,
and runs the matching self-hosted SQLite module tests and
`ArchitectureBoundaryTests` as regression coverage.

The re-plan checkpoint after the first two module conversions is recorded in
[the Phase 3 SQL Server re-plan report](../reports/phase3-sqlserver-replan-2027-01-02.md).
