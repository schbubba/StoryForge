# Organization-aware roles and RBAC

Status: implemented in issue #783, extended with organization lifecycle,
invitations and active organization isolation in issue #797. Organization
workflow catalog and builder isolation follows
[workflow organization scoping](workflow-organization-scoping.md). This document
defines the tenant boundary, the permission model, the built-in role matrix,
enforcement, lifecycle, credential scope, migration and service-identity
delegation.

## 1. Model

An **organization** is the tenant and security boundary. Every project belongs
to exactly one organization through `projects.organization_id` in `runs.db`.
The RBAC tables live in `app.db`:

- `organizations`: organization id, name, optional description, owner user id
  and status (`active`, `disabled` or `removed`).
- `role_assignments`: organization-scoped or project-scoped role grants for a
  human user or a service identity. Grants are additive and revocable.
- `organization_invitations`: pending, accepted, rejected or revoked invitations
  for an existing local user. At most one pending invitation exists for one
  organization and user.
- `user_active_organizations`: the active organization selected by a human user.
- `service_identities`: non-human principals owned by one organization.
- `service_identity_tokens`: hashed `sf_svc_...` bearer tokens with scopes,
  expiry, last-use time and revocation time.
- `user_logins`: login name and password hash for additional human users.

Credential tables carry an optional organization binding:
`sessions.organization_id`, `api_tokens.organization_id` and
`pairing_codes.organization_id`. Service identities and service tokens already
belong to one organization. A null binding on an older credential keeps the
user's active organization fallback.

A human user authenticates with a session, device session or API token. A
service identity authenticates with its own service token and records the human
user that created or delegated it separately from the executing service
identity.

The existing installation owner `user_local_owner` owns the default organization
`org_local`. Existing projects are backfilled to `org_local`. A project's
`owner_user_id` and an organization's `owner_user_id` grant implicit Owner
permissions in addition to explicit role assignments.

## 2. Organization lifecycle and active context

An organization is in one of three states:

- `active`: normal operation. Members can use organization and project
  resources. Owners and administrators can manage membership and settings.
- `disabled`: access is blocked for project and work resources. Members with
  organization read or management permissions can still read the organization,
  manage lifecycle and prepare it for re-enable. Bound credentials for the
  organization fail authentication while it is disabled. Service tokens are
  revoked when the organization is disabled.
- `removed`: soft removal. Projects, runs, artifacts, role assignments and
  memberships stay stored for recovery and audit, but the organization is hidden
  from listings (404 by direct ID). Removal revokes pending invitations, service
  identities and service tokens. A removed organization cannot change state.
  `org_local` cannot be removed.

Any active human user with an unbound session can create an organization and
becomes its initial Owner. Service identities and organization-bound
credentials cannot create organizations. The new organization becomes the
creator's active organization.

A human user switches the active organization with
`PUT /api/organizations/active`. If the user has no stored active organization,
or the stored one is disabled or inaccessible, the host uses the first active
accessible organization, normally `org_local`. Switching to a disabled
organization returns 409; a hidden organization returns 404.

`GET /api/auth/me` returns `activeOrganizationId` and, for each visible
organization, `description`, `status`, `isActive` and `roles`. `GET` and `PUT
/api/organizations/active` return the active organization. `PATCH
/api/organizations/{organizationId}` leaves the description unchanged when it is
absent or null, and clears it when it is an empty string.

## 3. Permissions and roles

Permissions are stable identifiers in `RbacCatalog.cs`. Roles are named sets of
permissions; handlers and services check permissions, never role names.

Built-in roles work at both organization and project scope. They cover
organization and project permissions only; installation-level authority is
separate and belongs only to the installation owner `user_local_owner`:

- **Owner**: every organization and project permission, including ownership
  transfer and organization removal.
- **Administrator**: every organization and project permission except
  `organization.ownership.transfer` and `organization.remove`.
- **Manager**: organization read and member read; project create, read, update,
  archive, restore, member management, export and connection management;
  workflow read/write/execute; artifact read/write; approval review; reporting
  read/generate; connection read/manage; calendar read/write/manage.
- **Contributor**: organization read; project read/export; project connection
  read; workflow read/execute; artifact read/write; reporting read/generate;
  connection read/manage; calendar read/write.
- **Viewer**: organization read and member read; project read and member read;
  project connection read; workflow read; artifact read; reporting read;
  connection read; calendar read.

Organization-scoped permissions are checked against organization assignments
only. Project-scoped permissions are checked against the project's organization
roles plus project roles for that project. Organization roles therefore apply
to every project in that organization; project roles add permissions on one
project. There are no explicit deny grants.

Organization creation is a human self-service action: any active human user can
create an organization and becomes its Owner, without an existing organization
role. It is not an installation-scoped permission and is not granted by an
organization role to service identities.

### Permission matrix

Installation-level permissions (`installation.read`, `installation.manage`,
`auth.manage`, `audit.read`, `audit.export`, `audit.manage`) are granted only to
the installation owner. No organization or project role grants them.

| Permission | Owner | Administrator | Manager | Contributor | Viewer |
|---|---|---|---|---|---|
| `organization.create` | self-service | self-service | self-service | self-service | self-service |
| `organization.read` | yes | yes | yes | yes | yes |
| `organization.update` | yes | yes | no | no | no |
| `organization.remove` | yes | no | no | no | no |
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
| `workflow.write` | yes | yes | yes | no | no |
| `workflow.execute` | yes | yes | yes | yes | no |
| `artifact.read` | yes | yes | yes | yes | yes |
| `artifact.write` | yes | yes | yes | yes | no |
| `approval.review` | yes | yes | yes | no | no |
| `reporting.read` | yes | yes | yes | yes | yes |
| `reporting.manage` | yes | yes | no | no | no |
| `reporting.generate` | yes | yes | yes | yes | no |
| `calendar.read` | yes | yes | yes | yes | yes |
| `calendar.write` | yes | yes | yes | yes | no |
| `calendar.manage` | yes | yes | yes | no | no |
| `calendar.connections.manage` | yes | yes | no | no | no |
| `installation.read` | no | no | no | no | no |
| `installation.manage` | no | no | no | no | no |
| `auth.manage` | no | no | no | no | no |
| `connection.read` | yes | yes | yes | yes | yes |
| `connection.manage` | yes | yes | yes | yes | no |
| `audit.read` | no | no | no | no | no |
| `audit.export` | no | no | no | no | no |
| `audit.manage` | no | no | no | no | no |

Owners are the only principals with `organization.remove`. The installation
owner `user_local_owner` also has installation and audit authority through the
separate scope and installation-owner rules.

Reporting permissions follow the reporting design and the Phase 0 decision:

- `reporting.read` is available to every built-in role at organization and
  project scope. Organization document reads require an active organization
  role and `reporting.read`; project membership alone never grants access.
- `reporting.manage` covers definition, template and branding management. It is
  organization-scoped, granted only to Owner and Administrator, and requires a
  human credential.
- `reporting.generate` covers generation, refresh, regeneration and
  cancellation. It is available to Owner, Administrator, Manager and
  Contributor at organization and project scope, and requires a human
  credential. Viewer cannot generate.

Calendar permissions follow the platform calendar design and are human-only:

- `calendar.read` is available to every built-in role at organization and
  project scope. `calendar.write` is available to Owner, Administrator, Manager
  and Contributor at organization and project scope. `calendar.manage` is
  available to Owner, Administrator and Manager at organization and project
  scope. `calendar.connections.manage` is organization-scoped and granted only
  to Owner and Administrator.
- All calendar routes are human-only and deny by default. Service and agent
  credential scopes never grant calendar permissions. Personal calendars are
  owner-only with no manager or administrator backdoor; project calendars also
  require project access; cross-organization or inaccessible ids return 404.

## 4. Membership, invitations and ownership

Owners and Administrators manage organization members and roles through the
member routes. Invitations target an existing local user by `userId` or
`loginName` and carry one or more assignable roles; `loginName` also matches the
installation owner account name. A user sees pending
invitations only for active organizations, and a credential bound to one
organization sees, accepts or rejects only invitations for that organization.
Invitation responses include the invited user's display name and login name:

- An invitation is `pending` until the invited user accepts or rejects it, the
  organization revokes it, or the organization is removed.
- Accepting grants the invitation roles atomically and records
  `organization.invitation.accepted`.
- Rejecting records `organization.invitation.rejected`.
- Revoking records `organization.invitation.revoked`.
- Creating records `organization.invitation.created`.
- A pending invitation is not duplicated for the same organization and user,
  and a current member cannot be invited again.

Ownership transfer requires the new owner to be an active member of the
organization. The route keeps exactly one owner by assigning the previous owner
an assignable non-owner role in the same transaction. The last owner cannot be
removed or demoted through member routes. A removed organization keeps its
stored memberships for audit, but they no longer grant access.

## 5. Enforcement and isolation

`RbacAuthorization.cs` holds one route-to-permission map. The middleware runs
after credential authentication and before endpoint handlers:

- Unknown protected API routes are denied by default.
- A resource or invitation in another organization, a removed organization, or
  a project outside the active organization returns 404 so the API does not
  reveal that it exists.
- A visible resource without the required permission returns 403 with a
  consistent error body.
- Denied attempts are recorded in the audit trail.
- Handlers check body-selected projects and ambiguous artifact, revision, batch
  and export resources with the same permission helpers.

Project and work resources are restricted to the principal's active
organization. A user who belongs to two organizations sees only projects of the
active one; direct project, run, batch, artifact and export IDs from another
organization return 404. Creating a project uses the active organization; an
explicit `organizationId` that differs from the active organization returns 400.
Organization administration routes stay explicit by organization ID so an owner
can update, disable, enable or manage members of an organization before
selecting it as active.

Workflow catalog and builder resources follow the same active-organization
boundary. Installation packages under the configured installation root are
visible to every active organization. Packages published through the workflow
builder and all builder drafts belong to exactly one organization and are
visible only when that organization is active; another organization's package
or draft returns 404. Builder writes require `workflow.write` in the active
organization and the `admin` credential gate. `workflow.write` is
organization-scoped, so a project role cannot grant publishing. Run start,
batch start and draft test runs resolve the project first and then the package
in the project organization's visible catalog. See
[workflow organization scoping](workflow-organization-scoping.md).

Existing credential scopes remain narrowing gates. Human login sessions and
service tokens carry the full scope set so RBAC permissions are authoritative;
existing API tokens and paired devices still narrow what their credential may
do. Service identities and agents cannot use human-only routes such as
connections, API token management, pairing, user preferences, organization
creation, organization lifecycle, invitations, membership management, ownership
transfer, service-identity management, Reporting definition/template/branding
management or report generation. Credential scopes allow `reporting.read` for
`read`, `agent` and `admin` scopes. Service identity and agent scopes (`read`,
`run`, `approve`, `agent`) and audit scopes never grant `reporting.manage` or
`reporting.generate`; only full human sessions and human admin-scoped tokens can
exercise those permissions. Installation settings, provider credentials, TLS,
backups, diagnostics, audit and device/token management require the installation
owner.

The central route policy maps organization document reads
(`GET /api/organizations/{organizationId}/documents`, its artifact version and
content routes) to `reporting.read` with organization scope. The implemented
reporting routes follow the same default-deny map: organization and project
reporting read routes require `reporting.read`; organization definition,
template and branding mutation routes require `reporting.manage` and are
human-only; organization and project generation, refresh, regeneration and
cancellation routes require `reporting.generate` and are human-only. The policy
lives in `RbacAuthorization.Reporting.cs`; an unregistered route stays denied by
default.

## 6. Credential organization binding

A human login session is not bound to one organization and follows the user's
active organization. Other user credentials are bound to the active organization
when they are created:

- An API token created with `POST /api/auth/tokens` stores the active
  organization.
- A pairing code stores the active organization, and the paired device session
  inherits it.
- A service token always belongs to its service identity's organization.

A bound credential cannot switch organizations and cannot see or change
resources outside its organization, even when the user belongs to both. If the
bound organization is disabled or removed, authentication with that credential
fails with 401. Older credentials with no organization binding keep the dynamic
user active organization fallback until they are revoked or reissued.

## 7. Service identities and delegated execution

A service identity belongs to one organization and receives organization roles
and optional project roles. Its token has explicit scopes limited to `read`,
`run` and `approve`, defaults to `read run`, and expires after 90 days by
default. It cannot receive `admin` or audit scopes. Tokens are stored only as
hashes and show a short prefix.

Rotation revokes the previous token and returns a new raw token once.
Revocation, disabling the organization, or removing the organization blocks
authentication immediately. Runs started by a service token record
`initiated_by_user_id` as the delegating human and
`executing_service_identity_id` as the service identity. Service identities
never inherit a human user's permissions automatically.

## 8. Migration and recovery

`SecurityStore.InitializeRbac` creates the RBAC tables and bootstraps the
default organization and owner assignment in one transaction. Repeated starts
are idempotent. It also adds `organizations.description`, the credential
`organization_id` columns and the invitation and active-organization tables to
an older `app.db` without dropping data. Existing accounts, sessions, projects,
runs, artifacts, audit history, vault contents and device pairings are
preserved. Existing credentials keep a null organization binding and follow
the active organization fallback. `ProjectStore` adds `projects.organization_id`
and backfills existing rows to `org_local`; project backup restore also assigns
restored projects to `org_local`.

The local owner reset removes organizations, roles, invitations, active
organization selections, service identities, connections, sessions, devices,
tokens and pairings but keeps project records, runs and artifacts. The default
`org_local` organization and local owner assignment are recreated on the next
start.

Audited mutations carry rollback actions so a failed audit write restores the
previous state. Lifecycle rollback restores the previous organization state,
pending invitations, service identities and service tokens.

## 9. API routes

- `GET/POST /api/organizations`, `GET/PATCH /api/organizations/{organizationId}`
- `GET/PUT /api/organizations/active`
- `POST /api/organizations/{organizationId}/disable`, `.../enable`,
  `.../remove`
- `POST /api/organizations/{organizationId}/leave` (human self-service; removes
  only the caller's membership after ownership transfer checks; `409` while the
  caller owns the organization or one of its projects; audited as
  `organization.member.removed`)
- `GET/POST /api/organizations/{organizationId}/invitations`,
  `DELETE /api/organizations/{organizationId}/invitations/{invitationId}`
- `GET /api/invitations`, `POST /api/invitations/{invitationId}/accept`,
  `POST /api/invitations/{invitationId}/reject`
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
`serviceIdentityId`, `delegatedByUserId`, `activeOrganizationId` and visible
`organizations`. The UI has an **Organizations** page for organization creation,
active organization switching, an active-organization setup checklist, profile
and confirmed lifecycle and leave actions, members and roles, invitations,
ownership transfer, service identities (tokens, organization roles and project
roles) and agents. Agent-linked service identities are read-only in the service
identities section and link to the Agents section. The header has an active
organization selector for human users.

## 10. Out of scope

Custom roles, SSO or self-service registration, a general ABAC/policy language,
hard deletion of removed organizations and automatic human-to-agent privilege
inheritance are not part of this design.
