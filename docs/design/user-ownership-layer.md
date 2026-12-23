# User-level ownership and resource layer

Status: accepted design. Phase 1 is implemented in issue #716: `users`,
`user_preferences`, the `user_local_owner` record, credential links and
`projects.owner_user_id`. Issue #708 implements a minimal connection and grant
subset. Issue #717 adds definition-declared connection `publicConfig`
validation and explicit user connection verification. Issue #715 adds step
service declarations, run-start connection resolution, per-attempt capability
tokens and runtime secret enforcement. Issue #719 adds project connection
defaults and default grant selection. Issue #718 adds the Settings UI for
connections, preferences and project grants. Issue #783 adds organizations,
membership roles, multi-user login and service identities; see
[`organization-rbac.md`](organization-rbac.md). The original design answers
issue #632.

Related research: [`protected-workflows.md`](protected-workflows.md) covers
actor permissions and privileged step access, and
[`provider-credentials.md`](provider-credentials.md) records the current
provider-credential decision: a runtime-owned managed vault with a deprecated
environment fallback.

## 1. Summary

StoryForge is local-first. Projects, runs and artifacts are project-scoped. The
first user layer linked each project and credential to one local user; issue
#783 adds organizations, membership roles, additional local users and service
identities. Provider credentials remain host-wide installation credentials
(managed vault entries or deprecated environment fallback), not named user
resources that a project can be granted, and one service cannot have two
accounts.

The recommendation adds a first-class **user layer** without becoming a
multi-tenant cloud service:

- Keep one local installation and one local user for the first phases.
- Add a durable `User` record that owns projects, preferences, service
  connections and credentials, and creates grants for their connections; each
  grant is held by the project.
- Separate ownership: the **installation** owns host settings, runtime
  configuration and host-default provider credentials; the platform owns the
  integration catalog and shared installation workflow packages; each
  **organization** owns its builder-published workflow packages and drafts
  under [workflow organization scoping](workflow-organization-scoping.md); the
  **user** owns identity, preferences, connections and credentials; each
  **project** owns runs and deliverables and receives only explicit, revocable
  grants for operations on a named connection.
- Treat sessions, devices and tokens as credentials acting for a user, not as
  users. A project never owns a credential.
- Keep secrets only in the Python runtime secret source, never in databases,
  project files or backups, run records, artifacts, logs or API responses.
  Provider credentials now use the runtime managed vault with a deprecated
  environment fallback; issue #708 applies the same managed vault to user
  connection secrets with no environment fallback.
- Add membership and sharing only with more than one local user; reserve the
  shape now without exposing it.

```text
Installation (host, runtime, host settings, host-default provider credentials)
  ├── integration catalog and shared installation workflow packages (platform-owned)
  └── User (identity, preferences, service connections, credentials)
        ├── Service connections (metadata; secret value lives in the runtime)
        └── Projects (ownerUserId; settings; project connection grants)
              ├── Runs -> Steps -> Approvals
              ├── Artifacts, versions, decisions, revisions and QA
              └── Uploads, exports and backups

Run step requirement (service kind + operation)
  -> project grant -> connectionId
  -> short-lived capability (run, step, project, connection, operation, expiry)
  -> runtime resolves the secret for connectionId
```

## 2. What exists today

### 2.1 Local owner, global scopes and display names

`StoryForge.App/Security/SecurityStore.cs` creates `users`, `user_preferences`,
`owners`, `sessions`, `api_tokens` and `pairing_codes` in `data/app.db`. The
host creates the `user_local_owner` user at startup. Each credential row has a
`user_id` linked to that user, and older rows are backfilled. Sessions and API
tokens still store scopes and an `actor` display string (owner, device or token
name). A pairing code stores scopes and `device_name`; the resulting device
session uses that name as `actor`.

`SecurityService.cs` defines `read`, `run`, `approve` and `admin`, plus separate
`audit-read`, `audit-export` and `audit-admin` scopes. Login sessions carry all
scopes; `admin` satisfies narrower ordinary scopes but not audit scopes, a device
defaults to `read` and `run`, and a token to `read`. `AuthEndpoints.cs` creates a
synthetic `local` identity for `user_local_owner` in `LocalOwner` mode; in
`Network` mode the gate authenticates a session or bearer token and stores
`AuthIdentity` in `context.Items`.

Scopes are global and narrow what a credential may do. Every request also
resolves one user id, and project routes check project ownership beside the
scope. In phase 1 the local owner owns every project, so single-user behavior is
unchanged. Issue #783 adds organization and project role assignments on top of
these narrowing scopes; see [`organization-rbac.md`](organization-rbac.md).

### 2.2 Projects have an owner and role-based members

`StoryForge.Conductor/Projects/ProjectStore.cs` creates `projects` in
`data/runs.db`. A project row has id, name, description, status, settings, root
directory, timestamps and `owner_user_id`. Older databases gain the column and
all existing projects, including the legacy `project_unfiled_runs` project, are
backfilled to `user_local_owner`. Pre-project runs are backfilled into
`project_unfiled_runs`.

`ProjectSettings.cs` allows version 1 with six safe keys (`version`,
`defaultProvider`, `defaultModel`, `requireApproval`, `reviewer`,
`retentionPolicy`) and refuses unknown, host-setting or credential-like values.
`ProjectEndpoints.cs` checks RBAC project permissions and project visibility. A
project in another organization, or one the principal cannot see, returns 404
and is absent from the project list. Project membership roles and ownership
transfer are implemented in issue #783; see
[`organization-rbac.md`](organization-rbac.md).

### 2.3 Work and deliverables are project-scoped

Runs, run steps, run events and approvals are keyed by `run_id` and belong to a
project through `runs.project_id`. Artifacts, lineage, revisions, QA, uploads
and batches store `project_id` directly. Human actions store an `actor`
display string (owner, device, token or `local`) on approvals, artifact
decisions, revisions, ratings and QA; some routes accept `actor` in the request
body. The string is unverified and not a user id.

`ProjectBackup.cs` and `ProjectStorage.cs` back up project rows, artifact files
and package snapshots only; they exclude `app.db`, `host-settings.json`,
`inference.db` and the runtime environment.

### 2.4 Host, runtime and provider settings

`data/host-settings.json` holds security mode, bind host, port and limits
(`HostSettingsService.cs` refuses unknown keys). `data/inference.db` holds
non-secret runtime configuration; `GET /v1/admin/config` masks legacy key
fields and never returns a key. Per [`provider-credentials.md`](provider-credentials.md),
provider API keys resolve from the Python runtime managed vault first, then
the deprecated process environment fallback, and never live in `inference.db`,
`/v1/admin/config`, logs, run records, artifacts or exported configuration.
`src/inference/configuration/settings.py` reads variables such as
`INFERENCE_INTEGRATIONS_<ID>__API_KEY` and `INFERENCE_OPENAI_API_KEY`, per
process or integration id, not per account; a managed vault entry wins over
those values.

The host proxies provider settings (`ProviderSettingsService.cs`) and forwards
write-only credential updates in memory; it never stores, logs or returns a
key. Separate host-to-runtime service keys with `read`, `inference` and `admin`
scopes authenticate the installation, not a user connection.

### 2.5 Integrations describe auth needs, not accounts

`docs/design/declarative-integrations.md` defines a catalog of declarative
inference and media integrations. Definitions name adapter, endpoint, auth
scheme, auth fields, config and capabilities, and hold no credentials. The
schema lists `oauth2`, but the loader refuses it because the REST adapter has
no OAuth handshake. Connections, account labels, project connection grants and
operation allowlists exist for inference and media definitions; OAuth and tool
integrations are not implemented.

### 2.6 The UI uses returned permissions and current organization screens

The UI has pages for the workflow catalog, workflow builder, projects, project
detail, runs, run detail, approvals, batches, batch detail, artifacts,
organizations, settings, setup, login and connect (`ui/src/pages/`). It uses the
permissions returned by `GET /api/auth/me` to show or hide actions. Issue #797
adds the **Organizations** page for organization creation, active organization
switching, lifecycle, profiles, members and roles, invitations, ownership
transfer, service identities and agents. Service-identity management supports
tokens, organization roles and project roles; agent-linked identities are
managed in the Agents section. Hiding a control does not replace the API
authorization check.

## 3. Ownership model

### 3.1 Entities

| Entity | Identity | Owned by / holder | Purpose |
|---|---|---|---|
| Installation | Host data directory | Local operator | Host settings, TLS, runtime configuration, runtime service keys and host-default provider credentials. |
| Integration catalog | `kind` + `id` | Platform | Declarative service definitions and capabilities. Shipped and operator override definitions; no credentials or accounts. |
| Organization | `org_<opaque>` (default `org_local`) | Installation | Tenant boundary: members, roles, invitations, projects, service identities, builder drafts and published organization workflow packages. |
| Workflow package | `id` + `version` | Platform for installation packages; one organization for builder packages | Reusable declarative process. No user, project, connection or secret. Builder drafts also belong to one organization. |
| User | `user_<opaque>` (local owner: `user_local_owner`) | Installation | Identity, preferences, service connections, credentials and owned projects. |
| Credential | Session, token or pairing-coupon id/hash | One user | Proves a request acts for a user. Carries scopes and lifecycle. Owns no resource. |
| Service connection | `conn_<opaque>` | One user; installation for host defaults | Named external service account: service kind, label, auth scheme, non-secret public config and secret reference. One service may have many connections. |
| Project | `project_<opaque>` | One user (`projects.owner_user_id`) | Settings, runs, approvals, artifacts, uploads, exports and backups. |
| Project connection grant | `grant_<opaque>`; active grant unique by project and connection | Project (creator recorded: connection owner) | Permission for one project to use selected operations on one connection. Revocable. |
| Project member | `(projectId, principalType, principalId)` | Project role assignment | Built-in role for a user or service identity on one project, exposed through member routes. |

A connection is metadata plus a secret reference, never the secret value. A
grant is attached to a project; the grant records who created it, but the
project holds it. A paired device and an API token are delegated credentials
for a user: revoking one stops that credential without deleting the user.

### 3.2 Relationship diagram

```text
Installation
  ├── host settings, TLS, runtime configuration
  ├── runtime service credentials (host <-> runtime only)
  ├── integration catalog + shared installation workflow packages
  ├── host-default connections (from provider environment keys)
  │     └── implicitly available to the local owner's projects
  └── Organizations
        └── Organization (members, roles, invitations)
              ├── builder drafts
              ├── published organization workflow packages
              └── projects (owner_user_id, organization_id)
                    ├── settings (safe project preferences)
                    ├── project connection grants -> connectionId + operations
                    ├── project role assignments (users or service identities)
                    ├── runs -> steps -> approvals
                    ├── artifacts -> lineage, revisions and QA
                    └── uploads, exports and backups

User (local owner initially, later optional additional local users)
  ├── preferences (versioned safe JSON)
  ├── credentials
  │     ├── owner login -> sessions
  │     ├── paired devices -> sessions
  │     └── API tokens
  └── service connections
        ├── metadata, public config, secret reference in app.db
        └── secret value in the Python runtime secret source only
```

### 3.3 Ownership rules

1. The installation owns configuration that affects every project and user:
   bind address, TLS, security mode, limits, runtime configuration, provider
   endpoints, runtime service keys and host-default credentials.
2. The platform owns the integration catalog and shared installation workflow
   packages. Organization workflow packages and builder drafts are owned by one
   organization under the active-organization rule in
   [workflow organization scoping](workflow-organization-scoping.md). A user
   connection references a service kind in the catalog; it never changes a
   definition or package.
3. A user owns their identity, preferences, credentials and connections. A user
   creates grants for their connections; each grant is held by the project. A
   connection stays with its owner even if another user later uses a project it
   is granted to.
4. A project owns its deliverables: runs, approvals, artifacts, revisions, QA
   records, uploads and exports. The project records actors for history, but
   the project is the durable owner.
5. A project never owns or holds a credential. A grant gives the project
   selected operations on a connection; revoking it does not change the
   connection or its secret.
6. A workflow package never names a connection or holds a secret. It declares
   the service kind and operation a step needs. The host resolves that to a
   project grant.
7. Sharing a project does not share a member's connections. A shared project
   uses only connections explicitly granted to it.

### 3.4 Settings and endpoint boundaries

| Data | Scope | Examples | Rule |
|---|---|---|---|
| Host security and runtime settings | Installation | Security mode, bind host, port, TLS, limits, provider endpoints, runtime model settings | Admin-managed. Credentials stay in the runtime environment per #428. |
| User preferences | User | Display name, locale, timezone, UI preferences, default provider/model hint, default reviewer label | Safe versioned keys in `app.db`. No credential, endpoint, certificate or host setting. A default provider/model is a hint only. |
| Service connection metadata | User (or installation for host defaults) | Service kind, label, account label, auth scheme, non-secret public config, secret reference, verification state | Metadata only in `app.db`; secret value in the runtime secret source. |
| Project connection grant | Project, made by connection owner | Connection id and allowed operations | Explicit, least-privilege and revocable. Never contains a secret. |
| Project settings | Project | Existing `defaultProvider`, `defaultModel`, `requireApproval`, `reviewer`, `retentionPolicy` | Keep the current safe list. A provider/model hint still needs a grant or installation default. |
| Workflow definition | Package | Steps, models, prompts, optional serviceKind and operation | Declarative and reusable. No user, project, connection id or secret. |
| Run provenance | Run | Inputs, package hash, provider, model, resolved connection id and operation, status | Immutable history. Record what ran, never a secret. |
| Step output | Project artifact | Output values, hashes, media types and lineage | Owned by the project through the producing run. |

**User preferences in phase 1.** `GET /api/user/preferences` needs `read` and
`PATCH /api/user/preferences` needs `admin`. Both return the current user's
versioned safe object with keys `version`, `locale`, `timezone`, `theme`,
`defaultProvider`, `defaultModel` and `defaultReviewer`. A PATCH merges keys
and a null value clears one key. Unknown, host-setting and credential-like
keys or values are refused. Network-mode login, sessions and tokens are
refused when the linked user is disabled.

**Endpoints in phase 1.** A service endpoint (`base_url` or equivalent) stays
installation configuration for the service kind, validated by the runtime's
existing HTTPS and loopback rules. A connection's `publicConfig` does not
override an endpoint. Two connections for the same service share the
installation endpoint unless a later decision adds an explicitly declared,
validated per-connection endpoint field. This prevents a connection record from
becoming an arbitrary outbound URL.

## 4. Authentication and authorization

### 4.1 Identity resolution

| Request credential | Principal |
|---|---|
| `LocalOwner` implicit local identity | The local owner user, with current local scopes. Loopback only, as today. |
| Owner session cookie | The user linked to that owner login credential, with session scopes. |
| Paired device session | The user who created the pairing code, with device scopes and kind `device`. |
| Bearer API token | The user who created the token, with token scopes and kind `token`. |
| Additional local user login | That user, with their own login credentials, organization/project roles and scopes. |

`AuthIdentity` gains a stable `UserId` beside the existing actor display string,
scopes and credential kind. Authorization uses `UserId`; request-supplied actor
strings are never trusted.

The installation has one stable local owner user id, `user_local_owner`. In
`LocalOwner` mode the host creates that user at startup if it is missing, so
projects and preferences have a real owner before an owner login exists. The
existing `owners` row gains `user_id` and links to this user. Creating the
owner account links the new login to the same user. `--reset-owner` removes the
owner account, additional user logins and user records, organizations, role
assignments, service identities, service-identity tokens, connection records,
project connection grants, sessions, ordinary API tokens and pairings. It keeps
the local owner user record, local owner preferences and stored project records,
runs and artifacts; the next setup links to the same owner user. Projects owned
by removed users or organizations stay stored but are not visible to the new
owner. Runtime vault secrets and the separate audit service are outside this
command's scope.
Additional users use generated `user_<opaque>` ids.

### 4.2 Credential scope and project permission

Authorization has two checks:

1. **Credential scope** says what the credential may do in general: `read`,
   `run`, `approve` or `admin`, plus the separate audit scopes. The scopes narrow
   role permissions and never grant a permission the role lacks. `admin`
   satisfies the narrower ordinary scopes but not audit scopes.
2. **Role permission** says what the user or service identity may do in the
   organization or project. The built-in roles from #783 supply this check. Only
   the installation owner has installation and audit permissions.

A request must pass both. A `run` token for a viewer cannot start a run in a
shared project; a `read` credential for the owner cannot approve a gate. In a
multi-user host, `admin` scope does not bypass RBAC roles or make a user a member
of another user's project. Unknown projects and projects the caller cannot see
both return `404`.

### 4.3 Connection grants

A project can use a connection only when all are true:

- the connection exists, is active and belongs to the grant's creator;
- an active grant exists for the project and connection;
- the requested operation is in the grant's operation list and in the
  connection service's declared capabilities;
- the credential and project role allow the run action;
- the runtime reports the connection secret available.

Only the connection owner creates a grant. In the single-user installation the
local owner is both connection and project owner, so an `admin` credential
acting for that user can create a grant. No credential lets a host admin grant
another user's personal connection. The project owner or connection owner can
revoke a grant. Host administrators manage installation-owned connections
through provider settings. Grants allow named operations only; unknown
operations are refused.

### 4.4 Flow and capability tokens

| Layer | Check | Failure behavior |
|---|---|---|
| Host API | Authenticate credential, resolve `UserId`, check `RequiredScope` and CSRF in Network mode. | `401` invalid credential, `403` missing scope. |
| User layer | Load active user, preferences, connection ownership and grants. | Disabled user refused; missing grant refuses the run; never a silent fallback. |
| Project layer | Resolve project, check owner or member role, apply project settings. | `404` when caller cannot see project, `403` when role lacks action. |
| Run validation | Validate package; resolve each step's service and operation to a grant before queueing. | Refuse before side effects when a grant or secret is missing. |
| Host dispatch | Before each step attempt or resume, re-check grant and issue a short-lived capability. | Refuse dispatch when revoked or disabled. |
| Python runtime | Verify capability signature, claims, expiry and replay; resolve secret by connection id; call provider. | Reject call; never return secret. |

**Capability token design.** The host application service issues the capability
after conductor validation and grant checks; the conductor never signs it. The
token is a signed payload, not a secret, with claims: version, unique `jti`,
`runId`, `stepId`, `attempt`, `projectId`, `connectionId`, allowed
`operations`, `iat`, short `exp` (bounded by the step timeout) and audience
`storyforge-runtime`.

The host signs with an EC P-256 signing key (SHA-256) generated at install.
The private key lives in an owner-only host file outside SQLite and project
data, is never logged, and is excluded from project backups and diagnostics.
The host writes the public keys to an owner-only file and the runtime reads it
from the one path in `INFERENCE_CAPABILITY_PUBLIC_KEY_FILE` at startup. The file
maps key ids (`kid`) to public keys, and each token carries its `kid`. If
capability enforcement is enabled and the file is missing, unreadable or
invalid, the runtime refuses to start instead of accepting unsigned calls. An
unknown `kid` is rejected. Rotation adds a new key pair and public-key entry;
the old public key stays until the longest token lifetime has passed.

The runtime verifies the signature, checks audience, expiry, run, step, attempt
and operations, and keeps a short-lived in-memory cache of accepted `jti`
values until expiry so one capability cannot be reused. A retry gets a new
capability, `jti` and attempt. Revocation stops the next dispatch or resume; a
step already in flight cannot be recalled, and its result is still recorded.
The existing host-to-runtime service authentication still protects the HTTP
transport, and the capability limits what that call may do.

### 4.5 Multiple connections for one service

A connection id is the identity, not a service id. A user can hold several
connections for one service (two provider accounts or two deployments), and a
project can have grants to more than one.

Resolution at run start:

1. If the run request names a connection id for a required service, use it only
   if the project has an active grant for it and the required operation.
2. Otherwise use the project default for that service kind when the default
   grant includes the operation.
3. Otherwise use the single active grant for that service that includes the
   operation.
4. Otherwise refuse the run, naming the service and operation.

The host never picks an arbitrary account, never uses the run starter's
personal connection unless it is granted to the project, and never falls back
to another account or the installation default when the selected connection
fails.

## 5. User-owned service connections

### 5.1 Connection record

A connection describes an external account used by steps or integrations: a
model or media provider key, a future tool OAuth account or a deployment
token. Host TLS certificates, owner passwords, sessions, pairing codes and
host-to-runtime service keys are installation security material, not user
connections.

| Field | Meaning |
|---|---|
| `connectionId` | Opaque stable id generated by the host. Used in grants, run provenance and the secret reference. |
| `ownerUserId` | User id, or null for an installation-owned host default. |
| `serviceKind` | Integration kind and id in the platform catalog. |
| `label` | Human label shown in the UI and grant list. |
| `accountLabel` | Optional non-secret account hint, such as organization or account email. Never a secret or token. |
| `authScheme` | Scheme declared by the definition: `none`, `bearer`, `api-key-header` or a future OAuth scheme. |
| `publicConfig` | Scalar non-secret fields, normalized; secret-like and endpoint keys are refused. The service kind's integration definition must declare each field with a scalar `type` or `allowed` string values. |
| `secretRef` | Opaque name in the runtime secret source, not the value. |
| `status` | Active, disabled or missing-secret. |
| `verifiedAt` | Last successful verification time. A failed verification updates the summary and leaves this time unchanged. |
| `verification` | Latest non-secret verification summary: `passed`, `statusCode`, `latencyMs`, `checkedAt` and `detail`. |

### 5.2 Secret storage

Secrets stay in the Python runtime, consistent with
[`provider-credentials.md`](provider-credentials.md). The host stores only
`secretRef`, never the secret, and never returns a secret in a response.

**Resolved in issue #708: managed vault only.** User connection secrets live
in the runtime encrypted vault described in
[`provider-credentials.md`](provider-credentials.md). `secretRef` is a
non-secret opaque vault entry name derived from the connection id:
`connection-<connectionId>`. The connection id uses lowercase letters, digits
and hyphens so both the id and the derived reference fit the vault key alphabet.
The host stores only `secretRef`; connection metadata, grants, project data,
logs and API responses never contain the secret value.

User connections have no environment fallback. The runtime reads and writes the
vault entry through `GET` and `PUT
/v1/admin/connections/{connectionId}/credential`; the host proxies the
write-only `PUT /api/connections/{connectionId}/credential` and the verification
call `POST /api/connections/{connectionId}/verify`. The environment
policy does not accept an `INFERENCE_CONNECTIONS_*` variable. A missing vault
entry refuses use with a missing-credential error, and an unavailable or corrupt
vault fails closed. Managed connection changes apply live; a vault revision
written by another process reports `restart_required: true`.

Installation defaults keep the provider credential path from #703–#706: their
`secretRef` is the existing integration or media definition id, managed provider
keys remain in the same vault, and the deprecated environment fallback remains
until the installation key is migrated. No secret is copied between the two
paths.

The rejection reasons for database storage, per-project copies, host-held
vaults and one variable per service are in section 10. The connection API
refuses a plaintext secret field with `invalid_request` and a field path, like
the #428 provider config route. Placeholder or null values are not written.

### 5.3 Existing provider keys and lifecycle

Existing provider environment keys remain supported as a deprecated fallback;
migration to the managed vault is manual re-entry in Settings → Providers (for
inference providers) or the runtime credential endpoint (for any definition),
followed by verify and unsetting the old variable.
They become installation-owned default connections for the local owner: the
local owner's projects may use them without an explicit grant, preserving
current behavior. They remain managed through provider configuration, not as a
user's personal connection. A project grant can name an installation default
or a user connection. If the selected connection fails, the run fails; it does
not fall back to the host default. In a multi-user host, installation defaults
are available only to the local owner's projects unless a host policy says
otherwise.

Lifecycle:

1. **Create metadata.** The user records service kind, label, account label and
   allowed public config. The host validates the metadata, generates the
   connection id and derived `secretRef`, and accepts no secret.
2. **Set secret.** The operator sets the secret through the write-only host or
   runtime credential route. The vault entry applies live and the runtime
   reports `secretSet` without returning the value.
3. **Verify.** `POST /api/connections/{connectionId}/verify` asks the runtime to
   resolve the vault secret by connection id and send the service definition's
   declared health route. Inference definitions reuse the existing health or
   model-list route. The runtime returns a non-secret summary; the host stores
   it with `verifiedAt` updated only on a pass. Installation defaults are
   refused because provider settings own their verification. Unsupported
   definitions, missing secrets, unavailable vaults and provider failures
   return safe errors without secrets or headers; a failed verification keeps
   the previous `verifiedAt`. A missing secret still refuses use instead of
   crashing.
4. **Grant.** The connection owner grants a chosen operation list to a project.
5. **Rotate.** Replace the vault entry through the credential route; grants keep
   working because they name the connection id. Treat any possibly exposed
   secret as exposed, per #428.
6. **Revoke or disable.** Revoking a grant stops new use for that project at
   the next check. Disabling a connection stops all projects that use it and
   revokes its grants in the same transaction; the record remains for audit.
   Hard deletion follows a future retention policy. Removing the credential
   clears the vault entry.

## 6. Project ownership, membership and sharing

For the first phases there was one user. Every existing project, including the
legacy unfiled-runs project, gets `owner_user_id` set to `user_local_owner`.
Device and token credentials act for that user and keep their scopes.

Issue #783 implements multi-user hosting with built-in organization and project
roles (`owner`, `administrator`, `manager`, `contributor`, `viewer`) and service
identities; [`organization-rbac.md`](organization-rbac.md) is the current role
matrix. The original proposal below used the role names `editor` and `reviewer`:

| Role | Source | Permissions |
|---|---|---|
| `owner` | `projects.owner_user_id` (the single authoritative owner; not stored in `project_members`) | Manage project settings, members, grants, archive/restore and transfer ownership. |
| `editor` | `project_members` | Change content, upload files, start and cancel runs, request revisions and exports. |
| `reviewer` | `project_members` | Approve, reject or request changes; record review decisions, ratings and QA. |
| `viewer` | `project_members` | Read the project, runs, artifacts and redacted settings. |

Credential scopes narrow a role: a `read` credential on an `editor` membership
reads but cannot start a run; an `approve` credential on a `viewer` membership
cannot decide. The `owner_user_id` row supplies the owner permission; one owner
always remains. Ownership transfer changes `owner_user_id` and can add the
previous owner to `project_members` with a chosen non-owner role.

Sharing rules:

- Adding, removing or changing a member requires the project owner.
- A member's personal connections are never visible or usable by the project.
  Grant creation always requires the connection owner.
- Moving or restoring a project assigns `owner_user_id` to the restoring local
  owner and drops members and grants; they belong to the source installation.
- Archiving keeps members and grants. Disabling a user blocks login, sessions
  and tokens without deleting projects or grants.
- Hard deletion of users or projects stays out of scope until a separate
  retention and audit decision, consistent with the project model.

This original phase kept cloud identity providers and remote sharing out of
scope. Issue #783 later adds local organizations as the tenant boundary and
role-based sharing; see [`organization-rbac.md`](organization-rbac.md).

## 7. Persistence and migration

### 7.1 Database boundaries

- `data/app.db` is the **user and security layer**: users, owner login link,
  sessions, paired devices, API tokens, user preferences, connection metadata,
  project members and project connection grants.
- `data/runs.db` is the **project and work layer**: projects, runs,
  steps, events, approvals, artifacts, revisions, QA, uploads and batches.
  `projects` gains `owner_user_id`.
- `projects/<projectId>/` holds artifact files, manifests and package snapshots.
- The Python runtime holds provider and connection secrets in its secret
  source and non-secret runtime configuration in `data/inference.db`.

Cross-database references use opaque ids (`projectId`, `connectionId`,
`userId`) and are validated in application services. SQLite cannot enforce a
foreign key across two files, so the host rejects orphan grants and members
and checks access on every read. This keeps user and security metadata out of
project backups and project deliverables out of the security database.

### 7.2 Schema additions

Sketch only; implementation issues finalize names. Issue #716 implements
`users`, `user_preferences`, the credential `user_id` columns and
`projects.owner_user_id`. Issue #708 implements `service_connections`,
`project_connection_grants` and the active grant unique index. Issue #719
implements `project_connection_defaults`. Issue #783 implements membership roles
and service identities through `role_assignments`; `project_members` is
superseded by that table.

```sql
-- app.db (user and security layer)
CREATE TABLE users (
    user_id TEXT PRIMARY KEY,
    display_name TEXT NOT NULL,
    status TEXT NOT NULL,              -- active, disabled
    created_at TEXT NOT NULL,
    disabled_at TEXT NULL
);

-- owners, sessions, api_tokens and pairing_codes each gain:
-- user_id TEXT NULL                    -- backfilled; required on new rows

CREATE TABLE user_preferences (
    user_id TEXT PRIMARY KEY,
    preferences_json TEXT NOT NULL,    -- versioned safe keys
    updated_at TEXT NOT NULL
);

CREATE TABLE service_connections (
    connection_id TEXT PRIMARY KEY,
    owner_user_id TEXT NULL,           -- NULL for installation default
    service_kind TEXT NOT NULL,
    label TEXT NOT NULL,
    account_label TEXT NULL,
    auth_scheme TEXT NOT NULL,
    public_config_json TEXT NOT NULL,  -- definition-declared, no secret or endpoint
    secret_ref TEXT NOT NULL,          -- name in runtime source, not a value
    status TEXT NOT NULL,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    verified_at TEXT NULL,             -- last successful verification time
    verification_json TEXT NULL        -- latest non-secret pass/fail summary
);

CREATE TABLE project_connection_grants (
    grant_id TEXT PRIMARY KEY,
    project_id TEXT NOT NULL,
    connection_id TEXT NOT NULL,
    service_kind TEXT NOT NULL,
    operations_json TEXT NOT NULL,     -- validated capability ids
    granted_by_user_id TEXT NOT NULL,
    created_at TEXT NOT NULL,
    revoked_at TEXT NULL
);

CREATE UNIQUE INDEX active_project_connection_grant
    ON project_connection_grants (project_id, connection_id)
    WHERE revoked_at IS NULL;

CREATE TABLE project_connection_defaults (
    project_id TEXT NOT NULL,
    service_kind TEXT NOT NULL,
    connection_id TEXT NOT NULL,
    PRIMARY KEY (project_id, service_kind)
);

CREATE TABLE project_members (        -- superseded by role_assignments in #783
    project_id TEXT NOT NULL,
    user_id TEXT NOT NULL,
    role TEXT NOT NULL CHECK (role IN ('editor', 'reviewer', 'viewer')),
    added_by_user_id TEXT NULL,
    created_at TEXT NOT NULL,
    PRIMARY KEY (project_id, user_id)
);

-- runs.db (project layer)
ALTER TABLE projects ADD COLUMN owner_user_id TEXT NULL;
```

`grant_id` plus the partial unique index prevents duplicate active grants; a
revoked row can stay as history. `project_connection_defaults` enforces one
default per project and service kind. Writing a default requires an active
grant for that project and service kind in the same transaction; whether the
grant covers a requested operation is checked at run resolution (section 4.5).

`ProjectSettings` keeps its safe key list and secret-like refusals. User
preferences use a versioned allowlist and refuse unknown, host-setting or
credential-like keys and values. Issue #708 requires a user connection's
service kind to name a keyed runtime catalog definition and normalizes
`publicConfig` with scalar keys while refusing secret-like and endpoint fields.
Issue #717 adds the definition-declared public-field allowlist: every field
must be declared by the service kind's integration definition with a scalar
type and, when declared, a matching allowed string value. Existing connection
rows remain readable; a `publicConfig` patch validates against the current
declarations. `verification_json` stores the latest non-secret verification
summary; additive migration adds the nullable column to older `app.db` files.
Grants validate operations against the service kind's current operation
allowlist.

### 7.3 Migration steps

1. Add `users` and create `user_local_owner` if missing. Add `user_id` to
   `owners`, `sessions`, `api_tokens` and `pairing_codes`; link the existing
   owner row and backfill existing credentials to the local owner. Keep stored
   `actor` strings.
2. Add nullable `owner_user_id` to `projects`, backfill every project including
   `project_unfiled_runs`, and set it on new rows. Do not move directories or
   artifact files.
3. Keep existing provider environment keys as a deprecated fallback for
   installation defaults for the local owner; write no secret to `app.db`.
   Existing runs and provider settings keep working. #708 maps each keyed
   installation default to one additive `owner_user_id = NULL` connection row
   whose `secretRef` is the existing definition id; no secret is copied.
4. Keep existing routes, scopes and shapes. `userId` in `GET /api/auth/me` is
   additive. Request-body `actor` fields stay accepted but are ignored for new
   writes; the host records the resolved user id and credential actor.
   Historical actor strings stay unchanged.
5. Project backup keeps project rows, files and snapshots only. Restore assigns
   `owner_user_id` to the restoring local owner; grants, members and connections
   need new grants. `--reset-owner` removes the owner account, additional users,
   organizations, role assignments, service identities, service-identity
   tokens, connection records, project connection grants and all owner, user,
   service-identity, API-token, session and pairing credentials, while keeping
   stored project records, runs, artifacts and the
   local owner user record and preferences, and links the next setup to
   `user_local_owner`. Projects owned by removed users or organizations stay
   stored but are not visible to the new owner. Runtime vault secrets and the
   separate audit service are not changed.
6. Schema additions are additive; older builds ignore new tables and columns.
   Once written, treat migration as forward-only like existing store migrations
   and do not delete user data on a downgrade.

No provider key is copied into `app.db`, and no project data moves.

## 8. API implications

New routes are additive; route names are recommendations for the implementation
issues to finalize against the app OpenAPI document.

### 8.1 Identity and preferences

- `GET /api/auth/me` keeps `mode`, `actor`, `scopes` and `kind`, adding `userId`
  and `displayName` additively. Issue #716 implements this.
- `GET /api/user/preferences` needs `read` and returns the current user's safe
  preferences. `PATCH /api/user/preferences` needs `admin` in phase 1 so a
  read-only device cannot change owner preferences. Unknown, host-setting and
  secret-looking keys or values are refused. Issue #716 implements both
  routes; issue #718 adds the Settings preferences UI.

### 8.2 Connections

- `GET /api/connections` lists the user's connections and visible installation
  defaults with service kind, label, status, `secretSet` and verification
  state; never a secret.
- `POST /api/connections` creates metadata: service kind, label, account label
  and allowed public config. It never accepts a secret, requires `admin` in
  phase 1 and returns the generated `connectionId`; the runtime vault holds the
  secret behind the derived `secretRef`.
- `PATCH /api/connections/{connectionId}` changes label, account label, status
  or public config; a secret change is refused with a rotation instruction.
- `DELETE /api/connections/{connectionId}` disables a user connection and
  revokes its grants in the first phase; hard deletion is deferred to the
  retention policy. Installation defaults use provider configuration instead.
- `PUT /api/connections/{connectionId}/credential` is the write-only host proxy
  for a user connection's vault secret. It never stores or returns the value.
- `POST /api/connections/{connectionId}/verify` asks the runtime to test the
  declared health route through the vault credential and records the result
  summary. It requires `admin` in phase 1, refuses installation defaults, and
  returns the updated connection with `verifiedAt` and `verification`; a failed
  verification keeps the previous `verifiedAt`. Issue #717 implements this
  route.

Issue #708 implements the connection metadata routes, the credential route and
the additive installation-default mapping. Issue #717 implements connection
verification and definition-declared `publicConfig` validation. Installation
defaults are synchronized from runtime provider configuration before any
default lookup (list, grant, use, patch, delete, credential or verify), so a
fresh host can grant or use a default immediately and a runtime-disabled
default refuses use. A default missing from the runtime catalog is disabled and
its active grants are revoked; patch, delete, credential and verify routes
refuse installation defaults because provider settings own them. User
connection creation requires a keyed runtime catalog definition and validates
`publicConfig` fields, types and allowed values against the current definition
declarations while refusing secret-like and endpoint fields.

### 8.3 Project grants

- `GET /api/projects/{projectId}/connections` lists grants with connection id,
  label, service kind, operations, default flag and status, without secrets.
- `PUT /api/projects/{projectId}/connections/{connectionId}` creates or updates
  a grant (operations and optional default). It requires the connection owner;
  in single-user mode the local owner (including an `admin` credential acting
  for that user) satisfies this. Validate connection state and operations
  before writing.
- `DELETE /api/projects/{projectId}/connections/{connectionId}` revokes a
  grant; the project owner or connection owner can call it.
- Unknown operations, a disabled connection or another user's connection fail
  with `400`/`404` and no partial write.

Issue #708 implements the project grant routes and stores only connection id,
service kind and validated operation ids in `project_connection_grants`. A
project sees only its own active grants. Issue #719 implements the optional
`default` flag and `project_connection_defaults`: one default per project and
service kind, written in the same transaction as an active grant, refused for a
disabled connection or a service-kind mismatch, and cleared when its grant is
revoked or its connection is disabled. Grant reads include `isDefault`. A
project grant can name an installation default or a local user connection.
Run-start selection uses an explicit connection, then the project default when
its grant covers the operation, then the single active grant, then the existing
installation-default path. The host-side
`RequireUseAsync` check refuses a disabled connection, an operation outside the
service allowlist, an active grant with an excluded operation, and a missing
vault credential before any provider call. Installation defaults remain
implicitly available to the local owner's projects without a grant, preserving
current behavior; user connections require an active project grant.

**Phase-3 boundary for #708 (now delivered by #715).** #708 defined
`ConnectionService.RequireUseAsync` and runtime
`ConnectionSecretService.resolve` as the host guard and vault-only resolution
contract. #715 wires provider and media step `serviceKind`/`operation`
declarations through run-start resolution and per-attempt host authorization,
issues a short-lived ES256 capability token for each selected connection, and
verifies it in the Python runtime before resolving the vault secret. Existing
workflow packages that declare no service keep the installation-default path.

### 8.4 Runs, packages and runtime

- `POST /api/runs` keeps its body when a project has one grant or uses host
  defaults; an optional connection id or binding map selects among active
  grants for a service.
- Run start validates every required service and operation before queueing.
  A missing secret, missing grant or revoked grant is refused with a stable
  problem code naming the service and operation, never a secret.
- Run and step detail may add resolved `connectionId` and operation for
  provenance, never account labels to non-owners and never secrets.
- Workflow packages declare optional serviceKind and operation in step contracts
  or integration references and never name connection ids. Existing inference
  and media packages use host defaults.
- The Python runtime receives the capability token on step execution, validates
  it and resolves the secret internally. Existing admin routes stay
  installation configuration, not user connection management. Issue #715 wires
  this phase-3 path: run start resolves declared services to grants or defaults,
  the host re-checks before each attempt and signs the capability, and the
  runtime enforces the binding and vault-only resolution with no fallback.

## 9. Security considerations

- **Local owner is inside the boundary.** A local process can read environment
  variables, files and memory; the user layer separates ownership and
  authorization, not defends against the machine owner. The managed vault
  limits casual at-rest exposure.
- **One secret location.** Only the Python runtime resolves connection secrets;
  other components handle ids, grants and capabilities. Logs redact secrets;
  diagnostics and exports exclude them.
- **No secret in project data.** Project backup, export, diagnostics and
  directories exclude connection metadata, grants and secrets; restore does not
  carry grants, so it cannot reconnect an account without consent. Host backup
  removes connection and grant rows from its `app.db` copy and vacuums it before
  archiving.
- **Capability limits.** Tokens bind one run, step, attempt, project, connection
  and operation set, expire within the step timeout and are replay-checked.
  Revocation stops the next dispatch; an in-flight step may finish. Signing-key
  rotation invalidates outstanding tokens.
- **No implicit sharing or fallback.** A shared project never uses a member's
  connections, and a failed connection never falls back to another account or
  installation default.
- **Identity and validation.** Authenticated actors are authoritative (request
  actor strings are ignored), accounts are isolated by connection id, and
  audit logs record actor, credential kind, project, connection id, operation
  and outcome, never a secret. Disabling a user blocks Network-mode login, sessions and tokens
  without deleting data; a disabled connection or missing secret refuses use. Network
  mode keeps TLS, CSRF, host/origin checks and login limits; local mode stays
  loopback-only; allowlists refuse secret-like or unknown values.

## 10. Alternatives and trade-offs

| Alternative | Benefit | Cost | Recommendation |
|---|---|---|---|
| Keep only host configuration and add no user layer | No migration. | No per-user ownership, grants, multiple accounts or safe sharing. | Reject long-term; keep installation-wide defaults for backward compatibility. |
| Full multi-tenant cloud model with organizations | Familiar at scale. | Conflicts with local-first; adds cloud identity and tenant isolation not needed. | Reject. Local users only. |
| Per-project credentials | Simple for one project. | Violates project/credential boundary, leaks into project backups and multiplies rotation. | Reject. |
| Host-held vault injecting secrets per call | Convenient rotation. | Contradicts #428; exposes secrets across host components and backups. | Reject. Runtime owns secrets. |
| Runtime environment secret per connection now | Matches #428, no secret in SQLite, multiple connections by id. | Operator sets environment and restarts for rotation. | Superseded by the managed vault decision in #708. |
| Runtime-owned vault or OS key store later | UI-managed connections without restart. | Adds at-rest secret storage and platform protection; local owner still has access. | Accepted for user connections in #708 using the existing runtime vault, vault only. |
| All user connections available to every project | Simpler UX. | Violates explicit least-privilege grants. | Reject; keep implicit default only for the local owner's installation defaults. |
| Store secrets in `app.db`, `runs.db` or `inference.db` | Single lookup. | Plain SQLite copies in host and project backups; contradicts #428. | Reject. |
| Return a secret through an admin API or UI | Easy setup. | One read leaks every account credential. | Reject; show set/not-set only. |
| One global credential per service | Simple data model. | Cannot represent two accounts; ambiguous grants and revocation. | Reject; connection id is the identity. |
| Separate database per user or project | File isolation. | More files and migrations; no protection from local owner; complicates backup and views. | Reject for the first slice; keep `app.db`/`runs.db` boundaries. |

## 11. Implementation phases and dependencies

No implementation is part of #632. After acceptance, split these phases into
separate backlog issues; each preserves existing data and API behavior. Issue
#716 delivered phase 1: the local user record, credential links, project
ownership, identity fields and safe preferences API. Issue #708 delivered a
minimal subset of phase 2: connection metadata and project grant
   persistence/routes, additive installation-default mappings and vault-only
   connection secret references. Issue #717 adds connection verification and
   definition-declared public-config validation. Issue #715 delivers phase 3
   runtime resolution, capability tokens and enforced use. Issue #719 added
   project connection defaults and default grant selection; issue #718 added
   the Settings UI for connections, preferences and project grants. Issue #783
   delivers membership roles, multi-user sharing and service identities.
   Automatic background verification remains future.

### Phase 0: Accept the design

Review this report, confirm section 12, and create issues only after acceptance.

### Phase 1: User record and principal binding

- Add `users` and `user_preferences`; create `user_local_owner`; link `owners`,
  sessions, API tokens and pairing codes with `user_id`; add
  `projects.owner_user_id` and backfill every project including the legacy one.
- Resolve `UserId` in `AuthIdentity`; keep scopes and local mode; check project
  ownership beside scope; keep reset-owner preserving the local owner user,
  projects and preferences; add migration tests from older `app.db` and
  `runs.db`.

Acceptance: existing data, credentials, routes and behavior keep working; every
request resolves one user.

### Phase 2: Connections, grants and vault secret references

- Add connection, grant and default tables; expose provider keys as additive
  installation defaults without storing secrets; map user connection `secretRef`s
  to vault entries with `secretSet`/verify reporting. Issue #708 implements
  connections, grants and additive defaults; issue #719 implements project
  defaults; issue #718 implements the preferences UI. Automatic/background
  verification remains future.
- Add connection and grant routes with refusals, allowlists and audit; prove no
  secret enters host/project databases, project files or backups, logs or API
  responses and backups exclude grants, defaults and connections; update docs. User
  connection secrets are vault-only; installation defaults keep the deprecated
  provider environment fallback until migration.

Acceptance: a connection can be registered, its vault secret set, granted and
revoked; defaults and existing runs work; no secret is readable through the
host API.

### Phase 3: Runtime resolution and enforced use

- Extend step and integration contracts with optional serviceKind and operation;
  resolve requirements to grants or defaults before queueing; refuse missing,
  disabled, missing-secret or revoked connections. Delivered in #715.
- Host issues signed capabilities after conductor validation; runtime checks
  signature, claims, expiry and replay and resolves the secret; re-check grants
  before dispatch or resume; record connection id and operation; no fallback.
  Test refusal, mid-run revocation, wrong operation, missing secret, failure
  without fallback and no secret in responses or logs. Delivered in #715.

Acceptance: only granted or default connections run; ungranted or revoked use
is refused before side effects; the runtime is the only secret resolver.

### Phase 4: Additional local users, sharing and future vault decisions

Issue #783 delivers local users and sign-in, organization and project roles,
cross-user grants and ownership transfer. The runtime vault for user
connections was accepted and implemented in #708; any OS key-store or encrypted
vault export/restore follow-up remains a separate decision. Cloud multi-tenancy
stays out of scope.

### Dependencies

| Dependency | Status | Why it matters |
|---|---|---|
| Project model (#452) | Research accepted; project records, scopes and settings exist. | The user layer adds an owner and grants above the project boundary. |
| Provider credentials (#428) | Decided and implemented. | Fixes the runtime-only secret boundary connections must preserve. |
| Protected workflows (#455) | Research only. | Step access and actor permissions align with capabilities and future roles. |
| Declarative integrations | Inference and media implemented; tools and OAuth future. | Connection service kinds and operations come from integration capabilities. |
| Multi-user authentication | Implemented in #783 for local users, organization/project roles and service identities. | Cloud multi-tenancy remains out of scope. |

## 12. Open decisions

- Confirm operation granularity per service, including whether model selection
  is a grantable operation or a request parameter.
- Additional local users and role-based sharing are implemented in #783;
  installation authority and audit access stay with the installation owner.
- Decide retention and audit rules before hard deletion of users, connections
  or projects; disabling is enough initially.
- Runtime vault for user connections is resolved by #708: managed vault only,
  with no environment fallback; installation defaults keep the provider
  credential path. Still require separate decisions for additional local user
  authentication, sharing roles, retention and any encrypted vault export or
  restore feature.

## 13. Evidence index

| Claim | Evidence |
|---|---|
| `app.db` stores users, safe preferences, the owner record, organizations, role assignments, service identities, sessions, tokens with display actor names, pairing codes with device names, and scopes; credentials link to a user. | `dotnet/src/StoryForge.App/Security/SecurityStore.cs`; `dotnet/src/StoryForge.App/Security/SecurityStore.Rbac.cs`; `dotnet/src/StoryForge.App/Security/SecurityService.cs`; `dotnet/src/StoryForge.App/Security/PasswordHash.cs`; `dotnet/src/StoryForge.App/Security/UserPreferenceEndpoints.cs`. |
| Local mode resolves the implicit local identity for `user_local_owner`; Network mode resolves credentials to `AuthIdentity` with a user id and display name. | `dotnet/src/StoryForge.App/Security/AuthEndpoints.cs`; `dotnet/src/StoryForge.App/Security/SecurityService.cs`. |
| Host scopes narrow credentials; organization and project roles grant permissions through the central RBAC policy. | `dotnet/src/StoryForge.App/Security/RbacAuthorization.cs`; `dotnet/src/StoryForge.App/Security/RbacCatalog.cs`; `docs/design/organization-rbac.md`. |
| Projects have `owner_user_id`; older and legacy projects are backfilled to `user_local_owner`, and routes hide projects owned by another user with 404. | `dotnet/src/StoryForge.Conductor/Projects/ProjectStore.cs`; `dotnet/src/StoryForge.Core/Projects/ProjectRecord.cs`; `dotnet/src/StoryForge.App/Web/Projects/ProjectEndpoints.cs`; `dotnet/src/StoryForge.App/Web/Projects/ProjectAccess.cs`. |
| Project settings allow only safe keys and refuse credential-like values. | `dotnet/src/StoryForge.Core/Projects/ProjectSettings.cs`. |
| Run work is project-scoped directly or through `runs.project_id`; artifact, QA, upload and batch stores use `project_id`. | `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs`; `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunStore.cs`; `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunStore.Revisions.cs`; `dotnet/src/StoryForge.Conductor/Workflows/Runs/QaStore.cs`; `dotnet/src/StoryForge.App/Web/Batches/BatchStore.cs`; `dotnet/src/StoryForge.App/Web/Uploads/ProjectUploadStore.cs`. |
| Human audit records store display actor strings, not user ids. | `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs`; `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunStore.cs`; `dotnet/src/StoryForge.App/Web/Artifacts/ArtifactReviewApi.cs`. |
| Project backup copies project rows, files and snapshots, not `app.db` or runtime config. | `dotnet/src/StoryForge.Conductor/Projects/ProjectBackup.cs`; `dotnet/src/StoryForge.Conductor/Projects/ProjectStorage.cs`. |
| Provider keys resolve from the Python runtime managed vault, then the deprecated environment fallback, and are never stored in SQLite config. | `docs/design/provider-credentials.md`; `src/inference/storage/credentials.py`; `src/inference/configuration/settings.py`; `src/inference/configuration/runtime.py`; `dotnet/src/StoryForge.App/Web/Settings/ProviderSettingsService.cs`; `dotnet/src/StoryForge.App/Web/Settings/ProviderSettingsTransport.cs`. |
| Integration definitions declare capabilities and auth fields but no credentials or accounts. | `docs/design/declarative-integrations.md` §3 and §7; `src/inference/integrations/loader.py`; `src/inference/integrations/definition.py`. |
| The current catalog has inference and media definitions; OAuth handshake is refused. | `integrations/inference/`; `integrations/media/`; `tests/unit/test_rest_definition.py` (`test_oauth2_is_refused`); `docs/design/declarative-integrations.md` §7. |
| Host settings and runtime configuration are separate from project settings and secrets. | `dotnet/src/StoryForge.App/Web/Settings/HostSettingsService.cs`; `dotnet/src/StoryForge.App/Web/Settings/HostSettingsModels.cs`; `docs/design/architecture.md` §5.9. |
| The UI uses `/api/auth/me` permissions and has an Organizations page for organization, membership, role, invitation and lifecycle management. | `ui/src/lib/permissions.ts`; `ui/src/lib/organizationContext.tsx`; `ui/src/pages/OrganizationsPage.tsx`; `ui/src/components/Layout.tsx`; `docs/security-network-mode.md`. |
| Project and package trust research leaves room for roles and step permissions. | `docs/design/architecture.md`; `docs/design/protected-workflows.md` §4 and §11. |
| The host supports local users, organization/project roles and service identities, with installation and audit authority reserved to the installation owner. | `docs/security-network-mode.md`; `docs/design/organization-rbac.md`; `dotnet/src/StoryForge.App/Security/RbacAuthorization.cs`; `dotnet/src/StoryForge.App/Security/RbacCatalog.cs`. |
