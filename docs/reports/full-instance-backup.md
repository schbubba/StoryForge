# Full-instance backup, restore and scheduled retention

This report covers the host implementation for issue #976. It records what was
implemented, how to operate it, and the verification that was actually run.

## What the feature does

- **Encrypted full-instance backup.** `FullInstanceBackupService` writes one
  `.sfbackup` file in the destination directory (default
  `<data>/backups/full`, or `--output`). A configured destination inside the
  data directory is rejected unless it is under the excluded `<data>/backups/`
  tree, so a custom destination cannot recursively include earlier archives. The
  archive contains consistent SQLite
  snapshots of `runs.db`, `app.db`, `operations.db`, `reporting.db`,
  `calendar.db`, `audit.db`, `inference.db` and `rate-limits.db` when present, plus
  `host-settings.json`, `projects/`, `organizations/` (including
  organization-scoped generated document bytes), `workflows/`,
  `workflow-builder/` (excluding `tmp`), `certs/`, `secrets/`,
  `capabilities/`, `auth.log` and `logs/`. It excludes `backups/`, `diagnostics/`, partial backup staging,
  `setup-token` and the backup status/lock files.
- **Integrity manifest.** `manifest.json` lists every payload file with its
  size and SHA-256. The manifest also records the format name and version,
  creation time, host and .NET versions, exclusions and the verified audit
  chain summary (event count and sequence range; no event content or secrets).
- **Encryption.** The whole zip payload is encrypted with AES-256-GCM under a
  key derived from the passphrase with PBKDF2-HMAC-SHA256 (310,000 iterations,
  16-byte random salt). The header magic, version, iteration count, salt and
  nonce are authenticated as associated data. No plaintext SQLite database,
  report file or vault marker is written to the destination archive.
- **Passphrase handling.** A passphrase is required and has a minimum length of
  12 characters. It comes from `STORYFORGE_BACKUP_PASSPHRASE`, an owner-only
  file (`--passphrase-file`, `StoryForge:Backup:PassphraseFile` or
  `STORYFORGE_BACKUP_PASSPHRASE_FILE`), never as a command-line value. The
  passphrase and key material are not logged or returned. On Linux and macOS a
  passphrase file readable by other users is refused.
- **Restore.** `backup restore` decrypts and validates in a sibling staging
  directory before committing: archive format and header, safe zip extraction
  with zip-slip rejection and duplicate-path rejection, manifest hash and size
  checks for every file, audit chain verification and SQLite integrity/  foreign key checks. Every non-empty `projects.organization_id` and every
  calendar table `organization_id` must exist in the restored `organizations`
  table, including when that table is empty or absent. It refuses a non-empty
  or live data directory and never auto-restores over live state. A failed
  validation leaves the destination untouched.
- **Audit handling.** `audit.db` is verified before and after it is copied. A
  broken audit chain stops the backup. Restore verifies the restored chain and
  checks that its event count matches the manifest. The encrypted archive is
  the protected audit copy; `audit.db` is never placed in the archive in
  plaintext.
- **Schedule and retention.** Policy is bound from `StoryForge:Backup` or
  environment variables:

  | Setting | Environment variable | Default |
  | --- | --- | --- |
  | `Enabled` | `STORYFORGE__BACKUP__ENABLED` | `false` |
  | `IntervalHours` | `STORYFORGE__BACKUP__INTERVALHOURS` | `24` |
  | `RetentionCount` | `STORYFORGE__BACKUP__RETENTIONCOUNT` | `7` |
  | `Destination` | `STORYFORGE__BACKUP__DESTINATION` | `<data>/backups/full` |
  | `PassphraseFile` | `STORYFORGE__BACKUP__PASSPHRASEFILE` | unset |

  The host runs a background loop that checks once a minute and starts a backup
  when enabled and the interval since the last attempt has passed. It does not
  block startup or shutdown. After each successful backup, old `.sfbackup`
  files beyond `RetentionCount` are deleted. The loop records failures in
  `<data>/backup-status.json` and keeps running. If the status file cannot be
  written, the service logs a sanitized warning and keeps the attempt time in
  memory, so the loop does not create a new archive every minute.
- **Status and diagnostics.** `<data>/backup-status.json` holds the last
  attempt, success and failure times, last backup id and size, sanitized error,
  schedule flags and retention count. Absolute paths, passphrases and keys are
  removed. The diagnostics bundle includes the same sanitized `backup` object.
  `backup status` shows it from the CLI. **Settings > Full-instance backups**
  uses the read-only `GET /api/settings/full-instance-backups` route (scope
  `read`, permission `installation.read`) to show schedule flags, last results,
  sanitized error and the encrypted `.sfbackup` archive list. The panel states
  that restore is CLI-only and that the separate Partial host backups panel is
  partial. No
  route accepts a passphrase or returns a secret or absolute path.
- **CLI.** `StoryForge.App backup create|list|status|restore` is wired into the
  console entry point. Exit codes match the audit command: `0` success, `2`
  usage, `3` safe failure. `--json` prints machine-readable records without
  secrets or absolute paths in backup metadata.

### Difference from existing backups

- **Partial host backup** (`HostBackupService`, `/api/settings/backups`) stays
  unchanged and remains a partial backup: it scrubs connection tables and
  diagnostics and excludes `inference.db`, `audit.db`, `rate-limits.db`,
  certificates, logs, `auth.log` and vault files. It is not a
  full-instance backup.
- **Project backup** (`project backup`) stays project-only and omits
  operations and other instance data.
- **Full-instance backup** is the recovery artifact for disk loss, migration or
  an upgrade rollback that needs all state. Keep the partial backup label in
  UI/docs so a partial archive is never described as full-instance.

### Vault and credentials

Vault files (`secrets/vault.json`, `secrets/vault.key`) are included inside the
encrypted full-instance archive. On the same OS user and machine they restore
along with the rest of the data directory. Moving an instance to another
machine or OS account needs the Python vault's passphrase-protected export and
import CLI, because an OS-credential-store-wrapped vault key (for example
Windows DPAPI) is bound to the original account. See the vault recovery report
from the Python vault workstream for the export, import and key rotation
commands. Test and operator credentials are never printed in status,
diagnostics, logs or restore output.

### Calendar data

- `calendar.db` is the separate platform calendar store. It holds native
  calendars, events, occurrence exceptions, participants, reminders,
  publication feeds, provider connections (only `vault://` secret references),
  sync bindings, sync mappings, sync conflicts and the sync outbox. Ordered
  additive migrations through version `3` are recorded in `schema_migrations`.
  It never reads or writes another module database; the host supplies a narrow
  directory port for organization, user and project checks.
- Full-instance backup includes `calendar.db` and restore validates its
  organization references against the restored `app.db` organizations table.
  Organization removal purges all calendar rows and secret references for that
  organization alongside operations data, and host `--reset-owner` removes all
  calendar rows while keeping the database file and project/run data.
- Retention uses named constants in `CalendarRetention`: cancelled events,
  revoked feeds and resolved conflicts stay for 30 days; sync mapping
  tombstones stay at least 30 days and are purged only after both sides agree or
  the binding is removed; terminal outbox history (succeeded/failed) purges
  after 30 days while pending, dispatching and unknown items are kept.
- `CalendarStoreTests` and `CalendarStoreSyncTests` cover migrations and
  additive v1 to v3 upgrade, schema integrity, organization isolation,
  directory-port scope checks, event children and version conflicts, hidden
  cancelled events and retention, feed/connection revoke retention, mapping
  tombstones, conflicts, outbox lease recovery and single-claim concurrency,
  organization purge and full purge. `CalendarStoreBackupTests` seed
  `calendar.db` rows, restore a full-instance backup, verify restored rows, and
  assert restore fails when calendar organization references are missing from
  `app.db` or the table is absent. Host tests also assert organization removal
  and `--reset-owner` purge calendar data.

### Reporting data, organization documents and snapshot cleanup

- `reporting.db` contains reporting definitions/templates, generation jobs,
  source references, audit outbox rows and bounded input snapshots.
  Organization-scoped generated documents live under
  `<data>/organizations/<organizationId>/documents/` and project-scoped
  generated artifacts live in project artifact storage under `<data>/projects/`.
  Full-instance backup includes all of them; the partial host backup does not
  include `reporting.db` or the organization document tree.
- Expired snapshot cleanup is **manual**, with no scheduled background job:
  `StoryForge.App reporting cleanup-snapshots --data <dir> [--json]`. It marks
  expired snapshots and clears their snapshot bytes, keeping generation
  metadata, audit and generated documents. Run it during maintenance, normally
  with the host stopped, and verify the JSON count. A backup taken after
  cleanup preserves the expired/cleared state, so a restore does not resurrect
  cleared snapshot content.
- `ReportingStoreBackupTests` in `dotnet/tests/StoryForge.Tests` seed
  `reporting.db` with a project generation and an organization-scoped document,
  create a full-instance backup, restore it into an empty directory and assert
  the restored reporting rows, a project artifact file under
  `projects/proj_1/artifacts/` and organization document bytes match. A second test runs the manual cleanup command twice (first run expires
  one snapshot, second run expires none), then verifies the expired snapshot
  state and cleared bytes survive backup and restore. The restore validation
  also checks SQLite integrity/foreign keys and project organization references
  for the restored databases.

## Operational assumptions

- **Backup consistency:** each SQLite database is copied with SQLite's online
  backup API, so each individual database is consistent while the host runs.
  A full-instance backup is intended for a maintenance window or graceful stop.
  Stop or quiesce writers first when a cross-database point-in-time snapshot
  matters. Never restore while the host or runtime is running.
- **RPO/RTO:** with the default schedule and daily interval, the expected
  recovery point is up to 24 hours of data (shorter with a smaller
  `IntervalHours`). Recovery time depends on archive size, disk speed and the
  verification pass. These are planning assumptions, not a service-level
  guarantee.
- **Restore runbook (outline):** stop the host and runtime; keep the old data
  directory aside; create or choose an empty directory; run `backup restore`
  with the passphrase file; verify `audit verify`; start the host with `--data`
  pointing at the restored directory; check `/api/health/ready` and
  `/api/projects`. For a move to a different OS or user, also run the vault
  export/import flow before starting the runtime.
- **Secrets:** back up the passphrase separately from the archive. Losing it
  makes the archive unrecoverable. Do not put the passphrase in shell history,
  logs, tickets or the repository. Protect the destination with owner-only
  permissions and normal backup media controls.

## Verification

### Local tests

Run in the active worktree after the shared test project compiled:

```
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj -c Release \
  --filter "FullyQualifiedName~FullInstanceBackup"
```

Local result on 2026-12-23 (Windows, .NET 8 build): **12 passed, 0 failed** for
the focused `FullInstanceBackup` tests. The related regression filter
(`HostBackup`, `DiagnosticsApiTests`, `DiagnosticsBundleRuntimeTests` and the
new backup tests) passed **39 passed, 0 failed**. A direct CLI smoke also
created, restored and reported status for a temporary data directory. The
focused tests cover:

- round-trip fidelity for every named database, directory and file, including
  vault/certificate markers, exclusion of partial backups, diagnostics and
  builder `tmp`, and archive ciphertext checks;
- wrong passphrase, tampered archive, corrupt archive, manifest SHA-256
  mismatch, duplicate zip paths and path traversal rejection;
- restore refusal on a non-empty/live directory and untouched empty destination
  after a failed restore;
- restored project and calendar organization references against realistic
  `organizations` tables: a valid reference passes, a null reference passes,
  and a missing organization fails with an empty or absent organizations table;
- calendar rows, including event children, feeds, connections, sync state and
  outbox entries, round-trip through full-instance backup and restore;
- destination validation rejecting relative, `.` and nested paths inside the
  data directory while allowing `<data>/backups/` and external paths;
- retention cleanup keeping the newest `RetentionCount` archives;
- scheduled due check, interval suppression, next-run calculation, sanitized
  failure status without paths or passphrases, and retry suppression when the
  status file cannot be written;
- a restored data directory starting the real host and keeping the seeded
  project and audit chain;
- CLI create/list/status/restore output and usage exit code;
- diagnostics bundle redaction and inclusion of the sanitized backup status.

Existing `HostBackupService`, `HostBackupApiTests` and
`HostBackupDiagnosticsTests` remain unchanged and still cover the partial host
backup.

### CI clean-instance drill

The acceptance scripts build a real package, start its host, seed a project,
organization, marker file and audit events, create an encrypted backup, restore
it into a clean directory, start the restored host, verify the project and
audit chain, and confirm tampered and live-directory restores are refused:

- `scripts/full-backup-acceptance.sh --python-runtime <python-prefix>`
- `pwsh -File scripts/full-backup-acceptance.ps1 -PythonRuntime <python-prefix>`

The `Full backup acceptance (ubuntu-latest)` and `Full backup acceptance
(windows-latest)` jobs in `.github/workflows/ci.yml` run the matching script on
Linux or Windows. Each job checks out the repository, sets up .NET 8, Python
3.11 and Node 24, builds the UI with `npm ci --no-audit --no-fund` and
`npm run build`, and passes `--python-runtime "$(python -c 'import sys; print(sys.prefix)')"`
on Linux or `-PythonRuntime` from `python -c "import sys; print(sys.prefix)"` on
Windows with a 40-minute timeout.

### Local and CI verification

- The read-only Settings endpoint and UI were covered by focused .NET API tests
  (`FullInstanceBackupApiTests`) and Settings component tests on 2026-12-23:
  empty status, sanitized status/error and archive list, no absolute path in
  the response, help text separation from the partial host backup, and
  OpenAPI route/schema coverage.
- The Windows real-package acceptance script was run locally on 2026-12-23 and
  passed (`full-backup-acceptance: ok`), including backup, clean restore,
  restored-host project check, tampered-archive refusal and live-directory
  refusal. The initial CI run exposed that the project was seeded before the
  organization was active; both scripts now create the organization, make it
  active, create the project in it, and check project visibility before and
  after restore.
- The Linux package script path was not run locally (no Linux environment in
  this worktree); the `Full backup acceptance` CI jobs run both paths on Linux
  and Windows. Their host backup/restore steps are covered by the focused .NET
  tests.
- The Windows PowerShell script also replaces inline Python archive checks with
  .NET byte/string checks and handles expected failed restore commands; it
  passed locally on Windows PowerShell 5.1, and the Windows CI job runs it with
  PowerShell 7.
- A physical clean machine, Windows service installation, and remote runtime
  data directory are out of scope for this report.
- Portable vault export/import/rotation across OS accounts is verified by the
  Python vault tests, not by copying `vault.key` across machines.

## Known limits

- The whole archive is decrypted in memory during restore; very large
  instances need enough free memory for the compressed archive and the
  extracted payload. Split or increase host memory for multi-gigabyte
  deployments.
- Restore is CLI-only on purpose. The UI continues to expose the partial host
  backup and diagnostics shows the sanitized full-backup status.
- The destination directory is not pruned if deletion fails because another
  process holds a file; the next successful backup retries the pruning list.
- Full-instance backup is not an automatic upgrade/rollback mechanism; use the
  documented install/upgrade flow and restore only as a recovery step.
