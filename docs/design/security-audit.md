# Platform security audit service

**Status:** implemented for issue #760 and extended for #968, #969 and #970.
The deployment runs the audit service as an independently isolated component
inside the .NET host process, with its own loopback listener, optional
authenticated HTTPS listener for remote runtimes, `/v1` API, bearer tokens and
separate SQLite database (`<data>/audit.db`).

**Scope:** security-relevant platform activity across the .NET host, Python
runtime, workflows, API clients and future agents. This is the security audit
trail. It is separate from diagnostic occurrences and logs (#739) and from
opt-in product telemetry (#758); those have different purposes, retention and
access rules. The design uses HIPAA Security Rule audit-control concepts and
OWASP guidance as references. It does **not** make StoryForge HIPAA compliant or
certified.

## 1. Architecture and trust boundaries

```text
Browser / Capacitor / API client
    │  authenticated host request (session cookie, paired device or bearer token)
    ▼
StoryForge.App host API (local loopback or Network TLS listener)
    ├── /api/audit/*          audit-read, audit-export or audit-admin scope
    ├── host producers        in-process AuditService boundary (AuditTrail)
    ▼
Isolated audit component (same host process, loopback Kestrel listener)
    ├── /v1/health            liveness and contract version
    ├── /v1/events/preflight  authenticated validation before a mutation
    ├── /v1/events            producer submission, reader query
    ├── /v1/export            NDJSON export, exporter role
    ├── /v1/integrity         hash-chain verification, reader role
    └── /v1/retention/purge   prefix retention, admin role
    │
    ├── audit.db              separate append-only hash-chained database
    ├── audit_service_tokens  hashed producer/reader/exporter/admin tokens
    └── data/audit-service.json, data/audit-runtime-token.json

Python inference / workflow runtime
    ├── POST /v1/events       loopback HTTP or optional HTTPS remote listener,
    │                         bearer producer token, source.service=workflow-runtime
    └── header X-StoryForge-Delegated-Actor (advisory host-proxied subject)
```

Trust boundaries and rules:

- **Clients never submit trusted audit events directly.** A browser, mobile
  app or API client sends an ordinary host request. The host authenticates the
  session, device or token, applies its existing Host, Origin, TLS and CSRF
  checks, and creates the event with the actor and source taken from that
  authenticated request. Client-supplied actor names or headers do not become
  the audit actor.
- **Host components call the audit boundary, not `audit.db`.** Host producers
  use `AuditTrail` / `AuditService`, which validates, redacts, chains and stores
  an event. No general endpoint or service opens the audit database for writes.
- **The Python runtime is a separate process.** It submits over HTTP (loopback
  only) or HTTPS (remote listener) to the audit listener with a producer token
  bound to the service name `workflow-runtime`. The host writes
  `data/audit-runtime-token.json` with the producer token-id and token, and
  `data/audit-service.json` with the API URL, contract name, schema version and
  token file name. Both are owner-only (`0600` on Unix) and contain no path
  outside the data directory. Reusing a valid existing runtime token keeps
  runtime submissions working across host restarts; a damaged token file is
  replaced.
- **Remote audit transport.** By default the audit listener binds loopback on
  an OS-chosen port. In Network mode the operator can set
  `StoryForge:Audit:RemoteUrl` (`STORYFORGE__AUDIT__REMOTEURL`) to an HTTPS URL
  on a port different from the host web port. That adds a second Kestrel
  listener on the host bind address with the host TLS certificate, updates
  `data/audit-service.json` to the public URL, and requires the runtime
  producer bearer token. It accepts only the configured Host authority and
  rejects any browser `Origin` header. On the runtime set
  `INFERENCE_AUDIT_SERVICE_URL`, `INFERENCE_AUDIT_SERVICE_TOKEN` and
  `INFERENCE_AUDIT_SERVICE_CA_FILE` (or the system trust store). The Python
  emitter verifies TLS, refuses HTTP redirects, and sends the token only in the
  `Authorization` header. Without the remote URL, keep runtime audit unset for a
  remote runtime; the loopback listener remains local-only. Never copy
  `audit-runtime-token.json` to logs, URLs or clients.
- **The host service tokens are short-lived per start.** The host token store
  revokes and recreates the internal `storyforge-host` producer and the
  `host-reader`, `host-exporter` and `host-admin` role tokens when the host
  starts. Tokens are stored as SHA-256 hashes in `audit.db`.
- **The audit listener is loopback only by default.** It binds
  `IPAddress.Loopback` on an OS-chosen port, rejects a non-loopback `Host`
  header (400) and rejects any browser `Origin` header (403). There is no CORS
  and no unauthenticated submission route. Only `/v1/health` is unauthenticated.
- **Remote topology.** Remote browser/native clients already work because they
  talk to the host API over Network TLS; the host remains the producer. A remote
  Python runtime can use the authenticated HTTPS audit listener described
  above; the TLS URL must match the configured Host authority and port, and the
  listener refuses browser Origin headers and unauthenticated submissions. The
  listener still runs in the host process and shares its OS account; a separate
  audit process/account remains deferred.

### Process split trade-offs

The initial component is isolated by interface, database, port, token store and
authorization rather than by an OS process. This keeps a single-host install
simple, avoids a second runtime and avoids a network dependency for host
producers while preserving the logical boundary.

| Concern | Same process, isolated component (chosen) | Separate audit process (future) |
|---|---|---|
| Failure isolation | A host crash stops audit writes too; audit failure is still detected and enforced by preflight. | An audit process survives a host restart; needs its own service manager, TLS and token provisioning. |
| Tamper resistance | Same OS account can modify the file or process; hash chain, triggers, restricted permissions and backups detect or raise the cost of tampering. | A separate OS account or machine can hold the database and key, giving stronger separation from a compromised host. |
| Deployment | No extra install or port; loopback listener starts with `web`. | Extra process, upgrade, health check, discovery and backup steps. |
| Remote Python runtime | Loopback by default; optional authenticated HTTPS listener in Network mode. | Natural place to move the authenticated TLS endpoint into a separate OS process/account. |
| Operations | `StoryForge.App audit ...` commands operate on the same data directory. | Commands need a service client or local administrative socket. |

`audit.db`, `/v1/*` and the producer/consumer contract do not depend on the
workflow domain, so moving the service to its own process later should not
change event producers or the query/export API.

### Tamper resistance boundaries

A separate SQLite database is not by itself tamper-proof. The implementation
combines:

- append-only SQLite triggers that reject ordinary `UPDATE` and `DELETE`
  (deletion is allowed only inside the controlled retention transaction);
- SHA-256 hash chaining over every stored field with the previous hash,
  including a genesis hash and a retention anchor for the surviving prefix;
- integrity verification over the whole chain (`GET /v1/integrity`,
  `GET /api/audit/integrity` and `StoryForge.App audit verify`);
- owner-only permissions on `audit.db`, token files and discovery file;
- separate producer/reader/exporter/admin tokens and separate host audit
  scopes, so ordinary application admin does not grant audit access;
- auditing of audit reads, queries, exports, integrity checks, retention and
  service authentication failures;
- a head checkpoint (`head_sequence`, `head_hash`) updated in the same
  transaction as every append and checked during verification, so deletion of
  the newest events is detected even when the surviving chain is valid;
- backups that are verified before restore and after restore, with anchor
  movement and sidecar cleanup; backup and restore refuse the live database as
  their destination, and backup writes through a temporary file before replacing
  the old backup.

An operator with filesystem and process control can still stop the service,
alter code or replace a backup. The risk register in §6 records that residual
risk and the recommended operational controls (separate backup destination,
external integrity checkpoints, separate OS account in a future split).

## 2. Versioned event contract (`storyforge.audit/v1`)

The machine-readable producer schema is
[`schemas/audit-event.schema.json`](../../schemas/audit-event.schema.json).
C# defines the wire contract in `Audit/AuditContract.cs`; Python builds it in
`src/inference/audit.py`.

### Submitted event

CamelCase JSON. Unknown fields are rejected by the C# service. Required fields:

| Field | Type / limit | Meaning |
|---|---|---|
| `schemaVersion` | integer, must be `1` | Contract version. A different version is refused (`unsupported_schema_version`). |
| `eventId` | optional string, max 64, `[A-Za-z0-9_.:-]+` | Producer idempotency key. When omitted the service generates `aud_<32 hex>`. |
| `eventType` | dotted lowercase code, max 100 | Stable event name, e.g. `project.created`, `auth.login`. |
| `category` | closed list | `authentication`, `authorization`, `data_access`, `projects`, `workflows`, `agents`, `credentials`, `deployment`, `administration`, `system`, `operations`, `reporting`, `calendar`. |
| `occurredAt` | ISO 8601 timestamp | Producer time. Required; more than five minutes in the future is refused. |
| `outcome` | closed list | `success`, `failure`, `denied`, `error`. |
| `severity` | closed list | `info`, `warning`, `critical`. |
| `actor` | object | `type` (`human`, `agent`, `service`, `system`, `anonymous`), `name` (required), optional `id`. |
| `delegation` | optional array, max 8 | Initiating identities, for example an agent action traced back to a human, workflow or service. |
| `target` | optional object | `type` (required) and optional `id`: project, run, workflow, credential reference, device, configuration item, audit events. |
| `action` | string, max 100 | What happened, e.g. `create`, `login`, `revoke`, `export`. |
| `reason` | optional string, max 200 | Safe reason or business purpose, never a secret or payload. |
| `metadata` | optional JSON object | Safe before/after or contextual fields only. Redacted and strictly bounded (see below). |
| `source` | object | `service` required and must equal the producer identity bound to the token (`storyforge-host` or `workflow-runtime`); optional `host` (max 200), `client`, `sessionId`, `requestId`, `correlationId`, `remoteAddress` (max 128 each). |

The service adds `sequence` (monotonic), `recordedAt` (service clock),
`previousHash` and `hash`. Stored responses return those fields with the
normalized event. `recordedAt` is authoritative for ordering and retention;
`occurredAt` is kept for producer clock context and is not trusted as the
ordering key.

### Validation, redaction and data minimisation

- Event metadata must be a JSON object and is normalized deterministically:
  object keys sorted, at most 8192 serialized bytes, depth 4, 128 values,
  32 keys per object, 32 array items, 1024 characters per string. Violations
  return 400 `invalid_metadata`.
- Keys that look like `password`, `passphrase`, `secret`, `token`,
  `authorization`, `cookie`, `privateKey`, `credential(s)`, `apiKey`, `prompt`,
  `content` or `body` are replaced with `[REDACTED]` by the service, including
  nested keys.
- Producers do not put passwords, API keys, bearer tokens, private keys,
  prompts, generated content, full request/response bodies or local filesystem
  paths in `metadata`. The host provider/worker events record identifiers,
  counts and status only; Python step execution records no inputs, prompt,
  configuration or output content.
- Text fields (`eventType`, `category`, `action`, `actor`, `target`, `source`)
  are length-bounded and pattern-checked where applicable; malformed payloads
  are refused rather than stored.

### Idempotency, ordering and clock handling

- `eventId` is unique. Re-submitting the same normalized event returns the
  existing record (HTTP 200) and does not append; reusing an id with different
  content returns 409 `event_id_conflict`.
- The store holds a single writer lock and assigns `sequence` inside a SQLite
  transaction, so one audit service instance has a total order. Distributed
  writers are expected to submit to the same audit service; `source.requestId`
  and `correlationId` correlate events across services.
- `occurredAt` accepts small clock skew (up to five minutes ahead); `recordedAt`
  is the service clock. Retention and time filters use `recordedAt`.
- Host mandatory events are recorded before a success response, in the audit
  database or in the durable host outbox when the store fails after a mutation.
  Python mandatory events are preflighted and submitted synchronously;
  best-effort events use a bounded queue.

### Compatibility and versioning

`storyforge.audit/v1` is the initial contract. Additive optional fields may be
introduced without changing `schemaVersion`; a breaking change requires a new
schema version and contract identifier, with the service rejecting unknown
versions rather than guessing. `GET /v1/health` reports `contract` and
`schemaVersion` so a producer can verify compatibility. The current service
accepts only schema version 1.

## 3. API, identities and authorization

### Audit service API (`/v1` on the isolated loopback listener by default; optional HTTPS remote listener)

| Method and path | Allowed roles | Purpose |
|---|---|---|
| `GET /v1/health` | public (loopback Host, no Origin) | Liveness, service name, contract and schema version. |
| `POST /v1/events/preflight` | `producer`, `admin` | Validate the bearer token, producer binding, store availability and event shape without appending. 204 valid; 400/401/403/503 otherwise. |
| `POST /v1/events` | `producer`, `admin` | Submit one event. 201 new, 200 duplicate; 400 validation, 401/403 auth, 409 id conflict, 503 store unavailable. |
| `GET /v1/events` | `reader`, `exporter`, `admin` | Query with `eventType`, `category`, `actorId`, `actorName`, `targetType`, `targetId`, `outcome`, `from`, `to`, `after`, `limit` (1..200, default 50). Returns `items`, `nextCursor`, `count`. |
| `GET /v1/events/{eventId}` | `reader`, `exporter`, `admin` | Read one event. |
| `GET /v1/export` | `exporter`, `admin` | Export matching events as NDJSON (`application/x-ndjson`), limit default/max 10000. |
| `GET /v1/integrity` | `reader`, `exporter`, `admin` | Verify the chain and anchor. |
| `POST /v1/retention/purge` | `admin` | Delete events recorded before a past UTC cutoff as one oldest prefix, move the anchor and append `audit.retention.purged`. |

The service token roles are `producer`, `reader`, `exporter` and `admin`; an
`admin` token satisfies every role. Tokens are random secrets stored only as
hashes, compared in constant time. Authentication failures are recorded as
`audit.service.auth` with outcome `denied` and actor `anonymous`; the failure
answer is still returned if that record fails. `admin` is not implicit from a
token's name or any host scope.

### Host audit API (`/api/audit` on the normal host listener)

| Method and path | Host scope | Purpose |
|---|---|---|
| `GET /api/audit/events` | `audit-read` | Query (same filters; limit 1..200, default 50). |
| `GET /api/audit/events/{eventId}` | `audit-read` | Read one event. |
| `GET /api/audit/export` | `audit-export` | Export NDJSON (limit default/max 10000). |
| `GET /api/audit/integrity` | `audit-read` | Verify integrity. |
| `POST /api/audit/retention/purge` | `audit-admin` | Controlled prefix retention. |

Host scopes:

- `audit-read`: read the audit trail and verify integrity.
- `audit-export`: export audit data; also satisfies `audit-read`.
- `audit-admin`: retention and all audit operations; also satisfies
  `audit-read` and `audit-export`.

These scopes are separate from ordinary application scopes. In Network mode the
ordinary `admin` scope does **not** imply any audit scope. The owner login
session and LocalOwner mode have all scopes (including the audit scopes); a
paired device or bearer token must be granted an audit scope explicitly. Token
creation and pairing accept the audit scopes only when explicitly requested.

The checked-in application contract (`/openapi.app.json`) publishes these audit
routes with their schemas and error responses for browser and native clients.
Audit access is itself audited: `audit.query`, `audit.read`, `audit.export`,
`audit.integrity.verified` and `audit.retention.purged` events carry the actor,
source request/correlation id and safe filter/count metadata. For audit API
access events and retention, the actor is the authenticated service token
identity (`type=service`, token id and token name); client-supplied
`X-Audit-Actor*` or session headers are ignored, and only standard request and
correlation headers plus the socket remote address are read. Failed host
authentication/authorization requests produce `auth.request.denied` or
`authorization.request.denied`; Python scope failures produce `auth.api.denied`.

## 4. Event coverage matrix

Status values: **mandatory** means the operation preflights the audit service and
records the event before success, in the audit database or (for a host store
failure after a mutation) the durable host outbox; the operation is refused
with 503 when audit cannot be reached and no durable outbox write succeeds;
**optional**
means best effort and never blocks/fails the operation; **deferred** means the
capability is not present yet or explicitly left for a follow-up.

### Authentication and authorization

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| `auth.setup` | host auth | mandatory | Owner setup; also `auth.login` failure uses failure outcome. |
| `auth.login` | host auth | mandatory | Success and failure; lockout attempts are logged as failures. |
| `auth.logout` | host auth | optional | Session end. |
| `auth.password.changed` | host auth | mandatory | Owner password change. |
| `auth.owner.reset` | host CLI | optional | Local recovery CLI (runs before the audit service starts). |
| `auth.token.created`, `auth.token.revoked` | host auth | mandatory | API bearer token lifecycle. |
| `auth.pairing_code.created`, `auth.pairing.confirmed`, `auth.device.revoked` | host auth | mandatory | Device pairing lifecycle; device revoke audited. |
| `oauth.login.failed` | host OAuth | mandatory | Failed login on `/oauth/login`; no password, raw token or authorization code is recorded. |
| `oauth.authorization.approved`, `oauth.authorization.denied` | host OAuth | mandatory | Consent approved or refused, plus pre-consent refusals for scope, CSRF, organization change or session scope; client id and, where recorded, organization id and scopes. |
| `oauth.token.issued`, `oauth.token.revoked`, `oauth.token.denied` | host OAuth | mandatory | Authorization-code exchange, token issue or revocation and failed exchange; client id, organization id, scopes or token id only, never the raw token. |
| `auth.request.denied` | host gate | optional | Missing/invalid host session or bearer token. |
| `rate_limit.exceeded` | host API gate | optional | Written after the configured number of sustained rejections in one window; policy, limit, window, retry delay, rejection count, method, route group and principal kind only. No token, body, query string, raw address or forwarded header. |
| `authorization.request.denied` | host gate | optional | Valid identity without the required host scope. |
| `auth.api.denied` | Python auth dependency | optional | Missing token (authentication) or insufficient key scope (authorization). |
| `audit.service.auth` | audit service | optional | Audit API token missing/invalid/insufficient role. |
| Session expiry/refresh events | host auth | deferred | Sessions are checked on each request; there is no refresh event. |
| Organization, role, project membership and service identity changes | host RBAC | mandatory | Organization create/update, member add/remove/role change, user create, ownership transfer, service identity create/update/revoke/token rotate/role change, and project member/service identity role updates; safe identifiers, names, login names, roles, scopes, token ids/prefixes and expiry only, with no password, raw token or secret. |

### Data access and export

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| `artifact.content.read` | host artifacts | mandatory | Reading stored artifact bytes; target is the artifact/version, not content. |
| `audit.query`, `audit.read`, `audit.export`, `audit.integrity.verified` | host audit API and audit service | optional | Reading audit data itself; query/export filter metadata and counts only. |
| `audit.retention.purged` | audit store | mandatory | Written in the same transaction as retention deletion. |
| `mcp.request` | host `/mcp` endpoint | mandatory | Every `/mcp` request, including authentication failures and protocol or limit denials; protocol version, status, client id, organization id, MCP method/name and reason. No token, prompt or request body. |
| `artifact.review.decided` | host artifacts | mandatory | Approve or reject decision; artifact id/version and decision only, never the comment text. |
| `artifact.rating.recorded` | host artifacts | optional | Score, rating id and has-note flag only; never the note text. |
| `artifact.revision.requested`, `artifact.revision.accepted`, `artifact.revision.rejected`, `artifact.revision.rolled_back` | host artifacts | mandatory | Revision id, project/artifact ids, source/result version, status, active version and has-instruction/has-note flags; never the instruction or note text. |
| `project.file.uploaded`, `project.file.downloaded` | host uploads | mandatory | Project id, artifact id, content type and byte size; never file content or the original name. |
| `project.export.created`, `project.export.downloaded` | host exports | mandatory | Project/export ids, media type and size; never the exported file content or filesystem path. |
| `qa.report.created` | host QA | mandatory | Project id, report id and summary counts; never artifact content or blocker messages. |
| `qa.report.read`, `qa.gate.evaluated` | host QA | optional | Project id, report/blocker counts and gate ready flag; never report content. |
| `qa.judgment.recorded`, `qa.calibration.recorded`, `qa.review.recorded` | host QA | mandatory | Project id, record id, model or numeric calibration value, human decision and has-note flag; never judgment text, review note or prompt. |
| Direct provider model calls / generated content access | Python runtime | deferred | Prompt and generated content are deliberately not recorded; provider admin and lifecycle actions are covered below, while individual generation calls remain visible through `workflow.step.executed` summaries. Owner: runtime/provider follow-up (#975). |

### Reporting

The `reporting` category is an additive closed-category extension of
`storyforge.audit/v1`; existing categories and schema version 1 are unchanged.
The reporting audit contract validates events before storage and rejects
unknown keys, free text, document bytes, row values, sensitive parameters,
prompts, filesystem paths, secrets and signed URLs.

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| `report.definition.published`, `report.template.published` | host Reporting | mandatory | Organization id, optional project id, report/template key and version, changed field names and outcome. |
| `report.definition.archived`, `report.template.archived` | host Reporting | mandatory | Organization id, optional project id, key, version and outcome. |
| `report.generation.requested`, `report.generated`, `report.generation.failed`, `report.generation.cancelled` | host Reporting | mandatory | Generation id, organization/project scope, report and template versions, format, renderer id/version, source reference tokens, snapshot/output SHA-256, row count, byte count, truncation flag, warning/error/reason codes and outcome. Never snapshot content, row values or document bytes. |
| `report.document.read`, `report.document.downloaded` | host Reporting document routes | mandatory | Organization id, project or organization scope, report key/version, artifact id/version and byte count. Never document bytes or a filesystem path. Until the Reporting generation routes carry report metadata, the R3 organization document read boundary records the existing `artifact.content.read` event with the organization id instead. |

### Calendar

The `calendar` category is an additive closed-category extension of
`storyforge.audit/v1`; existing categories, the Operations `calendar.changed`
event and schema version 1 are unchanged. The calendar audit contract validates
events before storage and rejects unknown keys, titles, descriptions, locations,
meeting URLs, attendee identities or emails, prompts, external account labels,
feed URLs or tokens, OAuth values, ICS bodies, filesystem paths, secrets and
free text. Change types, reason codes, changed field names and resolved field names
are closed allowlists rather than free tokens. Mandatory calendar mutations fail
closed when audit is unavailable; worker-authored sync events use a mandatory
background recorder.

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| `calendar.event.created` | host calendar | mandatory | Organization id, event/calendar ids, scope and version; optional recurrence, visibility, participant and reminder flags. |
| `calendar.event.updated` | host calendar | mandatory | Event/calendar ids, change type, changed field names, version; optional occurrence id. |
| `calendar.event.cancelled` | host calendar | mandatory | Event/calendar ids, version; optional occurrence id and reason code. |
| `calendar.feed.created` | host calendar | mandatory | Organization id, feed/calendar ids, scope, publisher id and field count; never the URL or token. |
| `calendar.feed.changed` | host calendar | mandatory | Feed id, changed field names and version; optional rotated flag. |
| `calendar.feed.rotated` | host calendar | mandatory | Feed/calendar ids and token version; never old or new tokens. |
| `calendar.feed.revoked` | host calendar | mandatory | Feed id; optional reason code. |
| `calendar.connection.connected` | host calendar | mandatory | Connection id, provider, owner type and scope count; no email, token, code or vault value. |
| `calendar.connection.changed` | host calendar | mandatory | Connection id, changed field names, approved status and version; optional binding/calendar ids. |
| `calendar.connection.disconnected` | host calendar | mandatory | Connection id, provider and remote-revoke-attempted flag; optional reason code. |
| `calendar.sync.conflict_detected` | host calendar worker | mandatory | Conflict, connection, binding and event ids, field count and local version; no values. |
| `calendar.sync.conflict_resolved` | host calendar | mandatory | Conflict/event ids, resolution (`local` or `external`) and resolved field names; human actor only, no values. |
| `calendar.sync.disabled` | host calendar worker | mandatory | Connection/binding ids and reason code; optional event id. |

### Projects, workflows and agents

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| `project.created`, `project.updated`, `project.archived`, `project.restored` | host projects | mandatory | Safe name/description/status changes only; no file content. |
| `run.started`, `run.retried`, `run.step.retried`, `run.resumed`, `run.cancelled`, `run.decision.recorded` | host run endpoints | mandatory | Run start/retry/resume/cancel and human approval decisions. |
| `workflow.step.executed` | Python runtime | optional | Step execution summary; no prompt, inputs, configuration or output. |
| `config.updated` | Python admin | mandatory | Runtime configuration change; changed setting paths, no secrets. |
| `batch.created`, `batch.canceled` | host batches | mandatory | Batch id, project/workflow ids, version, run count and status; each child still records `run.started`. |
| `workflow.package.validated` | host workflow API | optional | Scope, valid flag, workflow id/version and diagnostic count only; no package content or absolute paths. |
| Workflow package install/uninstall | host filesystem / CLI | deferred | Packages are files read at startup/run time; there is no install or uninstall command to audit. Validation is covered by `workflow.package.validated`. Owner: future package-management issue. |
| `agent.created`, `agent.updated`, `agent.instructions.updated`, `agent.roles.updated`, `agent.token.rotated`, `agent.disabled`, `agent.enabled`, `agent.revoked` | host agents | mandatory | Lifecycle events from `AgentService`; safe agent/org/service identity ids, name, description, roles, instruction revision and SHA-256, token id/prefix/scopes/expiry only. Never instruction text or a raw token. |
| Agent invocation and delegation | host runs and batches | mandatory | Agent-token requests get actor type `agent` with the agent id; `run.started` and `batch.created` record `executingAgentId`, `executingAgentName`, instruction revision/SHA-256, `executingServiceIdentityId` and `initiatedByUserId`. The audit contract keeps `delegation` for explicit human-in-the-loop chains; agent-token runs have no separate human initiator, so the creator/owner id is recorded as metadata rather than claimed as a per-run human delegation. |

### Credentials, integrations and deployment configuration

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| `api_key.created`, `api_key.revoked` | Python admin | mandatory | Runtime API key lifecycle (host management proxy uses these runtime routes). |
| `integration.verified`, `integration.credential.updated` | Python admin | mandatory | Provider/integration verification (success and failure attempts) and write-only credential set/remove. |
| `connection.verified`, `connection.credential.updated` | Python admin | mandatory | User connection verification and vault credential set/remove. |
| `settings.updated` | host settings | mandatory | Security mode, host, port before/after and changed field list; secrets and paths absent. |
| `security.certificate.generated`, `security.certificate.imported` | host TLS settings | mandatory | Certificate subject, issuer, fingerprint and restart flag; no private key or PEM. |
| `connection.created`, `connection.updated`, `connection.disabled` | host connections | mandatory | Connection id, service kind, status, `secretSet` and changed-field flags; never label/account values or secrets. |
| `connection.credential.updated` | host connections and Python admin | mandatory | Host records connection id, `apiKeySet` and whether the key was cleared; Python records its vault credential update. Never the key. |
| `connection.verified` | host connections and Python admin | mandatory | Host records connection id, service kind, pass flag and status code; Python records its own verification event. Never response bodies or credentials. |
| `project.connection.granted`, `project.connection.revoked` | host connections | mandatory | Project id, connection id, service kind, granted operations, default flag and connection status; never connection metadata labels or secrets. |
| `provider.verified`, `provider.credential.updated`, `provider.updated` | host provider settings | mandatory | Provider id, verification status/latency, enable/verified flags, credential-set/cleared flag and changed-field flags; never endpoint credentials or API keys. |
| `provider.model.loaded`, `provider.model.unloaded` | host provider settings | mandatory | Provider id, model id and resulting state only. |
| Provider model health/list reads | host provider settings / Python | not audited | High-volume operational reads are intentionally not security events; admin mutations above are audited. |
| `service.started`, `service.stopped` | host and Python runtime | optional | Best-effort lifecycle records with actor `system`/service, target `service`, and only the runtime mode/service name. Host startup/shutdown hooks call `AuditEndpointSupport.RecordServiceLifecycle`; Python emits through its bounded audit queue. |

### Administration and system

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| Retention purge (`audit.retention.purged`) | audit store / CLI | mandatory | Actor and cutoff/count metadata; retention is a privileged operation. |
| Audit verify/backup/restore | host CLI | optional | CLI commands are local operator actions and report results; backup and restore verify integrity. |
| `host.backup.created` | host backup | mandatory | Backup id and size only; never an absolute path or backup content. |
| `diagnostics.bundle.created`, `diagnostics.bundle.read` | host diagnostics | mandatory | Bundle id and size only; never log lines, filesystem paths or bundle content. |
| `auth.owner.reset` | host CLI | optional | Local recovery CLI runs before the audit service starts; the event goes to `auth.log` and to the audit trail when an audit writer is attached. See the written limitation in §9. |
| Department/employee directory changes | — | not audited | There is no separate department or employee directory; organization, member, role, invitation and service-identity administration are covered above. |

## 5. Failure policy, delivery and resilience

### Mandatory vs optional

**Host:** security-sensitive host mutations preflight the audit service with a
lightweight `IsAvailable()` check before changing state. Mandatory events are
recorded synchronously after the operation succeeds, in the audit store or
durable outbox. If the preflight fails, the
host returns HTTP 503 with `The audit store is not available; the
security-sensitive operation was refused.` and does not perform the mutation.
If the synchronous write fails because the audit store is temporarily
unavailable, the host validates and redacts the event with the same rules as the
store, then writes it to a durable owner-only spool
(`<data>/audit-outbox.ndjson`) with the same event id. The host replays the
spool on startup and after a later successful write, so the event is not lost
and idempotency prevents duplicates; malformed or invalid spool lines are
quarantined in `audit-outbox.ndjson.invalid` instead of blocking startup. If the
spool cannot be written, the endpoint
compensates before returning 503 where supported: owner setup removes the new
owner and restores the pending setup token, login/pairing/device revocations
restore their session or token state, password change restores the previous hash
and active sessions, API token and pairing-code creation are deleted, host
settings and TLS certificate files are restored from a snapshot, and project
create/update/archive/restore restores or deletes the project record. Mandatory
host operations include owner setup, login, password change, device revocation,
token creation/revocation, pairing code creation and pair confirmation, project
create/update/archive/restore, upload and download of project files, export
creation/download, artifact content read, review/rating/revision decisions, QA
report/judgment/calibration/review mutations, batch create/cancel, run
start/retry/step retry/resume/cancel/decision, connection and project-grant
mutations, provider verification/configuration/credential and model
load/unload mutations, host backup and diagnostics bundle actions, host settings
update and certificate generate/import. Mandatory host mutations added in this
release use the same preflight, synchronous write and durable spool as run
lifecycle mutations and do not have a separate compensating rollback; the
request fails closed with 503 when audit preflight is unavailable. Optional
host events include ratings, QA reads/gate evaluation, workflow validation,
service lifecycle records and sustained `rate_limit.exceeded` events; they use
the best-effort path and never block the operation.

**Python:** when `INFERENCE_AUDIT_SERVICE_URL` and
`INFERENCE_AUDIT_SERVICE_TOKEN` are configured, mandatory admin mutations
preflight `POST /v1/events/preflight` with the bearer token and a draft event,
then submit the event synchronously with retries. The authenticated preflight
validates the token role, producer binding, store availability and normalized
event shape without appending. A failed preflight, or a mandatory submission
that still fails after the mutation, raises `AuditUnavailableError` (HTTP 503,
`audit_unavailable`). For mandatory routes with a persisted mutation, a failed
mandatory event write rolls the mutation back before returning 503: runtime
config and any verification records cleared by the update are restored, a newly
created API key is discarded, a revoked API key is un-revoked, integration
verification and its previous record are restored or cleared, and integration
and connection vault credentials are restored to the previous value. Failed
integration verification attempts still record `integration.verified` with a
failure outcome; connection verification records its mandatory event before
writing any diagnostic occurrence. Mandatory
Python operations are runtime config update, integration verify, integration
credential update, connection credential update, connection verify, API key
create and API key revoke. If neither audit variable is set, the runtime runs
un-audited for legacy loopback tests and deployments; setting both is required
to enable enforcement, and setting only one is a startup configuration error.
The two settings are infrastructure-only and are excluded from the runtime
configuration document and published OpenAPI schema.

**Optional events** use best effort: host `RecordBestEffort` and Python's
bounded queue (limit 256) never block the user operation. Python retries a
failed HTTP attempt with short delays (0/0.05s for background, 0/0.05/0.2s for
mandatory) and stops retrying on 400/401/403/409. A full queue drops the
optional event with a warning diagnostic (`audit.queue-full`); a failed optional
delivery logs a warning (`audit.best-effort-failed`). Host best-effort failures
leave the primary result in place. The Python audit HTTP client refuses
redirects and verifies TLS with `INFERENCE_AUDIT_SERVICE_CA_FILE` when set, so
a failed remote TLS handshake follows the same optional-drop or mandatory-503
behavior as an unreachable audit service. Host general rate-limit audit events
use the same best-effort path. Host-proxied runtime admin routes send advisory
`X-StoryForge-Delegated-Actor` metadata; Python records it in the event
`delegation` while retaining the runtime service as the primary actor.

**Residual delivery window:** the separate audit database cannot share a
single atomic commit with `runs.db`/`app.db` or the Python vault. Python
mandatory routes use an authenticated preflight and compensate a failed
mandatory event write by rolling back the mutation, so an ordinary outage or
wrong token does not leave committed state behind. Host mandatory mutations use
an audit preflight before changing state and a synchronous write with durable
outbox spooling after success; if the process crashes or both the audit store
and outbox fail after a mutation, committed state can still diverge. Run
lifecycle mutations, uploads, exports, review/revision/QA mutations, batch
lifecycle, connection/grant changes, provider/model changes, backups and
diagnostics bundles therefore share the documented no-compensation window: the
request does not answer success and the failure is treated as an operational
fault. The risk register records this window and the follow-up (cross-store
transaction or write-ahead intent for multi-store operations). The host outbox
is tested for mandatory host events generally and the security-sensitive
compensated paths keep their separate rollback tests.

### Resource and injection limits

The audit API limits request bodies to 1 MiB, metadata to 8192 bytes after
normalization, strings to 1024 characters, nesting to depth 4 and counts as
listed in §2. Invalid JSON, unknown fields, unsupported schema versions, bad
categories/outcomes/severities/actor types, future timestamps, invalid event
ids and source-service spoofing (a producer token submitting another
`source.service`) are refused. `Host` and `Origin` checks protect both the
loopback listener and the optional remote TLS listener from DNS rebinding and
browser cross-origin requests. The remote listener accepts only its configured
Host authority; the Python client refuses redirects. Producer tokens cannot
read, export or purge; reader tokens cannot submit, export or purge.

### Ordering and backpressure

The SQLite writer lock gives a total sequence order for this service instance.
The Python queue is bounded; when the audit service is slow, optional events are
dropped rather than growing memory without limit, while mandatory operations
wait for a bounded retry and then fail with 503. The host has a durable outbox
only for mandatory events whose synchronous store write fails transiently; there
is no durable spool for optional events or for the Python runtime, and dropped
optional events are not replayed. A producer that must not lose an event marks
it mandatory and uses synchronous submission.

## 6. Threat model and risk register

| Threat | Mitigation in this release | Residual risk / follow-up |
|---|---|---|
| Unauthorized audit API access or token theft | Loopback listener by default; optional Network TLS listener with host certificate, configured Host allowlist, Origin rejection and producer token; hashed per-role service tokens recreated per host start, failed-auth events, separate audit-scope checks on the host API. | A process running as the same OS user can read the runtime token file; use OS file permissions and a separate audit OS account/process for stronger isolation. The optional remote listener shares the host process and OS account. |
| Privileged misuse (ordinary admin reads or deletes audit data) | Ordinary `admin` does not imply audit scopes in Network mode; `audit-read`, `audit-export` and `audit-admin` are explicit; retention requires `audit-admin`; all audit access and retention are audited. | Owner/LocalOwner has all scopes by design; there is no second-person approval for retention. |
| Tampering or deletion of historical events | Append-only SQLite triggers, hash chain, anchor, head checkpoint updated in each append transaction, owner-only file permissions, integrity verification endpoint/CLI, audited integrity checks. | Someone with filesystem write access can alter rows, triggers and the head checkpoint together; verification detects ordinary changes and tail deletion but cannot prove against an attacker who rewrites the whole chain and checkpoint. Keep external checkpoints/backups and use a separate OS account in a future split. |
| Event forgery or spoofed actors | Clients cannot submit directly; host authenticates callers and stamps actor/source; Python uses a service token bound to `workflow-runtime`; source-service mismatch is refused; future timestamps are refused. | A compromised host or runtime process with its token can submit events as that service; protect process integrity and rotate tokens. |
| Repudiation | Server-side actor/source identity, correlation ids, hash chain, idempotency by event id, audit access events; host-proxied Python admin events carry the authenticated caller in `delegation` while the service principal remains the actor. | Delegation is an advisory metadata header trusted from the holder of the runtime admin key; a compromised admin key can omit or forge the delegated name. The primary service actor and transport TLS still bind the submission. |
| Credential, prompt or content leakage into audit data | Sensitive metadata keys redacted by the service; bounded metadata; producers exclude prompts/content/inputs/configuration; tests check no prompt/content or key material is stored. | Free-form `reason`/`action` strings are caller-controlled within length limits; producers must not place secrets there, and review is needed when adding new events. |
| Service compromise leading to denial of service | 1 MiB body cap, metadata limits, loopback by default and optional authenticated TLS listener, SQLite busy timeout and single writer. | A local attacker or a compromised producer token can fill the audit database or take the listener down; mandatory operations then fail closed and optional events drop with warnings. Keep the remote audit port restricted to the runtime host and add disk quotas/retention monitoring in operations. |
| Loss or corruption of audit data | Dedicated backup/restore commands, SQLite backup API, verify backup before restore and verify restored chain, sidecar cleanup, retention anchor; encrypted full-instance backups include `audit.db`. | Standalone `audit backup` files are not encrypted and are only as protected as their destination; operators must protect the backup and store an off-host copy. |
| Clock differences across machines | `occurredAt` limited to five minutes future skew; `recordedAt` and retention use the authoritative audit service clock. | A producer with a badly wrong past clock can make its `occurredAt` misleading; investigate with `recordedAt` and correlation ids. |
| Audit storage unavailable | Host preflight fails security-sensitive operations with 503; when the store fails after a mutation, the event is written to an owner-only durable outbox and replayed, with compensating rollback for auth/settings/TLS/projects if the spool itself fails; Python authenticated preflight and failed-write rollback refuse sensitive operations with 503; optional events degrade with warnings. | The residual crash/rollback/spool window and host workflow-run lifecycle window described in §5; no cross-store transaction. |
| Audit DB treated as tamper-proof by operators | Documentation states the limits; integrity evidence and backup verification are explicit; risk register names privileged operators. | Operators must not grant audit scope casually or treat the database as a legal compliance guarantee. |

## 7. Retention, backup, restore and integrity operations

All commands use the host data directory (`--data`, default `data`):

```bash
StoryForge.App audit verify --data data [--json]
StoryForge.App audit backup --to backups/audit-<date>.db --data data [--json]
StoryForge.App audit restore backups/audit-<date>.db --data data [--force] [--json]
StoryForge.App audit purge --before 2026-01-01T00:00:00Z --data data [--json]
```

- **Verify:** checks the anchor, sequence continuity, every stored field, each
  hash link over the surviving events and the head checkpoint. Exit 0 valid, 1
  invalid, 3 usage or unavailable/corrupt store.
- **Backup:** verifies the live database first, copies it with SQLite's
  backup API through a temporary file and replaces the destination only after
  the copy succeeds, refuses the live database path as the destination,
  restricts file permissions, then verifies the copy. The backup is a standalone
  SQLite database.
- **Restore:** verifies the backup before writing, refuses the backup path as
  the destination, refuses an existing destination unless `--force`, replaces
  the destination and removes stale WAL sidecars, restricts permissions, then
  verifies the restored chain. On a verification failure the destination is
  removed and the command exits 3.
- **Retention purge:** requires a past UTC cutoff and deletes only the oldest
  prefix (`recorded_at < before`). It updates the anchor in the same transaction
  and appends a `audit.retention.purged` event with the deleted count, cutoff
  and last deleted sequence. The surviving chain still verifies from the new
  anchor. There is no automatic schedule; an operator runs `audit purge` or
  calls `POST /v1/retention/purge` (admin) / `POST /api/audit/retention/purge`
  (`audit-admin`) according to the retention policy.
- **Host backups:** `HostBackupService` (`POST /api/settings/backups`) backs up
  `runs.db`, `app.db`, `host-settings.json` and `projects/` only. It does not
  include `audit.db`, the runtime token/discovery files, `auth.log` or a pending
  `audit-outbox.ndjson`; use the dedicated `audit backup` command so the audit
  trail has its own retention and protection boundary. Project backups also
  exclude the audit database. Do not delete a pending outbox or its `.invalid`
  quarantine file before investigating it.
- **Integrity checks:** `GET /v1/integrity` (reader/exporter/admin),
  `GET /api/audit/integrity` (`audit-read`) and `audit verify` return
  `valid`, `eventsChecked`, `firstSequence`, `lastSequence`, `anchorSequence`,
  `anchorHash`, `failure` and `verifiedAt`. Each read/integrity call is recorded
  as an audit access event.
- **Operator guidance:** store audit backups separately from host backups, keep
  owner-only permissions, test restore periodically, protect/rotate service
  tokens through the host lifecycle, monitor `audit.store.unavailable` failures
  and `audit.best-effort-failed` warnings, and treat `audit.db` as sensitive
  security data. The database is not encrypted at rest by this service; use OS
  disk encryption or a protected volume when that is required.

## 8. Testing and validation

Automated coverage in this change:

- **Python** (`tests/unit/test_security_audit.py`): runtime configuration
  validation and OpenAPI exclusion; authenticated preflight, mandatory
  synchronous submission and retry/idempotency; unavailable audit service
  returns 503 for admin config and API-key mutations without committing state;
  failed mandatory event write rolls back config, invalidated verification
  records, API key create/revoke, integration verification and credentials;
  failed verification attempts are audited, including connection verification
  exceptions; best-effort queue and bounded drop; scope-denial event includes
  the actual key actor; redaction (no secret, prompt or content in emitted
  events); workflow step event does not carry inputs, configuration or output;
  optional runtime `service.started`/`service.stopped` events carry only the
  service name and no secrets.
- **.NET** (`dotnet/tests/StoryForge.Tests/AuditTests.cs`): append-only triggers,
  hash chaining, idempotency and conflict, tamper detection and tail-deletion
  detection via the head checkpoint, retention anchor and surviving chain,
  backup/restore verification, same-path refusal and refusal of tampered
  backups, audit server role matrix and preflight validation, strict rejection
  of unknown fields, metadata redaction, export limit enforcement, read
  endpoints returning 503 on store failure, access actor identity and
  spoofed-header rejection, loopback Host/Origin rejection, runtime token
  discovery and service binding, host audit scope separation (ordinary admin
  denied and cannot mint audit-scoped tokens or pairing codes), host
  producer events (projects, runs decision/settings/certificate), fail-closed
  503 when the audit store is unavailable, durable outbox spooling and replay,
  mandatory auth audit failure is not silent, `privateKey` and outbox
  redaction, outbox replay quarantine, spool-failure throw, project/security/TLS
  rollback helpers, host producer token rotation across restart, bounded long
  auth inputs, and CLI verify/backup/restore including corrupt-database and
  missing-database handling, plus 503 on a corrupt audit database.
- **Audit coverage tests** (`AuditCoverageTests.cs`, `ConnectionApiTests.cs`,
  `ProviderSettingsApiTests.cs`, `AgentRunAttributionTests.cs`): host endpoint
  events for uploads, exports, review/revision actions, QA report/review/
  calibration, workflow validation, connection/grant mutations, provider and
  model lifecycle, backup and diagnostics with safe metadata and no
  file/note/key content; fail-closed 503 checks when the audit store is
  unavailable; agent actor type/id mapping for agent-token requests and service
  lifecycle event helper. Batch lifecycle events use the same host audit path
  and are covered by the host API suites plus these checks.
- **Rate limit and remote runtime tests** (`HostRateLimitTests.cs`,
  `RemoteRuntimeTests.cs`, `RemoteRuntimeAcceptanceTests.cs`,
  `test_runtime_config_store.py`, `test_tls_binding.py`,
  `test_runtime_auth.py`, `test_config_redaction.py`):
  429 Problem Details and `Retry-After`; principal/socket keying and forwarded
  header refusal; restart-persistent hashed login/pairing state; safe
  `rate_limit.exceeded` metadata; TLS remote audit listener Host/Origin/token
  checks; separate inference/admin key enforcement and admin-route denial;
  delegated operator metadata; redirect refusal; all-interface warning; and an
  end-to-end remote runtime boundary test covering TLS, scoped keys, contract
  readiness, one signed step, capability verification and audit delivery.
- Existing host tests cover the surrounding authentication, settings, TLS,
  backup, diagnostics and network security behavior and continue to pass.

## 9. Deferred work and explicit limits

- Move the audit component to a separate process/OS account. The optional
  authenticated TLS endpoint for remote Python runtimes is implemented in the
  host process; process/account isolation remains deferred. Owner: future audit
  service split.
- Add cross-store write-ahead intent or transaction for mandatory host
  mutations outside the transient-failure outbox, including Python rollback
  windows and the host mutation families named in §5. Owner: platform
  reliability follow-up; the current guarantee is documented and tested.
- Direct provider model calls and generated content are not audited as a
  separate event because prompts and outputs must not enter audit data; provider
  admin lifecycle is covered and runtime step summaries remain optional. Owner:
  provider acceptance follow-up #975.
- Workflow package install/uninstall has no command to audit until package
  management exists; validation is covered by `workflow.package.validated`.
  Owner: future workflow package-management issue.
- `auth.owner.reset` runs in the local recovery CLI before the audit service is
  started. It remains an optional `auth.log` record and reaches the audit store
  only when a writer is attached; do not treat it as a tamper-evident audit
  event. Encrypted full-instance backups cover `audit.db`, but local recovery
  still does not turn this event into a tamper-evident audit record.
- Standalone `audit backup` files remain unencrypted; the encrypted
  full-instance backup includes `audit.db` and supports schedule/retention, and
  `audit purge` keeps the controlled retention path.
- Delegated operator metadata is advisory (`X-StoryForge-Delegated-Actor`) and
  cannot be independently verified by the runtime beyond the admin credential;
  do not treat it as a non-repudiation guarantee for the delegated name.
  Owner: future runtime identity federation design.
- Split the large `AuditStore` and `AuditServer` units into validation, chain
  storage, query, retention, backup/restore, HTTP host and token/discovery units,
  and remove the remaining repeated preflight/record blocks. Query parsing and
  filter metadata are shared through `AuditQueryParser` in this release. Owner:
  maintainability issue #990.
