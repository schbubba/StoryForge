# Administrator guide: organizations, members and roles

This guide is for organization Owners and Administrators who manage people,
projects and workflow access. It covers the current organization and project
features. Installation-level settings (host, TLS, backups, audit, API tokens,
devices) belong to the installation owner; see the
[operator guide](operator-guide.md).

Status: current flows checked against the source tree, API contract and UI
routes on 2026-12-23. Features that are API-only or not yet built are marked.

## Roles and permissions

StoryForge has five built-in roles at both organization and project scope. An
organization role applies to every project in that organization; a project
role adds permissions on one project. Grants are additive and there are no
explicit deny grants. The host enforces permissions, not role names.

| Role | Main abilities |
|---|---|
| **Owner** | Every organization and project permission, including organization removal and ownership transfer. Each organization and each project keeps at least one Owner. |
| **Administrator** | Every organization and project permission except `organization.ownership.transfer` and `organization.remove`. |
| **Manager** | Organization read and member read; create and manage projects, archive/restore, project members, export, connection management; workflow read/write/execute; artifact read/write; approval review. |
| **Contributor** | Organization read; project read/export; connection read; workflow read/execute; artifact read/write; manage own connection. |
| **Viewer** | Organization read and member read; project read and member read; workflow read; artifact read; connection read. |

Installation permissions (`installation.read`, `installation.manage`,
`auth.manage`, `audit.read`, `audit.export`, `audit.manage`) belong only to the
installation owner. No organization or project role grants them.

Credentials narrow what a role allows: a service identity or API token can
only do what its role allows and what its token scopes allow. The full matrix is
in [Organization-aware roles and RBAC](design/organization-rbac.md).

## Organizations

Open **Organizations** in the navigation.

- **Create:** any active human user with an unbound session can create an
  organization in **Create organization** and becomes its first Owner. The new
  organization becomes the active organization. Service identities and
  organization-bound tokens cannot create organizations.
- **Switch:** use the **Organization** selector in the header, or the
  organizations page. Switching to a disabled organization returns 409; a
  removed organization is not visible.
- **Profile:** Owners and Administrators can update the name and description.
- **Lifecycle states:** `active`, `disabled` and `removed`.
  - Disabling blocks access to the organization's projects and work resources,
    fails authentication for credentials bound to it and revokes its service
    tokens. Members with read or management permissions can still read the
    organization and re-enable it.
  - Removing is a soft removal. Projects, runs, artifacts, memberships and role
    assignments stay stored for recovery and audit, but the organization is
    hidden (404 by direct ID) and cannot change state. Removal revokes pending
    invitations, service identities and service tokens and purges the
    organization's business operations rows in one transaction. Only an Owner
    can remove an organization; `org_local` cannot be removed.

## Onboarding checklist and recovery

When the selected organization is active, the **Organizations** page shows an
**Organization setup** checklist. Each step uses live data and links to the
related section, Settings or Workflows. The checklist tracks the profile
description, another member or pending invitation, member or service identity
roles, host readiness, and whether a project or workflow run exists. Dismissal
is stored in the browser for that organization only. A disabled organization
hides the checklist.

Destructive lifecycle actions (disable, enable, remove) and ownership transfer
show a confirmation dialog with the consequences and a cancel action. Leave
organization also requires confirmation. Error notices give a recovery hint
to check the current state and retry. Failed form saves keep your entries and
failed organization switches keep the previous active organization.

## Members, users and invitations

The **Organizations** page manages membership for the active organization.

- **Create a user:** Owners and Administrators can create an additional local
  user with a login name and password of 12 or more characters. A user account
  is installation-wide but gains access through organization membership.
- **Invite:** invite an existing local user by login name or user id and choose
  one or more organization roles. The invited user sees pending invitations in
  the organizations page and can accept or reject them; the organization can
  revoke a pending invitation. Accepting grants the roles at once.
- **Change roles or remove a member:** Owners and Administrators manage member
  roles and removal. The host refuses a change that would leave an organization
  without an Owner.
- **Transfer organization ownership:** only an Owner can transfer ownership to
  another active member. The transfer is audited.
- **Leave an organization:** a non-owner member can leave from the profile card
  after confirmation. The member must transfer owned projects first, and the
  organization Owner must transfer organization ownership before leaving. The
  route is `POST /api/organizations/{organizationId}/leave`; it returns `409`
  while ownership transfer is needed and `204` after the member leaves. Leaving
  revokes the member's roles in that organization only and writes a member
  removal audit event. An administrator must invite the user again to return.
- **Pending invitations:** an invitation stays pending until accepted,
  rejected, revoked by the organization, or the organization is removed.
  Pending invitations for a disabled organization stay hidden until it is
  enabled again.

A credential bound to one organization sees and responds to invitations only
for that organization; it cannot switch organizations or create organizations.

## Projects and project access

Open **Projects** to create and manage projects. Every project belongs to one
organization.

- Owners, Administrators and Managers can create projects. Any project member
  can open it.
- The project page has an overview, files/uploads, runs, approval queue,
  deliverables, artifact versions and export.
- Manage **project members and roles** on the project (Owners, Administrators
  and Managers can manage project members). Project roles add permissions on
  that one project on top of organization roles.
- Owners and Administrators can transfer project ownership to another member.
  A project keeps at least one Owner.
- **Archive and restore** a project. An archived project cannot start runs until
  it is restored. There is no hard-delete route.
- **Uploads** attach files as artifact references for run inputs. Uploads are
  limited to 25 MiB with an extension allowlist and content check.
- **Project connection grants and defaults:** grant a user's connection to the
  project and choose a default provider for a service kind. Project grants are
  managed by project members with the right permission; secrets stay in the
  runtime vault.
- **Project backup and restore** are CLI operators' tools, not a UI action:
  `StoryForge.App project backup` and `project restore`. See the
  [operator guide](operator-guide.md#backups-and-restore).

## Workflow builder and organization packages

Open **Workflow builder** from **Workflows > New workflow**, or copy a visible
package into a draft.

- Drafts and published packages belong to the active organization. The builder
  lists only the active organization's drafts; another organization's draft or
  package returns 404.
- Owners, Administrators and Managers can create, save, delete, import and
  publish drafts (`workflow.write`). A read-only session can browse, validate
  and export saved drafts and can start a draft test run when it has project
  workflow execute permission.
- A published organization package is immutable at
  `<data>/workflows/<organizationId>/<id>-v<version>/`. Publishing an existing
  id@version, an existing package directory or an installation package id
  returns 409 Conflict. Change the version and publish again.
- Installation packages under the host `--workflows` directory are shared with
  every active organization and are read-only in the catalog. To make a legacy
  builder-published package organization-owned, stop the host, move its package
  directory into `<data>/workflows/<organizationId>/` and start the host.
- Existing runs and projects keep their package snapshots. New runs can select
  any published version visible in the active organization.

The full authoring guide is in [Workflow builder](workflow-builder.md); package
format is in [Declarative workflow packages](design/declarative-workflows.md).

## Agents

Owners and Administrators manage organization agents in the **Organizations**
page **Agents** section (`organization.agents.read` and
`organization.agents.manage`). An agent links one to one to a service identity
and stores a declarative profile with immutable Markdown instruction revisions
and SHA-256 hashes.

- Create, update, rotate token, disable, enable and revoke agents. There is no
  hard delete.
- Agent tokens carry only `read` and `agent` scopes and act only in the bound
  organization. Project roles decide what the agent may read or execute.
- Agents can read project data and artifacts and execute workflows when they
  have `workflow.execute`; they can start runs, create and cancel batches and
  start draft tests. They cannot approve, export, create or change projects or
  uploads, manage the installation or directly write artifacts.
- Approval decisions are human-only. The host does not run an autonomous agent
  loop; agent instructions are stored text and are never executed or added to
  step prompts.
- Run detail records the agent id, display-name snapshot, instruction revision
  and instruction SHA-256 when an agent token starts the run. A historical
  instruction revision is available from the run detail, with an unavailable
  state after an owner reset.

See [Declarative agents](design/declarative-agents.md).

## Service identities

Organization-owned service identities are non-human principals with a token
prefixed `sf_svc_...`. Owners and Administrators manage them in the
**Organizations** page or through the host API.

- **Create** with `POST /api/organizations/{organizationId}/service-identities`
  and a body such as `{"name":"workflow-runner","roles":["manager"],"scopes":["read","run"],"expiresInDays":90}`.
- **Organizations page:** Owners and Administrators manage service identities in
  the **Service identities** section (`organization.service_identities.read` and
  `organization.service_identities.manage`). The card lists identities, creates
  one with organization roles, token scopes and expiry, edits name and
  description, updates organization roles, assigns or removes project roles,
  rotates a token and revokes the identity after confirmation. A new or rotated
  token is shown once; **Dismiss token** removes it from the page. Agent-linked
  identities are read-only here and link to the Agents section.
- **Scopes:** service identities support only `read`, `run` and `approve` (default
  `read run`). They cannot receive `admin` or audit scopes and cannot use
  human-only routes such as token management, pairing, preferences,
  organization lifecycle, invitations, membership management, ownership
  transfer or service-identity management.
- **Roles:** assign organization roles and project roles. Use `manager` when the
  identity must create projects and run workflows; use `viewer` plus a project
  role for existing projects only.
- **Rotate** with `POST /api/organizations/{organizationId}/service-identities/{serviceIdentityId}/rotate`.
  The response returns the new token once and revokes the previous token.
- **Revoke** with `DELETE /api/organizations/{organizationId}/service-identities/{serviceIdentityId}`
  or from the Organizations page; authentication fails on the next host request.
  Revoked identities cannot be changed or re-enabled. Tokens expire (default 90
  days).
- A run started by a service token records the delegating human separately from
  the service identity. Agents link to a service identity for their tokens.

The [MCP gateway setup](install-and-upgrade.md#optional-mcp-gateway) has a
worked service-identity example for automation.

## Operations and business data

Open **Operations** for the active organization to work with:

- operations and their versioned definitions, typed records, links and timeline;
- work items, queues, assignments, dependencies and decisions;
- commitments, risk and breach views, calendars, resources and reservations;
- rules and triggers with retries and visible failures;
- integration connections, inbound endpoints, action outbox and exceptions;
- saved views, bounded JSON/CSV exports and summary reports.

Organization time zone and calendars affect rules and commitments. Organization
removal purges its operations rows; `--reset-owner` clears all operations data
and keeps project and run data. See the
[Business operations layer design](design/business-operations-layer.md).

## Document reports

Document reports are versioned XLSX, DOCX and PDF outputs generated from
published definitions and templates. They are separate from the existing
project Markdown export and Operations JSON/CSV exports, which keep their
current behavior.

- **Permissions:** `reporting.read` lets a member view definitions, templates,
generation history, lineage and downloads. `reporting.generate` lets a human
member preview and generate reports in the scope they can access.
`reporting.manage` lets Owners and Administrators publish/archive templates and
definitions and manage organization branding. Agent tokens and service
identities cannot manage or generate reports; agents with the `read` scope can
read reporting data only where their role allows. Cross-organization and
cross-project resources return 404.
- **Organization reports:** open **Reports** (`/reporting`) to manage
  organization-scoped definitions, templates, branding and generation history.
  **Operations > Reports** links to this page when the member can read reports.
  Organization report outputs are organization-owned documents, not project
  artifacts, and stay protected by reporting permissions.
- **Project reports:** a project's **Reports** section
  (`/projects/{projectId}#project-reports`) lists published project definitions
  and lets members preview and generate reports. A project can pin an allowed
  published organization template; otherwise it uses the published default
  template. Project deliverables link to the same section.
- **Publish a template or definition:** in **Reports**, create a template draft
  (page settings, typography, header/footer, allowed blocks and optional
  validated logo asset), save it and **Publish** it. Then create a report
  definition draft with a scope (organization or project), formats, bindings to
  allowlisted data providers and sections, pin a published template version and
  **Publish** the definition. Published versions are immutable and archived
  instead of edited in place; create a new version for changes. Existing
  generations keep reporting the old versions.
- **Generate and download:** preview evaluates a definition against current
  data with bounded rows and redacted sensitive columns. Generate creates a
  durable job; generation history shows state, renderer version, output version,
  lineage and safe errors, and a completed version can be downloaded. Refresh
  captures current data as a new version linked to the previous generated
  document; Regenerate uses the stored snapshot and reuses a matching output
  version. Report-generated project artifacts remain subject to optional
  artifact review; existing QA/export gates exclude report-generated rows.
- **Limits and retention:** report tables are capped at 1,000 rows per binding
  by default (5,000 maximum) with a visible truncation note and warning code.
  Input snapshots are bounded, stored in `reporting.db` and expire after 30
  days. PDF rendering uses the bundled Chromium headless shell and a 768 MB
  worker cap. There is no report scheduler, workflow trigger or external
  delivery in this release.
- **Backup and restore:** Reporting data is part of the encrypted full-instance
  backup: `reporting.db` and the organization document tree (`organizations/`)
  are included along with project artifacts under `projects/`. The partial
  Settings host backup does not cover Reporting data. Snapshot cleanup is
  manual and runs through the operator CLI; see the
  [operator guide](operator-guide.md#document-reporting-backup-restore-and-cleanup).

## Security and audit for administrators

- Every request acts for one human user or service identity. Host checks both
  role permissions and credential scopes. Resources outside the active
  organization return 404; a visible resource without permission returns 403.
- Security-relevant organization, membership and role changes write to the
  separate append-only audit trail (`audit.db`). The installation owner queries,
  exports, verifies and purges it; organization roles do not grant audit
  access.
- Service identity and agent tokens are secrets. Store them in a secret store,
  never in workflow packages, repositories or chat.
- There is no custom role editor, field-level permission or cross-organization
  sharing in this release.

## Not yet available in this release

The following planned work is not complete; do not rely on it yet:

- Full-instance backup scheduling and retention are configured through host
  configuration/environment variables, not the UI. Settings > Partial host
  backups remains a partial on-demand host backup. See
  [Full-instance backup and restore](install-and-upgrade.md#full-instance-backup-and-restore).
- Release signing hooks and a manual verified update-check CLI exist, but there
  is no production code-signing certificate, no background update check and no
  automatic install. A manual screen-reader accessibility walkthrough remains
  open.

For installation tasks, recovery and runbooks, see the
[operator guide](operator-guide.md). For support and severity definitions, see
[Support model](support.md).
