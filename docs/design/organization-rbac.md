# Organization-aware roles and RBAC

Status: implemented in issue #783. This document defines the tenant boundary,
the permission model, the built-in role matrix, enforcement, migration and
service-identity delegation.

## 1. Model

An **organization** is the tenant and security boundary. Every project belongs
to exactly one organization through `projects.organization_id` in `runs.db`.
The RBAC tables live in `app.db`:

- `organizations`: organization id, name, owner user id and status.
- `role_assignments`: organization-scoped or project-scoped role grants for a
  human user or a service identity. Grants are additive and revocable.
- `service_identities`: non-human principals owned by one organization.
- `service_identity_tokens`: hashed `sf_svc_...` bearer tokens with scopes,
  expiry, last-use time and revocation time.
- `user_logins`: login name and password hash for additional human users.

Human users are distinct from service identities. A human user authenticates
with a session, device session or API token. A service identity authenticates
with its own service token and records the human user that created or delegated
it separately from the executing service identity.

The existing installation owner `user_local_owner` owns the default organization
`org_local`. Existing projects are backfilled to `org_local`. A project's
`owner_user_id` and an organization's `owner_user_id` grant implicit Owner
permissions in addition to explicit role assignments.

## 2. Permissions and roles

Permissions are stable identifiers in `RbacCatalog.cs`. Roles are named sets of
permissions; handlers and services check permissions, never role names.

Built-in roles work at both organization and project scope. They cover
organization and project permissions only; installation-level authority is
separate and belongs only to the installation owner `user_local_owner`:

- **Owner**: every organization and project permission, including ownership
transfer.
- **Administrator**: every organization and project permission except
  `organization.ownership.transfer`.
- **Manager**: organization read and member read; project create, read, update,
  archive, restore, member management, export and connection management;
  workflow read/execute; artifact read/write; approval review; connection
  read/manage.
- **Contributor**: organization read; project read/export; project connection
  read; workflow read/execute; artifact read/write; connection read/manage.
- **Viewer**: organization read and member read; project read and member read;
  project connection read; workflow read; artifact read; connection read.

Organization-scoped permissions are checked against organization assignments
only. Project-scoped permissions are checked against the project's organization
roles plus project roles for that project. Organization roles therefore apply
to every project in that organization; project roles add permissions on one
project. There are no explicit deny grants.

### Permission matrix

Installation-level permissions (`organization.create`, `installation.read`,
`installation.manage`, `auth.manage`, `audit.read`, `audit.export`,
`audit.manage`) are granted only to the installation owner. No organization or
project role grants them.

| Permission | Owner | Administrator | Manager | Contributor | Viewer |
|---|---|---|---|---|---|
| `organization.create` | no | no | no | no | no |
| `organization.read` | yes | yes | yes | yes | yes |
| `organization.update` | yes | yes | no | no | no |
| `organization.members.read` | yes | yes | yes | no | yes |
| `organization.members.manage` | yes | yes | no | no | no |
| `organization.ownership.transfer` | yes | no | no | no | no |
| `organization.service_identities.read` | yes | yes | no | no | no |
| `organization.service_identities.manage` | yes | yes | no | no | no |
| `project.create` | yes | yes | yes | no | no |
| `project.read` | yes | yes | yes | yes | yes |
| `project.update` | yes | yes | yes | no | no |
| `project.archive` | yes | yes | yes | no | no |
| `project.restore` | yes | yes | yes | no | no |
| `project.members.read` | yes | yes | yes | no | yes |
| `project.members.manage` | yes | yes | yes | no | no |
| `project.ownership.transfer` | yes | yes | no | no | no |
| `project.export` | yes | yes | yes | yes | no |
| `project.connections.read` | yes | yes | yes | yes | yes |
| `project.connections.manage` | yes | yes | yes | no | no |
| `workflow.read` | yes | yes | yes | yes | yes |
| `workflow.execute` | yes | yes | yes | yes | no |
| `artifact.read` | yes | yes | yes | yes | yes |
| `artifact.write` | yes | yes | yes | yes | no |
| `approval.review` | yes | yes | yes | no | no |
| `installation.read` | no | no | no | no | no |
| `installation.manage` | no | no | no | no | no |
| `auth.manage` | no | no | no | no | no |
| `connection.read` | yes | yes | yes | yes | yes |
| `connection.manage` | yes | yes | yes | yes | no |
| `audit.read` | no | no | no | no | no |
| `audit.export` | no | no | no | no | no |
| `audit.manage` | no | no | no | no | no |

## 3. Enforcement

`RbacAuthorization.cs` holds one route-to-permission map. The middleware runs
after credential authentication and before endpoint handlers:

- Unknown protected API routes are denied by default.
- A resource in another organization, or a project the principal cannot see,
  returns 404 so the API does not reveal that it exists.
- A visible resource without the required permission returns 403 with a
  consistent error body.
- Denied attempts are recorded in the audit trail.
- Handlers check body-selected projects and ambiguous artifact, revision, batch
  and export resources with the same permission helpers.

Existing credential scopes remain narrowing gates. Human login sessions and
service tokens carry the full scope set so RBAC permissions are authoritative;
existing API tokens and paired devices still narrow what their credential may
do. Service identities cannot use human-only routes such as connections, API
token management, pairing, user preferences, organization creation,
membership management, ownership transfer or service-identity management.
Installation settings, provider credentials, TLS, backups, diagnostics, audit
and device/token management require the installation owner.

## 4. Service identities and delegated execution

A service identity belongs to one organization and receives organization roles
and optional project roles. Its token has explicit scopes limited to `read`,
`run` and `approve`, defaults to `read run`, and expires after 90 days by
default. It cannot receive `admin` or audit scopes. Tokens are stored only as
hashes and show a short prefix.

Rotation revokes the previous token and returns a new raw token once.
Revocation or disabling the identity blocks authentication immediately. Runs
started by a service token record `initiated_by_user_id` as the delegating
human and `executing_service_identity_id` as the service identity. Service
identities never inherit a human user's permissions automatically.

## 5. Migration and recovery

`SecurityStore.InitializeRbac` creates the RBAC tables and bootstraps the
default organization and owner assignment in one transaction. Repeated starts
are idempotent. Existing accounts, sessions, projects, runs, artifacts, audit
history, vault contents and device pairings are preserved. `ProjectStore`
adds `projects.organization_id` and backfills existing rows to `org_local`;
project backup restore also assigns restored projects to `org_local`.

Ownership transfer routes keep at least one organization owner and one project
owner. The last owner cannot be removed or demoted through member routes.
Audited mutations carry rollback actions so a failed audit write restores the
previous state.

## 6. API routes

- `GET/POST /api/organizations`, `GET/PATCH /api/organizations/{organizationId}`
- `GET/POST /api/organizations/{organizationId}/members`,
  `PUT/DELETE /api/organizations/{organizationId}/members/{userId}`
- `POST /api/organizations/{organizationId}/users`
- `POST /api/organizations/{organizationId}/ownership`
- `GET/POST /api/organizations/{organizationId}/service-identities`,
  `GET/PATCH/DELETE /api/organizations/{organizationId}/service-identities/{serviceIdentityId}`,
  `POST .../rotate`, `PUT .../roles`
- `GET /api/projects/{projectId}/members`,
  `PUT/DELETE /api/projects/{projectId}/members/{userId}`
- `PUT/DELETE /api/projects/{projectId}/service-identities/{serviceIdentityId}`
- `POST /api/projects/{projectId}/transfer`

`GET /api/auth/me` returns `permissions`, `principalType`,
`serviceIdentityId`, `delegatedByUserId` and visible `organizations`.

## 7. Out of scope

Custom roles, SSO or self-service registration, a general ABAC/policy language
and automatic human-to-agent privilege inheritance are not part of this design.
