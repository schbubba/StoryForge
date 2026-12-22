# Platform security audit service

**Status:** implemented for issue #760. The initial deployment runs the audit
service as an independently isolated component inside the .NET host process,
with its own loopback listener, its own `/v1` API, its own bearer tokens and a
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
    └── POST /v1/events       bearer producer token, source.service=workflow-runtime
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
- **The Python runtime is a separate process.** It submits over HTTP to the
  loopback audit listener with a producer token bound to the service name
  `workflow-runtime`. The host writes `data/audit-runtime-token.json` with the
  producer token-id and token, and `data/audit-service.json` with the API URL,
  contract name, schema version and token file name. Both are owner-only
  (`0600` on Unix) and contain no path outside the data directory. Reusing a
  valid existing runtime token keeps runtime submissions working across host
  restarts; a damaged token file is replaced.
- **The host service tokens are short-lived per start.** The host token store
  revokes and recreates the internal `storyforge-host` producer and the
  `host-reader`, `host-exporter` and `host-admin` role tokens when the host
  starts. Tokens are stored as SHA-256 hashes in `audit.db`.
- **The audit listener is loopback only.** It binds `IPAddress.Loopback` on an
  OS-chosen port, rejects a non-loopback `Host` header (400) and rejects any
  browser `Origin` header (403). There is no CORS and no unauthenticated
  submission route. Only `/v1/health` is unauthenticated.
- **Remote topology.** Remote browser/native clients already work because they
  talk to the host API over Network TLS; the host remains the producer. A remote
  Python runtime can be configured with an HTTPS audit URL and token
  (`INFERENCE_AUDIT_SERVICE_URL`, `INFERENCE_AUDIT_SERVICE_TOKEN`), and the
  Python configuration refuses plain HTTP unless the host is loopback. In this
  initial release the host's audit listener does not bind a LAN address, so a
  remote runtime needs the future audit process split (or an authenticated TLS
  gateway in front of the audit API) rather than direct exposure. Never expose
  the loopback listener or `audit-runtime-token.json` directly.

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
| Remote Python runtime | Host listener is loopback only. | Natural place to expose an authenticated TLS endpoint to remote runtimes. |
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
| `category` | closed list | `authentication`, `authorization`, `data_access`, `projects`, `workflows`, `agents`, `credentials`, `deployment`, `administration`, `system`, `operations`. |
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

### Audit service API (`/v1` on the isolated loopback listener)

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
| Artifact upload/export/download, project upload, batch download, QA report access | host | deferred | No audit hook yet; artifact content read is covered. |
| Direct provider model calls / generated content access | Python runtime | deferred | No content or prompt is stored; provider request metadata is not audited as a separate event. |

### Projects, workflows and agents

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| `project.created`, `project.updated`, `project.archived`, `project.restored` | host projects | mandatory | Safe name/description/status changes only; no file content. |
| `run.started`, `run.retried`, `run.step.retried`, `run.resumed`, `run.cancelled`, `run.decision.recorded` | host run endpoints | mandatory | Run start/retry/resume/cancel and human approval decisions. |
| `workflow.step.executed` | Python runtime | optional | Step execution summary; no prompt, inputs, configuration or output. |
| `config.updated` | Python admin | mandatory | Runtime configuration change; changed setting paths, no secrets. |
| Batch lifecycle, project file uploads, artifact revisions/QA review decisions | host | deferred | Individual run start events cover runs started through the run route; batch-level and review actions are a follow-up. |
| Workflow package install/uninstall and validation | host filesystem / CLI | deferred | Packages are files read at startup/run time; no install command exists. |
| Agent creation, assignment, invocation, delegation, capability changes | — | deferred | No agent capability exists yet; the contract already has `agent` actor type and `delegation` chain for this use. |

### Credentials, integrations and deployment configuration

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| `api_key.created`, `api_key.revoked` | Python admin | mandatory | Runtime API key lifecycle (host management proxy uses these runtime routes). |
| `integration.verified`, `integration.credential.updated` | Python admin | mandatory | Provider/integration verification (success and failure attempts) and write-only credential set/remove. |
| `connection.verified`, `connection.credential.updated` | Python admin | mandatory | User connection verification and vault credential set/remove. |
| `settings.updated` | host settings | mandatory | Security mode, host, port before/after and changed field list; secrets and paths absent. |
| `security.certificate.generated`, `security.certificate.imported` | host TLS settings | mandatory | Certificate subject, issuer, fingerprint and restart flag; no private key or PEM. |
| Host connection create/update/disable and project grant changes | host connections | deferred | No audit hook yet; runtime credential events cover credential changes. |
| Provider model load/unload, health/list operations | host provider settings / Python | deferred | Operational state changes and reads; no security audit event yet. |
| Python shutdown/startup and audit subsystem health | service | deferred | Health and integrity checks are available; explicit lifecycle events are a follow-up. |

### Administration and system

| Area / event type | Source | Status | Notes |
|---|---|---|---|
| Retention purge (`audit.retention.purged`) | audit store / CLI | mandatory | Actor and cutoff/count metadata; retention is a privileged operation. |
| Audit verify/backup/restore | host CLI | optional | CLI commands are local operator actions and report results; backup and restore verify integrity. |
| Host backup creation, diagnostics bundle creation, owner reset | host | deferred | Operational maintenance; owner reset currently maps to `auth.owner.reset` when available. |
| Department/employee directory changes | — | deferred | Organization, member, role and service-identity administration are covered above. |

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
create/update/archive/restore, run start/retry/step retry/resume/cancel/decision,
artifact content read, host settings update and certificate generate/import.
Run lifecycle mutations rely on the preflight, synchronous write and durable
spool, and do not have a separate compensating rollback.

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
leave the primary result in place.

**Residual delivery window:** the separate audit database cannot share a
single atomic commit with `runs.db`/`app.db` or the Python vault. Python
mandatory routes use an authenticated preflight and compensate a failed
mandatory event write by rolling back the mutation, so an ordinary outage or
wrong token does not leave committed state behind. A crash or rollback failure
between the mutation and the audit write or spool append can still diverge;
host run lifecycle mutations use the preflight, synchronous write and durable
spool but have no separate compensating rollback. In those cases the request
does not answer success and the failure is treated as an operational fault; the
risk register records this window and the follow-up (cross-store transaction or
write-ahead intent for multi-store operations).

### Resource and injection limits

The audit API limits request bodies to 1 MiB, metadata to 8192 bytes after
normalization, strings to 1024 characters, nesting to depth 4 and counts as
listed in §2. Invalid JSON, unknown fields, unsupported schema versions, bad
categories/outcomes/severities/actor types, future timestamps, invalid event
ids and source-service spoofing (a producer token submitting another
`source.service`) are refused. `Host` and `Origin` checks protect the loopback
listener from DNS rebinding and browser cross-origin requests. Producer tokens
cannot read, export or purge; reader tokens cannot submit, export or purge.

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
| Unauthorized audit API access or token theft | Loopback-only listener, loopback Host and no-Origin checks, hashed per-role service tokens recreated per host start, failed-auth events, separate audit-scope checks on the host API. | A process running as the same OS user can read the runtime token file; use OS file permissions and a separate audit OS account/process for stronger isolation. |
| Privileged misuse (ordinary admin reads or deletes audit data) | Ordinary `admin` does not imply audit scopes in Network mode; `audit-read`, `audit-export` and `audit-admin` are explicit; retention requires `audit-admin`; all audit access and retention are audited. | Owner/LocalOwner has all scopes by design; there is no second-person approval for retention. |
| Tampering or deletion of historical events | Append-only SQLite triggers, hash chain, anchor, head checkpoint updated in each append transaction, owner-only file permissions, integrity verification endpoint/CLI, audited integrity checks. | Someone with filesystem write access can alter rows, triggers and the head checkpoint together; verification detects ordinary changes and tail deletion but cannot prove against an attacker who rewrites the whole chain and checkpoint. Keep external checkpoints/backups and use a separate OS account in a future split. |
| Event forgery or spoofed actors | Clients cannot submit directly; host authenticates callers and stamps actor/source; Python uses a service token bound to `workflow-runtime`; source-service mismatch is refused; future timestamps are refused. | A compromised host or runtime process with its token can submit events as that service; protect process integrity and rotate tokens. |
| Repudiation | Server-side actor/source identity, correlation ids, hash chain, idempotency by event id, audit access events. | Host-proxied Python provider settings events identify the runtime service principal rather than the originating human; carry a delegated subject in a future contract revision. |
| Credential, prompt or content leakage into audit data | Sensitive metadata keys redacted by the service; bounded metadata; producers exclude prompts/content/inputs/configuration; tests check no prompt/content or key material is stored. | Free-form `reason`/`action` strings are caller-controlled within length limits; producers must not place secrets there, and review is needed when adding new events. |
| Service compromise leading to denial of service | 1 MiB body cap, metadata limits, loopback only, SQLite busy timeout and single writer. | A local attacker can fill the audit database or take the listener down; mandatory operations then fail closed and optional events drop with warnings. Add disk quotas/retention monitoring in operations. |
| Loss or corruption of audit data | Dedicated backup/restore commands, SQLite backup API, verify backup before restore and verify restored chain, sidecar cleanup, retention anchor. | Backups are not encrypted and are only as protected as their destination; operators must protect the backup and store an off-host copy. |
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
  events); workflow step event does not carry inputs, configuration or output.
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
- Existing host tests cover the surrounding authentication, settings, TLS,
  backup, diagnostics and network security behavior and continue to pass.

## 9. Deferred work

- Move the audit component to a separate process/OS account and optionally bind
  an authenticated TLS endpoint for remote Python runtimes.
- Add cross-store write-ahead intent or transaction for mandatory mutations
  outside the host's transient-failure outbox, including Python rollback windows
  and host workflow-run lifecycle mutations.
- Expand coverage to remaining deferred areas in §4: host connection/grant
  administration, artifact upload/export/link actions, batch lifecycle,
  artifact review/QA decisions, provider model lifecycle, explicit service
  lifecycle events and future department/employee and agent administration.
- Encrypt or externally checkpoint audit backups and add automatic retention
  scheduling configured by policy.
- Carry a delegated human subject through host-proxied Python runtime admin
  calls so the audit actor is the operator, not only the service principal.
- Split the large `AuditStore` and `AuditServer` units into validation, chain
  storage, query, retention, backup/restore, HTTP host and token/discovery units,
  and remove the remaining repeated preflight/record blocks. Query parsing and
  filter metadata are shared through `AuditQueryParser` in this release.
