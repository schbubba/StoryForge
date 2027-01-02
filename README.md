# CronusFlow

A StrangeWave project

CronusFlow is a self-hosted platform for business operations and governed
AI-assisted work. It gives an organization one place to run day-to-day
operations, plan with shared calendars and resources, produce reports and
documents, and automate repeatable work with reviewed workflows.

The platform brings together organization-scoped operations, typed records,
work items, queues, commitments, rules and triggers; projects, deliverables,
artifacts, review gates and QA; reporting and document generation; calendar,
email, webhooks and read-only database queries; and portable workflow packages
with an in-app builder. The default distribution ships
five general workflow packages, and the builder can publish organization-scoped
versions.
Organizations stay isolated with built-in roles, optional hierarchy grouping,
organization structure, workforce, governance and templates, service identities,
agents and an append-only audit trail.

Model inference runs through a separate Python service with provider-neutral
contracts, so a workflow can use a deterministic mock harness
(`scripts/serve_mock_inference.py`), Anthropic, a hosted OpenAI-compatible API
or a local model server without changing the package. A .NET host owns state,
the application API and the React web UI; Network mode adds TLS, sign-in,
paired devices, OAuth for MCP and scoped API tokens, and a Capacitor connect
shell pairs a mobile device with a host.

**Status:** the platform runs on one self-hosted host. Business operations,
projects, reporting, calendar, email, webhooks, read-only databases,
organization hierarchy and structure, workforce, governance and templates and
governed workflow execution are implemented on `main`. The hosted control-plane
foundation and hosted-identity routes are implemented behind explicit options
in Network mode; hosted traffic, billing and pooled routes remain disabled.
Automated suites use
fake providers, local fake SMTP/IMAP servers and fake webhook receivers. Live
Google Calendar, Gmail/Microsoft Graph, live external PostgreSQL/SQL Server
database acceptance, external provider/media acceptance and production signing
are not recorded; see the [external-dependency backlog](docs/backlog/README.md)
for remaining external acceptance.

## What it does

- **Business operations:** a distinct `CronusFlow.Operations` module with its
  own `operations.db` covers organization-scoped operations, versioned
  definitions, typed records, commitments with risk and breach, teams, queues,
  work items, dependencies, standalone human decisions, timelines and related
  links. Rules and triggers run on business events and timers with retries and
  visible failures; report generation rules use one `report.generate` action
  through a durable outbox. Organization time zones, calendars, resources,
  availability and reservations support planning. Integration connections,
  host-owned inbound endpoints, verification adapters and an action outbox
  support inbound events and notifications, with unknown outcomes raised as
  human exceptions. Operations also provides home attention counts, saved views,
  bounded JSON/CSV exports with mandatory audit, accessible summary reports and
  generic operations MCP tools.
- **Projects, uploads and deliverables:** each project belongs to one
  organization and supports archive and restore, file uploads as artifact
  references for run inputs, project connection grants and defaults, a
  declared-deliverables view built from run outputs, date-only project
  checkpoints and one optional target date per declared workflow output
  (including before the first run). Project dated writes use durable
  `Idempotency-Key` replay/conflict handling and ETag concurrency; the calendar
  remains a separate read-only consumer. Project members and project ownership
  transfer are available through the API; Owners and Administrators assign
  service-identity project roles on the Organizations page. Project backup and
  restore are available from the CLI.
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
  management, hierarchy controls, agents and links to the organization
  structure, workforce, AI workforce, positions and governance pages. The
  workforce section navigation also links to templates. Non-owner members can
  leave an organization after they transfer organization and project ownership.
  Project and work resources are isolated to the active organization, and
  authenticated resource calls check both role permissions and credential
  scopes.
- **Organization hierarchy:** organizations can have one optional parent to
  form a single-parent tree for grouping and navigation. The link is metadata
  only: it does not inherit roles, membership, ownership, credentials or data
  access, and each organization remains its own tenant boundary. Parents and
  children must be active, `org_local` has no parent, a root-to-leaf path holds
  at most 8 organizations, and removal is refused while direct children exist.
  Owners and Administrators set, move or clear a parent; all members can read
  direct parent and child summaries. The Organizations page shows the hierarchy
  and the active-organization selector groups visible organizations by it. The
  documentation index links the organization hierarchy design record.
- **Organization structure:** internal organization units form a single-parent
  tree with effective-dated history; separate-organization relationships are
  explicit records that never grant cross-organization access. The Structure
  page covers unit creation, edits, moves, archiving, history and relationships.
  `organization.db` stores these records; full-instance backups include them and
  `--reset-owner` purges them.
- **Workforce and AI workforce:** `workforce.db` stores human members with
  engagements, contact points, optional login links, end actions and an option
  to show ended members; job definitions and versions, positions, vacancies,
  assignments, reporting relationships and the reporting chart; and AI agent
  definitions, workforce agents, capabilities, service bindings, lifecycle
  events and assignments. `CronusFlow.App workforce bridge` previews, applies or
  reverts bridging security members and agents into `workforce.db`: apply
  creates missing records and skips existing ones, and revert removes
  unreferenced created rows. The bridge never changes security state. Workforce
  records never grant CronusFlow permissions.
- **Governance and templates:** organizational roles, responsibilities,
  approval authorities and assignments describe accountability only and do not
  grant CronusFlow permissions. Organization templates keep immutable versions,
  adoptions and update proposals with previewed diffs. Governance and Templates
  pages manage these records within `organization.db`.
- **Agents:** an organization agent links one to one to a service identity and
  stores a declarative profile with immutable Markdown instruction revisions and
  SHA-256 hashes. Owners and Administrators manage agents in the Organizations
  page (`organization.agents.read` and `organization.agents.manage`): create,
  update, rotate tokens, disable, enable and revoke. Agent tokens carry only
  `read` and `agent`. Under project roles they can read project data and
  artifacts and execute workflows; they cannot approve, export, manage the
  installation, create or change projects, uploads or QA data, or directly
  write artifacts. They can still produce artifacts through authorized workflow
  execution. An external runtime reads its own profile with
  `GET /api/agents/me` and uses the host API or MCP to read and execute. The host
  does not run an autonomous agent loop; agent instructions are stored text and
  are never executed or added to step prompts. Agent tokens can start runs,
  create and cancel batches, and start draft tests when the linked service
  identity has `workflow.execute` on the project and the workflow or draft is
  available in that organization. All three paths record the agent, snapshot
  name, revision and hash when the caller is that agent; human and plain service
  identity calls make no agent attribution.
- **Platform calendar:** `CronusFlow.Calendar` owns the separate `calendar.db`
  store for native calendars, events, occurrence exceptions, participants,
  reminders, publication feeds and sync state. The host exposes human-only
  native calendar and event routes with `calendar.read`, `calendar.write` and
  `calendar.manage`, including recurrence exceptions, idempotent writes, version
  checks, private-event busy projection, authenticated `.ics` export,
  read-only capability-URL subscription feeds and the day/week/month/agenda
  Calendar page. Operational overlays are opt-in, read-only and deep-link to
  the owning module; they cover the existing operational sources plus project
  checkpoints, deliverable target dates, approval deadlines and report schedule
  occurrences. Optional Google Calendar OAuth and sync use only an app-created
  secondary calendar and store credentials in the managed runtime vault; the
  connection is disabled by default, and live Google acceptance is not recorded.
  The host depends on calendar and calendar depends on core; operations,
  conductor and reporting do not reference calendar.
- **Document and reporting services:** `CronusFlow.Reporting` provides
  organization- and project-scoped report definitions and immutable published
  templates, allowlisted data providers, durable generation jobs with bounded
  snapshots and lineage, XLSX/DOCX/PDF renderers, a reporting audit outbox,
  organization document storage, the Reporting workspace and the project
  Reports section. Reports can be generated on demand, on an Operations time
  schedule, from an Operations business-event rule, or from a workflow
  `report.generate` step. Trigger submissions use a durable outbox and record
  trigger provenance, pinned report/template/format, recorded human authority
  and retention in the generation job; workflow-triggered reports use the
  active human run initiator. Trigger history in the Reporting workspace and
  project Reports sections shows source, state, attempts, safe errors and
  retention. External delivery is not built.
- **Email workflow:** project-scoped plain-text drafts have immutable versions
  and content hashes. A different active human with `email.send` must approve
  each version before send; the draft creator or editor cannot approve their
  own version, edits invalidate pending approval, and approval expires after 24
  hours. A durable send outbox retries pre-handoff failures, records provider
  and RFC message ids plus a sent marker, and opens human exceptions for unknown
  outcomes; after handoff, ambiguous results are never replayed automatically.
  The bounded local SMTP/IMAP adapter uses an operator `host:port` allowlist
  with mandatory TLS (465/993 implicit TLS or 587/143 STARTTLS), AUTH LOGIN,
  recipient and size limits, bounded IMAP fetch with size and attachment
  preflight, and sent-marker loop suppression. Optional Gmail API and delegated
  Microsoft Graph/Outlook providers are disabled by default, use OAuth
  authorization code with PKCE through the existing single-use state store,
  send only after the same human approval, and keep tokens in the vault.
  Inbound polling is disabled by default; host-mediated inbound bindings enforce
  sender allowlists, sender-authentication quarantine, message dedupe and
  self-sent suppression, review/release controls, safe mapping and workflow
  triggers through the host run boundary. Verification opens and closes
  provider connections without sending a message. Drafts, sends, exceptions
  and inbound metadata have bounded retention; secrets stay only in the
  managed vault. Workflows and automation can create drafts only through the
  host boundary and never receive mail credentials.
- **Webhooks:** organization-scoped outbound subscriptions deliver selected
  events from a closed v1 catalogue (workflow run events and allowlisted
  Operations business events) to public HTTPS destinations. Each attempt
  re-resolves and pins a public address, validates TLS and signs the delivery;
  deliveries retry with bounded backoff, keep history with status codes only
  and open human exceptions for unknown outcomes. Inbound endpoints verify HMAC
  signatures, timestamps and event ids, enforce rate and body limits,
  deduplicate receipts, map a closed input schema into validated workflow inputs
  and start runs through the host boundary. Secrets live only in the managed
  vault. The Webhooks management page covers subscriptions, inbound endpoints,
  secret rotation, delivery history, retries and inbound trigger history.
- **Read-only database queries:** organization-scoped read-only database
  connection metadata, saved-query metadata and immutable versions, destination
  policy and write-only vault references are available through the host API.
  The SQLite adapter verifies connections, discovers bounded allowlisted schema,
  runs human-only bounded test previews and enforces read-only execution,
  relation/function allowlists and parameter limits through a mandatory
  authorizer. Optional read-only PostgreSQL (Npgsql + PgSqlParser) and SQL Server
  (Microsoft.Data.SqlClient + ScriptDom) adapters provide the same verify,
  schema discovery and bounded execution paths over operator-approved pinned
  destinations with mandatory TLS certificate validation, read-only
  sessions/roles and parser-backed SQL policy; catalog checks reject views at
  execution. Network adapters fail closed until an operator configures an
  approved target and a user stores a vault password. Workflow packages can run
  saved queries with the `database.query` host step, and active
  reporting-enabled saved queries appear as pinned reporting data providers in
  catalogs, previews and generations. Real-server PostgreSQL/SQL Server
  integration checks are opt-in, passed locally on 2026-12-28 against
  PostgreSQL 16.16 and SQL Server 2022 containers with trusted TLS, and skip
  without operator-supplied servers; live external database acceptance is not
  claimed. There is no generic SQL
  route or `/databases` UI.
- **User connections and preferences:** a user can add inference or media
  connections with non-secret metadata and a write-only credential in the
  runtime vault, verify them, grant allowed operations to projects and select a
  project default for each service kind. Installation defaults stay read-only.
  Safe preferences cover locale, timezone, theme and default provider, model
  and reviewer.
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
  SVG sanitize, media generation and timeline build/render, packaging, report
  generation, host-mediated read-only database queries and human approval. The [Current capabilities](#current-capabilities)
  table and `workflow types` list the full catalog.
- **Durable runs, recovery and batches:** run, step, event and approval records
  live in `<data>/runs.db`. A run can pause for approval, resume after a
  restart, cancel, retry a failed step or retry before its first step. A lease
  prevents two hosts from running the same run, and the host resumes queued or
  interrupted runs on start and once a minute. Batches queue several runs and
  run them one at a time. `workflow run --out <dir>` writes each step output and
  a `run.json` with the provider, model and request id of every step.
- **Run attribution and approvals:** approvals pause a run and can ask for
  changes; the host re-runs the earlier step in the same approval set for a new
  round. A workflow can declare a relative due time for an approval gate. The
  host records the due instant, display time zone and overdue state per pending
  round; a due time is display metadata only and never auto-rejects or expires a
  run. Each run records a human or service identity, and a run started by an
  agent records the agent id, display-name snapshot, instruction revision and
  instruction SHA-256 at creation. Run detail shows these values and can open
  the historical instruction revision.
- **Provider and model management:** the Python service owns provider and media
  configuration and the encrypted runtime vault. It discovers models, reports
  capability and locality, enables an inference provider only after its
  endpoint passes a response-validated 24-hour connection test, and can load
  or unload models. Provider and media adapters use a declarative integration
  catalog with 11 inference and 10 media definitions and a deterministic mock
  harness. Settings provider controls apply to inference providers; media
  integration credentials use the runtime admin integration endpoints.
- **Settings and operations:** the host manages host settings, TLS certificate
  generation and PEM import with CA download, host backups, diagnostics bundles,
  queryable errors and warnings with fingerprints and run/step links, API tokens
  with scopes and one-time reveal, device pairing and revoke, owner password
  change, and an explicit local owner security reset (`--reset-owner`).
- **Web UI and mobile shell:** the React single-page app covers the workflow
  catalog, workflow builder, projects, artifacts, runs, approvals (workflow
  approvals with due metadata and standalone operations decisions in separate
  sections), batches, organizations (onboarding checklist, profile, lifecycle,
  members, invitations, ownership, service identities, agents, hierarchy,
  structure, human and AI workforce, positions, governance and templates),
  business operations (home/today attention counts, operations with fields,
  links and timeline, work items, queues, rules and failures, calendars,
  resources and reservations, integrations, reports and saved views, and
  read-only definitions with explicit sample import), the Calendar page with
  sharing, sync and opt-in dated overlays, the Email page for connections,
  drafts, approvals, sends, exceptions and inbound bindings/receipts/triggers,
  the Reporting workspace with trigger history and project Reports section, the
  Webhooks page, and settings. A Capacitor connect shell pairs a mobile device
  with a host, verifies its identity and pins the certificate fingerprint before
  loading the same UI. Human users can switch the active organization from the
  header.
- **Application API and MCP gateway:** the `web` host serves organizations and
  their structure, workforce, governance and templates, projects, workflows,
  the workflow builder, runs, batches, artifacts, QA, revisions, exports,
  connections, preferences, settings, diagnostics, audit,
  approval decisions, platform calendar routes, reporting routes, email routes,
  webhook routes and database connection routes. Local mode is loopback-only and
  acts as the local owner; Network mode adds TLS, user login, sessions, CSRF
  checks, persistent login and pairing limits, a general `/api` rate limiter,
  paired devices and OAuth 2.1/PKCE. The MCP gateway is available over stdio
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
  it, and the CLI also backs up and restores it. Mandatory mutations fail closed
  with 503 when the audit store is unavailable; operational reads and
  best-effort events have documented limits. Coverage includes agent lifecycle
  and run attribution, artifact review/revision, QA decisions, upload/export,
  batch lifecycle, connection/grants, provider/model lifecycle, backups,
  email, webhooks and diagnostics. Diagnostics collect error and warning
  occurrences and fingerprinted groups without exposing secrets or filesystem
  paths.

## Architecture

CronusFlow has three main layers: clients, a .NET host that owns state and the
application API, and a Python service that runs model calls, media engines and
workflow step handlers.

```text
Clients
    Desktop browser / Capacitor shell     same-origin HTTP + SSE
    API clients / automation              HTTP + bearer token
    CLI                                   console commands
                 │
                 ▼
CronusFlow.App (.NET 8 host)
    ├── web host                  /api, SSE to browsers, static UI, auth, TLS
    ├── CLI commands              workflow, project, workforce, platform, diagnostics, audit, backup, update
    ├── CronusFlow.Conductor      package discovery, validation, run order
    ├── CronusFlow.Core           workflow contracts, projects, artifacts
    ├── CronusFlow.Data           shared EF Core foundation, scope guards, migrations
    ├── CronusFlow.Organization   organization registry, structure, governance and templates
    ├── CronusFlow.Workforce      workforce members, AI agents, jobs and positions
    ├── CronusFlow.Operations     operations, rules, resources and integrations
    ├── CronusFlow.Databases      read-only database metadata and SQLite execution
    ├── CronusFlow.Reporting      report definitions, jobs, snapshots and renderers
    ├── CronusFlow.Calendar       calendars, events, feeds, sync and idempotency
    ├── CronusFlow.Email          email connections, drafts, approvals and sends
    ├── CronusFlow.Webhooks       subscriptions, deliveries, inbound endpoints and triggers
    ├── CronusFlow.Platform       hosted control plane, accounts, operators and audit
    ├── CronusFlow.Identity       hosted OIDC, sessions, membership, tenant and support services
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
    ├── email.db                  email drafts, approvals, sends and exceptions
    ├── webhooks.db               webhook subscriptions, deliveries, receipts and triggers
    ├── databases.db              read-only database connection metadata and saved queries
    ├── organization.db           organization registry, structure, governance and templates
    ├── workforce.db              workforce members, AI agents, jobs, positions and assignments
    ├── platform.db               hosted control plane (separate hosted data directory only)
    ├── audit.db                  append-only hash-chained security audit trail
    └── workflows/ (input)        portable packages loaded by the host
```

- **Clients:** The React web client (`ui/`) is a single-page app served by the
  `web` host at the same origin. It covers the workflow catalog and builder,
  projects (uploads, deliverables, connection grants, QA review and export), the
  artifact browser, runs and agent attribution, approvals, batches,
  organizations (onboarding checklist, profile, lifecycle, hierarchy, structure,
  members, invitations, ownership, service identities, agents, human and AI
  workforce, positions, governance and templates), business operations, the
  Calendar page, the Email page, Reporting, Webhooks and settings, and uses
  generated types from `openapi.app.json`. Human users can switch the active
  organization from the header, whose selector groups visible organizations by
  hierarchy. The Capacitor connect shell pairs a mobile device with a host
  before it loads the same UI. The CLI exposes the `workflow`, `project`,
  `workforce`, `platform`, `diagnostics`, `audit`, `backup`, `update` and `web` commands.
  API tokens let scripts and automation call the host API with scopes.
- **Host:** `CronusFlow.App` is the .NET 8 console host and composition root.
  `web` uses ASP.NET Core Kestrel to serve `/api` and the built UI, and it
  streams run events to browsers over SSE. Local mode is loopback-only and acts
  as the local owner; Network mode adds TLS, user login, sessions, CSRF checks
  and device pairing. Authenticated requests act for one human user, service
  identity or agent; resource calls enforce role permissions and credential
  scopes. Organization agents link to service identities and store immutable
  instruction revisions. Installation settings, provider credentials and audit
  access belong only to the installation owner.
- **Workflow engine:** `CronusFlow.Conductor` discovers and validates packages,
  stores runs, orders steps and handles approvals, retries, leases and restart
  recovery. `CronusFlow.Core` holds reusable platform primitives, workflow
  contracts, project and artifact models and the artifact graph. The host
  depends on the conductor; the conductor depends on core; core does not
  reference the conductor or the host.
- **Operations module:** `CronusFlow.Operations` owns the separate
  `operations.db` store, rules and triggers, calendars and risk, resources and
  reservations, integrations and saved views. The host depends on operations
  and operations depends on core; the conductor does not reference operations.
  Operations requests workflow runs through host services; it does not run
  workflow steps or store artifact bytes.
- **Organization and workforce modules:** `CronusFlow.Organization` owns
  `organization.db` for the registry, internal units and relationships,
  governance records and organization templates. `CronusFlow.Workforce` owns
  `workforce.db` for human members, AI workforce records, jobs, positions,
  assignments, reporting lines and bridge records. Both delegate persistence to
  sibling `.Data` projects. Workforce records reference security identities by
  logical ID; organizational records never grant CronusFlow permissions. See the
  [.NET application README](dotnet/README.md).
- **Hosted control plane and identity foundation:** `CronusFlow.Platform`
  stores accounts, platform operators and roles, provisioning and lifecycle
  jobs, ownership transfers and platform audit in a separate `platform.db`
  under an explicit hosted data directory. `CronusFlow.Identity` provides
  hosted OIDC services, membership and invitations, tenant resolution, hosted
  credentials and support sessions. The Network-mode host composes
  `/api/auth/hosted/*` routes only when `CronusFlow:HostedIdentity:Enabled` is
  true; hosted cookies and `hosted-sessions.db` are separate from self-hosted
  auth and data. Hosted traffic, billing and pooled routes remain disabled.
  See the [documentation index](docs/README.md) for the control-plane runbook,
  the hosted issue map and the acceptance evidence.
- **Data and persistence modules:** `CronusFlow.Data` holds shared EF Core
  options, fail-closed organization and project scope guards and the migration
  coordinator. Each domain module keeps its contracts and rules free of EF Core
  and delegates persistence to a sibling `.Data` project (`Operations.Data`,
  `Reporting.Data`, `Calendar.Data`, `Email.Data`, `Webhooks.Data`,
  `Databases.Data`, `Organization.Data` and `Workforce.Data`).
  `CronusFlow.Databases` owns read-only database metadata,
  SQLite execution and the optional PostgreSQL and SQL Server adapters. An
  optional PostgreSQL EF Core provider lives in isolated
  `CronusFlow.Data.PostgreSql` and `CronusFlow.Databases.Data.PostgreSql`
  projects and is not referenced by the default SQLite host; its opt-in tests
  require an operator-supplied PostgreSQL server and remain unverified in the
  latest pass. No hosted or multi-host PostgreSQL use is claimed.
- **Python inference service:** The FastAPI service owns provider
  communication, inference execution, media generation and workflow step
  handlers. It has no project or operational state. It runs as a separate process;
  the host reaches it at one validated endpoint that defaults to loopback and
  can point to a remote HTTPS runtime with a bearer key.
  `InferencePlatform.Contracts` defines the provider-neutral contracts;
  `InferencePlatform.Client` wraps the generated Kiota client and supports
  streaming inference over SSE. The host calls the service over HTTP or HTTPS
  for workflow steps and provider settings.
- **Storage:** Under `<data>`, `runs.db` holds projects (with their
  organization), date-only project checkpoints, deliverable target dates,
  approval rounds and deadlines, project subresource idempotency, runs (with
  attribution), steps, events, artifacts, artifact versions and lineage,
  approvals, batches, QA reports and reviews, artifact revisions, decisions and
  ratings; `app.db` holds users, organizations and their optional hierarchy
  links, role assignments, invitations,
  active-organization selections, service identities, organization agents and
  their instruction revisions, the owner account, sessions, pairing codes,
  OAuth MCP state, API tokens, preferences, connection metadata and project
  grants; `audit.db` is the separate append-only, hash-chained security audit
  store; `operations.db` holds operations, versioned operation and record
  definitions, typed records, parties, commitments, teams, queues, work items,
  work item events and decisions, operation links, operational timeline,
  business events, rules and triggers, rule runs, report rule outbox,
  calendars, commitment risk policies and breaches, resource types, resources,
  reservation sets and reservations, integration connections and grants,
  inbound endpoints and receipts, action outbox and exceptions, and saved views;
  `calendar.db` holds platform calendars, events, occurrence exceptions,
  participants, reminders, feeds, connections, sync bindings, mappings,
  conflicts and outbox; `reporting.db` holds report definitions, templates,
  generation jobs, trigger provenance, snapshots, source references and audit
  outbox; `email.db` holds email connections, drafts, immutable versions,
  approvals, send outbox and exceptions; `webhooks.db` holds webhook
  subscriptions, inbound endpoints, events, deliveries, exceptions, receipts,
  trigger jobs and management idempotency; `databases.db` holds read-only
  database connection metadata and saved queries; `organization.db` holds the
  organization registry (display/legal profile, kind, status, timezone and
  default locale), structure units, relationships, governance records,
  templates and its security-store sync outbox; `workforce.db` holds human
  members, engagements, contacts, AI workforce records, jobs, positions,
  assignments, reporting lines and bridge records; `CronusFlow.App verify
  organization` checks registry parity and pending sync items with attempt and
  last-error details, and `CronusFlow.App workforce bridge` bridges security
  members and agents into `workforce.db`; `rate-limits.db` holds persistent
  login and pairing counters. Project artifact files, organization report
  documents and package snapshots live under `<data>/projects/<projectId>/`.
  The Python service keeps runtime configuration and verification state in
  `inference.db` and credentials in a managed vault.
- **Packages:** `workflows/` holds portable installation packages shared with
  every active organization. They describe process and data contracts, contain
  no executable code and are not tied to a provider. Organization packages
  published through the builder live under
  `<data>/workflows/<organizationId>/`, and builder drafts are
  organization-scoped under
  `<data>/workflow-builder/organizations/<organizationId>/drafts/`. Legacy
  drafts migrate to `org_local` on host start. Host backups include both
  directories and exclude builder `tmp` directories.

User-facing workflow authoring, validation, versioning and execution in the
app are described by the workflow builder and workflow authoring guides in the
documentation index. MCP server support is an optional stdio gateway in the
Python runtime, started with `python -m inference.mcp`. It exposes workflow
discovery, project and run tools, confirmed run start and cancel, bounded
artifact content, and generic operations read tools plus confirmed work-item
and reservation writes through host `/api` routes only. A linked agent token
can use the read tools plus confirmed `start_run` and `cancel_run` under its
`agent` scope; operations tools follow host RBAC and token scopes. In Network
mode the host also serves Streamable HTTP at `/mcp` with OAuth 2.1/PKCE,
consent, audience-bound MCP tokens, per-request `/api` delegation and a
loopback-only adapter bridge. Setup, client configuration, OAuth clients,
service-identity scopes and security limits are in the documentation index.
Detailed command and storage documentation is in the
[.NET application README](dotnet/README.md). The web client is described in the
[UI README](ui/README.md); provider adapters, the wire contract and the
inference API are in `docs/inference-service.md`.

## Current capabilities

| Area | What is available |
|---|---|
| Packages and catalog | Five shipped installation packages; organization packages and drafts; installation or organization scope labels; `workflow types`, `list`, `validate`, `run`, `runs`, `approve`, `cancel`, `batch`, `artifacts`; content-hash package snapshots per run |
| Step types | Built-in catalog: `text.generate`, `plan.generate`, `text.review`, `text.validate`, `foreach.generate`, `template.render`, `foreach.apply`, `data.select`, `data.collect`, `data.merge`, `timeline.build`, `svg.sanitize`, `evaluate`, `media.generate`, `timeline.render`, `bundle.package`, `export.package`, `human.approval`, `report.generate` and `database.query` |
| Workflow builder | Templates; create, copy or import drafts; edit profile, capabilities, models, typed inputs and outputs, steps, dependencies, conditions and order; validate, export, delete and draft-test; publish and inspect versions; organization-scoped packages and drafts under `<data>/workflow-builder/organizations/<organizationId>/drafts/` |
| Runs and recovery | Durable `runs.db` store; ordered steps with attempts, diagnostics, outputs and request IDs; SSE events; approval pause, change-request rounds, decisions, optional due metadata and server-computed overdue display; evaluate retries; retry step, retry run, resume and cancel; leases and restart recovery; `--out` run records and `run.json`; agent attribution on single, batch and draft test runs when the caller is an agent token |
| Batches | CLI and API/UI multi-run batches with per-item status, failure isolation, child-run links, cancel for queued children, and `batch.json` counters and report; agent tokens can create and cancel batches under `workflow.execute` |
| Projects and deliverables | Organization-owned projects; archive and restore with active-run conflict; project members, roles and ownership transfer via API; service-identity project roles on the Organizations page; uploads as artifact references and run-input handoff; project connection grants and defaults; deliverables with produced versions and optional owner-managed target dates; date-only project checkpoints with owner UI, durable idempotency and ETag writes; Markdown export with review gate and lineage; project backup and restore CLI |
| Artifacts, review and QA | Content-addressed immutable artifact families and versions with lineage and byte-range content; text, JSON, image, audio and video preview; deterministic diff; approve/reject decisions, 1–5 ratings, revision request and accept/reject/rollback; QA reports, model judgments, status and gate, calibration and reviews; export gate |
| Organizations and access | Default `org_local`; create, switch, disable, enable and remove organizations; onboarding checklist, lifecycle confirmations, recovery and leave actions; members, invitations and ownership transfer; local users; built-in organization and project roles; service identities with `read`, `run` and `approve` scopes, roles, rotation and revocation, managed in the Organizations page and API; optional metadata-only parent/child organization hierarchy with direct parent/child summaries, Organizations page hierarchy controls, selector grouping, human-only parent changes with audit, maximum path depth 8 and removal blocked while direct children exist; human-only gates; active-organization isolation; authenticated resource calls check RBAC permissions and credential scopes |
| Organization structure, workforce and governance | Organization units, relationships, governance and templates in `organization.db`; human members, AI workforce agents, jobs, positions, assignments, reporting and bridge records in `workforce.db`; six organization pages; `workforce bridge`; records never grant CronusFlow permissions; full-instance backups include both stores and owner reset purges them. See [.NET README](dotnet/README.md) and [UI README](ui/README.md) |
| Hosted control plane and identity foundation | `platform.db` control plane for accounts, platform operators and roles, provisioning/lifecycle jobs, ownership transfers and audit; `CronusFlow.Identity` OIDC services, sessions, memberships, invitations, tenant resolution, hosted credentials and support sessions; opt-in Network-mode `/api/auth/hosted/*` routes and minimal hosted login/consent UI; disabled by default, with hosted traffic, billing and pooled routes still disabled. See the [documentation index](docs/README.md) for runbook and acceptance evidence |
| Business operations: operations and work | Organization-scoped operations; versioned operation and record definitions; typed records; commitments; teams; queues; work items with assignment, transitions, dependencies and completion criteria; standalone human-only decisions; timelines and related links; today and overdue views; workflow run request outbox, observation and evidence links; operation permissions; separate `operations.db` in host backups and `--reset-owner`; organization removal purges its operations data |
| Business operations: rules, time and resources | Business events; closed rules and triggers with automation identity, retries, failure visibility and exception work items; single-action `report.generate` rules with durable outbox; organization time zone, calendars, commitment risk and breach views; resource types, resources, availability, reservation holds/confirm/move/cancel/fulfill/no-show and conflict detection |
| Business operations: integrations, UI and reports | Connection grants and vault references; host-owned inbound endpoints with adapter verification, rate limits, replay and dedupe; action outbox and human exceptions for unknown outcomes; full operations UI with home attention counts, expanded approvals, related links, saved views, accessible summary reports and bounded JSON/CSV exports with audit; generic operations MCP tools; backup, restore, migration and hardening proof |
| Document and reporting services | Organization- and project-scoped report definitions and immutable published templates; allowlisted project and Operations data providers; preview; durable generation jobs with bounded snapshots, idempotency, leases, cancellation, refresh, regenerate, lineage and audit outbox; XLSX, DOCX and PDF renderers with isolated PDF worker; organization documents, reporting UI and project Reports section; on-demand, Operations-schedule, Operations-event and workflow-step generation with durable trigger provenance; trigger history with source, recorded human authority, state, attempts, safe errors and retention; full-instance backup/restore; local delivery only, with no external delivery |
| Email workflow | Project-scoped plain-text drafts and immutable versions with content hashes; human-only approval by a different active human; 24-hour approval expiry; durable send outbox with pre-handoff retries, sent markers, provider/RFC IDs and unknown-outcome exceptions with human resolution; bounded local SMTP/IMAP adapter with operator `host:port` allowlist, mandatory TLS on 465/993 implicit or 587/143 STARTTLS, AUTH LOGIN, recipient and size limits, IMAP size/attachment preflight, cursor resumption and sent-marker loop suppression; optional disabled-by-default Gmail API and delegated Microsoft Graph/Outlook OAuth providers; disabled-by-default inbound polling with bindings, allowlist and sender-authentication quarantine, dedupe, self-sent suppression, review/release, safe mapping and host-boundary workflow triggers; vault-only credentials; retention cleanup; Email page for connections, drafts, approvals, sends, exceptions and inbound review |
| Webhooks | Organization-scoped outbound subscriptions with explicit closed-catalogue event types, public HTTPS-only destinations, fresh DNS and public-address pinning, TLS validation, HMAC signatures and vault-only secrets; lease-based signed delivery with bounded retries/backoff, status-code-only history, failed-only retry and unknown-outcome exceptions; host-owned inbound endpoints with HMAC, timestamp and replay checks, body and rate limits, receipt dedupe, closed input mapping and workflow-start trigger jobs; inbound receipt and trigger history with failed-only retry; Webhooks management page |
| Platform calendar | Separate `calendar.db` with additive migrations through version 3 for calendars, events, occurrence exceptions, participants, reminders, feeds, connections, sync bindings/mappings/conflicts/outbox; organization-scoped single-writer transactions, retention windows, purge and full-instance backup/restore; human-only calendar and event API and Calendar page with day/week/month/agenda views; opt-in read-only operational overlays for operations sources, project checkpoints, deliverable targets, approval deadlines and report schedules; DAILY/WEEKLY recurrence, occurrence exceptions, idempotency, ETag/`If-Match`, private-event busy projection, authenticated `.ics` export and capability-URL subscription feeds; optional Google Calendar OAuth and outbound/two-way sync through the managed runtime vault, disabled by default; live Google OAuth and sync not yet verified |
| Read-only database queries | Organization-scoped read-only database connection metadata, saved-query metadata and immutable versions, destination policy and write-only vault references through the host API; read-only SQLite adapter with bounded verify/schema/test preview, mandatory authorizer and parameter/row/byte/timeout limits; optional read-only PostgreSQL and SQL Server network adapters with pinned TLS destinations, parser-backed SQL policy, read-only sessions/roles, bounded schema/query execution and catalog checks rejecting views; host-mediated `database.query` workflow step and pinned database reporting data providers; no generic SQL route or `/databases` UI; SQL Server production licensing is a customer cost and the SNI runtime package has an owner-approved narrow licence exception |
| Agents | Organization profiles linked one to one to a service identity; immutable instruction revisions and hashes; management API and Organizations Agents UI; create, update, rotate, disable, enable and revoke (no hard delete); tokens with only `read` and `agent`; project-only roles allowed; can start runs, batches and draft tests under `workflow.execute`; cannot approve, export, manage the installation, or directly write project data or artifacts, but workflow runs can produce artifacts; `GET /api/agents/me`; run attribution with id, name snapshot, revision and SHA-256 recorded when the caller is an agent token; historical revision route with unavailable state after reset; approvals human-only |
| Web UI and mobile shell | Catalog, workflow builder, projects, artifacts, runs, approvals, batches, organizations with hierarchy, structure, workforce, governance and template pages, business operations pages, Calendar page with sharing, sync and opt-in dated overlays, Email page, Reporting workspace with trigger history and project Reports section, Webhooks page, and settings; header organization selector with hierarchy grouping; generated OpenAPI types; Capacitor connect shell with QR pairing, one-time code, host check and certificate pinning |
| Application API and CLI | `openapi.app.json` API including organizations and their hierarchy, structure, workforce, governance and templates, operations, calendar, reporting, email, webhooks, database connections, saved views, exports, integrations, rules and reservations; local loopback owner mode or Network TLS, login, sessions, CSRF, general and persistent login rate limits, devices and OAuth; CLI commands for workflows, project backup/restore, workforce bridge, diagnostics, audit, encrypted full-instance backup/restore, verified update check and web (`--reset-owner`) |
| Settings and operations | Host settings with restart status; inference provider enable/disable, endpoints, credentials, verification and model load/unload; user connections and preferences; TLS generate/import/CA download; partial host backups, encrypted full-instance backups with schedule/retention/status, diagnostics bundles; queryable error and warning occurrences and fingerprints; password change; API tokens; devices and pairing. Media integration credentials use the runtime admin integration endpoints |
| Security audit | Separate hash-chained `audit.db` and `/v1` API (loopback default, optional authenticated HTTPS listener for remote runtimes); host and Python producers; scoped query, export, integrity and purge; verified audit backup and restore; audit excluded from partial host and project backups and included inside encrypted full-instance backups |
| MCP gateway | Optional stdio gateway (`python -m inference.mcp`) and Network-mode Streamable HTTP `/mcp` with OAuth 2.1/PKCE and per-request API delegation; host `/api`, RBAC and audit stay authoritative; no database, catalog, execution engine or approval tools |
| MCP surface | Workflow, project, run and artifact tools (`list_workflows`, `get_workflow`, `list_projects`, `get_project`, `list_runs`, `get_run`, `create_project`, `start_run`, `cancel_run`, `list_run_artifacts`, `get_artifact`); generic operations read tools (`list_operations`, `get_operation`, `list_work_items`, `get_work_item`, `list_queues`, `get_queue`, `list_calendars`, `get_resource_availability`, `list_events`) and confirmed writes (`create_work_item`, `update_work_item`, `request_reservation`); workflow, project, run and run-artifact resources; `run_workflow` prompt; the catalog lists the full surface and does not grant every tool to every identity (host RBAC and token scopes decide; `create_project` needs `run` and is denied to agent tokens); linked agent tokens can use read tools and confirmed `start_run` and `cancel_run` under the `agent` scope |
| Inference and media | Mock test harness (`scripts/serve_mock_inference.py`); declarative integration catalog with 11 inference and 10 media definitions; capability and locality discovery; response-validated, 24-hour connection verification with startup gating and a managed encrypted vault; opt-in live provider/media acceptance harness (`scripts/live_provider_acceptance.py`, skipped until credentials are configured; no live run recorded); opt-in runtime Bearer keys with scopes; streaming SSE; reasoning and log probabilities; token usage and estimated cost; deterministic fake media engines; real OpenAI/Together image, Kokoro/Deepgram speech and ACE-Step music adapters; ffmpeg timeline render |

## Getting started

Prerequisites: .NET SDK 8.0.1xx, Python 3.11+ and Git. A GPU, model or inference
engine is not required for the test suites or `workflow validate`.

```bash
git clone https://github.com/schbubba/CronusFlow.git
cd CronusFlow

python -m venv .venv
# Windows (Git Bash):
.venv/Scripts/python -m pip install --require-hashes -r requirements-ci.txt
.venv/Scripts/python -m pip install --require-hashes -r requirements-build.txt
.venv/Scripts/python -m pip install -e . --no-deps --no-build-isolation
# macOS/Linux:
.venv/bin/python -m pip install --require-hashes -r requirements-ci.txt
.venv/bin/python -m pip install --require-hashes -r requirements-build.txt
.venv/bin/python -m pip install -e . --no-deps --no-build-isolation

dotnet build dotnet/CronusFlow.sln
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
dotnet test dotnet/CronusFlow.sln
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
dotnet run --project dotnet/src/CronusFlow.App -- workflow types
dotnet run --project dotnet/src/CronusFlow.App -- workflow list --workflows workflows
```

Validate the packages without a model:

```bash
dotnet run --project dotnet/src/CronusFlow.App -- workflow validate --workflows workflows
```

A real run needs a configured provider and model whose output limit fits the
step. The mock harness provider advertises a 128-token output limit, so it
cannot complete larger text steps. Use a local or hosted model with a larger
output limit for real runs.

Start a run and list it:

```bash
dotnet run --project dotnet/src/CronusFlow.App -- workflow run \
  --id statement-of-work --version 1.0.0 \
  --workflows workflows \
  --inputs workflows/statement-of-work/examples/intake.json \
  --project <projectId> --data data
dotnet run --project dotnet/src/CronusFlow.App -- workflow runs --data data
```

A run that reaches a `human.approval` step pauses. Approve the waiting step with:

```bash
dotnet run --project dotnet/src/CronusFlow.App -- workflow approve <runId> <stepId> \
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
archive/workflows/      Archived workflow packages excluded from default distributions
docs/                   Documentation, guides and design records
openapi.json            Checked-in inference wire contract
openapi.app.json        Checked-in application API contract
.github/workflows/ci.yml Required checks for every pull request
```

## Documentation

Start with the [documentation index](docs/README.md).

- [.NET application README](dotnet/README.md)
- [UI README](ui/README.md)
- [Workflow packages README](workflows/README.md)
- [Archive workflow packages README](archive/workflows/README.md)
- [External-dependency backlog](docs/backlog/README.md)
- [External verification research](docs/research/README.md)
- [Supply-chain evidence and licence policy](docs/supply-chain/README.md)

## Licence and IP

CronusFlow is proprietary software. See `LICENSE` and `NOTICE` for the
current copyright, licence terms and third-party notice. All rights reserved.
No open-source licence is granted. Contribution and
contributor IP terms are in `CONTRIBUTING.md`. The provenance and IP register
is in `docs/provenance.md`; third-party supply-chain evidence is in
[Supply-chain evidence and licence policy](docs/supply-chain/README.md).

The owner approved the proprietary/all-rights-reserved policy and CLA-style
contribution approach on 2026-12-23. Formal legal review remains a follow-up.
These documents and the engineering inventory are not legal advice or
clearance opinions.

## Contributing

Read `CONTRIBUTING.md` for contribution and IP terms. External contributions
require a prior written agreement, and the repository is proprietary; see
[Licence and IP](#licence-and-ip).

`main` is protected. Every change lands through a pull request. The ruleset
requires `Python tests`, `OpenAPI drift` and `C# client`. The same run also
executes `Ruff` (over `src`, `tests` and `scripts`), `Dependency audit`,
`SBOM and licence inventory`, `Python tests (Windows)`, `UI`, `Browser E2E`,
`Package build` (which builds the sdist and wheel and installs the wheel into a
clean environment), `Package smoke`, `Upgrade rollback`,
`Full backup acceptance` and `Release signing smoke` jobs; they are not
required checks, but a red one is a regression. `Package smoke` includes the
offline MCP gateway acceptance scenario; the upgrade, full-backup and signing
jobs build temporary real packages with local test keys and no production
secrets. The upgrade job runs on Linux in PR CI; the full-backup and signing
jobs run on Linux and Windows.
The SBOM job uploads the CycloneDX SBOM and licence inventory for the exact
commit; see [supply-chain evidence](docs/supply-chain/README.md). The
`Python tests` and `UI` jobs collect line coverage and upload per-stack
`coverage.json` and `summary.md` artifacts; the `C# client` job collects .NET
coverage too, against the committed baseline in
`docs/quality/coverage.md`. Relative documentation
links are checked by `python scripts/check_docs_links.py` in the `Ruff` job, and
`tests/unit/test_docs_and_compatibility.py` checks the compatibility document
against code constants. Record user-visible and contract changes in
`CHANGELOG.md` as described in `docs/compatibility.md`. The
`.github/workflows/ci.yml` file defines the gates; the detailed branch workflow
is in `docs/inference-service.md`.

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
  `docs/security-network-mode.md`. The host sends
  `CronusFlow:Inference:BearerToken` (inference/step scope) for steps and reads,
  and `CronusFlow:Inference:AdminBearerToken` (admin scope, falling back to the
  bearer token) for proxied runtime admin calls. The `CronusFlow.App web` host
  is one local installation. Local mode does not authenticate visitors and
  refuses to bind beyond loopback; it acts as the local owner and still applies
  organization and project roles. Network mode adds user login, TLS, paired
  devices, rate limits and additional local users, as described in
  `docs/security-network-mode.md`. Organizations, roles, service identities and
  agents do not add cloud access or real-time shared editing. Setup steps are
  in `docs/inference-service.md`. The runtime endpoint is configurable and
  validated at startup: plain `http` is allowed only for loopback, and a remote
  runtime needs `https`, scoped bearer keys and a trusted certificate. Network
  mode can also expose an authenticated TLS audit listener for runtime audit
  delivery with `CRONUSFLOW__AUDIT__REMOTEURL`. The host serves its own UI;
  native clients store one user-selected host address and pin its certificate.
  Supported topologies, remote service setup, the deployment threat model and
  the risk register are in `docs/deployment-guide.md`, with the boundary summary
  in `docs/security-overview.md`. Report vulnerabilities as described in
  `SECURITY.md`.
- Runs execute one at a time from the durable store. A run that waits for
  approval releases the worker; there is no parallel scheduler. A local
  reliability benchmark measured 160 concurrent host requests at concurrency 4
  with 0 errors (p95 about 119 ms, p99 about 164 ms on a 16-CPU Windows host), a
  maximum of one parallel runtime step, and safe retry/resume after runtime
  faults and host restart. These are single-host overhead measurements, not a
  scale promise.
- Agents do not run an autonomous loop inside the host. An external runtime
  uses an agent token with `read` and `agent` scopes to call the host API or
  MCP. Agent instructions are stored text; the host never executes them or adds
  them to step prompts. Agent approval decisions are human-only, and agent
  profile export and import are not defined yet.
- Business operations stay on one host with SQLite. Operations-specific
  webhook automation, custom roles, field-level permissions, autonomous agent
  loops, industry modules, a general rule editor, a second analytics store and
  agent business-data writes are out of scope. The two industry examples run
  with the fake adapter. Platform webhooks are available separately.
- Projects use archive and restore; there is no hard-delete route. Project
  export renders one Markdown file. Project backup covers one project at a time
  with project rows, artifacts, runs and approval data; it is not encrypted and
  does not include `app.db`, credentials, runtime state or the audit trail. It
  also omits QA reports, artifact decisions, ratings and revisions, batch
  records, run leases and diagnostics. Project backups never include business
  operations, email, organization or workforce data. Partial host backups
  include `operations.db` and exclude `reporting.db`, `calendar.db`, `email.db`,
  `webhooks.db`, `databases.db`, `organization.db` and `workforce.db`; encrypted
  full-instance backups include them. Organization removal purges
  organization-scoped project dated records, operations, calendar, email,
  webhook and database connection rows, plus email, webhook and database
  connection vault entries. Calendar OAuth vault entries are not removed. The
  organization registry keeps the removed organization record. `--reset-owner`
  also purges organization registry, structure, governance, template and
  workforce rows and removes database and email connection vault entries;
  provider, webhook, calendar and user connection secrets remain. Report data
  follows the reporting backup policy.
- User connections, grants and preferences are scoped to one user. The Python
  runtime vault holds provider and connection secrets; partial host backups
  exclude `inference.db`, the vault and its key and remove connection, grant and
  project-default rows from the copied `app.db`. Project backups also exclude
  connections and grants. Use the encrypted full-instance backup for complete
  recovery, or export/import the vault with the passphrase-protected runtime
  vault CLI when moving between OS users or machines; see
  `docs/install-and-upgrade.md`. Partial host and project backups also exclude
  `audit.db` and the runtime audit token files; the encrypted full-instance
  archive includes `audit.db`. Back up the audit trail separately with
  `CronusFlow.App audit backup` when needed. The audit service runs inside the
  host process with its own API, tokens and database; its listener is
  loopback-only by default, with an optional authenticated HTTPS listener for
  remote runtimes.
- Email, webhook and database connection credentials live only in the managed
  runtime vault. Repository tests use deterministic local fake SMTP/IMAP
  servers and fake webhook receivers; live external SMTP/IMAP deliverability, DNS authentication
  (`SPF`, `DKIM`, `DMARC`), trusted-relay configuration and real mailbox
  credentials are not claimed. Webhook destinations must be public HTTPS URLs;
  redirects are refused. Report triggers deliver generated documents locally
  through the authenticated Reporting routes only; external delivery is not
  built.
- Release signing hooks emit a detached ECDSA P-256 archive signature and
  optional Windows Authenticode exe signature when the release owner supplies
  external secrets; unsigned local builds are marked in `SIGNING.txt`. The
  explicit `update check` CLI verifies signed release metadata and fails safely
  offline. There is no production signing certificate in the repository, no
  background update check and no automatic install. Automated WCAG 2.2 AA axe
  and keyboard checks run in Browser E2E; a manual screen-reader walkthrough and
  200% zoom check remain tracked in
  `docs/reports/accessibility-verification.md`.
- Media workflow steps need an image, speech, music and effect engine, plus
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
