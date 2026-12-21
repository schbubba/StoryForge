# Organization-level agent identities

Status: design decision record; proposal only. This document adds no code,
schema field or runtime behavior. It replaces the earlier package-local
agent-profile proposal.

## 1. Decision

Workflow packages define **what work can be done**. Agents define **who can
initiate and oversee that work**.

An agent is an organization-level identity, separate from workflow packages.
It belongs to exactly one organization and operates under explicit RBAC
permissions. It is not package content, not a step prompt and not a workflow
step setting.

The recommendation:

1. Keep agents outside packages. Do not add `agents/` files, a package `agents`
   list or a step `agent` field. Package format, package hashes, package
   snapshots and the Python runtime stay unchanged.
2. Reuse service identities as the security principal. An agent links one to
   one to an organization-owned service identity. The service identity keeps
   tokens, scopes, organization roles and project roles. The agent adds a
   declarative profile: purpose, instructions and lifecycle.
3. Use explicit RBAC only. An agent gets no permission from the human who
   created it. Grants stay on the linked service identity as organization and
   project roles. Service-token scopes (`read`, `run`, `approve`) narrow those
   grants. Tokens never get `admin` or audit scopes. The first slice accepts
   the current role and scope reach, including organization-wide read and the
   shared `run` scope. Narrower read access and a narrower agent scope are
   explicit roadmap commitments, not the final least-privilege model.
4. Store agent profiles in `app.db`, with immutable instruction revisions and
   Markdown instructions as text. Do not use package files or
   organization-owned workflow directories as the source of truth. A
   Markdown-with-YAML-front-matter form can serve later export and import of
   non-secret profile content only.
5. Keep the agent loop outside the host in the first slice. This is the agreed
   starting point: an external agent runtime signs in with the agent's service
   token and uses the existing host API or MCP to list workflows, start runs
   and read results. Do not turn the host into an autonomous agent platform
   before the requirements are understood. A host-side scheduler or autonomous
   loop needs a separate design.
6. Record the agent and the instructions it used on each run it starts. Store
   the executing agent id, instruction revision and instruction SHA-256 beside
   the existing `initiated_by_user_id` and `executing_service_identity_id`.
   Each instruction edit creates a new immutable revision, so an old run can
   be traced to the exact text.

## 2. Definitions

| Term | Meaning |
|---|---|
| **Agent** | An organization-owned profile for a non-human actor that initiates and oversees workflows. It links to one service identity and stores instructions, instruction revisions and lifecycle data. |
| **Service identity** | The existing non-human RBAC principal owned by one organization. It owns tokens, scopes, role assignments and run attribution. |
| **Workflow package** | A portable process definition with steps, prompts, models, formats, connections and package metadata. It knows no agent. |
| **Initiate** | Start a run, batch or draft test for a visible workflow in a project, under `workflow.execute` and the `run` scope. |
| **Oversee** | Read project, run, step, approval and artifact state under read permissions. Cancel, retry, resume or decide approvals only when the matching permission and scope are granted. |
| **Agent instructions** | Markdown text that describes the agent's purpose and behavior to its external runtime. The host stores and returns it; the host never executes it or treats it as authority. |
| **Instruction revision** | One immutable snapshot of an agent's instructions, numbered from 1, with a SHA-256 hash. Each run records the revision it used. |

An agent is not an autonomous loop inside StoryForge. It has no built-in
memory, schedule, tool registry or model call path in this design. An agent is
also not a workflow step prompt. Step prompts stay in package `config.system`
or in package content, and workflow steps never name an agent.

## 3. What exists today

### 3.1 Packages define work, with no actor concept

A package holds `workflow.yaml`, model files and step prompts. Text steps use
`config.system` for the system prompt and `config.template` for the user
template. `WorkflowPackageLoader` validates the package and `WorkflowRunSession`
builds step requests. The Python runtime receives the same request shape and
has no agent concept.

Run start resolves the project first, then the workflow in the project
organization's visible catalog. The current run routes check permissions from
[organization-rbac.md](organization-rbac.md):

| Action | Permission | Credential gate |
|---|---|---|
| Start a run, batch or draft test | `workflow.execute` on the project | `run` |
| Read project, run, steps, events or approvals | `project.read` on the project | `read` |
| Read artifacts and artifact content | `artifact.read` on the project | `read` |
| Cancel, retry, resume or run QA routes | `workflow.execute` on the project | `run` |
| Decide a step, artifact decision or revision | `approval.review` on the project | `approve` |
| Create, update, publish or import a draft | `workflow.write` in the organization | `admin` |

Builder writes need the `admin` credential scope. Service identities cannot
receive that scope. Installation packages are visible to every active
organization; organization packages are visible only in their owning
organization, per
[workflow organization scoping](workflow-organization-scoping.md).

MCP is an inbound gateway over the host API. Its first-slice tools are
read-only workflow, project, run and artifact calls, plus `create_project`,
`start_run` and `cancel_run` with `run` scope. Start and cancel require client
user confirmation. MCP exposes no approval, review, retry, resume, batch or
builder tools, and the gateway recommends a service identity token with `read`
and `run` scopes. See [MCP server](mcp-server.md).

### 3.2 Service identities already provide organization actors

`app.db` holds `organizations`, `role_assignments`, `service_identities` and
`service_identity_tokens`. A service identity belongs to one organization. It
receives organization roles and optional project roles, which are additive,
revocable and have no deny grants.

- **Creation.** `POST /api/organizations/{organizationId}/service-identities`
  is human-only and requires `organization.service_identities.manage`. Only
  Owner and Administrator have that permission today. The request requires at
  least one assignable organization role; the Owner role is not assignable
  through this route.
- **Authentication.** A service token starts with `sf_svc_`. The raw token is
  returned once; only its hash is stored, with a short prefix. Tokens allow
  only `read`, `run` and `approve` scopes, default to `read run`, expire after
  90 days by default and can be set from 1 to 3650 days. Rotation revokes all
  active tokens and returns a new one once. Revocation, disabling the
  organization or removing the organization blocks authentication immediately.
- **Organization binding.** A service token is bound to the service identity's
  organization and cannot switch organizations. Disabled or removed
  organizations fail authentication. Cross-organization lookups return `404`.
- **Human-only gates.** Service identities cannot call human-only routes such
  as organization lifecycle, invitations, members, ownership transfer,
  connections, tokens, project membership management or service identity
  management.
- **Delegation.** Service tokens record the human that created the token or
  service identity as the delegating user. Runs store that human as
  `initiated_by_user_id` and the service identity as
  `executing_service_identity_id`. The run summary and detail responses
  already return both fields.
- **Revocation.** `DELETE` on a service identity sets its status to `revoked`
  and revokes its tokens. The row and token history remain for audit.

The token scope map is narrower than the role permission set, and both must
allow an action:

| Scope | Permissions it can allow |
|---|---|
| `read` | Organization read, member read, service identity read, project read, project member read, project connection read, workflow read, artifact read, connection read |
| `run` | Project create, project update, project export, `workflow.execute`, artifact write |
| `approve` | `approval.review` |

For example, `run` also allows project create, update and export and artifact
writes when the role grants those permissions. A service identity's effective
authority is the intersection of its roles and its token scopes.

### 3.3 What is missing

Service identities can already start and monitor multiple workflows across
projects in one organization. The missing pieces are:

- No first-class agent record, purpose, instruction text or instruction
  history.
- No agent management permission, route or UI.
- No agent id, instruction revision or instruction hash in authentication
  state, run records, run summaries, audit details or API responses.
- No agent self-read route for an external runtime to load its instructions.
- No rule that separates an agent profile from its linked security principal
  and lifecycle.

## 4. Proposed model

### 4.1 Responsibilities

| Owner | Owns | Must not own |
|---|---|---|
| Workflow package | Steps, prompts, models, formats, input/output contracts, conditions, retry routing, package version and package content (covered by the package hash). | Agent identity, RBAC grants, token scopes, run approval policy or who may start the workflow. |
| Organization agent | Declarative actor profile: purpose, instruction revisions, linked service identity, lifecycle, audit trail. | Step definitions, step prompts, model calls, permissions, tokens, secrets or approval rules. |
| Service identity | Authentication, token hashes, token scopes, organization and project roles, organization binding, delegating human. | Workflow content, agent instructions or business purpose text. |
| Run | Attribution: `run_id`, project, workflow id and version, recorded package hash and snapshot copy, inputs, `executing_agent_id`, `executing_agent_instruction_revision`, `executing_agent_instruction_sha256`, `executing_service_identity_id`, `initiated_by_user_id`. | A copy of the instruction text or authority to change RBAC. |

Rules:

- A package never names an agent. An agent never embeds steps, prompts or
  workflow versions.
- An agent can use any workflow visible in its active organization and allowed
  by its project permissions. Multiple workflows need no extra link record;
  the role grants decide.
- Agent instructions do not grant permissions and do not change workflow
  behavior. The host never injects them into a step's `system` prompt.
- Runs keep their package snapshot and hash and record the agent instruction
  revision and hash at start. Changing an agent profile does not change any
  package hash, snapshot or old run attribution.

### 4.2 Agent record

An agent profile is a host record linked one to one with a service identity in
the same organization. To avoid two names for one actor, the linked service
identity keeps the canonical `name` and `description`. The agent record holds
the link to its instruction history. An API response merges the two records
into one agent view.

| Field | Meaning |
|---|---|
| `agent_id` | New immutable identifier, `agent_<opaque>`, unique in the host. |
| `service_identity_id` | The linked `svc_<opaque>` identity. Unique across agents. The identity holds roles, project memberships and tokens. |
| `current_instruction_revision` | Current revision number for this agent, starting at 1. |

Instruction revisions live in a second table, `organization_agent_revisions`:

| Field | Meaning |
|---|---|
| `agent_id`, `revision` | Composite key. Revision numbers increase by one per content change. |
| `instructions` | Required UTF-8 Markdown body for this revision. Literal text; placeholders are not rendered. Set one size limit; 64 KiB is a reasonable starting cap. |
| `instructions_sha256` | Lowercase hex SHA-256 of the normalized UTF-8 instructions stored for this revision. |
| `created_by_user_id`, `created_at` | Human that saved the revision and its time. |

Schema rules:

- `organization_agents.service_identity_id` is `UNIQUE NOT NULL` and references
  `service_identities(service_identity_id)`. The link is one to one.
- `organization_agent_revisions.agent_id` is `NOT NULL` and references
  `organization_agents(agent_id)`, and `revision` is positive. Enable SQLite
  foreign key enforcement on each connection (`PRAGMA foreign_keys = ON`) or
  enforce the same parent check inside the transaction; do not rely on the
  SQLite build default.
- The agent row does not repeat `organization_id`. The owning organization is
  the linked service identity's `organization_id`; because the link is unique,
  organization ownership comes from one column and cannot disagree. A service
  identity cannot move organizations, so an agent cannot move either.
- Revision rows are append-only. They are never updated in place. Creation
  writes revision 1. An instructions update that changes the normalized text
  writes the next revision and moves `current_instruction_revision`. A no-op
  update does not create a revision.
- Store normalized text: normalize line endings to `\n`, allow line breaks and
  tabs, and reject other control characters. Hash the stored UTF-8 bytes.
- Reset cleanup removes revisions before agents and before service identities.
  Normal revocation keeps all revisions for audit and old runs.

`name`, `description`, `status`, `roles`, project roles and tokens come from the
linked service identity. The identity row is also the single owner of creation
metadata: `created_by_user_id`, `created_at` and its own `updated_at`. A merged
agent view reports `updatedAt` as the later of the identity update time and the
current revision's `created_at`.

- The agent view is active only when the linked service identity is active and
  its organization is active.
- Disabling, removing or revoking through existing lifecycle paths blocks
  authentication through the normal service identity checks.
- Revoking an agent revokes its linked service identity and all of its tokens,
  using the existing status and token revocation behavior. The agent profile
  and service identity row remain for audit and run history.
- No second `active` flag lives on the agent record, so the two records cannot
  disagree.

The agent record contains no model, provider, temperature, token budget,
credentials or connection. Those are runtime or host settings, not agent
identity.

### 4.3 Storage and format

**Recommendation: store the profile in `app.db` in two new tables,
`organization_agents` and `organization_agent_revisions`.** Service identity
creation, role assignment, token issuance, audit rollback and organization
lifecycle already run in `app.db`. Keeping both tables in the same database
lets creation and revocation stay in one transaction with the service
identity and token. It also makes host backups and the local owner security
reset cover agents, and it adds no filesystem path to an identity record.

Reject package files and organization workflow directories as the source of
truth. Identity status, roles, tokens and audit already live in `app.db`.
Files would split one actor across two stores, allow manual edits outside the
audit trail, and risk drift between a service identity name, status and role
grants and a separate file.

Markdown instructions are readable text in the database and in API responses.
Each revision is immutable and kept for old runs. A later export and import
feature can serialize the current non-secret profile as Markdown with YAML
front matter:

```markdown
---
schema: storyforge.agent/v1
name: CEO
description: Oversees finance, hiring and strategy work in the organization.
---
You are the organization's chief executive agent. Choose the next work from
the projects and workflows available to you. Report results and open approvals
to the human owner.
```

Export and import never carry roles, token scopes, token values, project
grants, organization ids or old revision history. Import creates a new local
service identity, agent and revision 1 only after a human chooses its roles
and scopes. The host does not need a YAML front-matter parser for the
database-backed first slice.

### 4.4 Example: a CEO agent across workflows

An organization has three projects: Finance, Hiring and Strategy. It publishes
a budget workflow, a hiring-plan workflow and a quarterly-review workflow.

A human Owner or Administrator creates an agent named CEO:

1. The human supplies the CEO instructions, an organization role and token
   scopes `read run`. A service identity must hold at least one organization
   role; the example uses Viewer. Every built-in organization role includes
   `project.read`, `workflow.read` and `artifact.read` on every project in the
   organization, so with the `read` scope this agent can read all projects in
   the organization, including projects outside Finance, Hiring and Strategy.
   The first slice accepts this limitation; narrower read access is on the
   roadmap in §7.
2. The host creates the agent row, instruction revision 1, the linked service
   identity and one token in one transaction, and returns the token once. The
   created agent cannot use `admin` or audit scopes.
3. The human adds the linked service identity to Finance, Hiring and Strategy
   with the Contributor project role through the existing
   `/api/projects/{projectId}/service-identities/{serviceIdentityId}` route.
   That role adds `workflow.execute`, `artifact.write` and `project.export` on
   those three projects (it also includes `workflow.read`, `artifact.read` and
   `project.read`). Organization Viewer already grants read permissions on
   every project in the organization, so project roles narrow where the agent
   may start runs, write artifacts and export; they do not narrow read
   visibility.

The CEO runtime then uses the token:

- It reads its own profile through the proposed `GET /api/agents/me` route to
  load its instructions and ids.
- It lists workflows with `GET /api/workflows`. The host returns installation
  packages and the organization's packages.
- It starts the budget workflow in Finance, the hiring-plan workflow in Hiring
  and the quarterly-review workflow in Strategy with `POST /api/runs`. Each
  start checks `workflow.execute` on that project and the `run` scope. The
  package must be visible in the project organization. Starting several runs
  queues them; runs execute one at a time from the durable store. Each run
  stores the agent id, current instruction revision and instruction SHA-256 at
  the moment it starts.
- It reads run status, steps, events and artifacts with the `read` scope and
  the project read permissions from organization Viewer. That access covers
  every project in the organization, not only the three projects with project
  roles. It sees waiting approvals.
- It can cancel, retry or resume a run because Contributor has
  `workflow.execute` and the token has `run` scope.

The same agent cannot edit or publish workflows, because builder writes need
the `admin` scope; it cannot manage connections, members, tokens, agents or
organization lifecycle, because those routes are human-only or need scopes
that service tokens never receive. It cannot decide an approval because the
CEO agent has no `approve` scope and no `approval.review` grant. A person
decides in the StoryForge UI.

If a human edits the CEO instructions later, the next run records the new
revision and hash. Runs already started keep the revision and hash they
recorded.

Adding a project role lets the agent start another workflow; revoking the role
or token removes that access on the next request. No package edit or agent
field is needed for each workflow.

### 4.5 Permissions and RBAC

Add two organization-scoped permissions:

- `organization.agents.read`
- `organization.agents.manage`

Add them to `RbacPermissions.All` and `RbacPermissions.OrganizationScoped`.
Owner gets every non-installation permission and Administrator gets every
permission except ownership transfer and organization removal, so both roles
receive the two agent permissions automatically. Manager, Contributor and
Viewer do not receive them, matching service identity management. All agent
management routes are human-only. Service tokens cannot list, create, edit,
rotate or revoke agents.

| Action | RBAC requirement | Credential gate | Notes |
|---|---|---|---|
| List or read agents | `organization.agents.read` in the organization | Human-only | Agent view includes name, description, instructions, linked service identity, roles and token metadata; token values are never returned. |
| Create, update, revoke an agent | `organization.agents.manage` in the organization | Human-only | Creation creates the linked service identity and token in one transaction. Revoking also revokes tokens. |
| Set agent organization roles | `organization.agents.manage` in the organization | Human-only | Assignable built-in roles only; Owner is rejected by the existing role validation. |
| Rotate agent token | `organization.agents.manage` in the organization | Human-only | Uses the service token rules: `read`, `run` and `approve` only; revokes all active tokens; returns the new token once. |
| Set or remove agent project roles | `project.members.manage` on the project | Human-only | Existing service identity project role routes can be reused with the linked `serviceIdentityId`. |
| Read own agent profile | Authenticated service token linked to the agent | Token bound to the organization | Proposed `GET /api/agents/me`. Returns only the caller's own current profile; no organization permission is needed because the route reads no other resource. |
| Read instruction revision history | `organization.agents.read` in the organization | Human-only | Returns an immutable revision's instructions and SHA-256 so an old run can be traced to its exact text. |
| Start a run, batch or draft test | `workflow.execute` on the project | `run` | Existing route policy, project-organization catalog and project visibility rules stay authoritative. |
| Read runs, steps, events, approvals | `project.read` on the project | `read` | Existing route policy. |
| Read artifacts and content | `artifact.read` on the project | `read` | Existing route policy. |
| Cancel, retry, resume | `workflow.execute` on the project | `run` | Existing route policy. |
| Decide a step, artifact decision or revision | `approval.review` on the project | `approve` | Not granted by default. Existing host API policy; MCP exposes no such tool. |
| Edit or publish workflows | `workflow.write` in the organization | `admin` | Service tokens never carry `admin`, so agents cannot author workflows. |
| Manage connections, members, tokens, organization lifecycle | Human-only permissions | Human-only | Unchanged. |

Notes:

- The agent record itself grants nothing. Only the linked service identity's
  role assignments and the token's scopes decide access.
- There is no automatic permission inheritance from the creating human. A
  human Owner who creates an agent does not make the agent an Owner. The Owner
  role is not assignable anyway; Administrator is assignable if a human
  explicitly grants it, so use the least role that covers the work.
- **One owner for the linked identity.** Agent routes own creation, name and
  description changes, organization roles, token rotation and revocation for
  an agent-linked service identity. Legacy organization service-identity read
  responses gain a nullable read-only `agentId` field so a client can tell a
  linked identity from a plain one. Legacy PATCH, DELETE, rotate and role
  routes on an agent-linked identity return `409 Conflict` and point to the
  agent route. Plain service identities keep using the legacy routes
  unchanged. Agent-linked mutations record the `agent.*` audit events.
- **Read reach of built-in roles.** Every built-in organization role grants
  `organization.read`, `workflow.read`, `project.read` and `artifact.read`, and
  a service identity must hold at least one organization role. With the `read`
  token scope, every agent therefore reads every project in its organization.
  Project roles narrow execute, artifact write and export, not read visibility.
  The first slice accepts this limitation. Narrower read access is a roadmap
  commitment in §7, with the target model in open decision 7.
- Adding an optional per-agent project or workflow allowlist is not part of
  the first slice. RBAC already defines what the agent can reach. Any later
  narrow filter must only narrow RBAC and belongs with the narrower read model
  in §7 and open decision 7.
- A project role adds permissions to one project; an organization role applies
  to every project in the organization. Both are additive and revocable.
- Because token scopes are independent gates, the permission that matters is
  the intersection of the linked identity's roles and the token scopes. An
  agent created with only `read` cannot start a run even if its role has
  `workflow.execute`.
- An agent with `run` scope and a role that includes `project.create`,
  `project.update` or `project.export` can use those permissions today. The
  scope map is shared with service identities. The first slice accepts this;
  a narrower agent-only scope is a roadmap commitment in §7, with details in
  open decision 5.

### 4.6 Authentication and run attribution

Authentication reuses the service token path in `SecurityService`. On each
request, the host resolves the token to the service identity and its
organization. Add a lookup from the service identity to its linked agent and
put the nullable `agent_id` on the authenticated identity. Legacy service
identities with no agent keep a null value.

- `GET /api/auth/me` gains `agentId` (nullable) beside `principalType`,
  `serviceIdentityId`, `delegatedByUserId` and `activeOrganizationId`.
- A proposed `GET /api/agents/me` returns the linked agent profile, current
  instructions, current revision and SHA-256 to the authenticated agent. A
  human or a plain service identity gets `404`; an agent never sees another
  agent through this route.
- Add three nullable fields to the run record and the `runs` table, using the
  existing migration pattern: `executing_agent_id`,
  `executing_agent_instruction_revision` and
  `executing_agent_instruction_sha256`. Names in the record are
  `ExecutingAgentId`, `ExecutingAgentInstructionRevision` and
  `ExecutingAgentInstructionSha256`.
- At run start, resolve the agent's current revision row and store all three
  values with the existing `initiated_by_user_id` and
  `executing_service_identity_id`. Pass them on every run creation path:
  single run, batch start and draft test run. Capture them when each run is
  created; a later instruction edit does not change that run. Each run in a
  batch stores the revision current at its own creation.
- Do not copy instruction text into each run. The append-only revision row is
  the single stored copy. A run resolves its exact instructions from its
  agent id and revision number, and the SHA-256 verifies the text retrieved.
- Add the three nullable fields to the run summary and detail DTOs in
  `openapi.app.json` and generated UI types: `executingAgentId`,
  `executingAgentInstructionRevision` and
  `executingAgentInstructionSha256`. Runs from humans or plain service
  identities return null. Add the human-only route
  `GET /api/organizations/{organizationId}/agents/{agentId}/revisions/{revision}`
  under `organization.agents.read` to return historical instructions and hash.
  When the revision row is absent, that route returns `404`.
- Run detail stays loadable when a recorded revision is missing. It keeps
  showing the agent id, revision and hash and marks the revision text
  unavailable. It never substitutes current instructions or fails the run
  detail request. This state occurs after a local owner reset, which
  intentionally removes stored instruction text while keeping old run
  attribution.
- The conductor execution path, package loader, package snapshot, package
  hash, Python runtime, step request contract, `openapi.json` and the
  generated C# client do not change.
- The stored agent id, revision and hash are historical attribution. Revoking
  an agent keeps old run rows and revision rows valid; do not cascade delete
  runs or revision rows, and do not replace the stored values with null.

The existing `initiated_by_user_id` for a service token is the human that
created the token or service identity. That remains the delegating human for
agent-started runs; it is not proof that the human confirmed each run. The
external runtime owns any per-action user confirmation. Whether future
scheduled runs need a separate trigger or consent field is an open decision.

### 4.7 Lifecycle, audit and isolation

- **Creation.** In one transaction, create the agent row, instruction revision
  1 and linked service identity, assign the explicit organization roles,
  create the initial token and record audit `agent.created` with the revision
  and hash. Return the raw token once. Audit rollback removes all created rows.
- **Updates.** Update instructions, name, description or organization roles
  under `organization.agents.manage`. An instructions change that changes the
  normalized text appends the next revision and moves
  `current_instruction_revision`; record `agent.instructions.updated` with the
  revision and hash. A no-op instructions update records no new revision.
  Other audit events include `agent.updated`, `agent.roles.updated` and
  `agent.token.rotated`. Existing service identity update and rotation
  behavior stays the authority. Every mutation records a rollback action; a
  rollback removes only an uncommitted revision row and never rewrites an old
  revision.
- **Revocation.** `DELETE` on an agent revokes the linked service identity and
  its active tokens through the existing status path, records
  `agent.revoked`, and keeps rows for audit. Rotation revokes all active
  tokens and returns a new token once. There is no route to revoke one service
  token while keeping another active token. All instruction revisions remain
  for audit and run history.
- **Organization lifecycle.** Disabling an organization already revokes service
  tokens; removing an organization revokes service identities and tokens. An
  agent's access follows the linked identity, so no separate auth check is
  needed. Soft-removed organizations keep identity rows for audit. The
  organization lifecycle snapshot and rollback must include agent and
  revision rows if any lifecycle action changes them.
- **Local owner reset.** `ResetSecurity` deletes service identities, tokens,
  roles and organizations. It must first delete `organization_agent_revisions`
  and then `organization_agents` so no stale profile or revision remains after
  a reset. Project runs and artifacts remain, and their stored agent ids,
  revisions and hashes stay as plain historical values. Reset intentionally
  removes the instruction text, so old run detail shows the revision text as
  unavailable instead of failing or falling back to current instructions.
- **Isolation.** Every agent route resolves the organization from the route or
  the token's bound organization. An agent from another organization returns
  `404` just like other organization-owned resources. There are no
  installation-level agents; the default `org_local` organization can hold
  agents like any other active organization.
- **Audit.** Agent mutations go to the existing audit trail, including
  instruction revision and hash on instruction updates. Run start, approval
  decisions and artifact decisions keep using the existing audit and actor
  paths; add the agent id, instruction revision and hash to run audit details
  beside the service identity id.

### 4.8 Code placement

The change stays in the host and the conductor run record:

| Area | Change |
|---|---|
| `StoryForge.App/Security/RbacCatalog.cs` | Add `organization.agents.read` and `organization.agents.manage`; add both to `All` and `OrganizationScoped`. |
| `StoryForge.App/Security/RbacAuthorization.cs` | Map agent management routes as human-only with the new permissions; map `GET /api/agents/me` as an authenticated agent route and the revision history read route as human-only; add helpers that resolve agent id, current revision and SHA-256 from the authenticated identity. |
| `StoryForge.App/Security` | New agent endpoints, request models and store partial; `organization_agents` and `organization_agent_revisions` table init and migration in `SecurityStore`; legacy org service-identity read responses add nullable `agentId`, and legacy mutation routes reject agent-linked identities; auth lookup in `SecurityService`; `AuthEndpoints` returns `agentId`. |
| `StoryForge.App/Web/Workflows` | Run start and draft test pass the agent id, instruction revision and SHA-256; run summary/detail DTOs add the fields; audit detail includes them. |
| `StoryForge.App/Web/Batches` | Batch start passes the agent id, instruction revision and SHA-256 into batch and run creation. |
| `StoryForge.Conductor/Workflows/Runs` | `WorkflowRunRecord`, `WorkflowRunStore`, `WorkflowRunService` and run creation accept and persist nullable `ExecutingAgentId`, `ExecutingAgentInstructionRevision` and `ExecutingAgentInstructionSha256`. |
| `openapi.app.json`, generated UI types | Additive `agentId`, `executingAgentId`, `executingAgentInstructionRevision` and `executingAgentInstructionSha256` fields; agent management route models and revision history route when the UI ships. |
| `ui/` | Later phase: Agents section on the Organizations page or a dedicated page; run detail shows the agent identity, instruction revision and hash and links to that revision. |
| Package loader, validator, snapshot, hash, runtime | No change. |

Tests for implementation should cover the permission matrix and human-only
gates, `409` on legacy routes for agent-linked identities, cross-organization
`404`, token scope intersection, atomic create and rollback, migration of
`organization_agents`, `organization_agent_revisions` and the three `runs`
attribution columns, instruction revision creation on changed text, no new
revision on a no-op update, hash verification, rejection of orphan revision
rows, missing-revision handling, token rotation and revocation, organization
disable and remove behavior, `GET /api/agents/me`, revision history read, run
attribution of agent id, revision and SHA-256 for single, batch and draft test
runs, retention of revisions after revocation, and confirmation that package
loader and runtime outputs are unchanged.

## 5. Out of scope

- Package-local agent prompt files, `agents/` discovery and a step `agent`
  field. The earlier package-local proposal is replaced by this decision.
- Any change to `workflow.yaml`, `storyforge.workflow/v2`, package hashes,
  package snapshots, step contracts or the Python runtime.
- A host-side agent execution loop, scheduler, triggers, memory, tool registry
  or agent-to-agent messaging. External execution is the agreed starting
  point; a host loop needs a separate design.
- Narrower agent read permissions and a dedicated agent token scope in the
  first slice. These are roadmap commitments in §7, not first-slice work.
- Model, provider, sampling, token budget or credential settings in an agent
  record. The external runtime owns its model configuration.
- Agent-owned service connections or provider credentials. Workflows keep
  using project connection grants and runtime capability tokens.
- Automatic inheritance from a human user, custom roles, deny grants, admin or
  audit service token scopes, and approval rights implied by management.
- MCP approval, review, retry, resume, batch or builder tools. MCP rules stay
  as recorded in [MCP server](mcp-server.md).
- Cross-organization agent sharing. Any later export and import copies profile
  content only and requires new local grants.

## 6. Open decisions

1. **Record shape.** Use a separate `organization_agents` row linked one to one
   to `service_identities` (recommended), or add agent fields and a kind to
   `service_identities`? The separate row keeps existing service identity
   behavior and RBAC untouched, at the cost of a join and a second lifecycle
   record.
2. **Instruction format and limit.** Store Markdown text in `app.db`
   (recommended), or use organization-scoped Markdown files as the source of
   truth? If Markdown files become editable config, define validation,
   containment, audit and sync with the service identity. Set the instruction
   size limit, and decide whether the optional Markdown/YAML export format is
   in scope now or later.
3. **Agent management permissions.** Add
   `organization.agents.read`/`organization.agents.manage` for Owner and
   Administrator (recommended), reuse `organization.service_identities.*`, or
   let Manager read agents? Decide whether agent management gets its own
   permissions or reuses service identity permissions.
4. **Project role route and UI.** Reuse the existing project service identity
   role routes with `serviceIdentityId` (recommended), or add
   `/api/projects/{projectId}/agents/{agentId}` wrappers? Decide how the UI
   labels the linked service identity and where the Agents screen belongs.
5. **Agent token scope details.** The first slice uses the existing `read`,
   `run` and `approve` scopes; §7 puts a narrower agent scope on the roadmap.
   Decide the narrower scope's exact permission set. A candidate is workflow
   read and execute, project read and artifact read, with approval as a
   separate opt-in, excluding project create, update and export and artifact
   write. Also decide whether an agent may have more than one active token.
   The current HTTP surface issues one token at creation and rotation revokes
   active tokens; the store keeps token history, but no route adds a second
   active token.
6. **Agent approval authority.** Keep the default `read run` and human-only
   approvals (recommended for the first slice), or allow an explicit `approve`
   scope plus `approval.review` grant? The host API already permits a service
   identity with both, while MCP exposes no approval tool. Decide whether the
   host should also refuse agent approval decisions by policy.
7. **Narrower read model.** The first slice accepts organization-wide read
   access; §7 puts narrower read permissions on the roadmap. Decide the target
   model: allow an agent to hold project roles without an organization role
   (a service identity validation change), add a narrower organization read
   role, or add an optional project or `workflowId@version` allowlist that only
   narrows RBAC. Define how workflow versions and later package versions are
   handled.
8. **Self-read and runtime configuration.** Add `GET /api/agents/me`
   (recommended), put instructions in `GET /api/auth/me`, or keep instructions
   in the external runtime configuration? Decide whether reading the profile
   needs a scope or only a valid linked agent token.
9. **Instruction revision retention and run response shape.** Storing the
   revision and SHA-256 on each run, the separate human-only revision read
   route, and append-only revisions are settled. Decide the retention period
   for old revisions and whether revisions referenced by runs must be kept
   permanently. Decide whether run summary/detail responses include an agent
   display name snapshot or only ids, revision and hash.
10. **Disable and hard-delete semantics.** Revocation keeps the profile and
    all instruction revisions for audit and old runs, matching service
    identity delete (settled). Decide whether an agent can be disabled without
    revoking tokens, and whether a hard-delete path is ever allowed after
    retention expires. Local owner reset removes instruction text by design.
11. **Autonomous triggers and consent.** External execution is the agreed
    starting point, and no host runner is planned here. If a future external
    scheduler or trigger starts runs, decide how it records consent or a
    trigger owner. Service tokens record the human that created the token or
    service identity as delegating user; there is no per-request human after
    creation.
12. **Export and import.** Decide whether organizations need a portable agent
    profile package, and confirm that roles, tokens and project grants never
    travel with it and must be granted again locally.

## 7. Incremental path, roadmap and criteria

### Roadmap commitments

These items address review findings and follow the first slice. They are
commitments, not optional nice-to-haves.

1. **Narrower read permissions for agents.** Today every built-in organization
   role grants read on every project, so an agent with any organization role
   can read the whole organization. Define the least-privilege read model:
   project-only agent identities or a narrower organization read role, plus
   optional project or workflow allowlists that only narrow RBAC. Add tests
   proving reads never exceed explicit grants.
2. **Narrower agent token scope.** Today the shared `run` scope can also allow
   project create, update and export and artifact writes when the role grants
   them. Design a dedicated agent scope for initiating and overseeing work.
   It should cover workflow read and execute, project read and artifact read,
   keep approval as a separate opt-in, and exclude project create, update and
   export and artifact write unless a concrete need is shown. Existing service
   identity scopes stay unchanged.
3. **Later optional items.** Markdown profile export and import and documented
   external runner examples come only when needed. A host-side agent loop,
   scheduler or tool system needs its own security and architecture design and
   does not start here.

**Phase 1 — agent identity, instruction history, RBAC and management.** Add
`organization_agents` and `organization_agent_revisions`, the two agent
permissions, human-only management routes, revision history read route, agent
creation with atomic service identity and token creation, revision 1 on
create, new revision on changed instructions, rotation, revocation,
organization lifecycle integration, audit, and `GET /api/agents/me`. Add
`agentId` to authentication state and `GET /api/auth/me`. Add store, RBAC,
revision and lifecycle tests. No run schema change yet.

**Phase 2 — run attribution and UI.** Add `ExecutingAgentId`,
`ExecutingAgentInstructionRevision` and `ExecutingAgentInstructionSha256` to
run records, store, migration, run creation paths, summaries, details and
audit. Capture the current revision and hash at each run start. Update
`openapi.app.json` and generated UI types. Add the agent list and editor to the
organizations area and show the executing agent identity, revision and hash on
run detail with a link to the revision. Add run attribution tests for single
runs, batches and draft test runs, including a revision change between runs.

**Phase 3 — roadmap least privilege.** Implement the narrower read permissions
and narrower agent token scope in the roadmap section above. Then add the
optional items only when an organization needs them.

Start phase 1 when an organization needs a named non-human actor with a
purpose, instructions and audit trail that works across more than one workflow
or project. If a plain service identity token already covers the need, use it;
agents add a profile and attribution layer, not new authority.

## 8. Risks

- **Confusion with package prompts or autonomy.** Readers may expect an agent
  file inside a workflow or a host loop that acts alone. Keep the terms
  explicit: agent is an organization identity, package step prompts stay in
  the package, and the first slice runs no loop in the host.
- **Over-broad grants and organization-wide read.** Built-in roles are coarse,
  every built-in organization role grants read on every project, and `run`
  includes more than workflow execution. Project roles narrow execute and
  write, but not read. The first slice accepts these limits. Until §7 delivers
  narrower read permissions and a narrower agent scope, least privilege needs
  a reviewed organization role and scope set. No owner inheritance and no
  admin or audit scopes limit the damage, but explicit grants still need
  review.
- **Instructions are untrusted text.** The host never authorizes from agent
  instructions. An external runtime can still be exposed to prompt injection
  through workflow or artifact content; that runtime must treat host content
  as data. The host should cap instruction size, normalize line endings, allow
  line breaks and tabs, and reject other control characters.
- **Profile drift.** Keeping name, description and status only on the service
  identity prevents two copies from disagreeing. A separate agent status flag
  or editable name would reintroduce drift.
- **Instruction history growth and retention.** Append-only revision rows plus
  the revision and hash on each run preserve the exact instructions an old run
  used. Revisions grow with edits, up to the per-revision size limit. Decide a
  retention period and whether a revision referenced by a run can ever be
  removed. Never rewrite a revision row or fall back to current instructions
  for an old run.
- **Transactional creation and reset cleanup.** Agent and service identity
  rows must be created and rolled back together. A missing delete in
  `ResetSecurity` or lifecycle rollback leaves orphan records or stale
  permissions.
- **External runtime trust.** The host cannot control how an external runtime
  interprets instructions or where it stores its token. The token still
  follows service token revocation and organization isolation rules.

## 9. Related documents

- [Organization-aware roles and RBAC](organization-rbac.md)
- [User-level ownership and resource layer](user-ownership-layer.md)
- [Workflow organization scoping](workflow-organization-scoping.md)
- [Declarative workflow packages](declarative-workflows.md)
- [MCP server](mcp-server.md)
- [StoryForge target architecture](architecture.md)
- [Provider specialization research](provider-specialization.md)
