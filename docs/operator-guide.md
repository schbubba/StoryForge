# Operator guide: install, run, back up and recover

This guide is for the person who installs and runs a StoryForge host and its
Python inference runtime. It collects the operator tasks that are spread across
the install, security and deployment documents. Design details stay in the
linked reference documents.

Status: current commands, paths and limits checked against the source tree,
scripts and tests on 2026-12-23. Planned work is marked as not yet available.
For user tasks see the [end-user guide](getting-started.md); for organization
administration see the [administrator guide](admin-guide.md).

## Requirements

- A supported Windows or Linux machine. Package builds target `win-x64` and
  `linux-x64`.
- For a source build: .NET SDK 8.0.1xx, Python 3.11+ and Git. Node 24 is needed
  to build the UI for a package (`cd ui && npm ci && npm run build`).
- A Python 3.11 runtime supplied by the operator. The package includes the
  host runtime, the built UI and the workflow packages, but it does not include
  the StoryForge Python package, its dependencies or this documentation.
- `ffmpeg` on the host PATH when a workflow uses `timeline.render`.
- A GPU, a model or an inference engine is not required for the test suites or
  `workflow validate`. A real model provider is required for real model runs.
- The host and runtime are two processes. The host does not start the main
  Python runtime; the installer starts the host only.

See [Install, upgrade and roll back](install-and-upgrade.md) for the packaging
details, [Self-hosted deployment guide](deployment-guide.md) for service,
firewall, proxy, preflight and acceptance steps, and
[Deployment topologies](design/deployment-topologies.md) for the supported
placements (T1 to T5). For the trust boundaries, disclosure policy and
hardening checklist see [Security overview](security-overview.md) and
[SECURITY.md](../SECURITY.md).

## Install the package

Build the UI and the folder package for the target platform:

```bash
cd ui
npm ci
npm run build
cd ..
scripts/package.sh --runtime linux-x64 --python-runtime /opt/python-3.11
# or on Windows:
scripts/package.ps1 -Runtime win-x64 -PythonRuntime C:\Python311
```

Add `--version 1.2.3` or `-Version 1.2.3` to override the version. The default
comes from the host project, or `1.0.0` when the project has no version. The
archive layout is `app/`, `ui/`, `workflows/`, `python/`, `VERSION`,
`install.sh` and `install.ps1`, plus `supply-chain/` when
`dist/supply-chain` exists before packaging. The default archive contains five
general workflow packages; archived story packages under `archive/workflows/`
are not shipped.

Install on Linux or Windows:

```bash
./install.sh --package dist/storyforge-1.0.0-linux-x64.tar.gz
```

```powershell
powershell -File install.ps1 -Package dist\storyforge-1.0.0-win-x64.zip
```

Default install roots use historical compatibility names:

- Linux: `${XDG_DATA_HOME:-$HOME/.local/share}/storivaraos`
- Windows: `%LOCALAPPDATA%\StorivaraOS`

Pass `--root <dir>` or `-Root <dir>` to choose another location. The
installer copies the package to `<root>/versions/<version>`, points
`<root>/current` at that version, and starts the host on `127.0.0.1:5180`
with `--data <root>/data` and `--ui <root>/current/ui`. It opens
`http://127.0.0.1:5180` in the default browser. Use `--no-start` or `-NoStart`
to install without starting the host. The installer does not install a
Windows service, systemd unit, firewall rule or desktop shortcut.
`install.sh` needs real symbolic links; on Windows use `install.ps1`, which
uses a junction.

Use the locked `requirements-runtime.txt`, `requirements-mcp.txt` and wheel
from the matching repository checkout at the same version. Install the
StoryForge Python package and its pinned dependencies into the bundled Python
runtime:

```bash
<root>/current/python/bin/python3 -m pip install --require-hashes \
  -r requirements-runtime.txt
<root>/current/python/bin/python3 -m pip install python_inference-*.whl
```

Build the wheel from a checkout of the same version after installing the
hashed build lock (`python -m pip install --require-hashes -r
requirements-build.txt`) with `python -m build --wheel --outdir dist
--no-isolation` (the package name is `python-inference`, so the file is
`python_inference-*.whl`). On Windows use
`<root>\current\python\python.exe`. If the bundled Python carries an externally
managed marker from a `uv`-managed Python, add `--break-system-packages` to the
`pip` commands for that bundled runtime only; see
[Python runtime](install-and-upgrade.md#python-runtime). Install the optional
MCP extra
(`requirements-mcp.txt`, `mcp==2.3.0`) only when you use the MCP gateway; see
[Optional MCP gateway](install-and-upgrade.md#optional-mcp-gateway).

Start the runtime as a separate process:

```bash
INFERENCE_LOG_DIR=<root>/data/logs \
  <root>/current/python/bin/python3 -m uvicorn inference.main:create_app --factory \
  --host 127.0.0.1 --port 8080
```

The host defaults to runtime base address `http://127.0.0.1:8080`. Point the
host at another address with `StoryForge:Inference` in `appsettings.json` or
the environment variables `STORYFORGE__INFERENCE__BASEADDRESS` (and
`STORYFORGE__INFERENCE__BEARERTOKEN` when the runtime requires authentication).
A bad address or token stops host startup with exit code 3.

Then run diagnostics from the host:

```bash
<root>/current/app/StoryForge.App diagnostics --data <root>/data
```

On Windows the executable is `StoryForge.App.exe`.

## First setup

The owner account is created once over loopback with a one-time setup token:

1. Start the host in local mode (`StoryForge.App web --data <data>`). The
   installer does this at port 5180.
2. Read the `setup token:` line from the host output (or
   `<root>/data/setup-token` when present). The token expires after 15 minutes.
3. Open `http://127.0.0.1:5180/setup`, enter the token, a name and a password
   of at least 12 characters.
4. Keep the owner password safe. In Network mode the owner can change the
   password from **Settings > Change password**; changing the owner password
   revokes other sessions.

Local mode is loopback-only and acts as the local owner `user_local_owner`.
Network mode refuses to start until an owner account exists and a certificate
is available. See [Network security mode](security-network-mode.md#first-setup).

## Network mode

Network mode adds TLS, sign-in, paired devices and API access on a trusted
LAN or private network. It is not for public internet exposure.

1. Start the host on an explicit LAN address with a local certificate:

   ```bash
   <root>/current/app/StoryForge.App web --data <root>/data \
     --mode network --host 192.168.1.20 --create-cert
   ```

   `--create-cert` writes `data/certs/ca.crt`, `data/certs/host.pfx` and
   `data/certs/host.pfx.password`. An existing certificate is reused so its
   fingerprint stays stable. The host prints the leaf SHA-256 fingerprint.
2. To use your own PFX, pass `--cert <pfx>` and put the password in an
   owner-only file passed with `--cert-password-file <path>`, or in
   `STORYFORGE_CERT_PASSWORD`. There is no password command-line argument. On
   Windows the file relies on the profile folder ACL.
3. Open `https://<host>:5180`, sign in and open **Settings**. A desktop browser
   must trust `data/certs/ca.crt`; a paired native device pins the leaf
   certificate fingerprint and does not need `ca.crt`.
4. Open only the host port in the firewall and restrict source addresses where
   possible. Do not add a router port forward or tunnel.
5. Pair a device in **Settings > Device access**: choose allowed scopes (`read`
   is always included, `run` is on by default; grant `approve` or `admin` only
   on purpose), scan the QR code or use the one-time code on the device connect
   screen, and compare the fingerprint shown on the device with the value in
   Settings. The code expires after two minutes; the device session lasts 30
   days.
6. A reverse proxy must forward HTTPS to the host. The host does not accept
   `X-Forwarded-*` headers in v1, and `Host`/`Origin` checks protect the browser
   boundary. Public internet exposure is out of scope.

`0.0.0.0` and `::` are accepted as bind addresses and listen on every
interface; the host prints a startup warning and preflight warns for them. Use
them only when every network on the machine is trusted. Login failures are
tracked per normalized account-and-address bucket plus a separate address-wide
throttle, and a successful login clears only its account bucket. Login and
pairing counters are stored as hashed keys in `data/rate-limits.db` and survive
a host restart; `web --reset-owner` clears them while the authentication log
keeps earlier failures. General `/api` rate limits default to 600 ordinary and
60 expensive requests per 60 seconds per authenticated principal or accepted
socket address, with a default cap of 4 concurrent operations event streams
per principal, return 429 Problem Details with `Retry-After`, and ignore
`X-Forwarded-For`. See
[Rate limits and abuse controls](security-network-mode.md#rate-limits-and-abuse-controls)
for tuning and exemptions. Certificate rotation needs a new pairing for paired
devices; follow the
[deployment guide](deployment-guide.md#certificate-rotation-and-re-pairing).

Safety notes:

- Network mode is for a trusted LAN, private network or VPN.
- Service-identity tokens and API tokens are bound to one organization and
  cannot switch organizations. The installation owner alone has installation,
  audit, TLS, backup and token-management authority.
- Never expose `audit-runtime-token.json` or copy secrets into issues or logs.

See [Network security mode](security-network-mode.md), the
[deployment threat model and risk register](design/deployment-topologies.md#6-threat-model-and-trust-boundaries)
and the [operator hardening checklist](security-overview.md#operator-hardening-checklist).

## Remote runtime

The host calls one runtime endpoint and does not start it. For a remote
runtime:

1. On the runtime machine set `INFERENCE_HOST`, `INFERENCE_PORT` and
   `INFERENCE_DATABASE_PATH`. The managed vault is the sibling `secrets/`
   directory of that database. Keep runtime state, the vault and the artifact
   root out of host backups and back them up separately.
2. Set `INFERENCE_AUTH_ENABLED=true` and seed the first admin key with
   `INFERENCE_AUTH_BOOTSTRAP_TOKEN` (at least 16 characters) on first start.
   Create two scoped runtime keys through the runtime admin API: an
   `inference` key for steps and reads, and an `admin` key for provider
   settings, model lifecycle and connection verification. The runtime accepts
   only keys in its key store and returns 403 when an inference key calls an
   admin route.
3. Set `INFERENCE_TLS_CERTFILE` and `INFERENCE_TLS_KEYFILE`, or put a TLS proxy
   in front and set `INFERENCE_TRUST_PROXY_TLS=true` with
   `--forwarded-allow-ips` left unset.
4. Copy `<data>/capabilities/public-keys.json` from the host to the runtime
   machine and set `INFERENCE_CAPABILITY_PUBLIC_KEY_FILE` to that path. Both
   processes must use the same key.
5. On the host set `STORYFORGE__INFERENCE__BASEADDRESS=https://runtime.example:8443`,
   `STORYFORGE__INFERENCE__BEARERTOKEN=<inference key>` and
   `STORYFORGE__INFERENCE__ADMINBEARERTOKEN=<admin key>`. If the admin variable
   is unset the host falls back to the bearer token for older single-key
   deployments. A remote runtime must use HTTPS with a certificate the host
   trusts; add a private CA to the host trust store instead of disabling
   validation.
6. For runtime audit delivery, set `STORYFORGE__AUDIT__REMOTEURL` on a Network
   mode host to an HTTPS URL on a port different from the web port, for example
   `https://host.example:5443/v1/`. The listener binds the host bind address,
   reuses the host TLS certificate and requires the runtime producer token.
   On the runtime set `INFERENCE_AUDIT_SERVICE_URL` to that URL,
   `INFERENCE_AUDIT_SERVICE_TOKEN` to the token in
   `data/audit-runtime-token.json`, and `INFERENCE_AUDIT_SERVICE_CA_FILE` to a
   copy of `data/certs/ca.crt`. Runtime admin events then record the delegated
   operator subject when the host proxies the action. Without the remote URL,
   audit stays loopback-only and remote runtime admin changes are not
   delivered to the host audit store.
7. Open only the runtime port to the host and the host audit port to the
   runtime host in the firewall. Check `GET /api/health/ready` and `diagnostics`.
   Run `python scripts/preflight.py` and see the
   [deployment guide](deployment-guide.md) for firewall, service and
   certificate-rotation details.

The host requires inference wire contract `1.0.0` and workflow step contract
`1.1.0` (compatible `1.x`). If the runtime is older, readiness reports
`runtime: degraded` with the required and reported versions, `diagnostics`
shows the same detail, and a run fails before it sends a step. Upgrade or roll
back the host and runtime together. For a remote runtime, install the new
runtime, update host configuration if needed, restart the host, check readiness
and diagnostics, then stop the old runtime.

The repeatable acceptance test is
`dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj -c Release --filter FullyQualifiedName~RemoteRuntimeAcceptanceTests`.
It covers the HTTPS runtime and audit boundary, separate keys, contract
readiness, one signed step with host-issued capability verification and
delegated audit metadata. The audit listener still runs in the host process; a
separate process/OS account remains deferred.

The endpoint is static configuration, not a Settings field. A step timeout or
unreachable runtime fails the step and run; retry the step or run when the
runtime is available.

## Providers and credentials

Provider and media configuration belongs to the Python runtime. The host
proxies provider settings, and the runtime keeps credentials in a managed
encrypted vault, not in the runtime SQLite document.

- In **Settings > Providers**, save a provider key, test the endpoint with
  **Verify**, then enable the provider. A provider is enabled only after its
  endpoint passes the connection test. The OpenAI-compatible provider is off by
  default. Until a provider is enabled and verified, runtime `/v1/health`
  returns HTTP 503 `unhealthy` and host readiness reports `runtime: degraded`.
  The runtime endpoint is runtime configuration, not a Settings field: to move
  the OpenAI-compatible (`lmstudio`) endpoint while the provider is enabled,
  disable the provider, update `integration_endpoints.lmstudio`, verify it,
  enable the provider, and restart the runtime if it asks for a restart.
- Users can add own inference or media connections in **Settings >
  Connections** with non-secret metadata and a write-only credential, verify
  them, and grant them to projects. Installation defaults stay read-only.
- Media integration credentials use the runtime admin integration endpoints.
  `POST /v1/admin/integrations/{integration_id}/verify` verifies a live key.
  Environment fallback (`INFERENCE_OPENAI_API_KEY`,
  `INFERENCE_INTEGRATIONS_<ID>__API_KEY`) is deprecated; move keys into the
  vault.
- Operations integration connection secrets are vault-only under
  `vault://integrations/{organizationId}/{connectionId}` and have no
  environment fallback. The retired `STORYFORGE_INTEGRATION_SECRET_*`
  variables are no longer read. To migrate, update the connection's secret
  reference to the canonical form, write the secret with the runtime admin
  `PUT /v1/admin/integrations/connections/{organizationId}/{connectionId}/secret`
  route, and remove the old variable.
- Google Calendar sync is off by default. Enable it with
  `StoryForge:GoogleCalendar` configuration or `StoryForge.App web` flags
  (`--google-calendar`, `--google-calendar-two-way`,
  `--google-calendar-client-id`, `--google-calendar-redirect-uri`). Set the
  OAuth client secret only through `STORYFORGE_GOOGLE_CALENDAR_CLIENT_SECRET`;
  configuration files cannot hold it. Enabled settings with missing or invalid
  prerequisites fail host startup.
- Keep keys out of workflow packages, repositories, logs, screenshots and
  command lines. Partial host and project backups exclude the vault and its
  key; encrypted full-instance backups include them only inside the
  passphrase-protected archive.
- The automated suites use deterministic fake media engines and cover real
  adapters with test doubles; live provider and media runs are not part of the
  automated suites. Shipped definitions cover real image (OpenAI, Together),
  speech (Kokoro, Deepgram Aura 2) and music (ACE-Step) engines. Real effect
  and generative video engines are not implemented; `timeline.render` uses
  ffmpeg to assemble stills and audio.
- To run live acceptance, configure provider credentials in the service
  environment or managed vault, start the service, then run
  `python scripts/live_provider_acceptance.py --require-all` with
  `STORYFORGE_LIVE_INFERENCE_TOKEN` and the per-case `STORYFORGE_LIVE_*`
  selectors set. The harness reports unconfigured cases as `skipped` and writes
  sanitized evidence without secrets, prompts or media bytes. No live run is
  recorded yet; see [Live provider and media acceptance](reports/live-provider-acceptance.md).

See [Provider credentials](design/provider-credentials.md),
[Provider acceptance requirements](provider-acceptance-requirements.md) and
[Python inference service](inference-service.md).

## Backups and restore

Take backups before upgrades, certificate changes and bulk changes. Use the
encrypted full-instance backup for recovery; the Settings host backup and
project backup remain narrower partial backups.

- **Full-instance backup (CLI, encrypted):** create one passphrase-encrypted
  `.sfbackup` archive with `StoryForge.App backup create` (default destination
  `<data>/backups/full`). It includes SQLite snapshots of runs, app, operations,
  audit, inference and rate-limit databases plus settings, projects, workflows,
  builder drafts, certificates, logs, `auth.log`, capabilities and vault files.
  The manifest records per-file SHA-256 hashes and the verified audit-chain
  summary. Supply the passphrase through `STORYFORGE_BACKUP_PASSPHRASE` or an
owner-only `--passphrase-file`; never pass it on the command line or store it
  with the archive. Use `backup list` and `backup status` to inspect results.
- **Scheduled full backups and retention:** set `STORYFORGE__BACKUP__ENABLED=true`
  plus `STORYFORGE__BACKUP__INTERVALHOURS`, `STORYFORGE__BACKUP__RETENTIONCOUNT`,
  optional `STORYFORGE__BACKUP__DESTINATION` and
  `STORYFORGE__BACKUP__PASSPHRASEFILE`. The host checks once a minute and writes
  success/failure and backup metadata to `<data>/backup-status.json`; a
  diagnostics bundle includes the sanitized status. **Settings > Full-instance
  backups** shows the sanitized schedule, last result and encrypted archive
  list with help text; it has no restore control. Old archives beyond the
  retention count are pruned after a successful backup. Failures never stop the
  host. These are RPO planning defaults, not a service-level guarantee.
- **Restore a full-instance backup:** stop the host and runtime; keep the old
  data directory aside; choose a new or empty directory; run
  `StoryForge.App backup restore <archive.sfbackup> --data <empty-dir>
  --passphrase-file <owner-only-file>`. Restore validates the archive, paths,
  manifest hashes, SQLite integrity, audit chain and organization references in
  a staging directory and refuses live/non-empty targets, so a failed restore
  leaves the target untouched. Verify with `audit verify`, then start the host
  with `--data` pointing at the restored directory and check
  `/api/health/ready` and projects. See
  [the full-instance backup report](reports/full-instance-backup.md).
- **Vault portability and rotation:** vault files inside the encrypted archive
  restore on the same OS user/machine. For another machine or OS user, or to
  rotate the master key, use
  `python -m inference.storage.vault_cli export|import|rotate` with
  `STORYFORGE_VAULT_PASSPHRASE` or `--passphrase-file`. Rotation keeps an
  owner-only `secrets/vault.key.previous` recovery file until confirmed; losing
  both keys or corrupting the vault fails closed. See
  [the vault recovery report](reports/vault-recovery.md).
- **Partial host backup:** open **Settings > Partial host backups**, select
  **Create backup**. The archive is written under `<data>/backups/` and includes copied
  `runs.db`, `app.db`, `operations.db`, `host-settings.json`, `projects/`,
  `<data>/workflows/` and `<data>/workflow-builder/` (excluding `tmp`), plus
  `manifest.json`. It scrubs `diagnostic_occurrences` from the copied `runs.db`
  and removes connection, grant and project-default rows from the copied
  `app.db`. It is not a full-instance backup.
- **Not in a partial host backup:** `inference.db`, `audit.db`, the runtime
  vault and its key, `data/certs/`, `auth.log`, `data/logs/`,
  `data/diagnostics/`, `rate-limits.db`, audit token files and project
  connection grants. Use the full-instance backup or back up these separately.
- **Restore a partial host backup:** stop the host, check the `manifest.json`
  format and version matches a host version you can run, move the old data
  directory aside, create a new empty data directory, extract the zip into it,
  delete the extracted `manifest.json`, and start the host with `--data`
  pointing at the new directory. Host restore is manual; there is no restore
  endpoint or validator. A clean directory prevents old workflow files mixing
  with the restored copy. Restored organization packages and drafts stay with
  their owners through organization ids.
- **Project backup and restore (CLI):**

  ```bash
  StoryForge.App project backup <projectId> --to backups/project_<id>.zip --data <data>
  StoryForge.App project restore backups/project_<id>.zip --data <new-data> [--force]
  ```

  A project backup writes `format.json` with format `storyforge-project`,
  version 1, a separate `project.db` export of the project rows and the
  `project/` directory with artifacts and package snapshots. It is not
  encrypted and does not include
  `app.db`, credentials, runtime state, audit, QA reports, artifact decisions,
  ratings, revisions, batch records, run leases, diagnostics or operations
  data. Restore refuses an existing project id unless `--force` is set and
  refuses an unknown format version.
- **Audit backup and restore:** verify with `StoryForge.App audit verify`,
  back up with `StoryForge.App audit backup --to <file>`, restore with
  `StoryForge.App audit restore <file> [--force]`, and purge a prefix with
  `StoryForge.App audit purge --before <timestamp>`. All audit commands accept
  `--data <dir>` and `--json`. The audit database is also included in the
  encrypted full-instance archive; keep the archive and passphrase protected.

### Document reporting backup, restore and cleanup

- **What to back up:** Reporting metadata, jobs, source references and bounded
  input snapshots live in `<data>/reporting.db`; organization-scoped generated
  documents live under `<data>/organizations/<organizationId>/documents/`;
  project-scoped generated documents live in the project artifact store under
  `<data>/projects/`. The encrypted full-instance backup snapshots
  `reporting.db` and copies the `organizations/` and `projects/` trees. The
  partial Settings host backup does not include Reporting data. Project backup
  (`project backup`) includes project rows and project artifacts, but not
  `reporting.db` or organization documents.
- **Restore:** stop the host and runtime, then restore the full-instance
  archive into a new empty data directory with `StoryForge.App backup restore`.
  Start the host with `--data` pointing at the restored directory and verify
  that generation history, downloads, project report artifacts and
  organization-scoped documents are present. Restore validates the archive,
  manifest hashes, SQLite integrity and audit chain before committing. Do not
  restore over a live or non-empty data directory.
- **Snapshot cleanup (manual, no schedule):** snapshots expire after 30 days,
  but the host does not run a background cleanup job. During a maintenance
  window run:

  ```bash
  StoryForge.App reporting cleanup-snapshots --data <data> [--json]
  ```

  The command marks expired snapshots as expired and clears only their
  snapshot bytes; generation jobs, audit events, source references and
  generated documents stay intact. It is idempotent and safe to run while the
  host is stopped; a second run reports zero newly expired snapshots. Backups
  take the current snapshot state, including expired/cleared snapshots, so a
  restore does not bring cleared snapshot content back. No automatic snapshot
  cleanup or retention schedule is added by reporting.
- **Acceptance coverage:** focused tests in `ReportingStoreBackupTests` cover
  `reporting.db`, project and organization-scoped generated documents and the
  manual cleanup command across a backup/restore cycle. See
  [Reporting POC and acceptance evidence](reports/reporting-poc-evidence.md#backup-restore-and-snapshot-cleanup)
  and the [full-instance backup report](reports/full-instance-backup.md).

## Upgrade and rollback

1. Read the changelog and [compatibility policy](compatibility.md) for the new
   version, including any migration note. Stop the host and take a host backup
   plus an audit backup (`StoryForge.App audit backup`).
2. Build and install the new package the same way as the first install. Each
   version gets its own `<root>/versions/<version>` folder and `<root>/data`
   stays in place. The installer preserves directories from the previous
   version's `workflows/` that are not in the new package, so legacy
   builder-published packages survive the switch and remain available to
   rollback.
3. Upgrade the Python runtime and install the matching StoryForge wheel. Keep
   the host and runtime contract versions paired.
4. Start the new version, check `GET /api/health/ready` and `diagnostics`, then
   run a small validation or test run.
5. New default distributions do not include the archived `short-drama-episode`
   or `short-drama-production` packages. If a previous version installed them,
   the upgrade keeps that copy under the new version's `workflows/`; new
   installs do not receive them. See the
   [story-production scope decision](design/story-production-scope.md).
6. To roll back, run the installer with `--rollback` (Linux) or `-Rollback`
   (Windows). It switches `<root>/current` to the previous version in
   `<root>/history` and starts it. Run it again to go further back. The
   installer leaves user data in place, but a host start can have migrated a
   database forward. If the older build cannot read the migrated schema, stop
   the host, restore the pre-upgrade backup with the older version, and then
   switch `current` back. Roll back the runtime with the host; never mix a
   newer host with an older runtime.
7. `--reset-owner` is local mode only. It removes the owner, additional users,
   login records, organizations, role assignments, service identities and
   tokens, sessions, API tokens, OAuth and MCP state, pairing codes,
   connections and connection grants/defaults, prints a new setup token and
   exits. It keeps project records, `runs.db`, artifacts, the local owner user
   record and preferences. Secrets in the runtime vault and the separate audit
   service are unchanged. Start in local mode to run it.

Upgrade and rollback are tested as a real two-version install, upgrade and
rollback flow on Linux and Windows in CI, including failed upgrades and a
runtime contract mismatch
([acceptance report](reports/upgrade-rollback-acceptance.md)). The flow uses a
loopback runtime stub, not a real provider or physical clean machine. Before
an upgrade, take an encrypted full-instance backup; see
[Full-instance backup and restore](install-and-upgrade.md#full-instance-backup-and-restore).

## Diagnostics and recovery

- `StoryForge.App diagnostics [--data <dir>] [--workflows <dir>] [--json]`
  prints versions, paths, ports, security mode and provider state.
- `StoryForge.App diagnostics --errors [filters] [--json]` queries recorded
  errors and warnings. Filters include `--since`, `--until`, `--severity`,
  `--category`, `--boundary`, `--code`, `--operation`, `--workflow`, `--run`,
  `--step`, `--attempt`, `--project`, `--provider`, `--integration`,
  `--fingerprint`, `--trace`, `--limit` and `--offset`.
- **Settings > Diagnostics** downloads a diagnostics bundle, and **Settings >
  Errors and warnings** shows queryable occurrences for the installation
  owner. Bundles remove secrets and absolute home paths. Host logs live in
  `<data>/logs/host-<date>.jsonl` (14 days kept) and `<data>/logs/host.log`
  (truncated at each start). `auth.log` is included separately as an audit
  artifact.
- `/api/health/ready` returns component checks; in Network mode it needs `read`
  scope and `installation.read` permission (installation owner). The public
  `/api/health/ready/summary` returns only ready/degraded status and is cached
  for five seconds.
- Queued or interrupted runs resume when the host starts and then once a
  minute. Each run holds a lease in `runs.db` while it runs; the owner renews
  the 5-minute lease once a minute and before each step, and a lease left by a
  crashed host expires before the next sweep.
- If the runtime is unavailable, the step and run fail and readiness reports
  `runtime: degraded`; restore the runtime and retry the step or run. Check
  the contract version and endpoint configuration.
- For a forgotten owner password or a broken local owner state, stop the host
  and use `StoryForge.App web --data <data> --reset-owner` in local mode as
  described in the upgrade section. This is destructive to accounts and
  access records; back up first.

## TLS and certificate rotation

- The host's generated certificate under `data/certs/` is reused across starts
  so paired devices keep a stable fingerprint. Delete `data/certs/` and start
  with `--create-cert` to make a new local CA and leaf certificate, or replace
  the PFX with `--cert` and a password file and restart the host.
- After a host certificate change, paired devices must pair again with the new
  fingerprint; the old pin stops the connection. Desktop browsers must trust
  the new `ca.crt`.
- Certificate files and `host.pfx.password` are sensitive. They are included
  inside the encrypted full-instance backup; for a partial host backup or a
  separate copy, copy `data/certs/` with owner-only file protection.
- A documented rotation procedure is here; dedicated rotation and re-pairing
  acceptance coverage is in the [deployment guide](deployment-guide.md), and
  physical device verification is in the
  [external-dependency backlog](backlog/README.md). Runtime TLS certificates
  belong to the runtime and are configured separately.

## Signing and update checks

- **Release signing hooks:** packages are signed only when the release owner
  supplies secrets through the environment. Set
  `STORYFORGE_RELEASE_SIGNING_KEY_FILE` to an ECDSA P-256 private key PEM for a
  detached `<archive>.sig` signature (both Linux and Windows). On Windows, set
  `STORYFORGE_SIGN_CERT_PFX` and `STORYFORGE_SIGN_CERT_PASSWORD` to
  Authenticode-sign `app/StoryForge.App.exe`; optional
  `STORYFORGE_SIGN_TIMESTAMP_URL` adds a timestamp. `SIGNING.txt` records the
  signed/unsigned status. Without these variables, a local build is marked
  `unsigned-local-build` and has no `.sig` file. Never put keys or passwords in
  arguments, logs or the repository. This repository has no production signing
  certificate; use `scripts/verify_release.py` with the published public key to
  verify a release archive and signed metadata before distribution. Rotate keys
  or certificates by publishing the new public verification key, switching the
  signing secret, then revoking the old one.
- **Verified update check (opt-in CLI):** configure `StoryForge:Update`
  (`MetadataUrl`, `PublicKeyPath` or `PublicKey`, `Channel` default `stable`,
  `TimeoutSeconds` default 5; environment form `STORYFORGE__UPDATE__METADATAURL`,
  `STORYFORGE__UPDATE__PUBLICKEYPATH`, `STORYFORGE__UPDATE__PUBLICKEY`,
  `STORYFORGE__UPDATE__CHANNEL`, `STORYFORGE__UPDATE__TIMEOUTSECONDS`) and run
  `StoryForge.App update check [--artifact <file>] [--json]`. The host fetches
  metadata and `<metadataUrl>.sig` over HTTPS (loopback HTTP for tests), verifies
  the ECDSA P-256 signature before parsing, compares semantic version and
  channel, optionally checks a local artifact SHA-256, and fails safely offline
  or on timeout without logging keys or sending telemetry. Startup never calls
  it and it never installs anything; upgrade via the documented install/rollback
  flow. See [the signing acceptance report](reports/signing-acceptance.md).
- **Verify release evidence before distributing:** use the `release-evidence` and
  `supply-chain-evidence` CI artifacts from the workflow run for the exact
  commit, keep `sbom.cdx.json`, `licence-inventory.json`,
  `licence-inventory.md` and `release-evidence.json` with the package, and use
  the `.sha256` file written when `dist/supply-chain` exists before packaging.
  Generate local evidence with
  `python scripts/generate_supply_chain_evidence.py`. Evidence is engineering
  inventory, not a legal clearance opinion. See
  [Supply-chain evidence and licence policy](supply-chain/README.md).

## Security hardening checklist

Use this checklist for a Network-mode or shared private-network deployment:

- [ ] Keep local mode loopback-only for single-user desktops. Turn on Network
  mode only when a LAN or private-network client needs the host.
- [ ] Bind one explicit LAN or private-network address, not `0.0.0.0` or `::`,
  unless every network on the machine is trusted. Do not port-forward the host
  or runtime; public internet exposure is out of scope.
- [ ] Use TLS with a certificate the clients trust, keep the CA private, and
  keep the certificate password in an owner-only file or environment secret.
- [ ] Keep a reverse proxy forwarding HTTPS only; trust no `X-Forwarded-*`
  headers in v1.
- [ ] Enable runtime authentication for any non-loopback runtime
  (`INFERENCE_AUTH_ENABLED=true`), use HTTPS and a host-trusted certificate.
  Create separate `inference` and `admin` keys, set
  `STORYFORGE__INFERENCE__BEARERTOKEN` to the inference key and
  `STORYFORGE__INFERENCE__ADMINBEARERTOKEN` to the admin key, and restrict the
  runtime port to the host.
- [ ] Use least-privilege organization and project roles, scoped service
  identities (`read`, `run`, `approve`) and short token expiry. Rotate or
  revoke tokens when access changes. Do not give automation `admin` or audit
  scopes.
- [ ] Review paired devices in **Settings > Device access** and revoke unused
  devices. Device sessions last 30 days and grant only chosen scopes.
- [ ] Back up host data with encrypted full-instance backups and protect the
  passphrase separately; rotate or update the passphrase and vault key on
  schedule. Test a restore before you need one, and keep the certificate files
  and vault protected.
- [ ] Keep the audit trail intact; run `StoryForge.App audit verify` and back
  it up. Do not expose `audit-runtime-token.json`.
- [ ] Run the dependency advisory gates and keep patch cadence: on a checkout,
  run `python scripts/check_vulnerable_dotnet.py`,
  `python scripts/check_vulnerable_python.py` and `npm audit --audit-level=high`
  in `ui/`; review the SBOM and licence inventory for releases.
- [ ] Monitor host logs, **Settings > Diagnostics** and readiness. Diagnostics
  bundles and host backups contain sensitive operational data; handle them as
  private.
- [ ] For runtime audit delivery, configure `STORYFORGE__AUDIT__REMOTEURL` on
  the host and `INFERENCE_AUDIT_SERVICE_URL`, `INFERENCE_AUDIT_SERVICE_TOKEN`
  and `INFERENCE_AUDIT_SERVICE_CA_FILE` on the runtime; restrict the audit port
  to the runtime host. Without it, remote runtime admin actions are not
  delivered to the host audit store.
- [ ] Remember the current security gaps: no production release-signing
  certificate is configured (ephemeral test signing is smoke-tested), the
  update check is manual CLI only, no independent penetration test exists yet,
  the audit listener shares the host process/OS account, and general `/api`
  limiter buckets are per process. Report suspected vulnerabilities privately
  as described in [SECURITY.md](../SECURITY.md) and do not put details in
  public issues.

See [Network security mode](security-network-mode.md),
[Deployment topologies](design/deployment-topologies.md),
[Security overview](security-overview.md) and
[SECURITY.md](../SECURITY.md) for controls and residual risk.

## Known limits

- The package smoke test builds, unpacks and starts a real package with its UI
  and offline MCP scenario on Linux and Windows CI runners. It does not test a
  physical clean machine, a Windows service, a model provider or a Network-mode
  certificate. A separate two-version install/upgrade/rollback flow runs on
  both OS runners ([report](reports/upgrade-rollback-acceptance.md)).
- Preflight is the standalone `scripts/preflight.py` script, not a host
  subcommand. Run it before start and after changes; see the
  [deployment guide](deployment-guide.md#preflight-before-start-or-upgrade).
- The partial Settings host backup excludes runtime state, vault, certificates
  and audit; use the encrypted full-instance backup or separate copies. Project
  backup is one project at a time and excludes many review and operation tables.
  Schedule and retention are configured through `StoryForge:Backup`; automatic
  backup validation beyond restore checks and a long-duration soak are not
  claimed. See [the reliability and load report](reports/reliability-load-2026-12.md).
- Project ownership transfer and some project membership actions remain
  API-only. Organization onboarding, lifecycle, leave and service-identity
  management are available in the Organizations page.
- Release signing hooks and a manual verified update-check CLI exist, but no
  production signing certificate is configured and there is no background
  update check or auto-install. Automated axe/WCAG checks and keyboard checks
  run in Browser E2E; a manual screen-reader walkthrough and 200% text zoom are
  still tracked in
  [the accessibility verification report](reports/accessibility-verification.md).
- The production media path uses fake engines in automated tests; real effect
  and generative video engines are not implemented.
- `docs/compatibility.md` records supported contract versions and the
  deprecation rules. Check it before integrating or upgrading.
