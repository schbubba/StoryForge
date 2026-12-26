# StoryForge target architecture

Status: target design complete; the current state is checked against the code.
This document is the target for StoryForge v1. It answers the open architecture
questions in issue #386 and the runtime questions in
`docs/design/declarative-workflows.md`. It does not implement the design.

Commands shown as `storyforge host …` are target commands. The host today has
`web`, `project`, `diagnostics`, `audit`, `backup`, `update` and the `workflow`
group; it has no `host` group.

Every endpoint in §6.3 is the target. Section 2.1 lists what the host serves
today. The remaining route gaps are named in §2.1.

Related research: [`protected-workflows.md`](protected-workflows.md) covers
package trust and privileged step access,
[`user-ownership-layer.md`](user-ownership-layer.md)
covers user ownership, service connections and project grants,
[`business-operations-layer.md`](business-operations-layer.md) covers the
business operations layer, organizations, work items, rules, calendars,
resources, reservations and integrations,
[`review-cadence.md`](review-cadence.md) covers the maintainability review
and nightly review cadence, [`resource-aware-scheduling.md`](resource-aware-scheduling.md)
covers deferred work and resource limits, [`provider-specialization.md`](provider-specialization.md)
covers domain metadata and evaluation, [`vocabulary-frequency.md`](vocabulary-frequency.md)
covers usage word counts, [`mcp-server.md`](mcp-server.md) covers the MCP
server plan, [`workflow-organization-scoping.md`](workflow-organization-scoping.md)
covers organization ownership and visibility for published workflows and
drafts, and [`deployment-topologies.md`](deployment-topologies.md) covers
the supported deployment topologies, remote Python service configuration,
native client host selection, the deployment threat model and risk register.

Checked against the merged implementation on 2026-12-16 and updated for
organization management, the workflow builder and the current UI on 2026-12-20.
Updated on 2026-12-24 for the business operations layer (through Phase 7) and
declarative agents, and on 2026-12-26 for the implemented first reporting slice
and platform calendar C1–C10. M11 (project model) is complete. Architecture
phases 0, 2, 3 and 4 are done. Architecture phases 1, 5, 6 and 8 are partial.

The words in this document have these meanings:

- **Host**: the .NET process that owns state, files, the API and the UI.
- **Runtime**: the Python process that runs model inference, media engines and
  workflow step handlers.
- **Conductor**: the C# component that plans and coordinates a workflow run.
- **Package**: a portable workflow definition. It contains no executable code.
- **Run**: one execution of one package for one project.
- **Step**: one operation in a run. A step uses one supported step type.
- **Artifact**: a stored result with lineage and a content hash.

## 1. Goal

StoryForge is a local-first workflow application for one local installation.
It runs on the owner's computer. It keeps the project, the workflow definitions
and the artifacts under the owner's control. It uses a model provider only when
a step needs one.

Core 1.0 scope is the workflow builder, organizations and general workflows.
Story production is separate and out of scope. The short-drama packages are
archived under `archive/workflows/` and are not part of the default distribution
(see [story-production scope](story-production-scope.md)). The representative
contracts and package examples below that use `short-drama-episode` are
historical package-format examples, not default installation packages.

The design must meet these goals:

1. One host owns project state, orchestration and the API.
2. One web client serves desktop browsers and mobile shells.
3. The CLI remains a first-class client.
4. Workflow packages stay portable. They name step types, not code or providers.
5. Every result is reviewable, versioned and traceable.
6. A run survives a host restart without losing completed work.
7. The default install is private to the local machine.
8. Mobile and tablet access is possible, but only with explicit security.
9. The system works without a cloud account.
10. A failed provider or runtime does not corrupt project state.

### Non-goals for v1

- Multi-user collaboration or shared workspaces.
- Cloud sync, cloud hosting or a vendor account.
- A native desktop or mobile UI. Capacitor wraps the same web client.
- Nested model schemas and model reference cycles.
- A marketplace for third-party code.
- Generated video with a real engine.
- Running the .NET host on a phone or tablet.

## 2. Current state

The facts below come from the repository at this design.

| Area | Today | Gap for the target |
|---|---|---|
| Host | `StoryForge.App` is a console host and composition root. `Application.cs` dispatches `workflow`, `project`, `web`, `diagnostics`, `audit`, `backup` and `update`. | The host is not a reusable application service layer. There is no `host` command group. |
| Review UI | `ui/` is a React and Vite single-page app with generated API types, served by `web --ui`. Pages cover workflows, the workflow builder, projects, project detail, runs, run detail, the approval inbox, batches, batch detail, organizations (including service identities and agents), business operations, Calendar with sharing/sync, Reporting, settings, setup and login. Project detail shows an overview with edit and archive/restore, file uploads, runs, the approval queue, declared workflow deliverables with produced artifact versions, an export section with the review gate, the host's one Markdown format, progress and completion state, one download action and source artifact/run lineage, artifact versions, preview and diff; completed export metadata stays in session storage for reload consistency while the gate and deliverables reload from the API; the dedicated artifact browser at `/artifacts` searches families and versions, shows lineage and provenance with run/step links, previews text, JSON, image, audio and video content through the range-enabled content endpoint, compares versions with a line diff, and shows artifact decision controls with note and confirmation, human ratings, revision requests and revision accept/reject/rollback states; it keeps artifact review separate from the run approval gate. Project detail adds a QA review section with the export gate, blocker links to artifact versions, stored QA reports, latest QA review/calibration and a run-report action; a blocked export names the open QA gate and its blockers. The approval inbox at `/approvals` gathers waiting steps across active and archived projects, oldest first, with project/run links and `?run=...&step=...` deep links; its review panel shows the prompt and resolved subject, cover and README content next to a required Approve/Reject choice and optional note, blocks duplicate submits, keeps the note on failure, refreshes closed or already-decided approvals with a clear message, and shows the resulting run state and next step. Uploads on active projects link to the workflow catalog handoff; binary inputs are sent as an upload artifact reference and staged by the runtime, and markdown briefs map into object input fields. The catalog renders model-driven input forms with a JSON fallback, validates fields before start, and sends an idempotency key for an unchanged retry. Archived projects show download only. Unsaved edit drafts survive a project reload, and stale writes show a conflict with reload. The project list supports an archived filter, create and load-more paging. The runs list filters by project, workflow and status, refreshes active rows and uses load-more paging. Run detail shows declared workflow deliverables with produced artifact versions and lineage, attempt history with timing, diagnostics, request IDs and output references, live events, cancel confirmation, failed-step and failed-run retry, resume, and explanations for unavailable actions; active runs poll while SSE reconnects without duplicate or reordered events. Batch pages list and inspect batches, link child runs, and confirm cancel for queued children. The workflow builder at `/workflow-builder` creates, copies or imports drafts, edits workflow profile, models, inputs, outputs and steps with contract-driven rules, validates, tests, publishes, exports and deletes drafts; read-only sessions see disabled editing controls. The Organizations page at `/organizations` manages organization creation, active-organization switching, profiles, lifecycle, members and roles, invitations, ownership transfer, service identities and agents; the header has an active organization selector. Settings shows host mode and readiness, safe host settings with restart status, provider list with endpoint verification, enablement and model load/unload, user connections, preferences, TLS status with generate/import/CA download, backup listing and creation, diagnostics bundle creation and download, queryable errors and warnings, password change, API token creation with one-time reveal and revoke, devices and pairing, the API version, data summary and sign out. | Media playback depends on browser codec support; unsupported media shows a message and download. |
| App API | Workflow list, detail, validate and contracts; workflow-builder templates, drafts, validation, draft test runs, publish, import/export and versions; organizations, active organization selection, membership, roles, invitations, lifecycle, ownership transfer and service identities; durable runs with events, cancel, resume and approval; projects with safe settings, archive, restore, approval queue, uploads and exports; project runs; batches; artifact families, versions, content, diff, decisions, ratings and revisions; QA routes; auth, devices and pairing; user preferences; settings, providers, models, TLS, backups and diagnostics; connection metadata, vault credential proxy and project connection grants; platform calendar calendars, events, entries, feeds, connections and sync routes; reporting catalog, generation, organization-document and download routes; health, info and request ids. | Target families still missing: project hierarchy, context, story bible, characters, canon, the review inbox and the QA continuity check. See §2.1. |
| Conductor | Discovers and validates packages, stores runs, executes steps, pauses for approval, snapshots packages and stores artifacts under the project directory. | It runs one package at a time; there is no parallel scheduler. A local benchmark at concurrency 4 completed 160 requests with 0 errors (p95 about 119 ms, max 1 parallel run) and safe retry/resume after runtime faults or restart; this is single-host overhead, not a scale promise. |
| Python | FastAPI service for inference, media, providers, auth, admin settings and the workflow step runtime. It has an OpenAPI document and a generated C# client. | The text handlers have a real model run; the media handlers have fake-engine coverage only. |
| Storage | SQLite `runs.db` for projects (with `owner_user_id` and `organization_id`), runs, steps, events, artifacts and approvals; `app.db` for users, organizations, role assignments, service identities, safe user preferences, the owner account and linked credentials, tokens, connection metadata and project connection grants; `audit.db` as the separate append-only hash-chained security audit store; `operations.db`, `calendar.db` and `reporting.db` as the separate Business Operations, Calendar and Reporting stores; and `rate-limits.db` for persistent login/pairing counters. Artifact files, organization report documents and package snapshots live under the data directory. Partial host backups exclude the reporting and calendar stores; encrypted full-instance backups include them. | The target per-project `project.db` and temporary run workspaces are not built. |
| Business operations | `StoryForge.Operations` owns a separate `operations.db` for organization-scoped operations, records, work items, queues, decisions, commitments, rules and triggers, calendars, resources and reservations, integrations, saved views, reports and bounded exports; it exposes `/api/operations` routes and dedicated UI pages; see [business-operations-layer.md](business-operations-layer.md). | The layer is documented in its own design record and is not enumerated in the M1 target sections. |
| Security | `web` in `LocalOwner` mode is loopback only and checks Host and Origin. `Network` mode adds TLS, user login, sessions, CSRF, login limits and device pairing. Organization and project roles, service identities and narrowing credential scopes are enforced by RBAC; see [organization-rbac.md](organization-rbac.md). Bearer tokens have scopes, including separate `audit-read`, `audit-export` and `audit-admin` scopes. Every request resolves a user or service identity; other-organization or invisible resources return 404 and visible resources without permission return 403. A dedicated audit API (loopback by default, optional authenticated HTTPS listener for remote runtimes) and hash-chained `audit.db` record security events; see [security-audit.md](security-audit.md). The Python service has optional Bearer keys, scoped inference/admin keys and TLS rules. | The host has no CORS middleware; the Vite development server proxies `/api`. `/api` has a configurable general rate limiter with separate expensive-route budgets; login and pairing counters persist in `rate-limits.db`; see [security-network-mode.md](../security-network-mode.md#rate-limits-and-abuse-controls). The UI has an **Organizations** page for onboarding, organization creation, active organization switching, lifecycle confirmations and recovery, profiles, members and roles, invitations, ownership transfer, leave, service identities and agents. |
| Packaging | `package.sh` and `package.ps1` build a folder distribution with a self-contained .NET runtime and optional external signing hooks. `install.sh` and `install.ps1` install, upgrade and roll back. | No production code signing key/certificate and no automatic background update check; the verified update check is explicit CLI only. |
| Workflow I/O | Packages declare workflow inputs and outputs; a run validates its inputs before any step runs, and a declared output marks the final artifact of its step. The workflow detail lists the declared outputs, and the run page shows output references with their declared output names. | Media playback depends on browser codec support; the artifact browser shows a clear message and download link for unsupported media. |
| MCP gateway | `python -m inference.mcp` is an optional stdio gateway in the Python runtime, and also runs a loopback-only adapter bridge for Network mode. It calls host `/api` routes only with the caller credential (stdio) or a per-request short-lived delegation (HTTP): workflow, project and run reads; project creation; confirmed run start and cancel; artifact metadata and bounded content; resources, templates and the `run_workflow` prompt. It has no database, workflow catalog, execution engine, approval decisions or public HTTP listener. The host owns `/mcp` Streamable HTTP, OAuth 2.1/PKCE, audience-bound MCP tokens, metadata, limits and audit (#819, #821). | Workflow organization scoping is implemented per [`workflow-organization-scoping.md`](workflow-organization-scoping.md); the gateway relies on host-filtered catalogs and adds no filter. |

### 2.1 Current host API and UI

The current API snapshot is the checked-in `openapi.app.json`. The host serves
these route families today. The checked-in contract lists native calendar/event
and reporting routes plus the host-mapped calendar feed, connection and sync
routes (including the public feed URL). Contract tests guard that path set and
its sensitive-field redaction; host RBAC and audit remain authoritative.

| Area | Routes |
|---|---|
| Contract | `GET /openapi.app.json` |
| System | `GET /api/health`, `/api/health/ready`, `/api/health/ready/summary`, `/api/info`; `X-Request-Id` on every response; `Idempotency-Key` on a run start and project creation, kept 24 hours |
| Auth | `POST /api/auth/setup`; `POST /api/auth/login`, `/logout`, `/password`; `GET /api/auth/me` (with identity, permissions and visible organizations); `GET` and `PATCH /api/user/preferences`; device list and revoke; API token list, create and revoke; pairing-code create; `GET` and `POST /pair` |
| Workflows | `GET /api/workflows`, `/api/workflows/{id}/{version}`; `POST /api/workflows/validate`; `GET /api/workflow-contracts` |
| Workflow builder | `GET /api/workflow-builder/templates`; drafts (`GET`, `POST`, `GET`, `PUT`, `DELETE`); `POST .../validate`, `.../test`, `.../publish`; draft export; import; published versions; workflow version export |
| Organizations | `GET` and `POST /api/organizations`; `GET` and `PATCH /api/organizations/{organizationId}`; `GET` and `PUT /api/organizations/active`; disable, enable and remove; leave; members and roles; invitations and accept/reject; ownership transfer; local users; service identities; project membership and transfer |
| Projects | `GET` and `POST /api/projects`; `GET` and `PATCH /api/projects/{projectId}` with `ETag` and `If-Match`; archive and restore; `GET /api/projects/{projectId}/approvals`; `POST /api/projects/{projectId}/uploads` and `GET /api/projects/{projectId}/uploads/{artifactId}`; `POST /api/projects/{projectId}/exports`; `GET /api/exports/{exportId}` |
| Runs | `GET` and `POST /api/runs`; `GET /api/projects/{projectId}/runs`; `GET /api/runs/{runId}`; `GET /api/runs/{runId}/artifacts`; step attempts; step and run retry; `POST /api/runs/{runId}/cancel`; `POST /api/runs/{runId}/resume`; decision on one waiting step; `GET /api/runs/{runId}/events` (SSE) |
| Batches | `GET` and `POST /api/batches`; `GET /api/batches/{batchId}`; `POST /api/batches/{batchId}/cancel` |
| Business operations | `/api/operations` routes for operation and record types, definition samples, operations, records, work items, queues, decisions, commitments, calendars, resources, reservations, rules, triggers, failures, automation identity, rule runs, business events and SSE stream, integrations connections/endpoints/actions, saved views, reports, exports and organization time zone |
| Reporting | `/api/organizations/{organizationId}/reporting` and `/api/projects/{projectId}/reporting` routes for preview, catalog, definitions, templates, branding and generation requests (list, download, refresh, regenerate, cancel); `/api/organizations/{organizationId}/documents` routes for organization document version/content access |
| Calendar | `/api/calendar` routes for native calendars, events, occurrence exceptions, unified entries and `.ics` export; `/api/calendar/feeds` routes for feed preview, create, update, rotate and revoke plus the public `/calendar/feeds/{token}.ics` feed URL; `/api/calendar/connections` routes for Google OAuth, bindings, manual sync and disconnect; `/api/calendar/sync` routes for status, binding controls and conflict resolution |
| Agents | `GET /api/agents/me`; organization agent create, update, roles, disable/enable, rotate, revoke and revision lookup under `/api/organizations/{organizationId}/agents` |
| Artifacts and review | `GET /api/projects/{projectId}/artifacts`; `GET /api/artifacts/{artifactId}/versions/{version}`; `/content` with byte ranges; `/diff`; `/decision`; `/ratings`; `/revisions`; `GET /api/projects/{projectId}/revisions`; `POST /api/revisions/{revisionId}/accept`, `/reject` and `/rollback` |
| QA | `GET /api/projects/{projectId}/qa` and `/qa/status`; `POST /api/projects/{projectId}/qa/reports`, `/qa/judgments`, `/qa/gate`, `/qa/calibration` and `/qa/reviews` |
| Settings | `GET` and `PATCH /api/settings`; provider list, verify and change; models and model load and unload; `GET /api/settings/tls`, `/tls/ca`; `POST /api/settings/tls/generate` and `/tls/import`; backup list and create; diagnostics create and download |
| Connections | `GET` and `POST /api/connections`; `PATCH` and `DELETE /api/connections/{connectionId}`; `PUT /api/connections/{connectionId}/credential`; `POST /api/connections/{connectionId}/verify`; `GET /api/projects/{projectId}/connections`; `PUT` and `DELETE /api/projects/{projectId}/connections/{connectionId}` |

The target routes still missing are the project hierarchy, context, story bible,
characters and canon routes, `GET /api/projects/{projectId}/reviews` and
`POST /api/projects/{projectId}/qa/continuity`.

There is no hard-delete route. That is the archive-only policy, not a gap.

`Idempotency-Key` applies only to `POST /api/runs` and `POST /api/projects`,
with a 24-hour result store, request-fingerprint conflict checks and replay of
the first result. `POST /api/runs/{runId}/cancel` is not in the key store: a
repeat has no duplicate side effect and reports the run as not found or
finished. These are the MCP gateway's writes; project creation and run start
send a key, and cancel does not need one.

## 3. Target shape

```text
┌──────────────────────────────────────────────────────────────────────┐
│ Clients                                                              │
│                                                                      │
│  Desktop browser ── same origin ──┐                                  │
│  Capacitor mobile app ── HTTPS ───┤                                  │
│  CLI / automation ── Bearer ──────┤                                  │
└───────────────────────────────────┼──────────────────────────────────┘
                                    ▼
┌──────────────────────────────────────────────────────────────────────┐
│ StoryForge Host (.NET 8, ASP.NET Core Kestrel)                       │
│                                                                      │
│  Presentation                                                        │
│    ├── Static UI (ui/dist)                                           │
│    ├── /api/* JSON + SSE                                             │
│    ├── Auth, session, CSRF, host/origin, TLS, rate limit             │
│    └── OpenAPI document                                              │
│                                                                      │
│  Application services                                                │
│    ├── ProjectService      hierarchy, story bible, canon             │
│    ├── WorkflowCatalog     discovery, detail, contracts              │
│    ├── RunService          start, status, cancel, resume             │
│    ├── ReviewService       decisions, diffs, QA evidence             │
│    ├── ArtifactService     content, versions, lineage, exports       │
│    └── SettingsService     host settings, provider proxy             │
│                                                                      │
│  Conductor                                                           │
│    ├── PackageLoader / Validator                                     │
│    ├── RunStarter          hosted: snapshot, preflight, plan         │
│    ├── RunPlanner          dependencies, input resolution            │
│    └── StepScheduler       order, concurrency, retry, cancel         │
│                                                                      │
│  Storage                                                             │
│    ├── RunStore            sole writer: runs, steps, events, approvals│
│    ├── data/app.db         owner, sessions, tokens, connections     │
│    ├── data/audit.db       isolated hash-chained audit trail        │
│    ├── projects/<projectId>/project.db   graph, runs, steps, approvals│
│    ├── projects/<projectId>/artifacts/   append-only files and manifests│
│    └── projects/<projectId>/runs/<run>/  temporary step workspaces  │
└───────────────────────────────────┬──────────────────────────────────┘
                                    │ loopback HTTP + Bearer
                                    ▼
┌──────────────────────────────────────────────────────────────────────┐
│ Python runtime (FastAPI)                                             │
│                                                                      │
│  ├── /v1/inference, /v1/inference/stream                             │
│  ├── /v1/media/generate                                              │
│  ├── /v1/workflow/steps/execute     (new)                            │
│  ├── /v1/providers, /v1/models, /v1/admin/*                          │
│  ├── provider adapters and local engines                             │
│  └── data/inference.db              provider config; secrets in vault│
└───────────────────────────────────┬──────────────────────────────────┘
                                    │ HTTPS
                                    ▼
                         Model and media providers
```

### Component responsibilities

| Component | Owns | Must not own |
|---|---|---|
| Host | Project state, API, auth, UI, files, run records through `RunStore`, orchestration. | Provider keys, prompt execution, media encoding. |
| Conductor | Package validation, run plan, step order, retry policy. It does not write state. | HTTP, UI, provider choice, file layout, database writes. |
| Runtime | Step handlers, inference, media, provider routing, provider credentials. | Projects, artifacts, runs, package files. |
| UI | Presentation, local form state, review actions. | Orchestration, credentials, direct runtime calls. |
| CLI | Local commands and automation. | A second implementation of application rules. |

The dependency direction stays as it is today:

```text
StoryForge.App -> StoryForge.Conductor -> StoryForge.Core
StoryForge.App -> StoryForge.Core
StoryForge.App -> InferencePlatform.Client -> InferencePlatform.Contracts
```

The target adds one direction:

```text
StoryForge.Conductor -> IWorkflowStepRuntime (interface in Core)
StoryForge.Conductor -> IRunStore (interface in Core)
StoryForge.App       -> HttpWorkflowStepRuntime (client to Python)
StoryForge.App       -> RunStore (implements IRunStore)
```

The conductor does not reference the Python client or a database. The host
supplies the runtime implementation and the run store. Tests supply a fake
runtime and an in-memory store.

`IRunStore` is in `StoryForge.Core`. `RunStore` is in the host's Infrastructure
folder. It is the only implementation and the only writer of run state. The
conductor's scheduler calls `IRunStore`.

## 4. Deployment topologies

[`deployment-topologies.md`](deployment-topologies.md) has the full inventory of
current deployment assumptions and endpoints, the configuration rules for a
remote Python runtime, native client host selection, the threat model and risk
register, and the phased implementation plan. The summary below matches the
current code.

### 4.1 Desktop local (default)

```text
Desktop browser -> http://127.0.0.1:<port> -> Host
Host -> http://127.0.0.1:<python-port> -> Runtime
```

- The runtime is a separate process. The host does not start the main runtime;
  the installer or the operator starts it. The host runs its audit listener in
  process (loopback by default, plus an optional authenticated HTTPS listener
  for remote runtimes in Network mode) and starts one optional loopback MCP
  adapter bridge process in Network mode.
- The host and runtime bind loopback by default. The host default is
  `127.0.0.1:5180`; the runtime default is `127.0.0.1:8080`. A remote runtime
  uses HTTPS with scoped keys; the host can keep its audit API loopback-only or
  configure an authenticated TLS audit URL for the remote runtime.
- The host calls one configured runtime endpoint. Inference, media and workflow
  steps share that endpoint today. `StoryForge:Inference:BaseAddress` accepts a
  remote `https` address, and plaintext `http` only for a loopback host.
- Security mode is `LocalOwner`. No login. Host and Origin checks protect the
  browser boundary.
- One host per data directory. A lease on each run stops a second host from
  running the same run, and the resume sweep takes over after a crash.

This is the normal install. It needs no certificate and no account.

### 4.2 Remote Python services

```text
Host -> https://<runtime-host>:<port> -> Runtime
```

- The runtime runs on another machine. The host points to it with
  `StoryForge:Inference:BaseAddress` and `StoryForge:Inference:BearerToken`.
- The runtime needs authentication, TLS and its own keys, database, vault and
  artifact root. A non-loopback runtime bind is refused without auth and TLS.
- The host still runs its own API, state and UI. The shared step capability
  public key and the audit service restriction are described in
  [`deployment-topologies.md`](deployment-topologies.md).

### 4.3 Local host with remote clients

```text
Capacitor app or LAN browser -> https://<host>:<port> -> Host
Host -> loopback or HTTPS -> Runtime
```

- Security mode is `Network`.
- The host binds an explicit LAN or private-network address with TLS.
- The owner enables Network mode in the host settings. A device pairs with a QR
  code, the shell pins the host certificate and gets its own 30-day session.
- The tablet or phone runs only the client. The host stays on the user's
  machine. The .NET host does not run on Android or iOS. If the host is off, the
  client cannot run a workflow.
- Public internet exposure is out of scope. Use a private network or VPN and do
  not forward a router port.

### 4.4 Remote StoryForge host (headless or server)

```text
Browser / Capacitor / CLI -> HTTPS -> Host
Host -> loopback or HTTPS -> Runtime
```

- Same host and API. No desktop shell required.
- TLS terminates at the host. A reverse proxy must forward HTTPS to the host.
  The host does not accept `X-Forwarded-*` headers in v1.
- Network mode is mandatory.
- Backups, service supervision, firewall rules and certificate renewal are the
  operator's responsibility.

### 4.5 Distributed deployment

```text
Clients -> HTTPS -> Host -> HTTPS -> Runtime
```

- The host and runtime run on separate machines; clients connect only to the
  host.
- One runtime endpoint serves inference, media and workflow steps today. More
  than one runtime instance or separate role endpoints is follow-up work.

### 4.6 Development

```text
Vite dev server -> proxy /api -> Host -> loopback -> fake or real Runtime
```

- Vite runs on another port.
- The Vite proxy keeps every API call same-origin. The host sends no CORS headers.
- The fake runtime returns deterministic step outputs.
- No provider key is needed for the full run path.

### 4.7 Native client host selection

- The native shell stores one host origin and its confirmed leaf fingerprint
  under the legacy compatibility keys `storivara.host` and
  `storivara.hostFingerprint`. These key names are retained unchanged; they are
  not product branding. The canonical list is
  [legacy-brand-identifiers.json](legacy-brand-identifiers.json). A user enters a manual URL,
  a pairing link or a one-time code. No fixed or vendor-hosted endpoint is
  assumed.
- A failed resume clears the saved pairing and returns to the connect screen.
  Multiple saved hosts and switching are follow-up work.
- Native clients do not run or embed the host or the runtime.

## 5. Security model

### 5.1 Trust zones

| Zone | Trust | Boundary |
|---|---|---|
| Browser or Capacitor web view | Untrusted input. | Host and Origin checks, auth, CSRF, input validation. |
| Host API | Trusted application boundary. | Validates every request. |
| Python runtime | Trusted internal service. | Loopback, per-install token, request limits. |
| Providers | Untrusted network peers. | HTTPS, explicit endpoints, timeouts. |
| Local filesystem | Sensitive. | Owner-only permissions, generated paths, no path traversal. |
| Local processes | Outside the security boundary. | A local process can already read the data directory. |

The last row is important. `LocalOwner` mode does not try to defend against a
program that runs as the owner. It defends against a web page, a DNS rebinding
attempt and a network peer. `Network` mode adds authentication for network peers.

### 5.2 Two security modes

| Mode | Bind | Login | TLS | Use |
|---|---|---|---|---|
| `LocalOwner` | `127.0.0.1` or `::1` only. | No. | No. | Desktop default. |
| `Network` | Explicit address. | Yes. | Yes. | Tablet, phone, server. |

Rules:

- The host refuses to bind a non-loopback address in `LocalOwner` mode.
- The host refuses `Network` mode without a certificate and an owner account.
- The host does not fall back from `Network` to `LocalOwner` on a TLS failure.
- A mode change needs a host restart.
- The startup log names the mode and the bind address once.

### 5.3 LocalOwner checks

- `Host` must name the loopback address and the port that accepted the request.
- A state-changing request with an `Origin` must match the host origin.
- A request with no `Origin` is allowed. Non-browser clients send no Origin.
- `SameSite=Strict` cookies are not used in this mode. There is no session.
- No CORS headers are sent. A browser page from another origin cannot read a
  response.
- The UI is served from the same origin as the API.

These checks already exist in `WebRequestGuard`. Keep them.

### 5.4 Network mode authentication

Network mode needs an owner and TLS. The owner is created in `LocalOwner`
before the switch. The host has the setup, login, session and pairing routes
today. It serves safe values on `GET /api/settings` and accepts a change on
`PATCH /api/settings`. A saved bind, port, security mode or limit applies on the
next start. The Settings page shows certificate status and fingerprint, generates
a certificate, downloads the local CA, and imports a certificate and private
key in PEM form. A certificate change needs a host restart. `web --create-cert`
also exists. The remaining settings steps below are the target.

1. On every start while no owner exists, the host prints a new one-time setup
   token and invalidates the previous token. When its output is redirected to a
   log, it writes the token to `data/setup-token` with owner-only permissions
   instead, and removes the file after setup. The token expires after 15 minutes;
   a restart prints a new one.
2. The owner opens the setup page or runs `storyforge host setup` and sends the
   token, name and password to `POST /api/auth/setup`. This is loopback only.
   Owner setup is optional for `LocalOwner`, but Network mode needs it.
3. The owner generates or imports a TLS certificate in Settings, or runs
   `storyforge host tls create` (target).
4. The owner sets `security.mode=network`. The host accepts this only when the
   owner and certificate exist, then asks for a restart.
5. On restart, the host binds the configured LAN address with TLS.

The target `PATCH /api/settings` rejects Network mode when the owner or
certificate is missing. The setup token is accepted only from a loopback client.

- Password hash: PBKDF2-HMAC-SHA256 with a per-user salt, 600,000 iterations
  and a 256-bit result. This uses the .NET base library and adds no dependency.
- Session: random 256-bit id, stored as a hash in `app.db`, `HttpOnly`,
  `Secure`, `SameSite=Strict`. Owner and additional local user sessions have a
  12-hour idle timeout. A paired device session lasts 30 days and is listed in
  Devices.
- CSRF: a per-session token in a non-HttpOnly cookie and an `X-CSRF-Token`
  header on every unsafe request.
- Bearer tokens: named API tokens for the CLI and automation, with ordinary
  scopes `read`, `run`, `approve`, `admin` and separate audit scopes
  `audit-read`, `audit-export` and `audit-admin`. Store only a SHA-256 hash and
  a prefix for display. A token expires after 90 days by default, and its last
  use is recorded. Older rows without an expiry do not expire.
- Login limits: five failures per minute per normalized account-and-address bucket, then a short lockout. A separate address-wide throttle is not cleared by a successful login for one account.
- Logout revokes the session. Revoking an API token stops its next request.
- Authentication events go to `data/auth.log` as JSON lines with a time, event,
  actor or device, remote address and result. The file survives a restart. The
  login and pairing limiter counters are stored as hashed keys in
  `data/rate-limits.db`, survive a restart and are cleared by
  `web --reset-owner`.

The API accepts either a session cookie or a Bearer token. A Bearer request does
not need a CSRF token.

Scope rules:

| Scope | Allows |
|---|---|
| `read` | Read routes allowed by the principal's role permissions. |
| `run` | Start, cancel, retry or resume runs; create or update projects; export projects; write artifacts; execute workflows. Does not imply `read`. |
| `approve` | Approve, reject or request changes at a run approval gate, and decide artifact versions. Does not imply `read`. |
| `admin` | All ordinary non-audit permissions allowed by the principal's roles, and satisfies narrower ordinary scopes. Does not grant audit scopes; installation authority still needs the installation owner. |
| `audit-read` | Read and verify the audit trail. |
| `audit-export` | Export audit events; includes `audit-read`. |
| `audit-admin` | Change audit retention and use every audit operation; includes `audit-export` and `audit-read`. |

Issue #783 adds organizations, built-in organization and project roles,
additional local user sign-in and service identities; issue #797 adds
organization lifecycle, invitations, active organization context and credential
binding; see [organization-rbac.md](organization-rbac.md). Credential scopes
narrow role permissions; they never grant a permission that the role lacks. The
installation owner (`user_local_owner`) is the only principal with installation
permissions (`installation.read`, `installation.manage`, `auth.manage`,
`audit.read`, `audit.export`, `audit.manage`). Any active human user can create
an organization and becomes its Owner. Additional local users and service
identities use organization and project roles. Service tokens carry only `read`,
`run` or `approve` scopes and cannot use human-only routes.

A paired device gets `read` and `run` by default, so it can start and cancel a
run but cannot approve one. Granting `approve` or `admin` to a device needs the
owner to create the pairing code with those scopes; the holder of the one-time
code then confirms the device. Pairing is public, rate-limited and needs a valid
one-time code. Login, setup, `/pair`, `/openapi.app.json`, `/api/health`,
`/api/health/ready/summary` and `/api/info` are public today. The summary returns
only the readiness status, no check details. `/api/health/ready` needs `read` and
`installation.read` in Network mode, so only the installation owner can call it.
Every other API route needs a valid session or token in Network mode. Setup is
loopback-only and needs its one-time token.

### 5.5 Pairing a mobile device

1. The owner opens **Settings > Devices > Pair**.
2. The settings page calls `POST /api/auth/pairing-codes` with
   `{ "scopes": ["read", "run"] }`. The host returns the HTTPS URL, the leaf
   SHA-256 fingerprint, a one-time code and its expiry, and shows it as a QR
   code. `admin` is allowed only when the owner selects it.
3. The native device scans the code with the camera or accepts the pasted link
   or a one-time code. The connect screen probes the host with the native TLS
   pin plugin, verifies the leaf fingerprint from the link, stores the host URL
   and confirmed fingerprint, and opens
   `GET https://<host>/pair?code=<code>&fingerprint=<fingerprint>`. For a manual
   HTTPS host URL, the probe returns the observed leaf fingerprint and the user
   confirms it before the app pins it. The code row records the scopes;
   `POST /pair` uses them.
4. The host shows a confirm page and does not set a session yet. The page shows
   the scopes from the code and the host certificate fingerprint. A supplied
   fingerprint that does not match the host certificate is refused. This is a
   top-level navigation, not a cross-origin API call.
5. The holder of the code confirms the device. The form posts `code`,
   `deviceName` and the fingerprint to `POST /pair`. The host checks the code and
   fingerprint, creates a 30-day device session, sets the session cookie and
   redirects to `/`. There is no separate host-side confirmation step: the
   admin-authenticated owner authorized the scopes when creating the code, and
   the code is shown only on the host. Both `/pair` routes are rate-limited per
   address. The host serves the UI and the API on one origin.
6. The code expires after two minutes and works once.

The native plugin pins the confirmed leaf SHA-256 fingerprint. A leaf
certificate that does not match the pin stops the connect probe, WebView
navigation and native `CapacitorHttp` requests. A failed probe or WebView
navigation returns the shell to the connect screen with certificate recovery
guidance. A mismatch on an API request from the loaded host UI shows certificate
recovery guidance in the app; reopen the app to return to the connect screen.
The pairing page also refuses a mismatched fingerprint. A certificate rotation
needs a new pairing. The QR code never contains a provider key.

### 5.6 TLS

`web --create-cert` creates the local CA and leaf certificate. The
`/api/settings/tls/*` routes report the stored certificate and can create or
import one; in Network mode a change needs a host restart.

- `Network` mode uses a certificate from a file or the OS certificate store.
- The host can create a local certificate authority and a leaf certificate for
  the LAN address. The key and certificate files live under `data/certs` with
  owner-only permissions.
- A desktop browser trusts the local CA from `GET /api/settings/tls/ca` while
  in `LocalOwner`, by copying `data/certs/ca.crt`, or from the
  `storyforge host tls create` (target) instructions.
- The Capacitor app pins the confirmed leaf SHA-256 fingerprint with a native
  TLS helper on Android and iOS, so the paired device does not need to install
  the local CA. The native connect probe, Android WebView request checks and SSL
  error handling, iOS WebView server-trust handling, and `CapacitorHttp`
  requests enforce the pin. A certificate mismatch stops the request and shows
  recovery guidance; a failed connect or WebView navigation returns to the
  connect screen, and the app must be reopened after an in-session API mismatch.
  Certificate rotation needs a new pairing. Desktop browsers still trust the
  host through the OS or the copied local CA.
- The host API imports a certificate and key through
  `POST /api/settings/tls/import`. The Settings page shows certificate status
  and fingerprint, generates a certificate, downloads the local CA, and imports
  a certificate and private key in PEM form. A certificate change needs a host
  restart to take effect.
- HSTS is on in `Network` mode. It is off in `LocalOwner` mode.
- HTML responses also send `X-Content-Type-Options: nosniff`,
  `X-Frame-Options: DENY` and a CSP with `frame-ancestors 'none'` and
  `script-src 'self'`. JSON responses carry HSTS only.
- TLS 1.2 is the minimum. TLS 1.3 is preferred.
- The host does not accept `X-Forwarded-*` headers in v1. A reverse proxy must
  forward HTTPS to the host.
- The main listener is HTTPS only. It does not open a plain HTTP port.

### 5.7 CORS

- The host sends no CORS headers in any mode.
- The browser and the Capacitor WebView load the UI from the host, so every API
  call is same-origin.
- Development uses the Vite proxy for `/api`; there is no cross-origin request.
- A browser page from another origin cannot read a response.

### 5.8 Python runtime security

- Bind `127.0.0.1` with a free port chosen by the host.
- Start with `INFERENCE_AUTH_ENABLED=true`.
- Generate a 256-bit token for each host install. Store the raw token in
  `app.db` with owner-only permissions. Store only its hash in the runtime
  database.
- The host sends the token on every runtime request.
- The runtime refuses a non-loopback client when authentication is off. The host
  never disables authentication.
- Target: on first start, the host uses the runtime bootstrap token to create
  one `admin` key and one `inference` key. It stores their raw values in
  `app.db` with owner-only permissions, then discards the bootstrap value. The
  host today sends one configured bearer token (`StoryForge:Inference:BearerToken`)
  on every runtime call, so a current deployment needs an `admin` runtime key;
  see [deployment-topologies.md](deployment-topologies.md) §3.4.
- The runtime owns provider and media credentials in a managed encrypted vault;
  they are never stored in SQLite or returned by a read route. The host and UI
  may forward a write-only credential update in memory through the runtime admin
  API, but never persist, log or echo the value. See
  [provider-credentials.md](provider-credentials.md).
- User connection secrets use the same vault, vault only, under
  `connection-<connectionId>` secret references; they have no environment
  fallback. Operations integration connection secrets are vault only under the
  canonical reference `vault://integrations/{organizationId}/{connectionId}`;
  the runtime stores the value under a fixed-length digest entry and the host
  resolves it through admin-only runtime routes only at inbound verification or
  action dispatch. The retired `STORYFORGE_INTEGRATION_SECRET_*` environment
  variables are not read. Installation defaults map additively to existing
  provider vault entries and keep the deprecated provider environment fallback
  until migrated.
- Provider credentials resolve from the managed vault first, then from the
  process environment. The environment fallback is deprecated after managed
  migration: an operator re-enters each key in the vault, verifies it, then
  unsets the old variable. Startup never copies environment keys into the vault,
  and an unreadable vault fails closed. Operations integration and calendar
  connection secrets have no environment fallback.
- The host holds one `admin` runtime token for the provider settings proxy and
  one `inference` token for step execution. Both are per install.
- The runtime has no route that lists secrets or returns a provider or user
  connection secret. Secret-valued responses exist only on admin-only resolve
  routes for the trusted host: calendar and Operations integration connections.

### 5.9 Secrets and files

- Runtime settings stay in `data/inference.db`. Provider keys never do. Managed
  provider keys live in the encrypted vault under `data/secrets/` anchored to
  `data/inference.db`; environment fallback is deprecated after migration. Vault
  files and key material are excluded from partial host and project backups,
  exports and diagnostics; they are included inside passphrase-encrypted
  full-instance backups. The runtime vault CLI supports passphrase-protected
export/import and master-key rotation with owner-only previous-key recovery
  (see [provider-credentials.md](provider-credentials.md) and
  [install-and-upgrade.md](../install-and-upgrade.md#full-instance-backup-and-restore)).
- The host session key, API token hashes, owner hash, connection metadata and
  project connection grants stay in `data/app.db`; connection and grant rows
  carry only opaque references and no secret value. A host backup removes
  connection and grant rows from its `app.db` copy and vacuums it before
  archiving.
- Raw API tokens are shown once and never stored in clear text. Create the
  first CLI token in `LocalOwner`, or with an existing admin token.
- Data directories and files are owner-only where the OS supports it.
- Artifact paths are generated from ids. A user-supplied name never becomes a
  path.
- JSON request bodies are limited to 1 MiB. Uploads are limited to 25 MiB and
  have an extension allowlist and a content check. Larger media goes through a
  runtime workspace, not a JSON body.
- The host writes one JSON line per entry to `data/logs/host-<date>.jsonl`, so
  a diagnostics bundle carries logs however the host was started. It keeps
  today and the 13 days before, and deletes a file once it is 14 days old.
- Logs redact `Authorization`, cookies, provider keys, setup tokens and pairing
  codes.
- A diagnostics bundle removes secrets and absolute home paths.

## 6. Application API

### 6.1 Principles

- The API is the only boundary for the UI.
- Endpoints are thin. They call application services.
- JSON only. Request and response fields use `camelCase`.
- Times are UTC ISO 8601 strings.
- Ids are opaque strings. A client does not parse them.
- The target lists use cursor pagination. The default page is 50, the maximum
  is 100. Current routes use `limit` and `offset`.
- A state-changing request may carry `Idempotency-Key`. The host keeps the
  result for 24 hours for run start and project creation; cancel is not covered.
- Mutable resources use `ETag` and `If-Match` for lost-update protection.
- Every response has `X-Request-Id`. The host accepts a valid incoming value or
  creates one.
- No response contains an absolute package path, a home path, a secret or a
  provider key.
- The current `/api` paths are API v1. A breaking change adds `/api/v2`. The
  OpenAPI `info.version` names the same version.
- v1 is not frozen until the first external client. The host and the UI ship
  together. Phase 1 may replace the current project-scoped artifact paths with
  the canonical paths below. After the v1 freeze, a breaking change adds
  `/api/v2`.
- The [compatibility policy](../compatibility.md) defines the current contract
  versions, the v1 freeze decision point, deprecation and support windows, the
  changelog process and the compatibility tests. This section keeps the API
  shape rules; the policy is the release and integration contract.

### 6.2 Errors

Use RFC 9457 Problem Details with a stable `code`:

```json
{
  "type": "https://storyforge.local/problems/run-input-invalid",
  "title": "Run input is invalid",
  "status": 422,
  "code": "run.input-invalid",
  "detail": "The brief has no title.",
  "traceId": "01J...",
  "errors": {
    "inputs.brief.title": ["A title is required."]
  },
  "diagnostics": [
    {
      "code": "model.field-required",
      "message": "Field 'title' is required.",
      "file": "models/brief.yaml",
      "package": "short-drama-episode"
    }
  ]
}
```

Rules:

- `400` for a malformed request or an invalid path.
- `401` for a missing or invalid credential.
- `403` for a valid credential without the needed scope.
- `404` for an unknown resource.
- `409` for a state conflict, such as a decision on a closed review.
- `412` for an `If-Match` mismatch.
- `422` for a valid body that fails domain validation.
- `429` for a rate limit. Include `Retry-After`.
- `500` for an unexpected host fault.
- `502` or `503` for a runtime or provider failure.
- `504` when the runtime does not answer before the step timeout. The request
  is abandoned and no partial result is written.
- A failed run is a successful API response. Return the run with `status:
  "failed"` and its error. Do not turn a run failure into an HTTP error after
  the run has started.

### 6.3 Endpoint inventory

The tables below are the target. They are not a list of routes that exist today.
Section 2.1 lists the current host API and the gaps.

#### System

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/health` | Host liveness and version. Public. |
| `GET` | `/api/health/ready` | Component checks. Needs `read` scope and `installation.read` permission (installation owner) in Network mode; returns no secrets. |
| `GET` | `/api/health/ready/summary` | Readiness status only. Public; cached for five seconds. No checks, secrets or paths. |
| `GET` | `/api/info` | Product name, versions, security mode and capabilities. Public. |
| `GET` | `/openapi.app.json` | Application OpenAPI document. |

#### Setup page (LocalOwner)

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/setup` | First-run owner setup page. Loopback only; needs the setup token. |
| `POST` | `/api/auth/setup` | Create the owner once. Loopback only; needs the setup token. |

#### Auth (Network mode)

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/auth/login` | Owner or additional local user login. Sets a session cookie. |
| `POST` | `/api/auth/logout` | Revoke the session. |
| `POST` | `/api/auth/password` | Change the current user's password. Owner change revokes all other sessions. |
| `GET` | `/api/auth/me` | Current user, device or service identity, with `userId`, `displayName`, `principalType`, `permissions`, `activeOrganizationId` and visible `organizations`. |
| `GET` | `/api/user/preferences` | Current human user's safe preferences. Read scope; human only. |
| `PATCH` | `/api/user/preferences` | Merge safe preferences; refuse unknown, host-setting or secret-like keys and values. Admin scope; human only. |
| `POST` | `/api/auth/pairing-codes` | Create a one-time pairing code with allowed scopes and a QR payload. Installation owner; admin scope; human only. |
| `GET` | `/api/auth/tokens` | List API tokens for the CLI and automation. Installation owner; admin scope; human only. |
| `POST` | `/api/auth/tokens` | Create an API token and return it once. Installation owner; admin scope; human only. Audit scopes need `audit-admin`. |
| `DELETE` | `/api/auth/tokens/{tokenId}` | Revoke an API token. Installation owner; admin scope; human only. |
| `GET` | `/api/auth/devices` | List paired device sessions. Installation owner; admin scope; human only. |
| `DELETE` | `/api/auth/devices/{deviceId}` | Revoke a device. Installation owner; admin scope; human only. |

Organization lifecycle, invitation, member, role, service-identity and
project-member routes are listed in [organization-rbac.md](organization-rbac.md).

#### Pairing page

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/pair` | Pairing confirmation page for a one-time code. Public, rate-limited. |
| `POST` | `/pair` | Confirm a code and device name; sets a 30-day session. Public, rate-limited. |

#### Projects

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/projects` | List projects, most recent first. Excludes archived by default; `includeArchived=true` includes them. `limit` and `offset` page the list. |
| `POST` | `/api/projects` | Create a project. |
| `GET` | `/api/projects/{projectId}` | Project summary and counts. |
| `POST` | `/api/projects/{projectId}/uploads` | Store a brief or cover file; returns an artifact id. The file joins the artifact list as a family of type `upload` and appears in the project export. An active project upload can be used as a run input by sending `{"uploadArtifactId":"<id>"}`; the host checks the upload and its content hash in the run's active project, stages binary input bytes in the runtime artifact store and replaces the value with the runtime artifact reference before the run is queued, and gives text inputs the UTF-8 text and object inputs the parsed JSON object. Changed upload content or archived projects return `409`, missing uploads `404`, and runtime staging failures `413`/`502`/`503`. |
| `PATCH` | `/api/projects/{projectId}` | Rename or change project settings. |
| `POST` | `/api/projects/{projectId}/archive` | Archive a project. |
| `POST` | `/api/projects/{projectId}/restore` | Restore an archived project. |
| `GET` | `/api/projects/{projectId}/approvals` | Pending approvals across the project's runs, oldest first. |
| `GET` | `/api/projects/{projectId}/hierarchy` | Series, season and episode tree. |
| `GET` | `/api/projects/{projectId}/context` | Story context for a brief. |
| `GET` | `/api/projects/{projectId}/story-bible` | Characters, locations and canon in one view. |
| `GET` | `/api/projects/{projectId}/characters` | List characters. |
| `POST` | `/api/projects/{projectId}/characters` | Add a character. |
| `PATCH` | `/api/projects/{projectId}/characters/{characterId}` | Change a character. |
| `DELETE` | `/api/projects/{projectId}/characters/{characterId}` | Remove a character. |
| `GET` | `/api/projects/{projectId}/canon` | List canon facts. |
| `POST` | `/api/projects/{projectId}/canon` | Add a canon fact. |
| `PATCH` | `/api/projects/{projectId}/canon/{factId}` | Change a canon fact. |
| `DELETE` | `/api/projects/{projectId}/canon/{factId}` | Remove a canon fact. |

Archive and restore are reversible. The host refuses to archive a project while
it has a queued, running or waiting run.

#### Workflows

The routes below exist today. Keep their shapes and add the run routes.

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/workflows` | List valid packages and diagnostics. |
| `GET` | `/api/workflows/{id}/{version}` | Inspect models, steps, inputs and outputs. |
| `POST` | `/api/workflows/validate` | Validate a package directory. |
| `GET` | `/api/workflow-contracts` | Step types and capabilities. |

#### Runs

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/runs` | Start a run. Returns `202`. |
| `GET` | `/api/runs` | List runs. Filter by project, workflow and status. |
| `GET` | `/api/runs/{runId}` | Run status and summary. |
| `GET` | `/api/projects/{projectId}/runs` | List the runs of one project. |
| `GET` | `/api/runs/{runId}/artifacts` | Step-result artifacts of one run. |
| `GET` | `/api/runs/{runId}/steps` | Step attempts and diagnostics. |
| `GET` | `/api/runs/{runId}/events` | SSE event stream. Supports `Last-Event-ID`. |
| `POST` | `/api/runs/{runId}/cancel` | Request cancellation. |
| `POST` | `/api/runs/{runId}/resume` | Resume an interrupted run. |
| `POST` | `/api/runs/{runId}/steps/{stepId}/retry` | Start a new attempt for a failed step. |
| `POST` | `/api/runs/{runId}/retry` | Retry a failed run that stopped before its first step. |
| `POST` | `/api/runs/{runId}/steps/{stepId}/decision` | Approve or reject a waiting step. |

#### Batches

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/batches` | Start a batch of runs from a manifest. |
| `GET` | `/api/batches` | List batches. Filter by project and status. |
| `GET` | `/api/batches/{batchId}` | Batch status and child runs. |
| `POST` | `/api/batches/{batchId}/cancel` | Cancel waiting child runs. |

#### Artifacts and review

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/projects/{projectId}/artifacts` | List artifact families and versions. `limit`/`offset` page version rows, so a family can continue on the next page. |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}` | Metadata and lineage. |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}/content` | Content. Supports ranges for media. |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}/diff` | Deterministic diff. |
| `GET` | `/api/projects/{projectId}/reviews` | Pending review items. |
| `POST` | `/api/artifacts/{artifactId}/versions/{version}/decision` | Approve or reject. |
| `GET` | `/api/projects/{projectId}/qa` | QA reports. |
| `GET` | `/api/projects/{projectId}/qa/status` | QA summary and gate state. |
| `POST` | `/api/projects/{projectId}/qa/reports` | Run deterministic QA. |
| `POST` | `/api/projects/{projectId}/qa/judgments` | Run a model judgment. Synchronous; the judgment deadline is 250 ms inside the runtime timeout (half of it at or below 500 ms), so a slow runtime answers 504. |
| `POST` | `/api/projects/{projectId}/qa/gate` | Evaluate the QA gate. |
| `POST` | `/api/projects/{projectId}/qa/continuity` | Run a continuity check. |
| `POST` | `/api/projects/{projectId}/qa/calibration` | Record a calibration. |
| `POST` | `/api/projects/{projectId}/qa/reviews` | Record a QA review. |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}/ratings` | Read human ratings. |
| `POST` | `/api/artifacts/{artifactId}/versions/{version}/ratings` | Record a human rating. |
| `GET` | `/api/projects/{projectId}/revisions` | List revision requests. |
| `POST` | `/api/artifacts/{artifactId}/versions/{version}/revisions` | Request a revision. Synchronous, bounded by the runtime timeout. |
| `POST` | `/api/revisions/{revisionId}/accept` | Accept a revision. |
| `POST` | `/api/revisions/{revisionId}/reject` | Reject a revision. |
| `POST` | `/api/revisions/{revisionId}/rollback` | Roll back a revision. |

#### Settings and providers

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/settings` | Host settings, without secrets. |
| `PATCH` | `/api/settings` | Change host settings. |
| `GET` | `/api/settings/providers` | Proxy the runtime provider list. |
| `POST` | `/api/settings/providers/{providerId}/verify` | Verify a provider endpoint. |
| `PATCH` | `/api/settings/providers/{providerId}` | Enable or configure a provider. |
| `GET` | `/api/settings/providers/{providerId}/models` | Models from one provider. |
| `POST` | `/api/settings/providers/{providerId}/models/{modelId}/load` | Load a model. |
| `POST` | `/api/settings/providers/{providerId}/models/{modelId}/unload` | Unload a model. |
| `GET` | `/api/settings/models` | Models known to the runtime. |
| `GET` | `/api/settings/tls` | Certificate status, expiry and fingerprint. No key material. |
| `GET` | `/api/settings/tls/ca` | Download the local CA certificate. Admin. |
| `POST` | `/api/settings/tls/generate` | Create a local CA and leaf certificate for the host. Admin. |
| `POST` | `/api/settings/tls/import` | Import a certificate and key. Admin. |
| `GET` | `/api/settings/backups` | List backup files. |
| `POST` | `/api/settings/backups` | Create a backup. |
| `POST` | `/api/settings/diagnostics` | Create a diagnostics bundle and return a download link. |
| `GET` | `/api/settings/diagnostics/{bundleId}` | Download a diagnostics bundle. |

The provider routes call the runtime's admin API, so the host's runtime bearer
token (`StoryForge:Inference:BearerToken`) must carry the runtime's `admin`
scope. Without it every provider route answers `403`. A change sends the whole
map it touches, because the runtime replaces a free-form map whole and keeps a
map the request omits. The runtime's verification gate reads every enabled
provider in a submitted `providers` map, so an enable can be refused with `400`
when another stored enabled provider has no valid verification record; the
message names that provider. The runtime also refuses a map that names a
definition it no longer has, so a removed definition left in the stored maps
makes every change fail `400`.

The model routes read and change the runtime's model state. A disabled provider
answers `409`, an unknown provider or model answers `404`, and a load of a model
that is already loading or loaded answers `409`. A load or unload returns the
model's new state.

A partial host backup is one zip under `data/backups` with `runs.db`, `app.db`,
`operations.db`, the host settings, the project directories, organization
workflow packages and builder drafts (excluding builder `tmp`), plus a manifest;
it excludes `reporting.db`, `calendar.db`, `audit.db`, `inference.db`, the vault,
rate-limit counters, logs, diagnostics and certificates. The encrypted
full-instance backup covers all host, runtime, audit and vault stores, including
`reporting.db` and `calendar.db`, with optional schedule and retention. A
diagnostics bundle is one JSON file under `data/diagnostics` with versions,
mode, runtime health and the tail of each log; it removes secrets and absolute
home paths and expires after a day. The host writes its own log under
`data/logs`, so the bundle does not depend on a stdout redirect. TLS status
never carries key material. A generate or import writes `data/certs`; in
Network mode it needs a host restart, so the status reports `restartRequired`.

#### Exports

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/projects/{projectId}/exports` | Render an approved episode or season. Returns the file link. |
| `GET` | `/api/exports/{exportId}` | Download an export. |

Exports are synchronous in v1 because they render text. A future long export
becomes a run.

#### Canonical review routes

The host serves the canonical artifact detail, content, diff, decision, ratings
and revision routes. It does not serve the old project-scoped aliases. The
review inbox (`GET /api/projects/{projectId}/reviews`) and
`POST /api/projects/{projectId}/qa/continuity` are not built yet. No route
returns an absolute path.

### 6.4 Representative contracts

Start a run:

```json
{
  "projectId": "prj_01J...",
  "workflow": {
    "id": "short-drama-episode",
    "version": "2.0.0"
  },
  "inputs": {
    "brief": {
      "title": "The Last Signal",
      "premise": "A radio operator hears a voice from tomorrow.",
      "targetSeconds": 420
    }
  },
  "options": {
    "quality": "balanced",
    "maxCostUsd": 2.50
  },
  "idempotencyKey": "start-01J..."
}
```

Response `202 Accepted`:

```json
{
  "id": "run_01J...",
  "projectId": "prj_01J...",
  "workflow": {
    "id": "short-drama-episode",
    "version": "2.0.0",
    "packageHash": "sha256:..."
  },
  "status": "queued",
  "createdAt": "2026-12-12T14:00:00Z",
  "startedAt": null,
  "completedAt": null,
  "currentStep": null,
  "progress": {
    "completed": 0,
    "total": null
  },
  "links": {
    "self": "/api/runs/run_01J...",
    "events": "/api/runs/run_01J.../events"
  }
}
```

`progress.total` is null until `RunStarter` plans the run. After planning it is
the step count.

Step attempt:

```json
{
  "runId": "run_01J...",
  "stepId": "draft",
  "attempt": 1,
  "type": "text.generate",
  "typeVersion": "1.0.0",
  "status": "succeeded",
  "startedAt": "2026-12-12T14:00:02Z",
  "completedAt": "2026-12-12T14:00:41Z",
  "inputHash": "sha256:...",
  "outputs": {
    "text": "artifact:art_01J...@1"
  },
  "diagnostics": [],
  "usage": {
    "inputTokens": 1840,
    "outputTokens": 2210,
    "costUsd": 0.08
  }
}
```

Run event:

```json
{
  "seq": 42,
  "at": "2026-12-12T14:00:41Z",
  "type": "step.succeeded",
  "runId": "run_01J...",
  "stepId": "draft",
  "data": {
    "attempt": 1,
    "durationMs": 39000
  }
}
```

Approval request:

```json
{
  "decision": "approved",
  "note": "Pacing is good.",
  "expectedVersion": 3
}
```

### 6.5 Workflow inputs and outputs (schema v2)

A run needs named, validated inputs. V1 packages declare models only on steps.
The target adds workflow-level I/O.

```yaml
schema: storyforge.workflow/v2
id: short-drama-episode
version: 2.0.0
category: video
subcategory: short-drama
inputs:
  - name: brief
    model: models/episode-brief.yaml
    required: true
outputs:
  - name: draft
    model: models/episode-draft.yaml
    from: draft.text
steps:
  - id: draft
    uses: text.generate@1.0.0
    inputs:
      - name: request
        model: models/episode-brief.yaml
        from: inputs.brief
    outputs:
      - name: text
        model: models/episode-draft.yaml
```

Rules:

- `from: inputs.<name>` reads a run input.
- `from: <step>.<output>` reads an earlier step output, as today.
- The source must use the same model. A mismatch is
  `step.connection-model`.
- The target validates the run request against the input models before the
  queued run record is created. Today the queued run row exists first, and
  validation happens before the first step runs.
- The output model validates the final artifact.
- A run pins the package content hash. A later package edit does not change a
  run that already started. The hash is SHA-256 over the sorted list of
  package-relative file paths and their bytes.
- `from: inputs.<name>` does not need a `depends-on` entry. The value exists
  before the first step.
- V1 packages remain valid for listing and validation. They cannot start a run
  until they declare inputs.

This closes the "workflow-level run inputs and outputs" open decision.
Schema v2 is additive. V1 packages keep their current format and validation.
Conditional execution stays out of v1.

### 6.6 Workflow detail with inputs and outputs

`GET /api/workflows/{id}/{version}` adds two arrays to the package detail:

| Field | Type | Meaning |
|---|---|---|
| `inputs` | `WorkflowInputDto[]` | Named run inputs. Empty for a v1 package. |
| `outputs` | `WorkflowOutputDto[]` | Named final outputs. Empty for a v1 package. |

`WorkflowInputDto` has `name`, `model`, `required` and `description`.
`WorkflowOutputDto` has `name`, `model` and `from`.

```json
{
  "id": "short-drama-episode",
  "version": "2.0.0",
  "inputs": [
    {
      "name": "brief",
      "model": "models/episode-brief.yaml",
      "required": true,
      "description": "The episode request."
    }
  ],
  "outputs": [
    {
      "name": "draft",
      "model": "models/episode-draft.yaml",
      "from": "draft.text"
    }
  ]
}
```

All model paths are relative to the package root. The Start run screen uses the
input models to build and validate its form. A v1 package returns empty arrays
and cannot start a run.

Implemented: the package validator rejects an output that names a missing model,
a missing step output or a different model than the step output it reads, and
refuses outputs in a v1 package. A run artifact in
`GET /api/runs/{runId}/artifacts` carries `outputs`, the names of the declared
outputs whose source step produced it. The Start run screen lists the
declared outputs in a "Final outputs" section. The run screen shows step
attempts and output references with their declared output names.

## 7. Runs and the conductor

### 7.1 Run state machine

```text
queued
  ├──> running
  │      ├──> waiting_for_approval -> running
  │      ├──> waiting_for_approval -> cancelled
  │      ├──> succeeded
  │      ├──> failed
  │      └──> cancelled
  ├──> failed          (start failed)
  └──> cancelled

running -> interrupted   (host stopped)
interrupted -> running   (resume)
interrupted -> failed    (operator gives up)
failed -> running        (manual step retry)
failed -> queued         (run retry before a step)
```

Snapshot copy, runtime preflight and planning run after the queued row exists.
Any failure there moves the run from `queued` to `failed`, so run retry can use
`POST /api/runs/{runId}/retry`. `RunStore.ClaimNextStep` changes a queued run to
`running` when it claims its first step.

`RunStore` is the only writer of `runs`, `run_steps`, `run_events` and
`approvals`. `RunService` is the API facade. `StepScheduler` asks `RunStore`
for each transition. Every transition writes a `run_event` in the same
transaction as the run row.

### 7.2 Run start and conductor plan

1. The API validates the request against the input models.
2. `RunService` asks `RunStore` to create the queued run with its package hash
   and input hash, then enqueues the run id and returns `202`. The request scope
   ends here.
3. The host copies the package snapshot to
   `projects/<projectId>/packages/sha256/<hash>/`.
4. The host calls runtime preflight.
5. On success, the conductor loads the snapshot, builds the dependency graph
   from `depends-on` and `from` connections, rejects a missing dependency or a
   cycle, and orders ready steps topologically. Ties use package order.
6. The conductor resolves each input: a run input value, a model-validated
   literal, or an earlier step output. It checks the step type, version,
   configuration and capability set.
7. `RunPlanner` asks `RunStore` to create the step records. It does not create
   the run row and does not write state.
8. The scheduler starts ready steps.

`RunStarter` is a hosted singleton that owns steps 3 to 7 outside the request
scope. It creates one service scope per run and resolves the planner and loader
there. A failure in any of them moves the run from `queued` to `failed`. Run
retry sets `failed -> queued`, enqueues the run id and repeats steps 3 to 7. On
startup, `RunStarter` re-drives queued runs that have no complete plan; planning
is idempotent. The conductor does not read YAML for each step; it uses the
validated package snapshot.

### 7.3 Scheduling

- One scheduler loop per host. It calls `RunStore.ClaimNextStep`, so the store
  remains the only writer. The claim changes a queued run to `running` on its
  first step.
- A step is ready when every dependency succeeded.
- Concurrency is bounded per host and per run. Default: two steps per run, four
  steps per host. Change in settings.
- A step call has a timeout from the step type. Text defaults to 10 minutes.
  Media defaults to 30 minutes. A timeout is a failed attempt.
- Retry only transient failures: connection reset, `429`, `502`, `503`, `504`
  and a runtime timeout. Use three attempts with 2 s, 8 s and 30 s backoff plus
  jitter.
- Do not retry a validation error, a provider policy error, a content refusal or
  a cancelled step.
- A retry is a new attempt with a new idempotency key. It does not overwrite the
  old attempt. A retry clears the failed step output and the output of every
  later step. Those steps run again.
- Cancellation aborts the HTTP request to the runtime. The runtime must pass
  the cancellation to the provider call. The host waits 10 seconds, marks the
  step cancelled and discards any late result. If the runtime cannot stop in
  time, the host abandons the call. The run waits for running steps to stop.
- Approval steps pause the run. The scheduler does not count them against
  concurrency.

### 7.4 Persistence and restart

- Write the run and step row before the runtime call.
- Write the result, artifact links and the next event before scheduling the next
  step.
- On host start, the host checks each project scheduler lock. If the lock is
  free or stale, runs in `running` for that project become `interrupted`. If
  another host holds a live lock, the host leaves the project alone.
- The scheduler lock has a host instance id, a heartbeat and a 30-second expiry.
  A second host with a different data directory but the same projects root
  cannot schedule that project while the lock is live.
- Resume re-queues steps that did not complete. A step with an unknown outcome
  (the host stopped during the call) is marked `unknown` and needs a manual
  retry. Do not guess.
- Blobs are content-addressed, so repeated bytes reuse one blob. A repeated
  media call can still create a new artifact version with its own provenance.
- The run workspace under `projects/<projectId>/runs/` is disposable. A resume
  stages input artifacts again from the artifact store and the pinned package
  snapshot.

### 7.5 Batches

A batch is a parent run with child runs.

- `POST /api/batches` takes a manifest and a workflow.
- Each item becomes a child run with its own inputs.
- The parent has its own state and progress.
- Bounded concurrency applies across children.
- A failed child does not stop the batch by default. The manifest can set
  `stopOnError`.
- The existing `batch` CLI maps to this model after the run store lands.

### 7.6 Human approval

Approval is a step type, not a special run flag:

- `human.approval@1.0.0` has input `subject` plus optional `cover` and
  `readme` text inputs, configuration `prompt`, and output
  `decision`.
- When the step runs, the run enters `waiting_for_approval`.
- The UI lists it in the approval inbox at `/approvals` across active and
  archived projects, oldest first, and resolves the pending inputs from the
  run's project artifacts for review next to the decision controls.
- `POST /api/runs/{runId}/steps/{stepId}/decision` records the actor, decision,
  note and time, then releases the run.
- An approved decision releases the run to `running`.
- A rejected decision ends the run as `cancelled` with `approval.rejected`.
- Approval records never change. A correction is a new decision on a new run.

This keeps human review inside the workflow model and uses the existing review
UI.

## 8. Python workflow runtime contract

### 8.1 Endpoint

Add one internal endpoint to the Python OpenAPI:

```text
POST /v1/workflow/steps/execute
Authorization: Bearer <host inference token>
Content-Type: application/json
Idempotency-Key: <runId>:<stepId>:<attempt>
```

Request:

```json
{
  "requestId": "01J...",
  "runId": "run_01J...",
  "stepId": "draft",
  "type": "text.generate",
  "typeVersion": "1.0.0",
  "inputs": {
    "request": {
      "title": "The Last Signal",
      "premise": "A radio operator hears a voice from tomorrow."
    }
  },
  "files": [
    {
      "name": "reference",
      "path": "reference.png",
      "mediaType": "image/png",
      "sha256": "..."
    }
  ],
  "configuration": {
    "instruction": "Write one scene."
  },
  "capabilities": ["text-generation@1.0.0"],
  "workspace": {
    "inputDir": "C:\\...\\projects\\prj_01J...\\runs\\run_01J...\\steps\\draft\\1\\input",
    "outputDir": "C:\\...\\projects\\prj_01J...\\runs\\run_01J...\\steps\\draft\\1\\output"
  },
  "timeoutSeconds": 600
}
```

Response:

```json
{
  "requestId": "01J...",
  "status": "succeeded",
  "outputs": {
    "text": "The radio hissed..."
  },
  "artifacts": [
    {
      "name": "still",
      "path": "still.png",
      "mediaType": "image/png",
      "sha256": "..."
    }
  ],
  "diagnostics": [],
  "usage": {
    "inputTokens": 1840,
    "outputTokens": 2210,
    "costUsd": 0.08
  },
  "provenance": {
    "provider": "openai",
    "model": "gpt-4.1-mini"
  }
}
```

Rules:

- The host sends resolved values, not package paths.
- An input that names an artifact uses
  `{ "kind": "artifact", "artifactId": "...", "version": 1, "mediaType": "..." }`.
  The host stages it into `inputDir` and adds the matching `files` entry.
- The host stages each input artifact into `inputDir` and lists it in `files`.
  The runtime reads only files under `inputDir`. It never receives an artifact
  path outside that directory.
- Workspace paths are not package paths. API responses never show them.
- The runtime does not read `workflow.yaml` or model files.
- The runtime writes files only under `outputDir`. It returns relative paths.
- The host rejects an absolute path, `..`, a missing file, a type mismatch or a
  hash mismatch.
- The host imports accepted files into the artifact store and deletes the
  workspace after the run.
- Inline outputs are limited to 1 MiB. Larger values use an artifact descriptor.
- The runtime returns a stable error object on failure:
  `{ "code": "provider.unavailable", "message": "...", "retryable": true }`.
- The host maps `retryable` to its retry policy. The runtime does not retry a
  provider call by itself.
- The current step contract sends resolved values and artifact references, not
  host filesystem paths. A remote runtime uses the same HTTPS contract with
  scoped keys, TLS and capability verification; see
  [deployment topologies](deployment-topologies.md).
- Host cancellation aborts the HTTP request. The runtime must propagate
  cancellation to the provider call and must not commit outputs after the
  abort.
- The runtime does not persist run state. It may cache an idempotent result for
  ten minutes.
- The runtime rejects a step type or version it does not implement.
- The runtime never receives a provider key or an admin token from a step call.

### 8.2 Step handler registry

- Each handler has `type@version`, a request schema and a result schema.
- The registry is part of the Python code. It is not loaded from a package.
- `GET /v1/workflow/capabilities` lists implemented types and versions plus a
  registry hash.
- The host calls it at startup and compares it with
  `WorkflowStepTypeCatalog.Platform`.
- A type in the C# catalog without a Python handler is a configuration warning.
  A run that uses it fails before the first step with a clear diagnostic.
- A type in Python without a C# contract is not offered to packages.

### 8.3 Provider selection

- The package names a step type, not a provider or model.
- The host sends the capability list and an optional policy
  (`balanced`, `quality`, `cost`, `latency`) from run options.
- The runtime selects the provider and model. Its existing selection service
  owns quality floors, cost and availability.
- The step result records the provider and model in provenance for the artifact.
- A package cannot force a provider. An operator can set a project or host
  policy, but the package stays portable.

### 8.4 Version handshake

- Runtime contract: `storyforge.workflow-runtime/v1`.
- `GET /v1/health` must report the contract version and registry hash.
- The host refuses to start a run if the contract version is not compatible.
- The step type version must match exactly. V1 has no ranges.

## 9. Data and storage

### 9.1 Data layout

```text
data/
  host.json                 # running host URL and instance id
  app.db                    # owner, sessions, devices, settings, audit, runtime tokens
  inference.db              # runtime config, API key hashes
  logs/
    host-20261212.jsonl
  certs/
    ca.crt
    host.crt
    host.pfx
    host.pfx.password
  diagnostics/
    diag-<id>.json
  backups/
    backup-<id>.zip
  projects/
    <projectId>/
      project.db
      packages/
        sha256/<hash>/      # immutable package snapshot used by runs
      runs/
        run_01J.../         # temporary workspace; cleanup rules below
      artifacts/
        blobs/
          <sha256>          # one file per content hash
        <artifact-id>/
          <version>/
            manifest.json   # points at its blob
      drafts/
      exports/
```

- `app.db` is new. It holds no project content and no provider key.
- `project.db` stays per project. A project directory is portable, including
  its package snapshots and run workspaces.
- The directory key is the immutable project id. The slug is display only. A
  rename does not move the directory or break a snapshot path.
- `projects/<projectId>/runs` is temporary. Clean finished workspaces at
  startup. Keep a workspace with an unknown-outcome step for seven days so an
  operator can inspect it. A resume stages inputs again from the artifact
  store.
- Workflow packages are read-only inputs. At run start, the host copies the
  package into `projects/<projectId>/packages/sha256/<hash>/` with a temporary
  directory and a rename. A run record points to that snapshot. The host
  verifies the snapshot hash before a resume. Delete a snapshot only when no run
  references it.

### 9.2 Project database additions

| Table | Purpose |
|---|---|
| `runs` | One row per run. Pins package hash, input hash and status. |
| `run_steps` | One row per attempt. Type, status, input hash, outputs, diagnostics, usage. |
| `run_events` | Ordered event log for SSE and audit. |
| `approvals` | Immutable decisions for approval steps. |
| `scheduler_lock` | One row per project with the host instance id and heartbeat. |
| project row | Adds `archived_at` for archive and restore. |
Devices, sessions and the audit log live in `app.db`, because they span
projects. A project database holds only project content.

Keep the existing artifact graph tables. A run output links to an artifact
version through the same graph.

### 9.3 Artifact write protocol

1. Write bytes to a temporary file in `artifacts/blobs`.
2. Flush and fsync the file.
3. Compute the SHA-256 hash.
4. Rename the file to `blobs/<sha256>`. If the blob already exists, discard the
   temporary file and reuse it.
5. Write `manifest.json` under `<artifact-id>/<version>/` with the blob hash,
   size and media type. A new version may reference an existing blob.
6. Commit the database row and the graph edge.
7. On startup, reconcile a blob without a version, a version without a blob and
   a row without a manifest.

A failed write leaves the old version intact. A retry never overwrites a
committed version.

### 9.4 Migrations and backup

- Each database has a schema version and forward-only migrations.
- Back up before a migration. If the backup fails, do not migrate. The
  [compatibility policy](../compatibility.md#storage-migrations-and-rollback)
  records the rollback and backup rules for releases.
- The partial host backup route writes one zip with `app.db`, `runs.db`,
  `operations.db`, `host-settings.json` and the project directories. It excludes
  `reporting.db`, `calendar.db`, `audit.db`, `inference.db`, the vault and
  `data/certs`. The encrypted full-instance backup (`StoryForge.App backup`)
  includes the host, runtime, reporting, calendar, audit and vault data; the
  certificate key and runtime database need the same protection as the originals.
- A live backup uses SQLite's backup API or a WAL checkpoint, not a raw copy of
  an open database.
- Restore is a separate command. It refuses to run while a host is active.
- No automatic deletion of artifacts. A project can be archived and restored;
  artifact deletion is not in v1.
- `data/inference.db` holds runtime settings and API-key hashes, not provider
  keys. It is still a credential store: protect it and its backups. Managed
  provider keys live in `data/secrets/`, and environment fallback is deprecated
  after migration.

## 10. UI architecture

**Status:** target design. The current UI stack, routes and screens are
described in [`ui/README.md`](../../ui/README.md).

### 10.1 Stack

- React 19 and TypeScript.
- Vite for the build.
- TanStack Query for server state.
- React Router for routes.
- CSS modules and a small set of shared components. No large UI kit.
- Capacitor 9 for the Android and iOS shell (`@capacitor/*` 9.2 in
  `ui/package.json` today), with `@capacitor/barcode-scanner` for native QR
  scanning and the local `@storyforge/capacitor-native` plugin for dynamic leaf
  certificate pinning.
- Vitest for component tests. Playwright browser end-to-end tests live in
  `ui/e2e/`, run against a real loopback .NET host and deterministic mock
  runtime, and run in CI as the `Browser E2E` job. The `UI` job runs the
  generated-type drift check, Vitest and the build. See [`ui/README.md`](../../ui/README.md)
  and [`CONTRIBUTING.md`](../../CONTRIBUTING.md).

The UI is a static build. The host serves `ui/dist`. The Capacitor shell bundles
only a connect screen that scans or accepts a pairing link, probes the host with
native TLS pinning, stores the host URL and confirmed leaf fingerprint, and
navigates to the host URL. The host then serves the UI and the API on one
origin, and the native `CapacitorHttp` path enforces the pin. So the browser
and the mobile app follow the same rule (decision D13).

### 10.2 Screens

| Screen | Main API |
|---|---|
| First run / setup | `/setup` on loopback, then the owner account. |
| First run / connect | Host URL and confirmed leaf fingerprint stored on the device by the native shell, then the `/pair` page. The shell probes public host info with the pinned native client before navigation. |
| Library | `/api/projects` |
| Project | `/api/projects/{projectId}`, `/hierarchy` |
| Story bible | `/api/projects/{projectId}/story-bible`, characters, locations, canon |
| QA | `/api/projects/{projectId}/qa`, ratings and reports |
| Revisions | `/api/projects/{projectId}/revisions`, accept, reject and rollback |
| Workflow catalog | `/api/workflows`, `/api/workflow-contracts` |
| Start run | `/api/workflows/{id}/{version}`, `/api/runs` |
| Run console | `/api/runs/{id}`, `/events`, `/steps` |
| Batches | `/api/batches`, `/api/batches/{id}` |
| Review inbox | `/api/projects/{projectId}/reviews`, decisions |
| Artifact viewer | artifact metadata, content and diff |
| Providers and models | `/api/settings/providers`, `/models` |
| Devices and security | `/api/auth/devices`, `/api/settings` |
| Backups and diagnostics | `/api/settings/backups`, `/api/settings/diagnostics` |

### 10.3 Client rules

- The UI never calls the Python runtime.
- The UI never stores or sends a provider key. Provider keys are set only in
  the runtime environment.
- The UI uses generated types from `openapi.app.json`.
- A mutation sends an idempotency key when it starts work.
- A review decision sends `If-Match` with the version it saw.
- A run screen uses SSE first and polling as a fallback. Polling every 2 seconds
  while a run is active is enough.
- The UI reads SSE with `EventSource` on the run page, keeps every unique
  event ordered by sequence, and relies on browser reconnect with
  `Last-Event-ID`. The session cookie is sent automatically.
- A failed request shows the problem `code`, `detail` and diagnostics. Do not
  show a raw stack trace.
- Text content is rendered as text, not HTML. Markdown is rendered through a
  sanitizer.

### 10.4 Mobile client

- The Capacitor app bundles only a connect screen. The connect screen stores the
  host URL and leaf fingerprint and starts pairing.
- After pairing, the WebView navigates to the host URL. The host serves the full
  UI and the API on one origin.
- The shell contains no native UI beyond the connect screen.
- A small native TLS delegate pins the leaf fingerprint from the QR. No user CA
  install is needed. A different leaf refuses the connection, and certificate
  rotation needs a new pairing.
- The session is a `Secure` and `HttpOnly` cookie on the host origin. No bearer
  token is stored on the device.
- No CORS is needed. The WebView loads the host origin.
- The connect screen works while the host is offline.
- The app cannot start a run without a reachable host.

### 10.5 Client generation

- `openapi.app.json` is the source of truth.
- CI generates TypeScript types with `openapi-typescript` and a small
  `openapi-fetch` client.
- The generated client is checked in under `ui/src/api/generated`.
- CI fails if regeneration changes the checked-in files.
- The C# client for Python stays Kiota-generated as today. The app API does not
  need a Kiota C# client unless a C# consumer appears.

## 11. Process composition, lifecycle and packaging

### 11.1 Module map

The host stays one executable with these folders in phase 1. Split a folder into
its own project only if build time or a boundary test requires it.

```text
dotnet/src/
  StoryForge.Host/          # StoryForge.App today
    Api/                     # endpoints, DTOs, auth, OpenAPI
    Application/             # project, run, review, artifact, settings
    Infrastructure/          # SQLite stores, files, runtime HTTP client
    Web/                     # static UI, middleware, host startup
  StoryForge.Conductor/      # planner, scheduler, package validation
  StoryForge.Core/           # contracts, artifact graph, interfaces
```

Dependency direction:

```text
Api -> Application -> Core and Conductor
Infrastructure -> Application interfaces -> Core
Host -> all of the above (composition root)
```

Rules:

- An endpoint calls an application service. It does not open SQLite or files.
- The conductor does not use HTTP or the file layout. The host supplies its
  store and runtime interfaces.
- `IRunStore` is defined in `StoryForge.Core`. `RunStore` is the only
  implementation in Infrastructure and the only writer of run state.
- `StoryForge.Core` does not reference the host, the domain or Python.
- A test host starts Api, Application and a fake runtime. It does not need the
  static UI or a Python process.

### 11.2 Service lifetimes

| Service | Lifetime | Reason |
|---|---|---|
| `WorkflowCatalog` | Singleton | List reads are cached by the workflows root mtime and a content hash of every package file. Validate and run start force a full rediscovery. |
| `IRunStore` / `RunStore` | Singleton | One writer; a SQLite connection per operation. |
| `RunStarter` | Hosted singleton | Owns snapshot, preflight and planning outside the request scope; re-drives queued runs at startup. |
| `StepScheduler` | Hosted singleton | One loop and one heartbeat per host. |
| `RunService` | Scoped | Request facade over the store and the run starter queue. |
| `ProjectService` | Scoped | Request work over one project. |
| `IWorkflowStepRuntime` | Typed `HttpClient` singleton | Base address and token per install. |
| Auth and session | Scoped | One request principal. |
| DTO mappers and validators | Transient | Stateless. |
| `TimeProvider` | Singleton | Injected test clock. |

A singleton never captures a scoped service. The scheduler uses the singleton
store. A request scope is not held during a step call.

### 11.3 Configuration sources

| Value | Source | Restart |
|---|---|---|
| Data directory | Bootstrap: CLI or environment | Yes. |
| Bind host and port | Bootstrap: CLI or environment | Yes. |
| Security mode | `app.db`, with a bootstrap override for recovery | Yes. |
| TLS certificate and key files | `data/certs`, path in `app.db` | Yes. |
| Runtime executable path | Install layout, bootstrap override | Yes. |
| Owner, session and device hashes | `app.db` | No. |
| Scheduler limits and UI preferences | `app.db` | No. |
| Provider configuration | `inference.db` | Runtime restart. |
| Provider keys | Runtime encrypted vault (`data/secrets/`) or deprecated process environment | Managed changes apply live; environment changes need restart. |
| Log level | Bootstrap | No. |

Bootstrap values describe process topology only. They do not change workflow or
provider behaviour. Provider keys resolve from the runtime managed vault first,
then the deprecated process environment fallback; none goes in `app.db`,
`inference.db`, logs, artifacts or exported configuration. The host reads the
security mode after it opens `app.db` and before it binds the listener.

### 11.4 Desktop startup

1. Acquire the data-directory lock.
2. Open `app.db` and run migrations.
3. Read settings and choose the port. Default is a free loopback port.
4. Start the Python runtime on a free loopback port with the per-install token.
5. Wait up to 10 seconds for `/v1/health` and compare the workflow contract.
   Continue in degraded mode if it does not answer.
6. Start Kestrel.
7. Start `RunStarter` and re-drive queued runs. Start `StepScheduler` after the
   starter's recovery gate opens, so the scheduler cannot claim an incomplete
   plan.
8. Write `data/host.json`.
9. Open the browser.

If the runtime fails, the host still starts. The UI shows a clear "runtime
offline" state. Workflow listing and project review still work. Run start is
disabled.

### 11.5 Shutdown

1. Stop accepting new runs.
2. Ask running steps to cancel and wait up to 10 seconds.
3. Checkpoint each interrupted run.
4. Stop Kestrel.
5. Stop the Python child and wait for exit.
6. Close the databases and release the lock.

A forced kill leaves interrupted runs for the next startup.

While a host is active, CLI commands that start or change runs call the host
API. Read-only CLI commands may open the project database read-only. This keeps
one scheduler for one data directory. `storyforge host token create` (target)
calls `POST /api/auth/tokens` and prints the token once. It works in `LocalOwner`
without a session, or with an existing admin token. Create the first CLI token
before switching to `Network` mode.

### 11.6 Packaging

- Host: self-contained .NET publish for Windows, macOS and Linux.
- Runtime: an embedded CPython 3.11 distribution plus the installed wheel. Do
  not depend on the system Python.
- UI: `ui/dist` inside the host publish directory.
- Installer: per-OS. Code signing on Windows and notarization on macOS are
  release tasks, not v1 code tasks.
- The data directory is separate from the install directory. An update never
  replaces it.
- A portable ZIP is the first distribution. An installer is a later step.
- Capacitor shells are built separately for Android and iOS. They connect to a
  host; they do not bundle Python.

The embedded Python choice can change to a one-folder PyInstaller build if the
embedded distribution causes problems. The API and step contract do not change.

## 12. Observability and operations

- Structured JSON logs in `data/logs`. One file per day. Keep 14 days.
- Each request, run, step and provider call has the same correlation id.
- The log never contains a token, cookie, provider key or full prompt by
  default.
- `/api/health` checks the host. `/api/health/ready` also checks the database,
  catalogs and runtime. `/api/health/ready/summary` returns only the ready or
  degraded status for the connect and login screens.
- Run events are the user-facing history. The UI shows them as a timeline.
- A diagnostics bundle contains versions, settings without secrets, logs and
  database schema versions. It does not contain artifacts or prompts.
- Metrics are optional and loopback-only. Prometheus is not required for v1.
- Partial host backups are manual. Encrypted full-instance backups support manual and scheduled runs with retention (`StoryForge:Backup`); restore remains an explicit CLI action.

## 13. Testing and CI

### 13.1 Test layers

| Layer | What it proves |
|---|---|
| Unit | Path rules, DTO mapping, state transitions, retry policy, input validation. |
| Conductor | Plan order, cycles, missing inputs, retries, resume, approval pause. |
| Host API | Real Kestrel on loopback with a fake runtime and temp data. |
| Runtime contract | Python request/response schema, handler registry, error mapping. |
| End to end | Start a package run, approve, produce an artifact, export. |
| UI | Build, typecheck and Vitest component tests; `Browser E2E` runs Playwright against a real loopback host with deterministic mock inference. Traces and screenshots are disabled and one-time tokens are redacted or dismissed before assertions, so failure artifacts contain no raw credentials; live provider and media behavior are outside this suite. |
| Security | Host/Origin, non-loopback refusal, CSRF, scopes, pairing expiry, path escape. |

### 13.2 CI checks

Keep the required checks:

- `Python tests`
- `OpenAPI drift`
- `C# client`

Add:

- `App API contract`: build the host, compare the full OpenAPI schema (paths,
  types, required fields and nullability) or generate it from the DTOs, then run
  the host API tests.
- `UI build`: `npm ci`, typecheck and `vite build`.
- `UI contract`: regenerate TypeScript types and fail on a diff.
- `Workflow runtime contract`: Python OpenAPI includes the step endpoint and
  the C# client compiles against it.
- `Browser E2E`: build the UI and host, install Chromium, run the Playwright
  suite against fresh temporary data with traces and screenshots disabled and
  raw tokens redacted.

A red optional check is still a regression. The branch workflow stays as
documented.

## 14. Implementation plan

Each slice is one issue and one pull request. The order matters. Phase 2 and
phase 3 landed together in PR #404, ahead of phase 1, because the run store and
the Python runtime were needed to test the app API.

| Phase | Issue | Depends on | Status | Done when |
|---|---|---|---|---|
| 0 | Workflow foundation and workflow API | None | Done (PR #401, PR #402) | Packages validate, and the workflow API lists, inspects and validates them. |
| 1 | #403 | 0 | Partial | Project and review routes exist, including artifact decision, ratings and revisions and the QA routes. Hierarchy, context, story bible, characters, canon and the review inbox are not built. |
| 2 | Run store, run API and workflow inputs v2 | 1 | Done (PR #404) | The example package starts a run with a typed brief, reaches `succeeded` with fake steps and survives a restart. |
| 3 | Python workflow step runtime | 2 | Done (PR #404) | A real package run produces an artifact and waits for approval. |
| 4 | #408 | 3 | Done | A browser runs a project, views its artifacts and approvals, and records artifact decisions and revisions. |
| 5 | #407 | 4 | Partial | Network mode, login and pairing exist. End-to-end tablet review is not verified. |
| 6 | #409 | 3, 4 | Partial | The CLI and the UI share run state. Real image, speech and music engine definitions exist; effect and video engines are missing. |
| 7 | #410 | 6 | Out of scope (archived) | Story packages archived under `archive/workflows/` (#989); no full episode run is shipped. |
| 8 | #405 | 7 | Partial | Package and install scripts support upgrade and rollback, optional signing hooks and a manual verified update check. No production signing certificate or automatic update exists. |

### Decision points

These are decided here. A later change needs a new decision record.

| Id | Decision | Why |
|---|---|---|
| D1 | One host executable, no separate API project. | The host and CLI share one composition root and one data directory. A split adds deployment cost with no v1 benefit. |
| D2 | `LocalOwner` has no login; `Network` requires login and TLS. | A local process is already outside the boundary. Network peers are not. |
| D3 | Desktop uses a browser. Capacitor is for mobile and tablet. | It avoids a cross-origin desktop shell and keeps the local UI simple. |
| D4 | Runs live in the project database. | A project directory stays portable. Backup and restore are simple. |
| D5 | Step calls are synchronous HTTP with resolved values and artifact references. | It matches the local sidecar and supports remote runtimes over HTTPS; streaming and multiple workers can come later. |
| D6 | Python owns provider selection and provider keys. | The package stays portable and the host never stores a key. |
| D7 | React, Vite and Capacitor for the UI. | One codebase, static build, strong generated-client support. |
| D8 | The app OpenAPI document is checked in and governs the TypeScript client. | It matches the existing Python OpenAPI and Kiota practice. |
| D9 | Schema v2 adds workflow inputs and outputs. | A run needs named, validated inputs. Step-targeted maps would leak step ids into the API. |
| D10 | Approval is a step type. | Human review is part of the process, not a special case in the scheduler. |
| D11 | The run pins the package content hash. | A package edit cannot change a run that already started. |
| D12 | No cloud multi-tenancy or plugin marketplace in v1. Local organization and project roles are described in [organization-rbac.md](organization-rbac.md). | Cloud tenancy and third-party code change the trust model and the data model. |
| D13 | The Capacitor shell loads the host-served UI; browser and mobile are one-origin. | It follows issue #403's one-origin rule and needs no CORS. The shell bundles only a connect screen. |
| D14 | The mobile shell pins the host leaf certificate in a native TLS delegate; there is no user CA install. | A WebView does not expose certificate pinning to web code. The QR carries the fingerprint, and rotation forces a new pairing. |
| D15 | Provider credentials resolve from the Python runtime managed encrypted vault, then the deprecated process environment fallback. | A plaintext key in SQLite or backups is exposed at rest; the vault keeps keys out of SQLite and gives live rotation while redacted views remain. See `provider-credentials.md`. |

### Alternatives considered

| Alternative | Why it is not the target |
|---|---|
| Separate ASP.NET API project. | More deployment pieces for one local installation. Revisit for a hosted multi-tenant service. |
| Electron or MAUI shell. | The issue chooses Capacitor. A second UI stack adds cost. |
| The UI calls Python directly. | It breaks one origin, exposes credentials and splits the trust boundary. |
| gRPC between host and runtime. | HTTP/JSON already exists and has an OpenAPI contract. |
| Python owns orchestration. | Python has no project state and must stay replaceable. |
| A shared SQLite database over LAN. | SQLite is not a network database. One host owns the file. |
| Event sourcing for all state. | Too much for v1. Artifacts and run events already give an audit trail. |
| A bundled cross-origin mobile UI. | It needs CORS and Bearer tokens. Loading the host UI keeps one origin. |

## 15. Fit check

This design fits these goals:

- A local owner works on a desktop, with all data local.
- A tablet or phone reviews and starts runs over the owner's LAN.
- The same workflow package runs in the CLI and the UI.
- A provider can change without editing a package.
- Every run and artifact can be traced.
- A run can stop and resume without losing completed steps.

This design does not fit these goals:

- A phone or tablet that runs the whole app offline with no desktop host.
  The .NET host does not run on Android or iOS.
- Several people editing one project at the same time. One host serves the
  installation; role assignments do not provide live co-editing.
- Cloud sync or access from outside the LAN without a VPN or proxy.
- Installing third-party step code from a package. Step handlers are C# and
  Python code, reviewed with the app.
- Cloud multi-tenant hosting. One host serves one data directory and its local
  organizations.

The largest fit risk is the mobile topology. If the goal is "the app lives on
the tablet", this design is wrong. If the goal is "the studio lives on my
computer and the tablet is a window into it", this design is right.

## 16. Follow-up issues

The phase table in section 14 is the canonical issue list. Each phase is one
issue and one pull request. Issue numbers are assigned when each issue is
created. Do not create a second list that can drift from it.

## 17. Verification of this design

This document is complete when a reader can answer these questions without
reading the code:

- Which process owns which state?
- How does a run start, pause, fail, resume and finish?
- How does a package input reach a step?
- How does a step result become an artifact?
- How does a tablet reach the host, and what stops an unknown client?
- How does the UI get its types and its errors?
- What happens when the host or runtime stops?
- What is not in v1?

The code review for this document checks those answers against the current
repository and the issue acceptance criteria. The #386 close-out checked this
document against the issue completion criteria on 2026-12-12.
