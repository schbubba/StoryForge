# Business operations layer — Phase 0 decisions

Status: **approved Phase 0, Phase 3 and Phase 4 gate decisions**. Date: 2026-12-22.
Design: [business-operations-layer.md](business-operations-layer.md).
Tracking: M12 milestone, Phase 0 decision gate issue #897, Phase 3 gate issue #922 and Phase 4 gate issue #934.
Repository baseline checked: `origin/main` at `f12e55e` for Phase 0, `origin/main` at `15f63fa` for the Phase 3 gate, and `origin/main` at `22c7557` for the Phase 4 gate.

This record closes the Phase 0 decision gate for the business operations layer.
It records architectural directions only. It adds no runtime code, database
schema, migration, API route, UI, permission, audit code, workflow package or
later-phase feature. The design document remains the reference for existing
behavior and later-phase proposals.

## How to read this record

- **Existing:** already implemented by StoryForge today.
- **Approved:** accepted as an architectural direction for implementation.
  Phases 3, 4 and 5 are approved by their phase gates below and are implemented.
  Approval is not permission to implement Phases 6-7 in M12.
- **Proposed later-phase:** described in the design for a later phase, not built
  and not approved for immediate implementation.
- **Phase-gate review:** the direction is accepted, but implementation must be
  reviewed again before that phase starts.

## Decision summary

| # | Topic | Approved outcome | Review point |
| --- | --- | --- | --- |
| 1 | Subsystem boundary | Distinct `StoryForge.Operations` host module; `App -> Operations -> Core`; conductor has no dependency on operations. | Phase 1 |
| 2 | Persistence | Separate `operations.db` with its own store and migrations. A measurement against `runs.db` is optional evidence, not a prerequisite. | Phase 1 |
| 3 | Operation-to-project relationship | Operations are organization-owned and may link to zero or many projects, runs and artifacts. Links are contextual only. | Phase 1 |
| 4 | Record definitions | Share Core validation primitives where appropriate; keep separate operation/record definitions, schemas, versioning, validation and publish/disable lifecycle. | Phase 1 |
| 5 | Commitments | First-class kernel `Commitment` with due time or service window, responsible party, state, risk/breach and evidence links. Manual in Phase 1; timers and automatic risk evaluation in Phase 4. | Phase 1 and Phase 4 review |
| 6 | Agent write authority | Agents cannot write business data in the first slice. Existing agent scopes are not widened. Any future work-item write scope needs a separate security review. | Phase 1 and future security review |
| 7 | Standalone decisions | Simple decisions are standalone, human-only decisions on work items. Multi-step processes, workflow approval gates and artifact reviews stay in existing workflow approvals. Never duplicate an authoritative workflow approval decision. | Phase 1 |
| 8 | Backup, export, retention and reset | Include `operations.db` in host-level backup and reset. Define retention, organization removal, local-owner reset, deletion behavior and privacy in Phase 1. Document project-backup limits. | Phase 1 |
| 9 | Work-write authorization | Phase 1 uses organization/project-scope `operations.work.write`. Do not claim assignee-only, queue-only or creator-only authorization. Later item-level policy needs a named mechanism, migration plan and tests. | Phase 1 and later policy review |
| 10 | Phase 1 permissions | Add only the seven listed operations permissions. Integrate them into the central RBAC policy and permission catalog. Credential scopes remain a separate narrowing gate. Defer rule, resource, reservation and integration permissions. | Phase 1; later permissions with their phases |
| 11 | Audit contract | Add a new `operations` audit category through a compatible contract update. Preserve hash chain, actor types, delegation, redaction and mandatory/optional behavior. Implement the approved Phase 1 events and safe metadata. | Phase 1; later event families with their phases |
| 12 | Teams and queues | Teams are organization-owned groups of human users for routing and assignment. Queues are organization-owned routing destinations and shared work views. Work items may be assigned to a person, team or queue. Membership never grants RBAC authority. | Phase 1 |
| 13 | Definitions and sample data | API writes and lifecycle; read-only UI. Keep professional-services samples in a versioned repository sample location, explicitly importable, with no automatic seeding of new organizations. | Phase 1 |
| 14 | Pilot | Professional-services client intake with operation type `engagement` and record types `client`, `engagement`, `engagement_intake`, `statement_of_work`. Phase 1 and Phase 2 exit proofs are listed below. | Phase 1 and Phase 2 |
| 15 | Later-phase directions | Accept the listed directions with review before each respective phase. Phases 3, 4 and 5 decisions are settled in their gate sections below; Phases 6–7 still require gate review. | Phase 3, Phase 4 and Phase 5 gates complete; phase-gate review before Phases 6–7 and later |

The [Phase 3 gate decisions](#phase-3-gate-decisions-approved-2026-12-22), [Phase 4 gate decisions](#phase-4-gate-decisions-approved-2026-12-22) and [Phase 5 gate decisions](#phase-5-gate-decisions-approved-2026-12-22) at the end of this record settle the review points for those phases from decision 15 and open item 8. They do not change decisions 1-15 or approve Phases 6-7.

## 1. Subsystem boundary

**Approved.** Create a distinct `StoryForge.Operations` host module. Dependency
direction: `StoryForge.App -> StoryForge.Operations -> StoryForge.Core`. The
conductor must not depend on Operations. Operations may request workflow runs
through existing host services. Operations does not execute runs, store artifact
bytes or own run lifecycle.

## 2. Persistence

**Approved.** Use a separate `operations.db` with its own store and migrations.
A small measurement against `runs.db` is optional supporting evidence, not a
prerequisite. `OperationsStore` is the sole writer of `operations.db`.

## 3. Operation-to-project relationship

**Approved.** Operations belong to organizations and may link to zero or many
projects, runs and artifacts. Links are contextual only and never change
ownership, authorization or visibility. An operation does not move into project
scope because it links to a project.

## 4. Record definitions

**Approved.** Share Core validation primitives where appropriate, but keep
operation and record definitions separate from workflow packages. They have
their own schemas, versioning, validation and publish/disable lifecycle.
Published versions are immutable; changes create a new version.

## 5. Commitments

**Approved.** A first-class kernel `Commitment` represents a business promise or
obligation, including due time or service window, responsible party, state,
risk/breach and evidence links. Phase 1 is manual. Timers and automatic risk
evaluation are deferred to Phase 4.

## 6. Agent write authority

**Approved, blocked initially.** Agents cannot write business data in the first
slice. Do not widen existing agent scopes. Any future work-item write scope
requires a separate security review. Assignment gives responsibility, not
permission.

## 7. Standalone decisions

**Approved.** Simple decisions are standalone, human-only decisions attached to
work items. Multi-step processes, workflow approval gates and artifact reviews
continue using existing workflow approvals. Never duplicate an authoritative
workflow approval decision.

## 8. Backup, export, retention and reset

**Approved.** Include `operations.db` in host-level backup and reset. Define
retention, organization removal, local-owner reset, deletion behavior and
privacy considerations in Phase 1. Document the limitations of existing
project-only backup.

## 9. Work-write authorization

**Approved.** Phase 1 uses organization/project-scope `operations.work.write`.
Do not claim assignee-only, queue-only or creator-only write authorization. Any
later item-level policy requires a named authorization mechanism, migration plan
and tests.

## 10. Phase 1 permissions

**Approved.** Add only these permissions in Phase 1:

- `operations.read`
- `operations.write`
- `operations.work.write`
- `operations.work.assign`
- `operations.decision.review`
- `operations.definitions.read`
- `operations.definitions.manage`

Integrate them into the existing central RBAC policy and permission catalog.
Credential scopes remain a separate narrowing gate. Defer rule, resource,
reservation and integration permissions until their respective phases.

## 11. Audit contract

**Approved.** The existing audit category list is closed. Add `operations`
through a compatible audit-contract update. Preserve the existing hash chain,
actor types, delegation, redaction and mandatory/optional event behavior.

### Mandatory Phase 1 event names and safe metadata

All events below are **mandatory**. Consequential mutations must not succeed if
their mandatory audit event cannot be durably recorded, using the existing audit
preflight and durable spool/rollback behavior. Routine reads and
non-consequential timeline notes stay out of mandatory audit.

Every event uses the existing audit envelope, including actor type, actor id,
delegation chain, organization id, correlation id and action outcome where the
contract provides them. Metadata is limited to identifiers, type keys, version
numbers, state names, counts, relation names, changed-field names, decision
outcomes and reason codes. Never include personal fields, free text, prompts,
secrets or artifact content.

| Event | Requirement | Safe metadata |
| --- | --- | --- |
| `operations.definition.published` | Mandatory on successful publish. | Definition kind (`operation_type` or `record_type`), type key, version, published state. |
| `operations.definition.disabled` | Mandatory on successful disable. | Definition kind, type key, version, prior and new state. |
| `operation.created` | Mandatory on operation creation. | Operation id, operation type key, type version, initial state. |
| `operation.updated` | Mandatory on consequential update; routine reads and timeline-only notes are excluded. | Operation id, changed field names, prior and new state names when state changes. Never changed values. |
| `operation.closed` | Mandatory on close. | Operation id, prior state, closed state or outcome code. |
| `operation.cancelled` | Mandatory on cancellation. | Operation id, prior state, cancellation reason code. No free text. |
| `work_item.created` | Mandatory on work-item creation. | Work-item id, operation id when linked, kind, initial state, queue id and assignee type/id when set. |
| `work_item.assigned` | Mandatory on first assignment. | Work-item id, operation id when linked, assignee type (`person`, `team`, `queue`) and id, prior and new state. |
| `work_item.reassigned` | Mandatory on reassignment. | Work-item id, operation id when linked, prior and new assignee type/id, state. |
| `work_item.completed` | Mandatory on completion. | Work-item id, operation id when linked, completion criteria kinds satisfied, resulting state. |
| `work_item.cancelled` | Mandatory on cancellation. | Work-item id, operation id when linked, prior state, cancellation reason code. |
| `decision.recorded` | Mandatory when a standalone human decision is recorded; actor must be the human decider. | Decision id, work-item id, operation id when linked, decision outcome (`approved`, `rejected` or `change_requested`), decider user id. No note or free text. |
| `operation.link.created` | Mandatory when a contextual link is created. | Link id, source type/id, target type (project, run, artifact or work item) and id, relation name. |
| `operation.link.removed` | Mandatory when a contextual link is removed. | Link id, source type/id, target type/id, relation name, optional removal reason code. |

### Phase 2 run start and observation events

These events extend the same `operations` audit category for the Phase 2
workflow-run slices. Run lifecycle facts are also recorded in the operations
inbox and linked run state; they are not duplicated as workflow approvals.

| Event | Requirement | Safe metadata |
| --- | --- | --- |
| `operation.run.requested` | Mandatory when a new outbox run request is recorded; duplicate or replayed requests do not record another event. | Outbox id, source type/id, project id, workflow id and version, request key; optional operation id and work-item id. |
| `operation.run.dispatched` | Optional best effort after the host starts the run and links it. | Outbox id, run id, request key, workflow id and version; optional operation id, work-item id, source type/id. |
| `outbox.dispatch.failed` | Optional best effort when dispatch fails visibly; the outbox row keeps the error and retry state. | Outbox id, source type/id, reason code; optional operation id, work-item id, workflow id and version, request key. |

### Later-phase event families

The following families are documented for later phases and are not implemented
in Phase 1. Their exact events and metadata are reviewed before their phase:

- Reservations, resources and calendars: `reservation.created`,
  `reservation.changed`, `reservation.cancelled`, `resource.changed`,
  `calendar.changed`.
- Rules and triggers: `rule.published`, `rule.enabled`, `rule.disabled`,
  `trigger.changed`, `rule.action.executed`, `rule.action.denied`,
  `rule.run.failed`.
- Integrations and dispatch: `integration.event.accepted`,
  `integration.event.rejected`.
- Phase 2 run dispatch failures use the optional best-effort
  `outbox.dispatch.failed` event above.
- Exports: `operations.data.exported`.

## 12. Teams and queues

**Approved, with distinct semantics.**

- Teams are organization-owned groups of **human users** used for routing and
  assignment.
- Queues are organization-owned work-routing destinations and shared work views.
- Work items may be assigned to a person, team or queue.
- Team membership and queue membership do not grant RBAC permissions.
- Queue membership may control visibility and claiming behavior, but never
  creates authority.
- Do not create a second identity system or team-based roles.

Assignment expresses responsibility, not authorization. Existing RBAC and token
scopes remain authoritative. Phase 1 assignment targets are a person, team or
queue. Agent and plain service-identity work-item assignment and writes remain
outside Phase 1 pending the separate security review in decision 6.

## 13. Definitions and sample data

**Approved: API writes, read-only UI.**

- Definitions are created, validated, published, versioned and disabled through
  the API.
- The UI displays definitions and their status but does not provide a visual
  schema builder.
- Keep professional-services sample definitions in a clearly versioned
  repository template/sample location, separate from runtime implementation
  code: `samples/business-operations/professional-services/v1/` (files are
  added by the implementation slice, not this record).
- Make samples explicitly importable into an organization.
- Do not automatically seed every new organization with industry-specific
  sample data. Demo and test organizations may be provisioned with samples.

## 14. Pilot: professional-services client intake

**Approved.**

Sample operation type: `engagement`.

Sample record types:

- `client`
- `engagement`
- `engagement_intake`
- `statement_of_work`

### Phase 1 exit proof

- Create an `engagement` operation for a client.
- Capture typed intake information.
- Route an intake work item to a team or queue.
- Assign it to a human.
- Record a standalone human decision.
- Show the operation timeline, responsibility, commitment and due/overdue
  visibility.
- Demonstrate organization isolation and audit behavior.

### Phase 2 exit proof

- Start a published, provider-neutral `statement-of-work` workflow from a work
  item.
- Persist the operation-to-run link.
- Demonstrate that duplicate requests and host restarts do not create duplicate
  runs.
- Produce a draft artifact.
- Show linked run state and artifact evidence on the work item and operation.
- Enforce declared work-item completion criteria.
- Preserve existing workflow approval authority without duplicating decisions.

Do not make this pilot depend on calendars, automated rules, reservations,
integrations or resource scheduling. Those belong to later phases.

## 15. Later-phase architectural directions

**Approved with phase-gate reviews.** Record these directions now and require
review before implementation in each respective phase. The Phase 3, Phase 4 and
Phase 5 decisions are settled in their phase-gate sections below; Phases 6-7
still require their gate reviews. These are architectural directions, not
authorization to implement Phases 6-7 in M12.

| Direction | Approved direction | Review before implementation |
| --- | --- | --- |
| Dedicated organization automation service identity | Yes, least privilege; no administrative or human-decision authority. | Phase 3 |
| Rule operators and actions | Closed, bounded sets; no arbitrary scripts, expressions or URLs. | Phase 3 |
| Workflow scheduling | Trigger action only; no package-level schedule metadata initially. | Phase 3 |
| Time zones and calendars | Organization IANA time zone and manual calendars. Decide later whether holiday datasets are bundled or imported. | Phase 4 |
| Reservation conflicts | Immediate transaction plus conflict query and indexes; fixed-slot uniqueness may be an optimization. | Phase 5 |
| Inbound endpoints | Host-owned endpoints with runtime protocol adapters and vault access. | Phase 6 security review |
| Connections | Organization-scoped connections for automation that must outlive an individual user. | Phase 6 |
| Notifications | Platform emits notification events; integrations deliver them. Do not build a messaging product. | Phase 6 |
| Public outbound webhooks | Deferred until concrete demand and a signing, retry, rotation and rate-limit design exist. | After Phase 6 / Phase 7+ |
| Persistence topology | Single-host SQLite for the proposed phases; reconsider only when a real deployment requirement justifies it. | Later if a deployment need appears |
| Roles | Built-in roles only; custom roles and field-level permissions remain deferred. | Later |

## Relation to the former design §11.3 list

The former 21 unresolved questions map to the approved decisions as follows:

| Former question | Approved decision or open item |
| --- | --- |
| 1 Subsystem boundary | 1 |
| 2 Persistence | 2 |
| 3 Operation-to-project relationship | 3 |
| 4 Record type definition format | 4 |
| 5 Commitments | 5 |
| 6 Agent write authority | 6 |
| 7 Rule automation execution identity | 15; settled in the Phase 3 gate |
| 8 Rule condition/action model | 15; settled in the Phase 3 gate |
| 9 Workflow scheduling | 15; settled in the Phase 3 gate |
| 10 Time zone and holiday source | 15; Phase 3 trigger zones settled; holiday dataset remains an open item |
| 11 Reservation conflict storage | 15; fixed-slot optimization remains an open item |
| 12 Inbound integration hosting | 15 |
| 13 Organization-scoped connections | 15; details remain an open item |
| 14 Notification delivery | 15; Phase 3 emission boundary settled; delivery remains Phase 6 |
| 15 Outbound webhooks/API | 15; deferred |
| 16 Standalone decisions vs workflow approvals | 7 |
| 17 Operational visibility computation | 15; settled in the Phase 7 gate (direct queries over current state with `asOf`) |
| 18 Backup, export and retention coverage | 8 |
| 19 Custom roles and field-level permissions | 15 (deferred) |
| 20 Multi-host / server database | 15 |
| 21 Item-level work write authorization | 9 |

## Open items and decisions still requiring review

These are not Phase 0 blockers. They are recorded explicitly so later phases do
not treat them as already decided.

1. **Mandatory audit names for record, party, team, queue and commitment
   changes.** Decision 11 lists the approved mandatory Phase 1 events. It does
   not approve mandatory event names for these mutations. Phase 1 records their
   changes in the operational timeline. Review before P1.2
   (records, parties, commitments) and P1.3 (teams, queues) whether any of them
   need mandatory security-audit events; if so, add names and safe metadata in a
   contract update instead of reusing unrelated events.
2. **Operational visibility computation.** Phase 0 did not choose between direct
   queries/projections in the operations store and a separate
   analytics/reporting store (old design item 17). The design recommends direct
   queries/projections with `asOf` and rebuildable projections. Review before
   Phase 4/7 if measured scale requires more.
3. **Holiday datasets.** Decide whether holiday data is bundled or always
   imported before Phase 4 implementation.
4. **Organization-scoped connection details.** The organization-scoped direction
   is approved. Ownership, grant and schema details need review before Phase 6.
5. **Reservation fixed-slot optimization.** Interval conflict handling with
   immediate transactions is approved. Decide whether fixed-slot uniqueness is
   needed before Phase 5 based on measurement.
6. **Public outbound webhooks.** Deferred until concrete demand and a signing,
   retry, rotation and rate-limit design exist.
7. **Agent or plain service-identity work-item writes.** Blocked in Phase 1 by
   decision 6. Any future scope needs a separate security review; existing
   `agent` and service-identity scopes must not be widened implicitly.
8. **Exact rule action catalogue and inbound adapter contracts.** Direction is
   approved under decision 15. The Phase 3 rule action catalogue, operator set,
   event model and audit contract are settled in the Phase 3 gate decisions
   below. Exact inbound adapter contracts still require review before Phase 6
   implementation.

## Phase 7 gate decisions (approved 2026-12-23)

**Status:** approved Phase 7 gate decisions for M12 issue #950. They settle the
remaining visibility, UI, export, MCP and hardening review points from decision
15 and the decision-record open items. They add no implementation; the P7.1-P7.4
slices implement them.

### Phase 7 boundary

Phase 7 completes the operations operator surface and closes M12 with saved
views, bounded exports, accessible summary reporting, generic operations MCP
tools and hardening proof. It adds no second analytics store, custom roles,
agent business-data writes, industry modules, general rule editor or public
outbound webhooks.

### 1. Visibility computation

Operational visibility uses direct indexed reads over current `operations.db`
state with an explicit `asOf` and one shared read contract. No separate
analytics or reporting store is added; no alert state is stored. Home attention
counts and report summaries are derived from current state, so a stale
condition disappears automatically when the underlying state clears. Measured
query plans or representative data volumes decide any later index or projection
change.

### 2. Full UI and approval inbox

The full operations navigation covers Operations home/today, operations and
work items, queues, calendars and resources (extending the existing Phase 4
and Phase 5 pages, not duplicating them), rules and failures, integrations and
reports/saved views. Home shows attention counts and filtered entry links for
overdue work, at-risk and breached commitments, unclaimed queue work, waiting
decisions, failed rules or outbox actions, failed linked runs and reservation
conflicts, derived from current state and `asOf`.

The approval inbox shows existing workflow approvals and standalone operations
decisions in one inbox with clear separate sections. Workflow approvals remain
authoritative in the existing approval workspace and routes; standalone
decisions use the existing operations decision routes and permission. The API
check decides each action and who may decide.

Run, artifact and project pages gain related operation links only after an
`operations.read` API visibility check; they do not embed operation data without
that check. The accessibility target is keyboard operation, visible focus,
semantic headings and tables, meaningful labels, screen-reader text and
controls hidden by returned permissions. The API stays authoritative.

### 3. Saved views

Saved views are personal by default and may be shared read-only within the same
organization. Approved view types are `today`, `overdue`, `work_items`,
`queues`, `operations`, `commitments`, `resources`, `reservations` and `events`.
They store only bounded `filters` and `display` JSON objects; no arbitrary code
or query. Only the owner may update or delete a view. Writes use
`Idempotency-Key`, `ETag`/`If-Match`, Problem Details and organization scope;
cross-organization ids return 404. A saved view never grants access or changes
RBAC. No new permission is added: `operations.read` gates reads and owner
writes.

### 4. Exports and accessible reporting

Approved export datasets are `operations`, `work_items`, `commitments`,
`reservations`, `resources` and `events`; approved formats are `json` and `csv`.
Exports are bounded: default limit 1000, maximum 5000, with optional ISO 8601
`from` and `to` range. They require `operations.read`. Exports use safe
allowlisted columns that omit free text, personal fields and hidden
identifiers; event payloads recursively remove personal, contact and assignee
keys and drop oversized payloads. Every export writes mandatory
`operations.data.exported` audit with safe metadata only: `dataset`, `format`,
`rowCount`, `truncated`, `limit` and optional `from`/`to`; it never contains
export content, secrets or personal fields.

Accessible summary reporting uses an explicit `asOf` and returns current-state
counts, work-item aging buckets and queue summaries with semantic tables,
headings, labels and values. It stores no second alert-state source and no
hidden personal data. It is not a BI or analytics product.

### 5. Generic operations MCP tools

Approved generic operations MCP tools through the existing host `/api` gateway
are:

- Read-only: `list_operations`, `get_operation`, `list_work_items`,
  `get_work_item`, `list_queues`, `get_queue`, `list_calendars`,
  `get_resource_availability`, `list_events`.
- Writes: `create_work_item`, `update_work_item`, `request_reservation`.

All calls pass host RBAC, credential scopes and organization isolation per call
and return safe Problem Details on denial or missing data. Tools stay bounded
and typed; no arbitrary query, endpoint or bulk action is added. Writes require
explicit user confirmation through the existing confirmation pattern and
idempotency keys where the host route requires them. Never add approval
decision, rule or definition administration, integration administration,
batch, retry, builder, audit export or export tools. Agent scopes are not
widened; decision 6 still blocks agent business-data writes, and any future
agent work-item write scope needs a separate security review.

### 6. Hardening and proof

P7.4 verifies host backup and restore with `operations.db`, link checks,
organization isolation, ownership and snapshot consistency; tests migrations
from older `operations.db` layouts through the latest additive migration without
data or link loss; adds indexes or query bounds only with measurement or clear
need; and checks retention and reset policy for idempotency pruning,
organization removal, `--reset-owner`, audit spool behavior and bounded events,
diagnostics and exports. No stale secret or personal data may remain after
reset or removal. End-to-end industry examples run on a real host with the fake
runtime and adapter, covering professional-services intake and a second example
such as incident response, with visible failure or exception, restart recovery,
organization isolation, permissions, safe audit metadata and no-secret checks.
Remaining limitations are recorded in the layer document.

### 7. Out of scope

Custom roles, field-level permissions, autonomous agent loops, industry modules,
a general workflow editor for rules, a second analytics store without measured
need, public outbound webhooks and agent business-data writes remain out of
scope.

### 8. Alignment with build slices

- P7.0 (#950): these Phase 7 gate decisions recorded in the decision record and
  layer document; no implementation.
- P7.1 (#951): full operations navigation, home attention view, expanded
  approval inbox separation and related operation links.
- P7.2 (#952): saved views (migration 14), bounded exports with
  `operations.data.exported` audit, accessible summary reports and UI.
- P7.3 (#953): generic operations MCP tools through the existing gateway.
- P7.4 (#954): hardening, migration and recovery proof, industry examples and
  the Phase 7 exit proof. Phase 7 completes M12 after these slices.

## Impact of the Phase 0 decisions on existing design sections and M12 issues

The approved Phase 0 decisions settle the former Phase 0 questions in the
design document and M12 issue descriptions. The design document's section 11.3
now records resolved decisions and later-phase reviews. The Phase 3 gate
decisions below update the Phase 3 design status, permissions, audit contract
and build-issue scope. The design's labels keep existing behavior, approved
directions, later-phase proposals and phase-gate reviews separate.

No runtime, database schema, migration, API, UI, permission, audit, workflow
package or later-phase implementation is changed by this decision record.

## Phase 3 gate decisions (approved 2026-12-22)

**Status:** approved Phase 3 gate decisions for M12 issue #922. They record
architecture and contracts only. They do not add runtime code, schema
migrations, routes, UI, permissions, audit code or workflow packages. Baseline
checked: `origin/main` at `15f63fa`.

These decisions settle the Phase 3 review points in decision 15 and open item 8
for the scope of Phase 3. Design references: §§4.4-4.5, 5.3, 6.2, 6.4, 7.2-7.3,
7.5, 8.2-8.4 and 10 Phase 3.

### Phase 3 boundary

- Phase 3 builds on `operations.db`, the Phase 2 outbox and durable request key,
  the existing run observer/reconciler, the audit boundary and the diagnostics
  boundary. It adds no second execution engine. The conductor has no dependency
  on `StoryForge.Operations`.
- Included: append-only business event log, Events API and SSE, rule and trigger
  definitions with versions and dry-run test, organization automation service
  identity, event-triggered rule runs and closed actions, durable time triggers,
  host timer loop with claims/leases/catch-up, failure exceptions, diagnostics
  and a minimal rules/failures UI.
- Not included: inbound integrations, notification delivery, outbound
  integrations, external URLs/webhooks, arbitrary tools or scripts, package-level
  workflow schedules, resource reservations (including the reservation-request
  rule action, which belongs to the Phase 5 gate), calendars, holidays,
  business-hour calculations and full Phase 7 UI.

### 1. Automation service identity

- **Designation.** Each organization has at most one designated automation
  service identity in `operations.db`. It references an existing organization
  service identity from `app.db`; the operations store never creates or edits
  identity rows. A human Owner or Administrator with both
  `operations.rules.manage` and `organization.service_identities.manage`
  designates or clears the identity. P3.2 reserves and validates the rule
  version's identity reference field; P3.3 adds designation management and
  enforces that a rule cannot be enabled or evaluated without a designated
  active identity and a matching pinned reference. Enabling also requires the
  identity's roles to stay sufficient. The identity is used only by rule
  evaluation and keeps its existing organization roles. Changing the
  designation is mandatory-audited as `automation.identity.changed`.
- **Least privilege.** The identity may hold built-in organization roles needed
  by its actions (`viewer`, `contributor`, `manager`) and optional project roles
  for a project-run action. `owner` and `administrator` roles are rejected for
  the automation identity. It cannot receive `operations.rules.manage`,
  `operations.definitions.manage`, `operations.decision.review`,
  `approval.review`, organization lifecycle or membership permissions, service
  identity or agent management, connection management, `audit.*`,
  `installation.*` or `auth.manage`. A built-in role can carry a human-only
  permission; the human-only guard still blocks that permission for the
  automation identity. Token scopes, if a token is issued, stay limited to
  `read` and `run`; no `approve`, `admin` or audit scope is allowed. Internal
  rule evaluation uses the identity record and its role snapshot; it needs no
  bearer token.
- **Human-only guard.** Rule and trigger create, edit, validate, enable, disable,
  test, retry and identity changes are human-only. The route policy and service
  checks reject non-human actors even if a role assignment or token scope would
  otherwise allow a permission. Standalone decisions and run approvals stay
  human-only; a rule has no action that approves or creates those decisions.
- **Pinning.** A published rule version records the automation identity id it
  runs as. Changing the organization designation does not rewrite published
  versions; a human publishes a new rule version to use the new identity. If the
  recorded identity is disabled, removed or lacks a required permission, the
  rule run fails visibly and never falls back to the editor or another identity.
  The audit actor for execution events is the automation identity type
  `service`; delegation records the rule id and version, rule run id and source
  trigger or event. The human editor is not the execution actor.

### 2. Business event model

- **Storage.** Add an append-only, organization-scoped `business_events` table
  family in `operations.db` with additive idempotent migration. Each row has an
  opaque `evt_` id, store-assigned `sequence` (a monotonically increasing
  integer that is never reused; it defines append order and keyset pagination
  within an organization), stable dotted `event_type`, `subject_type`,
  `subject_id`, `source`, optional `correlation_id`, `event_key` unique per
  organization, a small safe `payload_json`, `occurred_at` and `created_at`.
  Rows are immutable. The table has a unique constraint on
  `(organization_id, event_key)` and indexes `(organization_id, sequence)`,
  `(organization_id, event_type, sequence)` and
  `(organization_id, subject_type, subject_id, sequence)`. The Events API
  cursor is an opaque encoding of the last returned `sequence`.
- **Event keys.** The unique key is chosen by the producer:
  - internal command event: `cmd:<commandId>:<eventIndex>:<eventType>`, where
    `commandId` is the stored idempotency key or a generated command id written
    in the same transaction and `eventIndex` starts at 0 for commands that
    write more than one event;
  - run observation event: `run:<runId>:<runSequence>` from the existing run
    inbox/link sequence;
  - rule-produced event (except `notification.requested`):
    `rule:<ruleRunId>:<actionIndex>:<eventType>`;
  - `notification.requested`: `notification:<subjectType>:<subjectId>:<conditionKey>`;
  - time trigger event: `trigger:<triggerId>:<scheduledFor>:<eventType>`, with
    `scheduledFor` in canonical UTC;
  - integration event (Phase 6): the verified provider event id.
  A duplicate key in the same organization is discarded and increments a
  duplicate counter for diagnostics; it never inserts a second row. The rule
  run input key is `trigger_or_event_key`: a business event's `event_key` for
  event triggers, or `trigger:<triggerId>:<scheduledFor>` for time triggers.
- **Safe payload.** `payload_json` is a JSON object of at most 4096 serialized
  bytes, depth 2, 24 keys, 16 array items and 256 characters per string. Values
  are opaque ids, type keys, state names, version numbers, timestamps, counts,
  relation names and safe reason or outcome codes. Personal fields, free text,
  prompts, secrets, tokens and artifact content are rejected or never written.
  Oversized or invalid payloads fail validation before the transaction commits.
- **Approved Phase 3 event types.** These stable dotted types form the initial
  registry and cover the existing Phase 1/2 timeline vocabulary. Adding a type
  requires a contract update; rule action targets and payload mappings use only
  registered types.
  - Operations and records: `operation.created`, `operation.updated`,
    `operation.state_changed`, `operation.closed`, `operation.cancelled`,
    `operation.link.created`, `operation.link.removed`, `record.created`,
    `record.updated`.
  - Parties, teams and queues: `party.created`, `party.updated`,
    `team.created`, `team.updated`, `team.disabled`, `queue.created`,
    `queue.updated`, `queue.disabled`.
  - Commitments: `commitment.created`, `commitment.due_changed`,
    `commitment.fulfilled`, `commitment.cancelled`.
  - Work items and decisions: `work_item.created`, `work_item.updated`,
    `work_item.status_changed`, `work_item.assigned`, `work_item.reassigned`,
    `work_item.completed`, `work_item.cancelled`,
    `work_item.dependency_added`, `work_item.dependency_removed`,
    `work_item.decision_requested`, `decision.recorded`.
  - Run bridge: `work_item.run_requested`, `work_item.run_dispatched`,
    `operation.run.requested`, `operation.run.dispatched`,
    `outbox.dispatch.failed`, `run.queued`, `run.started`,
    `run.waiting_for_approval`, `run.succeeded`, `run.failed`, `run.cancelled`,
    `run.resumed`, `run.changes_requested`, `run.retry_requested`,
    `run.resume_requested`, `run.reconciled`.
  - Automation: `trigger.fired`, `trigger.slot_skipped`, `trigger.failed`,
    `rule.run.failed`, `notification.requested`.
- **Producers and mappings.** Existing Phase 1 commands write the same
  `event_type` as their timeline entry in the same transaction as the business
  change, timeline entry and outbox rows (for example `work_item.updated`,
  `work_item.status_changed`, `work_item.dependency_added`,
  `commitment.due_changed`, `team.created`, `queue.created`,
  `operation.state_changed`, `operation.link.created`). `record.transition`
  maps to `record.updated`; there is no separate `record.transitioned` event.
  Run request writes `work_item.run_requested` for a work-item target or
  `operation.run.requested` for an operation target; dispatch writes
  `work_item.run_dispatched` and/or `operation.run.dispatched`; outbox failure
  writes `outbox.dispatch.failed`; observed run transitions write the matching
  `run.*` event and reconciliation writes `run.reconciled`, all in the same
  transaction as the inbox/link state update. `operation.run.requested`,
  `operation.run.dispatched` and `outbox.dispatch.failed` are business events
  and also keep their existing audit event names. Rule actions write
  their event in the rule action transaction. The Events API reads only; rule
  evaluation runs asynchronously after events commit. `trigger.slot_skipped`
  records skipped slots with a safe count and first/last skipped instants (§4);
  `trigger.fired` records a fired slot; `trigger.failed` records a trigger
  failure visible in the rule and trigger views.

### 3. Closed rule model

- **Rule versions.** A rule has an opaque `rule_` id, organization, owner,
  status (`enabled` or `disabled`) and immutable versions numbered from 1. A
  version stores one immutable trigger definition, at most 16 conditions, at
  most 8 actions, the automation identity id and a closed schema/catalogue
  version. The trigger definition owns kind, event filter, schedule or time
  condition and IANA zone. The durable trigger row in §4 owns only runtime
  state and operational settings. Edits create a new immutable version.
  Published versions never change. Disabled rules stop evaluating; enabling,
  disabling, validating and dry-run testing require `operations.rules.manage`;
  reading rule internals requires `operations.rules.read`.
- **Triggers.** One trigger exists per rule version.
  - Event trigger: exact `eventType` filter, optional exact `source` and optional
    exact `subjectType`. No wildcard, regex or payload condition in the trigger
    filter.
  - Time trigger: one of (a) a fixed instant in UTC, (b) a repeat rule of either
    a fixed interval (minimum 60 seconds) or a weekly local-time schedule
    (weekday set and local `HH:mm` with an explicit IANA time zone), or (c) an
    offset before or after a referenced time. Allowed references are
    `commitment.due_at`, `commitment.service_window_start`,
    `commitment.service_window_end` and `work_item.due_at`; Phase 5 may add
    reservation start and end. An offset is a signed duration from 1 second to
    365 days. The referenced instant is resolved from current state at
    evaluation; if it is missing, changed or no longer valid, the pending slot
    is cancelled or superseded and the result stays visible.
  - Recurring local schedules use the explicit IANA zone and the DST policy in
    §8.1: a nonexistent local time resolves to the next valid instant within
    the same window, or the window starts at its first valid instant; a repeated
    local time resolves to the first occurrence unless the definition says the
    second. The server operating-system time zone is never used.
  - Workflow scheduling is only a rule action that requests a workflow run.
    Package-level schedule metadata remains deferred.
- **Conditions.** Conditions are a flat AND list, evaluated in order against
  current state. Comparison operands are a literal scalar/list or a declared
  field path. Supported operators are the closed set `==`, `!=`, `<`, `<=`,
  `>`, `>=`, `contains`, `in`, `is empty` and `within business hours`.
  `within business hours` is reserved for Phase 4 and is rejected at validation
  until a governing calendar exists. Literal lists are bounded to 64 scalars.
  Comparisons are type-checked: numbers compare numerically, UTC timestamps
  compare by instant, strings compare ordinally, `contains` works on a string
  substring or list membership, `in` tests field membership in a literal list,
  and `is empty` is true for missing, null, empty string or empty list. All
  comparisons on missing values are false except `is empty`. No arithmetic,
  functions, nesting, loops, regex, scripts or dynamic field access are allowed.
- **Declared paths.** Paths come from a fixed allowlist: event fields
  (`event.type`, `event.source`, `event.subject.type`, `event.subject.id`,
  `event.correlationId`, and approved payload keys), kernel fields of the linked
  subject or operation, work item, commitment, decision, or record; and
  `evaluation.now` in UTC. Record paths are limited to declared fields that are
  not sensitivity-tagged `personal` or `financial`. Reservation and calendar
  paths are rejected until Phase 5 and Phase 4. Every path records the state
  time read in the rule run.
- **Closed action catalogue (Phase 3, version 1).** Each action has a stable
  kind, a declared target, bounded field mappings from declared paths or
  literals, and target validation using the existing operations services.
  - `work_item.create`: create a work item, linked to the event subject operation
    when present; fields are validated against the existing create-work-item
    rules and completion criteria.
  - `work_item.update`: update declared mutable work-item fields; no direct
    state or approval field.
  - `work_item.transition`: move a work item through an allowed non-terminal
    transition under the automation identity using `TransitionWorkItem`;
    completion and cancellation stay explicit methods and are not transition
    action targets in v1. It cannot enter `waiting_for_decision`, record a
    decision, or bypass a dependency.
  - `work_item.assign`: assign to an active organization person, team or queue
    permitted by Phase 1; agents and service identities are not assignable.
  - `work_item.set_priority` and `work_item.set_due`: set validated priority or
    UTC due time.
  - `operation.transition`: move an operation through an allowed transition in
    its type definition, with the same state validation as the API.
  - `record.update` and `record.transition`: update declared safe fields or move
    a record through an allowed transition in its published type definition;
    both map to the existing `record.updated` event.
  - `commitment.create`, `commitment.change_due`, `commitment.fulfill` and
    `commitment.cancel`: use the existing commitment validation and state rules;
    they map to `commitment.created`, `commitment.due_changed`,
    `commitment.fulfilled` and `commitment.cancelled`.
  - `event.emit`: emit an event from the closed rule-emittable registry. In
    Phase 3 the only allowed type is `notification.requested`, with a bounded
    safe payload; no delivery occurs.
  - `workflow.run.request`: request a visible published workflow package and
    exact version with typed input mappings from declared paths or literals.
    Project id is a fixed/mapped visible project. The request goes through the
    existing outbox and durable request key, and the target project must grant
    `workflow.execute` to the automation identity.
  - Side-effect mappings: each action writes the matching existing business
    event type for its target (`work_item.created`, `work_item.updated`,
    `work_item.status_changed`, `work_item.assigned`/`reassigned`,
    `operation.state_changed`, `record.updated`, commitment events, or
    `work_item.run_requested`/`operation.run.requested` for a run request);
    `event.emit` writes `notification.requested`.
  - Escalation is composed from these primitives in one rule version: for
    example set priority, create an exception work item, request a workflow run
    and emit a notification event. There is no privileged escalation primitive
    and no partial success: all actions commit in one transaction or none do.
  - Deferred actions: `reservation.request` belongs to Phase 5 gate/implementation
    (`P5.0`/`P5.3`); creating standalone decision or approval requests is not
    allowed in Phase 3 because decisions remain human-only; outbound integration
    calls belong to Phase 6; arbitrary `emit` types are rejected.
- **Validation and dry-run.** Validation checks schema, trigger shape, operator
  and path allowlists, action catalogue membership, target shape, field mapping
  types, limits, workflow visibility and exact version, and identity
  eligibility. Invalid rules fail with Problem Details and stable codes. The
  dry-run test endpoint evaluates a version against a sample event in read-only
  mode and reports matched conditions and planned actions with no side effects,
  no event, no timeline entry and no outbox row. Rule actions never run inside
  an API write transaction; event evaluation is asynchronous after commit.

### 4. Time trigger runtime

- **Ownership.** The pinned rule version owns the immutable trigger definition:
  kind (`event` or `time`), event filter, time condition (fixed instant,
  interval or weekly local schedule with explicit IANA zone, or relative offset)
  and allowed reference. The durable trigger row owns runtime fields and
  operational settings only: opaque `trg_` id, organization, rule id and version
  pin, enabled flag (mirrors rule status), `next_due_at` in UTC, `last_fired_at`,
  catch-up policy (`latest` default, `skip`, bounded `all`), `catch_up_limit`
  (1-100), retry policy (max attempts 1-10, default 3; base backoff 5 seconds
  with exponential growth capped at 300 seconds), owner, state, `claimed_by`,
  `claimed_at`, `claimed_scheduled_for`, `lease_token`, `lease_expires_at`,
  attempt count, last safe failure code and last skipped summary. Event triggers
  have no `next_due_at`. A trigger definition change requires a new rule version
  and emits `rule.published`; runtime setting changes emit `trigger.changed`;
  rule enable/disable emits `rule.enabled`/`rule.disabled` and updates the
  trigger enabled flag in the same transaction.
- **States and fencing.** Time states are `scheduled` (enabled, waiting for
  `next_due_at`), `due` (claimed for evaluation), `running` (rule evaluation in
  progress), `succeeded` (one-shot trigger finished; a recurring trigger returns
  to `scheduled` with its last outcome succeeded), `failed` (retry exhausted or
  manual retry needed), `disabled` and `cancelled`. The claim transaction writes
  a new unique `lease_token`, `claimed_by`, `claimed_at`,
  `claimed_scheduled_for`, `status=due` and `lease_expires_at` (default 30
  seconds). The worker moves `due` to `running` only while its token matches and
  the lease is unexpired. The action transaction that commits rule effects
  compares the token and lease in the same transaction; a missing, expired or
  replaced token aborts with `stale_claim` and commits no side effect. Lease
  renewal extends expiry only for the same token before it expires. Reclaim
  after expiry rotates the token, so an old worker can never commit after
  reclaim.
- **Timer loop.** The host starts the loop once at startup and then on a
  configurable interval, default 15 seconds and valid range 5-60 seconds. It
  reads enabled rows with `next_due_at <= now` in `(next_due_at, organization_id)`
  order and claims a bounded batch (default 20) in one immediate transaction
  using the claim state above. A second tick or stale process cannot claim a
  live lease. No process-memory timer or `Task.Delay` is the source of truth.
  The claim stores `claimed_scheduled_for` and computes the next due instant
  before evaluation, so a crash cannot loop forever on the same slot. The unique
  fire key `(trigger_id, scheduled_for)` prevents duplicate firing. An expired
  lease reclaims the same claimed slot to finish it once. Evaluating a late slot
  uses its original due time and current state.
- **Catch-up and missed slots.** While the host is down, the stored policy
  controls missed slots. `latest` evaluates only the most recent missed slot
  once and then schedules the next future slot; older missed slots are recorded
  as skipped. `skip` evaluates no missed slot; bounded `all` evaluates up to
  `catch_up_limit` missed slots oldest first and records any excess as skipped.
  The platform never runs unbounded catch-up. `trigger.slot_skipped` is the
  authoritative skipped-slot record: one bounded event per missed-slot
  resolution, not one per missed slot, with
  `trigger:<triggerId>:<scheduledFor>:trigger.slot_skipped` where
  `scheduledFor` is the last skipped slot, and safe payload keys `policy`,
  `skippedCount`, `firstSkippedFor` and `lastSkippedFor`. Trigger history,
  diagnostics and the failures view link to this event; no competing per-slot
  audit/diagnostic line is written.
- **Evaluation and retry.** A time trigger evaluates its rule through the same
  rule engine as event triggers. A workflow run is never executed inline; a
  rule action requests it through the outbox. A failed trigger or rule run marks
  the trigger and rule run failed, records a diagnostic occurrence and creates
  one exception work item per failed run key. Retry is bounded per trigger with
  backoff or manual retry when the failure is safe. Since all rule action
  effects commit atomically or roll back, a failed run has no partial effects;
  retries reuse the deterministic rule run and fire keys and cannot create
  duplicate work items, events or runs. Outbox retry remains the existing
  outbox dispatcher's responsibility.
- **Rule run records.** Add `rule_runs` and `rule_run_actions` with opaque
  `rrun_` and `ract_` ids, claim owner, `lease_token` and expiry, input event or
  trigger id, rule id and version, `trigger_or_event_key`, state read time,
  status (`pending`, `running`, `succeeded`, `not_matched`, `failed`), outcome,
  safe action results, attempt count and safe failure code.
  `trigger_or_event_key` is the event `event_key` for event triggers or
  `trigger:<triggerId>:<scheduledFor>` (canonical UTC) for time triggers. A rule
  run is unique by `(rule_version, trigger_or_event_key)`. An expired running
  claim is reclaimed by the recovery pass only after rotating the lease token;
  replay returns the existing run and never repeats a committed effect. A
  retried failed run reuses the same rule run identity and attempt counter. The
  rule run records the state time it read and the automation identity id.

### 5. Phase 3 permissions and role placement

Add only these two permissions in Phase 3 to the central RBAC policy, permission
catalog and default-deny route map. Credential scopes remain a separate
narrowing gate.

| Permission | Meaning | Built-in roles | Scope and constraints |
| --- | --- | --- | --- |
| `operations.rules.read` | Read rules, versions, triggers, rule runs, action results and failures. | Manager, Administrator, Owner | Organization scope, human-only. Not granted to Viewer or Contributor, agents or service tokens. The route and service reject non-human actors even if a role or scope would allow it. |
| `operations.rules.manage` | Create, version, validate, test, enable, disable, retry and change trigger or automation identity settings. | Administrator, Owner | Organization scope, human-only. Never granted to a service identity or agent. The route and service reject non-human actors even if a role or scope would allow it. |

The existing `operations.read` permission continues to cover business events and
ordinary operations reads. Rule reads and management are both human-only; an
agent or service token cannot read rule internals unless a future decision
changes this. Rule management never grants the automation identity extra
permissions, and an identity's roles never let it manage rules or definitions.

### 6. Phase 3 audit contract

All Phase 3 events use the existing `storyforge.audit/v1` `operations`
category and hash chain. Mandatory events follow audit preflight and durable
spool/rollback behavior: a consequential mutation or action side effect must
not commit if its mandatory audit event cannot be durably recorded. Optional
events never block a response. Safe metadata is limited to identifiers, type
keys, versions, state names, counts, relation names, changed-field names,
outcomes and reason codes. Never include personal fields, free text, prompts,
secrets or artifact content. The metadata allowlist must reject unknown keys.

| Event | Requirement | Safe metadata |
| --- | --- | --- |
| `rule.published` | Mandatory when a new immutable rule version is published. | `ruleId`, `version`, `triggerKind`, `actionKinds`, `automationIdentityId`. |
| `rule.enabled` | Mandatory when a rule changes to enabled. | `ruleId`, `version`, `automationIdentityId`, `state`. |
| `rule.disabled` | Mandatory when a rule changes to disabled. | `ruleId`, `priorState`, `newState`; optional `version`. |
| `trigger.changed` | Mandatory when a trigger row is created outside rule publishing, or its runtime catch-up policy/limit, retry policy, cancellation, manual retry or other runtime state changes. A rule publish, trigger definition change (schedule, filter, relative reference, zone or kind) or rule enable/disable does not duplicate this event: definition changes require a new rule version and emit `rule.published`, and rule enable/disable emits `rule.enabled`/`rule.disabled` while updating the trigger enabled flag in the same transaction. | `triggerId`, `ruleId`, `version`, `triggerKind`, `changedFields`; optional `priorState`, `newState`. |
| `automation.identity.changed` | Mandatory when the organization designates, changes or clears its automation identity. | `state` (`designated`, `changed` or `cleared`); optional `priorIdentityId`, `newIdentityId`. |
| `rule.action.executed` | Mandatory for every rule action side effect. No event is emitted for dry-run tests or condition-only evaluation. | `ruleId`, `version`, `ruleRunId`, `actionKind`, `outcome`; optional `operationId`, `workItemId`, `projectId`, `outboxId`, `runId`, `targetType`, `targetId`. |
| `rule.action.denied` | Mandatory when an action is denied by permission, scope or human-only check. | `ruleId`, `version`, `ruleRunId`, `actionKind`, `reasonCode`; optional `operationId`, `workItemId`, `projectId`, `targetType`, `targetId`. |
| `rule.run.failed` | Optional best effort; visible rule run state, diagnostic occurrence and exception work item are required. | `ruleId`, `version`, `ruleRunId`, `reasonCode`; optional `triggerId`, `eventId`, `actionKind`, `operationId`. |

Actor and delegation rules: management events use the human manager as actor;
execution events use the automation service identity as actor type `service`,
with delegation carrying rule id/version, rule run id and source event or
trigger. The editor is not the execution actor. A rule action denial or failure
records the automation identity and safe reason code, never free text from the
record or event payload. Rule execution events do not duplicate workflow
approval decisions; existing workflow approvals stay in their own audit and
inbox path.

### 7. Failure visibility, diagnostics and exception work items

- **Visibility.** A failed rule run is visible through the rule run record,
  action results, the trigger row when time-triggered, the rules and failures
  page and the Events API. The failed run shows which action failed, the safe
  failure code and whether manual retry is safe. A rule failure or denied action
  never silently drops work.
- **Diagnostics.** The host writes a diagnostic occurrence through the existing
  diagnostics boundary with links or correlation ids to the rule run, trigger
  or event, operation when present and exception work item. The operations
  store never writes the diagnostics store directly.
- **Exception work item.** One open work item of kind `exception` is created per
  failed rule run key, linked to the affected operation when one exists, with a
  safe summary from the failure code and a correlation reference to the rule
  run. It uses no personal fields or free text from the source. Creation is
  idempotent by the rule run key, so replay and retry do not create duplicates.
- **Retry safety.** A failed rule run has rolled back all action effects. A
  time trigger may retry automatically within its bounded per-trigger policy and
  backoff. Manual retry of a failed trigger or rule run requires
  `operations.rules.manage`, reuses the deterministic rule run and fire keys,
  and records a `trigger.changed` audit with `retry` in `changedFields` when it
  changes a trigger. Outbox dispatch failures stay in the existing outbox retry, lease
  and visibility rules and are not treated as rule evaluation failures.

### 8. Notification event boundary

`notification.requested` is the only rule-emittable event type in Phase 3. It is
written by the `event.emit` action with safe subject references, a condition key,
an attention type code and a severity code. It never contains recipient
addresses, message bodies, phone numbers, chat ids, credentials or delivery
state. It uses the notification event key in §2 per organization, so repeated
triggers of the same active condition are discarded as duplicates. The
event is a delivery handoff for Phase 6 integrations, not a stored alert-state
source of truth; in-app alerts remain derived from current state and disappear
when the condition clears. Phase 3 adds no email, SMS, chat or webhook delivery
and no delivery credential storage.

### 9. Open items after this gate and issue alignment

- Resolved here: automation identity, closed rule operators/actions,
  workflow-scheduling rule, Phase 3 event and audit contracts, Phase 3
  permissions, time-trigger claims/leases/catch-up/retry, failure visibility and
  notification boundary (decision 15 and open item 8 Phase 3 portion).
- Still open for later gates or reviews: operational visibility computation
  (Phase 4/7), holiday datasets (Phase 4), fixed-slot reservation optimization
  (Phase 5), reservation-request rule action (Phase 5), organization-scoped
  connection details, inbound adapter contracts and notification delivery
  (Phase 6), public outbound webhooks (after Phase 6), agent or plain
  service-identity work-item writes (separate security review), and mandatory
  audit names for record, party, team, queue and commitment changes where not
  approved.
- Alignment with build slices: P3.1 implements the event log/API/SSE and
  producers; P3.2 implements versioned definitions, permissions, audit and
  dry-run test; P3.3 implements the automation identity, event rule runs, closed
  actions, outbox run requests and failure visibility; P3.4 implements the host
  timer loop and time triggers; P3.5 implements the minimal rules and failures
  UI and the Phase 3 exit proof. Phase 3 is complete. P4.2 can then use the timer
  loop and rules for commitment risk.

## Phase 4 gate decisions (approved 2026-12-22)

**Status:** approved Phase 4 gate decisions for M12 issue #934. They settle the
Phase 4 review points from decision 15 and are implemented by P4.1 (#924), P4.2
(#930) and P4.3 (#928). They do not approve Phase 5 resource booking or
reservations, external calendar sync, a bundled holiday dataset or Phase 7 full
UI.

### Phase 4 boundary

Phase 4 adds one organization default IANA time zone, organization-owned
calendars with weekly windows, date overrides, dated exceptions and closures,
DST-safe business-day and business-hour evaluation, configurable commitment risk
and permanent breach facts, and shared at-risk, today, overdue and bottleneck
views with explicit `asOf`. Calendars constrain commitment deadlines and service
windows; they do not start automations. Commitment risk uses the Phase 3 timer
loop, rules, events and milestone history. No resource availability, booking,
reservations, external calendar synchronization, second analytics store or
full Phase 7 operations UI is added.

### 1. Organization time zone and calendars

- **One organization default IANA time zone.** It is stored in `operations.db`
  (`organization_time_zones`, migration 11) with UTC as the default when no row
  exists. Invalid names and Windows time-zone ids are rejected. The setting is
  read with `operations.read` from `GET /api/operations/organization-time-zone`
  and changed with `PUT /api/operations/organization-time-zone` using an
  `Idempotency-Key`, optional `If-Match`, and `ETag` response. User `timezone`
  preferences remain display preferences; where a user preference exists it is
  still used by the existing today/overdue display views, otherwise the
  organization default is used, then UTC.
- **Calendar model.** A calendar has its own IANA time zone, bounded recurring
  weekly windows (`mon`..`sun`, local `HH:mm` start and end where end is later
  than start on the same local day), dated overrides that replace a date's
  weekly windows, dated exceptions that add one-off open windows for a date, and
  closures over inclusive local date ranges. Closure wins over an override or
  exception; a date override replaces the weekly baseline; dated exceptions are
  appended; windows are resolved to UTC instants and merged. A calendar update
  or closure changes later evaluation from current state; it does not rewrite
  stored commitment due snapshots or past breach facts.
- **No bundled holiday dataset.** Holidays are ordinary closures, date
  overrides or dated exceptions entered by an operator. Importing a holiday
  dataset through an integration remains deferred to Phase 6.
- **Routes and permissions.** `GET /api/operations/calendars` and
  `GET /api/operations/calendars/{calendarId}` require `operations.read`;
  create, update and delete require `operations.resources.manage` (human-only),
  `Idempotency-Key` and `If-Match` on update/delete, return `ETag`, and hide
  cross-organization ids as 404. Create, update and delete are audited with
  `calendar.changed`.

### 2. Time zone and DST resolution

All stored timestamps are UTC. Local evaluation always uses the calendar's
 explicit IANA zone or the organization default; the host operating-system time
 zone is never used. The calendar library resolves a nonexistent spring-forward
local time to the first valid instant at or after the requested wall time (a
window starts at the first valid instant). A repeated fall-back local time
resolves to the first occurrence unless a later phase defines otherwise. Window
boundaries are materialized once per period; a continuous window crossing DST
keeps its wall-clock end resolved in the governing zone. The policy is tested
with `America/New_York` for both spring-forward and fall-back transitions.

Business-day and business-hour deadlines are evaluated against the governing
calendar, not fixed 24-hour or 8-hour blocks:

- An anchor instant counts as the first business day when that local date has
  an open window that ends after the anchor. The deadline for "within N business
days" is the last open-window end of the Nth such business day. Dates that are
  closed (weekly, closure, override with no windows) do not count.
- "Within N business hours" consumes remaining open time from the anchor across
  resolved windows until N open hours are used; closed periods do not consume
  time. Searches are bounded to 10 years and fail with a validation error when
  the calendar has no suitable open window.
- A commitment with a governing calendar stores the computed UTC `dueAt`
  snapshot plus `calendarId`, `deadlineKind` (`fixed`, `business_days` or
  `business_hours`), `deadlineAmount` and `deadlineAnchorAt`. Later evaluation
  recomputes the effective deadline from the current calendar without rewriting
  the stored snapshot. Existing manual due-at, service-window and time-zone
  commitment commands remain valid.
- A service window that references a governing calendar must fall inside one
  open calendar window at write time. If a later calendar change closes that
  time, risk evaluation reports a calendar conflict rather than editing the
  stored window.

### 3. Commitment risk model

- **Derived risk only; no separate explicit risk flag.** At-risk is computed
  from current commitment state, the governing calendar and a configurable risk
  policy. It is a derived `riskStatus` (`at_risk`) and is not a stored alert
  source; when the condition clears, it disappears from reads and views. The
  commitment lifecycle state is unchanged by at-risk.
- **Risk policy is organization-owned per operation type.** One organization
  default policy plus optional overrides keyed by operation type are stored in
  `commitment_risk_policies` (migration 11). A policy has
  `atRiskLeadSeconds` (0 to 2,592,000; 0 disables lead-time at-risk) and
  `requireIncompleteWork` (when true, at least one non-terminal work item linked
  to the commitment's operation must remain). No SLA values are hardcoded; the
  default is zero lead and no incomplete-work condition. Policies are read with
  `operations.read` from `GET /api/operations/risk-policy` and changed with
  `PUT /api/operations/risk-policy` by a human with `operations.rules.manage`,
  with `Idempotency-Key` and audit `commitment.risk_policy.changed`. The body
  names an optional `operationTypeKey` (absent means the organization default).
- **At-risk condition.** A non-terminal, non-breached commitment is at risk when
  (a) a governing calendar no longer contains its service window, or (b) its
  risk reference is within `atRiskLeadSeconds` before the deadline or service
  window start, and the incomplete-work condition is satisfied when configured.
  Repeated timer ticks record at most one `commitment.at_risk` event and timeline
  entry for the same condition key
  `commitment.at_risk:{commitmentId}:{reasonCode}:{unixSeconds}` (Unix seconds
  of the risk reference instant). Rule
  escalation uses the Phase 3 event pipeline and is replay safe. If the
  condition clears and later returns with the same key, no duplicate escalation
  is created; a changed commitment deadline or reference creates a new key.
- **Breach is permanent.** Once the effective due instant passes, or a service
  window end passes, without fulfillment or cancellation, risk evaluation writes
  one `commitment_breaches` row, sets the commitment state to `breached`, and
  records one `commitment.breached` event and timeline entry with key
  `commitment.breached:{commitmentId}`. A later fulfillment or cancellation
  changes the commitment state but keeps the breach row and event. Breach
  evaluation does not depend on a policy threshold.
- **Timer and replay.** The existing host timer loop calls commitment risk
  evaluation before claiming due time triggers on each tick. All checks are in
  `operations.db`, so a restart resumes from stored commitments, calendars,
  policies and unique event keys. Views compute the same risk state at the
  caller's `asOf` without writing alerts.

### 4. Operational visibility read model

- All visibility routes use the same `operations.db` read model and an explicit
  `asOf` instant (default current UTC time), organization scope and
  `operations.read`. There is no second analytics store and no stored alert
  source.
- Existing `GET /api/operations/today` and `GET /api/operations/overdue` keep
  their shapes and use the organization default time zone when no user display
  preference exists. Effective commitment deadlines from the governing calendar
  are used for comparisons.
- `GET /api/operations/views/at-risk?asOf=` lists current non-terminal
  commitments whose derived risk is `at_risk` plus breach facts from
  `commitment_breaches` with effective deadlines and safe reason codes.
- `GET /api/operations/views/bottlenecks?asOf=` reports queue aging, overdue
  items by queue, waiting time, upcoming due work within 24 hours, open and
  overdue work items, non-terminal overdue commitments and open decisions. It
  includes the metric window and definitions in the response.

### 5. Phase 4 permissions and role placement

Add only `operations.resources.manage` in Phase 4 to the central RBAC policy,
permission catalog and default-deny route map. Credential scopes remain a
separate narrowing gate.

| Permission | Meaning | Built-in roles | Scope and constraints |
| --- | --- | --- | --- |
| `operations.resources.manage` | Create, update and delete calendars and change the organization default time zone. | Manager, Administrator, Owner | Organization scope, human-only. Not granted to Viewer or Contributor, agents or service tokens. |

Risk policy management uses the existing human-only `operations.rules.manage`
permission. Calendar and time-zone reads and all Phase 4 views use
`operations.read`. The new route entries are present in the default-deny map.

### 6. Phase 4 audit and event contract

Phase 4 uses the existing `storyforge.audit/v1` `operations` category, hash
chain, preflight and rollback behavior. Mandatory events fail closed when audit
is unavailable; safe metadata rejects unknown keys and free text.

| Event | Requirement | Safe metadata |
| --- | --- | --- |
| `calendar.changed` | Mandatory when a calendar is created, updated or deleted. | `calendarId`, `changeType` (`created`, `updated` or `deleted`); optional `timeZone`, `changedFields`. |
| `organization.time_zone.changed` | Mandatory when the organization default time zone changes to a different valid IANA zone. | `priorTimeZone`, `timeZone`. |
| `commitment.risk_policy.changed` | Mandatory when the organization default or an operation-type risk policy is created or changed. | `operationTypeKey` (`default` for the organization default), `atRiskLeadSeconds`, `requireIncompleteWork`; optional `changedFields`. |

`commitment.at_risk` and `commitment.breached` are approved business event types
written with safe payload keys (`commitmentId`, `operationId`, `kind`, `state`,
`riskStatus`, `reasonCode`, `referenceAt`, `conditionKey`) and an immutable
timeline entry. They are not audit events; they trigger Phase 3 rules through
the event log. `calendar.changed` is the approved calendar audit name and is not
added as a business event in Phase 4.

### 7. Open items after this gate and issue alignment

- Resolved here: organization default time zone, calendar model and scope,
  holiday dataset direction (operator-entered closures; no bundled dataset),
  DST policy, business-day/hour deadline semantics, commitment risk model,
  risk configuration ownership, Phase 4 permissions, phase 4 audit names and
  safe metadata, and the shared visibility read model.
- Still open for later phases or reviews: holiday dataset import through
  integrations (Phase 6), resource calendars and availability computation,
  reservations, holds and booking UI (Phase 5), external calendar sync,
  notification delivery and outbound webhooks (Phase 6), full resource/calendar
  UI (Phase 7), and mandatory audit names for record, party, team, queue and
  manual commitment changes where not already approved.
- Alignment with build slices: P4.1 (#924) implements the organization time
  zone, calendars, DST resolution and `operations.resources.manage`; P4.2
  (#930) implements calendar-aware deadlines and service windows, risk policy,
  at-risk and breach evaluation, Phase 3 rule escalation and permanent breach
  facts; P4.3 (#928) implements shared at-risk, today, overdue and bottleneck
  views, the minimal time-zone/calendar/attention UI and the Phase 4 exit
  proof. Phase 4 is complete after these slices.

## Phase 5 gate decisions (approved 2026-12-22)

**Status:** approved Phase 5 gate decisions for M12 issue #932. They settle the
Phase 5 review points from decision 15 and the decision-record open items, and
are implemented by P5.1 (#931), P5.2 (#933), P5.3 (#936) and P5.4 (#935). They
do not approve external supplier booking, external calendar synchronization,
an advanced optimization or solver, notification delivery or the full Phase 7
operations UI.

### Phase 5 boundary

Phase 5 adds organization resource types and resources, availability rules and
computation, reservation sets with hold/confirm/move/cancel/fulfill/no-show and
expiry, transactional conflict detection, the `reservation.request` rule action,
a minimal resource calendar UI and the Phase 5 exit proof. All Phase 5 state is
in `operations.db` (migration 12, `operations_resources_and_reservations`).
Reservation events feed the Phase 3 rule pipeline. They never grant permission
or start work by themselves. Reservation move or update rule actions are
deferred; only the `reservation.request` hold action is in Phase 5.

### 1. Resource types, capacity shapes and resources

- **Three base capacity shapes.** `calendar_time` covers people, rooms,
equipment and vehicles; `quantity` covers inventory; `external_slot` covers an
external provider's slots. External slot availability is entered manually in
Phase 5; imported availability remains a later integration. There is no
separate reservation system per industry and no hardcoded business hours,
holidays or industry logic.
- **Configurable organization resource types.** Each organization owns resource
types with an opaque `rty_` id, a secret-free unique key, name, description,
capacity shape, maximum capacity (1 to 1,000,000), default capacity,
default same-operation overlap flag, default setup and teardown buffers (0 to
86,400 seconds each) and default minimum gap (0 to 604,800 seconds). Resource
types are created, read, updated and deleted under `/api/operations/resource-types`.
A type in use by a resource cannot be deleted; disabling resources or changing
configuration is used instead. Resource type changes are audited.
- **Resources.** Each organization resource has an opaque `res_` id, a resource
type reference, name, optional description and location code, status
(`active` or `disabled`), optional reference to an organization user, team,
agent, equipment item, room, vehicle, inventory item or external provider,
optional IANA time zone (default: the organization default time zone), optional
P4.1 calendar reference, optional recurring weekly windows, explicit
unavailable exceptions, capacity, setup and teardown buffers, and minimum gap.
Resources inherit type defaults for capacity, same-operation overlap, buffers
and minimum gap; capacity and buffers/gap can be overridden per resource within
the type bounds. A resource does not have to be created for a small
organization. A resource reference never grants permission.
- **Availability rules.** Base opening windows come from the referenced P4.1
calendar (with its IANA zone, weekly windows, date overrides, dated exceptions
and closures), from recurring weekly windows in the resource's IANA zone, or
from both intersected when both are configured. A resource with neither
configured is open at all times except for explicit exceptions. Explicit
resource exceptions are bounded UTC intervals with a bounded reason code
(`vacation`, `maintenance`, `closure` or `unavailable`); they subtract from open
windows. No derived availability is stored as a source of truth; reads
recompute it from current rules and reservations.
- **Routes and permissions.** `GET /api/operations/resources`,
`GET /api/operations/resources/{resourceId}` and the matching resource-type
reads require `operations.read`. Create, update and delete for resources and
resource types require the existing human-only
`operations.resources.manage` permission (Manager, Administrator, Owner),
`Idempotency-Key`, optional `If-Match` with `ETag`, Problem Details and
organization scope. Cross-organization ids return 404. No agent or service
identity writes resources or resource types. Creating, updating or deleting a
resource or resource type writes the mandatory `resource.changed` audit event
with safe metadata. A resource with reservation history cannot be deleted;
set it to `disabled` instead.

### 2. Capacity and conflict rules

- **Capacity units.** Capacity is the number of concurrent units or seats for
`calendar_time` and `external_slot` resources (normally 1; greater than 1
models bounded overlap or shared seats), or on-hand quantity for `quantity`
resources (it is not an accounting ledger). Every reservation consumes a
quantity and must fit the remaining capacity over its interval.
- **Blocking states.** Only `held` reservations whose hold expiry is after the
evaluation instant and `confirmed` reservations block capacity or availability.
`cancelled`, `fulfilled`, `no_show` and `expired` reservations do not block.
- **Same-operation flag.** The resource type `allowSameOperationOverlap` flag is
stored as policy metadata and copied to its resources. In Phase 5 it records the
policy and does not relax conflict acceptance: every blocking reservation
counts toward resource capacity, and every reservation must fit calendar and
availability limits. The flag cannot bypass calendar limits or the resource
capacity.
- **Buffers and minimum gap.** A reservation stores a snapshot of the resource's
setup buffer, teardown buffer and minimum gap at creation or move time. Its
blocked interval is `[startAt - setupBuffer, endAt + teardownBuffer)`. A new or
moved interval must fit in open availability including its blocked interval,
and existing blocking reservations also reserve their minimum gap around their
blocked interval. Changing resource rules affects new or moved reservations;
existing reservations keep their snapshots.
- **Fixed-slot decision.** No fixed-slot unique key is added in Phase 5. There is
no measurement that requires it, so the open item from the Phase 0 decision
record is resolved by measurement: interval safety uses an immediate SQLite
transaction plus an index-backed conflict query with indexes on
`(organization_id, resource_id, status, start_at, end_at)` and the blocked
interval, not SQLite exclusion constraints. A fixed-slot uniqueness
optimization remains possible only in a later measured change.
- **Conflict detection.** On create or move, `OperationsStore` opens a
`BEGIN IMMEDIATE` transaction, expires due holds for the organization in that
transaction, checks the linked organization ids, checks calendar/availability
coverage and exceptions, runs the conflict query for the same resource and
quantity over the blocked interval (excluding the current set on a move,
including candidate and stored minimum gaps), and writes nothing on conflict.
Capacity sums include every overlapping blocking reservation, regardless of
operation. A conflict throws a typed conflict result with the failing resource
id and competing reservation ids.

### 3. Reservations, sets and commands

- **Reservation sets and items.** A reservation set has an opaque `rset_` id,
organization, status, version, optional operation, commitment and work-item
links, optional hold expiry and timestamps. Each item has an opaque `rsv_` id,
reservation set id, resource id, quantity, UTC start and end, blocked interval,
status, version, buffer/gap snapshots and timestamps. Multi-resource sets contain
1 to 16 distinct resources; all items are checked and inserted in one
transaction, so either every item is reserved or none is. A conflict names the
failing resource and the competing `rsv_` ids. Commands address the set id;
competing conflict ids are item ids.
- **Commands and states.** `POST /api/operations/reservations` creates a held
set with `holdMinutes` default 15 (range 1 to 10,080) and `holdExpiresAt`.
`POST /api/operations/reservations/{reservationSetId}/confirm` moves `held` to
`confirmed` and clears the hold expiry. `/move` applies a new UTC start and end
to a held or confirmed set in one immediate transaction; it excludes the
current set from the conflict check, so the move releases the old interval and
claims the new interval atomically. `/cancel` moves `held` or `confirmed` to
`cancelled`. `/fulfill` moves `confirmed` to `fulfilled`.
`/mark-no-show` moves `confirmed` to `no_show`. Other transitions return a
state conflict and write nothing. Every command checks
`operations.reservations.write`, organization scope, expected version via
`If-Match` (ETag `"<reservationSetId>-v<version>"`), and a required
`Idempotency-Key`. Replaying the same key and body returns the stored response;
the same key with a different body returns 409 `operations.idempotency-conflict`.
- **Hold expiry.** A held reservation whose `holdExpiresAt` is at or before the
evaluation instant stops blocking availability and conflicts. Expiry runs
lazily when an organization reservation read, command or conflict check runs
and on each Phase 3 timer tick before commitment risk and time triggers. Expiry
moves `held` to `expired`, increments the version, and writes a
`reservation.changed` event and timeline entry in the same transaction. The
reservation shows status `expired`; it does not write a host audit event.
- **Links.** Optional operation, commitment and work-item ids are verified
within the caller's organization; missing or cross-organization ids return
404. A reservation never grants permission and never starts work by itself.

### 4. Reservation-request rule action

- Add one action, `reservation.request`, to the closed Phase 3 rule catalogue
(version unchanged). Target keys are `resourceId` (required) and optional
`operationId`, `commitmentId` and `workItemId`. Field keys are `startAt` and
`endAt` (required UTC timestamps), optional `quantity` (default 1) and optional
`holdMinutes` (default 15). Literal and mapped values are validated by the rule
validator, including approved paths and payload keys.
- The action creates one hold through the same in-transaction store path and
conflict check as a human command, using the designated automation identity's
`operations.reservations.write` permission. Permission pre-check runs before any
action side effect, and a conflict fails the rule run batch atomically with no
partial reservation. The action never bypasses conflict rules, expected
versions, organization scope or permissions. It cannot confirm or move a
reservation; update and move actions are deferred.
- Reservation business events may trigger Phase 3 rules. Events do not grant
permissions; a linked rule automation identity performs any action under its
own permissions. Notification delivery and external side effects remain out of
Phase 5.

### 5. Phase 5 permissions and role placement

Add only `operations.reservations.write` in Phase 5 to the central RBAC policy,
permission catalog and default-deny route map. Credential scopes remain a
separate narrowing gate and no existing scope family grants it.

| Permission | Meaning | Built-in roles | Scope and constraints |
| --- | --- | --- | --- |
| `operations.reservations.write` | Create holds and run confirm, move, cancel, fulfill and mark-no-show commands. | Manager, Administrator, Owner | Organization scope. Not granted to Viewer or Contributor. Credential-scoped service tokens do not gain it; the reservation-request rule action runs as the designated service identity with its role permission in the rule runner. |
| `operations.resources.manage` | Existing Phase 4 permission; also manages resources and resource types (and calendars/closures/time zone as before). | Manager, Administrator, Owner | Organization scope, human-only. Not granted to Viewer or Contributor, agents or service tokens. |

Resource, resource-type, availability and reservation reads use
`operations.read`. Resource and resource-type writes use
`operations.resources.manage` with `humanOnly: true`; reservation HTTP commands
require an active principal with `operations.reservations.write`. Route entries
for `/api/operations/resource-types`, `/api/operations/resources`,
`/api/operations/resources/{resourceId}/availability`,
`/api/operations/resources/{resourceId}/alternatives` and
`/api/operations/reservations` are in the default-deny map. Cross-organization
ids return 404.

### 6. Phase 5 audit and event contract

Phase 5 uses the existing `storyforge.audit/v1` `operations` category, hash
chain, preflight and rollback behavior. Mandatory audit events fail closed when
audit is unavailable; safe metadata rejects unknown keys and free text. No
personal fields, free-text notes, secrets or artifact content are recorded.

| Event | Requirement | Safe metadata |
| --- | --- | --- |
| `reservation.created` | Mandatory when a reservation set is created. | `reservationSetId`, `status`, `resourceCount`; optional `operationId`, `commitmentId`, `workItemId`, `version`. |
| `reservation.changed` | Mandatory when a held reservation is confirmed or moved, or a confirmed reservation is fulfilled or marked no-show. | `reservationSetId`, `priorStatus`, `newStatus`; optional `changeType`, `version`, `operationId`, `commitmentId`, `workItemId`. |
| `reservation.cancelled` | Mandatory when a reservation set is cancelled. | `reservationSetId`, `priorStatus`, `status`; optional `reasonCode`, `version`, `operationId`, `commitmentId`, `workItemId`. |
| `resource.changed` | Mandatory when a resource or resource type is created, updated or deleted. | `resourceId` or `resourceTypeId` and `changeType` (`created`, `updated` or `deleted`); optional `resourceTypeId`, `capacityShape`, `changedFields`, `version`. Target type is `resource` or `resource_type`. |
| `calendar.changed` | Existing Phase 4 event; unchanged. | `calendarId`, `changeType`; optional `timeZone`, `changedFields`. |

Business events written in the same store transaction as mutation, timeline and
outbox-free event log are `reservation.created`, `reservation.changed` and
`reservation.cancelled`. They use safe payload keys `reservationSetId`,
`reservationIds` (up to 16), `resourceIds` (up to 16), `status`, `priorStatus`,
`changeType`, `version`, optional `quantity`, optional single-item `startAt`,
`endAt`, `holdExpiresAt`, and optional `operationId`, `commitmentId`,
`workItemId`. Subject type is `reservation` and subject id is the set id. Hold
expiry writes `reservation.changed` with `changeType: "expired"` and no audit
event. `resource.changed` and `calendar.changed` are audit names, not business
events. Rules can read declared reservation paths `reservation.id`,
`reservation.setId`, `reservation.resourceId`, `reservation.status`,
`reservation.operationId`, `reservation.commitmentId`,
`reservation.workItemId`, `reservation.quantity`, `reservation.startAt`,
`reservation.endAt` and `reservation.holdExpiresAt`, plus approved
`event.payload.*` keys for the reservation payload keys above. Unknown paths
and free text remain rejected.

### 7. Availability, conflict, alternatives and UI contracts

- **Availability.** `GET /api/operations/resources/{resourceId}/availability?from=&to=&asOf=`
  requires UTC `from` and `to` with `to > from` and a range no longer than
  93 days; `asOf` defaults to current UTC. It returns `resourceId`,
  `resourceTypeId`, `capacityShape`, `timeZone`, `from`, `to`, `asOf`,
  `capacity`, `windows` (`startAt`, `endAt`, `remainingCapacity`), `conflicts`
  (`reservationId`, `reservationSetId`, `resourceId`, `status`, `quantity`,
  `startAt`, `endAt`, `blockedStartAt`, `blockedEndAt`, `holdExpiresAt`) and
  `exceptions` (`startsAt`, `endsAt`, `reasonCode`). Windows are computed from
  current calendar/recurring rules, exceptions, buffers, minimum gap and
  blocking reservations at `asOf`; no derived availability is stored. The read
  exposes no personal fields or free text and uses `operations.read`.
- **Conflict response.** Create and move return `409` `application/problem+json`
  with `code: "operations.reservation-conflict"`, `failingResourceId` and
  `competingReservationIds` (item `rsv_` ids), plus the standard Problem Details
  fields. No partial reservation is written. The response stays small; it does
  not include alternatives.
- **Alternatives.** The separate read
  `GET /api/operations/resources/{resourceId}/alternatives?from=&to=&quantity=&limit=&asOf=`
  accepts the requested interval, quantity, limit (default 5, maximum 20) and
  `asOf`, searches availability over up to 7 days from `from`, and returns
  `resourceId`, `from`, `to`, `asOf`, `quantity` and `alternatives`
  (`resourceId`, `startAt`, `endAt`, `quantity`, `remainingCapacity`). It
  excludes the exact requested interval, respects allowed roles and
  organization scope, and exposes no personal fields or free text.
- **Minimal resource calendar UI.** `/operations/resources` shows resources,
  resource types, calendars, availability and reservations over a range with
  `asOf` where useful. It applies only commands allowed by returned session
  permissions and hides controls the caller cannot use; the API remains
  authoritative. A conflict shows the problem code, competing reservation ids
  and failing resource, with alternatives shown separately from the conflict
  response. Linked operation and work-item ids navigate to their existing
  operation/work-item pages. The page does not show personal fields or hidden
  free text. It is not the full Phase 7 UI.

### 8. Gate resolution and issue alignment

- Resolved here: resource shapes and configurable types, capacity and conflict
  rules, fixed-slot decision by measurement, reservation commands/states,
  expiry, idempotency and atomic multi-resource sets, `reservation.request`
  scope and automation identity checks, Phase 5 permissions and role placement,
  audit names and safe metadata, business event names and payloads, availability
  and alternatives contracts, conflict response, minimal UI scope and the
  Phase 5 out-of-scope boundary. No Phase 5 blocker remains.
- Still out of Phase 5: external supplier booking, external calendar
  synchronization, advanced optimization or solver, notification delivery,
  reservation move/update rule actions and the full Phase 7 operations UI.
  Fixed-slot uniqueness remains a possible later measured optimization, not a
  Phase 5 requirement. Phase 6 inbound integrations, organization-scoped
  connection details and notification delivery remain later work.
- Alignment with build slices: P5.0 (#932) records these decisions only. P5.1
  (#931) implements migration 12 resource types, resources, availability rules,
  permissions and `resource.changed` audit. P5.2 (#933) implements availability
  computation, alternatives, conflict detection and indexes. P5.3 (#936)
  implements reservation sets, commands, expiry, events/timeline/audit,
  `operations.reservations.write` and the `reservation.request` rule action.
  P5.4 (#935) implements the minimal `/operations/resources` UI and the Phase 5
  exit proof. Phase 5 is complete after these slices.

## Phase 6 gate decisions (approved 2026-12-23)

### 1. Scope and ownership

Phase 6 adds host-owned integration connections, grants, inbound endpoints and
an action outbox inside the existing operations kernel. Connections belong to
one organization and store only safe metadata plus a `vault://` secret
reference. Secret values are resolved at runtime by the host secret-injection
boundary and never enter `operations.db`, API responses, logs or audit.

Out of scope and not built in Phase 6: vendor connectors, external calendar
sync, holiday import, a public webhook product, money movement, messaging
products, systems-of-record replacement and agent business writes.

### 2. Schema (migration 13)

- `integration_connections`: org-scoped connection metadata, adapter kind
  (`webhook` or `signed_webhook`), status, `secret_reference`, safe JSON
  `config_json`, version and timestamps. Unique per organization name.
- `integration_connection_grants`: org-scoped grant to `endpoint` or `rule`,
  closed operations list, status (`active`/`revoked`), version and timestamps.
- `integration_inbound_endpoints`: org-scoped endpoint linked to a connection,
  mapping type (`event.record` or `work_item.create`), safe mapping config,
  status, `max_body_bytes` (256-1,048,576), `rate_limit_per_minute` (1-600),
  `replay_window_seconds` (30-86,400), version and timestamps.
- `integration_inbound_receipts`: accepted and rejected receipts with optional
  provider event id, reason code, dedupe key and payload hash; no raw payload.
  Unique `(organization_id, endpoint_id, dedupe_key)` supplies provider
  idempotency dedupe.
- `integration_action_outbox`: closed operation (`notification.deliver` or
  `webhook.post`), source, deterministic idempotency key unique per connection,
  status (`pending`/`dispatching`/`succeeded`/`failed`/`unknown`), attempts,
  timeout (1-60 seconds), lease, next attempt, last safe error code, external id,
  freshness, response summary, exception work-item id and timestamps.
- `integration_action_exceptions`: one visible exception per unknown-outcome
  action, linked to a real `work_items` row of kind `integration_exception`.

All tables are additive, organization-scoped and included in organization purge
and reset.

### 3. Closed runtime adapter contract

`IIntegrationAdapter` is the closed host contract: `VerifyInboundAsync` checks
provider authenticity/replay headers and `DispatchAsync` performs one closed
operation. Runtime adapter resolution is by connection `adapter_kind`; unknown
adapters fail visibly. `IIntegrationSecretResolver` resolves a vault reference
only at the host boundary. The production host resolver,
`RuntimeIntegrationSecretResolver`, reads the canonical
`vault://integrations/{organizationId}/{connectionId}` reference from the
runtime managed vault through admin-only runtime routes; the retired
`STORYFORGE_INTEGRATION_SECRET_*` environment fallback is not read. Missing,
unavailable, corrupt or mismatched-organization entries fail closed. The
resolver and webhook adapter stay replaceable; the Phase 6 exit proof uses a
fake adapter and fake secret resolver.

### 4. Inbound contract

- Host-owned route: `POST /api/operations/integrations/inbound/{endpointId}`.
  The endpoint id is public routing metadata; authentication is provider
  signature verification, not a human session.
- Checks run in order: endpoint exists and is active, connection is active,
  active endpoint grant includes `inbound.receive`, adapter exists and secret is
  available, adapter verifies headers/body/replay window, provider event id is
  present, duplicate receipt short-circuits idempotently, rate limit applies,
  then safe mapping commits atomically with the receipt.
- Default signed webhook verification requires `X-StoryForge-Event-Id`,
  `X-StoryForge-Timestamp` (epoch seconds inside the endpoint replay window)
  and `X-StoryForge-Signature` (HMAC-SHA256 over `timestamp.body`). Invalid
  signatures, expired timestamps, oversized bodies, rate limits, disabled
  endpoints/connections and missing grants reject without mapping.
- Safe mappings are closed: `event.record` emits only
  `integration.event.received`; `work_item.create` creates one `task` work item
  with approved `kind`/`priority` config and emits the same safe event. Provider
  payloads are not stored in full; only safe identifiers, hashes and metadata.
- Accepted, duplicate and rejected inbound events always write mandatory
  `integration.event.accepted` or `integration.event.rejected` audit. Unknown
  endpoint ids return 404 because no organization exists to audit against.

### 5. Action contract

- Closed operation catalogue: `notification.deliver` and `webhook.post`.
  `inbound.receive` is a grant-only capability and is not an action.
- `integration.action` is not added to the Phase 3 rule action catalogue in
  Phase 6. `notification.requested` business events emitted by `event.emit` are
  queued deterministically for each active connection with an active rule grant
  covering `notification.deliver`.
- Grants are checked at queue time and again at dispatch time. Revoking a grant
  before dispatch fails the action visibly without calling the adapter.
- Each action has deterministic idempotency per connection and operation; a
  duplicate enqueue returns the existing action. Dispatch claims use a lease,
  attempt counter and exponential retry delay (max 3 attempts by default).
- Adapter success records safe external id, freshness timestamp and response
  summary. A response timeout or transport error creates `unknown`: the action
  is never retried automatically or by manual retry, creates a visible
  `integration_exception` work item and an open exception record. Resolving the
  exception completes the work item; it does not replay the action.
- Admin queue and retry routes require `operations.integrations.manage`,
  `Idempotency-Key`, ETag/If-Match where a resource version exists, and mandatory
  audit. Failed actions may be manually retried; unknown actions return a
  conflict with code `integration.action.unknown`.

### 6. Permissions and role placement

Add only `operations.integrations.manage` to the central RBAC catalog and
route map. It is organization-scoped, human-only and assigned to Administrator
and Owner (Manager and Viewer/Contributor do not receive it). All admin
integration routes use it; reads inside the admin surface also require it.
Inbound callback is the only public operations path and is verified by adapter
signature, never by a human or agent session.

### 7. Audit contract

Phase 6 uses the existing operations audit category, fail-closed preflight and
safe metadata validator. New approved events: `integration.connection.changed`,
`integration.grant.changed`, `integration.endpoint.changed`,
`integration.event.accepted`, `integration.event.rejected`,
`integration.action.queued`, `integration.action.succeeded`,
`integration.action.failed`, `integration.action.unknown` and
`integration.action.exception.resolved`. Metadata contains identifiers, safe
state/operation/reason codes, changed field names, counts and timestamps only;
no secret, payload, free text or personal data. Audit fails closed when
unavailable.

### 8. UI and exit proof

`/operations/integrations` is a minimal human-only UI showing connections,
vault references (never secrets), grants, inbound endpoints, action outbox,
open unknown-outcome exceptions and recent receipts, with create/toggle/retry/
resolve controls hidden without permission. OpenAPI and generated UI types cover
the routes. The Phase 6 exit proof uses a fake adapter and fake resolver to show
organization isolation, vault-only references, signature/rate/size/replay/dedupe/
mapping behavior, mandatory accepted/rejected audit, action queue/dispatch grant
checks, deterministic idempotency, unknown-outcome exception work item and no
blind retry, and that secrets do not appear in the database or audit trail.

### 9. Alignment with build slices

- P6.0 (#945): gate decisions recorded here and in the layer document.
- P6.1 (#946): migration 13 connections, grants, vault references, CRUD routes,
  ETag/If-Match, idempotency, organization isolation and audit.
- P6.2 (#947): host-owned inbound endpoints, adapter verification, rate/size/
  replay/dedupe limits, safe mappings and mandatory accepted/rejected audit.
- P6.3 (#948): action outbox, closed catalogue, grants at queue and dispatch,
  deterministic idempotency, timeouts, external ids/freshness, unknown-outcome
  exceptions and `notification.requested` delivery.
- P6.4 (#949): minimal `/operations/integrations` UI, OpenAPI/generated types,
  docs and Phase 6 exit proof. Phase 6 is complete after these slices.
