# Reporting audit durability follow-up

Date: 2026-12-25

Base revision: `a4ff642` (`origin/main` when the follow-up started)

Status: the two crash-window audit gaps from the R11 review are closed. Report
generation terminal lease recovery and completion audit events now share one
durable outbox in `reporting.db`, and replay is idempotent through deterministic
audit event ids.

## Gap closure

- Reporting schema migration 4 (`reporting_generation_audit_outbox`) adds the
  durable generation audit outbox table. One outbox row stores the organization,
  deterministic event id, generation id, event type, action, outcome, normalized
  metadata JSON and timestamps.
- `CompleteGenerationJob` accepts an optional `ReportGenerationAuditRequest` and
  inserts the generated-event outbox row in the same SQLite transaction as the
  completed job transition. A crash after completion can no longer lose the
  `report.generated` audit event, including when a regenerate job reuses an
  existing artifact version and has no pending artifact row to reconcile.
- Terminal lease recovery inserts failed or cancelled audit outbox rows in the
  same transaction as `RecoverExpiredWithin` state transition. The former
  post-transition service audit call is removed.
- The worker drains pending outbox rows at the start and end of each
  `RunWorkerOnce` tick, so durable rows also drain when no job is runnable. A
  row is deleted only after `AuditTrail.Record` accepts or spools it. When the
  audit store is unavailable, `AuditTrail` spools the submission to the host
  audit outbox (`audit-outbox.ndjson`) and returns, so the row is deleted after
  the durable spool write. The row stays for the next tick only when spooling
  also fails or no spool path exists.
- Stored metadata is validated when the outbox row is inserted; invalid
  metadata fails the transition transaction instead of silently skipping the
  audit row. A row that cannot be accepted during delivery (for example a
  conflicting event id or invalid envelope value) is dropped so one poison row
  cannot block later delivery or report job processing.
- Event ids are deterministic per generation id and event type. Replaying a row
  after a crash between audit write and row deletion produces the same payload
  and event id, which the audit store treats as a duplicate rather than a new
  event.
- The terminal cancelled recovery event uses the allowed `success` audit
  envelope outcome and keeps `outcome: cancelled` in reporting metadata. The
  old envelope value was rejected by the audit contract.
- Pending-artifact reconciliation no longer writes a second generated audit
  event; completion audit delivery now comes only from the outbox row committed
  with job completion.

## Tests added

- `dotnet/tests/StoryForge.Tests/ReportingGenerationTests.cs` adds
  `Reporting_terminal_lease_recovery_audit_is_durable_and_idempotent` and
  `Reporting_reused_artifact_completion_audit_is_durable_and_idempotent`.
  The tests simulate a crash after the state transition and before audit
  delivery, verify the pending outbox row, verify delivery after restart or
  worker drain, assert exact audit metadata, and replay the stored outbox row to
  confirm one audit event remains.
- The reused-artifact test also inserts a rejected poison outbox row and
  verifies the worker drains around it.
- Reporting migration assertions now expect migration 4
  (`reporting_generation_audit_outbox`).
