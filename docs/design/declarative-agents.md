# Organization-level agent identities

Status: design decision record; documentation only. This document adds no
code, schema field or runtime behavior. It replaces the earlier package-local
agent-profile proposal. The decisions in this document are authoritative for
the first implementation.

## 1. Decision

Workflow packages define **what work can be done**. Agents define **who can
initiate and oversee that work**.

An agent is an organization-level identity, separate from workflow packages.
It belongs to exactly one organization and operates under explicit RBAC
permissions. It is not package content, not a step prompt and not a workflow
step setting.

The decisions:

1. Keep agents outside packages. Do not add `agents/` files, a package `agents`
   list or a step `agent` field. Package format, package hashes, package
   snapshots and the Python runtime stay unchanged.
2. Reuse service identities as the security principal. An agent links one to
   one to an organization-owned service identity. The service identity keeps
   tokens, scopes, organization roles and project roles. The agent adds a
   declarative profile: name, description, instructions and lifecycle.
3. Use explicit RBAC only. An agent gets no permission from the human who
   created it. Grants stay on the linked service identity as organization and
   project roles. Agent service identities may hold project roles without an
   organization role; project-level grants then determine project visibility.
   Do not introduce workflow-version allowlists in this phase. Agent tokens
   carry exactly two scopes: `read` and the dedicated `agent` scope. The
   `agent` scope allows only workflow read and execution, project read and
   artifact read. It excludes approval, project creation, project updates,
   project exports and direct artifact writes. Agent tokens never carry `run`,
   `approve`, `admin` or audit scopes. Agent approvals are human-only in the
   first release; agent tokens cannot use `approve` even when the linked
   service identity has `approval.review`.
4. Store agent profiles in `app.db`, with immutable instruction revisions and
   Markdown instructions as text. Do not use package files or
   organization-owned workflow directories as the source of truth. Limit each
   instruction revision to 64 KiB (65,536 bytes) of normalized UTF-8 content.
   Retain instruction revisions permanently while their associated agent/run
   audit history is retained. Agent profile export and import is deferred
   until there is a demonstrated need. Credentials, tokens and permission
   grants must never be included in any future export.
5. Keep the agent loop outside the host in the first slice. This is the agreed
   starting point: an external agent runtime signs in with the agent's service
   token and uses the existing host API or MCP to list workflows, start runs
   and read results. Do not turn the host into an autonomous agent platform
   before the requirements are understood. A host-side scheduler or autonomous
   loop needs a separate design.
6. Record the agent and the instructions it used on each run it starts. Store
   the executing agent id, an agent display-name snapshot, instruction revision
   and instruction SHA-256 beside the existing `initiated_by_user_id` and
   `executing_service_identity_id`. Include the display-name snapshot in run
   summaries and details beside the other agent fields. Each instruction edit
   creates a new immutable revision, so an old run can be traced to the exact
   text.
7. Keep lifecycle reversible only while disabled. Disabling an agent
   immediately blocks authentication while retaining its tokens and history.
   Enabling a disabled agent restores authentication with its retained token.
   Revocation is permanent and revokes the active token. Do not provide
   ordinary hard deletion; physical deletion is reserved for an explicit
   security/data-retention reset.
8. Place the Agents section on the Organizations page. Show each agent's name
   and description in the list, with its linked service identity and
   permissions available in its details.

## 2. Definitions

| Term | Meaning |
|---|---|
| **Agent** | An organization-owned profile for a non-human actor that initiates and oversees workflows. It links to one service identity and stores instructions, instruction revisions and lifecycle data. |
| **Service identity** | The existing non-human RBAC principal owned by one organization. It owns tokens, scopes, role assignments and run attribution. For an agent, organization roles are optional. |
| **Workflow package** | A portable process definition with steps, prompts, models, formats, connections and package metadata. It knows no agent. |
| **Initiate** | Start a run, batch or draft test for a visible workflow in a project, under `workflow.execute` and the `agent` scope. |
| **Oversee** | Read project, run, step, approval and artifact state under read permissions. Cancel, retry or resume when `workflow.execute` and the `agent` scope allow. Agent approval decisions are human-only; agents cannot approve. |
| **Agent token scope** | The dedicated `agent` scope plus the `read` scope required by `GET /api/agents/me`. Its usable workflow, project and artifact permissions are workflow read and execution, project read and artifact read, with no write, creation, export or approval action. |
| **Agent instructions** | Markdown text that describes the agent's purpose and behavior to its external runtime. The host stores and returns it; the host never executes it or treats it as authority. |
| **Instruction revision** | One immutable snapshot of an agent's instructions, numbered from 1, with a SHA-256 hash and a maximum of 64 KiB of normalized UTF-8 content. Each run records the revision it used. |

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

This design adds the dedicated `agent` scope and a capability-aware execution
gate for agent-linked tokens. Existing human and plain service identity
credentials keep the rules above; §4.5 defines the agent rules.

MCP is an inbound gateway over the host API. Its first-slice tools are
read-only workflow, project, run and artifact calls, plus `create_project`,
`start_run` and `cancel_run` with `run` scope. Start and cancel require client
user confirmation. MCP exposes no approval, review, retry, resume, batch or
builder tools, and the gateway recommends a service identity token with `read`
and `run` scopes. See [MCP server](mcp-server.md). The gateway forwards the
bearer token and the host enforces permissions, so the gateway needs no scope
logic change. With a linked agent token, the existing `list_workflows` and
`get_workflow` tools use the host read routes, and `start_run` and `cancel_run`
pass the host execution gate for the `agent` scope. `create_project` stays
`run` only and is denied to agent tokens. No MCP tool is added.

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

This design adds a fourth scope, `agent`, for tokens linked to agents. It can
allow workflow read, `workflow.execute`, project read and artifact read, and no
write or approval permission. Agent tokens carry exactly `read` and `agent`;
plain service identities keep using the existing scopes above. The `agent`
scope is valid only on tokens belonging to an agent-linked service identity.
Every other token issuance path rejects it.

### 3.3 What is missing

Service identities can already start and monitor multiple workflows across
projects in one organization. The missing pieces are:

- No first-class agent record, purpose, instruction text or instruction
  history.
- No agent management permission, route or UI.
- No agent id, display-name snapshot, instruction revision or instruction hash
  in authentication state, run records, run summaries, audit details or API
  responses.
- No agent self-read route for an external runtime to load its instructions.
- No dedicated agent token scope, and no agent exception for project-only roles
  without an organization role.
- No reversible disable separate from permanent revocation.
- No rule that separates an agent profile from its linked security principal
  and lifecycle.

## 4. Design

### 4.1 Responsibilities

| Owner | Owns | Must not own |
|---|---|---|
| Workflow package | Steps, prompts, models, formats, input/output contracts, conditions, retry routing, package version and package content (covered by the package hash). | Agent identity, RBAC grants, token scopes, run approval policy or who may start the workflow. |
| Organization agent | Declarative actor profile: purpose, instruction revisions, linked service identity, lifecycle, audit trail. | Step definitions, step prompts, model calls, permissions, tokens, secrets or approval rules. |
| Service identity | Authentication, token hashes, token scopes, organization and project roles, organization binding, delegating human. | Workflow content, agent instructions or business purpose text. |
| Run | Attribution: `run_id`, project, workflow id and version, recorded package hash and snapshot copy, inputs, `executing_agent_id`, `executing_agent_name`, `executing_agent_instruction_revision`, `executing_agent_instruction_sha256`, `executing_service_identity_id`, `initiated_by_user_id`. | A copy of the instruction text or authority to change RBAC. |

Rules:

- A package never names an agent. An agent never embeds steps, prompts or
  workflow versions.
- An agent can use any workflow visible in its active organization and allowed
  by its project permissions. Multiple workflows need no extra link record;
  the role grants decide. No workflow-version allowlists exist in this phase.
- Agent instructions do not grant permissions and do not change workflow
  behavior. The host never injects them into a step's `system` prompt.
- Runs keep their package snapshot and hash and record the agent id, display
  name snapshot, instruction revision and instruction hash at start. Changing
  an agent profile or display name does not change any package hash, snapshot
  or old run attribution.

### 4.2 Agent record

An agent profile is a host record linked one to one with a service identity in
the same organization. To avoid two live names for one actor, the linked
service identity keeps the canonical `name` and `description`. The agent
record holds the link to its instruction history. An API response merges the
two records into one agent view.

| Field | Meaning |
|---|---|
| `agent_id` | New immutable identifier, `agent_<opaque>`, unique in the host. |
| `service_identity_id` | The linked `svc_<opaque>` identity. Unique across agents. The identity holds roles, project memberships and tokens. |
| `current_instruction_revision` | Current revision number for this agent, starting at 1. |

Instruction revisions live in a second table, `organization_agent_revisions`:

| Field | Meaning |
|---|---|
| `agent_id`, `revision` | Composite key. Revision numbers increase by one per content change. |
| `instructions` | Required UTF-8 Markdown body for this revision. Literal text; placeholders are not rendered. Each revision is limited to 64 KiB (65,536 bytes) of normalized UTF-8 content. |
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
  Measure the stored normalized UTF-8 byte length, not the character count. If
  it exceeds 65,536 bytes, reject the revision before storing it and keep the
  prior current revision unchanged.
- Revision rows are retained permanently while their associated agent/run
  audit history is retained. Normal lifecycle actions (disable, enable,
  revoke, organization disable, soft organization removal) never delete or
  rewrite a revision. Only an explicit security/data-retention reset, such as
  the local owner reset, may physically delete revisions. Reset cleanup
  removes revisions before agents and before service identities.

`name`, `description`, `status`, `roles`, project roles and tokens come from the
linked service identity. The identity row is also the single owner of creation
metadata: `created_by_user_id`, `created_at` and its own `updated_at`. A merged
agent view reports `updatedAt` as the later of the identity update time and the
current revision's `created_at`.

- The agent view is active only when the linked service identity is active and
  its organization is active.
- Disabling an agent sets the linked service identity status to `disabled`.
  Authentication fails immediately while the tokens and history remain stored
  and unrevoked. Enabling a disabled agent returns the identity status to
  `active`; an existing unexpired, unrevoked token can authenticate again.
- Revoking an agent sets the linked service identity status to `revoked` and
  revokes its active token, using the existing status and token revocation
  behavior. Revocation is permanent; a revoked agent cannot be enabled. The
  agent profile and service identity row remain for audit and run history.
- There is no ordinary hard-delete route for an agent or its revisions.
  Physical deletion is reserved for an explicit security/data-retention reset.
- No second `active` flag lives on the agent record, so the two records cannot
  disagree. `active`, `disabled` and `revoked` are statuses on the linked
  service identity.

The agent record contains no model, provider, temperature, token budget,
credentials or connection. Those are runtime or host settings, not agent
identity.

### 4.3 Storage and format

**Decision: store the profile in `app.db` in two new tables,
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
Each revision is immutable and retained permanently while the associated
agent/run audit history is retained.

Agent profile export and import is deferred until there is a demonstrated
need. It is not part of any implementation phase, and no export format is
defined in this phase. If export and import are added later, they may serialize
only non-secret profile content such as name, description and current
instructions. Credentials, tokens and permission grants must never be
included in any future export. That exclusion covers token values, token
hashes and prefixes, organization roles, project roles, token scopes,
organization ids, user ids and old revision history. A future import would
create local records only after a human chooses new local roles and scopes.

### 4.4 Example: a CEO agent with project-only roles

An organization has three projects: Finance, Hiring and Strategy. It publishes
a budget workflow, a hiring-plan workflow and a quarterly-review workflow.

A human Owner or Administrator creates an agent named CEO:

1. The human supplies the name, description and CEO instructions. The request
   may leave organization roles empty because agent service identities may hold
   project roles without an organization role.
2. The host creates the agent row, instruction revision 1 (at most 64 KiB),
   the linked service identity with no organization roles and one token in one
   transaction, and returns the raw token once. The token carries exactly
   `read` and `agent`. It never carries `run`, `approve`, `admin` or audit
   scopes, and the agent cannot choose different scopes.
3. The human adds the linked service identity to Finance, Hiring and Strategy
   with the Contributor project role through the existing
   `/api/projects/{projectId}/service-identities/{serviceIdentityId}` route.
   The agent has no organization role, so project-level grants determine
   project visibility: it can see and read only Finance, Hiring and Strategy.
   Among the workflow, project and artifact permissions, the token scopes
   intersect with Contributor permissions as follows: `workflow.read`,
   `workflow.execute`, `project.read` and `artifact.read` remain effective,
   while `artifact.write` and `project.export` from the project role are filtered
   out by the token scopes. Its usable workflow, project and artifact
   capabilities on those three projects are therefore workflow read and
   execution, project read and artifact read. Read permissions whose routes
   are human-only, such as project connection reads, remain unavailable.

The CEO runtime then uses the token:

- It reads its own profile through `GET /api/agents/me` with the `read` scope.
  No organization permission is required because the route returns only the
  caller's own profile. It receives the name, description, current
  instructions, instruction revision and SHA-256.
- It lists projects with `GET /api/projects` and sees only Finance, Hiring and
  Strategy. It lists workflows with `GET /api/workflows`. Because the agent
  has `workflow.read` on at least one visible project, the host returns the
  installation packages and the organization's packages; it needs no
  organization role for this read-only discovery. It can read workflow
  contracts and package details under the same project-level `workflow.read`
  grant. There are no workflow-version allowlists.
- It starts the budget workflow in Finance, the hiring-plan workflow in Hiring
  and the quarterly-review workflow in Strategy with `POST /api/runs`. Each
  start checks `workflow.execute` on that project and the `agent` scope. The
  package must be visible in the project organization. Starting several runs
  queues them; runs execute one at a time from the durable store. Each run
  stores the agent id, the display-name snapshot `CEO`, the current instruction
  revision and the instruction SHA-256 at the moment it starts.
- It reads run status, steps, events and artifacts with its read permissions on
  those projects. It sees waiting approvals.
- It can cancel, retry or resume a run because Contributor has
  `workflow.execute` on the project and the token has the `agent` scope.

The same agent cannot edit or publish or export workflows, because those
routes need the `admin` scope or the `run` scope. It cannot create, update or
export projects, write artifacts or artifact revisions, upload inputs or run QA
write routes, because the `agent` scope excludes those permissions and the
token never carries `run`. It cannot manage connections, members, tokens,
agents or organization lifecycle, because those routes are human-only or need
scopes that agent tokens never receive. It cannot decide an approval because
approvals are human-only for agents: the token cannot carry `approve`, the
`agent` scope never includes `approval.review`, and the host denies agent-linked
identities on approval routes even when the linked service identity has
`approval.review`. A person decides in the StoryForge UI.

If a human edits the CEO instructions later, the next run records the new
revision and hash. Runs already started keep the revision, hash and display
name they recorded. If a human later renames the agent, old runs still show
the `CEO` snapshot while new runs record the new name. Instruction revisions
stay stored permanently while the associated agent/run audit history is
retained.

A human can disable the agent to block authentication immediately while
keeping its token and history. Enabling it restores access with the retained
token. Revoking it is permanent and revokes the token. Only an explicit
security/data-retention reset deletes the agent and its revisions.

Adding or removing a project role changes project visibility and start access
on the next request. No package edit, workflow-version allowlist or agent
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
rotate, disable, enable or revoke agents.

Add the `agent` token scope to the scope map with only these permissions:

- `workflow.read`
- `workflow.execute`
- `project.read`
- `artifact.read`

The `agent` scope cannot allow `approval.review`, `workflow.write`,
`project.create`, `project.update`, `project.export`, `artifact.write` or any
admin or audit permission. Agent tokens carry exactly `read` and `agent`.
The `read` scope is required by `GET /api/agents/me`; the `agent` scope adds
workflow execution and limits execution to the four permissions above. Agent
tokens never carry `run`, `approve`, `admin` or audit scopes. Existing plain
service identities keep the `read`, `run` and `approve` scope rules.

| Action | RBAC requirement | Credential gate | Notes |
|---|---|---|---|
| List or read agents | `organization.agents.read` in the organization | Human-only | Merged agent view includes name, description, instructions, linked service identity, organization roles, project roles and token metadata. Token values are never returned. |
| Create or update an agent | `organization.agents.manage` in the organization | Human-only | Creation creates the linked service identity, revision 1 and one token in one transaction. Organization roles may be empty for an agent. An instruction change appends a revision. |
| Disable or enable an agent | `organization.agents.manage` in the organization | Human-only | Disable sets the linked identity to `disabled`, blocking authentication immediately while retaining tokens and history. Enable returns `disabled` to `active`; a revoked agent cannot be enabled. |
| Revoke an agent | `organization.agents.manage` in the organization | Human-only | Permanent. Sets the linked identity to `revoked` and revokes its active token. Profile and revisions remain for audit. There is no ordinary hard-delete route. |
| Set agent organization roles | `organization.agents.manage` in the organization | Human-only | Assignable built-in roles only; Owner is rejected by the existing role validation. The role list may be empty for an agent. |
| Rotate agent token | `organization.agents.manage` in the organization | Human-only | Issues one new token with exactly `read` and `agent`; revokes the previous active token and returns the new token once. Only one token may be active per agent. |
| Set or remove agent project roles | `project.members.manage` on the project | Human-only | Agent project roles use the existing service identity project role routes with the linked `serviceIdentityId`. With no organization role, these grants determine project visibility. |
| Read own agent profile | Valid linked agent service token | `read` | `GET /api/agents/me`. No additional organization permission is required. Returns only the caller's own current profile. A human or plain service identity gets `404`; a token without `read` is denied. |
| Read instruction revision history | `organization.agents.read` in the organization | Human-only | Returns an immutable revision's instructions and SHA-256 so an old run can be traced to its exact text. |
| List workflows, read workflow contracts or package details | `workflow.read` from an organization role or from a project role on a visible project | `read` / `agent` | Agent tokens have both scopes. An agent with `workflow.read` on at least one visible project may use read-only catalog and contract discovery without an organization role. No workflow-version allowlist applies. |
| Start a run, batch or draft test | `workflow.execute` on the project | `agent` | Capability-aware execution gate accepts the existing `run` scope for plain service identities and the `agent` scope for linked agent tokens. |
| Read runs, steps, events, approvals | `project.read` on the project | `read` / `agent` | Both token scopes include `project.read`. Existing route policy decides visibility from role grants. |
| Read artifacts and content | `artifact.read` on the project | `read` / `agent` | Both token scopes include `artifact.read`. Direct artifact writes are not allowed to agent tokens. |
| Cancel, retry, resume | `workflow.execute` on the project | `agent` | Same execution gate as run start. The `read` scope alone cannot cancel, retry or resume. |
| Create, update or export projects; write artifacts or revisions; upload inputs; run QA writes; export workflow packages | Matching role permission | `run` only | Agent tokens never carry `run`, and the `agent` scope excludes these permissions. Agent requests are denied. |
| Decide a step, artifact decision or revision | `approval.review` on the project | Human session or existing plain service identity policy; agent-linked identities always denied | Agent approvals are human-only in the first release. Agent tokens cannot carry `approve`, and the host denies agent-linked identities even when the linked identity has `approval.review`. MCP exposes no approval tool. |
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
  description changes, organization roles, token issuance and rotation,
  disable, enable, revocation and self-read for an agent-linked service
  identity. Legacy organization service-identity read responses gain a
  nullable read-only `agentId` field so a client can tell a linked identity
  from a plain one. Legacy organization service-identity mutation routes
  (`/api/organizations/{organizationId}/service-identities/{serviceIdentityId}`
  PATCH, DELETE, rotate and the organization `/roles` route) return
  `409 Conflict` for an agent-linked identity and point to the agent route.
  The project role routes
  `PUT/DELETE /api/projects/{projectId}/service-identities/{serviceIdentityId}`
  remain allowed for agent-linked identities; they are the supported way to
  set and remove project roles. Plain service identities keep using the legacy
  routes unchanged. Agent-linked mutations record the `agent.*` audit events.
  There is no agent `DELETE` route that hard-deletes a profile.
- **Project-only agent roles.** Agent service identities may hold zero
  organization roles. Agent creation accepts an empty organization-role list,
  unlike plain service identity creation. RBAC resolves an agent-linked
  identity's active organization from its bound active organization, so the
  agent can be evaluated for project-level routes without an organization
  role. Project visibility then requires an active project role. Organization
  permissions still require an organization role. For workflow discovery, an
  agent with `workflow.read` from at least one visible project role may call
  the read-only catalog and contract routes (`GET /api/workflows`,
  `GET /api/workflow-contracts`) and package detail routes; these return the
  same organization-visible catalog as for other organization actors. No
  builder, admin or write route is opened by this exception.
- **Organization roles remain optional, not required.** If a human grants an
  organization role, its built-in permissions apply across the organization,
  filtered by the token's scopes. Every built-in organization role grants
  `organization.read`, `workflow.read`, `project.read` and `artifact.read`, so
  an agent with an organization role can read every project in its
  organization. Use project-only roles when organization-wide read is not
  wanted.
- **No workflow-version allowlists in this phase.** Agents have no per-agent
  workflow or workflow-version allowlist, link table or package field. Access
  to a workflow follows package visibility in the organization and project
  RBAC grants, filtered by token scope. A future narrowing filter needs a
  separate design and must only narrow these grants; it is not part of this
  design.
- **Agent token scopes are fixed and exclusive to agents.** The `agent` scope
  is valid only on tokens belonging to an agent-linked service identity.
  Plain service identity tokens, user or personal tokens, pairing grants and
  OAuth clients reject it. Agent creation and rotation issue exactly `read`
  and `agent`. The API rejects attempts to add `run`, `approve`, `admin` or
  audit scopes to an agent token. One token may be active per agent; rotation
  revokes the previous token. A second active token route does not exist.
- A project role adds permissions to one project; an organization role applies
  to every project in the organization. Both are additive and revocable.
- Because token scopes are independent gates, the permission that matters is
  the intersection of the linked identity's roles and the token scopes. An
  agent token has `read` and `agent`, but without a role grant that includes
  `workflow.execute` on the project it cannot start a run.
- The `agent` scope excludes project creation, project updates, project
  exports and direct artifact writes even when the linked identity's role
  grants those permissions. The scope also excludes QA writes, uploads and
  workflow package export. Existing plain service identity scopes remain
  unchanged.
- **Agent UI placement.** The Agents section lives on the Organizations page.
  The list shows each agent's name and description. The agent details show the
  linked service identity and its permissions (organization roles, project
  roles and token scopes), along with instructions, token metadata and actions
  for update, token rotation, disable, enable and revoke. Raw token values are
  never shown. Run detail shows the agent id, display-name snapshot, revision
  and hash and links to the revision when it is retained.

### 4.6 Authentication and run attribution

Authentication reuses the service token path in `SecurityService`. On each
request, the host resolves the token to the service identity and its
organization. Add a lookup from the service identity to its linked agent and
put the nullable `agent_id` on the authenticated identity. Legacy service
identities with no agent keep a null value.

- A linked service identity with status `disabled` or `revoked` fails
  authentication immediately. Disabling an agent does not delete or revoke its
  token rows; enabling it restores authentication for an unexpired, unrevoked
  token.
- `GET /api/auth/me` gains `agentId` (nullable) beside `principalType`,
  `serviceIdentityId`, `delegatedByUserId` and `activeOrganizationId`. When an
  agent has no organization role, its active organization still resolves from
  its bound active organization so project grants can be evaluated.
- `GET /api/agents/me` requires a valid linked agent service token with the
  `read` scope. No additional organization permission is required. It returns
  the linked agent profile, current instructions, current revision and SHA-256
  to the authenticated agent. A human or a plain service identity gets `404`;
  a token without `read` is denied; a disabled or revoked identity fails
  authentication before the route. An agent never sees another agent through
  this route.
- Add four nullable fields to the run record and the `runs` table, using the
  existing migration pattern: `executing_agent_id`, `executing_agent_name`,
  `executing_agent_instruction_revision` and
  `executing_agent_instruction_sha256`. Names in the record are
  `ExecutingAgentId`, `ExecutingAgentName`,
  `ExecutingAgentInstructionRevision` and
  `ExecutingAgentInstructionSha256`.
- At run start, resolve the agent's current revision row and the linked
  service identity's current name, and store all four values with the existing
  `initiated_by_user_id` and `executing_service_identity_id`. Pass them on
  every run creation path: single run, batch start and draft test run. Capture
  them when each run is created; a later instruction edit or agent rename
  does not change that run. Each run in a batch stores the revision and display
  name current at its own creation.
- Do not copy instruction text into each run. The append-only revision row is
  the single stored copy. A run resolves its exact instructions from its
  agent id and revision number, and the SHA-256 verifies the text retrieved.
- Add four nullable fields to the run summary and detail DTOs in
  `openapi.app.json` and generated UI types: `executingAgentId`,
  `executingAgentName`, `executingAgentInstructionRevision` and
  `executingAgentInstructionSha256`. Runs from humans or plain service
  identities return null. Add the human-only route
  `GET /api/organizations/{organizationId}/agents/{agentId}/revisions/{revision}`
  under `organization.agents.read` to return historical instructions and hash.
  When the revision row is absent, that route returns `404`.
- Run detail stays loadable when a recorded revision is missing. It keeps
  showing the agent id, display-name snapshot, revision and hash and marks the
  revision text unavailable. It never substitutes current instructions or
  fails the run detail request. This state occurs after an explicit local
  owner security/data-retention reset, which intentionally removes stored
  instruction text while keeping old run attribution.
- The conductor execution path, package loader, package snapshot, package
  hash, Python runtime, step request contract, `openapi.json` and the
  generated C# client do not change.
- The stored agent id, display-name snapshot, revision and hash are historical
  attribution. Revoking an agent or disabling it keeps old run rows and
  revision rows valid; do not cascade delete runs or revision rows, and do not
  replace the stored values with null. Instruction revisions remain stored
  permanently while the associated agent/run audit history is retained.
- The approval routes explicitly deny a linked agent principal even when the
  role assignment contains `approval.review` or a token row unexpectedly
  carries `approve`. Token issuance also refuses `approve` for agent tokens.
  Human approval sessions and existing plain service identity policy remain
  unchanged.

The existing `initiated_by_user_id` for a service token is the human that
created the token or service identity. That remains the delegating human for
agent-started runs; it is not proof that the human confirmed each run. The
external runtime owns any per-action user confirmation. Future scheduled runs
and any trigger or consent field belong to a separate host runner design and
are out of scope here.

### 4.7 Lifecycle, audit and isolation

- **Creation.** In one transaction, create the agent row, instruction revision
  1, the linked service identity, the explicit organization roles (which may
  be empty for an agent), the initial token with exactly `read` and `agent`,
  and record audit `agent.created` with the revision and hash. Return the raw
  token once. Audit rollback removes all created rows. Reject instructions
  above 64 KiB of normalized UTF-8 content before storing anything.
- **Updates.** Update instructions, name, description or organization roles
  under `organization.agents.manage`. An instructions change that changes the
  normalized text appends the next revision and moves
  `current_instruction_revision`; record `agent.instructions.updated` with the
  revision and hash. A no-op instructions update records no new revision.
  Renaming the linked identity does not change existing run display-name
  snapshots. Other audit events include `agent.updated`,
  `agent.roles.updated` and `agent.token.rotated`. Existing service identity
  update and rotation behavior stays the authority. Every mutation records a
  rollback action; a rollback removes only an uncommitted revision row and
  never rewrites an old revision.
- **Disable and enable.** `POST /api/organizations/{organizationId}/agents/{agentId}/disable`
  sets the linked service identity status to `disabled` and records
  `agent.disabled`. Authentication fails immediately on the next request.
  Tokens are retained unrevoked, and instruction revisions and history remain.
  `POST /api/organizations/{organizationId}/agents/{agentId}/enable` returns a
  disabled identity to `active` and records `agent.enabled`; an existing
  unexpired, unrevoked token can authenticate again. Enabling a revoked agent
  is refused with `409 Conflict`. Both routes are human-only under
  `organization.agents.manage`.
- **Revocation.** `POST /api/organizations/{organizationId}/agents/{agentId}/revoke`
  sets the linked service identity status to `revoked`, revokes its active
  token and records `agent.revoked`. The rows and all instruction revisions
  remain for audit and run history. Revocation is permanent and a revoked
  agent cannot be enabled. Rotation revokes the previous active token and
  returns a new token once. There is no route to revoke one service token
  while keeping another active token, and only one token may be active per
  agent.
- **No ordinary hard deletion.** There is no `DELETE` route for an agent and no
  route that physically deletes instruction revisions. The legacy organization
  service-identity `DELETE` route stays forbidden for agent-linked identities
  (`409 Conflict`). The project role `DELETE` route remains allowed and removes
  only that project role assignment. Physical deletion of agent profiles,
  service identities and revisions is reserved for explicit
  security/data-retention resets, such as the local owner reset below.
- **Organization lifecycle.** Disabling an organization already revokes service
  tokens; removing an organization revokes service identities and tokens. An
  agent's access follows the linked identity, so no separate auth check is
  needed. Soft-removed organizations keep identity rows and instruction
  revisions for audit. The organization lifecycle snapshot and rollback must
  include agent and revision rows if any lifecycle action changes them.
- **Local owner reset.** `ResetSecurity` is an explicit security/data-retention
  reset. It deletes service identities, tokens, roles and organizations. It
  must first delete `organization_agent_revisions` and then
  `organization_agents` so no stale profile or revision remains after a reset.
  Project runs and artifacts remain, and their stored agent ids, display-name
  snapshots, revisions and hashes stay as plain historical values. Reset
  intentionally removes the instruction text, so old run detail shows the
  revision text as unavailable instead of failing or falling back to current
  instructions. No ordinary agent lifecycle action performs this deletion.
- **Isolation.** Every agent route resolves the organization from the route or
  the token's bound organization. An agent from another organization returns
  `404` just like other organization-owned resources. There are no
  installation-level agents; the default `org_local` organization can hold
  agents like any other active organization.
- **Audit.** Agent mutations go to the existing audit trail, including
  instruction revision and hash on instruction updates, token rotation and
  disable, enable and revoke events. Run start, approval decisions and artifact
  decisions keep using the existing audit and actor paths; add the agent id,
  display-name snapshot, instruction revision and hash to run audit details
  beside the service identity id.

### 4.8 Code placement

The change stays in the host and the conductor run record:

| Area | Change |
|---|---|
| `StoryForge.App/Security/RbacCatalog.cs` | Add `organization.agents.read` and `organization.agents.manage`; add both to `All` and `OrganizationScoped`. Add the `agent` scope to the scope map with only `workflow.read`, `workflow.execute`, `project.read` and `artifact.read`. |
| `StoryForge.App/Security/RbacService.cs` | For linked agent service identities, resolve organization visibility and active organization from the bound active organization so project roles work with zero organization roles. Keep organization permissions tied to organization roles. Project visibility continues to come from active project roles. |
| `StoryForge.App/Security/RbacAuthorization.cs` | Map agent management routes as human-only with the new permissions, including disable, enable and revoke routes; map `GET /api/agents/me` as an authenticated agent route requiring `read` and no organization permission; map the revision history read route as human-only. Add helpers that resolve agent id, current revision and SHA-256 from the authenticated identity. Add the project-role workflow catalog/contracts discovery exception for linked agents, the execution capability gate that accepts `agent` only on workflow execution routes, and an explicit denial for agent-linked identities on approval routes regardless of role grants. |
| `StoryForge.App/Security` | New agent endpoints, request models and store partial; `organization_agents` and `organization_agent_revisions` table init and migration in `SecurityStore`; legacy organization service-identity read responses add nullable `agentId`, and legacy organization mutation routes reject agent-linked identities while project role routes remain allowed; auth lookup in `SecurityService`; enforce at every issuance path that `agent` is valid only on tokens of an agent-linked service identity and reject it for plain service identities, user or personal tokens, pairing grants and OAuth clients; block agent identities carrying `run`, `approve`, `admin` or audit scopes; issue exactly `read` and `agent` for agent tokens; one active token per agent with rotation revoking the previous token; status handling for `disabled`; `AuthEndpoints` returns `agentId`. |
| `StoryForge.App/Web/Workflows` | Run start, draft test and run control pass the agent id, display-name snapshot, instruction revision and SHA-256; run summary/detail DTOs add the four fields; audit detail includes them. Extend the required-scope gate on workflow execution routes (run start, retry, step retry, resume, cancel and draft test) to accept `agent` for linked agent tokens while `run`-only write routes reject it. Keep approval decisions closed to agent-linked identities. |
| `StoryForge.App/Web/Batches` | Batch start passes the agent id, display-name snapshot, instruction revision and SHA-256 into batch and run creation; batch create and cancel accept the agent execution gate. |
| `StoryForge.App/Web/Projects`, `Web/Artifacts`, `Web/Exports`, `Web/Uploads` | Keep project create/update/export, artifact and revision writes, uploads and QA writes as `run`-only routes. Agent tokens are denied. |
| `StoryForge.Conductor/Workflows/Runs` | `WorkflowRunRecord`, `WorkflowRunStore`, `WorkflowRunService` and run creation accept and persist nullable `ExecutingAgentId`, `ExecutingAgentName`, `ExecutingAgentInstructionRevision` and `ExecutingAgentInstructionSha256`. |
| `openapi.app.json`, generated UI types | Additive `agentId`, `executingAgentId`, `executingAgentName`, `executingAgentInstructionRevision` and `executingAgentInstructionSha256` fields; agent management, disable, enable, revoke, token rotation and revision history route models. |
| `ui/` | Phase 2: Agents section on the Organizations page. The list shows each agent's name and description. Agent details show the linked service identity and its permissions, instructions, token metadata and lifecycle actions. Run detail shows the agent identity, display-name snapshot, instruction revision and hash and links to that revision when available. |
| MCP gateway (`src/inference/mcp`) | No change. The gateway forwards the bearer token and the host enforces scopes. Existing `start_run` and `cancel_run` work with linked agent tokens through the host execution gate; `create_project` remains `run` only and is denied to agent tokens. No approval or new tools. |
| Package loader, validator, snapshot, hash, runtime | No change. |

Tests for implementation should cover:

- The permission matrix and human-only gates, including
  `organization.agents.read` and `organization.agents.manage`.
- Creation of an agent with zero organization roles, project-role visibility,
  denial of unassigned projects, read-only workflow catalog, contracts and
  package detail under a project `workflow.read` grant, and absence of
  workflow-version allowlists.
- `GET /api/agents/me` with a linked token and `read` scope without any
  organization permission, denial without `read`, `404` for human and plain
  service identities, and denial for disabled or revoked identities.
- Explicit approval denial for agent-linked identities even when the linked
  identity has `approval.review`, and refusal to issue `approve` to an agent
  token.
- Fixed `read` and `agent` token scopes, rejection of `run`, `approve`, `admin`
  and audit scopes, and rejection of `agent` on every non-agent issuance path
  (plain service identities, personal tokens, pairing grants and OAuth
  clients).
- One active token per agent, rotation revoking the previous token, token
  scope enforcement on workflow execution routes, and rejection on `run`-only
  project, artifact, upload, QA and export routes.
- `409` on legacy organization service-identity mutation routes for
  agent-linked identities, while project role assignment and removal routes
  stay allowed; cross-organization `404`.
- Atomic create and rollback; migration of `organization_agents`,
  `organization_agent_revisions` and the four `runs` attribution columns.
- Instruction size limit of exactly 65,536 normalized UTF-8 bytes accepted and
  65,537 rejected, with multibyte content counted by bytes and control
  characters rejected; revision creation on changed text, no new revision on
  a no-op update, hash verification and rejection of orphan revision rows.
- Permanent revision retention across disable, enable, revocation,
  organization disable and soft removal, and missing-revision handling after
  explicit reset.
- Disable blocking authentication immediately while retaining tokens and
  history, enable restoring with the retained token, revoked agents refusing
  enable, revoke revoking the token permanently, and absence of an ordinary
  hard-delete route; organization disable and remove behavior.
- Run attribution of agent id, display-name snapshot, revision and SHA-256 for
  single, batch and draft test runs; stable display-name snapshots after an
  agent rename; revision history read.
- UI tests for the Organizations page list and details showing name,
  description, linked service identity and permissions.
- Confirmation that package loader and runtime outputs are unchanged.

## 5. Out of scope

- Package-local agent prompt files, `agents/` discovery and a step `agent`
  field. The earlier package-local proposal is replaced by this decision.
- Any change to `workflow.yaml`, `storyforge.workflow/v2`, package hashes,
  package snapshots, step contracts or the Python runtime.
- A host-side agent execution loop, scheduler, triggers, memory, tool registry
  or agent-to-agent messaging. External execution is the agreed starting
  point; a host loop needs a separate design.
- Agent approval decisions in the first release. Approvals by agents are
  human-only; agent tokens never carry `approve` and agent-linked identities
  are denied approval routes.
- Workflow-version allowlists, new organization read roles, custom roles, deny
  grants, or additional agent token scopes beyond the dedicated `agent` scope.
- Ordinary hard deletion of agent profiles or instruction revisions. Physical
  deletion is reserved for explicit security/data-retention resets.
- Agent profile export and import until there is a demonstrated need.
  Credentials, tokens and permission grants must never be included in any
  future export.
- Model, provider, sampling, token budget or credential settings in an agent
  record. The external runtime owns its model configuration.
- Agent-owned service connections or provider credentials. Workflows keep
  using project connection grants and runtime capability tokens.
- Automatic inheritance from a human user, admin or audit service token scopes,
  and approval rights implied by management.
- MCP approval, review, retry, resume, batch or builder tools, or MCP gateway
  scope logic. The gateway stays scope-agnostic and the host enforces scopes.
  Existing `start_run` and `cancel_run` work with linked agent tokens through
  the host execution gate; `create_project` stays closed to agents. MCP tool
  rules stay as recorded in [MCP server](mcp-server.md).
- Cross-organization agent sharing.

## 6. Pending decisions

None. All earlier pending items are resolved and recorded in §1, §4.2, §4.4,
§4.5, §4.6, §4.7, §4.8 and §7.

## 7. Incremental path, roadmap and criteria

### Roadmap and later work

All resolved decisions are part of the first implementation. Project-only agent
roles and the dedicated `agent` token scope are first-slice requirements, not
a later least-privilege phase. There is no separate follow-up phase for them.

Later optional work needs a demonstrated need and a separate design or change:

- Agent profile export and import is deferred. Credentials, tokens and
  permission grants must never be included in any future export.
- Documented external runner examples can be added when needed. A host-side
  agent loop, scheduler or tool system needs its own security and architecture
  design and does not start here.
- New organization read roles, workflow-version allowlists or broader agent
  permissions are not planned in this design. They would need a separate
  decision and must not weaken existing project visibility or approval rules.

**Phase 1 — agent identity, instruction history, RBAC and management.** Add
`organization_agents` and `organization_agent_revisions`, the two agent
permissions, the `agent` token scope and its permission map, human-only
management routes including disable, enable and revoke, revision history read
route, agent creation with optional organization roles and atomic service
identity and token creation, revision 1 on create, new revision on changed
instructions, the 64 KiB normalized instruction limit, fixed `read` and
`agent` token scopes that are valid only on agent-linked tokens and rejected
on other issuance paths, one active token with rotation revoking the previous
token, organization lifecycle integration, audit, and `GET /api/agents/me`
requiring a linked token and `read` scope with no organization permission. Add
`agentId` to authentication state and `GET /api/auth/me`. Add the RBAC
exceptions for project-only agents, the execution capability gate, the explicit
approval denial for agent-linked identities, and read-only workflow catalog
discovery for agents with a project `workflow.read` grant. Add store, RBAC,
scope, revision, approval-denial and lifecycle tests. No run schema change yet.

**Phase 2 — run attribution and UI.** Add `ExecutingAgentId`,
`ExecutingAgentName`, `ExecutingAgentInstructionRevision` and
`ExecutingAgentInstructionSha256` to run records, store, migration, run
creation paths, summaries, details and audit. Capture the current revision,
hash and display-name snapshot at each run start. Update `openapi.app.json` and
generated UI types. Add the Agents section on the Organizations page: the list
shows name and description, and the details show the linked service identity
and permissions. Show the executing agent identity, display-name snapshot,
revision and hash on run detail with a link to the revision when retained. Add
run attribution tests for single runs, batches and draft test runs, including a
revision or name change between runs.

Start phase 1 when an organization needs a named non-human actor with a
purpose, instructions and audit trail that works across more than one workflow
or project. If a plain service identity token already covers the need, use it;
agents add a profile and attribution layer, not new authority.

## 8. Risks

- **Confusion with package prompts or autonomy.** Readers may expect an agent
  file inside a workflow or a host loop that acts alone. Keep the terms
  explicit: agent is an organization identity, package step prompts stay in
  the package, and the first slice runs no loop in the host.
- **Over-broad grants if an organization role is given.** Built-in
  organization roles grant read on every project. Project-only agent roles
  avoid that reach: with no organization role, project grants determine
  visibility and reads. The dedicated `agent` scope limits execution to
  workflow read and execute, project read and artifact read, so even a broad
  project role cannot give an agent project write or export through its token.
  A human can still deliberately grant Administrator plus an organization
  role; review role grants, do not inherit them from the creator, and keep
  approval human-only.
- **Instructions are untrusted text.** The host never authorizes from agent
  instructions. An external runtime can still be exposed to prompt injection
  through workflow or artifact content; that runtime must treat host content
  as data. The host caps each normalized revision at 64 KiB, normalizes line
  endings, allows line breaks and tabs, and rejects other control characters.
- **Profile drift.** Keeping name, description and status only on the service
  identity prevents two live copies from disagreeing. A run records a
  display-name snapshot only for historical attribution; it is not a second
  live profile or status flag.
- **Instruction history growth and retention.** Append-only revision rows plus
  the revision and hash on each run preserve the exact instructions an old run
  used. Each revision is capped at 64 KiB, but repeated edits still grow
  storage. Revisions are retained permanently while associated agent/run audit
  history is retained. Only an explicit security/data-retention reset may
  remove them. Never rewrite a revision row or fall back to current
  instructions for an old run.
- **Disable and revocation confusion.** Disable is reversible and retains
  tokens and history; revocation is permanent and revokes the active token.
  Do not map a delete action to disabling or revocation silently. There is no
  ordinary hard-delete route.
- **Transactional creation and reset cleanup.** Agent and service identity
  rows must be created and rolled back together. A missing delete in
  `ResetSecurity` or lifecycle rollback leaves orphan records or stale
  permissions. Reset must delete revisions before agents and before service
  identities.
- **Profile export scope.** Export and import are deferred. Including
  credentials, tokens or permission grants in a future export would turn a
  profile file into a privilege transfer. Any future export design must
  exclude them and test that exclusion.
- **External runtime trust.** The host cannot control how an external runtime
  interprets instructions or where it stores its token. The token still
  follows service token revocation, agent disable and organization isolation
  rules.

## 9. Related documents

- [Organization-aware roles and RBAC](organization-rbac.md)
- [User-level ownership and resource layer](user-ownership-layer.md)
- [Workflow organization scoping](workflow-organization-scoping.md)
- [Declarative workflow packages](declarative-workflows.md)
- [MCP server](mcp-server.md)
- [StoryForge target architecture](architecture.md)
- [Provider specialization research](provider-specialization.md)
