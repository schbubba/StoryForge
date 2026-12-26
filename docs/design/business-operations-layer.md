# Business operations layer

Status: architecture design with approved Phase 0, Phase 3, Phase 4, Phase 5,
Phase 6 and Phase 7 gate decisions. Milestone 12 Phases 1–7 are implemented in
`StoryForge.Operations`; see §10. This document adds no code, schema, route,
migration or runtime behavior. Decisions are recorded in
[business-operations-phase0-decisions.md](business-operations-phase0-decisions.md).
Phase 0 is complete. Phase 1 and the Phase 2 workflow linkage slices are
implemented: P2.1 durable run request keys and links; P2.2 outbox run starts and
run lifecycle observation; P2.3 work-item completion and artifact evidence;
P2.4 the provider-neutral `statement-of-work` pilot workflow package. The Phase 3
gate is complete (2026-12-22): its decisions are in the
[Phase 3 gate section](business-operations-phase0-decisions.md#phase-3-gate-decisions-approved-2026-12-22).
P3.1 is implemented: the append-only organization business event log (migration
7), producer events in the existing mutation transactions, duplicate counting,
`GET /api/operations/events` with filters and cursor pagination, and the
organization-scoped SSE stream with `Last-Event-ID` replay. P3.2 is implemented:
versioned rule definitions and triggers (migration 8), `/api/operations/rules`
and `/api/operations/triggers`, `operations.rules.read`/`operations.rules.manage`
RBAC, rule audit events and read-only dry-run tests. P3.3 is implemented:
automation identity designation (migration 9), asynchronous event-triggered rule
runs with `rule_runs` and `rule_run_actions`, claimed leases, idempotent
exception work items, action permissions checked as the automation identity,
mandatory `rule.action.executed` / `rule.action.denied` audit and best-effort
`rule.run.failed` audit, and `/api/operations/automation-identity` plus
`/api/operations/rule-runs` routes. P3.4 is implemented: time-trigger runtime
state and `trigger_fires` in migration 10, the host timer loop (default 15s,
valid 5-60s, `STORYFORGE_OPERATIONS_TIMER_SECONDS`), claimed leases with fencing,
fixed/recurring/relative time triggers, bounded catch-up (`latest`/`skip`/`all`)
with `trigger.slot_skipped`, bounded retry and manual retry, mandatory
`trigger.changed` audit, and `PATCH /api/operations/triggers/{triggerId}` plus
`POST /api/operations/triggers/{triggerId}/retry` routes. P3.5 is implemented:
the minimal rules and failures UI at `/operations/rules`, the human-only
`GET /api/operations/failures` read route, and the Phase 3 exit proof with the
existing fake runtime and stores. Phase 3 is complete. Phase 4 is implemented:
P4.1 organization default IANA time zone, calendar CRUD with weekly windows,
date overrides, dated exceptions, closures, DST-safe resolution and
`operations.resources.manage` (migration 11); P4.2 calendar-aware business-day
and business-hour deadlines, service-window validation, per-organization and
per-operation-type risk policies, derived at-risk events once per condition
key, Phase 3 rule escalation and permanent breach rows; P4.3 shared `asOf`
at-risk and bottleneck views, organization time-zone fallback for today/overdue,
the minimal calendars/time-zone/attention UI and the Phase 4 exit proof. Phase 4
is complete. Checked against `origin/main` at `22c7557` (2026-12-22).

## How to read this document
Labels mark the confidence and status of each statement:

- **Existing**: present in the repository now, with the source named.
- **Approved**: accepted in the [decision record](business-operations-phase0-decisions.md) or an approved phase-gate section. Not built unless stated as implemented; later phases still need their gate review.
- **Proposed**: a design option explored in this document. It is not approved for immediate implementation.
- **Recommended**: a design starting point not yet approved by a phase gate.
- **Phase-gate review**: a direction accepted for a later phase, with review required before implementation.
- **Resolved**: no longer an open Phase 0 question; see the decision record.

Commands, routes, fields and tables in proposed sections are illustrative shapes,
not implementation specifications. Section 10 sequences the work; Section 11
links the approved decisions and later-phase review points.

Related documents: [Phase 0 decisions](business-operations-phase0-decisions.md),
[target architecture](architecture.md),
[organization and RBAC](organization-rbac.md),
[declarative agents](declarative-agents.md),
[declarative workflow packages](declarative-workflows.md),
[declarative integration catalog](declarative-integrations.md),
[MCP server](mcp-server.md),
[security audit](security-audit.md),
[resource-aware scheduling](resource-aware-scheduling.md),
[workflow organization scoping](workflow-organization-scoping.md),
[user ownership layer](user-ownership-layer.md),
[workflow builder](../workflow-builder.md), and
[protected workflows](protected-workflows.md).

## 1. Executive summary and motivation

**Existing:** StoryForge is a declarative workflow platform. A workflow package
describes how work is performed: steps, data models, prompts, conditions and
human approval gates. The C# host owns organizations, projects, runs, artifacts,
reviews, audit and the API. The Python runtime runs model, media and step
handlers. Organizations define ownership, membership, roles and authority.
Agents are organization-level identities linked to service identities. Workflow
runs are durable and produce content-addressed artifacts.

**Gap:** the platform has no first-class model of the business around a workflow
run. A project is a container for runs and deliverables, not an order, visit,
case, engagement or maintenance job. There are no work items, queues,
assignments, due dates, commitments, appointments, resources, capacity,
reservations, business calendars, inbound business events, rules or triggers.
Runs start only from a direct API, CLI, UI, MCP or batch request. Human approval
and review exist only inside a run or on an artifact version.

**Motivation:** the same reusable capabilities appear in every industry: a
customer request becomes obligations and work items; work needs owners and due
times; some work needs people, agents, rooms, vehicles, equipment or stock at a
specific time; automation reacts to business events and missed deadlines; people
must see what needs attention and approve sensitive steps. None of that is
specific to retail, clinics or construction. It is coordination around work.

**Approved direction (decision 1):** add one **business operations layer** as a
distinct `StoryForge.Operations` host module (`App -> Operations -> Core`; the
conductor does not depend on Operations). It owns a small stable kernel of
operational concepts (operations, commitments, work items, resources,
reservations, calendars, rules, triggers and business events) plus
organization-defined record types for industry data. It references workflow
runs and artifacts; it does not execute them, store their bytes or own their
lifecycle. Workflows stay the only way to define how work is performed.
Organizations, RBAC, agents and the security audit stay authoritative.

The design summary in one table (Phase 0 approved decisions are in the
[decision record](business-operations-phase0-decisions.md)):

| Question | Design answer | Where |
| --- | --- | --- |
| New subsystem or extend existing concepts? | New bounded context in the host: `StoryForge.Operations`, own store, own `/api/operations` surface, own UI views. Extend the host's existing identity, RBAC, audit, run-start and artifact links. | §3 |
| Are scheduling, triggers, events and rules one concept? | No. Automation triggers, business calendars/service windows, commitment deadlines, business events and rules are separate concepts with different owners. | §4.4, §8 |
| How do industry entities fit? | Declarative, organization-owned record type definitions with typed fields, states and relations; no per-industry tables or code. | §4.7 |
| Platform or integration? | Platform stores operational coordination and references. Systems of record for money, stock, clinical data, tax, payroll and logistics stay external unless a workflow or integration explicitly synchronizes them. | §4.8, §6.5 |
| How do agents take part? | Agents are organization identities with RBAC and scopes like today. **Approved (decision 6):** agents cannot write business data in the first slice; existing scopes are not widened. Any later work-item write scope needs a separate security review. | §7.3, decision record §6 |
| What survives a restart? | Every operational obligation, assignment, reservation, trigger, rule action and event is a durable row. Timers are rows, not process memory. | §8.4 |
| What is explicitly not built? | A vertical ERP suite, hardcoded industry modules, an autonomous agent loop inside the host, or a general-purpose scripting language for rules. | §1.1, §11 |

### 1.1 Non-goals

This design does not propose:

- A separate business-management application per industry.
- Hardcoded vertical modules, industry tables or industry step types.
- A full ERP, accounting, payroll, clinical-record, warehouse or point-of-sale
  system. Integrations connect those systems where they exist.
- An autonomous agent runtime, agent memory, agent-to-agent messaging or agent
  self-assignment. Agents remain external runtimes acting through authorized APIs
  and MCP.
- Replacing workflow packages, run records, project ownership, artifact storage,
  RBAC or the security audit.
- A rule language that can execute arbitrary code, call arbitrary URLs or bypass
  scopes.
- Treating ordinary workflow scheduling as sufficient for business commitments,
  or the reverse.

## 2. Current platform capabilities and gaps

### 2.1 Existing capabilities

**Organizations, users and identity (existing).** An organization is the tenant
and security boundary. `organizations` in `app.db` holds an id, name, optional
description, owner user, status (`active`, `disabled`, `removed`) and timestamps.
`role_assignments` grant the built-in roles `owner`, `administrator`, `manager`,
`contributor` and `viewer` at organization or project scope
(`dotnet/src/StoryForge.App/Security/SecurityStore.Rbac.cs`,
[RbacCatalog.cs](../../dotnet/src/StoryForge.App/Security/RbacCatalog.cs)).
Additional local users authenticate with a login name and password. Invitations,
active-organization selection and ownership transfer exist. Service identities
are non-human organization principals with tokens carrying only `read`, `run` and
`approve` scopes. Organization ownership, membership and credentials are isolated;
cross-organization lookups return 404.

**Agents (existing).** An organization agent links one to one to a service
identity and stores immutable Markdown instruction revisions with SHA-256 hashes
([declarative-agents.md](declarative-agents.md)). Agent tokens carry exactly
`read` and `agent`. Under project roles they can read project data and artifacts,
start workflows, and start/cancel batches and draft tests. They cannot approve,
export, manage the installation, create or change projects, uploads or QA data,
or write artifacts directly. Runs record the executing agent id, display-name
snapshot, instruction revision and instruction hash. The host does not run an
agent loop; instructions are stored text and are never injected into prompts.

**Workflow definitions and builder (existing).** A package is YAML, model files
and prompts with no executable code and no provider choice. Packages declare
typed inputs and outputs (schema v2). Steps use built-in types only. A step may
have one `when` condition that compares one field of an earlier step output; the
`evaluate` step evaluates a bounded list of conditions or a model, and can route
finite retry feedback ([declarative-workflows.md](declarative-workflows.md)).
The workflow builder creates, copies or imports drafts, edits profile, models,
inputs, outputs, steps, dependencies and conditions, validates, tests and
publishes immutable organization-scoped versions
([workflow-builder.md](../workflow-builder.md)). Installation packages are
shared with every active organization; published organization packages and all
drafts belong to one organization
([workflow-organization-scoping.md](workflow-organization-scoping.md)).

**Workflow execution and recovery (existing).** `runs`, `run_steps`,
`run_events`, `run_leases`, `approvals`, `run_artifacts` and project artifact
tables live in `<data>/runs.db`. Run states are `queued`, `running`,
`waiting_for_approval`, `succeeded`, `failed` and `cancelled`; skipped and
superseded are step states
(`dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs`). One
run executes at a time through a process-wide semaphore. A run takes a five
minute lease with a one minute heartbeat. The web host resumes queued or running
runs on start and once a minute, so a run survives a host restart. A run pins
the package content hash and a snapshot directory; retry and resume use the
snapshot. `human.approval` pauses a run in `waiting_for_approval`; a decision is
approved, rejected or a change request that re-runs an earlier step in the same
approval set. Approvals are human-only for agents. Retry, resume, cancel and
approval decisions are explicit API actions. There is no step scheduler, no
parallel run execution, no time-based start and no event-based start.

**Batches (existing).** `batches` and `batch_runs` in `runs.db` group child runs
for one project and workflow version; a batch starts several runs atomically,
runs them one at a time and cancels queued children
(`dotnet/src/StoryForge.App/Web/Batches/BatchStore.cs`).

**Projects, uploads and deliverables (existing).** A project belongs to one
organization, has `active` or `archived` status, members and roles, ownership
transfer and an optional `organization_id` and `owner_user_id`. Project settings
are a fixed versioned JSON object with `defaultProvider`, `defaultModel`,
`requireApproval`, `reviewer` and `retentionPolicy`
(`dotnet/src/StoryForge.Core/Projects/ProjectSettings.cs`); run start reads the
provider and model hints, and retention accepts only `archive`. Uploads are
stored artifact references (`project_uploads`). Declared workflow outputs form a
deliverables view built from runs; there is no standalone deliverable record.
Project exports render one Markdown file after the review gate. Project backup is
a CLI operation that covers one project and excludes several review and runtime
stores (see README known limitations).

**Artifacts, review and QA (existing).** Results are content-addressed artifacts
with lineage, immutable version history, byte-range content, preview, diff,
approve/reject decisions, 1–5 ratings, revision requests with
accept/reject/rollback, QA reports and judgments, calibration, review status and
an export gate. Artifacts belong to a project and to the run, step and attempt
that produced them.

**Events, API and MCP (existing).** Each run has an append-only ordered event
stream (`run_events`) exposed as SSE at `GET /api/runs/{runId}/events`. Events
are per-run step and lifecycle records (`run.queued`, `run.started`,
`step.started`, `step.succeeded`, `step.skipped`, `step.superseded`,
`run.waiting_for_approval`, `run.failed`, `run.cancelled`,
`run.changes_requested`, `approval.recorded`, and others). At the pre-M12
baseline there was no cross-run event bus, subscription, webhook or
event-triggered start; Milestone 12 now adds the organization business event
log, closed rules and triggers, and host-owned inbound integration endpoints
(§10 and the Phase 3/6 decision records). Public outbound webhook subscriptions
remain deferred. The application API
follows JSON, camelCase, UTC ISO 8601 times, RFC 9457 Problem Details,
`Idempotency-Key` on selected writes (in memory, 24 hours; a restart forgets the
keys), `ETag`/`If-Match` on projects and `X-Request-Id`; `openapi.app.json` is
the checked-in contract. MCP is an inbound
gateway over host `/api` with 11 tools (`list_workflows`, `get_workflow`,
`list_projects`, `get_project`, `list_runs`, `get_run`, `create_project`,
`start_run`, `cancel_run`, `list_run_artifacts`, `get_artifact`), resources and
one prompt. It forwards the caller credential; host RBAC and scopes decide each
call. There is no approval, batch, retry or builder tool
(`src/inference/mcp/tools.py`, [mcp-server.md](mcp-server.md)).

**Integrations and connections (existing).** The declarative integration catalog
covers outbound model and media generation only: 11 inference and 10 media
definitions, schema version 2, adapters `openai-compatible`, `anthropic`, `rest`
and `built-in-media`, and kinds `inference` and `media`. A user can add
non-secret connection metadata, store a write-only credential in the runtime
vault, verify the connection, grant allowed operations to projects and set a
project default. The runtime holds provider and connection secrets. At the pre-M12 baseline there was no
inbound integration kind, webhook receiver, action connector, commerce, payment
or ERP connector. Milestone 12 Phase 6 now provides
host-owned inbound endpoint adapters, action outbox and `webhook`/
`signed_webhook` connection kinds; public outbound webhook subscriptions, live
vendor connectors and commerce/payment/ERP connectors remain deferred
([declarative-integrations.md](declarative-integrations.md),
[user-ownership-layer.md](user-ownership-layer.md)).

**Persistence and configuration boundaries (existing).** Under `<data>`:
`runs.db` holds projects, runs, steps, events, artifacts and versions, approvals,
batches, QA, revisions, decisions, ratings, uploads and diagnostics; `app.db`
holds users, organizations, roles, invitations, service identities, agents and
instruction revisions, sessions, tokens, preferences, connection metadata and
project grants; `audit.db` is a separate append-only hash-chained security audit
store with its own loopback API and tokens. Project files, artifact blobs and
package snapshots live under `<data>/projects/<projectId>/`. Organization
workflow packages and builder drafts live under `<data>/workflows/<orgId>/` and
`<data>/workflow-builder/organizations/<orgId>/`. The Python runtime keeps
runtime configuration in `inference.db` and credentials in a managed vault.
Operations integration connection secrets are vault-only under
`vault://integrations/{organizationId}/{connectionId}`; the host resolves them
through admin-only runtime routes at inbound verification and action dispatch.
The supported topology uses one host per data directory; this document treats
that as an operational assumption, not an enforced data-directory file lock.

**Audit, permissions and operational visibility (existing).** The route policy is
one central map; unknown protected routes are denied by default; handlers check
permission identifiers, never role names
(`dotnet/src/StoryForge.App/Security/RbacAuthorization.cs`). Audit events use
`storyforge.audit/v1` with closed categories (`authentication`, `authorization`,
`data_access`, `projects`, `workflows`, `agents`, `credentials`, `deployment`,
`administration`, `system`, `operations`), actor types (`human`, `agent`, `service`, `system`,
`anonymous`), a delegation chain and safe metadata with secret and content
redaction. Mandatory events block sensitive mutations; optional events are best
effort; a durable outbox covers host write gaps. Existing visibility is
workflow-centric: a project page, run list/detail, run event stream, approval
inbox (`/approvals`), batches pages, artifact browser and organization settings.
There is no cross-project "what needs attention today", queue, calendar,
resource or commitment view.

### 2.2 Capabilities to extend, not duplicate

| Existing capability | Extension, not a copy |
| --- | --- |
| Organizations, membership, roles, invitations, ownership | Reuse as the tenant and authority boundary. Add organization-level operation settings such as time zone later; do not add a second membership or role system. |
| Service identities and agents | Reuse existing identities for authorized run start and later automation. **Approved (decision 6):** agents cannot write business data in Phase 1; do not widen `agent` scopes. Any future work-item scope needs a separate security review. Do not add a second agent record or agent loop. |
| RBAC route map and credential scopes | Add operations route policies and permissions to the same map and permission catalog. Keep scopes as a narrowing gate. |
| Projects, uploads, deliverables | Projects remain workflow containers. Operations may reference a project for run/artifact context; do not overload projects as orders, visits or cases. |
| Workflow packages and builder | Keep packages free of business entities, agents and queues. Operations starts normal published workflow runs with typed inputs. |
| Runs, events, leases, approvals | Reuse durable execution and recovery. Add a host event observation point so operations can react to run lifecycle without the conductor depending on operations. Reuse run approval gates. **Approved (decision 7):** simple standalone human-only decisions live on work items; never duplicate a workflow approval decision. |
| Artifacts, review, QA | Reuse artifact storage, review and lineage. Operations stores artifact references and links, not copies of artifact bytes. |
| Audit service | **Approved (decision 11):** add a new `operations` category through a compatible audit-contract update in the same hash-chained audit store. Implement the approved Phase 1 events and safe metadata; keep actor, delegation, redaction and mandatory/optional behavior. |
| API conventions and MCP gateway | Keep `/api`, Problem Details, idempotency, ETag, SSE and per-request authorization. Extend MCP with generic tools only after host routes exist. |
| User preferences | `timezone` exists as a free-text user preference. Business hours, holidays and service windows need organization settings and calendars; a user preference is not a business calendar. |
| Declarative integration catalog | Add inbound and action integration kinds as separate schema kinds with their own contracts; do not stretch `inference`/`media`. |
| Host background loops | Add one durable operations timer loop beside the run resume loop; do not overload the run resume loop with business timers. |

### 2.3 Genuinely missing platform concepts

| Missing concept | Current state | Consequence |
| --- | --- | --- |
| Business operation or case | Project is a workflow container with no type, customer, due date or lifecycle | Cannot show "today's orders/visits/jobs" or tie several workflows and tasks to one outcome |
| Configurable business records | Only fixed project fields and workflow inputs; no organization-defined entity types | Cannot store customer, order, site, asset or intake data outside a run snapshot |
| Commitment and obligation | No due dates, service windows, at-risk or breached states | Cannot answer which promises are late or at risk |
| Work item, queue and assignment | Only runs and approval gates; no tasks, queues, priority, dependencies or assignees | Cannot coordinate human and agent work that is not a workflow step, or work that spans runs |
| Standalone human decision | `human.approval` exists only inside a run; artifact decisions attach to versions | Cannot approve a quote, refund or exception that is not a step in one run |
| Resource and capacity model | No resources, availability, allocations or reservations | Cannot schedule a person, room, vehicle, machine or stock quantity safely |
| Business calendar | Only free-text user time zone preference; no business hours, holidays or service windows | Cannot evaluate local time, DST, holidays or service availability |
| Appointment or reservation | None | Cannot offer, move or cancel a time slot or detect double-booking |
| Automation trigger | Runs start only from explicit requests, batches, draft tests or MCP | Cannot start recurring work or react to a time or external event |
| Inbound business event | Historical pre-M12 baseline: per-run `run_events` only; no webhook, event inbox or business event log. Milestone 12 now has an organization business event log and host-owned inbound endpoints with verification, dedupe and audit; public outbound webhooks remain deferred. | External activity not sent through a configured inbound endpoint still cannot drive the business |
| Rule and escalation engine | Only per-step `when` on earlier step outputs and `evaluate` conditions | Missed deadlines, failures and state changes need custom code in each caller |
| Cross-project operational views | Per-project, per-run and per-approval pages | No single queue of overdue work, at-risk commitments, unavailable resources or failed automations |
| Organization operations settings | Organization row has name, description and status only | No org time zone, business hours, numbering or default policies |

### 2.4 Architectural constraints the design must respect

1. Core does not reference the conductor or the host; the host depends on the
   conductor; the conductor depends on core. A new operations module must not
   create a cycle. **Approved (decision 1):** `StoryForge.Operations` depends on
   `StoryForge.Core`; the host composes it; the conductor stays unaware of
   operations.
2. The supported topology uses one host per data directory; no data-directory
   file lock is present in the host code checked for this design. Any durable
   loop (timers, rule dispatch) must still use leases or conditional writes so a
   stale restart or second process cannot duplicate an effect.
3. SQLite is the current store, with single-writer transactions and no built-in
   interval exclusion constraints. Reservation and assignment safety must come
   from immediate transactions, conditional updates, conflict queries and unique
   keys, not from in-memory locks.
4. `runs.db`, `app.db` and `audit.db` are separate databases. A business state
   change and a run start cannot share one atomic commit. The design needs a
   durable outbox and idempotent links, not a distributed transaction.
5. Workflow packages contain no executable code and never name agents,
   providers or organization data. Business rules and records must not leak into
   packages, and operations must not pass authority through workflow inputs.
6. Organization isolation is strict: cross-organization resources return 404.
   Every new row needs an organization owner and every new route needs the
   active-organization policy.
7. Security-sensitive mutations use the audit preflight and durable spool. New
   operational actions inherit that pattern; volume events must stay bounded and
   free of content.

## 3. Conceptual architecture

### 3.1 Approved architecture: a distinct subsystem inside the host

**Approved (decision 1):** add the business operations layer as a new bounded
context in the .NET host, not as a new service, not inside the workflow package
model and not by extending project rows until they resemble a business system.

```text
┌─────────────────────────────────────────────────────────────────────────┐
│ Clients                                                                 │
│  Web UI: Operations, Queues, Calendar, Work items, Resources, Rules      │
│  CLI / automation / external systems (HTTP + bearer)                    │
│  MCP clients (gateway over host /api)                                   │
└───────────────────────────────────┬─────────────────────────────────────┘
                                    ▼
┌─────────────────────────────────────────────────────────────────────────┐
│ StoryForge.App host                                                     │
│                                                                         │
│  Existing                                                               │
│   ├── Auth, sessions, tokens, RBAC route map, organization isolation    │
│   ├── Workflow catalog, builder, runs, batches, artifacts, review, QA    │
│   ├── Projects, uploads, exports, diagnostics, security audit           │
│   └── Host loops: run resume loop, audit outbox replay                  │
│                                                                         │
│  Approved: StoryForge.Operations module (same process, Phase 1 built)   │
│   ├── Operations API        /api/operations/* (thin handlers)            │
│   ├── OperationService      operations, record types, timelines          │
│   ├── WorkService           work items, queues, assignments, decisions   │
│   ├── CommitmentService     promises, due times, risk and breach         │
│   ├── CalendarService       org time zone, hours, holidays, availability│
│   ├── ResourceService       resources, capacity, reservations, conflicts │
│   ├── AutomationService     triggers, rules, event pipeline, outbox      │
│   ├── RunLink               reference runs/artifacts; start via host API │
│   └── OperationsStore       sole writer of operations.db                 │
│                                                                         │
│  Storage                                                                │
│   ├── operations.db   operations, records, work items, resources, ...    │
│   ├── runs.db         existing projects, runs, artifacts, batches, QA    │
│   ├── app.db          existing users, orgs, roles, agents, credentials   │
│   └── audit.db        existing hash-chained security audit               │
└───────────────────────────────────┬─────────────────────────────────────┘
                                    │ existing loopback HTTP + bearer
                                    ▼
┌─────────────────────────────────────────────────────────────────────────┐
│ Python runtime (existing)                                               │
│  inference, media, workflow step handlers, provider vault, integrations  │
└─────────────────────────────────────────────────────────────────────────┘
```

The subsystem is a host module with an explicit interface, its own database and
its own route family. The first release does not need a separate OS process. A
future split stays possible because clients use the API, not the store, and the
audit and integration contracts are already service-shaped.

### 3.2 Component responsibilities

Phase 1 implements the approved subset: operations, record types, work items,
teams, queues, manual commitments, standalone decisions and links. The Phase 3
gate settles the event, rule, trigger and automation-identity contract;
calendar, resource and reservation services remain later-phase proposals
requiring their phase-gate reviews (decision 15).

| Component | Owns | Must not own |
| --- | --- | --- |
| `OperationsStore` | Sole writer of `operations.db`: operations, record type definitions and versions, record instances, commitments, work items, teams, queues, decisions, resources, availability, reservations, calendars, triggers, rules, rule runs, business events, outbox and links. Transaction boundaries and conflict checks. | Workflow runs, artifacts, identity, RBAC grants, secrets, audit trail, provider configuration. |
| `OperationService` | Operation lifecycle, type validation, participants, links to projects/runs/artifacts, operational timeline. | The state of a run or artifact; step definitions. |
| `WorkService` | Work item creation, assignment, priority, dependencies, completion criteria, team groups, queue definitions and routing, standalone human decisions, escalation outcomes. | Executing work; approving a run gate; item-level permission grants; team-based RBAC grants. |
| `CommitmentService` | Promises, counterparties, due times, service windows, risk evaluation and breach records. | Workflow due dates inside a step; external invoice or payment truth. |
| `CalendarService` | Organization time zone, business hours, holidays, closures, resource availability rules and exceptions, time-window calculation and conflict semantics. | Starting automations; executing runs. |
| `ResourceService` | Resource definitions, capacity units, allocation and reservation state, conflict detection and release. | Assignment of a task to a person (that is work management); inventory quantity as accounting truth. |
| `AutomationService` | Durable triggers, rule definitions and versions, event inbox, rule evaluation, action dispatch, retries, outbox, escalation timers. | Workflow branching logic; arbitrary code; permission grants for the editing user. |
| `RunLink` | Creating queued runs through the existing host run service with validated inputs and explicit caller authority; storing `run_id` links and reconciling run state events. | Run execution, leases, steps, package snapshots, artifact bytes. |
| Host existing components | Auth, RBAC, organizations, projects, runs, batches, artifacts, review, QA, exports, audit, diagnostics, MCP gateway. | Business entities, queues, reservations, rules. |
| UI | Operations views: today, queues, timelines, calendars, resources, rules and failures; human decisions. | Direct store access or client-side authorization decisions. |

### 3.3 Dependency direction

```text
StoryForge.App -> StoryForge.Operations -> StoryForge.Core
StoryForge.App -> StoryForge.Conductor -> StoryForge.Core
StoryForge.Operations -> IHostRunStarter (interface in Core or App boundary)
StoryForge.Operations -> IClock / IDomainEventSink (interfaces)
StoryForge.Conductor -/-> StoryForge.Operations   (no reverse dependency)
```

The conductor must not learn about operations. The host observes run lifecycle
events and forwards them to `AutomationService` after a run transition commits.
`RunLink` starts runs through the existing host run-start service, so package
resolution, project checks, snapshots, attribution, idempotency and audit stay
in one place. This keeps the existing rule: workflows define how work is
performed, and operations decides when coordination needs that work performed.

### 3.4 Alternatives considered

| Option | Shape | Strength | Main problem | Verdict |
| --- | --- | --- | --- | --- |
| A. Extend projects | Add due dates, types, assignees and statuses to projects | Least new code initially | Projects are workflow containers with project-scoped permissions and run/artifact storage. Orders, appointments, tasks and resources have different lifecycles, many-to-many links and queue semantics. The project row becomes a rigid universal schema. | Rejected |
| B. Extend the workflow engine | Add trigger, task and schedule step types inside packages | One execution model | Orchestration around runs spans multiple runs, humans and external events; work items must exist before, between and after runs. Package validation, snapshots and versioning would have to carry business state and organization data. Violates "workflows define how work is performed". | Rejected |
| C. Distinct operations subsystem | New host module, own store/API/UI, references runs and artifacts | Clear ownership, no duplicate execution, extensible record types, independent evolution | New bounded context, new store, dual-store consistency, more API and UI surface | **Approved (decision 1)** |

### 3.5 Answers to the architectural questions

| Question | Answer | Detail |
| --- | --- | --- |
| Does this warrant a new top-level subsystem, or extend existing organization and workflow capabilities? | A new subsystem inside the host, using existing organization, RBAC, identity, audit, run and artifact capabilities. | §3.1–§3.4 |
| Relationship between a business operation, a work item, a workflow run and an artifact? | An operation is the coordination container. Commitments express promises about it. Work items are units of human attention; Phase 3 automation may create, update, transition (non-terminal), assign or escalate work within the closed action catalogue while human-only decisions stay human-only. A work item (Phase 2) or rule can request a workflow run. A run executes a package and produces artifacts. Links connect them; ownership stays separate. | §4.3 |
| Should schedules, triggers, events and business rules be separate concepts? | Yes: business calendars/service windows, automation triggers, business events and rules have separate owners and lifecycles. | §4.4 |
| How should long-running business processes survive restarts and failures? | Durable state rows, durable timers, transactional outbox, idempotent handlers, leases/conditional claims, restart reconciliation. | §8.4 |
| How should assignments and resource reservations be made safely under concurrency? | Immediate transactions, conditional updates on expected version, idempotency keys, interval conflict checks and indexes, explicit conflict errors. Assignment and reservation are distinct operations. | §8.6 |
| How should business-specific entities and attributes be modeled without a rigid universal schema? | Organization-owned versioned record type definitions validated at write, with a small indexed kernel and typed JSON payload; never per-tenant DDL. | §4.7 |
| What should the platform handle versus integrations? | Platform: coordination, obligations, work, availability, rules, audit, references. Integrations: external systems of record, money movement, messaging, calendars and systems of engagement. | §4.8, §6.5 |
| How should permissions and audit records apply to operational actions? | Every route and action checks organization/project RBAC plus credential scope. Rules execute as an explicit automation service identity. Sensitive operational actions write mandatory audit events with actor, delegation, target and safe metadata; business timeline is separate. | §7 |
| How can multiple agents and humans collaborate on the same business process without bypassing authorization? | Shared operations are data-scoped by organization and role; assignment never grants permission; agents act only through their service identity tokens and scopes; human-only decisions stay human-only; each action records its actor and delegation. | §7.4, §8.5 |

### 3.6 Principles check

| Principle | How the proposed design preserves it |
| --- | --- |
| 1. Workflows define how work is performed. | Packages keep process, models and prompts. Operations links to runs and starts published workflows; it never embeds steps or package logic. |
| 2. Organizations define ownership, membership and authority. | Every operational row belongs to one organization; permissions, invitations and roles remain the existing RBAC model. |
| 3. Agents are organization-level identities, not workflow package components. | Phase 1 assigns work to people, teams or queues (decision 12); agents cannot write business data (decision 6). Later agent participation requires an explicit scope decision; packages never name agents. |
| 4. RBAC and host authorization remain authoritative. | New operations routes join the central default-deny route map. Rules use an explicit service identity, not the editor's permissions. MCP forwards the caller; no second policy layer. |
| 5. Configuration and declarative definitions over hardcoded business logic. | Record types, states, rules, calendars, queues and workflows are organization-owned declarative data. The kernel carries no industry behavior. |
| 6. Industry behavior through workflows, integrations and configurable data models. | Industry examples use operation types, record types, rules, calendars and existing or new integrations; no industry code paths. |
| 7. Support human-operated and agent-assisted businesses. | Phase 1 assigns work to a person, team or queue and humans act through the API. Agents cannot write business data in Phase 1 (decision 6); later agent or service-identity assignment and actions require a separate security review and use the same authorization and audit path. |
| 8. Human approval and intervention stay first-class. | Existing run approval gates remain. **Approved (decision 7):** simple standalone decisions are human-only work-item decisions with audit; never duplicate a run approval decision. |
| 9. Business operations are auditable. | Security-relevant actions go to `audit.db`; operational history goes to the operations timeline with shared correlation ids. |
| 10. No unnecessary dependency between operations and workflow execution. | The conductor must not depend on Operations. Operations requests runs through existing host services and observes run lifecycle through the host, with durable links and an outbox; no reverse dependency. |

## 4. Core domain concepts and relationships

### 4.1 The kernel

The kernel is deliberately small. Phase 0 approved the kernel concepts for
operations, record definitions, commitments, teams/queues and standalone
decisions; other concepts remain **proposed later-phase** unless marked
otherwise. Industry terms such as order, appointment, patient, table, ticket or
work order are not kernel names; they are configured operation and record types.
Approved details are in the [decision record](business-operations-phase0-decisions.md).

| Concept | Meaning | Key properties | Owns a workflow run? |
| --- | --- | --- | --- |
| **Operation** | The coordination record for one piece of business that must reach an outcome: an order, visit, job, engagement, case or request. | Organization; operation type; title; state; priority; coordinator; participants; optional links to projects; created/updated/closed times. | No. It groups work and links runs. |
| **Operation type definition** | Organization-owned declarative definition of an operation kind. | Type key, label, allowed states and transitions, fields, required relations, default work template, numbering policy, retention hint. Versioned. | No. |
| **Business record** | An instance of a record type: configured structured data attached to an operation or shared in the organization. | Record type + version; typed payload; organization; optional operation link; indexed common fields. | No. |
| **Record type definition** | Organization-owned schema for a business entity, independent of industry code. | Fields and types, constraints, states/transitions, relations, sensitivity flags, searchable fields. Versioned. | No. |
| **Party** | A person or organization the business deals with: customer, client, supplier, location contact, patient contact as configured. | Display name, identifiers, contact references, optional linked record. Minimized personal data. | No. |
| **Team** | **Approved (decision 12):** an organization-owned group of human users used for routing and assignment. Membership grants no RBAC permissions (§4.1.1). | Organization; name; member user ids; active state. | No. |
| **Commitment** | **Approved (decision 5):** a first-class kernel promise or obligation with a due time or service window: deliver by Friday, serve between 09:00 and 11:00, respond within 24 hours. Manual in Phase 1; timers and automatic risk evaluation in Phase 4. | Subject (operation, party or record); kind; due at or service window; time zone; state (`promised`, `in_progress`, `at_risk`, `fulfilled`, `breached`, `cancelled`); responsible party; evidence links. | No. A run may fulfill it and supply evidence. |
| **Work item** | A unit of coordinated human attention; Phase 3 rules may create, update, transition or assign items to people, teams or queues, but agents and automation identities are not Phase 3 assignees, and any later agent/service assignment needs review. It has an owner, a state and completion criteria. | Operation link; queue; kind (`task`, `review`, `decision`, `follow_up`, configured); priority; assignee (person, team or queue in Phase 1); status; due time; prerequisites; completion criteria; links to runs/artifacts/records. | No. A work item may request one or more runs. |
| **Queue** | **Approved (decision 12):** an organization-owned work-routing destination and shared work view. | Organization; name; filter or routing rules; default priority; membership; allowed actions; visibility. Membership may control visibility and claiming but never grants permissions or authority. | No. |
| **Standalone decision** | **Approved (decision 7):** a human-only approval request for a target that is not a run step: a quote, refund, exception, high-value order or risk acceptance. | Target; prompt; required choice; optional note; due time; status; decider; decision record. | No. It may be satisfied by a minimal workflow if the process needs steps; a work item decision keeps the simple case. Never duplicate a workflow approval decision. |
| **Resource** | A thing with limited availability or capacity that work can reserve or use. | Kind (`person`, `team`, `agent`, `equipment`, `room`, `vehicle`, `inventory`, `external`, configured); capacity or units; organization; availability calendar; attributes. | No. |
| **Reservation** | A time-bounded claim on a resource, or a quantity of it, for an operation, commitment or work item. | Resource; start/end or slot; quantity; state (`held`, `confirmed`, `cancelled`, `fulfilled`, `no_show`); holder; idempotency key; version. | No. A reservation may be created or changed by a workflow run through an authorized action, but the run does not own it. |
| **Calendar** | A named time-zone-aware availability and business-hours definition. | Time zone (IANA id); recurring weekly hours; date overrides; holidays or closures; exceptions; owner (organization, resource or group). | No. |
| **Automation trigger** | A rule that decides when automation should be evaluated: a time schedule or an event subscription. | Immutable definition in the rule version (`time`/`event`, schedule or filter, IANA zone, relative reference); runtime row (enabled state, next due time, catch-up/retry policy, claim/lease, owning organization, target rule). | No. It asks the rule engine to run. |
| **Rule** | A declarative event-condition-action definition evaluated under an explicit automation identity. | Trigger or event filter; bounded conditions; ordered actions; version; enabled state; organization; version history. | No. A rule action may request a run. |
| **Business event** | An immutable fact recorded in the organization's operational event log. | Event type; source (`internal`, `run`, `integration`, `user`, `system`); subject references; occurred-at and recorded-at; safe payload or references; correlation id. | No. It may cause rule evaluation. |
| **Link** | A typed reference between operational records and existing resources. | Source, target, relation (`produced_by`, `evidence`, `fulfills`, `depends_on`, `assigned_run`, `artifact_of`, `project_context`), created by, created at. | References only. |
| **Operational timeline** | Ordered business history of an operation for users. | Event/change entries with actor, time and summary; separate from the security audit. | No. |

#### 4.1.1 Assignable principals and teams

Work assignment needs explicit targets. Phase 1 uses a person, team or queue (decision 12). The other targets remain later-phase proposals requiring the noted review:

| Target | Assignable to a work item? | Authorization behavior |
| --- | --- | --- |
| Human user (existing) | Yes | Works under the user's session or token roles and scopes; assignment adds responsibility, not permission |
| Team (approved, decision 12: organization-owned group of human users) | Yes | A routing and assignment target. Any member with `operations.work.write` can progress a team-assigned item. Team membership does not grant RBAC permissions or a new token principal |
| Organization agent (existing) | Not in Phase 1 (later review) | Agent business-data writes are blocked in Phase 1 (decision 6). Any later work-item assignment or write scope needs a separate security review (§7.3) |
| Plain service identity (existing) | Not in Phase 1 (later review) | Keep existing `read`, `run` and `approve` scopes. Any later work-item automation permission and scope design needs a separate review like agents (§7.3) |
| Queue (approved, decision 12) | Yes, as an unclaimed routing target | An organization-owned routing destination and shared view. Queue membership may control visibility and claiming; claiming needs `operations.work.write` or `operations.work.assign`. A queue never grants RBAC authority |
| Automated process / rule | Not a Phase 1 human assignee | Phase 3 rules act as the designated organization automation identity and may create, update, transition (non-terminal), assign or escalate work items within the closed action catalogue. They cannot use an unapproved claim action, read or manage rules, or make human-only decisions |

Teams, queues and user-facing group management are organization configuration
approved for Phase 1, not new RBAC principals. Team membership and queue
membership do not grant RBAC permissions. Queue membership may control visibility
and claiming behavior, but never creates authority. If teams later need
permission grants, that is a separate authorization design. Every Phase 1
assignable target (user, team or queue) must be active in the organization;
disabled users cannot be newly assigned, and their open work items go back to
the queue or an escalation path. Agent and service-identity assignment is not a
Phase 1 target and requires the separate security review in decision 6. Do not
create a second identity system or team-based roles.

### 4.2 Relationship diagram

```text
                     Organization (existing tenant boundary)
                       │ owns
                       ▼
  Party ───────► Operation (type, state, priority, coordinator)
   │                 │  ├── Business records (typed, configured)
   │                 │  ├── Commitments (due / service window / at risk)
   │                 │  ├── Work items (queue, assignee, priority, deps)
   │                 │  ├── Reservations ──► Resource (capacity / availability)
   │                 │  ├── Operational timeline (business history)
   │                 │  └── Links
   │                 │            │
   │                 │            ├── Project (existing, optional context)
   │                 │            ├── Workflow run (existing) ──► Artifact (existing)
   │                 │            └── Decision / Review / QA (existing or proposed)
   │                 ▼
   └─────────── Calendar rules, business hours, time zone

  Business event ──► Rule evaluation ──┬──► work item / state change / commitment
        ▲                                ├──► reservation / commitment / escalation
        │                                └──► workflow run request (outbox)
        │
  Trigger (time schedule or event filter) ──► Rule evaluation
```

A business event never holds a domain model object. It carries an id, type,
references, a safe payload and a correlation id. Rules resolve current state
from the store when they run, so a delayed or replayed event evaluates against
current facts and stays idempotent.

### 4.3 Operation, work item, workflow run and artifact

These four concepts are often confused. The boundaries are:

| Aspect | Operation | Work item | Workflow run | Artifact |
| --- | --- | --- | --- | --- |
| Question answered | What business outcome is being coordinated? | Who or what needs to act next, by when? | How is a defined piece of work executed? | What content or evidence was produced? |
| Owner | Organization, operation type, coordinator | Organization, queue, assignee | Project (existing) | Project (existing) |
| Lifecycle | Open, working, waiting, fulfilled, closed, cancelled | Open, assigned, in progress, blocked, waiting on decision, done, cancelled | Queued, running, waiting for approval, succeeded, failed, cancelled (existing) | Immutable family/version (existing) |
| Time | Target, deadlines, service window | Due time, escalation time | Created, started, finished | Created |
| Authority | RBAC on operations resources; coordinator is a responsibility label | Assignment is a responsibility label, not a permission | Run start checks `workflow.execute`, scope and project | Artifact routes check artifact and project permissions |
| Can exist without the others? | Yes: an intake or a note may have no run yet | Yes: a call, check or decision may need no run | Yes: a standalone workflow run needs no operation | Yes: a run produces artifacts with no operation link |

The rules that keep the boundary clean:

1. A work item is not a run. One work item can request several runs (for example
   a draft run, a re-run after changes and a final export run). Several work
   items can relate to one run (one prepares inputs, one reviews the output, one
   delivers it).
2. A run is not a work item. A running step has no assignee or queue. When a run
   stops for `human.approval`, the existing approval inbox and decision route
   remain authoritative; operations may show a linked reference and create a
   follow-up reminder, but it must not copy or override the approval decision.
3. An operation is not a project. A project is a workflow and artifact
   container. Operations can span projects or have no project, and multiple
   operations can reference one project (for example one per order or client).
4. An artifact is not a deliverable record. The artifact version is the content.
   A deliverable or commitment fulfillment in operations is a link plus a
   status; it never copies bytes, changes review state or bypasses the artifact
   review gate.
5. Snapshots stay authoritative for a run. Editing operation fields or record
   types after a run starts does not change that run's inputs or package
   snapshot. A changed business input is a new run.

### 4.4 Schedules, triggers, calendars, events and rules are separate

**Approved direction:** keep these time and automation concepts separate.
Combining them is the most likely source of hidden coupling and duplicate
schedulers. The [Phase 3 gate decisions](business-operations-phase0-decisions.md#phase-3-gate-decisions-approved-2026-12-22)
settle the event, rule and trigger contract; P3.1-P3.5 implement it.

| Concept | Question | Owner | Example | Does it start a run? |
| --- | --- | --- | --- | --- |
| **Automation trigger** | When should an automation rule be evaluated? | `AutomationService`, immutable trigger definition in the pinned rule version plus a runtime row for schedule state | Every weekday at 07:00; when an order event arrives; 24 hours before a commitment due time | Only through a rule action that requests a run. |
| **Business calendar / availability** | When is the business or resource able to serve or be used? | `CalendarService`, organization, resource or group | Mon–Fri 09:00–17:00 America/New_York; closed 25 December; room B available 08:00–20:00; technician shift exceptions | No. It constrains windows and conflict checks. |
| **Commitment deadline / service window** | By when must an obligation be met? | `CommitmentService` | Deliver within 5 business days; arrive between 13:00 and 15:00; respond within 4 business hours | No. Timers and rules can react when it becomes due or at risk. |
| **Business event** | What happened that the business should know? | `AutomationService` event log | Order placed, payment failed, appointment cancelled, run failed, deadline missed | No. Event subscriptions may trigger rules. |
| **Rule** | Given an event and current state, what should change or start? | `AutomationService` | If an order is paid and stock is available, create a fulfillment work item and request a packing workflow | Yes, if it has a run-start action. |
| **Workflow schedule** (ordinary workflow scheduling) | When does a workflow run start on a timer? | A trigger action only; package-level schedule metadata is deferred (decision 15; settled in the Phase 3 gate) | Nightly content batch at 02:00 | Yes, directly. It is an automation trigger, not a business calendar. |

Ordinary workflow scheduling is therefore not a separate fifth mechanism. It is a
simple automation trigger whose action is "start this published workflow". A
trigger never stores workflow logic; it names a visible workflow id and version
and an input mapping, and the normal run-start checks apply.

### 4.5 Business events and rules

**Approved for Phase 3 (gate complete 2026-12-22):** the closed contract is in
the [Phase 3 gate decisions](business-operations-phase0-decisions.md#phase-3-gate-decisions-approved-2026-12-22).
The model below is the design direction; the decision record owns the closed
event types, operators, paths, actions, limits, identity and validation rules.
P3.1 is implemented (event log, producer events, Events API and SSE stream,
permission `operations.read`); P3.2 is implemented (versioned rule and trigger
definitions, rule permissions, audit events and read-only dry-run tests); P3.3
is implemented (automation identity designation, asynchronous event-triggered
rule runs, action result tracking and retry); P3.4 is implemented (durable time
trigger runtime, host timer loop with claims/leases/fencing, catch-up policies,
relative references and retries); P3.5 is implemented (minimal rules and failures
UI plus Phase 3 exit proof). Rule evaluation
is not part of write transactions; stored rules evaluate asynchronously against
persisted events or due time slots when their designated active automation
identity is valid.

**Event model (Phase 3).** An append-only organization event log stores facts
with stable dotted types. The initial registry covers existing Phase 1/2
operation, record, party, team, queue, commitment, work-item, decision, link,
run and outbox producer events plus Phase 3 automation events; later phases add
their own registered types (for example `commitment.at_risk`,
`reservation.conflict`, `order.placed` from an integration, `payment.failed`).
Each event carries a subject reference, source, correlation id, idempotency key
and a small safe payload. Rule evaluation reads only references from the event
and resolves current records from the store.

**Rule shape (Phase 3).** Rules are declarative event-condition-action records:

- **Trigger:** one immutable trigger definition per rule version: an exact
  event filter (type, source, optional subject type) or one time condition
  (fixed time, repeat rule, or offset before/after a referenced time such as a
  commitment due time). Runtime trigger rows own scheduling state (§8.2).
- **Conditions:** a bounded AND list of comparisons over declared fields of the
  event subject, linked records, operation, work items, commitments and the
  evaluation time; reservation and calendar paths wait for Phase 5 and Phase 4.
  A small closed set of operators (`==`, `!=`, `<`, `<=`, `>`, `>=`, `contains`,
  `in`, `is empty`, `within business hours`; the last is rejected until a
  governing calendar exists). No loops, no arbitrary expressions, no scripting,
  no dynamic field access beyond declared paths.
- **Actions:** a closed, versioned Phase 3 action set: create, update, transition
  or assign a work item; set priority or due time; move an operation or record
  through an allowed transition; commitment create/due-change/fulfill/cancel;
  emit `notification.requested` (delivery only, §6.3.1); request a workflow run
  with a fixed visible workflow id/version and typed input mapping; escalation
  composed from these primitives (raise priority, create an exception work item,
  request a workflow run, emit a notification event). Each action names its
  target and validates mappings like a workflow connection. Phase 3 excludes
  standalone decision or approval request actions (human-only), reservation
  request actions (Phase 5) and outbound integrations (Phase 6); see the
  decision record for the exact catalogue.
- **Execution identity:** a rule runs as an explicit organization automation
  service identity with least-privilege roles, not as the person who saved the
  rule. Its actions pass the same permission and scope checks as a human or
  agent call with that identity. A rule editor cannot grant the automation
  identity permissions. An action the identity cannot perform fails visibly as
  a rule run failure, not silently.
- **Versioning and safety:** rules are versioned; edits create a new version.
  A disabled rule stops evaluating. Every evaluation records the rule version,
  input event, outcome and action results. A rule cannot call arbitrary URLs or
  tools; outbound action integrations are named and governed separately (§6.5).

**Proposed state transitions.** Each operation type and record type declares its
allowed states and transitions. A transition names required permission
(`operations.write` or a narrower configured action) and optional
guard conditions. The kernel does not force every business into one universal
state machine such as draft/approved/done. Standard kernel fields exist, but
the declared type owns the meaningful states.

**Escalations and exceptions.** A trigger can be a timer on a work item due
time, commitment deadline, reservation start, approval expiry or failed rule
run. The handler evaluates conditions against current state and runs actions.
Missed deadlines, failed payments, cancellations and failed runs are all
business events feeding the same machinery. Failed rule executions and failed
outbox dispatches create a diagnostic occurrence and an operational exception
item so an operator can see and retry them. This avoids a hidden background
failure.

### 4.6 Resources and capacity

**Proposed model.** Anything with limited availability can be a resource, but a
small organization is not forced to create any. Resource kinds are configurable
types with these base shapes:

| Resource type | Capacity shape | Availability source | Notes |
| --- | --- | --- | --- |
| Person (user) | One at a time, optional percentage | Calendar, shifts, out-of-office exceptions, other reservations | A reservation never grants access; it only blocks time. |
| Team | Shared pool, optional headcount limit | Team calendar or member-derived capacity | Assignment to a team queue is different from reserving capacity. |
| Organization agent | One or more concurrent work slots | Agent work policy or explicit capacity | Reservations can block an agent's time; they do not broaden its scopes. |
| Equipment or machinery | Units, concurrent use limit, setup/teardown buffers | Maintenance windows and exceptions | Reservation includes buffer fields. |
| Room or facility | Units or seats | Opening hours and closures | Often combined with a staff and equipment reservation. |
| Vehicle | Units, optional driver requirement | Calendar and maintenance | Demand-based, not forced on every business. |
| Inventory or materials | Quantity per item/location | Current quantity ledger, supplier lead time | Platform holds reservation quantities and links to a stock system of record; it is not an accounting ledger. |
| External provider | Slot or capacity from a supplier | Imported availability or manual | Capability is local coordination; the supplier system stays system of record. |

Availability is computed from: the resource's calendar opening windows; recurring
availability; explicit exceptions (vacation, maintenance, closure); existing
confirmed and held reservations; buffers; and, for inventory, on-hand quantity
minus reservations. All times are stored in UTC with the owning calendar's IANA
time zone; local windows are converted with DST handling defined in §8.1.

Conflict rules are explicit per resource kind: no overlap; bounded overlap
(shared seats); quantity per interval; same-operation allowance (a person may
need to reserve a room they also use for the same operation); and minimum gap or
buffer. A reservation request either confirms atomically or returns a named
conflict with the competing reservation ids and available alternatives when the
caller asks for them. A hold has an expiry; a confirmed reservation persists
until cancelled or fulfilled. Every state change writes a business event and an
audit event where security-relevant.

**Approved (Phase 5 gate, 2026-12-22):** the three resource shapes are calendar
time (people, rooms, equipment, vehicles), quantity (inventory), and external
slot. Do not add a separate reservation system per industry. These shapes and
the rest of the resource and reservation model are approved and implemented; see
the [Phase 5 gate decisions](business-operations-phase0-decisions.md#phase-5-gate-decisions-approved-2026-12-22).

### 4.7 Business-specific entities and attributes

**Proposed record types.** Organizations define their own entity types without
database migrations or code:

```yaml
# Illustrative shape, not a final schema.
key: service_vehicle
version: 3
label: Service vehicle
fields:
  - { name: vin, type: string, required: true, searchable: true }
  - { name: registration, type: string, required: true }
  - { name: capacity_kg, type: number, min: 0 }
  - { name: last_service_on, type: date }
relations:
  - { name: assigned_technician, target: party, cardinality: many_to_one }
states:
  draft: [active, retired]
  active: [maintenance, retired]
  maintenance: [active, retired]
  retired: []
```

Rules for the model:

- Definitions are owned by one organization and versioned. Published versions
  are immutable. An instance records the definition version it was saved under.
  Additive changes keep existing instances readable; breaking changes require a
  new type key or an explicit migration action. The workflow builder's model
  typing gives a useful precedent, but operations definitions have their own
  namespace, validation and versioning.
- Fields have a closed type set: text, long text, number, integer, boolean, date,
  date-time, enum, reference (to a party, record, resource, user or operation),
  and list of a scalar type. No nested arbitrary objects at first; a relation
  covers the common case and keeps validation and indexing tractable.
- The storage has a small indexed kernel per record: id, organization id, type
  key, definition version, status, owner, optional operation id, created and
  updated times, plus a typed JSON payload. Only declared searchable fields get
  extracted index rows. No per-tenant tables, no dynamic DDL, no universal
  entity-attribute-value schema for everything.
- Reserve kernel concepts for cross-cutting behavior (identity, organization,
  state, due times, links, timeline). Industry attributes belong in record
  types; industry behaviors belong in workflows, rules and integrations.
- Validation, limits and sensitivity are explicit: field count, string lengths,
  payload size, list sizes, allowed references, and an optional sensitivity tag
  such as `personal` or `financial` for redaction and export rules. Records never
  store secrets; a field references a connection or vault entry instead.
- Organization-level uniqueness constraints are declarative, for example a
  unique key on `order_number` inside a record type, enforced with a unique
  index table over normalized searchable fields.

### 4.8 Commitments, transactions and the integration boundary

Some business concepts are generic because every business promises, owes and
schedules. Others are domain-specific or must come from a system of record.
**Proposed split for later phases:**

| Concept | Platform ownership | Workflow / integration ownership |
| --- | --- | --- |
| Customer request or intake | Operation + configured record types + intake work item | Forms, portal or integration capture; workflow validates and drafts a response |
| Order | Operation type with order lines as record types; state, commitments, work items | E-commerce/ERP order system is system of record; integration mirrors and maps events; payment/inventory/fulfillment stay external |
| Quote or proposal | Operation + commitment + approval work item + linked workflow run and artifact | Workflow drafts the document; an external CRM or e-sign system may hold acceptance |
| Appointment or reservation | Kernel commitment + resource reservation + calendar conflict rules | External calendar sync integration; workflow can send reminders or prepare notes |
| Contract or service commitment | Commitment with due dates/service windows and evidence links; contract document is an artifact | Contract authoring/approval workflow; e-sign or contract system of record |
| Deliverable | Link between commitment/operation and an artifact version or record | Workflow produces, reviews and exports; artifact review/QA remains authoritative |
| Payment or invoice | Optional record type and commitment (payment due) with event hooks only | Accounting, payment processor and tax systems of record; platform never moves money itself; an action integration can request an invoice or refund through an authorized connection |
| Return, cancellation or refund | Operation/commitment transition, work item, event and rule triggers | External commerce/payment systems execute the refund; workflow handles communication and review |

The platform should not become an accounting ledger, payment processor or clinical
record. Its unique value is coordination across people, agents, resources and
workflow runs. When the platform keeps a copy of external state, the integration
records its source, external id, last sync time and a clear freshness state so
users can see stale data.

## 5. Data ownership and persistence boundaries

### 5.1 Ownership matrix

| Data | Owner (sole writer) | Store | Operations relationship |
| --- | --- | --- | --- |
| Users, organizations, roles, invitations, project memberships and scoped role assignments, service identities, agents, instruction revisions, credentials, sessions, preferences, connection metadata, project grants | Existing security stores | `app.db` | Reads identity and permission facts; never writes them |
| Projects | Existing project store | `runs.db` | References project ids as optional context; never changes project rows |
| Workflow packages and drafts | Catalog and builder | Files under workflow roots | Reads visible catalog to validate a run-start action; never edits packages |
| Runs, steps, run events, run leases, approvals, batches, QA, revisions, decisions, ratings, uploads | Existing conductor and host stores | `runs.db` | References run ids; requests run start through the existing service; observes run lifecycle events |
| Artifacts, versions, lineage, content | Existing artifact store | `runs.db` metadata, files under project directory | Stores artifact/version references; reads content only through artifact API checks; never copies or edits bytes |
| Security audit | Existing audit service | `audit.db` | Submits operational security events through the audit boundary |
| Operations, record types/instances, work items, queues, decisions, commitments, resources, calendars, reservations, triggers, rules, business events, outbox, run/artifact links, operational timeline | New operations store | `operations.db` (approved, decision 2; Phase 1 built) | Owns all operational state |
| Diagnostics | Existing diagnostics store | `runs.db` | Records operational rule/dispatch failures as diagnostic occurrences with links |
| Provider and connection secrets | Python runtime vault | Vault | Never stored in operations records; actions use connection ids and host/runtime mediation |

### 5.2 Storage layout

**Approved (decision 2):** a separate `<data>/operations.db` owned by
`OperationsStore`. A measurement against `runs.db` is optional supporting
evidence, not a prerequisite.

- It keeps operational write transactions off the run store's lock and keeps
  operations tables out of project backup and run queries. A schema change in
  one domain cannot break the other.
- All rows carry `organization_id` and are filtered by the active organization.
  Operation ids, work item ids, reservation ids and similar use distinct opaque
  prefixes (`op_`, `wi_`, `res_`, `rsv_`, `rule_`, `evt_`), following the existing
  id style. No client parses ids.
- Cross-store references are plain ids, not cross-database foreign keys. A
  missing run or project is a visible broken or stale link, not a cascade delete.
- **Approved (decision 8):** host backup and reset must include `operations.db`,
  and restore must keep organization ids consistent with `app.db` and `runs.db`.
  Project backup keeps its current project-only scope; one project backup cannot
  faithfully restore cross-project operations. Document this project-backup
  limitation; the host coverage is a Phase 1 requirement, not an existing feature.
- Organization removal is soft. Operational rows stay for audit and recovery
  and become inaccessible like other organization data. The local owner reset,
  retention and deletion policy must define whether operational data is removed
  and how audit history stays coherent; Phase 1 defines this with privacy review
  (decision 8).

Proposed table families (illustrative, not a schema commitment):

```text
operations.db
  operation_types, operation_type_versions
  operations, operation_links, operation_timeline
  record_types, record_type_versions, records, record_index, record_relations
  parties
  commitments
  teams, team_members
  queues, work_items, work_item_dependencies, work_item_events
  decisions, decision_records
  resources, resource_availability_rules, calendars, calendar_exceptions
  reservations, reservation_conflicts (or in-row interval data + indexes)
  triggers, rules, rule_versions, rule_runs, rule_run_actions
  business_events, event_deliveries (inbox), outbox
  operations_outbox (run start requests, lease and retry state)
  operation_run_inbox (observed run events, unique by org, run and sequence)
  operation_run_states (last observed run state and pending step per link)
  idempotency_keys (operations scope)
```

Migration 6 adds the three run-start and observation tables above.

### 5.3 Transaction and consistency rules

1. One store writer and immediate SQLite transactions keep operational changes
   atomic inside `operations.db`. A state change, its business event, its
   timeline entry and its outbox rows commit together.
2. Cross-store effects are eventually consistent through the outbox. Starting a
   workflow run, calling an action integration or emitting an external
   notification writes an outbox row in the same transaction as the business
   change. A dispatcher claims due outbox rows with a lease and idempotency key,
   calls the existing host service or governed integration, then records the
   result. Retries are safe and visible; a failed dispatch becomes an operational
   exception, never a silent loss.
3. Links to runs are unique by `(run_request_key)` or
   `(work_item_id, run_id, relation)` so replay cannot create duplicate links.
   The host run start records the durable request key with the queued run in
   `runs.db` in the same transaction, unique per organization; a repeat with the
   same key returns the existing run. Operations outbox rows carry that
   deterministic key (`outbox:<outboxId>` when the caller does not supply one),
   so retries and restarts after an unknown outcome return the same run instead
   of creating a second one.
4. Inbound run lifecycle observation is durable, and the operations store owns
   the inbox table. After a run transition commits, the conductor emits a
   neutral lifecycle notification; the host observer writes it to the
   operations inbox, linked run state and timeline. If the operations store is
   unavailable, the host writes it to a durable owner-only spool file
   (`dataDirectory/operations-run-events.ndjson`) and replays the spool on
   start. Reconciling linked runs from `runs.db` on start fills any remaining
   gap. When dispatch records a link for an existing run, it reconciles that
   run immediately so events observed before the link or missed while the host
   was down reach the linked timeline. Facts are keyed by organization, run id
   and run event sequence so replay is idempotent. Business state never claims a
   run succeeded until the successful transition is observed.
5. There is no distributed transaction and no two-phase commit. Every handler is
   written for at-least-once delivery with idempotent effects. UI actions that
   touch both stores are modelled as one operations command with an outbox
   action, not as two browser calls.
6. Read models for operational views are projections inside `operations.db`
   (or direct indexed queries). A dashboard availability or at-risk flag is
   derived from rows and evaluation time; it never becomes an inconsistent
   second source of truth. Expensive projections can be rebuilt from the event
   log and kernel tables.

### 5.4 Durability of long-running business processes

A long-running process is not a single coroutine or workflow run. Its state is
the durable set of operations, commitments, work items, reservations, triggers,
rules and links. Rules evaluate on events and timers and commit each effect.
The host can stop between any two effects. On start:

1. The operations store opens and runs additive migrations.
2. The timer loop scans due triggers and due timers by indexed `next_due_at`.
3. The outbox dispatcher claims pending actions with an expiring lease and
   removes stale ownership; retries reuse the deterministic request key and
   failures stay visible on the work item and operation run views.
4. The run reconciliation pass reads linked runs in `runs.db` whose state
   differs from the recorded link state and enqueues the missing observed
   events.
5. Late timers are evaluated once with their original due time and current
   state. A missed run of a recurring trigger records lateness and continues from
   the next future slot, or catches up a configured bounded number of periods.

No process-memory timer or background `Task.Delay` is the source of truth. This
matches the existing run lease and resume model without coupling the two loops.

## 6. API and integration considerations

### 6.1 API conventions

The existing host conventions apply unchanged: JSON with camelCase fields, UTC
ISO 8601 times, opaque ids, cursor pagination, RFC 9457 Problem Details with a
stable `code`, `Idempotency-Key` on creates and consequential commands,
`ETag`/`If-Match` on mutable resources such as work items, reservations,
operations and definitions, `X-Request-Id`, SSE for live updates, and no
absolute paths, secrets or provider keys in responses. New routes are version
1 under `/api/operations`; a breaking change later introduces `/api/v2` under
the existing policy.

Thin handlers call operation services. No route lets a client set the owning
organization directly: the active organization is resolved from the caller,
following the existing isolation rule. Cross-organization ids return 404.

### 6.2 Proposed route families

Each resource family is illustrative. Names are not finalized; the families are
the important part for review. Phase 1 uses only the approved permissions in
decision 10. Phase 3 adds the events and rules route families with human-only
rule permissions; route families for resources, reservations and integrations
remain later-phase proposals requiring phase-gate review.

| Route family | Purpose | Main permissions (Phase 1 approved or later proposed) |
| --- | --- | --- |
| `/api/operations/record-types`, `.../operation-types` | List, create, read, version, validate and disable organization definitions | `operations.definitions.read`, `operations.definitions.manage` |
| `/api/operations` | Create, list, filter, read, update, transition and close operations | `operations.read`, `operations.write` |
| `/api/operations/{operationId}/records` | Typed business records attached to an operation; search by indexed fields | `operations.read`, `operations.write` |
| `/api/operations/{operationId}/commitments` | Promise, change due time, mark fulfilled, cancel, list at-risk | `operations.read`, `operations.write` |
| `/api/operations/{operationId}/timeline` | Ordered operational history, cursor or SSE | `operations.read` |
| `/api/operations/work-items` | Create, list, read, update, transition, complete, cancel; filter by queue, assignee, due, status, operation | `operations.read`, `operations.work.write`, `operations.work.assign` |
| `/api/operations/work-items/{id}/decision` | Human-only standalone approve/reject/request-change decision | `operations.decision.review` |
| `/api/operations/work-items/{id}/runs` | `POST` queues a published workflow run request through the operations outbox; `GET` lists linked run state (including failed and waiting runs) and outbox requests. Request time records the actor and checks project `workflow.execute`; dispatch re-checks the recorded actor through `IHostRunStarter` and never escalates privilege. Workflow approvals stay in the existing approval inbox and routes. | `operations.read` (GET), `operations.work.write` (POST) plus project `workflow.execute` at request time |
| `/api/operations/{operationId}/runs` | `GET` lists linked run state and outbox requests for an operation; the existing `POST` starts and links a run directly | `operations.read`, `operations.write` |
| `/api/operations/work-items/{id}/evidence` | `GET` resolves linked artifact evidence for a work item (direct links or owning-operation links) with existing project visibility checks; unresolved references return an unavailable marker without other-organization metadata | `operations.read` |
| `/api/operations/{operationId}/evidence` | `GET` resolves linked artifact evidence for an operation with the same project visibility checks | `operations.read` |
| `/api/operations/work-items/{id}/timeline` | `GET` lists work-item timeline entries including linked run transitions, artifact links, decisions and completion evidence references | `operations.read` |
| `/api/operations/queues` | List, read and manage queues; queue items view | `operations.read`, `operations.work.assign` |
| `/api/operations/calendars`, `.../resources` | Calendars, business hours, exceptions, resources, capacity | `operations.read`, `operations.resources.manage` |
| `/api/operations/resources/{id}/availability` | Computed availability and conflicts in a range | `operations.read` |
| `/api/operations/reservations` | Hold, confirm, move, cancel, fulfill; conflict result with alternatives | `operations.read`, `operations.reservations.write` |
| `/api/operations/rules`, `.../triggers` | Rule versions, validation, enable/disable, test evaluation; triggers | `operations.rules.read`, `operations.rules.manage` (both human-only) |
| `/api/operations/events` | Query business events and rule runs; SSE subscription | `operations.read` |
| `/api/operations/views/today`, `.../overdue`, `.../at-risk` | Operational visibility queries over current state | `operations.read` |
| `/api/operations/integrations/...` | Connection grants, inbound endpoint registration and event mapping (host-owned direction; Phase 6 complete) | `operations.integrations.manage` (Phase 6, human-only) |

Examples of command contracts, shown to expose the design issues rather than to
fix a final shape:

Work item with optimistic concurrency and idempotency:

```http
POST /api/operations/work-items
Idempotency-Key: intake-01J...

{
  "operationId": "op_01J...",
  "queueId": "queue_support",
  "kind": "task",
  "title": "Call customer about delayed delivery",
  "priority": "high",
  "dueAt": "2026-12-22T17:00:00Z",
  "completionCriteria": "Customer confirms a delivery option.",
  "links": [{ "relation": "evidence_for", "targetType": "commitment", "targetId": "cmt_01J..." }]
}
```

Reservation with conflict result:

```http
POST /api/operations/reservations
Idempotency-Key: reserve-01J...

{
  "resourceId": "res_van_7",
  "startAt": "2026-12-22T08:00:00Z",
  "endAt": "2026-12-22T12:00:00Z",
  "quantity": 1,
  "operationId": "op_01J...",
  "holdMinutes": 15
}
```

A conflict response uses 409 with `code: "operations.reservation-conflict"` and
IDs of competing reservations; no partial reservation is written. A list of
alternatives is a separate query, so a conflict response stays small.

### 6.3 Operational visibility

This is a primary product outcome, not only an API feature. Proposed views share
one read model and query contract:

| Question | View | Source facts |
| --- | --- | --- |
| What needs to happen today? | Today view by user, role, queue or operation | Work items due today in the user's organization, grouped by local business calendar; commitments due; reservations starting; approvals waiting in linked runs |
| What work is overdue? | Overdue queue and count | Work items with `due_at < now` and non-terminal status; overdue standalone decisions |
| Which commitments are at risk? | At-risk commitments | Commitments near due time with incomplete prerequisites or explicit risk state; breach after due; service-window conflicts |
| Who or what is responsible? | Work item and operation detail | Assignee/queue/coordinator (responsibility), linked runs and latest run actor (execution attribution); responsibility never implies permission |
| What resources are unavailable? | Resource calendar and availability | Calendars, exceptions, reservations, capacity and conflicts |
| Which workflows have failed? | Failed runs and failed rule actions linked to operations | Run status links; rule run failures; outbox failures |
| Where are bottlenecks? | Queue aging, overdue by queue, waiting time, upcoming capacity | Computed from timestamps, queue transitions and commitment states |
| What requires human intervention? | Decisions, waiting approvals and exception work items | Standalone decisions, linked `waiting_for_approval` runs, failed-rule exception items |

UI surfaces: an **Operations** landing/today view, operation detail with timeline
and links, queue and work-item pages, a resource calendar, a rules and failures
page, and an expanded approval inbox that still distinguishes run approvals
from standalone decisions. The UI hides controls from returned permissions, but
the API remains authoritative. Existing run, artifact and project pages gain
links to related operations where the caller can see them; they do not embed
operation data without an API check.

### 6.3.1 Alerts and notification boundary

Operational alerts are derived from current state, not a second stored source of
truth. In-app attention items appear as counts, badges and filtered views for
overdue work, at-risk or breached commitments, unclaimed queue items, waiting
decisions, failed rules or outbox actions, failed linked runs and reservation
conflicts. A rule may raise priority, create an escalation work item or emit an
alert event, but a stale alert disappears when the underlying condition clears.

Out-of-app delivery (email, SMS or chat message) is a notification event
written to the outbox and delivered by an `action` integration with an explicit
connection grant. **Approved direction (decision 15):** the platform emits
notification events and integrations deliver them; do not build a messaging
product. Signed outbound webhooks are deferred until concrete demand and a
signing, retry, rotation and rate-limit design exist. The platform does not
store delivery credentials. Alert and notification events in the event log trigger delivery
and deduplication; they are not a stored alert-state source of truth.
Notification events are deduplicated per subject and condition key, and delivery
failure creates a visible exception, not a silent loss. Which alert defaults an
organization uses is configuration, not hardcoded SLA behavior.

### 6.4 Events API and SSE

- Query: `GET /api/operations/events` with type, subject, source and time
  filters; cursor pagination; safe payload only. Business events are visible to
  callers with `operations.read` in their organization.
- Stream: an organization-scoped SSE endpoint streams new operational events and
  work-item/queue changes with `Last-Event-ID` semantics like run events. It is
  read-only and does not replace polling as the recovery path.
- Rule evaluation runs asynchronously after the event commits; the API never
  executes arbitrary rule logic inline in the write transaction. A rule test
  endpoint evaluates a rule version against a sample event in a read-only dry
  run and reports conditions and planned actions without side effects.
- External webhooks are not an outbound notification product in phase 1. The
  platform can emit notification events; delivery by email/SMS/chat is an
  integration action (§6.3.1). Signed outbound webhooks are deferred until
  concrete demand and a signing, retry, rotation and rate-limit design exist
  (decision 15).

### 6.5 Integrations: inbound and action kinds

**Existing:** the catalog is inference and media only. Operations need a
second, separate integration surface, not a widened `inference` schema.

**Proposed integration kinds** (separate schema versions and adapters):

| Kind | Direction | Examples | Contract |
| --- | --- | --- | --- |
| `source` (inbound webhook or poll) | External to platform | Store order created, payment failed, calendar changed, form submitted, email received, ERP stock update | Signature or auth verification; event type mapping; idempotency key; normalization into a business event; rate and replay protection |
| `action` (outbound action) | Platform to external | Create invoice draft, send email/SMS, create calendar event, update CRM ticket, request refund, check stock | Named operation, typed input/output, connection and credential reference, idempotency where the provider supports it, bounded timeout, result and error mapping |

Design constraints:

- **Systems of record stay external.** The platform does not hold money, move
  payments, issue tax documents, replace an EHR or promise real-time stock
  truth. Integrations mirror what is needed for coordination and mark freshness
  and external ids.
- **Connections and secrets reuse the existing model.** A user or organization
  owns connection metadata; the secret stays in the runtime vault; project or
  organization grants govern use. Operations records never contain credentials.
  **Approved direction (decision 15):** use organization-scoped connections for
  automation that must outlive an individual user. Ownership, grant and schema
  details require review before Phase 6.
- **Action authorization is explicit.** A rule action names an allowed
  integration operation and a connection grant, and executes under the
  automation service identity. A rule cannot call an arbitrary endpoint or pass
  a credential. The integration adapter validates the operation against its
  declarative definition.
- **Inbound processing is untrusted input.** Verify the signature or secret,
  apply size and rate limits, reject unknown mappings, deduplicate by provider
  id, normalize to a safe business event, and never let an external payload
  choose organization id, actor or permission. Suspected spoofed or invalid
  events are audited and rejected.
- **Where the code runs — approved direction (decision 15):** host-owned inbound
  endpoints and action orchestration in the operations module, with the runtime
  owning provider-specific protocol adapters and secret access. This avoids
  exposing the internal runtime admin surface and keeps authorization and audit
  in one process. The direction requires a security review before Phase 6
  implementation.
- **Side effects are not automatic retries.** A non-idempotent action (charge,
  send, refund) retries only when the provider idempotency key makes it safe,
  or pauses as an exception work item for a human. The platform does not guess
  whether a timed-out refund happened.

### 6.6 MCP considerations

MCP adds no authority and no state. If operational capabilities are exposed
later, they follow the existing gateway rules: generic tools over host `/api`,
no database access, no separate catalog, no approval decisions, per-call host
RBAC and scope enforcement, and user confirmation for consequential writes.
Potential generic tools (later, not now): list/get operations and work items,
create/update work item when the caller has permission, list queues and
  calendars, list availability and request a reservation, list events. The MCP
  tool catalog never means every identity can use every tool. Agent tokens need
  a separate scope decision and security review before any work-item write tool
  is offered to them (decision 6).

## 7. Authorization and audit requirements

### 7.1 Tenant and scope rules

- Every operations row belongs to exactly one organization and every read or
  write resolves the caller's effective active organization or bound service
  organization. Cross-organization ids return 404; missing permission returns
  403. This matches the existing route policy and isolation rules.
- Operations are organization-scoped resources. A link to a project does not
  move an operation into project scope; links never change ownership,
  authorization or visibility (decision 3). Operations permissions join the
  existing central RBAC policy and permission catalog (decision 10); credential
  scopes remain a separate narrowing gate. Phase 1 `operations.work.write`
  applies at organization/project scope (decision 9).
- Assignment, being a coordinator, or being a requestor is responsibility data,
  not permission. It does not let a viewer edit, a contributor approve or an
  agent bypass its scopes.
- Denied attempts keep the existing error shape and audit behavior. New routes
  enter the central default-deny route map before handlers are added; an
  unregistered operations route is denied.

### 7.2 Permission set and role placement

The seven Phase 1 permission names are **approved (decision 10)** and implemented
in the central RBAC policy and permission catalog. Credential scopes remain a
separate narrowing gate. The Phase 3 gate approves only `operations.rules.read`
and `operations.rules.manage`; they are human-only and are implemented in P3.2,
with the P3.5 UI using both. The other later permissions below remain
**proposed later-phase** and
deferred. Check permissions in handlers and the route map.

| Permission | Meaning | Natural roles |
| --- | --- | --- |
| `operations.read` | Read operations, records, work items, queues, calendars, availability, rules and events in the organization | All built-in roles |
| `operations.write` | Create and update operations, records and commitments; perform allowed transitions | Manager, Administrator, Owner |
| `operations.work.write` | Create and update work items, progress them, add notes and complete them | Contributor, Manager, Administrator and Owner in the first slice; organization/project role scope (decision 9; no item-level restriction) |
| `operations.work.assign` | Assign or reassign work items and manage queue routing | Manager and above |
| `operations.decision.review` | Decide standalone human approval requests | Manager and above; human-only (decision 7); a future policy change requires a separate decision |
| `operations.reservations.write` | Hold, confirm, move, cancel, fulfill and mark no-show for reservations | Manager, Administrator, Owner |
| `operations.resources.manage` | Manage resources, capacity, calendars, business hours and closures | Manager and above, or a narrower scheduler role in a later design |
| `operations.rules.read` | Read rules, versions, triggers, runs, action results and failures | Manager and above; organization-scoped and human-only (no Viewer, Contributor, agent or service token) |
| `operations.rules.manage` | Create, edit, validate, test, enable, disable and retry rules and triggers | Administrator and Owner; organization-scoped and human-only; never granted to service identities or agents |
| `operations.definitions.read` / `operations.definitions.manage` | Read or change operation and record type definitions | Manager+ read; Administrator and Owner manage |
| `operations.integrations.manage` | Register inbound sources, map events and grant action connections | Administrator and Owner; human-only |

Phase 1 adds exactly the seven approved permissions in decision 10. Do not
reduce or expand that set without a new decision. Adding permissions does not
add custom roles; built-in roles remain the only roles (decision 15).
Later-phase permissions are added only with their phase-gate review. The Phase 3
gate approves only `operations.rules.read` and `operations.rules.manage` for
P3.2; Phase 4 approves `operations.resources.manage`; Phase 5 approves
`operations.reservations.write`; Phase 6 approves
`operations.integrations.manage`. All later permissions are human-only unless
their gate says otherwise.

**Phase 1 authorization scope (decision 9):** current RBAC checks organization
and project role grants and has no per-item assignee, queue or creator
condition. `operations.work.write` applies to every work item in that role's
organization or project scope, not only items assigned to the contributor. Do
not describe assignee-only, queue-only or creator-only writes as available. A
later item-level policy needs a named authorization mechanism, a migration plan
and tests.

### 7.3 Agents, service identities and automation identities

- **Agents (existing):** an agent is a service identity with a profile, linked
  project roles, and tokens carrying `read` and `agent`. The `agent` scope
  currently excludes project/record writes and approval. **Approved (decision
  6):** agents cannot write business data in the first slice, and existing agent
  scopes are not widened. Any future work-item write scope requires a separate
  security review. One later option is a dedicated narrow scope that allows only
  work-item read/progress on assigned items and never decisions, rules,
  reservations, definitions, exports or approvals. Do not silently widen
  `agent`.
- **Plain service identities:** keep `read`, `run` and `approve` scopes. The
  Phase 3 gate adds one designated organization automation service identity per
  organization; it uses existing built-in roles, gets no admin, approve or audit
  scope, is human-designated with `operations.rules.manage` and
  `organization.service_identities.manage`, and cannot read or manage rules or
  approve decisions. Any later work-item automation needs an explicit operations
  permission and scope design with the same security review; it is not part of
  Phase 1.
- **Rule automation identity:** settled in the [Phase 3 gate decisions](business-operations-phase0-decisions.md#phase-3-gate-decisions-approved-2026-12-22)
  (§1). It is one human-designated, least-privilege organization service
  identity, pinned per rule version, and cannot approve decisions or approvals,
  read or manage rules, or hold admin, approve or audit scopes.
- **Human-only operations:** rule and trigger reads and management, definition
  publishing, inbound integration registration, connection grants and decisions
  remain human-only unless a later security design changes them. Agent tokens
  never carry `admin`, `approve` or audit scopes.

### 7.4 Collaboration without authorization gaps

Multiple humans and agents share an operation by acting through their own
credentials:

1. The operation and its work items are organization data. Each caller must have
   access through roles and scopes; seeing an operation in a queue does not grant
   edit rights.
2. Assignment is a routing and responsibility claim made by a caller with
   `operations.work.assign`. The assignee can only act on the item under its own
   permissions. Phase 1 assigns work to a person, team or queue (decision 12);
   agents cannot write business data (decision 6). If agent assignment is added
   later, an assigned agent still cannot approve a decision or write an artifact
   directly unless its scopes and roles allow it.
3. Agents use the same host API and MCP as humans for existing platform
   behavior. Their run starts record the existing attribution fields. Agents do
   not perform operations writes in Phase 1 (decision 6); any later authorized
   operations action records the service identity, linked agent id, delegating
   user and correlation id.
4. Human approval gates in runs stay human-only for agents. If a run started by
   an agent stops for approval, a person decides in the existing inbox; the
   operation timeline shows the waiting state and the resulting decision
   reference, never a substitute actor.
5. A rule or workflow action initiated on behalf of an operation records the
   full delegation chain: triggering actor or external event, rule version,
   automation service identity, and the run or action it requested. An external
   event has no human actor; the chain shows the integration source and signed
   event id.
6. Concurrency does not bypass authorization: two assignees cannot claim one
   item through a stale ETag, and a completion write cannot overwrite a newer
   state. Conflicts return 409/412 with the current state.

### 7.5 Audit and operational history

Two different records serve two different purposes:

| Record | Purpose | Store | Content |
| --- | --- | --- | --- |
| Security audit | Prove who did what to protected resources, detect abuse, support compliance | Existing hash-chained `audit.db` | Actor, delegation, target, action, outcome, safe metadata; no content, secrets or full PII payloads |
| Operational timeline | Show users the business history of an operation | Operations store (append-only timeline and business events) | Business summaries, state changes, assignments, links, decisions, run and artifact references |
| Diagnostics | Operational failure investigation | Existing diagnostics store | Rule run failures, outbox dispatch failures, integration errors; fingerprinted occurrences |

The existing `storyforge.audit/v1` category list is closed. **Approved (decision
11):** add a new `operations` category in a compatible contract update. Preserve
the existing hash chain, actor types, delegation, redaction and mandatory/optional
event behavior. The full event list and safe metadata are in the [Phase 0
decision record](business-operations-phase0-decisions.md#11-audit-contract).

### Phase 1 mandatory events (approved, decision 11)

| Family | Mandatory event names | Requirement |
| --- | --- | --- |
| Definitions | `operations.definition.published`, `operations.definition.disabled` | Mandatory on successful publish/disable. |
| Operations | `operation.created`, `operation.updated`, `operation.closed`, `operation.cancelled` | Mandatory for consequential mutations; routine reads and timeline-only notes are excluded. |
| Work items | `work_item.created`, `work_item.assigned`, `work_item.reassigned`, `work_item.completed`, `work_item.cancelled` | Mandatory for create, assignment, reassignment, completion and cancellation. |
| Decisions | `decision.recorded` | Mandatory; the actor must be the human decider. |
| Links | `operation.link.created`, `operation.link.removed` | Mandatory when a contextual link is created or removed. |
| Run requests (Phase 2) | `operation.run.requested` | Mandatory when a new outbox run request is recorded; duplicates and replays do not record a second event. |
| Run dispatch (Phase 2) | `operation.run.dispatched`, `outbox.dispatch.failed` | Optional best effort for dispatch success and failure; failures also stay visible in outbox state and timeline. |

Consequential mutations must not succeed if their mandatory audit event cannot be
durably recorded, following the existing audit preflight and durable spool/rollback
behavior. Safe metadata is limited to identifiers, type keys, versions, state
names, counts, relation names, changed-field names, decision outcomes and reason
codes. Never include personal fields, free text, prompts, secrets or artifact
content. The per-event metadata table is in the [decision record](business-operations-phase0-decisions.md#11-audit-contract).

### Later-phase event families (not implemented in Phase 1)

These event families are documented for later phases and require their phase-gate
reviews before implementation:

| Operational action | Later-phase event names | Requirement |
| --- | --- | --- |
| Create, move, confirm or cancel a reservation; change resource or calendar | `reservation.created`, `reservation.changed`, `reservation.cancelled`, `resource.changed`, `calendar.changed` | Phase 5: mandatory. |
| Create, edit, enable or disable a rule or trigger | `rule.published`, `rule.enabled`, `rule.disabled`, `trigger.changed` | Phase 3: mandatory; see the decision record for metadata and definition-vs-runtime ownership. |
| Designate, change or clear the automation identity | `automation.identity.changed` | Phase 3: mandatory. |
| Rule evaluated an action | `rule.action.executed` / `rule.action.denied` | Phase 3: mandatory for action side effects and denials; no event for dry-run tests or condition-only evaluation. |
| Inbound integration event accepted or rejected | `integration.event.accepted` / `integration.event.rejected` | Phase 6: mandatory for accepted, duplicate and rejected inbound events, including signature/verification failures, limits and disabled endpoints. |
| Integration connection, grant or endpoint changed; action queued, succeeded, failed or unknown; exception resolved | `integration.connection.changed`, `integration.grant.changed`, `integration.endpoint.changed`, `integration.action.queued`, `integration.action.succeeded`, `integration.action.failed`, `integration.action.unknown`, `integration.action.exception.resolved` | Phase 6: mandatory; safe identifiers, state/operation/reason codes and counts only; no secrets or payloads. |
| Rule run failed | `rule.run.failed` | Phase 3: optional best effort plus diagnostic occurrence. |
| Query or export operational data at scale | `operations.data.exported` | Later phase: mandatory for export after phase-gate review. |

The Phase 3 gate decisions settle the rule and trigger audit event names,
requirements and safe metadata in the [decision record](business-operations-phase0-decisions.md#phase-3-gate-decisions-approved-2026-12-22).
They also add `automation.identity.changed`. Calendar, resource, reservation and
integration event families still require their phase gates.

Metadata stays identifiers, counts, state names and safe values. A record field
marked `personal`, free text, prompt content and artifact content never go into
audit metadata. Correlation ids connect audit, business event, rule run, run
and diagnostics without duplicating content. Audit stays separate from
operations: a failed audit write follows the existing preflight and durable
outbox/rollback policy for mandatory actions, while optional timeline or
notification failures never block a user's work. Decision 11 does not approve
mandatory audit names for record, party, team, queue or commitment changes;
see the open items in the decision record.

### 7.6 Data sensitivity and privacy

- Records can hold personal or confidential information. The platform provides
  organization isolation, role checks, sensitivity tags, safe audit metadata,
  export controls and deletion/retention hooks; it does not by itself make a
  deployment HIPAA, GDPR, PCI or SOC 2 compliant.
- Clinical, payment-card and identity-document data should stay in the relevant
  system of record or be reduced to references unless the deployment explicitly
  configures and protects it. Field-level access control and custom roles remain
  deferred (decision 15).
- Secrets never belong in operations records. Sensitive integrations use
  connection ids and the vault.

## 8. Scheduling, event and execution lifecycle considerations

### 8.1 Time model

All stored timestamps are UTC ISO 8601. Local meaning comes from explicit
definitions, never from the server's operating-system time zone:

- **Approved direction (decision 15, Phase 4 review):** an organization has one
  default IANA time zone (for example `America/New_York`) as an organization
  setting. Existing user `timezone` preferences remain display preferences and
  do not define business hours. Decide whether holiday datasets are bundled or
  imported before Phase 4.
- A calendar stores its own IANA time zone, recurring weekly windows, date
  overrides and dated exceptions. Business hours, holidays and closures are
  calendar data; holidays are not hardcoded. An operator can enter closures or
  import them through a calendar integration.
- A commitment stores an instant deadline or a service window with a calendar or
  zone reference. "Within 5 business days" is evaluated against the calendar
  that governs the commitment, not a fixed 120 hours.
- A reservation stores UTC start/end instants plus its governing calendar/zone
  for display and DST-safe edits. Inventory quantity reservations may omit time
  and use a quantity interval instead.
- Rule timers store their next due instant in UTC. Recurring triggers compute the
  next instant from the trigger's schedule and zone.

DST policy must be explicit:

- A nonexistent local time (spring forward) resolves to the next valid instant
  within the same window, or the window starts at the first valid instant. A
  repeated local time (fall back) resolves to the first occurrence unless the
  definition says the second. These rules belong to the calendar library and
  are tested with a real DST zone.
- Window boundaries that fall on a skipped or repeated hour are materialized
  once per period. A continuous window that crosses DST must keep its absolute
  duration or wall-clock end as defined; do not silently shift both endpoints.

### 8.2 Automation trigger lifecycle

The pinned rule version owns the immutable trigger definition (kind, filter or
schedule/time condition, IANA zone, relative reference). The durable trigger row
owns runtime fields only: rule id/version pin, enabled flag (mirrors rule
status), indexed `next_due_at`, `last_fired_at`, catch-up policy and limit,
retry policy, owner, state, claim owner/token/expiry, claimed slot and safe
failure/skip summary. The Phase 3 decision record §4 owns the exact fields and
limits.

**P3.4 implemented:** migration 10 extends `triggers` with runtime state and
adds `trigger_fires` with unique `(trigger_id, scheduled_for)`. Relative triggers
accept an optional `referenceId` that binds the referenced work item or
commitment; if it is absent, the target is inferred from literal action targets
or condition subjects. A relative trigger with a missing reference at enable
fails with `reference.missing` and a `trigger.failed` event. At evaluation a
missing or changed reference compares against `scheduled_reference_at`; the
rule run records `not_matched` with outcome `reference_skipped` and failure code
`reference.missing` or `reference.changed`, and the trigger is cancelled without
an exception work item. Stale lease reclaim rotates the fencing token, so an
expired worker cannot commit rule run completion or actions. Retry backoff is
`min(retry_base_seconds * 2^(attempts-1), 300)`; `action.denied` is not retried
automatically, and an exhausted trigger can be retried manually. The timer loop
runs once at host start and then on `STORYFORGE_OPERATIONS_TIMER_SECONDS`
(default 15, valid 5-60). `PATCH /api/operations/triggers/{triggerId}` updates
catch-up and retry settings and `POST /api/operations/triggers/{triggerId}/retry`
requeues a failed time trigger; both routes require
`operations.rules.manage`, an `Idempotency-Key`, optional `If-Match`, and write
mandatory `trigger.changed` audit with rollback.

**P3.5 implemented:** the operations UI adds `/operations/rules` (Rules and
failures) with rule and version lists, enable/disable controls, a dry-run test
form, trigger status with failed diagnostics links and manual retry, rule runs
with action results and exception links, failed rule runs, failed triggers and
failed outbox requests linked to operations, and recent operations events.
Manage controls are hidden when the session lacks `operations.rules.manage`.
`GET /api/operations/failures` is a human-only `operations.rules.read` route
that returns failed rule runs, failed triggers, failed outbox requests linked to
operations and `asOf`. The Phase 3 exit proof uses the existing fake runtime and
stores to prove event and time rules start one workflow run through the outbox,
duplicate ticks, retries, restarts and replay create no second run, missed slots
follow the stored catch-up policy, failed rules and actions create a diagnostic
occurrence, exception work item and visible state, rules cannot exceed the
automation identity, approve decisions or approvals, or manage rules or
definitions, and cross-organization denial and audit metadata stay safe.

The time trigger states are `scheduled` (waiting for next due time), `due`
(claimed for evaluation), `running` (rule evaluation in progress), `succeeded`
(one-shot completed; a recurring trigger returns to `scheduled` after a
successful run), `failed`, `disabled` and `cancelled`. The timer loop:

1. Starts once at host start and then runs on a configurable interval (default
   15 seconds, valid range 5-60 seconds). It reads enabled rows with
   `next_due_at <= now` through the indexed query.
2. Claims a bounded batch (default 20) in one immediate transaction, setting
   `status=due`, a new unique `lease_token`, `claimed_by`, `claimed_at`,
   `claimed_scheduled_for` and `lease_expires_at` (default 30 seconds). A
   second tick or stale process cannot claim a live lease.
3. Stores the claimed slot and computes the next due instant with or before the
   claim, so a crash does not loop forever on the same slot. The fire key
   `(trigger_id, scheduled_for)` is unique.
4. Moves `due` to `running` only while the token matches and the lease is
   unexpired, then evaluates the rule against current state in a short
   transaction and records the rule run, actions, outbox rows, timeline entries
   and next due instant. The commit transaction compares the token and lease; a
   lost or expired lease aborts with no side effects. Lease renewal extends
   expiry only for the same token; reclaim rotates the token.
5. Marks a recurring trigger `scheduled` for its next slot or a one-shot trigger
   `succeeded`. A rule failure marks the trigger and rule run `failed` and
   creates an operational exception; retry policy is per trigger (bounded
   retries with backoff or manual retry).

Missed periods while the host was down follow the trigger's stored catch-up
policy: `latest` (default: evaluate only the most recent missed slot once and
record older missed slots as skipped), `skip` (evaluate no missed slot and
record the skipped count), or bounded `all` (evaluate up to N missed slots
oldest first and record any excess as skipped). The policy is stored on the
trigger; the platform never runs an unbounded catch-up storm.
`trigger.slot_skipped` is the authoritative missed-slot record (one bounded
event per resolution with count and first/last skipped instants); trigger
history, diagnostics and the failures view link to it. See the decision record
§4 for the event key and payload.

A time trigger does not execute a workflow inline. Its rule actions may request a
run through the outbox. This keeps timer latency and rule evaluation small and
reuses the durable run queue and leases.

### 8.3 Event pipeline and rule evaluation

```text
Internal action (operation, record, work item, decision, link, run transition)
        │  same DB transaction
        ▼
  business_events row (append-only, unique event key)
        │  after commit
        ▼
  event subscriptions / trigger filters
        │  enqueue evaluation
        ▼
  rule_runs row (claimed with lease token, unique by rule version + trigger_or_event_key)
        │  evaluate conditions against current state
        ▼
  actions in one transaction: state change + business_event + timeline + outbox
        │
        ├── outbox: request workflow run (host run API, durable request key)
        ├── outbox: action integration call (connection grant, automation identity)
        └── outbox: notification event

External inbound integration
        │ verify, dedupe, map
        ▼
  business_events (source=integration) ──► same pipeline

Workflow run lifecycle (existing runs.db)
        │ host observes run transition after commit
        ▼
  operations inbox (durable, unique by run id + run event sequence)
        │
        ▼
  business_events (source=run) ──► same pipeline or link reconciliation
```

Delivery is at least once; effects are idempotent:

- Each business event has a unique key from its producer (for example
  `run:<runId>:<sequence>`, integration provider id, or generated command id).
  Duplicate delivery is discarded and counted.
- Each rule evaluation is uniquely keyed by `(rule_version, trigger_or_event_key)`.
  `trigger_or_event_key` is the business event key for event triggers or
  `trigger:<triggerId>:<scheduledFor>` for time triggers (decision record §4).
  A replayed event does not create a second work item or a second run request.
- Outbox rows are unique on the deterministic request key. The host run start
  stores the durable run request key with the queued run, so a retry after
  restart returns the existing run. Action integrations require provider
  idempotency or become manual exceptions after an unknown outcome.
- A rule condition reads current state. A late event can therefore produce a
  different, still valid outcome than an on-time event; the rule run records the
  state version/time it read.
- Rule failures are visible: the rule run, trigger, diagnostic occurrence and an
  operations exception item show what failed, which action failed and whether
  retry is safe. Silent drops are not acceptable.

### 8.4 Restart, lease and failure survival

- **Host stop between business change and outbox dispatch:** the outbox row is
  durable; the dispatcher sends it on restart or when retrying.
- **Host stop during rule evaluation:** the trigger/rule run claim expires; the
  recovery pass re-evaluates idempotently. A partially written transaction is
  rolled back by SQLite. No half-state business change is committed without its
  event and outbox rows.
- **Host stop during run start request:** the outbox row keeps the same
  deterministic request key. The durable run request key makes a retry after
  restart return the existing run and records the link without a duplicate.
  A request without a durable key stays an operator exception and is reconciled
  from recorded request fields, not retried blindly.
- **Run finishes while the host or operations store is down:** reconciliation
  scans linked runs and observed-event gaps on start and periodically, so the
  business state catches up without a broker.
- **Database corruption or restore:** host backup must include `operations.db`
  and `runs.db` together (approved requirement, decision 8, implemented and
  documented in Phase 1; current backups do not include `operations.db`). After
  restore, reconciliation verifies links; missing
  external artifacts stay visible as stale links rather than disappearing.
- **Stale lease:** every claim (trigger, rule run, outbox, inbox batch) has an
  owner id, expiry and, for triggers and rule runs, a fencing token. A live
  lease blocks duplicate work; an expired lease can be reclaimed by the single
  host after restart, which rotates the token. The commit transaction compares
  the token and expiry, so a worker that lost its lease cannot commit after
  reclaim. This mirrors `run_leases`.

### 8.5 Work item and commitment lifecycle

A work item is deliberately independent of a run's states:

```text
                 ┌──► blocked ◄──┐
                 │       │        │
open ──► assigned ──► in_progress ──► done
  │          │            │
  │          ├──► waiting_for_decision ──► in_progress / cancelled
  │          └──► cancelled
  └──► cancelled
```

- **Open:** created, no assignee; may sit in a queue.
- **Assigned:** assignee principal recorded with assignment actor/time; unassigned
  returns to open/queue.
- **In progress:** the assignee is working. Starting can be explicit or implicit
  on the first progress update.
- **Blocked:** a named dependency (another work item, a decision, a run, an
  external event) is not satisfied; a prerequisite work item or blocked reason
  records why. Unblocking re-checks dependencies; it is not automatic permission
  to complete.
- **Waiting for decision:** linked standalone decision or linked run approval is
  open. The decision is recorded in its own authoritative record; the work item
  observes the outcome. It never stores a duplicate approval decision.
- **Done:** completion requires the declared completion criteria (for example
  required fields, a linked decision, a linked successful run or an attached
  artifact reference). Who can mark done follows permissions; a work item cannot
  be marked done by a caller who lacks `operations.work.write`.
- **Cancelled:** terminal, with a reason.

Dependencies are primitive `depends_on` links between work items. They form a
DAG on creation; cycles are rejected. A prerequisite that is a commitment,
decision or run is represented by a work item that observes that record; a
workflow run is never a dependency node directly, so business visibility stays
in one place. Automated prerequisite checks appear as rules on the dependency
event; they are not a hidden scheduler inside the work item.

A commitment follows a simpler lifecycle: `promised → in_progress → at_risk →
fulfilled | breached | cancelled`. `at_risk` is a derived or evaluated state
(deadline approaching with incomplete linked work, calendar conflict, explicit
flag). `breached` is recorded as a fact after the due instant passes without
fulfillment, even if a later fulfillment happens; both facts stay in history.
Risk rules are configurable per organization and operation type, not hardcoded
SLA numbers.

### 8.6 Safe assignment and reservation under concurrency

**Assignment** uses an expected state or version:

- `PATCH /api/operations/work-items/{id}` with `If-Match` updates only if the
  caller's version still matches; a concurrent assignee change returns 412 with
  the current item. An explicit claim command can be atomic ("claim if open")
  and returns 409 when already claimed.
- Queue routing and assignment are separate: in Phase 1 a user with permission
  routes work to a queue, then a person claims it; Phase 3 rules may assign work
  through the gate-approved action catalogue, but have no unapproved claim
  action. The same transaction that claims records the claim event, assigns the
  principal and enqueues any outbox notification.

**Reservations** need interval conflict safety:

- Every reservation has resource id, quantity, start/end in UTC, status, version
  and a unique idempotency key per organization. Only `held` and `confirmed`
  reservations count as blocking; expired holds stop blocking lazily or by the
  timer loop.
- On create or move, the store opens an immediate SQLite transaction
  (`BEGIN IMMEDIATE`) and runs a conflict query for the same resource (and
  quantity for capacity resources) over the target interval, excluding the same
  operation's allowed overlap and excluding terminal reservations. It also
  checks calendar exceptions and capacity. If no conflict exists, the insert or
  update commits in the same transaction; otherwise it returns 409 with
  competing reservation ids and no write.
- Indexes cover `(resource_id, status, start_at, end_at)` and capacity sums use
  the same predicate. For resources with discrete slots, an optional unique
  slot key prevents double booking; for interval resources the immediate
  transaction plus index is the guard. SQLite has no exclusion constraints, so
  do not rely on a database gap for overlapping windows.
- Multi-resource appointments (a person, a room and equipment together) are one
  reservation set: all checks and inserts happen in one transaction, so either
  every resource is reserved or none is. A conflict names which resource failed.
- Reservation changes are commands, not free field patches: `hold`, `confirm`,
  `move`, `cancel`, `fulfill`, `mark_no_show`. Each checks expected version and
  writes timeline/event/audit where relevant. Moving releases the old interval
  and claims the new one atomically.
- A reservation never grants permission or starts work by itself. A rule on a
  reservation event may create a preparation work item or start a reminder
  workflow. A person who can reserve a room does not thereby start an arbitrary
  workflow; the linked rule automation identity does, under its own permissions.

### 8.7 Relationship to the workflow execution engine

Operations must not introduce a second execution engine or unnecessary coupling.

| Interaction | Mechanism | Coupling |
| --- | --- | --- |
| Start a run from a work item, operation action or rule | Existing host run-start path via outbox: resolve project and visible published workflow, validate typed inputs, create queued run with existing attribution and audit, execute in background | One-way request; operations stores the returned run id in a link |
| Link a run to an operation/work item | Link row written after start succeeds, or by the caller in the same operations command with the outbox request key; duplicate keys return the same run | Reference id only; no foreign key across databases |
| Observe run started/step/finished/failed/waiting_for_approval | Host lifecycle hook writes durable operations inbox and business event; reconciliation covers missed events | One-way observation; conductor never calls operations |
| Approve a run gate | Existing approval inbox/route writes `approvals` in `runs.db`; operations observes and updates linked work item/timeline | Approval record remains in runs.db and is authoritative |
| Read run status in an operational view | Read link + current run through host service; never cache authority | UI/API read-through; optional projection with freshness |
| Link an artifact version as evidence or deliverable fulfillment | Operation link stores `project_id`, `artifact_id`, `version`, relation, actor/time | Artifact content and review stay in existing stores |
| Request revision or review | Existing artifact routes and QA; operations links and timeline | No duplicate review model |
| Standalone decision not tied to a run step | **Approved (decision 7):** decision work item with its own immutable decision record and audit; human-only | If a process needs multi-step approval, use a small workflow with `human.approval` instead; never duplicate a workflow approval decision |

If the host run-start path is unavailable when the outbox dispatcher tries, the
outbox retries with backoff. If the workflow becomes unavailable (unpublished,
organization disabled, project archived), the dispatch fails visibly as an
exception with the reason; it does not fall back to another workflow version or
force a publish.

### 8.8 Operational visibility data flow

Reads never block writes on long aggregation:

- `today`, `overdue`, `at-risk`, queue counts and resource availability are
  queries or incrementally maintained projections with a rebuild path. Each
  response states the `asOf` time used for due/overdue evaluation.
- The operations SSE stream sends invalidation events (for example
  `work_item.changed`, `reservation.changed`) with ids; the UI refetches affected
  views. Events are not a guaranteed full state feed, so a reconnect uses cursor
  or refetch.
- Linked workflow state in views is read from the link's last observed state with
  a freshness marker; live run detail always opens the existing run page.
- Bottleneck metrics (queue aging, time in state, wait for decision, upcoming
  capacity) are computed from event/state timestamps and should expose their
  definition and window so users can trust them.

## 9. End-to-end examples from different industries

Each example uses the same kernel and existing workflow, artifact, RBAC and audit
foundations. Nothing here needs industry code in the platform. These examples
describe the full later-phase design; M12 pilot scope is only the approved
professional-services Phase 1-2 exit proof in §9.1 and the decision record.
Calendars, resources, reservations, integrations and agent work-item writes in
these examples require their phase-gate reviews (decision 15); Phase 3 rules
follow the approved gate.

### 9.1 Professional services and consulting

**Pilot configuration (M12, approved decision 14):** operation type `engagement`;
record types `client`, `engagement`, `engagement_intake`, `statement_of_work`;
published workflow `statement-of-work`.

**Later-phase example configuration:** organization time zone, calendar with
business hours and public holidays, resources `partner`, `consultant`,
`review_room`, and published workflow `engagement-report`.

**Flow:**

Steps 1-4 cover the approved Phase 1-2 pilot. Steps 5-6 are later-phase examples
and are not part of M12.

1. A manager creates an `engagement` operation for a client party. A work item
   "Run intake call" is routed to a team or queue and assigned to a human
   consultant.
2. The consultant completes the call and records requirements in a typed
   `engagement_intake` record. In Phase 2 a work item action requests the
   published `statement-of-work` workflow run with mapped fields; a Phase 3 rule
   may make the same request automatically through the gate-approved
   `workflow.run.request` action.
3. The run produces a draft artifact. A follow-up work item with a dependency on
   the run link becomes ready when the run succeeds; it asks a partner to review.
4. The partner opens the artifact in the existing review page, requests a change
   on the run approval gate (which re-runs the draft step), then approves. A
   manual commitment "SOW delivered by Friday 17:00" is linked to the approved
   artifact version and marked fulfilled. The operation timeline shows
   responsibility, due/overdue state, decision and artifact references.
5. A later-phase rule reserves the partner's time and the review room for the
   kickoff appointment, using one multi-resource reservation. A calendar conflict
   returns alternatives; the coordinator moves the reservation; both the old and
   new commitment service windows are recorded in the timeline.
6. Two weeks later a later-phase timer trigger checks the commitment "Kickoff
   preparation due in 2 business days". The linked preparation item is still
   open, so a rule marks the commitment `at_risk`, raises priority and creates an
   escalation work item for the engagement manager.
7. **Visibility and audit:** the manager sees the at-risk commitment and overdue
   task on Today. In the pilot, the timeline shows the artifact version and
   approval actor, and `audit.db` records the definition publish and decision.
   Later phases add rule version, automation identity, reservation change and
   export to this view. No client data leaves the platform.

### 9.2 Retail and e-commerce

**Configuration:** record types `order`, `order_line`, `return_request`; operation
type `order`; resource type `inventory` at two warehouse locations; inbound
`source` integration for the storefront (`order.placed`, `payment.failed`,
`order.cancelled`) and an `action` integration for payment/email.

**Flow:**

1. A storefront webhook is verified and deduplicated by external event id. The
   integration normalizes it to `order.placed` with external order id and line
   references; it creates an `order` operation and lines. A rule checks the
   records, holds inventory quantities with an idempotent reservation keyed by
   external order id, and creates a packing work item in the fulfillment queue.
2. A payment failure event arrives while inventory is held. A rule marks the
   payment commitment at risk, creates a high-priority "Contact customer" work
   item with a due time and requests an action-integration email through an
   outbox row. The email fails with a provider error; the outbox records the
   failure and opens an exception item rather than retrying an ambiguous send.
3. A customer cancellation event arrives. A rule cancels the packing item,
   releases the inventory reservation with a release event, updates the order
   state through an allowed transition, records a cancellation commitment and
   sends the cancellation notice workflow request. A late packing-completion
   write from a second worker fails with a version conflict.
4. A return request creates a new operation linked to the order, a `return_request`
   record and a work item. A rule requests a `return-label` workflow run; the
   approved label artifact version is linked as fulfillment evidence. The refund
   itself stays in the external payment system; the platform records the
   requested refund and the integration result, not money movement.
5. **Visibility:** Today shows orders needing contact and packing work; the
   operations dashboard shows held inventory by location; the timeline links
   storefront events, runs, artifacts and actions; audit records rule publishes,
   automation actions and operator overrides.

### 9.3 Hospitality and restaurants

**Configuration:** calendars for opening hours, holidays and service periods;
resources `table` (seats capacity, combinable), `server` (person), `kitchen_station`
(equipment); record type `guest`; operation type `reservation`; workflow
`prep-list` triggered daily; no customer PII beyond a minimized guest record.

**Flow:**

1. A host creates a reservation operation for 4 guests at 19:30 with a request
   window 19:00–20:00. A multi-resource hold checks a table with capacity >= 4,
   the opening calendar and any closures. The system confirms the table, the
   assigned server's time and a kitchen station slot in one transaction; if the
   table is taken it returns the competing reservation and nearby alternatives.
2. A daily time trigger at 16:00 in the restaurant's time zone runs a rule that
   requests the `prep-list` workflow for the next service day. The run reads
   confirmed reservations through mapped inputs and produces a prep-list artifact
   linked to the day's operation board.
3. A guest cancels 30 minutes before the slot. The cancellation event releases
   the resources and emits `reservation.cancelled`; a rule offers the slot to a
   waitlist work item and notifies the host. A no-show event later is recorded as
   a reservation fact and updates a no-show counter, not a punitive permission
   change.
4. A holiday closure exception in the calendar makes the 16:00 trigger skip
   that day with a recorded reason. A DST transition weekend uses the calendar's
   explicit local-time resolution; the trigger fires once at the correct local
   time.
5. **Visibility:** the host sees the day's reservations, walk-in queue and
   unassigned tables on a calendar; conflict attempts are logged; the manager
   sees a failed prep workflow and its linked operation.

### 9.4 Healthcare and appointment-based businesses

This example shows coordination capability only. It does not claim clinical,
privacy or regulatory compliance; clinical records and billing remain in
specialized systems, and deployments must apply their own controls.

**Configuration:** operation type `visit`; record types `patient_ref` (minimal
identifiers or external reference only), `appointment_type`; resources `provider`,
`exam_room`, `equipment`; sensitive field tags on personal fields; workflows for
appointment preparation and patient instructions; reminder trigger offset from
the appointment start; integration `source` for scheduling changes and `action`
for secure messaging through an approved provider.

**Flow:**

1. A referral or request creates a `visit` operation with the required
   appointment type and priority. A coordinator work item "Schedule visit" is
   created in a queue visible to schedulers; patient data is a referenced record
   with minimal fields, not a clinical history.
2. A reservation command finds a provider, room and equipment combination in one
   time zone-aware transaction. The commitment records the agreed appointment
   window. If a provider is double-booked, the conflict returns no partial hold.
3. A reminder timer runs 24 hours before the appointment in the organization's
   calendar and requests an action integration message. A patient-cancellation
   event releases the resources and creates a follow-up scheduling work item and
   a rule that offers an earlier slot. No-show events are recorded and feed the
   operations view.
4. A visit completion work item requires a linked decision and an artifact
   reference (for example a summary created by an authorized workflow whose
   content policy is configured by the deployment). The scheduler does not get
   access to artifact content unless a role grants it.
5. **Visibility and audit:** today's schedule, preparation items and missing
   arrivals; at-risk appointment commitments; all record access is
   organization-isolated; personal fields stay out of audit metadata; export is
   controlled. The design explicitly leaves clinical decision support, e-prescribing
   and medical-record retention to integrated clinical systems.

### 9.5 Manufacturing, construction and field services

**Configuration:** operation type `work_order`; record types `site`, `asset`,
`work_permit`; resources `technician`, `service_vehicle`, `equipment`, `spare_part`
(inventory); calendars for shifts, site access and maintenance windows; workflows
`job-pack` and `inspection-report`.

**Flow:**

1. A maintenance request creates a work order operation with a site party and
   asset record. A rule creates prerequisite work items (confirm site access,
   check permit, verify parts) with dependencies. The permit item requires a
   standalone human decision because the organization marks it sensitive.
2. A planner staffs the job: a work item assigned to a technician is not a
   reservation, so the planner reserves the technician, vehicle and a lift for a
   service window. A parts shortage returns a conflict on the inventory quantity;
   the planner holds what is available and creates a supplier follow-up item.
3. When prerequisites and the permit decision complete, a rule requests the
   `job-pack` workflow with operation and record fields mapped to typed inputs.
   The run produces a pack artifact; the technician's work item links it as the
   job pack and shows the run waiting state if approval is needed before travel.
4. If a run fails because a provider is unavailable, the host observes the run
   failure, operations creates an exception item and the planner sees the failed
   workflow without polling logs. Retrying the run through existing routes, when
   fixed, updates the linked item.
5. After the visit, an inspection work item requires a completed checklist and
   an artifact reference from the `inspection-report` run. A failed inspection
   event starts a rework work item, reopens the commitment to at risk and
   escalates to a supervisor. A completion event fulfills the commitment and
   closes the operation with full run and artifact lineage.
6. **Visibility:** a dispatch calendar shows unavailable vehicles and
   technicians, a queue shows permits waiting on human decision, a capacity view
   shows next week's utilization, and the operation timeline shows every state,
   decision, run and artifact.

### 9.6 Software and digital product companies

**Configuration:** operation types `customer_onboarding` and `incident`; record
types `account`, `subscription_plan`, `environment`; queues for onboarding and
on-call; workflow `welcome-kit` and `post-incident-summary`; integrations for
CRM provisioning and status-page updates; agents assigned to draft and triage
work within their scopes.

**Flow:**

1. A signed-contract event creates an onboarding operation with a commitment to
   deliver access within 3 business days and tasks for provisioning, welcome
   materials and a kickoff reservation with the customer success manager.
2. An agent with read and workflow execution permissions (and, if later approved,
   an explicit work-item scope) takes a triage item, starts the `welcome-kit`
   workflow run, and links the resulting approved artifact; it cannot mark a
   human approval decision or change the customer's contract record.
3. An incident creates an operation with a timeline, on-call work items,
   reservations for a war room and a timer that checks whether an update was
   posted within the configured window. A failed post-incident workflow run
   creates an exception item; the post-incident summary artifact is linked as
   evidence.
4. **Visibility:** an onboarding board shows at-risk commitments, an operations
   page shows failed rules and linked workflow runs, and the audit trail shows
   every agent run start, attribution snapshot, assignment and approval.

These six examples use one kernel, the same workflow engine, the same RBAC and
one audit trail. The differences are configuration and integrations, not
industry modules.

## 10. Phased implementation strategy

Phase 0 is complete: the architectural decisions are recorded in the
[Phase 0 decision record](business-operations-phase0-decisions.md). Phases 1, 2,
3, 4, 5, 6 and 7 are complete in M12, and the Phase 3, Phase 4, Phase 5, Phase 6
and Phase 7 gate decisions are recorded in the same decision record. Each later
phase starts with a gate issue before implementation.
Every phase
needs its own issue or milestone with acceptance criteria, tests, documentation,
independent review and the repository's normal process.

**Sequencing principle:** start with the smallest kernel that answers real daily
questions (what work exists, who owns it, what is due, what needs a human) and
that links to existing workflow runs. Add time/event automation before resource
scheduling, because automation is useful with no calendars and calendars need
reliable timers and events. Add inbound integrations only after the event and
rule pipeline is proven internal. Keep each phase independently valuable.

| Phase | Scope | Existing capabilities reused | Not in this phase | Exit proof / why stop or continue |
| --- | --- | --- | --- | --- |
| 0. Decisions and thin proof | **Complete (2026-12-22):** approved decisions recorded in [business-operations-phase0-decisions.md](business-operations-phase0-decisions.md). A measurement against `runs.db` was optional and not a prerequisite. | Audit/RBAC structure, SQLite patterns | Any feature, UI, schedule or integration | Decision record approved and linked from §11.3; no code left half-built |
| 1. Operations and work items | `operations.db`, operation/record type definitions with versioning, operations, records, manual commitments, teams (human users), queues and basic routing, work items, assignment with ETag/conflict, standalone human decisions, basic today/overdue views, timeline. Add the seven approved operations permissions and route policies; add the `operations` audit category and approved mandatory events. | Organizations, RBAC, human users as principals, projects as optional context, artifact/review APIs for links | Rules, triggers, calendars, resources, reservations, integrations, MCP | A team can run a non-workflow task list and intake with human decisions; team- and queue-targeted items reach the right people without extra permission; authorization isolation and audit tests pass; agents cannot write business data (decision 6). The professional-services Phase 1 exit proof in the decision record passes. |
| 2. Workflow linkage and human approval bridge | **Complete (2026-12-22):** run links, one-way outbox run-start request with a durable request key (additive host change: persist the request key with the queued run in `runs.db`), run lifecycle observation and inbox, reconciliation, work item readiness/completion criteria tied to linked runs/artifacts, operational timeline references, visibility of failed and waiting runs, and the provider-neutral `statement-of-work` pilot workflow package. | Existing run start, batches optional, approval gate, SSE run events, artifacts, project checks | Trigger schedules, rules beyond simple manual actions, calendars, resources | The professional-services Phase 2 exit proof in the decision record passes: published workflow start, single run under duplicate/restart, draft artifact, linked evidence, completion criteria, existing approval authority preserved. |
| 3. Events, rules and time triggers | **Complete (2026-12-22):** Phase 3 decisions are recorded in the [decision record](business-operations-phase0-decisions.md#phase-3-gate-decisions-approved-2026-12-22). P3.1-P3.5 are implemented: business event log, event pipeline, rule definitions/versions/test, closed action set, automation service identity, durable trigger rows, host timer loop with claims/leases/catch-up, escalations on deadlines and failures, rule failure exceptions and diagnostics, the minimal rules and failures UI, and the Phase 3 exit proof. | Existing audit preflight/spool, run resume patterns, host configuration/settings patterns | Inbound integrations, resource reservations, outbound actions beyond workflow start/notifications | Rules react to internal events and time, start runs idempotently, survive restart, replay safely, fail visibly; missed slots follow configured policy; authorization tests prove a rule cannot exceed its automation identity |
| 4. Calendars and commitment risk | **Complete (2026-12-22):** Phase 4 decisions are recorded in the [decision record](business-operations-phase0-decisions.md#phase-4-gate-decisions-approved-2026-12-22). P4.1-P4.3 are implemented: organization default IANA time zone, calendar CRUD with weekly windows/date overrides/dated exceptions/closures, DST-safe business-day and business-hour deadlines, service windows, per-organization/operation-type risk policy, at-risk and breach timers, permanent breach facts, shared `asOf` at-risk/today/overdue/bottleneck views, minimal calendars/time-zone/attention UI and the Phase 4 exit proof. | Time-zone user preference for display; timer loop from Phase 3 | Resource booking, external calendar sync | "Deliver within N business days" and service windows are correct across DST and holidays; at-risk work appears in views and triggers escalation; calendar changes are audited |
| 5. Resources and reservations | **Complete (2026-12-22):** Phase 5 decisions are recorded in the [decision record](business-operations-phase0-decisions.md#phase-5-gate-decisions-approved-2026-12-22). P5.1-P5.4 are implemented: configurable resource types and resources with `calendar_time`, `quantity` and `external_slot` shapes, calendar/recurring availability rules with exceptions and buffers, availability and separate alternatives reads, immediate-transaction conflict detection with indexed reservation intervals, reservation sets and hold/confirm/move/cancel/fulfill/no-show commands with hold expiry, the `reservation.request` rule action, reservation events/timeline/audit, `operations.reservations.write`, the minimal `/operations/resources` calendar UI and the Phase 5 exit proof. | Audited rules and timers, operation/commitment links, permissions from Phase 1 | External supplier booking, external calendar sync, advanced optimization/solver, notification delivery, move/update rule action, full Phase 7 UI | Concurrent reservation attempts produce exactly one confirmation; multi-resource sets are atomic; moves and holds release and claim correctly; availability respects calendars, exceptions, buffers and quantity; reservation events reach rules without granting permission or starting work |
| 6. Inbound and action integrations | **Complete (2026-12-23):** Phase 6 decisions are recorded in the [decision record](business-operations-phase0-decisions.md#phase-6-gate-decisions-approved-2026-12-23). P6.1-P6.4 are implemented: org-scoped connections with vault references, connection grants, host-owned inbound endpoints with adapter verification/rate/size/replay/dedupe and safe mappings, mandatory accepted/rejected audit, action outbox with closed operations, grants at queue and dispatch, deterministic idempotency, timeout/unknown-outcome exception work items, `notification.requested` delivery, human-only `operations.integrations.manage`, minimal `/operations/integrations` UI and the Phase 6 exit proof with fake adapter and secret resolver. | Existing connection metadata, runtime vault, integration catalog ideas, audit and rate-limit patterns | Systems-of-record replacement, money movement, outbound public webhook product, vendor connectors, calendar sync, holiday import, `integration.action` rule action | Signed external events create/reconcile operations once; invalid/duplicate events rejected safely; actions use granted connections only; unknown-outcome actions become human exceptions; no secret in records or logs |
| 7. Operational UI, MCP and hardening | **Complete (2026-12-23):** Phase 7 decisions are recorded in the [decision record](business-operations-phase0-decisions.md#phase-7-gate-decisions-approved-2026-12-23). P7.1-P7.4 are implemented: full operations navigation and home attention counts, expanded approval inbox separating workflow approvals from standalone decisions, related operation links, saved views (migration 14), bounded JSON/CSV exports with mandatory `operations.data.exported` audit, accessible summary reports, generic operations MCP tools through the existing gateway, hardening/migration/recovery proof and the Phase 7 exit proof. | Existing UI shell, OpenAPI generation, MCP gateway patterns, backup CLI patterns | Autonomous agent loop, custom role builder, industry modules, general workflow editor for rules | Industry examples pass with the fake adapter and real host Phase 7 API tests; MCP catalog never grants more than host RBAC; backup/restore and upgrade tests pass; documentation aligned |

**Cross-cutting requirements in every phase:** permissions and audit for new
actions, organization isolation tests, migration of an existing `operations.db`
layout, backup/restore coverage, UI states for empty/loading/error/denied, OpenAPI
contract update, generated UI types, no secrets in records, diagnostics for
background failures, and documentation that separates existing from proposed.

**Sizing guidance:** Phase 1 and Phase 2 are the minimum coherent product slice
("business tasks plus workflow execution"). Phase 3 makes it coordinated
automation. Phase 5 was the most concurrency-sensitive and was completed after
the event/audit foundations became stable.
Phase 6 is the most
security-sensitive and external-contract-dependent; each connector should be
separately scoped. Do not commit to all phases before Phase 1 usage data shows
which views and resource types organizations actually need. The later-phase
directions accepted in decision 15 require review before implementation in each
respective phase.

## 11. Risks, tradeoffs and decisions

### 11.1 Risks

| Risk | Why it matters | Mitigation |
| --- | --- | --- |
| Scope creep into an ERP or vertical suite | The feature set can grow into accounting, payroll, clinical, warehouse and HR modules; that destroys the generic platform and creates compliance liability | Keep the kernel small; reject industry behavior in core; use record types, workflows and integrations; explicit non-goals; phase gates |
| Rule engine becomes a programming language | Conditions, loops, scripts and arbitrary HTTP actions recreate a second application inside YAML and bypass review | Closed operators and action set, bounded limits, no arbitrary code or URLs, dry-run test, versioning, least-privilege automation identity |
| Dual-store inconsistency (`operations.db` vs `runs.db`) | A business state change and a run start cannot share a transaction; retries or crashes can duplicate runs or leave stale links | Transactional outbox, idempotency keys, unique links, durable inbox, reconciliation, visible stale/failed states; no distributed transaction |
| SQLite write contention and scale | Operations add frequent writes from timers, rules, work items and reservations; SQLite has one writer | Separate operations DB, short transactions, indexes for due times and intervals, bounded batches, no long queries in write paths, measure before considering another store |
| Reservation double-booking under concurrency | Two callers can read "free" and both write; overlapping windows are not prevented by a simple unique key | Immediate transactions and conflict queries, version checks, atomic multi-resource sets, concurrency tests; never rely on UI state |
| Time zones and DST errors | Wrong deadlines, missed triggers, wrong service windows and duplicate/missed appointments | Store UTC plus IANA zone, explicit DST resolution, tested calendar library, `asOf` in views, trigger fire keys, bounded catch-up |
| PII and sensitive data exposure | Record types may hold personal, clinical or financial data; audit and timelines must not leak it | Minimize fields, sensitivity tags, safe audit metadata, no content in audit, export controls, retention/reset policy, deployment compliance caveat |
| Agent write authority or rule escalation | An agent or rule could act beyond its authority or become a privilege-escalation path | Block agent business-data writes in Phase 1 (decision 6); any later scope requires separate security review; dedicated automation identity with least roles; rule cannot grant permissions; human-only management/decisions; audit delegation chain |
| Inbound event spoofing or replay | External callers could create fake orders or duplicate actions | Verify signatures/secrets, TLS, rate limits, provider idempotency keys, replay windows, untrusted-payload normalization, reject and audit |
| Non-idempotent external actions | Retrying an email, charge or refund can duplicate a real-world effect | Provider idempotency keys or manual exception on unknown outcome; never blind retry; audit action attempts |
| Automation failures hidden | Rules/triggers can fail silently while users trust the process | Rule run records, diagnostics, exception work items, failed-trigger views, alertable counts; no silent drop |
| Audit volume and performance | High-volume work-item updates and timer scans could flood `audit.db` or slow the host | Define mandatory vs optional events; aggregate routine reads; keep business timeline in operations; bounded metadata; indexes; optional best-effort path |
| Backup/restore gaps | Operations spanning projects and organizations are not captured by existing project-only backup | Add host-level backup/restore coverage for `operations.db`, verify referential links on restore, document project backup limitation |
| Schema evolution of record types | Organizations depend on custom fields; breaking changes could corrupt or hide data | Immutable definition versions, additive changes, explicit migration actions, instance version recorded, validation on read fallback, backup before migration |
| Poor usability from too many concepts | Users may not understand operation vs work item vs run vs commitment; adoption fails | Keep default terminology configurable, one Today view, clear links, progressive disclosure; remind that a simple task list needs only operations and work items |
| Duplicate or drifting workflow schedules | A separate business scheduler and workflow scheduler could disagree | One trigger mechanism; workflow scheduling is a trigger action; business calendars only constrain windows; single timer loop |

### 11.2 Tradeoffs

- **Generic kernel vs fixed industry tables.** Fixed tables are simpler for one
  industry but force a rigid schema and duplicate core coordination. Configurable
  record types cost validation and query/index complexity but keep the platform
  general. The kernel must stay small enough that custom types do not become a
  database inside a database.
- **Separate `operations.db` vs tables in `runs.db`.** A separate store isolates
  ownership, migrations and write load but requires cross-store links and an
  outbox. Sharing `runs.db` gives simpler local transactions between runs and
  operations, at the cost of coupling migrations and backups and mixing write
  workloads. **Approved (decision 2):** separate `operations.db`; a measurement
  against `runs.db` is optional supporting evidence, not a prerequisite.
- **Event-driven vs poll-based.** Events give timely automation and a business
  history; polling is simpler and needs no event model. This design uses both:
  durable events for business reactions and a reconciled read of run state, so a
  lost notification cannot stall work.
- **Rich rule actions vs safe closed set.** More actions make rules powerful but
  expand the security and testing surface. Start with work, state, reservation,
  decision, notification and workflow-run actions; add actions only with clear
  demand and adapter contracts.
- **Work item granularity.** Too coarse (one item per order) hides bottlenecks;
  too fine (one per field) overwhelms users. Organize with queues, dependencies
  and completion criteria; let operation types define default work templates
  without forcing all details.
- **Platform storage of external data vs references.** Local copies make views
  fast and offline-capable but risk stale or duplicated records. Store only the
  fields coordination needs, mark freshness and external ids, and keep systems
  of record authoritative.
- **Agent participation vs least privilege.** Agents are more useful when they
  can progress assigned work, but wider scopes increase risk. Phase 0 blocks
  agent business-data writes in the first slice (decision 6). Make any later
  expansion explicit, narrow, separately security-reviewed and audited rather
  than implied by assignment.

### 11.3 Resolved Phase 0 decisions and later-phase reviews

The Phase 0 decision gate is closed. The former 21-item unresolved table is
superseded by the [Phase 0 decision record](business-operations-phase0-decisions.md).
The approved decision numbering is 1-15; the decision record maps the old design
question numbers and records all detail.

| # | Decision | Approved answer | Later-phase review |
| --- | --- | --- | --- |
| 1 | Subsystem boundary | Distinct `StoryForge.Operations` host module; `App -> Operations -> Core`; conductor has no dependency. | None; Phase 1. |
| 2 | Persistence | Separate `operations.db` with its own store and migrations. Measurement against `runs.db` is optional, not a prerequisite. | None; Phase 1. |
| 3 | Operation-to-project relationship | Operations are organization-owned; optional links to zero or many projects, runs and artifacts; links never change ownership, authorization or visibility. | None; Phase 1. |
| 4 | Record definitions | Share Core validation primitives where appropriate; separate schemas, versioning, validation and publish/disable lifecycle from workflow packages. | None; Phase 1. |
| 5 | Commitments | First-class kernel commitment with due time or service window, responsible party, state, risk/breach and evidence links. Manual in Phase 1. | Phase 4 for timers and automatic risk evaluation. |
| 6 | Agent write authority | Agents cannot write business data in the first slice; existing scopes are not widened. | Separate security review before any future work-item write scope. |
| 7 | Standalone decisions | Simple decisions are standalone human-only work-item decisions; workflow approvals and artifact reviews stay in existing workflow approvals; never duplicate a decision. | None; Phase 1. |
| 8 | Backup, export, retention and reset | Include `operations.db` in host backup and reset; define retention, organization removal, local-owner reset, deletion and privacy in Phase 1; document project-backup limits. | None; Phase 1. |
| 9 | Work-write authorization | Organization/project-scope `operations.work.write`; no assignee-only, queue-only or creator-only claim. | Named mechanism, migration plan and tests before any item-level policy. |
| 10 | Phase 1 permissions | Add only the seven approved permissions; integrate into central RBAC policy and catalog; credential scopes remain a separate narrowing gate. | Phase 3 rule permissions approved in the gate; other deferred permissions come with their phases. |
| 11 | Audit contract | New `operations` category in a compatible contract update; approved mandatory Phase 1 events and safe metadata; preserve hash chain, actor, delegation, redaction and mandatory/optional behavior. | Phase 3 audit names settled in the gate; later event families require their phase reviews. |
| 12 | Teams and queues | Teams are groups of human users; queues are routing destinations and shared views; work items may be assigned to a person, team or queue; membership never grants RBAC authority. | None; Phase 1. |
| 13 | Definitions and sample data | API writes and lifecycle; read-only UI; versioned repository sample location `samples/business-operations/professional-services/v1/`; explicit import; no automatic seeding of new organizations. | None; Phase 1. |
| 14 | Pilot | Professional-services intake: operation type `engagement`; record types `client`, `engagement`, `engagement_intake`, `statement_of_work`; Phase 1 and Phase 2 exit proofs in the decision record. | None; Phase 1-2. |
| 15 | Later-phase directions | Automation identity, closed rules/actions, trigger-only scheduling, organization time zone/manual calendars, reservation transaction model, host-owned inbound, organization-scoped connections, notification events, deferred webhooks, single-host SQLite and built-in roles accepted with phase-gate reviews. | Phase 3, Phase 4, Phase 5, Phase 6 and Phase 7 gates complete. |

**Deferred decisions not settled by Phase 0:** operational visibility computation
(old design item 17) remains a later-phase decision; review before Phase 4/7.
Holiday dataset bundling/import, organization-scoped connection details,
fixed-slot reservation optimization, public outbound webhooks and agent or
plain-service work-item write scope remain review items listed in the decision
record. The Phase 3 gate decisions settle the Phase 3 automation identity,
closed rule model, time-trigger behavior, Phase 3 permissions and audit contract;
the Phase 6 gate settles connection ownership, adapter verification, safe
mappings, action outbox and audit names. Mandatory audit names for
record, party, team, queue and commitment changes are not approved.

### 11.4 What is existing, approved, proposed and still under review

**Existing and unchanged:** organizations, roles, invitations, service
identities, agents and instruction revisions, projects and membership, workflow
packages and builder, durable runs and recovery, batches, artifacts, review,
revisions, QA, exports, connections and vault, settings, diagnostics, security
audit, API conventions and MCP gateway.

**Approved architecture, Phase 1 built (M12):** the distinct
`StoryForge.Operations` host module and `operations.db`; organization-owned
operations with contextual links; versioned operation/record definitions with
API writes and a read-only UI; first-class kernel commitments (manual in Phase
1); standalone human-only work-item decisions; seven Phase 1 permissions and
the `operations` audit category/events; teams/queues semantics;
backup/reset/retention requirements; the professional-services pilot and its
sample definitions; cursor-paginated timelines with typed links; today and
overdue views; and the later-phase directions in decision 15; the Phase 3, Phase 4, Phase 5, Phase 6 and Phase 7 gates
are complete. See §11.5 for the implemented
Phase 1 surface, §11.9 for Phase 5, §11.10 for Phase 6 and §11.11 for Phase 7.

**Phase 7 implemented:**
operations M12 is complete through Phase 7: full operational UI and approval
inbox separation, saved views, bounded exports and accessible summary reports,
generic operations MCP tools under host RBAC, and hardening, migration and
recovery proof. See §11.11. Public outbound webhooks, custom roles, agent
business-data writes and a second analytics store remain out of scope.

**Decisions still requiring review:** the items in the decision record's open
items and §11.3 deferred note: mandatory audit names for record, party, team,
queue and commitment changes; operational visibility computation; holiday
dataset source; organization-scoped connection details; fixed-slot reservation
optimization; agent/service work-item write scope; and vendor connector or
calendar-sync details. The Phase 3 rule action catalogue and audit names are
settled in the Phase 3 gate decisions, the Phase 4 time zone, calendar,
risk, permission, event and view decisions are settled in the Phase 4 gate
decisions, the Phase 5 resource, reservation, rule action, permission,
audit, event and UI decisions are settled in the Phase 5 gate decisions, and the
Phase 6 connection, adapter, inbound, action, notification, permission, audit and
UI decisions are settled in the Phase 6 gate decisions.

This document and the decision record remain architecture and decision records;
Phase 1 and Phase 2 implementation status is recorded in §§11.5-11.6, the
Phase 3 gate status is recorded in §11.7, the Phase 4 gate status is recorded in
§11.8, the Phase 5 gate status is recorded in §11.9, and the Phase 6 gate status
is recorded in §11.10.

### 11.5 Phase 1 implementation status (M12)

- **Store and migrations:** `operations.db` uses migrations 1-4. Migration 4 adds
  the timeline and due-view indexes (`operation_timeline_org_sequence`,
  `operation_timeline_org_operation_sequence`, `work_items_org_due`,
  `work_item_decisions_org_status_due`, `commitments_org_due`). Reopening an
  older database applies the new migration without losing operations data.
- **Operational visibility:** `GET /api/operations/timeline` reads the
  organization timeline newest first with opaque `cursor`/`nextCursor` paging
  and an optional `operationId` filter. `GET /api/operations/{operationId}/timeline`
  reads oldest first with the same paging. Entries include typed `links`
  derived from the operation, entity and safe metadata ids.
- **Today, overdue and decisions:** `GET /api/operations/today`,
  `GET /api/operations/overdue` and `GET /api/operations/decisions` use the
  caller's stored time zone preference (UTC fallback) and accept an optional
  `asOf` instant. Today lists non-terminal work items and commitments due in the
  local day plus open decisions; overdue lists non-terminal work items and
  commitments due before `asOf` plus open decisions due before `asOf`; the
  decision inbox joins each decision with its work item title and status.
- **Minimal UI:** the Operations navigation group provides Today (including
  overdue), operation detail with fields, links, records and paginated timeline,
  queue and work-item list/detail with create, assign and transition actions,
  standalone decision inbox and read-only definitions with explicit sample
  import. Controls follow returned permissions; the API remains authoritative.
  Definitions stay API-only and sample import never runs automatically.
- **Hardening:** host backups include `operations.db`; project backups do not.
  Removing an organization purges all of that organization's operations rows in
  one transaction (with snapshot restore on failure). `--reset-owner` purges all
  operations data while keeping project and run data. The host retention loop
  prunes idempotency records older than 24 hours. Operations, records and
  definitions have no automatic age-based deletion in Phase 1; `retentionHint`
  is declarative and deletion is explicit through organization removal or owner
  reset.
- **Privacy and secrets:** records use sensitivity tags (`personal`,
  `financial`); personal fields are non-searchable and omitted from the record
  index; timeline and audit metadata carry ids and safe codes, never field
  values; definition validation rejects secret-like field names (for example
  `password`, `secret`, `token`, `credential`, `api_key` and `private_key`).
  The runtime vault remains the only credential store.

### 11.6 Phase 2 implementation status (M12)

- **Run requests and observation:** `operations_outbox`, `operation_run_inbox`
  and `operation_run_states` record durable run requests, observed run status
  (`waiting_for_approval`, `failed`, `succeeded`, `cancelled`) and reconciliation
  without creating duplicate runs for repeated request keys or host restarts.
  Workflow approval decisions remain in the existing approval inbox and routes;
  operations does not store a duplicate approval decision.
- **Completion criteria and evidence:** work-item completion criteria support
  `manual_confirmation`, `decision_recorded`, `linked_run_succeeded` and
  `artifact_evidence`. Readiness and completion checks return blockers and refuse
  completion when a linked run is missing, waiting or failed, or when artifact
  evidence is missing. Links on the owning operation also satisfy the linked run
  and artifact criteria. Completion events and timeline metadata record linked
  run ids and artifact references.
- **Evidence endpoints:** work-item and operation evidence endpoints resolve
  artifact links through the existing project visibility and organization
  checks. They return read-only artifact metadata and a content reference, or an
  `unavailable` marker with no project, run or content details for missing or
  cross-organization artifacts. They never copy or edit artifact content.
- **Timeline references:** operational timeline entries include run ids, run
  transitions, artifact references, decisions and correlation ids from request
  keys or outbox ids where available. Work-item links appear on the work-item
  timeline as well as the operation timeline.
- **Minimal UI and pilot package:** work-item and operation detail pages show
  linked run status including waiting and failed states, artifact evidence,
  completion blockers and completion action, and the work-item timeline. The
  provider-neutral `workflows/statement-of-work` package turns typed intake into
  a draft artifact for the professional-services pilot.

### 11.7 Phase 3 gate status (M12)

- **Gate complete (2026-12-22):** Phase 3 decisions are recorded in
  [business-operations-phase0-decisions.md](business-operations-phase0-decisions.md#phase-3-gate-decisions-approved-2026-12-22).
  They settle the automation identity, event model, closed rule operators and
  actions, time-trigger runtime, Phase 3 permissions and audit contract.
- **P3.1 implemented:** append-only org-scoped `business_events` and
  `business_event_duplicates` tables in `operations.db` (migration 7,
  idempotent, immutable via trigger); producers write events in the same
  transaction as the Phase 1/2 mutations with per-organization unique event
  keys and duplicate counting; safe payload validation (4096 bytes, depth 2,
  24 keys, 16 array items, 256 chars, forbidden keys); `GET /api/operations/events`
  with type, subject, source and time filters plus opaque cursor pagination;
  `GET /api/operations/events/stream` SSE with `Last-Event-ID` replay; both
  routes require `operations.read`.
- **P3.2 implemented:** `rules`, immutable `rule_versions` (name, description,
  trigger, conditions, actions, automation identity pin and catalogue version)
  and `triggers` tables in `operations.db` (migration 8); opaque `rule_` and
  `trg_` ids; closed Phase 3 rule catalogue (`phase3-v1`) with bounded
  conditions (16) and actions (8); `/api/operations/rules` list, create,
  read, new version, validate, enable, disable and read-only dry-run test;
  read-only `/api/operations/triggers`; human-only organization-scoped
  `operations.rules.read` (Manager, Administrator, Owner) and
  `operations.rules.manage` (Administrator, Owner); mandatory `rule.published`,
  `rule.enabled` and `rule.disabled` audit with safe metadata; no
  `trigger.changed` duplicate on publish, enable or disable; dry-run writes no
  event, timeline, outbox or audit record.
- **P3.3 implemented:** `automation_identity_designations`, `rule_event_cursors`,
  `rule_runs` and `rule_run_actions` tables in `operations.db` (migration 9);
  organization automation identity designation (`PUT`/`DELETE`
  `/api/operations/automation-identity`) requires `operations.rules.manage` and
  `organization.service_identities.manage`, validates active least-privilege
  `viewer`/`contributor`/`manager` non-agent identities with `read`/`run` token
  scopes, and writes mandatory `automation.identity.changed` audit; rule enable
  and run execution require the designated active automation identity; an
  asynchronous runner consumes persisted events once per rule version and event
  key, uses expiring claims and retry leases, checks action permissions as the
  automation identity, records action results, safe failure codes, diagnostics
  and an idempotent exception work item for denied or failed actions, writes
  mandatory `rule.action.executed` / `rule.action.denied` and best-effort
  `rule.run.failed` audit, and creates deterministic outbox workflow requests;
  `/api/operations/rule-runs` list/read/retry routes are human-only and expose
  safe action results. Rule actions commit in one operations transaction with
  their timeline, business event and outbox rows and with the rule run state;
  a stale lease token or any failing action rolls back all action effects.
  Manual retry is safe for failed runs after the identity, permission or target
  cause is fixed: it reuses the same rule run id and attempt count, action
  effects rolled back, and the workflow outbox request key
  `rule:{ruleRunId}:{actionIndex}` returns the existing outbox request rather
  than creating a second run request.
- **P3.4 implemented:** migration 10 `operations_time_triggers` adds runtime
  columns to `triggers` (`status`, `next_due_at`, `last_fired_at`,
  `catch_up_policy`, `catch_up_limit`, `retry_max_attempts`,
  `retry_base_seconds`, `attempt_count`, `failure_code`, `last_outcome`,
  claim owner/time/slot/token/lease expiry, `scheduled_reference_at`, skipped
  summary and `catch_up_remaining`) and the `trigger_fires` table with unique
  `(trigger_id, scheduled_for)` in `operations.db`; fixed, repeat (interval >=60s
  or weekly local time with an IANA zone, DST conversion policy applied) and
  relative offset triggers on `commitment.due_at`,
  `commitment.service_window_start`, `commitment.service_window_end` and
  `work_item.due_at`; optional `referenceId` on relative trigger definitions
  with inference from literal action targets or condition subjects; the
  `OperationsTimerLoop` starts once at host start and polls on
  `STORYFORGE_OPERATIONS_TIMER_SECONDS` (default 15, valid 5-60); bounded batch
  claims in one immediate transaction with unique lease tokens, expired-lease
  reclaim with token rotation (fencing), fire-key dedupe and first-future
  `next_due_at` computation; catch-up policies `latest`, `skip` and bounded
  `all` (limit 1-100) computed from the schedule without unbounded slot
  scanning, with authoritative `trigger.slot_skipped` events; time runs
  evaluate through the P3.3 engine and request workflow runs only through the
  existing outbox with request key `rule:{ruleRunId}:{actionIndex}`; failures
  mark trigger and rule run failed with an exception work item; bounded
  automatic retry with exponential backoff and manual retry; action and
  completion commits reject an expired lease even before reclaim;
  `PATCH /api/operations/triggers/{triggerId}` and
  `POST /api/operations/triggers/{triggerId}/retry` are human-only,
  `operations.rules.manage`, idempotent, `ETag`/`If-Match` guarded and write
  mandatory `trigger.changed` audit with rollback.
- **P3.5 implemented:** the minimal rules and failures UI at `/operations/rules`
  shows rules and versions, enabled state, triggers, rule runs, action results,
  failed rule runs and triggers, failed outbox requests linked to operations,
  diagnostics links and recent events; manage controls follow returned
  permissions. `GET /api/operations/failures` is a human-only
  `operations.rules.read` read route. The Phase 3 exit proof covers event and
  time rules through the outbox, retries, restarts, replay, catch-up policy,
  failed action diagnostics and exception items, automation identity limits,
  cross-organization denial and safe audit metadata. Phase 3 is complete.

### 11.8 Phase 4 gate status (M12)

- **Gate complete (2026-12-22):** Phase 4 decisions are recorded in
  [business-operations-phase0-decisions.md](business-operations-phase0-decisions.md#phase-4-gate-decisions-approved-2026-12-22).
  They settle the organization time zone, calendar model, DST policy, business
  deadline semantics, risk configuration, permissions, audit and event
  contracts, and shared read model for at-risk, today, overdue and bottleneck
  views.
- **P4.1 implemented:** migration 11 `operations_calendars_and_risk` adds
  `organization_time_zones`, `calendars` (weekly windows, date overrides, dated
  exceptions, closures, version) and `commitment_risk_policies` tables and
  extends commitments with `calendar_id`, `deadline_kind`, `deadline_amount`
  and `deadline_anchor_at`; organization default time zone defaults to UTC,
  rejects invalid names and Windows ids, and is read with `operations.read` at
  `GET /api/operations/organization-time-zone` and changed human-only with
  `operations.resources.manage` at `PUT /api/operations/organization-time-zone`;
  calendars support `GET/POST /api/operations/calendars` and
  `GET/PATCH/DELETE /api/operations/calendars/{calendarId}` with idempotency,
  `ETag`/`If-Match`, cross-organization 404, mandatory `calendar.changed` and
  `organization.time_zone.changed` audit with rollback; DST resolution treats
  nonexistent local times as the first valid instant at or after the wall time
  and ambiguous times as the first occurrence, using IANA zones only.
- **P4.2 implemented:** commitments support `fixed`, `business_days` and
  `business_hours` deadlines computed from the governing calendar with a
  preserved deadline snapshot, anchor and derived effective due; service
  windows must fit inside one open calendar window at write time and later
  closures derive `calendar_conflict`; risk policies have an organization
  default and operation-type overrides with `atRiskLeadSeconds`
  (0-2592000) and `requireIncompleteWork`, read at
  `GET /api/operations/risk-policy` and changed human-only with
  `operations.rules.manage` at `PUT /api/operations/risk-policy` with mandatory
  `commitment.risk_policy.changed` audit; `EvaluateCommitmentRisk` writes at
  most one `commitment.at_risk` event and timeline entry per condition key
  `commitment.at_risk:{commitmentId}:{reasonCode}:{unixSeconds}`, escalates
  through the Phase 3 event pipeline once, and records one permanent
  `commitment_breaches` row and `commitment.breached` event per commitment that
  stays after later fulfillment or cancellation; the host timer loop evaluates
  risk before claiming due time triggers and survives restart.
- **P4.3 implemented:** shared `asOf` views are
  `GET /api/operations/views/at-risk`, `GET /api/operations/views/bottlenecks`,
  `GET /api/operations/today` and `GET /api/operations/overdue`, all
  organization-scoped with `operations.read`; today/overdue use the user display
  preference, then the organization default time zone, then UTC; the minimal UI
  adds `/operations/calendars` for time zone, calendars and risk policy with
  manage controls hidden by permission, and at-risk/bottleneck sections on the
  Today page; the Phase 4 exit proof covers DST, business deadlines, service
  window conflicts, risk policy overrides, replay-safe escalation, permanent
  breach facts, restart survival, `asOf` views, organization isolation and UI
  permission hiding. Phase 4 is complete.
- **Next gates:** Phase 5 is complete; see §11.9. Phases 6-7 remain
  uncommitted.

### 11.9 Phase 5 gate status (M12)

- **Gate complete (2026-12-22):** Phase 5 decisions are recorded in
  [business-operations-phase0-decisions.md](business-operations-phase0-decisions.md#phase-5-gate-decisions-approved-2026-12-22).
  They settle resource types and capacity shapes, resources and availability
  rules, reservation sets and commands, conflict handling, the
  `reservation.request` rule action, permissions, audit/event contracts and the
  minimal resource calendar UI.
- **P5.1 implemented:** migration 12
  `operations_resources_and_reservations` adds `resource_types`, `resources`
  and reservation tables with interval indexes; resource type and resource CRUD
  use `operations.read` for reads and human-only
  `operations.resources.manage` for writes at
  `/api/operations/resource-types` and `/api/operations/resources` with
  idempotency, `ETag`/`If-Match`, cross-organization 404, calendar deletion
  guard, resource history deletion guard and mandatory `resource.changed` audit
  with rollback. Resource types and resources support `calendar_time`,
  `quantity` and `external_slot` shapes, configurable calendars, recurring
  weekly windows, exceptions, capacity, setup/teardown buffers and minimum gap.
  The new `operations.reservations.write` permission is granted to Manager,
  Administrator and Owner in organization scope, not to Viewer, Contributor,
  agents or service tokens.
- **P5.2 implemented:** `GET /api/operations/resources/{resourceId}/availability`
  and `GET /api/operations/resources/{resourceId}/alternatives` compute current
  availability from calendar and recurring rules, exceptions, buffers, minimum
  gap, quantity and blocking reservations at `asOf`; held reservations block
  only while unexpired and terminal states do not block; conflict detection runs
  in immediate SQLite transactions with indexes on reservation intervals and
  blocked intervals, and conflicts return
  `operations.reservation-conflict` with failing resource and competing item
  ids. Expired holds stop blocking lazily and on timer ticks.
- **P5.3 implemented:** `POST /api/operations/reservations` and the
  `/confirm`, `/move`, `/cancel`, `/fulfill` and `/mark-no-show` commands
  manage `rset_`/`rsv_` reservation sets with `held`, `confirmed`, `cancelled`,
  `fulfilled`, `no_show` and `expired` states, hold expiry, atomic multi-resource
  sets, atomic moves, idempotency, `ETag`/`If-Match` and mandatory audit for
  mutations. The closed rule catalogue adds the `reservation.request` single
  hold action through the same in-transaction store path and conflict/auth
  checks; reservation business events feed rules but never grant permission or
  start work by themselves.
- **P5.4 implemented:** the minimal `/operations/resources` UI shows resource
  types, resources, calendars, availability and reservations over a range with
  `asOf`, separate alternatives, and command controls hidden by permission.
  OpenAPI and generated UI types include Phase 5 routes. The Phase 5 exit proof
  covers concurrent holds/confirms, atomic multi-resource sets, move release
  and claim, expiry, availability calendars/exceptions/buffers/quantity/asOf,
  alternatives, organization isolation, rule action permission pre-check and
  atomic conflict failure, audit, idempotency, `If-Match`, historical `asOf` and
  UI permission hiding. Phase 5 is complete.

### 11.10 Phase 6 gate status (M12)

- **Gate complete (2026-12-23):** Phase 6 decisions are recorded in
  [business-operations-phase0-decisions.md](business-operations-phase0-decisions.md#phase-6-gate-decisions-approved-2026-12-23).
  They settle org-scoped connection ownership, vault references, the closed
  adapter contract, inbound verification and limits, safe mappings, the closed
  action catalogue, notification delivery through the action outbox, the
  human-only permission and audit names.
- **P6.1 implemented:** migration 13 adds `integration_connections`,
  `integration_connection_grants` and `integration_inbound_endpoints`;
  `operations.integrations.manage` is in the RBAC catalog and default-deny route
  map, human-only and assigned to Administrator/Owner. Connection, grant and
  endpoint CRUD routes use idempotency, `ETag`/`If-Match`, organization scope and
  mandatory audit. Connections store only `vault://` references and safe config;
  raw secrets are rejected and never persisted or returned.
- **P6.2 implemented:** `POST /api/operations/integrations/inbound/{endpointId}`
  is host-owned and provider-verified. The closed `IIntegrationAdapter` contract
  checks signature/timestamp/replay, header event id and event type; limits
  enforce body size, per-minute rate and replay window; accepted and rejected
  receipts store hashes/metadata only; provider event id gives idempotent dedupe.
  Mappings are `event.record` or `work_item.create`, emit only
  `integration.event.received`, and every accepted, duplicate or rejected event
  writes mandatory `integration.event.accepted` / `integration.event.rejected`
  audit. Unknown endpoints return 404 because no organization exists to audit.
- **P6.3 implemented:** `integration_action_outbox` and
  `integration_action_exceptions` (migration 13) support the closed operations
  `notification.deliver` and `webhook.post`. `notification.requested` events
  from `event.emit` queue deterministic actions for active rule grants. Grants
  are checked at queue and dispatch; leases, attempt counters, timeouts,
  deterministic idempotency, external id and freshness tracking are retained.
  Timeout/transport unknown outcomes set `unknown`, create a real
  `integration_exception` work item and an open exception, and are never retried
  automatically or by manual retry. `integration.action` is not added to the
  Phase 3 rule catalogue in Phase 6. Admin queue/retry/resolve routes use
  `operations.integrations.manage`, idempotency and mandatory audit. Connection
  secrets resolve from the runtime managed vault through
  `RuntimeIntegrationSecretResolver`; the retired environment resolver is gone.
- **P6.4 implemented:** the minimal `/operations/integrations` page lists
  connections, vault references, grants, endpoints, actions, exceptions and
  receipts, with create/toggle/retry/resolve controls hidden by permission.
  OpenAPI and generated UI types include Phase 6 routes. Connection create now
  defaults a blank secret reference to the canonical managed-vault reference.
  The Phase 6 exit proof uses a fake adapter and fake secret resolver to cover organization isolation,
  vault-only references, signature/size/rate/replay/dedupe/mapping, mandatory
  audit, action dispatch grant checks, unknown-outcome exception and secret
  absence from the database and audit trail. Phase 6 is complete.

### 11.11 Phase 7 gate status (M12)

- **P7.0 implemented (gate):** Phase 7 decisions are recorded in the
  [decision record](business-operations-phase0-decisions.md#phase-7-gate-decisions-approved-2026-12-23).
  Visibility uses direct current-state reads with explicit `asOf`; no second
  analytics or alert-state store is added.
- **P7.1 implemented:** Operations home/today shows attention counts and
  filtered entry links from `/api/operations/home`; navigation covers home,
  operations, queues, work items, calendars, resources, rules and failures,
  integrations and reports. `/api/operations/related` returns organization-scoped
  operation links for run, artifact and project pages after an
  `operations.read` check. The approval inbox shows workflow approvals and
  standalone operations decisions in separate sections; workflow approval
  authority stays in the existing workspace. Existing Phase 4 and Phase 5 pages
  are extended, not duplicated.
- **P7.2 implemented:** migration 14 adds `operations_saved_views`. Saved views
  are personal or shared read-only within the organization, store bounded
  `filters`/`display` JSON objects only, use `Idempotency-Key`, ETag/If-Match,
  Problem Details and organization scope, and never grant access. Routes are
  `/api/operations/saved-views` (list/create), `/api/operations/saved-views/{viewId}`
  (read/update/delete). Bounded exports use `/api/operations/export` with
  datasets `operations`, `work_items`, `commitments`, `reservations`, `resources`
  and `events`, formats `json`/`csv`, limit default 1000 maximum 5000 and
  optional ISO `from`/`to`. Columns are allowlisted; personal/contact/assignee
  fields and oversized event payloads are omitted; mandatory
  `operations.data.exported` audit records safe metadata only. Accessible summary
  reporting uses `/api/operations/reports/summary` with explicit `asOf`,
  current-state counts, aging buckets and queue summaries, plus the
  `/operations/reports` UI for reports, saved views and exports.
- **P7.3 implemented:** the generic MCP gateway exposes read tools
  `list_operations`, `get_operation`, `list_work_items`, `get_work_item`,
  `list_queues`, `get_queue`, `list_calendars`, `get_resource_availability`,
  `list_events` and confirmed write tools `create_work_item`, `update_work_item`,
  `request_reservation`. All calls forward the caller credential through host
  `/api`, pass host RBAC, scopes and organization isolation, keep typed bounded
  inputs and return safe errors. No approval, rule/definition/integration admin,
  batch, retry, builder, audit export or export tools are exposed, and agent
  scopes are not widened.
- **P7.4 implemented:** hardening and proof cover older-layout migration tests
  preserving operations data and links, host backup/restore with `operations.db`
  and link/organization checks, saved-view and organization purge checks,
  bounded queries only, and real host HTTP tests for the new Phase 7 routes
  (home/reports with explicit `asOf`, related links, saved-view idempotency and
  `If-Match`, JSON/CSV exports with `from`/`to`, mandatory
  `operations.data.exported` audit and cross-organization isolation). Two
  industry examples run through the real `OperationsStore` and
  `OperationsIntegrationService` with the fake adapter and secret resolver,
  covering visible failures and exceptions, restart recovery, evidence,
  reservations, safe audit metadata and no-secret checks. Existing Phase 1
  retention, `--reset-owner` and idempotency-pruning tests remain the coverage
  for those reset paths; the industry flows do not launch the host inference
  runtime. Remaining limits are recorded in the Phase 7 decision record and
  proof notes; Phase 7 completes M12.

## 12. Sources reviewed

Repository files used to check the existing-state claims in this document:

- `README.md`, `AGENTS.md`
- `docs/design/architecture.md`, `organization-rbac.md`, `declarative-agents.md`,
  `declarative-workflows.md`, `declarative-integrations.md`, `mcp-server.md`,
  `security-audit.md`, `resource-aware-scheduling.md`,
  `workflow-organization-scoping.md`, `user-ownership-layer.md`,
  `deployment-topologies.md`, `protected-workflows.md`
- `docs/workflow-builder.md`, `docs/security-network-mode.md`
- `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs`,
  `WorkflowRunStore.cs`, `WorkflowRunService.cs`
- `dotnet/src/StoryForge.Conductor/Projects/ProjectStore.cs`
- `dotnet/src/StoryForge.Core/Projects/ProjectSettings.cs`,
  `dotnet/src/StoryForge.Core/Users/UserPreferences.cs`
- `dotnet/src/StoryForge.App/Security/RbacCatalog.cs`, `RbacAuthorization.cs`,
  `SecurityStore.Rbac.cs`, `AgentService.cs`, `RbacModels.cs`
- `dotnet/src/StoryForge.App/Audit/AuditContract.cs`
- `dotnet/src/StoryForge.App/Web/Batches/BatchStore.cs`,
  `WorkflowRunApi.cs`, `WorkflowRunEndpoints.cs`
- `dotnet/src/StoryForge.App/Web/Uploads/ProjectUploadStore.cs`
- `src/inference/mcp/tools.py`, `src/inference/mcp/server.py`
