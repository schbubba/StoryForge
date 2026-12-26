# StoryForge

A StrangeWave project

StoryForge runs declarative workflow packages. A package describes a process as
steps, data models and prompts. The C# host discovers, validates and runs the
package, and the Python inference service calls the model.

The default distribution contains five general workflow packages.
`workflows/example-story` is the minimal reference.
`workflows/statement-of-work` drafts a statement of work from typed intake.
`workflows/freelancer-onboarding-kit` drafts, reviews and bundles a set of
client documents. `workflows/evaluate-retry-example` shows the generic evaluate
step with bounded retry routing and structured feedback.
`workflows/workflow-idea-research` turns a research brief into ranked ideas for
additional platform workflows.

The short-drama packages (`short-drama-episode` and `short-drama-production`)
are archived under `archive/workflows/` and are not part of the default
distribution. See the
[story-production scope decision](docs/design/story-production-scope.md) for the
reason and compatibility notes.

Model inference runs through a separate Python service with provider-neutral
contracts, so the same workflow can use a deterministic mock harness
(`scripts/serve_mock_inference.py`), Anthropic or a hosted
OpenAI-compatible API without changing the package.

**Status:** the text workflow path runs end to end through the Python runtime.
A recorded run of the archived `short-drama-episode` text example produced an
outline, a draft and a review against a local LM Studio model. Runs are durable
and can pause for approval.
An approval step can ask for changes: the host then re-opens the earlier
approval in the same set for a new round. The archived `short-drama-production`
package validates, but it is not shipped in the default distribution and a full
media run is not verified. It needs an image, speech, music and effect engine;
the automated suites use fake media engines, which do not produce real
generative video or effects. Core 1.0 scope is the workflow builder,
organizations and general workflows. The old short-drama CLI and its review
page are not part of the current host. The host supports organizations, local users,
built-in roles, invitations, service identities and organization agents as
described below. Agents can start runs, and each run records the executing agent
id, display-name snapshot, instruction revision and instruction SHA-256. The
business operations layer (milestone 12) is complete through Phase 7:
organization-scoped operations, work items, commitments, rules and triggers,
calendars and resources, reservations, integrations, saved views, bounded
exports, summary reports and generic operations MCP tools.

## What it does

- **Declarative packages:** a package holds the process, the data models and the
  prompts. It contains no executable code and no provider choice. Shipped
  installation packages are shared with every active organization; published
  organization packages are visible only inside their organization.
- **Workflow builder:** create a draft from a starter template, copy a visible
  package or import a package zip; edit profile, capabilities, models, inputs,
  outputs, steps, dependencies and conditions; validate, export or delete a
  draft; run a draft test; and inspect, export or publish organization-scoped
  versions.
- **Validation before a run:** the conductor checks step types, ports, models,
  connections, configuration, capabilities and prompt placeholders. Every run
  stores a content-hash snapshot of the package it started from.
- **Step types:** built-in steps cover text and plan generation, review and
  validation, deterministic data, template, foreach and evaluate operations,
  SVG sanitize, media generation and timeline build/render, packaging and human
  approval. The [Current capabilities](#current-capabilities) table and
  `workflow types` list the full catalog.
- **Durable runs, recovery and batches:** run, step, event and approval records
  live in `<data>/runs.db`. A run can pause for approval, resume after a
  restart, cancel, retry a failed step or retry before its first step. A lease
  prevents two hosts from running the same run, and the host resumes queued or
  interrupted runs on start and once a minute. Batches queue several runs and
  run them one at a time. `workflow run --out <dir>` writes each step output and
  a `run.json` with the provider, model and request id of every step.
- **Run attribution and approvals:** approvals pause a run and can ask for
  changes; the host re-runs the earlier step in the same approval set for a new
  round. Each run records a human or service identity, and a run started by an
  agent records the agent id, display-name snapshot, instruction revision and
  instruction SHA-256 at creation. Run detail shows these values and can open
  the historical instruction revision.
- **Projects, uploads and deliverables:** each project belongs to one
  organization and supports archive and restore, file uploads as artifact
  references for run inputs, project connection grants and defaults, and a
  declared-deliverables view built from run outputs. Project members and
  project ownership transfer are available through the API; Owners and
  Administrators assign service-identity project roles on the Organizations
  page. Project backup and restore are available from the CLI.
- **Artifacts, review, revisions and QA:** every successful result is stored as
  a content-addressed artifact with lineage. Users can preview and download
  content, compare versions with a deterministic diff, approve or reject a
  version with a note, add a 1–5 rating, request a revision, and accept, reject
  or roll back revisions. QA supports stored reports, rubric-based model
  judgments, calibration against human ratings, review status and a content-hash
  gate. Project export renders Markdown only after the review gate allows it and
  keeps the source lineage.
- **Organizations and roles:** each project belongs to one organization. The
  installation starts with the default organization `org_local`. Any active
  human user can create an organization and becomes its Owner. Human users can
  switch the active organization. Organization Owners and Administrators manage
  members and invitations; only Owners transfer organization ownership.
  Built-in roles (`owner`, `administrator`, `manager`, `contributor`, `viewer`)
  work at organization and project scope. Organization-owned service identities
  have limited token scopes (`read`, `run`, `approve`) and can hold organization
  and project roles. The Organizations page has an onboarding checklist,
  confirmed lifecycle and leave actions, recovery guidance, service identity
  management and agents. Non-owner members can leave an organization after they
  transfer organization and project ownership. Project and work resources are
  isolated to the active organization, and authenticated resource calls check
  both role permissions and credential scopes. See the
  [organization and RBAC model](docs/design/organization-rbac.md).
- **Agents:** an organization agent links one to one to a service identity and
  stores a declarative profile with immutable Markdown instruction revisions and
  SHA-256 hashes. Owners and Administrators manage agents in the Organizations
  page (`organization.agents.read` and `organization.agents.manage`): create,
  update, rotate tokens, disable, enable and revoke. Agent tokens carry only
  `read` and `agent`. Under project roles they can read project data and
  artifacts and execute workflows; they cannot approve, export, manage the
  installation, create or change projects, uploads or QA data, or directly
  write artifacts. They can still produce artifacts through authorized workflow
  execution. An external
  runtime reads its own profile with `GET /api/agents/me` and uses the host API
  or MCP to read and execute. The host does not run an autonomous agent loop;
  agent instructions are stored text and are never executed or added to step
  prompts. Agent tokens can start runs, create and cancel batches, and start
  draft tests when the linked service identity has `workflow.execute` on the
  project and the workflow or draft is available in that organization. All
  three paths record the agent, snapshot name, revision and hash when the caller
  is that agent; human and plain service identity calls make no agent
  attribution. See the
  [declarative agents design](docs/design/declarative-agents.md).
- **Business operations (milestone 12):** a distinct `StoryForge.Operations`
  module with its own `operations.db` covers organization-scoped operations,
  versioned definitions, typed records, commitments with risk and breach,
  teams, queues, work items, dependencies, standalone human decisions,
  timelines and related links. Rules and triggers run on business events and
  timers with retries and visible failures. Organization time zones, calendars,
  resources, availability and reservations support planning. Integration
  connections, host-owned inbound endpoints, verification adapters and an action
  outbox support inbound events and notifications, with unknown outcomes raised
  as human exceptions. Phase 7 adds operations home attention counts, saved
  views, bounded JSON/CSV exports with mandatory audit, accessible summary
  reports and generic operations MCP tools. See the
  [business operations design](docs/design/business-operations-layer.md).
- **Platform calendar module:** `StoryForge.Calendar` owns the separate
  `calendar.db` store for native calendars, events, occurrence exceptions,
  participants, reminders, publication feeds and sync state. The host exposes
  human-only native calendar and event routes with `calendar.read`,
  `calendar.write` and `calendar.manage`, including recurrence exceptions,
  idempotent writes, version checks, private-event busy projection,
  authenticated `.ics` export, read-only capability-URL subscription feeds and
  the day/week/month/agenda Calendar page with read-only operational overlays.
  Optional Google Calendar OAuth and sync use only an app-created secondary
  calendar and store credentials in the managed runtime vault; the connection
  is disabled by default, and live Google acceptance is not recorded. The host
  depends on calendar and calendar depends on core; operations, conductor and
  reporting do not reference calendar. See the
  [unified platform calendar design](docs/design/platform-calendar.md) and
  [interoperability verification](docs/reports/platform-calendar-interoperability-verification.md).
- **Document and reporting services:** `StoryForge.Reporting` provides
  organization- and project-scoped report definitions and immutable published
  templates, allowlisted data providers, durable generation jobs with bounded
  snapshots and lineage, XLSX/DOCX/PDF renderers, a reporting audit outbox,
  organization document storage, the Reporting workspace and the project
  Reports section. Generation is on demand; scheduling, workflow triggers and
  external delivery are not built. See the
  [reporting design](docs/design/document-reporting-services.md) and
  [reporting POC evidence](docs/reports/reporting-poc-evidence.md).
- **User connections and preferences:** a user can add inference or media
  connections with non-secret metadata and a write-only credential in the
  runtime vault, verify them, grant allowed operations to projects and select a
  project default for each service kind. Installation defaults stay read-only.
  Safe preferences cover locale, timezone, theme and default provider, model
  and reviewer.
- **Provider and model management:** the Python service owns provider and media
  configuration and the encrypted runtime vault. It discovers models, reports
  capability and locality, enables an inference provider only after its
  endpoint passes a response-validated 24-hour connection test, and can load
  or unload models. Provider
  and media adapters use a declarative integration catalog with 11 inference
  and 10 media definitions and a deterministic mock harness. Settings provider
  controls apply to inference providers; media integration credentials use the
  runtime admin integration endpoints.
- **Settings and operations:** the host manages host settings, TLS certificate
  generation and PEM import with CA download, host backups, diagnostics bundles,
  queryable errors and warnings with fingerprints and run/step links, API tokens
  with scopes and one-time reveal, device pairing and revoke, owner password
  change, and an explicit local owner security reset (`--reset-owner`).
- **Web UI and mobile shell:** the React single-page app covers the workflow
  catalog, workflow builder, projects, artifacts, runs, approvals (workflow
  approvals and standalone operations decisions in separate sections), batches,
  organizations (onboarding checklist, profile, lifecycle, members,
  invitations, ownership, service identities and agents), business
  operations (home/today attention counts, operations with fields, links and
  timeline, work items, queues, rules and failures, calendars, resources and
  reservations, integrations, reports and saved views, and read-only
  definitions with explicit sample import), the Calendar page with sharing and
  sync controls, the Reporting workspace and project Reports section, and
  settings. A
  Capacitor connect shell pairs a mobile device with a host, verifies its
  identity and pins the certificate fingerprint before loading the same UI.
  Human users can switch the active organization from the header.
- **Application API and MCP gateway:** the `web` host serves organizations,
  projects, workflows, the workflow builder, runs, batches, artifacts, QA,
  revisions, exports, connections, preferences, settings, diagnostics, audit,
  approval decisions, platform calendar routes and reporting routes. Local mode is loopback-only and acts as the local owner;
  Network mode adds TLS, user login, sessions, CSRF checks, persistent login and
  pairing limits, a general `/api` rate limiter, paired devices and OAuth
  2.1/PKCE. The MCP gateway is available over stdio
  (`python -m inference.mcp`) and in Network mode over Streamable HTTP at
  `/mcp`; it forwards to host `/api` routes so RBAC and audit stay
  authoritative. The MCP tool catalog lists the full gateway surface, not a
  per-identity grant: host RBAC and token scopes decide which tools each
  identity can use. For example, `create_project` needs `run` scope and is
  denied to agent tokens.
- **Security audit and diagnostics:** security-relevant actions write to a
  separate append-only, hash-chained `audit.db` with its own `/v1` API
  (loopback by default, optional authenticated HTTPS listener for remote
  runtimes) and scoped access; the API queries, exports, verifies and purges
  it, and the CLI also backs up and restores it. Mandatory mutations fail closed with 503
  when the audit store is unavailable; operational reads and best-effort events
  have documented limits. Coverage includes agent lifecycle and run attribution,
  artifact review/revision, QA decisions, upload/export, batch lifecycle,
  connection/grants, provider/model lifecycle, backups and diagnostics; see the
  [event matrix](docs/design/security-audit.md#4-event-coverage-matrix).
  Diagnostics collect error and warning occurrences and fingerprinted groups
  without exposing secrets or filesystem paths.

## Architecture

StoryForge has three main layers: clients, a .NET host that owns state and the
application API, and a Python service that runs model calls, media engines and
workflow step handlers.

```text
Clients
    Desktop browser / Capacitor shell     same-origin HTTP + SSE
    API clients / automation              HTTP + bearer token
    CLI                                   console commands
                 │
                 ▼
StoryForge.App (.NET 8 host)
    ├── web host                  /api, SSE to browsers, static UI, auth, TLS
    ├── CLI commands              workflow, project, diagnostics, audit, backup, update
    ├── StoryForge.Conductor      package discovery, validation, run order
    ├── StoryForge.Core           workflow contracts, projects, artifacts
    ├── StoryForge.Operations     operations, rules, resources and integrations
    ├── StoryForge.Reporting      report definitions, jobs, snapshots and renderers
    ├── StoryForge.Calendar       calendars, events, feeds, sync and idempotency
    ├── InferencePlatform.Client  transport, SSE, typed contracts, DI
    │       └── HTTP ──> Python inference service (FastAPI)
    │                       ├── workflow step runtime
    │                       ├── inference and media adapters
    │                       └── provider configuration and vault
    ├── audit component           isolated /v1 audit API (loopback; optional TLS listener)
    ├── runs.db / app.db          runs, projects, accounts, organizations, roles and grants
    ├── operations.db             operations, rules, resources, reservations and integrations
    ├── calendar.db               platform calendars, events, feeds and sync state
    ├── reporting.db              report definitions, jobs, snapshots and lineage
    ├── audit.db                  append-only hash-chained security audit trail
    └── workflows/ (input)        portable packages loaded by the host
```

- **Clients:** The React web client (`ui/`) is a single-page app served by the
  `web` host at the same origin. It covers the workflow catalog and builder,
  projects (uploads, deliverables, connection grants, QA review and export), the
  artifact browser, runs and agent attribution, approvals (workflow approvals
  and standalone operations decisions in separate sections), batches,
  organizations (onboarding checklist, profile, lifecycle, members,
  invitations, ownership, service identities and the Agents section), business
  operations (home/today counts, operations, work items, queues, rules and
  failures, calendars, resources and reservations, integrations, reports and
  saved views) and settings, and uses generated types from `openapi.app.json`.
  Human users can switch the active organization from the header. The
  Capacitor connect shell pairs a mobile device with a host before it loads
  the same UI. The CLI exposes the
  `workflow`, `project`, `diagnostics`, `audit`, `backup`, `update` and `web`
  commands. API tokens let scripts and automation call the host API with scopes.
- **Host:** `StoryForge.App` is the .NET 8 console host and composition root.
  `web` uses ASP.NET Core Kestrel to serve `/api` and the built UI, and it
  streams run events to browsers over SSE. Local mode is loopback-only and acts
  as the local owner; Network mode adds TLS, user login, sessions, CSRF checks
  and device pairing. Authenticated requests act for one human user, service
  identity or agent; resource calls enforce role permissions and credential
  scopes. Organization agents link to service identities and store immutable
  instruction revisions. Installation settings, provider credentials and audit
  access belong only to the installation owner.
- **Workflow engine:** `StoryForge.Conductor` discovers and validates packages,
  stores runs, orders steps and handles approvals, retries, leases and restart
  recovery. `StoryForge.Core` holds reusable platform primitives, workflow
  contracts, project and artifact models and the artifact graph. The host
  depends on the conductor; the conductor depends on core; core does not
  reference the conductor or the host.
- **Operations module:** `StoryForge.Operations` owns the separate
  `operations.db` store, rules and triggers, calendars and risk, resources and
  reservations, integrations and saved views. The host depends on operations
  and operations depends on core; the conductor does not reference operations.
  Operations requests workflow runs through host services; it does not run
  workflow steps or store artifact bytes. See the
  [business operations design](docs/design/business-operations-layer.md).
- **Python inference service:** The FastAPI service owns provider
  communication, inference execution, media generation and workflow step
  handlers. It has no project or story state. It runs as a separate process;
  the host reaches it at one validated endpoint that defaults to loopback and
  can point to a remote HTTPS runtime with a bearer key. See the
  [deployment topologies](docs/design/deployment-topologies.md). `InferencePlatform.Contracts`
  defines the provider-neutral contracts; `InferencePlatform.Client` wraps the
  generated Kiota client and supports streaming inference over SSE. The host
  calls the service over HTTP or HTTPS for workflow steps and provider settings.
- **Storage:** Under `<data>`, `runs.db` holds projects (with their
  organization), runs (with attribution), steps, events, artifacts, artifact
  versions and lineage, approvals, batches, QA reports and reviews, artifact
  revisions, decisions and ratings; `app.db` holds users, organizations, role
  assignments, invitations, active-organization selections, service identities,
  organization agents and their instruction revisions, the owner account,
  sessions, pairing codes, OAuth MCP state, API tokens, preferences, connection
  metadata and project grants; `audit.db` is the separate append-only,
  hash-chained security audit store; `operations.db` holds operations, versioned
  operation and record definitions, typed records, parties, commitments, teams,
  queues, work items, work item events and decisions, operation links,
  operational timeline, business events, rules and triggers, rule runs,
  calendars, commitment risk policies and breaches, resource types, resources,
  reservation sets and reservations, integration connections and grants,
  inbound endpoints and receipts, action outbox and exceptions, and saved views;
  `calendar.db` holds platform calendars, events, occurrence exceptions,
  participants, reminders, feeds, connections, sync bindings, mappings,
  conflicts and outbox; `reporting.db` holds report definitions, templates,
  generation jobs, snapshots, source references and audit outbox; `rate-limits.db`
  holds persistent login and pairing counters. Project artifact files,
  organization report documents and package snapshots live under
  `<data>/projects/<projectId>/`. The Python service keeps runtime
  configuration and verification state in `inference.db` and credentials in a
  managed vault.
- **Packages:** `workflows/` holds portable installation packages shared with
  every active organization. They describe process and data contracts, contain
  no executable code and are not tied to a provider. Organization packages
  published through the builder live under `<data>/workflows/<organizationId>/`,
  and builder drafts are organization-scoped under
  `<data>/workflow-builder/organizations/<organizationId>/drafts/`. Legacy
  drafts migrate to `org_local` on host start. Host backups include both
  directories and exclude builder `tmp` directories. See the
  [package specification](docs/design/declarative-workflows.md) and
  [workflow organization scoping](docs/design/workflow-organization-scoping.md).

User-facing workflow authoring, validation, versioning and execution in the
app are described in the [workflow builder guide](docs/workflow-builder.md);
authoring tasks, examples and deterministic acceptance runs are covered by the
[workflow authoring guide](docs/workflow-authoring.md).
MCP server support is an optional stdio gateway in the Python runtime,
started with `python -m inference.mcp`. It exposes workflow discovery, project
and run tools, confirmed run start and cancel, bounded artifact content, and
generic operations read tools plus confirmed work-item and reservation writes
through host `/api` routes only. A linked agent token can use the read tools
plus confirmed `start_run` and `cancel_run` under its `agent` scope; operations
tools follow host RBAC and token scopes. In Network
mode the host also serves Streamable HTTP at `/mcp` with OAuth 2.1/PKCE,
consent, audience-bound MCP tokens, per-request `/api` delegation and a
loopback-only adapter bridge.
Setup, client configuration, OAuth clients, service-identity scopes and
security limits are in the
[MCP gateway setup](docs/install-and-upgrade.md#optional-mcp-gateway) and
[Network security mode](docs/security-network-mode.md#remote-mcp-endpoint-and-oauth),
with the design in the [MCP server design](docs/design/mcp-server.md).
Detailed command and storage documentation is in the
[.NET application README](dotnet/README.md). Provider adapters, the wire contract
and the inference API are in the
[Python inference service README](docs/inference-service.md), and the web client
is described in the [UI README](ui/README.md).

## Current capabilities

| Area | What is available |
|---|---|
| Packages and catalog | Five shipped installation packages; organization packages and drafts; installation or organization scope labels; `workflow types`, `list`, `validate`, `run`, `runs`, `approve`, `cancel`, `batch`, `artifacts`; content-hash package snapshots per run |
| Step types | Built-in catalog: `text.generate`, `plan.generate`, `text.review`, `text.validate`, `foreach.generate`, `template.render`, `foreach.apply`, `data.select`, `data.collect`, `data.merge`, `timeline.build`, `svg.sanitize`, `evaluate`, `media.generate`, `timeline.render`, `bundle.package`, `export.package` and `human.approval` |
| Workflow builder | Templates; create, copy or import drafts; edit profile, capabilities, models, typed inputs and outputs, steps, dependencies, conditions and order; validate, export, delete and draft-test; publish and inspect versions; organization-scoped packages and drafts under `<data>/workflow-builder/organizations/<organizationId>/drafts/` |
| Runs and recovery | Durable `runs.db` store; ordered steps with attempts, diagnostics, outputs and request IDs; SSE events; approval pause, change-request rounds and decisions; evaluate retries; retry step, retry run, resume and cancel; leases and restart recovery; `--out` run records and `run.json`; agent attribution on single, batch and draft test runs when the caller is an agent token |
| Batches | CLI and API/UI multi-run batches with per-item status, failure isolation, child-run links, cancel for queued children, and `batch.json` counters and report; agent tokens can create and cancel batches under `workflow.execute` |
| Projects and deliverables | Organization-owned projects; archive and restore with active-run conflict; project members, roles and ownership transfer via API; service-identity project roles on the Organizations page; uploads as artifact references and run-input handoff; project connection grants and defaults; deliverables with produced versions; Markdown export with review gate and lineage; project backup and restore CLI |
| Artifacts, review and QA | Content-addressed immutable artifact families and versions with lineage and byte-range content; text, JSON, image, audio and video preview; deterministic diff; approve/reject decisions, 1–5 ratings, revision request and accept/reject/rollback; QA reports, model judgments, status and gate, calibration and reviews; export gate |
| Organizations and access | Default `org_local`; create, switch, disable, enable and remove organizations; onboarding checklist, lifecycle confirmations, recovery and leave actions; members, invitations and ownership transfer; local users; built-in organization and project roles; service identities with `read`, `run` and `approve` scopes, roles, rotation and revocation, managed in the Organizations page and API; human-only gates; active-organization isolation; authenticated resource calls check RBAC permissions and credential scopes |
| Business operations: kernel and workflow linkage | M12 Phases 1-2: organization-scoped operations; versioned operation and record definitions; typed records; commitments; teams; queues; work items with assignment, transitions, dependencies and completion criteria; standalone human-only decisions; timelines and related links; today and overdue views;   workflow run request outbox, observation and evidence links; twelve operations permissions through Phase 7; separate `operations.db` in host backups and `--reset-owner`; organization removal purges its operations data |
| Document and reporting services | Organization- and project-scoped report definitions and immutable published templates; allowlisted project and Operations data providers; preview; durable generation jobs with bounded snapshots, idempotency, leases, cancellation, refresh, regenerate, lineage and audit outbox; XLSX, DOCX and PDF renderers with isolated PDF worker; organization documents, reporting UI and project Reports section; full-instance backup/restore; on-demand generation only (no scheduler or external delivery) |
| Platform calendar | Separate `calendar.db` with additive migrations through version 3 for calendars, events, occurrence exceptions, participants, reminders, feeds, connections, sync bindings/mappings/conflicts/outbox; organization-scoped single-writer transactions, retention windows, purge and full-instance backup/restore; human-only calendar and event API and Calendar page with day/week/month/agenda views and read-only operational overlays; DAILY/WEEKLY recurrence, occurrence exceptions, idempotency, ETag/`If-Match`, private-event busy projection, authenticated `.ics` export and capability-URL subscription feeds; optional Google Calendar OAuth and outbound/two-way sync through the managed runtime vault, disabled by default; live Google OAuth and sync not yet verified |
| Business operations: rules, time and resources | M12 Phases 3-5: business events; closed rules and triggers with automation identity, retries, failure visibility and exception work items; organization time zone, calendars, commitment risk and breach views; resource types, resources, availability, reservation holds/confirm/move/cancel/fulfill/no-show and conflict detection |
| Business operations: integrations, UI and reports | M12 Phases 6-7: connection grants and vault references; host-owned inbound endpoints with adapter verification, rate limits, replay and dedupe; action outbox and human exceptions for unknown outcomes; full operations UI with home attention counts, expanded approvals, related links, saved views, accessible summary reports and bounded JSON/CSV exports with audit; generic operations MCP tools; backup, restore, migration and hardening proof |
| Agents | Organization profiles linked one to one to a service identity; immutable instruction revisions and hashes; management API and Organizations Agents UI; create, update, rotate, disable, enable and revoke (no hard delete); tokens with only `read` and `agent`; project-only roles allowed; can start runs, batches and draft tests under `workflow.execute`; cannot approve, export, manage the installation, or directly write project data or artifacts, but workflow runs can produce artifacts; `GET /api/agents/me`; run attribution with id, name snapshot, revision and SHA-256 recorded when the caller is an agent token; historical revision route with unavailable state after reset; approvals human-only |
| Web UI and mobile shell | Catalog, workflow builder, projects, artifacts, runs, approvals, batches, organizations (onboarding, members, invitations, ownership, service identities, agents and lifecycle), business operations pages, Calendar page with sharing/sync, Reporting workspace and project Reports section, and settings; generated OpenAPI types; Capacitor connect shell with QR pairing, one-time code, host check and certificate pinning |
| Application API and CLI | `openapi.app.json` API including operations, calendar, reporting, saved views, exports, integrations, rules and reservations; local loopback owner mode or Network TLS, login, sessions, CSRF, general and persistent login rate limits, devices and OAuth; CLI commands for workflows, project backup/restore, diagnostics, audit, encrypted full-instance backup/restore, verified update check and web (`--reset-owner`) |
| Settings and operations | Host settings with restart status; inference provider enable/disable, endpoints, credentials, verification and model load/unload; user connections and preferences; TLS generate/import/CA download; partial host backups, encrypted full-instance backups with schedule/retention/status, diagnostics bundles; queryable error and warning occurrences and fingerprints; password change; API tokens; devices and pairing. Media integration credentials use the runtime admin integration endpoints |
| Security audit | Separate hash-chained `audit.db` and `/v1` API (loopback default, optional authenticated HTTPS listener for remote runtimes); host and Python producers; scoped query, export, integrity and purge; verified audit backup and restore; audit excluded from partial host and project backups and included inside encrypted full-instance backups |
| MCP gateway | Optional stdio gateway (`python -m inference.mcp`) and Network-mode Streamable HTTP `/mcp` with OAuth 2.1/PKCE and per-request API delegation; host `/api`, RBAC and audit stay authoritative; no database, catalog, execution engine or approval tools |
| MCP surface | Workflow, project, run and artifact tools (`list_workflows`, `get_workflow`, `list_projects`, `get_project`, `list_runs`, `get_run`, `create_project`, `start_run`, `cancel_run`, `list_run_artifacts`, `get_artifact`); generic operations read tools (`list_operations`, `get_operation`, `list_work_items`, `get_work_item`, `list_queues`, `get_queue`, `list_calendars`, `get_resource_availability`, `list_events`) and confirmed writes (`create_work_item`, `update_work_item`, `request_reservation`); workflow, project, run and run-artifact resources; `run_workflow` prompt; the catalog lists the full surface and does not grant every tool to every identity (host RBAC and token scopes decide; `create_project` needs `run` and is denied to agent tokens); linked agent tokens can use read tools and confirmed `start_run` and `cancel_run` under the `agent` scope |
| Inference and media | Mock test harness (`scripts/serve_mock_inference.py`); declarative integration catalog with 11 inference and 10 media definitions; capability and locality discovery; response-validated, 24-hour connection verification with startup gating and a managed encrypted vault; opt-in live provider/media acceptance harness (`scripts/live_provider_acceptance.py`, skipped until credentials are configured; no live run recorded); opt-in runtime Bearer keys with scopes; streaming SSE; reasoning and log probabilities; token usage and estimated cost; deterministic fake media engines; real OpenAI/Together image, Kokoro/Deepgram speech and ACE-Step music adapters; ffmpeg timeline render |

## Getting started

Prerequisites: .NET SDK 8.0.1xx, Python 3.11+ and Git. A GPU, model or inference
engine is not required for the test suites or `workflow validate`.

```bash
git clone https://github.com/schbubba/StoryForge.git
cd StoryForge

python -m venv .venv
# Windows (Git Bash):
.venv/Scripts/python -m pip install --require-hashes -r requirements-ci.txt
.venv/Scripts/python -m pip install --require-hashes -r requirements-build.txt
.venv/Scripts/python -m pip install -e . --no-deps --no-build-isolation
# macOS/Linux:
.venv/bin/python -m pip install --require-hashes -r requirements-ci.txt
.venv/bin/python -m pip install --require-hashes -r requirements-build.txt
.venv/bin/python -m pip install -e . --no-deps --no-build-isolation

dotnet build dotnet/InferencePlatform.sln
```

To run the service without the test tooling, install the hashed runtime and
build backend locks and then the package itself without resolving dependencies
or build isolation:
`.venv/Scripts/python -m pip install --require-hashes -r requirements-runtime.txt`,
`.venv/Scripts/python -m pip install --require-hashes -r requirements-build.txt`
and `.venv/Scripts/python -m pip install -e . --no-deps --no-build-isolation`.
The test command below uses the `requirements-ci.txt` environment installed
above, which includes the runtime, `dev` and `mcp` extras. The `hatchling`
build backend and its transitive dependencies are pinned and hash-verified in
`requirements-build.txt`.

Run both test suites:

```bash
.venv/Scripts/python -m pytest
dotnet test dotnet/InferencePlatform.sln
```

Run the dependency advisory gates locally. They fail on high or critical .NET,
Python and npm advisories (matching the `Dependency audit` CI job). The npm gate
checks all npm packages, including dev dependencies. The Python gate audits all
five lock files, `requirements-runtime.txt`, `requirements-mcp.txt`,
`requirements-build.txt`, `requirements-ci.txt` and `requirements-audit.txt`
(the `pip-audit` toolchain itself), with the pinned `pip-audit` from
`requirements-audit.txt`:

```bash
.venv/Scripts/python -m pip install --require-hashes -r requirements-audit.txt
.venv/Scripts/python scripts/check_vulnerable_python.py
```

On macOS/Linux, use `.venv/bin/python` instead. For the npm gate, install Node
24 and the locked UI packages, then run the same command from `ui/`:

```bash
cd ui
npm ci
npm audit --audit-level=high
```

List the packages and their contracts:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow types
dotnet run --project dotnet/src/StoryForge.App -- workflow list --workflows workflows
```

Validate the packages without a model:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows workflows
```

A real run needs a model whose output limit fits the step. The mock harness
provider advertises a 128-token output limit, so it cannot complete the outline
step.
Use a local model with a larger limit, as the run evidence in
`.experiments/workflow-run-e2e-runtime/` does.

Start a run, list it and approve a waiting step:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow run \
  --id example-story --version 1.0.0 --inputs inputs.json \
  --project <projectId> --data data
dotnet run --project dotnet/src/StoryForge.App -- workflow runs --data data
dotnet run --project dotnet/src/StoryForge.App -- workflow approve <runId> <stepId> \
  --decision approved --data data
```

## Repository layout

```text
dotnet/                 C# host, conductor, core, client, contracts and tests
src/inference/          Python inference service
ui/                     React web client and Capacitor connect shell
integrations/           Shipped declarative inference and media definitions
schemas/                JSON schema for declarative integrations
scripts/                OpenAPI export, mock service, install and CI helpers
tests/                  Python unit, integration and mock tests
workflows/              Declarative workflow packages shipped by default
archive/workflows/      Archived story packages excluded from default distributions
docs/                   Design, service and historical milestone documentation
openapi.json            Checked-in inference wire contract
openapi.app.json        Checked-in application API contract
.github/workflows/ci.yml Required checks for every pull request
```

## Documentation

Start with the [documentation index](docs/README.md), which separates current
guides, design records and historical material.

- [Security policy and vulnerability disclosure](SECURITY.md)
- [Security overview and operator hardening checklist](docs/security-overview.md)
- [End-user getting started](docs/getting-started.md)
- [Administrator guide](docs/admin-guide.md)
- [Operator guide](docs/operator-guide.md)
- [Self-hosted deployment guide](docs/deployment-guide.md)
- [Compatibility, deprecation and release notes](docs/compatibility.md)
- [Maintainer handover](docs/handover.md)
- [Support model](docs/support.md)
- [External-dependency backlog](docs/backlog/README.md)
- [Changelog](CHANGELOG.md)
- [StoryForge target architecture](docs/design/architecture.md)
- [Review cadence and maintainability review](docs/design/review-cadence.md)
- [Weekly review cycle](docs/design/weekly-review-cycle.md)
- [Deployment topologies](docs/design/deployment-topologies.md)
- [Research and open backlog archive](docs/research/README.md)
- [Organizations, roles and RBAC](docs/design/organization-rbac.md)
- [Declarative agents](docs/design/declarative-agents.md)
- [MCP server](docs/design/mcp-server.md)
- [Platform diagnostics and error history](docs/design/diagnostics.md)
- [Platform security audit service](docs/design/security-audit.md)
- [Declarative workflow packages](docs/design/declarative-workflows.md)
- [Workflow packages](workflows/README.md)
- [Workflow builder](docs/workflow-builder.md)
- [Workflow authoring guide](docs/workflow-authoring.md)
- [Workflow organization scoping](docs/design/workflow-organization-scoping.md)
- [Declarative integration catalog](docs/design/declarative-integrations.md)
- [Business operations layer design](docs/design/business-operations-layer.md)
- [Business operations decision record](docs/design/business-operations-phase0-decisions.md)
- [Platform document and reporting services](docs/design/document-reporting-services.md)
- [Unified platform calendar](docs/design/platform-calendar.md)
- [Reporting POC and acceptance evidence](docs/reports/reporting-poc-evidence.md)
- [Platform calendar interoperability verification](docs/reports/platform-calendar-interoperability-verification.md)
- [Evaluation remediation report](docs/reports/evaluation-remediation-2026-12.md)
- [Zero-paid-dependency feature opportunities](docs/reports/no-paid-dependency-feature-opportunities-2026-12.md)
- [UI](ui/README.md)
- [.NET application and CLI](dotnet/README.md)
- [Install, upgrade and roll back](docs/install-and-upgrade.md)
- [Product brand decision](docs/design/brand-decision.md)
- [Supply-chain evidence and licence policy](docs/supply-chain/README.md)
- [Licence](LICENSE)
- [Notice](NOTICE)
- [Contribution and IP terms](CONTRIBUTING.md)
- [Provenance and IP register](docs/provenance.md)
- [Coverage baseline and reporting](docs/quality/coverage.md)
- [Network security mode](docs/security-network-mode.md)
- [Python inference service](docs/inference-service.md)
- [Provider credentials](docs/design/provider-credentials.md)
- [Integration responsibility model](docs/integration-responsibility-model.md)
- [Provider acceptance requirements](docs/provider-acceptance-requirements.md)
- [Live provider and media acceptance](docs/reports/live-provider-acceptance.md)
- [UI screenshots](docs/reports/ui-screenshots.md)
- [UI icon system](docs/reports/ui-icons.md)
- [OpenAPI contract](openapi.json)
- [Application API contract](openapi.app.json)
- [CI workflow](.github/workflows/ci.yml)

Historical research notes, design proposals and the M3–M9 milestone summaries
stay under `docs/` for the record; the [documentation index](docs/README.md)
marks current guides, design records and historical material.

## Licence and IP

StoryForge is proprietary software. Copyright (c) 2026 the StoryForge repository
owner. All rights reserved. No open-source licence is granted. See
[LICENSE](LICENSE) and [NOTICE](NOTICE) for the project terms and third-party
notice. Contribution and contributor IP terms are in
[CONTRIBUTING.md](CONTRIBUTING.md). The provenance and IP register is in
[docs/provenance.md](docs/provenance.md); third-party supply-chain evidence is
in [Supply-chain evidence and licence policy](docs/supply-chain/README.md).

The owner approved the proprietary/all-rights-reserved policy and CLA-style
contribution approach on 2026-12-23. Formal legal review remains a follow-up.
These documents and the engineering inventory are not legal advice or
clearance opinions.

## Contributing

Read [CONTRIBUTING.md](CONTRIBUTING.md) for contribution and IP terms. External
contributions require a prior written agreement, and the repository is
proprietary; see [Licence and IP](#licence-and-ip).

`main` is protected. Every change lands through a pull request, and these checks
must pass: `Python tests`, `OpenAPI drift` and `C# client`. The same run also
executes `Ruff` (over `src`, `tests` and `scripts`), `Dependency audit`,
`SBOM and licence inventory`, `Python tests (Windows)`, `UI`, `Package build`
(which builds the sdist and wheel and installs the wheel into a clean
environment), `Package smoke`, `Upgrade rollback`, `Full backup acceptance`
and `Release signing smoke` jobs; they are not required checks, but a red one is
a regression. `Package smoke` includes the offline MCP gateway acceptance
scenario; the upgrade, full-backup and signing jobs build temporary real
packages on Linux and Windows with local test keys and no production secrets. The SBOM job uploads the CycloneDX SBOM and licence
inventory for the exact commit; see [supply-chain evidence](docs/supply-chain/README.md).
The `Python tests`, `C# client` and `UI` jobs also collect line coverage, check
it against the committed [coverage baseline](docs/quality/coverage.md), and
upload per-stack `coverage.json` and `summary.md` artifacts.
Relative documentation links are checked by
`python scripts/check_docs_links.py` in the `Ruff` job, and
`tests/unit/test_docs_and_compatibility.py` checks the compatibility document
against code constants. Record user-visible and contract changes in
[CHANGELOG.md](CHANGELOG.md) as described in
[docs/compatibility.md](docs/compatibility.md).
The [CI workflow](.github/workflows/ci.yml) defines the gates; the detailed
branch workflow is in the
[inference service README](docs/inference-service.md#branch-and-pull-request-workflow).

## Known limitations

- The service is intended as an internal sidecar. Authentication is opt-in: set
  `INFERENCE_AUTH_ENABLED=true` and, while the key table is empty, a one-time
  `INFERENCE_AUTH_BOOTSTRAP_TOKEN` (at least 16 characters) to seed the first
  admin key; create further scoped keys through `POST /v1/admin/keys`.
  `/v1/health` stays public; startup refuses a non-loopback bind without
  authentication, and while authentication is off a non-loopback client is
  refused. The Python runtime has no general rate limiter, so keep it behind a
  trusted network rather than exposing it directly. The .NET host applies a
  general `/api` limiter and persistent login/pairing limits; see
  [Network security mode](docs/security-network-mode.md#rate-limits-and-abuse-controls).
  The host sends `StoryForge:Inference:BearerToken` (inference/step scope) for
  steps and reads, and `StoryForge:Inference:AdminBearerToken` (admin scope,
  falling back to the bearer token) for proxied runtime admin calls. The
  `StoryForge.App web` host is one local installation. Local mode does not
  authenticate visitors and refuses to bind beyond loopback; it acts as the
  local owner and still applies organization and project roles. Network mode
  adds user login, TLS, paired devices, rate limits and additional local users,
  as described in [Network security mode](docs/security-network-mode.md).
  Organizations, roles, service identities and agents do not add cloud access
  or real-time shared editing.
  Setup steps are in the
  [inference service README](docs/inference-service.md#database-authentication-and-admin-api).
  The runtime endpoint is configurable and validated at startup: plain `http`
  is allowed only for loopback, and a remote runtime needs `https`, scoped
  bearer keys and a trusted certificate. Network mode can also expose an
  authenticated TLS audit listener for runtime audit delivery with
  `STORYFORGE__AUDIT__REMOTEURL`. The host serves its own UI; native clients
  store one user-selected host address and pin its certificate. Supported
  topologies, remote service setup, the deployment threat model and the risk
  register are in [Deployment topologies](docs/design/deployment-topologies.md),
  with repeatable steps in the [deployment guide](docs/deployment-guide.md) and
  the boundary summary in [security overview](docs/security-overview.md).
  Report vulnerabilities as described in [SECURITY.md](SECURITY.md).
- Runs execute one at a time from the durable store. A run that waits for
  approval releases the worker; there is no parallel scheduler. A local
  reliability benchmark measured 160 concurrent host requests at concurrency 4
  with 0 errors (p95 about 119 ms, p99 about 164 ms on a 16-CPU Windows host),
  a maximum of one parallel runtime step, and safe retry/resume after runtime
  faults and host restart; see
  [the reliability and load report](docs/reports/reliability-load-2026-12.md).
  These are single-host overhead numbers, not a scale promise.
- Agents do not run an autonomous loop inside the host. An external runtime
  uses an agent token with `read` and `agent` scopes to call the host API or
  MCP. Agent instructions are stored text; the host never executes them or adds
  them to step prompts. Agent approval decisions are human-only, and agent
  profile export and import are not defined in this phase.
- Business operations stay on one host with SQLite. Outbound public webhooks,
  custom roles, field-level permissions, autonomous agent loops, industry
  modules, a general rule editor, a second analytics store and agent
  business-data writes are out of scope. The two industry examples run with the
  fake adapter.
- Projects use archive and restore; there is no hard-delete route. Project
  export renders one Markdown file. Project backup covers one project at a time
  with project rows, artifacts, runs and approval data; it is not encrypted and
  does not include `app.db`, credentials, runtime state or the audit trail. It
  also omits QA reports, artifact decisions, ratings and revisions, batch
  records, run leases and diagnostics. Project backups never include business
  operations data; partial host backups include `operations.db`, and organization
  removal or `--reset-owner` purges operations data as described in the
  [business operations design](docs/design/business-operations-layer.md).
  Encrypted full-instance backups include `reporting.db` and `calendar.db`;
  partial host backups exclude both. Organization removal or `--reset-owner`
  purges calendar data as described in the
  [unified platform calendar design](docs/design/platform-calendar.md); report
  data follows the reporting backup policy.
- User connections, grants and preferences are scoped to one user. The Python runtime
  vault holds provider and connection secrets; partial host backups exclude
  `inference.db`, the vault and its key and remove connection, grant and
  project-default rows from the copied `app.db`. Project backups also exclude
  connections and grants. Use the encrypted full-instance backup for complete
  recovery, or export/import the vault with the passphrase-protected runtime
  vault CLI when moving between OS users or machines; see
  [Full-instance backup and restore](docs/install-and-upgrade.md#full-instance-backup-and-restore).
  Partial host and project backups also exclude `audit.db` and the runtime audit
  token files; the encrypted full-instance archive includes `audit.db`. Back up
  the audit trail separately with `StoryForge.App audit backup` when needed.
  The audit service runs inside the host process with its own API, tokens and
  database; its listener is loopback-only by default, with an optional
  authenticated HTTPS listener for remote runtimes. See
  [Platform security audit service](docs/design/security-audit.md).
- Release signing hooks emit a detached ECDSA P-256 archive signature and
  optional Windows Authenticode exe signature when the release owner supplies
  external secrets; unsigned local builds are marked in `SIGNING.txt`. The
  explicit `update check` CLI verifies signed release metadata and fails safely
  offline. There is no production signing certificate in the repository, no
  background update check and no automatic install. Automated WCAG 2.2 AA axe
  and keyboard checks run in Browser E2E; a manual screen-reader walkthrough and
  200% zoom check remain tracked in
  [the accessibility report](docs/reports/accessibility-verification.md).
- The production package needs an image, speech, music and effect engine, plus
  ffmpeg for `timeline.render`. Shipped definitions and adapters cover real
  image (OpenAI, Together), speech (Kokoro, Deepgram Aura 2) and music
  (ACE-Step) engines, while deterministic fake engines implement the same
  contracts for every modality and run the automated suites. Live runs against
  real engines are not part of the automated suites. Real effect and generative
  video engines are not implemented: sound effects and video use deterministic
  fakes, and `timeline.render` assembles stills and audio into an MP4 with
  ffmpeg.
- For `format: json`, workflow text steps send the declared output model as a
  `json_schema` response format. If the provider rejects the schema shape, the
  runtime retries once without the schema and parses one JSON object from the
  response text. Providers without JSON Schema support do not get schema
  enforcement.
- Inference-time model loading is off by default (`auto_load_models` in
  `/v1/admin/config`), and the service never downloads weights for a request.
