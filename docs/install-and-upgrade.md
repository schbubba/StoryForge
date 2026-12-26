# Install, upgrade and roll back

The host ships as a folder distribution. It includes a self-contained .NET
runtime, so the target machine does not need .NET installed. A Python 3.11
runtime is bundled for the inference service. For task-based operator steps
see the [operator guide](operator-guide.md) and the
[self-hosted deployment guide](deployment-guide.md); for contract versions and
release rules see the [compatibility policy](compatibility.md).

## Build the package

Build the UI first:

```bash
cd ui
npm ci
npm run build
cd ..
```

Then package for the target platform. The Python runtime comes from the
operator; the script does not download it.

```bash
scripts/package.sh --runtime linux-x64 --python-runtime /opt/python-3.11
scripts/package.ps1 -Runtime win-x64 -PythonRuntime C:\Python311
```

Add `--version 1.2.3` or `-Version 1.2.3` to override the version. The default
comes from `dotnet/src/StoryForge.App/StoryForge.App.csproj`, or is `1.0.0` when
the project has no `<Version>`.

The publish runs from `dotnet/`, so it uses the SDK pinned in
`dotnet/global.json` and not the newest SDK on the machine.

A runtime-specific publish needs RID packages the repository lock files do not
carry. The package script writes a per-project publish lock under `obj/`, so
the checked-in `packages.lock.json` files cover normal builds and never change.

The result is `dist/storyforge-<version>-<runtime>.tar.gz` (or `.zip`) and an
unpacked folder. The layout is:

```
app/          self-contained host
ui/           built UI
workflows/    default workflow packages (archived story packages are not shipped)
python/       Python runtime from the operator
supply-chain/ SBOM and licence inventory when dist/supply-chain exists before packaging
VERSION
SIGNING.txt   signed or unsigned-local-build marker written by the package script
install.sh
install.ps1
```

## Supply-chain evidence for a release

The **SBOM and licence inventory** CI job publishes the CycloneDX SBOM and
third-party licence inventory for the exact commit as the
`supply-chain-evidence` artifact. The **Package build** CI job builds the sdist
and wheel, writes `release-evidence.json` with their SHA-256 checksums and the
checksums of the evidence files, and uploads all of them as the
`release-evidence` artifact. Use the artifact from the workflow run for the
commit that produced the release; do not combine evidence from different runs.

For a local package build, generate the evidence before packaging so
`scripts/package.sh` and `scripts/package.ps1` embed it under `supply-chain/`,
then run the generator again with `--artifact` so the external
`release-evidence.json` manifest binds the archive hash to the evidence:

```bash
dotnet restore dotnet/InferencePlatform.sln
python scripts/generate_supply_chain_evidence.py --output-dir dist/supply-chain \
  --source-revision "$(git rev-parse HEAD)"

scripts/package.sh --runtime linux-x64 --python-runtime /opt/python-3.11
python scripts/generate_supply_chain_evidence.py --output-dir dist/supply-chain \
  --source-revision "$(git rev-parse HEAD)" \
  --artifact dist/storyforge-<version>-linux-x64.tar.gz
```

Keep `sbom.cdx.json`, `licence-inventory.json`, `licence-inventory.md` and
`release-evidence.json` with the built package. When `dist/supply-chain` exists,
`package.sh` and `package.ps1` also write
`storyforge-<version>-<runtime>.tar.gz.sha256` or `.zip.sha256` covering the
archive and the embedded evidence files. The inventory covers locked
.NET, Python, npm and Capacitor bridge dependencies; it is engineering evidence,
not a legal clearance opinion. When the package includes a self-contained .NET
runtime or an operator-provided Python runtime, record the publish lock or
runtime manifest beside the release evidence; those contents are not in the
committed dependency locks. When a Python lock changes, refresh
`docs/supply-chain/pypi-licence-metadata.json` as described in
[supply-chain evidence and licence policy](supply-chain/README.md). The allowlist,
exception process, scope and known limits are in that document. The
vulnerability audit is a separate gate and does not mean licence clearance.

## Install

Linux:

```bash
./install.sh --package dist/storyforge-1.0.0-linux-x64.tar.gz
```

Windows:

```powershell
powershell -File install.ps1 -Package dist\storyforge-1.0.0-win-x64.zip
```

The product name is StoryForge. The default install root folders use historical
compatibility names:

- Linux: `${XDG_DATA_HOME:-$HOME/.local/share}/storivaraos`
- Windows: `%LOCALAPPDATA%\StorivaraOS`

Pass `--root <dir>` or `-Root <dir>` to choose another root. These folder
names are historical compatibility identifiers, not product branding. They stay
unchanged so an existing installation keeps its data and rollback works. The
legacy list is in the [brand decision](design/brand-decision.md).

The installer:

1. Copies the package to `<root>/versions/<version>`.
2. Points `<root>/current` at that version.
3. Starts the host on `127.0.0.1:5180` with `--data <root>/data`.
4. Opens `http://127.0.0.1:5180`.

Use `--no-start` or `-NoStart` to install without starting the host. The host
writes `<root>/data/logs/host-<date>.jsonl` itself, so a diagnostics bundle
includes it. The host deletes a dated log file once it is 14 days old. The
installer also captures stdout in `<root>/data/logs/host.log`, which it
truncates at each start. The separate legacy auth audit stream is
`<root>/data/auth.log`; a diagnostics bundle includes it as a clearly labeled
audit artifact, not as error history.

## Upgrade

Take an encrypted full-instance backup and an audit backup before an upgrade. See the
[operator guide](operator-guide.md#backups-and-restore).

Build and install the new version the same way. Each version gets its own
folder. User data in `<root>/data` is not changed by the installer, so runs,
approvals and the owner account survive an upgrade. A new host can still apply
forward-only database migrations on start; if a later rollback crosses a
schema change, restore the pre-upgrade backup with the older version as
described in the
[compatibility policy](compatibility.md#storage-migrations-and-rollback).

Before switching `current`, the installer copies directories from the previous
version's `workflows/` that are not present in the new version's `workflows/`
into the new version's `workflows/`. This preserves legacy builder-published
packages under the new version as installation packages and never overwrites a
directory shipped in the new package. The previous version keeps its copies,
so rollback still works. Legacy packages are not classified into an
organization automatically.

To make one organization-owned, stop the host, move its package directory from
the installation root (for example
`<root>/versions/<version>/workflows/<id>-v<version>/`) to
`<root>/data/workflows/<organizationId>/`, and start the host. Existing run
snapshots stay unchanged.

New default distributions do not include the archived `short-drama-episode` or
`short-drama-production` packages (issue #989). If a previous version installed
either package under its `workflows/` directory, the upgrade preserves that
copy in the new version's `workflows/` directory as described above. New
installations do not receive the archived packages. Package identities,
existing run snapshots and user data are unchanged, so no data migration is
needed. The source archive is under `archive/workflows/`; see the
[story-production scope decision](design/story-production-scope.md) and the
[archive README](../archive/workflows/README.md) for manual loading and
compatibility notes.

The host and the Python inference runtime must be paired. This host requires
wire contract `1.0.0` and workflow step contract `1.1.0` (a compatible `1.x`
runtime). `/v1/health` reports the step contract in
`details.workflow_step_contract_version`. If an older runtime is still running,
`/api/health/ready` reports `runtime` as `degraded` with the version mismatch
and `diagnostics` prints the same detail. Runs also check this contract before
they send a step and fail early with the same mismatch. Upgrade the host and
runtime together, and roll both back together. Do not mix an older runtime with
a newer host. For a remote runtime, install the new runtime, update the host
configuration if its address or token changed, restart the host, check
`GET /api/health/ready` and `diagnostics`, then stop the old runtime.

## Roll back

Linux:

```bash
./install.sh --rollback
```

Windows:

```powershell
powershell -File install.ps1 -Rollback
```

Rollback switches `<root>/current` to the previous version in
`<root>/history` and starts it. The installer leaves user data in place. If
the newer version migrated a database forward and the older build cannot read
it, stop the host, restore the pre-upgrade backup with the older version, then
switch `current` back. To go further back, run rollback again. Roll back the
Python runtime with the host; never mix a newer host with an older runtime.

## Data and ports

- `--data <root>/data` holds `runs.db`, `app.db`, `operations.db`, `calendar.db`,
  `reporting.db`, `audit.db`, `inference.db`, `rate-limits.db`, `host-settings.json`, `projects/`, `workflows/`,
  `workflow-builder/`, `logs/`, `backups/`, `diagnostics/`, `certs/`, `secrets/`
  (runtime vault when present), `capabilities/`, `backup-status.json`, and, when
  present, `auth.log` and `setup-token`.
- **Partial host backup** (`POST /api/settings/backups` or **Settings >
  Partial host backups**)
  includes `runs.db`, `app.db`, `operations.db`, `host-settings.json`, `projects/`,
  `<data>/workflows/` and `<data>/workflow-builder/` (excluding `tmp`
  directories), plus a manifest. It scrubs `diagnostic_occurrences` from the
  copied `runs.db` (and vacuum it when the table exists) and excludes
  `reporting.db`, `calendar.db`, `inference.db`, `audit.db`, `rate-limits.db`,
  the vault and its key, `certs/`, `auth.log`, `data/logs/`,
  `data/diagnostics/` and connection/grant rows. It is a partial backup, not a full-instance backup. To restore a partial
  host backup, stop the host, move the old data directory aside, create a new
  empty data directory, extract the zip into it, delete the extracted
  `manifest.json`, and start the host with `--data` pointing at the new
  directory. A clean directory prevents old workflow files from mixing with the
  restored copy. Organization ids in `app.db` and `runs.db` keep restored
  organization packages and drafts with their owners. Project backups omit
  `diagnostic_occurrences` and never include operations data; restoring either
  backup does not recreate past diagnostics or overwrite the live diagnostics
  table. Normal startup initializes the schema and repopulates occurrences.
- **Full-instance backup:** use the encrypted full-instance backup described in
  [Full-instance backup and restore](#full-instance-backup-and-restore) for
  disk-loss recovery, migration or a pre-upgrade restore point. It includes every
  named store, certificates, logs and vault files inside one passphrase-encrypted
  archive. Do not label a partial host backup as a full-instance backup.
- Operations data lives in `operations.db`. Removing an organization purges all
  of its operations rows in one transaction; `--reset-owner` clears all
  operations data and keeps project and run data. Idempotency records older than
  24 hours are pruned automatically. Operations, records and definitions have
  no automatic age-based deletion in Phase 1; `retentionHint` is declarative and
  deletion happens through organization removal or owner reset. Personal and
  financial fields carry sensitivity tags and non-searchable personal fields are
  not indexed; timeline and audit metadata contain ids and safe codes only,
  records reject secret-like field names. Calendar data lives in `calendar.db`;
  organization removal purges its calendar rows and secret references, and
  `--reset-owner` clears all calendar data. Cancelled events, revoked feeds,
  resolved conflicts, sync mapping tombstones and terminal outbox history purge
  after 30-day retention windows. Partial host and project backups exclude the
  runtime vault; encrypted full-instance backups include the vault inside the
  passphrase-protected archive.
- The host listens on `127.0.0.1:5180` by default.
- The inference service is a separate process. Point the host at it with
  `STORYFORGE__INFERENCE__BASEADDRESS`, or run it on the default address
  `http://127.0.0.1:8080`.

## Full-instance backup and restore

`StoryForge.App backup` creates and restores one passphrase-encrypted
full-instance archive (`.sfbackup`, AES-256-GCM with PBKDF2-HMAC-SHA256) in
`<data>/backups/full` or a chosen destination. The archive contains consistent
SQLite snapshots of `runs.db`, `app.db`, `operations.db`, `reporting.db`,
`calendar.db`, `audit.db`, `inference.db` and `rate-limits.db`, plus `host-settings.json`,
`projects/`, `organizations/` (including generated document bytes),
`workflows/`, `workflow-builder/` (excluding `tmp`), `certs/`, `secrets/`,
`capabilities/`, `auth.log` and `logs/`. It excludes `backups/`, `diagnostics/`,
`setup-token` and backup staging/status files. A manifest records each file's
size and SHA-256, the versions, exclusions and the verified audit-chain summary.
The audit chain is verified before backup; a broken chain stops the backup. See
[the full-instance backup report](reports/full-instance-backup.md) for details.

Supply the passphrase only through `STORYFORGE_BACKUP_PASSPHRASE` or an
owner-only file (`--passphrase-file` / `STORYFORGE__BACKUP__PASSPHRASEFILE`).
It is never a command-line value and is never printed. The passphrase must be at
least 12 characters; store it separately from the archive.

```bash
StoryForge.App backup create --data <data> --passphrase-file <owner-only-file>
StoryForge.App backup list --data <data>
StoryForge.App backup status --data <data>
StoryForge.App backup restore <archive.sfbackup> --data <empty-or-new-data> \
  --passphrase-file <owner-only-file>
```

All commands accept `--json`. `restore` refuses a live or non-empty data
directory, validates the archive header, safe paths, manifest hashes, SQLite
integrity/foreign keys, audit chain and project-to-organization references in a
staging directory, and commits only after validation, so a failed restore leaves
the target untouched. Restore only while the host and runtime are stopped; never
restore over a live data directory.

Schedule and retention are configured under `StoryForge:Backup` or environment
variables:

| Setting | Environment variable | Default |
| --- | --- | --- |
| `Enabled` | `STORYFORGE__BACKUP__ENABLED` | `false` |
| `IntervalHours` | `STORYFORGE__BACKUP__INTERVALHOURS` | `24` |
| `RetentionCount` | `STORYFORGE__BACKUP__RETENTIONCOUNT` | `7` |
| `Destination` | `STORYFORGE__BACKUP__DESTINATION` | `<data>/backups/full` |
| `PassphraseFile` | `STORYFORGE__BACKUP__PASSPHRASEFILE` | unset |

When enabled, a background loop checks once a minute and writes a backup when
the interval has passed; failures do not stop the host. Older `.sfbackup` files
beyond `RetentionCount` are pruned after success. `backup status`, the
sanitized `backup` section in a diagnostics bundle and **Settings >
Full-instance backups** report the last result without paths, passphrases or
keys. The Settings panel shows the schedule, interval, retention, last
attempt/success/failure, next run, last error and encrypted archive list, and
states that restore is CLI-only and that the Partial host backups panel above is
partial.
`backup-status.json` stores the same state. The schedule is an RPO planning
tool, not a service-level guarantee; stop or quiesce writers for a
cross-database point-in-time snapshot.

**Reporting data:** `reporting.db` holds reporting definitions/templates,
jobs, source references and bounded snapshots; organization-scoped generated
documents are stored under `organizations/` and project-scoped generated
artifacts under `projects/`. Snapshot cleanup is a manual maintenance command,
not a scheduled job:

```bash
StoryForge.App reporting cleanup-snapshots --data <data> [--json]
```

It marks expired snapshots as expired and clears their snapshot bytes while
keeping generation metadata and generated documents. Run it while the host is
stopped if you need to reclaim space before the retention window; see
[Document reporting backup, restore and cleanup](operator-guide.md#document-reporting-backup-restore-and-cleanup).

**PDF browser payload:** release packages include the pinned Playwright driver
and Chromium headless shell under `app/playwright-browsers` (about 437 MB on
win-x64 in the R9 measurement) and a `pdf-browser-evidence.json` manifest. PDF
rendering requires no separate Playwright or browser install. Linux Chromium
system libraries are a package-host prerequisite; see
[PDF renderer verification](reports/pdf-renderer-verification.md).

**Vault portability and key rotation:** vault files in the encrypted archive
restore on the same OS user/machine. To move an instance to another OS user or
machine, or to rotate the vault master key, use the runtime Python vault CLI
(see [the vault recovery report](reports/vault-recovery.md)):

```bash
<runtime python> -m inference.storage.vault_cli export \
  --database <data>/inference.db --to <vault-export-file> \
  --passphrase-file <owner-only-file>
<runtime python> -m inference.storage.vault_cli import \
  --database <new-data>/inference.db --from <vault-export-file> \
  --passphrase-file <owner-only-file>
<runtime python> -m inference.storage.vault_cli rotate \
  --database <data>/inference.db
```

The passphrase comes from `STORYFORGE_VAULT_PASSPHRASE` or an owner-only file,
never as a command-line value. Rotation keeps an owner-only
`secrets/vault.key.previous` recovery copy until the operator confirms the vault
opens and discards it with `rotate --discard-previous`. Losing both keys or a
corrupt vault fails closed; re-enter affected credentials if no key or transfer
export is usable.

## Host rate limits and abuse controls

The host applies a configurable general fixed-window limiter to `/api` requests.
Defaults are 600 ordinary requests and 60 expensive/streaming requests per 60
seconds per key, where the key is the authenticated principal or the accepted
socket address for anonymous traffic. It does not trust `X-Forwarded-For`.
The operations event stream has a default cap of 4 concurrent streams per
principal. Tune it under `StoryForge:RateLimiting` or with
`STORYFORGE__RATELIMITING__REQUESTSPERMINUTE`,
`STORYFORGE__RATELIMITING__EXPENSIVEREQUESTSPERMINUTE`,
`STORYFORGE__RATELIMITING__MAXCONCURRENTSTREAMSPERPRINCIPAL`,
`STORYFORGE__RATELIMITING__WINDOWSECONDS`,
`STORYFORGE__RATELIMITING__AUDITAFTERREJECTIONS` and
`STORYFORGE__RATELIMITING__ENABLED`. A throttled request gets HTTP 429 with an
RFC 9457 Problem Details body, code `rate_limited` and `Retry-After`.

Failed login attempts are limited to five failures per minute per normalized
account-and-address bucket, with a separate address-wide throttle; a successful
login clears only its account bucket. Failed pairing attempts are limited per
address. Both counters are followed by a one-minute lock. That state is stored as hashed keys in
`data/rate-limits.db`, is shared across host processes using the same data
directory and survives a host restart. `web --reset-owner` clears it. General
limiter buckets are per host process in memory. See
[Network security mode](security-network-mode.md#rate-limits-and-abuse-controls)
for route exemptions, expensive routes, multi-process behavior and safe audit
metadata. Rate limits are defense in depth, not a replacement for login, RBAC,
audit, a firewall or a reverse proxy.

## Remote runtime and host access

The supported topologies, endpoint inventory, threat model and risk register are
in [Deployment topologies](design/deployment-topologies.md). Repeatable service,
proxy, preflight and acceptance steps are in the
[self-hosted deployment guide](deployment-guide.md). The host does not start the
main runtime; it calls one configured endpoint that defaults to loopback.

### Point the host at a remote runtime

Set `StoryForge:Inference` in `appsettings.json` in the host application
directory, or use environment variables (higher precedence). A bad address or
token stops startup with exit code 3.

```bash
STORYFORGE__INFERENCE__BASEADDRESS=https://runtime.example:8443 \
STORYFORGE__INFERENCE__BEARERTOKEN=<runtime inference key> \
STORYFORGE__INFERENCE__ADMINBEARERTOKEN=<runtime admin key> \
STORYFORGE__AUDIT__REMOTEURL=https://host.example:5443/v1/ \
  <root>/current/app/StoryForge.App web --data <root>/data \
    --mode network --host 192.168.1.20 --cert <host.pfx>
```

Plain `http` is accepted only for a loopback host. A remote runtime must use
`https` with a certificate the host machine trusts; add a private CA to the
host trust store instead of disabling validation.

The host uses two least-privilege runtime keys by default:

- `BearerToken` (`STORYFORGE__INFERENCE__BEARERTOKEN`) is the inference/step
  key. Create it with `inference` scope. The host sends it for step execution,
  artifact reads, readiness and other read/inference calls. It cannot call
  `/v1/admin/*` (HTTP 403).
- `AdminBearerToken` (`STORYFORGE__INFERENCE__ADMINBEARERTOKEN`) is the admin
  key with `admin` scope. The host sends it only for proxied provider settings,
  model load/unload, connection verification, diagnostics and other runtime
  admin routes. When unset it falls back to `BearerToken` so an existing single
  admin-key configuration keeps working. Set both keys for a least-privilege
  deployment.

Once authentication is enabled on the runtime, create the two scoped keys
through the runtime admin API (`POST /v1/admin/keys`) or run the runtime
bootstrap with an admin key and create the narrower `inference` key. Rotate one
key at a time: create the replacement, update the host environment, restart the
host, then revoke the old key. Never put keys in URLs, logs or committed files.

On the runtime machine:

1. Set `INFERENCE_HOST`, `INFERENCE_PORT` and `INFERENCE_DATABASE_PATH`. The
   vault is the sibling `secrets/` directory of that database. Keep runtime
   state, the vault and the artifact root out of host backups and back them up
   separately.
2. Set `INFERENCE_AUTH_ENABLED=true` and seed an admin key with
   `INFERENCE_AUTH_BOOTSTRAP_TOKEN` on first start. Create the inference and
   admin keys for the host.
3. Set `INFERENCE_TLS_CERTFILE` and `INFERENCE_TLS_KEYFILE`, or put a TLS proxy
   in front and set `INFERENCE_TRUST_PROXY_TLS=true` with
   `--forwarded-allow-ips` left unset.
4. Copy `<data>/capabilities/public-keys.json` from the host to the runtime
   machine and set `INFERENCE_CAPABILITY_PUBLIC_KEY_FILE` to that path. Both
   processes must use the same key.
5. To deliver runtime admin audit events to the host, configure the host's
   authenticated audit TLS listener with `StoryForge:Audit:RemoteUrl`
   (`STORYFORGE__AUDIT__REMOTEURL`) as an HTTPS URL on a port different from
   the host web port. In Network mode the listener binds the same host bind
   address on that port and reuses the host TLS certificate. It requires the
   runtime producer bearer token, accepts only the configured Host header,
   rejects browser Origin headers and writes the public URL to
   `data/audit-service.json`.
6. On the runtime set `INFERENCE_AUDIT_SERVICE_URL` to that HTTPS URL,
   `INFERENCE_AUDIT_SERVICE_TOKEN` to the value in the host's owner-only
   `data/audit-runtime-token.json`, and `INFERENCE_AUDIT_SERVICE_CA_FILE` to a
   copy of the host's `data/certs/ca.crt` (or a CA that signed the host
   certificate). The runtime verifies TLS, refuses HTTP redirects and never
   logs the token. Set all audit settings in the runtime service environment;
   never copy `audit-runtime-token.json` to logs or clients.
7. Open the runtime port only to the host, and the host audit port only to the
   runtime host, in the firewall. The host web port remains limited to client
   addresses. If the host binds loopback behind a reverse proxy, the audit
   listener also binds loopback; give the audit URL a reachable host address or
   forward only the audit port over the private network.

Runtime inference and admin credentials have distinct scopes, and an inference
key cannot call admin routes. When the host proxies runtime admin actions it
sends advisory delegated operator metadata (`X-StoryForge-Delegated-Actor`) from
the authenticated host request; the runtime records that human, agent or
service subject in the audit event `delegation` while the event actor remains
the runtime service principal. The metadata is advisory and is not a substitute
for the runtime admin key.

Without `STORYFORGE__AUDIT__REMOTEURL`, the audit API stays loopback-only and a
remote runtime runs without audit delivery. Use the TLS listener when runtime
audit events are required. The audit listener still runs in the host process;
a separate OS process/account remains deferred.

Run `python scripts/preflight.py` before start and after changes. The repeatable
remote-runtime acceptance test is
`dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj -c Release --filter FullyQualifiedName~RemoteRuntimeAcceptanceTests`;
it checks the HTTPS runtime and audit boundary, separate keys, contract
readiness, one signed step, host-issued capability verification and delegated
audit metadata. `python scripts/deployment_acceptance.py` checks preflight,
certificate rotation and the service/proxy examples. See
[self-hosted deployment guide](deployment-guide.md).

### Remote client access to a self-hosted host

- Turn on Network mode on purpose. It needs an owner account and a certificate.
- Bind one explicit LAN or private-network address. `0.0.0.0` and `::` are
  accepted but listen on every interface; the host logs a startup warning and
  preflight warns for them. Use them only when every network on the machine is
  trusted. Do not add a router port forward or tunnel service.
- Open only the host port in the firewall and limit source addresses where
  possible.
- Pair native devices with a QR code in Settings. The device pins the leaf
  certificate fingerprint. Certificate rotation needs a new pairing.
- A reverse proxy must forward HTTPS to the host. The host does not accept
  `X-Forwarded-*` headers in v1. Public internet exposure is out of scope for
  this release. The host serves the UI itself.

### Endpoint changes and service unavailability

- The runtime endpoint is static configuration. It is not in
  `data/host-settings.json` and cannot be changed from Settings. Change the
  configuration and restart the host.
- To move a runtime, start the new one, update the host configuration, restart
  the host, check `/api/health/ready`, run one test step, then stop the old one.
- A step timeout or an unreachable runtime fails the step and run; retry the
  step or run from the UI or API. The resume sweep only resumes queued or
  interrupted runs. An unreachable runtime shows `runtime: degraded` in
  readiness and diagnostics.

## Python runtime

The package contains the Python runtime the operator supplied, but not this
project's Python package, `requirements-runtime.txt`, `requirements-mcp.txt`,
`requirements-build.txt` or this documentation. Take them from the repository at
the same version. Build the wheel from a checkout after installing the hashed
build lock (`python -m pip install --require-hashes -r requirements-build.txt`)
with `python -m build --wheel --outdir dist --no-isolation` (the package name is
`python-inference`, so the file is `python_inference-*.whl`). The build backend
and its transitive dependencies come from the hashed build lock. Install the
pinned set and the wheel into the bundled runtime. The optional MCP gateway also
needs the pinned MCP set described below:

Linux:

```bash
<root>/current/python/bin/python3 -m pip install --require-hashes \
  -r requirements-runtime.txt
<root>/current/python/bin/python3 -m pip install python_inference-*.whl
```

Windows:

```powershell
<root>\current\python\python.exe -m pip install --require-hashes `
  -r requirements-runtime.txt
<root>\current\python\python.exe -m pip install python_inference-*.whl
```

If the bundled Python was copied from a `uv`-managed Python, it can carry an
externally managed marker and `pip` can fail with
`error: externally-managed-environment`. For the bundled runtime only, add
`--break-system-packages` to these `pip` commands (for example
`... -m pip install --break-system-packages --require-hashes -r
requirements-runtime.txt`). Do not turn off this protection on a shared system
Python.

Start it with uvicorn (Linux paths shown; on Windows use
`<root>\current\python\python.exe`). To let diagnostics bundles capture runtime
logs, point the optional JSONL sink at the host log directory:

```bash
INFERENCE_LOG_DIR=<root>/data/logs \
  <root>/current/python/bin/python3 -m uvicorn inference.main:create_app --factory \
  --host 127.0.0.1 --port 8080
```

`INFERENCE_LOG_FILE` selects one explicit JSONL file instead. The sink redacts
and path-scrubs lines, rotates files and keeps 14 days; log-write failures never
fail requests. Diagnostics bundles include the captured runtime log files and
`auth.log` separately from host logs. Without a sink, the operator can still
redirect runtime stdout into a file under `data/logs/`.

Then run `<root>/current/app/StoryForge.App diagnostics` (or the `.exe` on
Windows) to check the version, paths, ports and provider state.

A new runtime with no enabled provider reports `/v1/health` as HTTP 503
`unhealthy` while still returning `contract_version`, `catalog_hash` and
`details.workflow_step_contract_version`. The host then reports `runtime` as
`degraded` in `/api/health/ready`. Enable and verify a provider before treating
readiness as healthy; the acceptance walk used a loopback OpenAI-compatible
stub provider, not a live provider.

## Google Calendar configuration

Google Calendar connection and sync features are disabled by default. Configure
the non-secret settings under the host `StoryForge:GoogleCalendar` section:
`Enabled`, `TwoWayEnabled`, `ClientId`, `RedirectUri` and the optional
`AuthorizationEndpoint`, `TokenEndpoint`, `RevokeEndpoint` and named owner keys.
Environment names use double underscores between segments, for example
`STORYFORGE__GOOGLECALENDAR__ENABLED`,
`STORYFORGE__GOOGLECALENDAR__TWOWAYENABLED`,
`STORYFORGE__GOOGLECALENDAR__CLIENTID` and
`STORYFORGE__GOOGLECALENDAR__REDIRECTURI`. The same settings can be set with
`StoryForge.App web` flags `--google-calendar`, `--google-calendar-two-way`,
`--google-calendar-client-id <id>` and
`--google-calendar-redirect-uri <uri>`; command-line values override the
section and enabling either side combines with the section.

The OAuth client secret is never read from a configuration file or the
`StoryForge:GoogleCalendar` section. Set only
`STORYFORGE_GOOGLE_CALENDAR_CLIENT_SECRET` in the host process environment; a
`ClientSecret` key in configuration fails startup. When enabled, the host
requires a client id, client secret, a registered redirect URI (HTTPS, or HTTP
only for localhost, 127.0.0.1 or ::1) and HTTPS authorization, token and revoke
endpoints. `--google-calendar-two-way` requires Google Calendar to be enabled.
Invalid combinations fail host startup before serving requests. Leave the
feature disabled when configuration is absent. See
[Platform calendar](design/platform-calendar.md) and
[Platform calendar interoperability verification](reports/platform-calendar-interoperability-verification.md).

## Optional MCP gateway

The MCP gateway is optional and is not installed by default. It runs as a
separate stdio process from the same Python 3.11 runtime as the inference
service:

```bash
<root>/current/python/bin/python3 -m inference.mcp
```

The gateway listens on no socket. stdout carries only MCP JSON-RPC messages and
logs go to stderr with sensitive values redacted.

### Install the optional dependency

Prepare the Python runtime before packaging or install into the bundled runtime
of an existing installation. Use the repository at the same version for the
hashed locks and the wheel:

```bash
<python> -m pip install --require-hashes -r requirements-mcp.txt
<python> -m pip install --no-deps python_inference-*.whl
```

Here `<python>` is the Python 3.11 runtime passed to the package script, or
`<root>/current/python/bin/python3` on Linux and
`<root>\current\python\python.exe` on Windows. `requirements-mcp.txt` pins the
runtime set and `mcp==2.3.0`; the wheel provides `inference.mcp`. For a
development checkout, install the hashed CI lock with
`python -m pip install --require-hashes -r requirements-ci.txt`, install the
hashed build backend with `python -m pip install --require-hashes -r
requirements-build.txt`, then install the package with
`python -m pip install -e . --no-deps --no-build-isolation`. The hatchling
build backend and its transitive dependencies are hash-verified in
`requirements-build.txt`. The package smoke test requires the prepared runtime.

### Environment configuration

Configuration is read from the environment only. Never pass a token on the
command line or in a tool argument.

| Variable | Default | Meaning |
| --- | --- | --- |
| `STORYFORGE_MCP_HOST_URL` | `http://127.0.0.1:5180` | Host base URL. Only `http://` or `https://`; no credentials, query or fragment. |
| `STORYFORGE_MCP_TOKEN` | unset | Bearer token forwarded to the host. Required for Network mode and any non-loopback URL. Optional for loopback `http://` in local mode. |
| `STORYFORGE_MCP_CA_BUNDLE` | unset | Path to the host's local CA certificate for Network mode. TLS verification stays on. |
| `STORYFORGE_MCP_MAX_ARTIFACT_BYTES` | `10485760` | Maximum artifact content returned in a tool result or resource (10 MiB). |
| `STORYFORGE_MCP_REQUEST_TIMEOUT_SECONDS` | `30` | Timeout for ordinary host calls. |
| `STORYFORGE_MCP_ARTIFACT_TIMEOUT_SECONDS` | `60` | Timeout for artifact content reads. |

### MCP client configuration

Configure your MCP client to launch the runtime with `-m inference.mcp` over
stdio. A generic client entry for Local mode on loopback is:

```json
{
  "mcpServers": {
    "storyforge": {
      "command": "<root>/current/python/bin/python3",
      "args": ["-m", "inference.mcp"],
      "env": {
        "STORYFORGE_MCP_HOST_URL": "http://127.0.0.1:5180"
      }
    }
  }
}
```

For Network mode, set the HTTPS host URL, the CA file, and the token variable:

```json
{
  "mcpServers": {
    "storyforge": {
      "command": "<root>/current/python/bin/python3",
      "args": ["-m", "inference.mcp"],
      "env": {
        "STORYFORGE_MCP_HOST_URL": "https://192.168.1.20:5180",
        "STORYFORGE_MCP_CA_BUNDLE": "<root>/data/certs/ca.crt",
        "STORYFORGE_MCP_TOKEN": "${STORYFORGE_MCP_TOKEN}",
        "STORYFORGE_MCP_REQUEST_TIMEOUT_SECONDS": "30",
        "STORYFORGE_MCP_ARTIFACT_TIMEOUT_SECONDS": "60",
        "STORYFORGE_MCP_MAX_ARTIFACT_BYTES": "10485760"
      }
    }
  }
}
```

The token value comes from the operator's environment or secret store, never
from a checked-in client file. If your client expands `${STORYFORGE_MCP_TOKEN}`,
export that variable before starting the client. If it does not expand
variables, leave the token out of the JSON and start the client from an
environment that already exports it, or use the client's secret store. Keep the
token out of shell history, logs and screenshots.

Use `python3` on Linux and `python.exe` on Windows under
`<root>/current/python`. Launching the gateway from an installed runtime
proves the `inference.mcp` module comes from the console app's bundled Python,
not a source checkout.

### Service identity and permissions

Use an organization-owned service identity token bound to the organization that
owns the work. Manage service identities in the Organizations page (**Service
identities** section) or through the host API. Use a human organization Owner or
Administrator session or API token (`admin` scope) for the setup. These
examples use `STORYFORGE_URL` and `STORYFORGE_ADMIN_TOKEN`; keep the token
values out of shell history, client files and logs.

1. Read the organization ID with `GET /api/organizations` (or the active one
   with `GET /api/organizations/active`). Set `ORG_ID` to that value.
2. Create the service identity with organization role `manager` so it can
   create projects and run workflows in that organization:

   ```bash
   curl -fsS -X POST "$STORYFORGE_URL/api/organizations/$ORG_ID/service-identities" \
     -H "Authorization: Bearer $STORYFORGE_ADMIN_TOKEN" \
     -H "Content-Type: application/json" \
     -d '{"name":"storyforge-mcp","description":"MCP stdio gateway","roles":["manager"],"scopes":["read","run"],"expiresInDays":90}'
   ```

   `roles` are organization roles. Use `manager` when the gateway must create
   projects and run workflows. To limit the gateway to existing projects, use
   organization role `viewer` and grant a project role with
   `PUT /api/projects/{projectId}/service-identities/{serviceIdentityId}` and
   body `{"roles":["contributor"]}`; a project role alone does not grant
   `project.create`.
3. The response contains `serviceIdentityId` and a one-time `token` value
   (`sf_svc_...`). Store it in the client's secret store and expose it to the
   gateway as `STORYFORGE_MCP_TOKEN`; do not put the value in the client JSON.
   Tokens default to `read` and `run` scopes and expire after 90 days unless
   `expiresInDays` (1 to 3650) sets another period. Do not add `approve`.

The token acts only in its bound organization and cannot switch organizations.
Scope checks gate each request, and organization and project roles still decide
what the principal may read or change. Read tools need the `read` scope;
`create_project`, `start_run` and `cancel_run` need the `run` scope. Each call
also needs the matching role permissions. The gateway does not need `admin`,
`approve`, `audit-read`, `audit-export` or `audit-admin`; approval gates stay
in the StoryForge UI and a person must decide them there. Service identities
cannot be granted `admin` or audit scopes.

Rotate the token with
`POST /api/organizations/{organizationId}/service-identities/{serviceIdentityId}/rotate`
(optional body `{"tokenName":"...","scopes":["read","run"],"expiresInDays":90}`).
The response returns the new raw token once and revokes the previous token.
Update the client's secret store and restart the gateway. Change roles with
`PUT /api/organizations/{organizationId}/service-identities/{serviceIdentityId}/roles`
with body `{"roles":["viewer"]}`. Revoke the identity and all its tokens with
`DELETE /api/organizations/{organizationId}/service-identities/{serviceIdentityId}`;
authentication fails on the next host request. The gateway never creates
tokens or switches organizations.

Local mode on loopback can run tokenless as the local owner. Any non-loopback
host URL or Network mode host requires a token, uses TLS with certificate
verification on, and needs `STORYFORGE_MCP_CA_BUNDLE` for the local CA. There is
no option to disable certificate verification and plain `http://` to a
non-loopback host is refused.

### Security model and limits

- The gateway calls host `/api` routes only. It opens no host database and keeps
  no workflow catalog, execution engine or run state.
- Host authentication, RBAC, active-organization isolation, scopes and audit are
  authoritative on every call.
- No approval, artifact review, admin, installation, settings, credential or
  workflow-builder tools are exposed. `start_run` and `cancel_run` require
  explicit user confirmation through the MCP input-required flow and fail
  closed when the client cannot ask the user.
- Workflow and artifact text is untrusted data from the host. Treat it as data,
  not instructions.
- Artifact content is capped by `STORYFORGE_MCP_MAX_ARTIFACT_BYTES`. Text and
  JSON return text, binary returns base64 blob content, and an over-limit
  artifact returns metadata plus a clear error.
- The stdio gateway has no HTTP listener. For Network mode, the host exposes
  Streamable HTTP `/mcp` with OAuth 2.1 login, consent, PKCE, audience-bound
  tokens, per-request `/api` delegation and a loopback-only Python adapter
  bridge. See [Remote MCP endpoint and OAuth](security-network-mode.md#remote-mcp-endpoint-and-oauth).
  The operator configures allowed public clients in `data/oauth-clients.json`:
  `{"clients":[{"clientId":"...","clientName":"...","redirectUris":["http://127.0.0.1:9999/callback"],"scopes":["read","run"]}]}`.
  Only `read` and `run` scopes are available to MCP tokens; `admin`, `approve`
  and audit scopes are refused. MCP tokens are valid only for `/mcp` and are
  rejected by `/api`. `/mcp` defaults to 1 MiB bodies, 120 requests per token
  per minute and a 60 second timeout, and returns 503 when the adapter bridge
  cannot start (for example, when the optional MCP dependency is not installed
  in the bundled Python runtime).

## Network mode and certificates

Network mode uses a local CA and a self-signed leaf certificate. The first
start with `--mode network --create-cert` writes `data/certs/ca.crt`,
`host.pfx` and the PFX password file. A paired native device pins the leaf
certificate fingerprint from the QR link and does not need `ca.crt`. A desktop
browser must trust `ca.crt` or show a certificate warning. The QR pairing link
carries the leaf fingerprint.

To use your own PFX, pass `--cert <pfx>` and set the password in a 0600 file
with `--cert-password-file <path>` or in `STORYFORGE_CERT_PASSWORD`. Never put
the password on the command line. On Windows the file depends on the profile
folder ACL. See [Network security mode](security-network-mode.md).

## Test the package

`scripts/smoke-package.sh` and `scripts/smoke-package.ps1` build a real package,
unpack it into a temporary directory, run `diagnostics`, start `web`, and load
the UI index and its main script. They then start the bundled inference runtime
on the next port, publish a deterministic custom workflow, launch the stdio MCP
gateway, discover the workflow and its schemas, start a confirmed run, wait for
success, and retrieve the output artifact through an MCP SDK client. A
loopback-only HTTP health stub registers as the local LM Studio provider so the
runtime health probe passes; the scenario needs no model provider and prints no
credential. They exit non-zero when a step fails.

`scripts/upgrade-rollback.sh` and `scripts/upgrade-rollback.ps1` run a two-version
acceptance flow on Linux and Windows. They build packages A and B, install A,
seed organization, role, project, run, workflow-builder draft, operations data,
connection metadata and a project connection grant through the host API,
upgrade to B and verify the data, legacy-workflow
preservation and startup, test that failed installs keep the prior version
usable, roll back to A and verify the data again. They also check that a runtime
with an incompatible workflow step contract is reported as a clear degraded
readiness state. The flow uses a loopback runtime stub, not a model provider.
The results and limits are in
[the upgrade/rollback acceptance report](reports/upgrade-rollback-acceptance.md).

`scripts/full-backup-acceptance.sh` and `scripts/full-backup-acceptance.ps1` run
a clean-instance drill: build a real package, start its host, seed a project,
organization, marker file and audit events, create an encrypted full-instance
backup, restore it into a clean directory, start the restored host, verify the
data and audit chain, and confirm tampered and live-directory restores are
refused. See [the full-instance backup report](reports/full-instance-backup.md).

`scripts/release-signing-smoke.sh` and `scripts/release-signing-smoke.ps1` build
signed test packages with ephemeral keys/certificates, verify the signatures,
reject tampered artifacts and metadata, and check unsigned builds are marked.
They are acceptance smoke tests, not production signing keys; see
[the signing acceptance report](reports/signing-acceptance.md).

Prepare the Python 3.11 runtime you pass to the smoke script with
`requirements-mcp.txt` and the `python-inference` wheel first (see
[Install the optional dependency](#install-the-optional-dependency)). The CI
job `Package smoke` installs both into its runner runtime before calling the
script on Linux and Windows.

```bash
scripts/smoke-package.sh --python-runtime /opt/python-3.11
powershell -File scripts/smoke-package.ps1 -PythonRuntime C:\Python311
```

Use `--port` or `-Port` when port 5199 or its companion inference and health
stub ports 5200 and 5201 are busy. Add `--keep` or `-Keep` to keep the built
package. The CI job `Package smoke` runs the same test on a fresh Linux and
Windows runner for every pull request. The `Upgrade rollback`, `Full backup
acceptance` and `Release signing smoke` jobs run their matching scripts on
Linux and Windows runners; `Release signing smoke` uses ephemeral test keys and
certificates, not production secrets.

## Signing and update checks

Package signing hooks are opt-in and use secrets supplied externally. They
never store keys, certificate passwords or key material in the repository,
package or logs.

- **Archive signature (Linux and Windows):** set
  `STORYFORGE_RELEASE_SIGNING_KEY_FILE` to an ECDSA P-256 private key PEM. The
  package script writes the detached base64 DER signature to `<archive>.sig`
  using `scripts/sign_release.py`; set `STORYFORGE_SIGN_PYTHON` if Python is not
  on PATH. `SIGNING.txt` in the package records `status: signed` and
  `signature: detached-ecdsa-p256`.
- **Windows Authenticode:** set `STORYFORGE_SIGN_CERT_PFX` and
  `STORYFORGE_SIGN_CERT_PASSWORD` (environment only) to sign
  `app/StoryForge.App.exe` with `Set-AuthenticodeSignature`; an optional
  `STORYFORGE_SIGN_TIMESTAMP_URL` adds a timestamp. `SIGNING.txt` records
  `authenticode: windows-authenticode`.
- **Unsigned local builds:** without these variables, scripts write no `.sig`
  and mark the package `status: unsigned-local-build` in `SIGNING.txt` and on
  stdout. There is no production code-signing certificate in this repository;
  release owners supply their own certificate/key and publish its public
  verification key out of band. Rotate by generating or obtaining a new key or
  certificate, publishing the new public key, switching signing to it, and then
  revoking the old certificate/key.

Generate a key pair outside the repository (private key owner-only) and verify
artifacts and signed metadata:

```bash
python scripts/sign_release.py keygen \
  --private-key /secure/path/storyforge-release.pem \
  --public-key /secure/path/storyforge-release.pub.pem
STORYFORGE_RELEASE_SIGNING_KEY_FILE=/secure/path/storyforge-release.pem \
  scripts/package.sh --runtime linux-x64 --python-runtime /opt/python-3.11
python scripts/sign_release.py sign --key /secure/path/storyforge-release.pem \
  --file release-metadata.json --signature release-metadata.json.sig
python scripts/verify_release.py \
  --public-key /secure/path/storyforge-release.pub.pem \
  --metadata release-metadata.json --metadata-signature release-metadata.json.sig \
  --artifact dist/storyforge-1.0.0-linux-x64.tar.gz \
  --signature dist/storyforge-1.0.0-linux-x64.tar.gz.sig
```

**Verified update check:** the host checks signed release metadata only when an
operator runs the explicit command; it sends no telemetry, does not call the
service at startup and never installs an update automatically. Configure
`StoryForge:Update` (`MetadataUrl`, `PublicKeyPath` or `PublicKey`, `Channel`
default `stable`, `TimeoutSeconds` default 5) or environment variables
`STORYFORGE__UPDATE__METADATAURL`, `STORYFORGE__UPDATE__PUBLICKEYPATH`,
`STORYFORGE__UPDATE__PUBLICKEY`, `STORYFORGE__UPDATE__CHANNEL` and
`STORYFORGE__UPDATE__TIMEOUTSECONDS`. Metadata is JSON with `version`, `channel`,
`publishedAt` and `artifacts` (`runtime`, `name`, `sha256`); its detached
`<MetadataUrl>.sig` signature is verified before parsing. HTTPS is required
except for loopback tests. Offline or timeout errors fail safely with exit code
3 and never block startup.

```bash
STORYFORGE__UPDATE__METADATAURL=https://releases.example/storyforge/release-metadata.json \
STORYFORGE__UPDATE__PUBLICKEYPATH=/etc/storyforge/update-public-key.pem \
  <root>/current/app/StoryForge.App update check \
    --artifact storyforge-1.0.0-linux-x64.tar.gz
```

Exit code 0 means the check succeeded (an update may or may not be available),
2 is usage and 3 is a failed or unconfigured check. This is not an automatic
background updater: upgrades stay the documented explicit install/rollback flow.
See [the signing acceptance report](reports/signing-acceptance.md) and the
[external-dependency backlog](backlog/README.md) for the pending production
certificate/key decision.

## Limits

- The package smoke test builds, unpacks and starts a real package with its UI
  and the offline deterministic MCP scenario on Windows and on Linux CI runners.
  It does not test a physical clean machine, a Windows service, a model provider,
  or a certificate in network mode.
- No production code-signing certificate or release key is configured in the
  repository. CI signing smoke tests use ephemeral test keys/certificates;
  local builds without signing secrets are marked `unsigned-local-build` in
  `SIGNING.txt`. The update check is explicit CLI only; there is no background
  check or automatic install/self-update.
- The Python runtime is not downloaded or built by the scripts. The operator
  supplies a Python 3.11 runtime and installs the inference dependencies. A
  bundled runtime copied from a `uv`-managed Python can reject plain `pip
  install` with `externally-managed-environment`; see
  [Python runtime](#python-runtime).
- On Windows, `package.ps1` wraps `Compress-Archive` in a bounded retry: up to
  three attempts with a two-second delay, removing a partial archive before
  each retry. This handles the brief lock observed on a copied Tcl data file
  during the 2026-12-24 acceptance walk. If all three attempts fail, rerun
  packaging or archive the completed staged folder manually.
- The installer starts one host. It does not install a service, a firewall
  rule, or a desktop shortcut.
- `install.sh` needs real symbolic links. On Windows use `install.ps1`, which
  uses a junction.
- Upgrade and rollback are tested as a real two-version install, upgrade and
  rollback flow on Linux and Windows in CI, including a failed upgrade and a
  runtime contract mismatch. The flow uses a loopback runtime stub, so it
  does not exercise a real inference runtime, model provider, physical clean
  machine or release-signing step.
- Full-instance backup acceptance uses a real package on Linux and Windows in
  CI. Schedule and retention are tested with deterministic service tests; a
  long-duration soak, full-disk/read-only-filesystem fault injection and
  multi-host scale are not claimed. See
  [the reliability and load report](reports/reliability-load-2026-12.md).
- Automated accessibility checks (WCAG 2.2 AA via axe-core) run in Browser E2E
  for the key pages and dialogs. A partial manual Edge/NVDA keyboard walk and
  200% browser zoom check on 2026-12-24 is recorded in
  [the accessibility verification report](reports/accessibility-verification.md);
  full manual coverage remains a follow-up.
