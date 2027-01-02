# Phase 3 SQL Server module conversion re-plan checkpoint

- **Date:** 2027-01-02
- **Scope:** Re-plan checkpoint required by #1471 (`P3DP-01`) after the first
  two module conversions, with the remaining four Phase 3 module conversions
  (#1477–#1480) included in the same batch.
- **Decision:** Continue module-by-module conversion on the shared
  `CronusFlow.Data.SqlServer` foundation. No change to the Phase 3 16–24 PM
  estimate is requested by this checkpoint; the risks below stay inside the
  existing SQL Server parity reserve and Phase 9 gate.

## What the first conversions showed

- **Platform (#1475)** and **Workforce (#1476)** re-used the shared provider
  base without changing their provider-neutral EF models or SQLite schema.
  Platform required only idempotent seed rows and role-boundary validation.
  Workforce needed an explicit organization-leading index on
  `workforce_bridge_runs`; the validator now fails closed when any tenant
  table lacks an organization-leading key or index.
- SQL Server check translation, bounded indexed strings, case-insensitive
  index collations and trigger ports are mechanical per module, but each
  module needs live two-tenant and trigger evidence rather than relying on
  another module's proof.
- The first four conversions also exposed two reusable hot spots that were
  absorbed once in the foundation: SQLite `length`/`trim`/`key`/`BLOB`
  translation and wide provider-message identity indexes (Email uses a
  bounded SHA-256 computed column). These reduced repeated per-module rework
  relative to the original module-by-module plan.
- Operations needed an explicit unscoped operational table
  (`business_event_maintenance`) and row-existence checks in triggers;
  Calendar needed a real 1→2 manifest step instead of a version bump only.

## Effort and risk changes

- **Effort:** The first two conversions fit the planned 1.5–3 PM per-module
  range, and the foundation work fits the 2–3 PM range. The remaining
  Operations/Calendar/Email/Databases conversions were completed in this
  batch using the same pattern; no additional Phase 3 scope beyond #1471–#1480
  was added.
- **Re-plan trigger:** The original R1 risk (SQL Server parity expanding
  Phase 3) did not trigger a rewrite of raw stores or a second business
  implementation. It did add validator checks for organization-leading paths
  and explicit default-off module feature flags, both inside #1471/#1472
  scope.
- **Remaining risks:** managed RDS build/storage/backup limits are still not
  proven (#1359/#1360 deferred to Phase 9); PostgreSQL forced RLS remains
  deferred under #1326; Reporting and Webhooks still need provider conversion
  (`P3DP-11`/`P3DP-12`); host routes, shared object storage and worker/runtime
  enablement remain later Phase 3 work. Hosted traffic, billing and pooled
  routes stay disabled.
- **Next checkpoint:** review again after the first two remaining module
  conversions that add host wiring or background/worker paths, or when the
  managed RDS proof is available.
