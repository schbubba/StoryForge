# MCP server support through the Python integration interface

Status: implemented for issue #811. This document records the architecture and
the implementation sequence. The stdio gateway, host-generated workflow JSON
Schema and MCP-exposed write idempotency are implemented by #814, #815, #817,
#820 and #818. Generic operations tools are implemented by P7.3 (#953). The host OAuth 2.1 foundation and the Network-mode Streamable
HTTP `/mcp` endpoint are implemented by #819 and #821. Workflow organization
scoping (#816) is implemented on the host; the gateway passes through the
host-filtered catalog and resources without a gateway filter. MCP remains out
of the integration catalog. The optional Python adapter bridge listens only on
a loopback ephemeral port and has no public listener.

Related documents: [declarative workflow packages](declarative-workflows.md),
[declarative integration catalog](declarative-integrations.md),
[organization and RBAC](organization-rbac.md),
[workflow organization scoping](workflow-organization-scoping.md),
[network security mode](../security-network-mode.md),
[Python inference service](../inference-service.md), and
[target architecture](architecture.md).

## 1. Recommendation

Add MCP as an opt-in **inbound Python gateway**, not as an outbound integration
definition. The gateway translates MCP into existing StoryForge host API calls
and owns no workflow state.

| Decision | Recommendation |
| --- | --- |
| Shape | A separate process, `python -m inference.mcp`, in the same Python distribution and virtual environment as the inference service. |
| Protocol | Official Python MCP SDK v2.3.x, protocol revision `2026-07-28`, Python 3.11+. |
| First transport | stdio, configured by environment. No new listening port. |
| Host connection | Host URL and caller bearer token from environment; every request goes to `/api` with that token. |
| Data source | Host HTTP APIs only. No database, no local workflow catalog, no execution engine. |
| Workflow discovery | Live `GET /api/workflows` and workflow detail from the host, with host-generated JSON Schema for inputs and outputs. |
| MCP surface | Generic tools, resources, resource templates, and one generic workflow prompt. No per-workflow MCP code. |
| Consequential actions | Start and cancel need user confirmation. Approval decisions stay in the StoryForge UI in the first slice. |
| Remote transport | Streamable HTTP on the host Network listener with OAuth 2.1, PKCE and audience-bound credentials; implemented in #819 and #821. |

The implementation issues are #814, #815, #816, #817, #818, #819, #820, and
#821. Section 9 records their order.

## 2. Why this shape

The constraints in #811 decide the boundary:

- MCP must not become a workflow engine.
- MCP must not keep a second workflow catalog.
- MCP must not open the databases.
- Existing host APIs and authorization stay authoritative.
- A custom workflow published in StoryForge must work without MCP-specific code.

The host already owns package discovery, run creation, run state, approvals,
projects, artifacts, organization isolation, RBAC, scopes, and audit. The Python
runtime already owns model calls and workflow step handlers. MCP adds a protocol
front door for external agents; it must not add a third owner of work state.

The Python inference service is a trusted internal process. It holds provider
credentials, a managed vault, and admin authority through the host's runtime
token. It has no user or organization context. Putting an external MCP endpoint
inside that FastAPI application would mix external client traffic with internal
runtime authority and make accidental admin exposure harder to prevent.

A separate Python process uses the same language, SDK, runtime, and deployment
package, but has no runtime admin token and no database. It can be enabled,
restarted, or removed without changing the inference service.

## 3. Integration architecture

### 3.1 MCP is not an integration definition

The declarative integration catalog describes **outbound** provider
capabilities. Its schema version 2 allows only `kind: inference` and
`kind: media`, and its definitions select adapters that call provider endpoints.
MCP is an **inbound** server that clients connect to, with different
configuration, authentication, lifecycle, and protocol rules.

An `integration.yaml` entry would either stretch the outbound schema or require
a contract change that #811 excludes. MCP therefore stays out of the
`integrations/` catalog for now. Its configuration is process and client
configuration (environment variables), not a provider definition.

If a later decision wants an enable switch in host settings or the UI, that is a
separate setting, not an integration definition.

### 3.2 Process and trust boundary

```text
MCP client (IDE, desktop agent, CLI)
        │  MCP over stdio (JSON-RPC)
        ▼
python -m inference.mcp  (inbound MCP gateway)
        │  HTTP or HTTPS + Bearer token
        ▼
StoryForge.App  /api
        ├── auth, scopes, RBAC, active organization
        ├── workflow catalog and package detail
        ├── conductor, runs, approvals, run snapshots
        └── projects, artifacts, exports, audit
        │  loopback HTTP + internal runtime token
        ▼
Python inference runtime (FastAPI)  — unchanged, no MCP routes
```

| Component | Owns | Must not own |
| --- | --- | --- |
| MCP gateway | Protocol framing, tool and resource mapping, user-consent prompts, response size limits, error translation. | Identity, permissions, workflow catalog, runs, artifacts, database access. |
| StoryForge host | Authentication and authorization, organization and project scope, discovery and validation, run snapshots and execution, approvals, artifact storage, audit. | MCP protocol details. |
| Python inference runtime | Model calls, media engines, workflow step handlers, provider configuration and vault. | MCP, projects, runs, workflow discovery. |

### 3.3 Why not inside the inference FastAPI app

- The inference app already exposes internal provider and admin routes. A
  separate process keeps MCP clients off those routes and gives the gateway no
  runtime admin token.
- The inference app's startup, dependency locks, and port are managed as a
  trusted sidecar. MCP is opt-in and may not be installed in every deployment.
- A stdio gateway needs no HTTP listener, so it does not change the host or
  runtime network surface.
- A separate entry point is easy to test against a fake host without starting
  model providers or a runtime.

## 4. Transport and hosting

### 4.1 First transport: stdio

An MCP client launches the gateway as a child process. stdout carries only MCP
JSON-RPC messages; logs go to stderr and redact tokens. The gateway listens on
no socket.

Configuration is read from the environment:

| Variable | Meaning |
| --- | --- |
| `STORYFORGE_MCP_HOST_URL` | Host base URL. Default `http://127.0.0.1:5180`. |
| `STORYFORGE_MCP_TOKEN` | Bearer token forwarded to the host on every request. Required for Network mode and any non-loopback URL. Optional for a loopback host in local mode. |
| `STORYFORGE_MCP_CA_BUNDLE` | Optional CA certificate file for a host with a local CA certificate. |
| `STORYFORGE_MCP_MAX_ARTIFACT_BYTES` | Maximum artifact content returned in a tool result or resource. Default `10485760` (10 MiB); must be a positive integer. |
| `STORYFORGE_MCP_REQUEST_TIMEOUT_SECONDS` | Timeout for ordinary host calls. Default 30. |
| `STORYFORGE_MCP_ARTIFACT_TIMEOUT_SECONDS` | Timeout for artifact content reads. Default 60. |

The token is never accepted as a command-line argument, a tool argument, or a
logged value. Changing or revoking the token takes effect on the next host
request; rotating the token requires updating the MCP client configuration and
restarting the gateway.

TLS verification stays on. For a Network mode host with the local CA, the
operator supplies the CA file. There is no option to disable certificate
verification. The gateway uses the configured host URL only.

### 4.2 Credentials for the gateway

The gateway accepts any host bearer token but recommends the least-privilege
choice:

- An organization-owned service identity token (`sf_svc_...`) with `read` and
  `run` scopes is the normal choice. The service identity is bound to one
  organization and is subject to its role assignments. It does not need
  `approve` because the first slice has no approval-decision tool.
- An installation owner API token is for an owner-run desktop agent that needs
  the owner's context.
- Local mode on loopback can run tokenless as the local owner. Any non-loopback
  URL or Network mode host requires a token.

The gateway never creates tokens, switches organizations, or calls admin and
installation routes. The host resolves the token's principal, organization,
roles, and scopes on each request.

### 4.3 Streamable HTTP on the host Network listener

MCP revision `2026-07-28` defines Streamable HTTP as one POST endpoint with
protocol headers, JSON or SSE responses, and Origin validation; it has no
session id and no GET stream. The host Network listener owns `/mcp`, its TLS,
Origin validation, authentication, authorization, request limits, and audit.
The resource is `https://{host}/mcp` and the issuer is `https://{host}`.

OAuth 2.1 authorization-code flow with PKCE S256 is used for human login and
consent. The host serves RFC 9728 protected-resource metadata at
`/.well-known/oauth-protected-resource` and
`/.well-known/oauth-protected-resource/mcp`, and authorization-server metadata
at `/.well-known/oauth-authorization-server`. The endpoints are
`/oauth/authorize` (login and consent), `/oauth/login`, `/oauth/token`, and
`/oauth/revoke`. Clients are configured by the operator in the private
`data/oauth-clients.json` file:

```json
{"clients":[{"clientId":"my-mcp-client","clientName":"My MCP Client","redirectUris":["http://127.0.0.1:9999/callback"],"scopes":["read","run"]}]}
```

Redirect URIs must be registered exactly and use HTTPS or an HTTP loopback
address. Only the `read` and `run` scopes are allowed for MCP; `admin`,
`approve`, and audit scopes are never issued. Authorization codes live five
minutes and are single-use. MCP access tokens live 15 minutes, are bound to
the exact `/mcp` audience, are stored separately from `/api` tokens, and are
rejected by `/api`. The caller's active organization and role permissions
still apply. Refresh tokens are not issued.

The host never forwards the MCP token to `/api` or to the adapter. For each
`/mcp` request, the host creates a short-lived `sf_del_` API delegation bound to
the same user, organization, roles, and scopes, passes it only to the
loopback-only Python adapter bridge, and revokes it when the request finishes.
The bridge requires `X-StoryForge-Bridge-Secret` plus
`X-StoryForge-Delegation`, accepts only loopback Host headers, rejects
requests with an Origin header, and returns JSON or `text/event-stream`
responses from the same MCP server surface as stdio. The host starts the
bridge on a random loopback port and supplies the secret only through the
child environment; the bridge receives no runtime admin token. If no bridge is
available, `/mcp` returns 503. Requests are limited to 1 MiB, default 120 per
token per minute, and 60 seconds; protocol, authentication, and limit failures
are audited and redact credentials.

## 5. Workflow discovery, schemas, and versions

### 5.1 Host catalog is the only catalog

- `list_workflows` and `resources/list` call `GET /api/workflows` live on each
  request. The gateway keeps no catalog cache, and never reads files, SQLite,
  or a separate catalog. Any future short cache must be keyed by caller and
  organization.
- `get_workflow` and `resources/read` call
  `GET /api/workflows/{id}/{version}`.
- Under the rule in [workflow organization scoping](workflow-organization-scoping.md),
  a workflow published through the workflow builder is a valid package under
  the publisher's organization root and is returned by `/api/workflows` for
  that organization only. Installation packages remain shared. MCP needs no
  registration, restart, manifest, or code edit.
- Workflow-builder drafts and draft test runs are never exposed. Only valid
  published packages visible to the caller's active organization are
  discoverable. See §5.4.

### 5.2 Host-generated JSON Schema

`GET /api/workflows/{id}/{version}` returns package models, fields,
constraints, inputs, outputs, steps, required capabilities, and host-generated
JSON Schema 2020-12 for the run input object and declared outputs (#814). The
gateway returns these schemas as structured JSON in workflow detail and
resources and summarizes them in the generic prompt. Mapping rules inside the
Python gateway would duplicate the package validator and could drift from it.
They describe the `inputs` field; they do not replace the tool's own
`inputSchema` or `outputSchema`, which describe the generic tool call and
result envelope. The host stays the single source of truth for required fields,
string length and pattern, numeric ranges, array limits and item types, model
references, and text or binary kinds.

Tool schemas stay generic (`workflowId`, `version`, `projectId`, `inputs`).
The workflow-specific input schema is data returned by workflow discovery, not
a generated MCP tool per workflow.

### 5.3 Versions and run snapshots

- Identity within one organization's visible catalog is
  `workflowId@version`. Published versions are immutable and are never
  overwritten.
- `start_run` requires an explicit `workflowId` and `version`. The gateway does
  not guess "latest".
- The host snapshots the chosen package when it starts a run. Later package
  changes cannot alter a run in progress or its artifacts.
- Publishing a new version adds a new resource. Old versions remain available
  and runnable within their scope.
- The host has no workflow-change event stream for the catalog. The gateway
  uses live calls and does not send `listChanged`; clients refresh by calling
  the list again.

### 5.4 Visibility and binary inputs

The host catalog is organization-scoped as defined in
[workflow organization scoping](workflow-organization-scoping.md): installation
packages are visible to every active organization, while workflow-builder
packages and drafts belong to one organization and are visible only when that
organization is active. MCP exposes exactly what `GET /api/workflows` and the
workflow detail route return and adds no filter or owner lookup. A token bound
to another organization gets the host's `404` behavior, and drafts are absent.

Binary workflow inputs use the host upload-reference contract. The first slice
has no upload tool. A client can pass an existing project upload id only when
the host contract permits it; upload support is a later follow-up if needed.

## 6. MCP surface

### 6.1 Tools

Tools are stable and generic. Permissions are enforced by the host; the listed
scopes are the minimum credential gates. Linked agent tokens use the host's
`agent` execution gate for `start_run` and `cancel_run`; `create_project` stays
`run` only. The gateway forwards the token, and the host enforces the gate.

| Tool | Host call | Credential gate | Notes |
| --- | --- | --- | --- |
| `list_workflows` | `GET /api/workflows` | `read` | Valid published packages visible to the caller and diagnostics. |
| `get_workflow` | `GET /api/workflows/{id}/{version}` | `read` | Detail plus input and output JSON Schema. |
| `list_projects` | `GET /api/projects` | `read` | Host filters by active organization and permissions. |
| `get_project` | `GET /api/projects/{projectId}` | `read` | Project summary. |
| `list_runs` | `GET /api/runs` or project runs | `read` | Filters passed to the host. |
| `get_run` | `GET /api/runs/{runId}` | `read` | Status, steps and waiting approvals. Artifacts are listed separately. Never decides an approval. |
| `list_run_artifacts` | `GET /api/runs/{runId}/artifacts` | `read` | Declared outputs and artifact references. |
| `get_artifact` | Artifact metadata and content routes | `read` | Requires `projectId`; returns metadata and bounded content. Never returns a storage path. |
| `create_project` | `POST /api/projects` | `run` | Uses the host's active organization; sends `Idempotency-Key`. |
| `start_run` | `POST /api/runs` | `run` | Sends `Idempotency-Key`; requires user confirmation; returns run id and status. |
| `cancel_run` | `POST /api/runs/{runId}/cancel` | `run` | Requires user confirmation. |
| `list_operations` | `GET /api/operations` | `read` | Bounded filters and limit (maximum 100). |
| `get_operation` | `GET /api/operations/{operationId}` | `read` | One operation in the active organization. |
| `list_work_items` | `GET /api/operations/work-items` | `read` | Bounded filters and limit (maximum 100). |
| `get_work_item` | `GET /api/operations/work-items/{workItemId}` | `read` | One work item in the active organization. |
| `list_queues` | `GET /api/operations/queues` | `read` | Bounded list (limit maximum 100). |
| `get_queue` | `GET /api/operations/queues/{queueId}` | `read` | One queue in the active organization. |
| `list_calendars` | `GET /api/operations/calendars` | `read` | Business calendars in the active organization. |
| `get_resource_availability` | `GET /api/operations/resources/{resourceId}/availability` | `read` | Requires `from` and `to`; optional `asOf`. |
| `list_events` | `GET /api/operations/events` | `read` | Bounded filters and limit (maximum 100). |
| `create_work_item` | `POST /api/operations/work-items` | `read` + operations role permission | Requires user confirmation; sends `Idempotency-Key`. |
| `update_work_item` | `PATCH /api/operations/work-items/{workItemId}` | `read` + operations role permission | Requires user confirmation; supports `expectedVersion`. |
| `request_reservation` | `POST /api/operations/reservations` | `read` + operations role permission | Requires user confirmation; sends `Idempotency-Key`. |

Operations tools call only generic host `/api/operations` routes. The host decides
permission from the caller's roles, credential scopes and active organization.
They never expose approval decisions, rule or definition administration,
integration administration, batches, retries, builder writes or audit exports.
Agent scopes are not widened; the existing scope gates and any future named
operations scope remain host decisions.

Not exposed in the first slice:

- Approval decisions and artifact review decisions.
- Retry, resume, batch creation, or workflow-builder writes.
- Connections, provider settings, credentials, installation settings, audit,
  organization administration, token management, or diagnostics.
- Any route that needs `admin`, `approve`, or audit scopes.

### 6.2 Consequential actions and annotations

Read-only tools set `readOnlyHint: true`. Write tools set appropriate
annotations (`readOnlyHint: false`, `destructiveHint`, `idempotentHint`,
`openWorldHint`), but annotations are hints and are not security controls.

`start_run`, `cancel_run`, `create_work_item`, `update_work_item` and
`request_reservation` require explicit user consent using the revision
`2026-07-28` input-required flow. The request names the workflow, version,
project, work item or reservation details as applicable and a short summary. If
the client cannot ask the user for input, the gateway fails closed and tells the
user to use the StoryForge UI or a client with elicitation support. A
confirmation argument the model can set is not user consent.

`create_project` is a normal write tool protected by host permissions and the
host idempotency key. It does not change data outside StoryForge.

Workflow approval gates (`human.approval`) stay in StoryForge. The MCP client
can see `waiting_for_approval` through `get_run` and tell the user what is
waiting, but a person must approve or request changes in the StoryForge UI.
Artifact review decisions follow the same rule.

### 6.3 Resources and resource templates

Resources are read-only views of host API responses:

| URI | Content |
| --- | --- |
| `storyforge://workflows/{workflowId}/{version}` | Workflow detail and schemas as JSON. |
| `storyforge://projects/{projectId}` | Project information as JSON. |
| `storyforge://runs/{runId}` | Run status, steps and approval state as JSON. |
| `storyforge://projects/{projectId}/artifacts/{artifactId}/versions/{version}` | Artifact content. Text artifacts return text; binary artifacts return base64 blob content under the size limit. |

`resources/list` can enumerate published workflows with their concrete
`workflowId` and `version` URIs. `resources/templates/list` declares the
parameterized workflow, project, run, and artifact URIs; projects, runs, and
artifacts are not enumerated eagerly. The artifact URI includes `projectId`
because the host content route is project-scoped and that makes organization
isolation explicit.

Artifact content is capped by `STORYFORGE_MCP_MAX_ARTIFACT_BYTES`. An artifact
over the limit returns a clear error and metadata through `get_artifact`; the
user can download it in the StoryForge UI. MCP has no streaming content in the
first slice.

### 6.4 Prompts

One generic prompt, `run_workflow`, accepts `workflowId` and `version`. On
`prompts/get`, it reads the host workflow detail and builds instructions that
name the workflow, summarize its declared inputs and outputs, and tell the
agent to confirm with the user before starting, poll with `get_run`, and
retrieve the resulting artifact. Workflow descriptions are quoted as
host-supplied data; no per-workflow prompt file or MCP-specific integration is
needed.

### 6.5 Protocol and errors

The official SDK handles the stateless `2026-07-28` protocol, including
`server/discover`, and provides compatibility with older clients. The gateway
advertises tools, resources, and prompts; `tools/list` is deterministic and
does not depend on the connection. Workflow resources use live host calls so
newly published packages appear immediately; no background watcher or gateway
cache is required.

Host error responses map to stable MCP errors while preserving the host
decision:

- `401`: authentication is missing or invalid.
- `403`: the host principal or scope lacks permission.
- `404`: not found; another organization's resource stays indistinguishable
  from a missing one.
- `400`, `409`, `422`: validation or state conflict with the host message and
  diagnostics.
- `5xx`: host or runtime unavailable; no automatic retry of a non-idempotent
  write unless it reuses the same `Idempotency-Key`.

## 7. Security and authorization

### 7.1 Token flow

For stdio, every host call uses the configured bearer token unchanged. For
Network mode `/mcp`, the host validates the OAuth MCP token, never forwards it,
and calls the Python adapter with a per-request short-lived `/api` delegation
for the same user, organization, roles, and scopes. The gateway does not mint
tokens, cache identity decisions, accept a token from a model-supplied tool
argument, or call `/api/auth`, `/api/settings`, `/api/organizations`, or other
admin routes. The host resolves identity, roles, scopes, and active organization
on each call. Remote MCP uses human login and consent through OAuth; service
identity tokens remain available to stdio and `/api` callers.

### 7.2 Organization and user isolation

The host remains authoritative for organizations, projects, runs, artifacts,
and scopes. A token bound to one organization cannot switch organizations
through MCP. Lists come from host list routes, which apply the principal's
active organization and permissions; direct cross-organization access follows
the host's 404 rule. The gateway does not store project or artifact data.

Workflow visibility follows [workflow organization scoping](workflow-organization-scoping.md):
installation packages are shared, and workflow-builder packages and drafts are
owned by one organization. The host returns installation packages plus packages
owned by the caller's active organization, and the gateway relies on that host
result without changing its code.

### 7.3 Approvals and separation of duties

The gateway exposes no approval decision tool. An agent that can start a run
cannot also approve its own human gate through MCP. A person reviews and
decides in the StoryForge UI, which records the actor and audits the decision.
Artifact decisions and revisions are also absent from the first slice.

### 7.4 Data handling and limits

- The gateway reads no local files except the configured CA bundle and no
  database files.
- Host responses are untrusted data to the model, including workflow
  descriptions, diagnostics, and artifact content.
- Tokens are redacted from logs. Artifact content is size-capped. Errors do not
  include tokens, absolute paths, or storage paths.
- TLS verification stays on. The stdio gateway has no inbound listener; the
  `/mcp` HTTP listener belongs to the host Network listener and its loopback
  adapter bridge. `/mcp` limits each token to 120 requests per minute by default,
  caps request bodies at 1 MiB, applies a 60 second timeout, and audits requests
  and denials. The host also applies a general `/api` rate limiter with separate
  expensive-route and streaming budgets, plus persistent login/pairing limits;
  see [Network security mode](../security-network-mode.md#rate-limits-and-abuse-controls).

## 8. Dependencies, constraints and gaps

| Constraint or remaining gap | Effect | Status |
| --- | --- | --- |
| The MCP SDK is an optional dependency group (`mcp==2.3.0`). | The gateway needs the optional group and fails clearly when it is absent. | Implemented in #817; install the `mcp` group. |
| Older clients without OAuth support need a manual token flow. | Remote MCP still needs a supported client or manual bearer-token setup. | Host OAuth authorization server and PRM are implemented in #819; HTTP transport and delegation in #821. |
| Host artifact content supports byte ranges, but MCP content is not streamed. | Large media cannot fit in one MCP result. | Size cap defaults to 10 MiB and returns metadata (#820); streaming is out of scope. |
| Binary inputs need a project upload. | MCP cannot upload a new binary input in the first slice. | Existing upload ids only; upload tool is a later follow-up. |
| No catalog change event stream exists. | No `listChanged` notification. | Live calls in #817. |
| A local CA is not trusted by Python by default. | Network mode with the local CA needs explicit trust. | `STORYFORGE_MCP_CA_BUNDLE`; no verification bypass. |
| General `/api` rate-limit buckets are in memory per host process. | Multiple host processes would not share those buckets. | `/api` has a general limiter with separate expensive-route and streaming budgets (#968); login/pairing counters persist in `rate-limits.db`; `/mcp` limits each token to 120 requests per minute by default. |

## 9. Implementation sequence

The issues were separate so host readiness and the two gateway slices could land
independently. All eight sequence items are implemented.

| Order | Issue | Scope | Depends on |
| --- | --- | --- | --- |
| 1 | #814 | Host-generated input and output JSON Schema on the workflow detail. | None. |
| 2 | #815 | `Idempotency-Key` coverage for `POST /api/projects`. | None. |
| 3 | #816 | Organization visibility for published workflows and drafts; see [workflow organization scoping](workflow-organization-scoping.md). | None. |
| 4 | #817 | Python stdio gateway with read-only discovery tools, resources, templates, and prompt. | #814. |
| 5 | #820 | Gateway execution, project creation, run monitoring, cancel, artifact retrieval, consent, and the end-to-end acceptance scenario. | #814, #815, #817. |
| 6 | #818 | Operator and client setup docs plus a packaged MCP acceptance smoke test. | #817, #820. |
| 7 | #819 | Host OAuth 2.1 authorization server, protected-resource metadata, and audience-bound tokens for MCP. | None. |
| 8 | #821 | Streamable HTTP `/mcp` transport on the host Network listener with request delegation to the Python adapter. | #817, #819, #820. |

## 10. End-to-end acceptance criteria

The acceptance scenario from #811 must pass with a real host and no MCP-specific
workflow code:

1. Start the host and publish a custom workflow through the workflow builder.
   The package has named inputs and outputs and can run with a deterministic
   step for an offline smoke test.
2. Configure an MCP client to launch `python -m inference.mcp` with the host URL
   and an organization-bound bearer token. The gateway opens stdio only.
3. Complete MCP discovery with protocol revision `2026-07-28` and list tools,
   resources, resource templates, and prompts.
4. Discover the custom workflow through `list_workflows`, `get_workflow`, and
   the workflow resource without changing MCP code or restarting the gateway.
   The input and output schemas match the host schemas.
5. Start a run with `start_run`, a project id, the explicit workflow version,
   inputs, and user confirmation. The host returns a run id and the run uses the
   published version snapshot.
6. Poll `get_run` until the run succeeds. Declared output artifacts are listed
   through `list_run_artifacts`.
7. Retrieve the resulting artifact through `get_artifact` and the artifact
   resource. Content and metadata match the host artifact content endpoint; a
   text or JSON artifact returns text, and a binary artifact under the cap
   returns blob content.
8. Publish version 2 of the same workflow id. Both versions appear in discovery
   and resources, version 1 detail is unchanged, and the existing run still
   reports version 1 with unchanged artifacts. Start a new run with version 2
   and confirm it uses the new snapshot.
9. Verify authorization and isolation: a read-only token cannot start a run, a
   run-only token cannot list or read, a token from another organization gets
   the host's 404 behavior, and no approval decision is available through MCP.
   `list_workflows` must return installation packages and the token
   organization's own packages only, must omit drafts, another organization's
   package must return `404`, and resources must match that list.
   A workflow that reaches `human.approval` waits until a person decides it in
   the StoryForge UI, then resumes and can be monitored with `get_run`.
10. Verify operations: stdout contains only MCP protocol messages, logs contain
    no token, a stopped host returns a clear tool error, and host audit entries
    record the service identity and run and artifact actions.

## 11. Non-goals, resolved decisions and open decisions

MCP does not change integration definitions, workflow packages, or the MCP tool
surface. It does not add approval, review, admin, credential, or
workflow-authoring tools. The host `/mcp` transport, OAuth foundation, and
loopback adapter bridge are implemented by #819 and #821.

Organization visibility for workflows and drafts is defined and implemented in
[workflow organization scoping](workflow-organization-scoping.md).

Resolved:

- Default artifact size cap is `STORYFORGE_MCP_MAX_ARTIFACT_BYTES=10485760`
  (10 MiB); MCP content is not streamed and streaming remains out of scope.
- Host OAuth and delegation for remote MCP are implemented (#819, #821).

Open:

- Whether a generated per-workflow prompt alias is worth adding beyond the
  generic `run_workflow` prompt.
- Whether approval decisions can ever be made through MCP with independent
  human consent, or stay UI-only.
