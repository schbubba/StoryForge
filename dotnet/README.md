# StoryForge .NET application

`StoryForge.App` is the console host for declarative workflow packages. It
discovers, validates and runs packages, and it serves the application API. The
`web` host is loopback-only in local mode; Network mode adds TLS, owner login
and paired devices. The Python inference service does the model calls.

## Layout

```text
dotnet/
    InferencePlatform.sln
    src/
        InferencePlatform.Client/          # transport, SSE, DI
        InferencePlatform.Client.Generated/ # Kiota output; never edited by hand
        InferencePlatform.Contracts/       # provider-neutral contracts
        StoryForge.Conductor/              # package discovery, validation, run order
        StoryForge.Core/                   # workflow contracts, artifact graph, diff
        StoryForge.App/                    # console host and workflow API
    tests/
        InferencePlatform.Client.Tests/          # mock HTTP + SSE, no network
        InferencePlatform.Client.ContractTests/  # checked-in OpenAPI contract
        InferencePlatform.Client.LiveTests/      # opt-in live engine tests
        InferencePlatform.Client.StubServerTests/# stub server behaviour
        StoryForge.Tests/                        # host, package and run tests
```

Dependency direction:

```text
StoryForge.App        -> StoryForge.Conductor -> StoryForge.Core
StoryForge.App        -> StoryForge.Core
StoryForge.App        -> InferencePlatform.Client -> InferencePlatform.Contracts
```

`StoryForge.Core` does not reference `StoryForge.Conductor` or
`StoryForge.App`. A test enforces this direction and the ownership of
representative platform types.

## Commands

```text
StoryForge.App workflow types
StoryForge.App workflow list [--workflows <dir>]
StoryForge.App workflow validate [--workflows <dir>]
StoryForge.App workflow run --id <id> --version <v> --inputs <json>
    --project <projectId> [--workflows <dir>] [--provider <id>] [--model <id>]
    [--out <dir>] [--data <dir>]
StoryForge.App workflow runs [--data <dir>] [--limit <n>]
StoryForge.App workflow approve <runId> <stepId> --decision <approved|rejected|changes_requested>
    [--note <text>] [--actor <name>] [--data <dir>]
StoryForge.App workflow cancel <runId> [--data <dir>]
StoryForge.App workflow artifacts <runId> [--data <dir>]
StoryForge.App workflow batch --inputs <json> --project <projectId>
    [--workflows <dir>] [--provider <id>] [--model <id>]
    [--out <dir>] [--data <dir>]
StoryForge.App project backup <projectId> --to <archive> [--data <dir>]
StoryForge.App project restore <archive> [--data <dir>] [--force]
StoryForge.App diagnostics [--data <dir>] [--workflows <dir>] [--json]
StoryForge.App audit verify [--data <dir>] [--json]
StoryForge.App audit backup --to <file> [--data <dir>] [--json]
StoryForge.App audit restore <file> [--data <dir>] [--force] [--json]
StoryForge.App audit purge --before <timestamp> [--data <dir>] [--json]
StoryForge.App backup create --data <dir> [--output <dir>] [--passphrase-file <path>] [--json]
StoryForge.App backup list --data <dir> [--json]
StoryForge.App backup status --data <dir> [--json]
StoryForge.App backup restore <archive> --data <dir> [--passphrase-file <path>] [--json]
StoryForge.App reporting cleanup-snapshots --data <dir> [--json]
StoryForge.App update check [--artifact <file>] [--json]
StoryForge.App web [--workflows <dir>] [--data <dir>] [--ui <dir>]
    [--mode local|network] [--host <addr>] [--port <n>]
    [--cert <pfx>] [--cert-password-file <path>] [--create-cert]
    [--reset-owner] [--google-calendar] [--google-calendar-two-way]
    [--google-calendar-client-id <id>]
    [--google-calendar-redirect-uri <uri>]
```

`web` reads non-secret Google Calendar settings from the
`StoryForge:GoogleCalendar` configuration section and accepts the calendar flags
above as overrides. The feature is off by default; `--google-calendar-two-way`
requires enablement, and an enabled feature validates its client id, redirect
URI and HTTPS endpoints before serving. The OAuth client secret is read only
from `STORYFORGE_GOOGLE_CALENDAR_CLIENT_SECRET`, never from configuration files.

`workflow types` prints the supported step types and capabilities with their
versions. `workflow list` prints each valid package identity, version and
directory. `workflow validate` also prints every diagnostic and exits 3 when any
package is invalid or no package is found.

`workflow run` reads a JSON object of named inputs, creates a run in
`<data>/runs.db`, executes the steps in dependency order and writes each step
output plus `run.json` when `--out` is set. Every new run needs `--project`: an
active project id from the Projects page of the web UI. Duplicate project names
are allowed, so use the id, not the name. An unknown or archived project id is
refused and creates no run. A run also stores the SHA-256 content hash of the
package directory it started from, so a later package edit does not change what
an old run reports it used. The run record holds the provider,
model and request id of every step. A run that reaches an approval step pauses
and exits 0; approve it with `workflow approve`. The run stores its `--out`
folder, so `workflow approve` and `workflow cancel` rewrite `run.json` there
with the final status, even without the flag.

`workflow batch` also needs `--project`, and files every run under that project.
It reads `{ "runs": [{ "id", "version", "inputs" }] }` and queues one run per
entry. Entries may name different packages. It runs them one at a time and
stops at each approval. A failed run does
not stop the batch; it writes `<out>/batch.json` with each run id, workflow,
status and error, and exits 4 when one failed. The report also has `total`,
`started` and `failed` counters. `started` counts runs that recorded a `run.started` event.
`failed` counts failed and cancelled runs. A start failure writes
`started: 0`, `failed: 0`, an empty `runs` array and an `error`.
An interrupted batch cancels the runs that have not started, so the
report shows their final cancelled status and no run is left `queued`.

The web host resumes queued or interrupted runs when it starts and then once
a minute. Each run holds a lease in `runs.db` while it executes, so a second
host cannot run the same run. The owner renews the 5-minute lease once a minute
and before each step. A host that loses the lease stops before the next step.
A lease left by a crashed host expires, and the next sweep resumes the run.

`workflow artifacts` lists the results of a finished or paused run. Every
successful step result is stored as a JSON artifact under
`<data>/projects/<projectId>/artifacts/`, named by its SHA-256. The host writes
`manifest.json` there once when the run stops, not after each step. Each row records the step, the attempt, the media
type, the byte length and a `source` link such as `step:outline#1`.

## Project storage, backup and restore

One run stores a copy of its package, named by the package content hash:

```text
<data>/
    runs.db
    artifacts/                              # files from before P4.1 only
    projects/<projectId>/
        artifacts/<hash>.json
        artifacts/manifest.json
        packages/<packageHash>/             # the package a run started from
```

A second run with the same package hash reuses one snapshot. The stored run
keeps the snapshot path, so a later edit to the live package does not change an
old run. A run from before the snapshot change falls back to its live package
path when no snapshot exists.

On start, the host copies old global artifact files into the project directory
and updates the rows. It keeps the old file as a fallback; it does not delete
`<data>/artifacts/`. The copy goes through a temporary name and the row changes
only after the copy lands, so an interrupted migration leaves the old file or
the new file, never a truncated one. The next start checks the SHA-256 and
repairs a missing or wrong target without a second copy. Content links resolve
only below `<data>` and never return an absolute host path.

```bash
dotnet run --project dotnet/src/StoryForge.App -- project backup project_abc \
  --to backups/project_abc.zip
dotnet run --project dotnet/src/StoryForge.App -- project restore \
  backups/project_abc.zip --data restored
```

`project backup` writes one zip: the project rows in `runs.db`, the project
directory with artifact files and package snapshots, and `format.json` (format
`storyforge-project`, version 1). `project restore` creates the current schema
on a clean data directory, then writes the rows and files. It refuses an
unknown format version, and it refuses an existing project id unless `--force`
is set. A restored run points at the restored package snapshot. The exit code
is 2 for a usage error and 3 for a refused backup or restore.

Limits and exclusions:

- A backup holds one project. There is no cross-project archive.
- The archive is not encrypted. Store it where the artifact content may live.
- Rows and files grow without an automatic size or age limit. There is no hard
  delete and no automatic cleanup of old snapshots or archives. Archive is the
  only retention action, so a project directory keeps its files until the owner
  removes it.
- Approval decisions, run events, settings and artifact lineage rows are
  included. Inference service state, host credentials, `app.db` (preferences,
  connections and grants), `.env` files, the UI build and logs outside the
  project directory are not.
- Restore does not resume a run. A waiting approval stays waiting.

## Business operations (Phase 1)

Operations data lives in a separate `<data>/operations.db` store. The host
creates and migrates it on startup. Host backups include `operations.db`;
project backups never include operations data.

- **API:** `/api/operations` covers operations, records, parties, commitments,
  links, operation and organization timelines, teams, queues, work items,
  decisions and read-only definitions. `GET /api/operations/today`,
  `/api/operations/overdue` and `/api/operations/decisions` serve the views.
- **Time zone:** the local day uses the caller's stored `timezone` preference
  and falls back to UTC. The optional `asOf` query parameter overrides the
  current instant.
- **Timeline:** organization timeline reads newest first; operation timeline
  reads oldest first. Both accept `limit` and an opaque `cursor` from
  `nextCursor`. Entries include typed `links` to operations, work items,
  decisions, records, commitments, parties, queues, teams and external
  references.
- **Definitions:** definitions and sample import are API-only. The UI shows
  published definitions read-only and imports a sample only on an explicit
  action. New organizations are never seeded automatically.
- **UI:** the Operations navigation group contains Today, Work items, Queues,
  Decisions and Definitions. Definitions show fields, links and timeline;
  work-item pages assign, transition and handle standalone decisions.
- **Permissions:** `operations.read` and `operations.definitions.read` map to
  the `read` scope; `operations.write`, `operations.work.write`,
  `operations.work.assign`, `operations.decision.review` and
  `operations.definitions.manage` require the `admin` scope. Decisions remain
  human-only.
- **Retention, deletion and privacy:** idempotency records older than 24 hours
  are pruned by the host retention loop. Removing an organization purges that
  organization's operations rows in one transaction; `--reset-owner` purges
  all operations data while keeping project and run data. Operations, records
  and definitions have no automatic age-based deletion in Phase 1;
  `retentionHint` is declarative. Personal and financial fields use sensitivity
  tags, personal fields are non-searchable and not indexed, timeline and audit
  metadata carry ids and safe codes only, and definitions reject secret-like
  field names such as `password`, `token` or `secret`.

## Workflow commands and stages

| Command | Work |
|---|---|
| `workflow run --id <package> --project <projectId>` | Runs every step of the package in dependency order. |
| `workflow approve` | Records a `human.approval` step decision and rewrites the run snapshot. |
| `workflow batch` | Runs each entry in a `runs` manifest and reports each result. |
| `workflow artifacts` | Lists the stored result of every succeeded step. |
| `workflow runs` | Lists recent runs. |

`workflow approve --decision changes_requested --note "<reason>"` asks for
changes when the step has a `reviseStep` configuration. The run then marks the
named step and its dependents `superseded`, runs them again, and pauses at the
same approval for a new decision.

`diagnostics` prints versions, paths, package state, recent runs and the
inference health check. It exits 0 when the service is down, so it runs before
the host starts. For a packaged install, see
[Install and upgrade](../docs/install-and-upgrade.md).

`audit` operates on the separate security audit database (`<data>/audit.db`):
`verify` checks the hash chain and retention anchor, `backup` copies and verifies
a standalone audit backup, `restore` verifies a backup before replacing the live
database (requires `--force` when it exists), and `purge --before <UTC time>`
deletes the oldest prefix through the controlled retention path and appends a
retention event. Audit backups are excluded from the partial Settings host backup
and included in the encrypted full-instance backup; see
[Platform security audit service](../docs/design/security-audit.md) and
[Full-instance backup and restore](../docs/install-and-upgrade.md#full-instance-backup-and-restore).

`backup` creates and restores the passphrase-encrypted full-instance archive
(`.sfbackup`), lists stored full-instance archives and reports the latest
scheduled backup status. The passphrase comes only from
`STORYFORGE_BACKUP_PASSPHRASE` or an owner-only file, never a command-line
argument. `restore` refuses a live or non-empty data directory and validates the
archive in a staging directory before committing. `update check` is the explicit
opt-in verified update check; it never runs at host startup and never installs an
update.

`reporting cleanup-snapshots` is the manual maintenance command for Reporting
input snapshots. It marks snapshots past their 30-day retention as expired and
clears only their snapshot bytes; generation history, audit events and generated
documents remain. It prints the number of snapshots expired in this run and
accepts `--json`. There is no scheduled snapshot cleanup job; run the command
while the host is stopped if snapshot space must be reclaimed early. See
[Document reporting backup, restore and cleanup](../docs/operator-guide.md#document-reporting-backup-restore-and-cleanup).

`web` serves the workflow API. The default `--mode local` stays on a loopback
address: the workflow API has no authentication, so it refuses a non-loopback
bind.
`--mode network` allows a LAN address and adds a TLS certificate, an owner
login, sessions, CSRF checks, a login rate limit and device pairing. It refuses
to start until an owner account exists and a certificate is available; see
[Network security mode](../docs/security-network-mode.md).

With `--ui <dir>`, the host also serves a built UI at the root on the same
origin. The default is `ui/dist`. When the directory has no `index.html`, the
host serves the API only.

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 2 | Usage error |
| 3 | Unusable package, input or configuration |
| 4 | Inference or step failure |
| 130 | Cancelled |

## Running a package

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow run \
  --id short-drama-episode --version 1.0.0 \
  --inputs .experiments/workflow-run-e2e/inputs.json \
  --project <projectId> \
  --out out \
  --provider lmstudio \
  --model 'ae8045ac2bd216293ca49a3065da2c942dde4b68@q4_k_m'
```

`inputs.json` is an object with one value per required package input. The
`short-drama-episode` package needs `brief` and `context`. `--provider` and
`--model` select the inference target; without them the service chooses.

The package owns its prompts. Each step sets `system`, `template` and `format`
in `config`. The runtime fills `{{name}}` placeholders from the step
configuration and then from the step inputs, and writes the result under the
output name the step declares.

## Network mode

`--mode network --create-cert` makes a local CA and a certificate for the bind
address under `data/certs`. The first start in local mode prints a one-time
`setup token:` line. When its output is redirected to a log, the host writes the
token to `data/setup-token` instead, with owner-only permissions, and removes it
after setup. `POST /api/auth/setup` creates the owner over loopback.
The owner then signs in and pairs devices from **Settings**. The QR code carries
the certificate fingerprint. The trust boundary and the setup steps are in
[Network security mode](../docs/security-network-mode.md).

## Workflow API

`StoryForge.App web --workflows <dir> [--ui <dir>]` serves the core routes
below. The application API route list is in
[`openapi.app.json`](../openapi.app.json). In Network mode every `/api` route
needs a session or token except the public routes (`/api/health`,
`/api/health/ready/summary`, `/api/info`, `/openapi.app.json`,
`/api/auth/setup`, `/api/auth/login` and `/pair`); see
[Network security mode](../docs/security-network-mode.md).

The Network listener also serves the OAuth routes and the MCP endpoint. The
discovery routes are `GET /.well-known/oauth-protected-resource`,
`GET /.well-known/oauth-protected-resource/mcp` and
`GET /.well-known/oauth-authorization-server`. The flow routes are
`GET` and `POST /oauth/authorize`, `POST /oauth/login`, `POST /oauth/token`
and `POST /oauth/revoke`. `POST /mcp` accepts an audience-bound OAuth access
token and relays through the loopback Python adapter bridge; see
[MCP server](../docs/design/mcp-server.md).

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/workflows` | List valid packages visible to the active organization and discovery diagnostics. |
| `GET` | `/api/workflows/{id}/{version}` | Inspect one visible package, its models, steps and scope. |
| `POST` | `/api/workflows/validate` | Validate a package directory below a visible workflow root; optional `scope` (`installation` or `organization`, default `installation`). |
| `GET` | `/api/workflow-contracts` | List supported step types and capabilities. |
| `GET` | `/api/auth/me` | Current identity, `activeOrganizationId` and visible `organizations`. |
| `GET` | `/api/organizations/active` | Read the active organization. |
| `PUT` | `/api/organizations/active` | Select the active organization. |
| `GET` | `/api/invitations` | List the current user's pending organization invitations. |
| `POST` | `/api/invitations/{invitationId}/accept` | Accept an organization invitation. |
| `POST` | `/api/invitations/{invitationId}/reject` | Reject an organization invitation. |
| `GET` | `/api/connections` | List visible user connections and read-only installation defaults (`read`). |
| `POST` | `/api/connections` | Create a user connection with non-secret metadata (`admin`). |
| `PATCH` | `/api/connections/{connectionId}` | Change label, account label, status or allowed public config (`admin`). |
| `DELETE` | `/api/connections/{connectionId}` | Disable a user connection and revoke its project grants (`admin`). |
| `PUT` | `/api/connections/{connectionId}/credential` | Set or remove the write-only runtime-vault credential (`admin`). |
| `POST` | `/api/connections/{connectionId}/verify` | Verify a user connection and store a non-secret summary (`admin`). |
| `GET` | `/api/user/preferences` | Read the current user's safe preferences (`read`). |
| `PATCH` | `/api/user/preferences` | Merge safe user preferences; refuses unknown, host-setting or secret-like keys and values (`admin`). |
| `GET` | `/api/projects` | List the current user's projects, with run counts. |
| `POST` | `/api/projects` | Create a project. |
| `GET` | `/api/projects/{projectId}` | Inspect one project. |
| `PATCH` | `/api/projects/{projectId}` | Change a project name, description or safe settings. |
| `POST` | `/api/projects/{projectId}/archive` | Archive an active project; 409 with `blockingRunIds` while a run is active. |
| `POST` | `/api/projects/{projectId}/restore` | Restore an archived project; runs and artifacts stay. |
| `GET` | `/api/projects/{projectId}/connections` | List the project's connection grants (`read`). |
| `PUT` | `/api/projects/{projectId}/connections/{connectionId}` | Grant allowed operations and optionally set or clear the project default (`admin`). |
| `DELETE` | `/api/projects/{projectId}/connections/{connectionId}` | Revoke a project grant (`admin`). |
| `GET` | `/api/projects/{projectId}/approvals` | List pending approvals across the project's runs, oldest first. |
| `GET` | `/api/runs` | List runs; filter with `projectId` and `status`, page with `limit` and `offset`. |
| `GET` | `/api/projects/{projectId}/runs` | List the runs of one project. |
| `GET` | `/api/projects/{projectId}/artifacts` | List artifact families and versions; page with `limit` and `offset`. |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}` | Read version metadata and lineage; pass `projectId`. |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}/content` | Read the stored bytes; pass `projectId`. |
| `GET` | `/api/audit/events` | Query the security audit trail (`audit-read`); filters and limit up to 200. |
| `GET` | `/api/audit/events/{eventId}` | Read one audit event (`audit-read`). |
| `GET` | `/api/audit/export` | Export audit events as NDJSON (`audit-export`). |
| `GET` | `/api/audit/integrity` | Verify the audit hash chain (`audit-read`). |
| `POST` | `/api/audit/retention/purge` | Delete an old audit prefix before a UTC cutoff (`audit-admin`). |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}/diff` | Compare with the parent version; pass `projectId`. |
| `POST` | `/api/runs` | Start a run; `projectId` names an active project. |
| `GET` | `/api/runs/{runId}` | Inspect a run, its steps and approvals. |
| `GET` | `/api/runs/{runId}/events` | Stream run events as SSE. |
| `POST` | `/api/runs/{runId}/cancel` | Cancel a run. |
| `POST` | `/api/runs/{runId}/steps/{stepId}/decision` | Approve or reject a step. |
| `GET` | `/api/health/ready/summary` | Public readiness summary before sign-in. |
| `GET` | `/openapi.app.json` | Read the application OpenAPI document. |

The API calls `WorkflowPackageLoader` on the installation root and the active
organization's root, then merges the visible catalog with the platform
catalogs. It does not read YAML or repeat validation. Package and model paths in
responses are relative to the owning package root. Package summaries and
details include `scope`; another organization's package or draft returns `404`.
The absolute package directory is not returned.

A new run needs a `projectId` and is refused when the project is missing or
archived. Runs that predate projects are filed into one `Unfiled runs` project
when the host starts, so they stay visible without inventing one project per
run. Project responses never carry the host storage path.

Run start checks each declared service operation against a project connection
grant or an installation default. A missing or revoked user connection grant,
an unavailable selected connection, or a missing secret refuses the run before
it is queued; a non-keyed installation default keeps using provider settings.

Installation default connections are read-only in `/api/connections` and stay
managed through provider settings. User connection credentials are write-only:
the host forwards the value in memory to the Python runtime vault and never
stores, logs or returns it. Project grants name a connection id and allowed
operations; disabling a user connection revokes its grants, and project
defaults select the connection for a service kind when a run does not name one.

Every request resolves one user id (`user_local_owner` in local mode; the user
linked to the session or token in Network mode). Projects carry an owner and a
project owned by another user returns 404. Existing projects and credentials are
backfilled to `user_local_owner` on startup. `--reset-owner` removes login
credentials, additional users, organizations, roles, service identities,
connections, sessions, devices, tokens, pairings and all operations data in
`operations.db` but keeps project records, runs, artifacts, the local owner user
record and its preferences. Projects
owned by removed users or organizations stay stored but are not visible to the
new owner; secrets in a separate runtime vault and the separate audit service
are not changed.

Security-relevant actions also write to the isolated audit API and separate
`audit.db` (its own loopback listener, `/v1` API, hashed service tokens and
`audit-read`/`audit-export`/`audit-admin` host scopes). Ordinary `admin` does not
imply audit access in Network mode; the owner session and local mode have all
scopes. Host backups include `operations.db` and exclude `audit.db`, `auth.log`
and the runtime audit token files; project backups exclude operations data. Use
the `audit` commands for a separate verified audit backup. See
[Platform security audit service](../docs/design/security-audit.md).

## Configuration

`appsettings.json` holds the inference connection. Environment variables
override it. The section is `StoryForge:Inference` and the keys are:

| Key | Default | Rule |
|---|---|---|
| `BaseAddress` | `http://127.0.0.1:8080` | Absolute `http` or `https` address of the Python runtime. Plain `http` is accepted only for a loopback host. |
| `BearerToken` | unset | Sent as `Authorization: Bearer` on every runtime call: steps, upload staging, provider settings, connections, readiness and diagnostics. Use an `admin`-scoped runtime key today, because the combined calls need `read`, `inference` and `admin`. Rejected at startup if it contains whitespace or control characters. |
| `RequestTimeout` | `00:10:00` | Positive or infinite. Non-streaming call bound and the `web` step timeout. |
| `StreamIdleTimeout` | `00:05:00` | Positive or infinite. Longest wait for the next stream event. |
| `MaxResponseBodyBytes` | `67108864` | Positive response body cap in bytes. |

Local loopback:

```bash
STORYFORGE__INFERENCE__BASEADDRESS=http://127.0.0.1:8099
```

Remote runtime over HTTPS:

```bash
STORYFORGE__INFERENCE__BASEADDRESS=https://runtime.example:8443
STORYFORGE__INFERENCE__BEARERTOKEN=<runtime admin key>
```

The host does not create or store runtime keys. A narrower two-key model (one
`inference` key for steps and one `admin` key for provider settings) is target
architecture, not current behavior.

`AppSetup.BindInferenceOptions` validates the settings at startup, so a bad
address or token stops the host with exit code 3 instead of failing on the first
step. The `web` host uses the same section; there is no `web --inference` flag.
The endpoint and token are not stored in `data/host-settings.json`, so they are
not changed from the Settings page.

The host reads configuration from its own directory, not the working directory,
so a package directory cannot redirect the inference endpoint.

Keep the runtime key out of committed files, logs and diagnostics. One runtime
endpoint serves inference, media and workflow steps today. For the supported
topologies, remote runtime setup, TLS trust and threat model, see
[Deployment topologies](../docs/design/deployment-topologies.md).

## Tests

```bash
dotnet test dotnet/InferencePlatform.sln
```

The suite covers package discovery and validation, the run engine, the run
store, approval pause and resume, the workflow command, the workflow API, the
host usage text and the inference client. It uses no network and no model. The mock harness always serves without authentication:
it has no API-key store, so it needs no key.

CI runs the offline suites with `coverlet.collector` and checks production
coverage under `dotnet/src` against the repository
[coverage baseline](../docs/quality/coverage.md). The coverage command writes
raw Cobertura and TRX files under `coverage/raw/dotnet`; `coverage/` is ignored
by git.

## Package format

The package format, step-type contracts, prompt templates and validation rules
are documented in
[`docs/design/declarative-workflows.md`](../docs/design/declarative-workflows.md).
