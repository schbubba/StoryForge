# Business operations layer — Phase 0 decisions

Status: **approved Phase 0 decision record**. Date: 2026-12-22.
Design: [business-operations-layer.md](business-operations-layer.md).
Tracking: M12 milestone, decision gate issue #897.
Repository baseline checked: `origin/main` at `f12e55e`.

This record closes the Phase 0 decision gate for the business operations layer.
It records architectural directions only. It adds no runtime code, database
schema, migration, API route, UI, permission, audit code, workflow package or
later-phase feature. The design document remains the reference for existing
behavior and later-phase proposals.

## How to read this record

- **Existing:** already implemented by StoryForge today.
- **Approved:** accepted as an architectural direction for implementation.
  Approval is not permission to implement Phases 3–7 in M12.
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
| 15 | Later-phase directions | Accept the listed directions with review before each respective phase. These are directions, not authorization to implement Phases 3–7 in M12. | Phase-gate review before Phases 3–7 and later |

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
review before implementation in each respective phase. They are architectural
directions, not authorization to implement Phases 3–7 in M12.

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
| 7 Rule automation execution identity | 15 |
| 8 Rule condition/action model | 15 |
| 9 Workflow scheduling | 15 |
| 10 Time zone and holiday source | 15; holiday dataset remains an open item |
| 11 Reservation conflict storage | 15; fixed-slot optimization remains an open item |
| 12 Inbound integration hosting | 15 |
| 13 Organization-scoped connections | 15; details remain an open item |
| 14 Notification delivery | 15 |
| 15 Outbound webhooks/API | 15; deferred |
| 16 Standalone decisions vs workflow approvals | 7 |
| 17 Operational visibility computation | Open item 2 (deferred) |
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
   approved under decision 15; details require review before Phase 3 and
   Phase 6 implementation.

## Impact on existing design sections and M12 issues

The approved decisions settle the former Phase 0 questions in the design
document and M12 issue descriptions. The design document's section 11.3 now
records resolved decisions and later-phase reviews. The design's labels keep
existing behavior, approved directions, later-phase proposals and phase-gate
reviews separate.

No runtime, database schema, migration, API, UI, permission, audit, workflow
package or later-phase implementation is changed by this decision record.
