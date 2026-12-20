# Workflow organization scoping

Status: design decision for issue #816. This document defines the rule.
Implementation is split into the follow-up issues in §12. Catalog and builder
scoping, run resolution, and migration, backup and upgrade preservation are
implemented; the remaining issues stay tracked there.

Related documents: [MCP server](mcp-server.md),
[organization and RBAC](organization-rbac.md),
[declarative workflow packages](declarative-workflows.md),
[target architecture](architecture.md), and the
[workflow builder guide](../workflow-builder.md). The archived issue scope is in
[workflow-organization-scoping.md](../research/workflow-organization-scoping.md).

## 1. Decision

Use two workflow scopes:

- **Installation packages** are shipped with StoryForge or placed in the
  configured workflow root by the operator. Every active organization sees
  them. The API never changes them.
- **Organization packages** are published through the workflow builder. Each
  package belongs to exactly one organization and is visible only in that
  organization. Every draft also belongs to exactly one organization.

The host filters the catalog by the caller's active organization. The MCP
gateway keeps using the host catalog and adds no filter. Cross-organization
sharing is an explicit export and import into the target organization.

## 2. State before organization scoping

This baseline behavior motivated the decision.

| Area | Baseline behavior |
| --- | --- |
| Catalog discovery | `WorkflowApiService.List` and `Find` call `WorkflowPackageLoader.Discover` on one `--workflows` root. Every valid package under that root is returned to every caller who passes the route permission. |
| Draft storage | `WorkflowBuilderService` stores drafts as `<DataDirectory>/workflow-builder/drafts/<draftId>.json`. The directory has no organization segment. Any caller who can pass the draft route can list every draft. |
| Publish | A draft is written to `<WorkflowsDirectory>/<id>-v<version>/`. The package id and version must be unique in that one root. There is no owner record. |
| Copy, import and export | A draft can copy any published package. Import creates a draft from a zip. Export returns canonical package files. None of these paths carries or checks an organization. |
| Run start and batches | `WorkflowRunApi.StartAsync` and `BatchService.StartAsync` discover the package from the single root before they resolve the project. The project belongs to one organization, but package lookup is global. |
| Draft test run | The route checks `workflow.execute` on the selected project, then materializes the draft from the global draft store. It does not check that the draft belongs to the project's organization. |
| Route policy | Workflow and builder routes use `RbacScopeKind.AnyOrganization`. `HasAnyPermission` uses the active organization and also accepts matching project grants for project-scoped permissions. The permission gate is active-organization aware; the data behind it is not scoped. |
| Builder mutation gate | Create, update, delete, import and publish also require the `admin` credential scope. Service tokens have only `read`, `run` and `approve`, so they cannot author or publish. |
| Installer layout | Before #832, `install.sh` and `install.ps1` passed `--workflows <version>/workflows`, builder packages lived inside one installed version directory, and host backups did not include workflows or drafts. Upgrades now preserve legacy workflow directories and host backups include organization packages and builder drafts. |
| MCP | `list_workflows` calls `GET /api/workflows`. `get_workflow` calls `GET /api/workflows/{id}/{version}`. Resources come from the list result. The gateway has no filter. A service identity token is bound to one organization. |

The workflow permissions are `workflow.read`, `workflow.write` and
`workflow.execute`. All built-in roles have `workflow.read`. Owner,
Administrator and Manager have `workflow.write`. Owner, Administrator, Manager
and Contributor have `workflow.execute`. `workflow.write` is not in
`RbacPermissions.ProjectScoped`, so only an organization role can grant it.
The permission matrix in [organization-rbac.md](organization-rbac.md) omits the
`workflow.write` row even though `RbacCatalog` grants it to Manager and above.
Implementation must fix that row.

## 3. Options

| Option | Isolation | Existing installs | Main trade-off |
| --- | --- | --- | --- |
| A. Global catalog | None. All organizations see all published packages and all drafts. | No migration. | One tenant can read another tenant's workflow definitions, prompts and metadata. Publishing one `id@version` blocks every other organization. This does not match the organization security boundary. |
| B. Organization-owned packages with a shared installation catalog | Installation packages are shared. Builder packages and drafts belong to one organization. | Installation packages remain visible to all. Drafts move to `org_local`. Legacy custom packages stay shared until an operator moves them. | The catalog needs two roots, a merged view, ownership rules and per-organization RBAC checks. Cross-organization reuse needs export and import. |
| C. Published-only visibility with organization-scoped drafts | Drafts are isolated. All published custom packages remain global. | Drafts move to `org_local`. No package migration. | Draft confidentiality improves, but publishing one organization's workflow exposes its definition, prompts and metadata to every organization. Publish conflicts between organizations remain. |

**Recommendation: option B.** The organization is the tenant and security
boundary in [organization-rbac.md](organization-rbac.md). Drafts and custom
published packages contain organization-authored content, so both must have an
owner. Shipped packages are product baseline content and stay shared. Option C
closes only the draft leak. Option A leaves both leaks and adds cross-tenant
publish collisions.

## 4. Visibility and ownership rule

### 4.1 Package scopes

Every valid package has one of these scopes:

- **`installation`**: a package under the configured `<WorkflowsDirectory>`.
  This root holds shipped packages and packages the operator installs. Every
  active organization sees these packages. API routes cannot write, edit or
  delete them.
- **`organization`**: a package under
  `<DataDirectory>/workflows/<organizationId>/`. One organization owns it.
  Only that organization sees it.

The scope comes from the directory that holds the package. Draft JSON, package
YAML and exported archives never carry ownership. No client can set the owner.

### 4.2 Ownership rules

1. Within one active organization's visible catalog, a workflow id has one
   owner. It is either an installation id or an organization id.
2. Drafts have no package owner until publish. The first publish of an id that
   is not in the visible catalog creates an organization-owned id. The
   publishing organization owns that id and all later organization versions of
   it.
3. Installation workflow ids are reserved. An organization publish that uses an
   installation workflow id returns `409` and tells the author to choose a new
   id. An organization cannot add a version to a shipped workflow.
4. Additional versions of an organization-owned id are allowed for the owning
   organization only. Published versions stay immutable. A duplicate
   `id@version` returns `409`.
5. Different organizations can each own a workflow with the same id. Their
   catalogs are separate. Exporting from one and importing into another creates
   a draft for the target organization; publishing there creates the target
   organization's own id.
6. If an operator later installs an installation package with a workflow id
   that matches an organization-owned workflow id, the whole workflow id is
   hidden in that organization's catalog. All versions of the id are omitted,
   detail and run lookup for every version return `404`, and a diagnostic
   reports the collision. The host does not pick one owner. Existing run
   snapshots are not affected.
7. Shipped or operator-installed packages are visible to every active
   organization. Operators must keep tenant-specific content out of the
   installation root.

### 4.3 Active organization

All workflow catalog and builder requests use the caller's effective active
organization, resolved by the host. The client does not pass an organization
id for these routes. If the caller has no active organization, the host returns
`403`.

In `LocalOwner` mode there is one implicit owner and no organization switcher.
The effective organization is `org_local`, which `user_local_owner` owns. The
catalog shows installation packages plus `org_local` packages. Builder drafts
and publishes belong to `org_local`. The same rule applies to a tokenless
loopback MCP client.

A package or draft owned by another organization is indistinguishable from a
missing one: list routes omit it and direct requests return `404`. A user who
switches the active organization receives that organization's catalog and
drafts on the next request. The installation owner gets no implicit cross-org
catalog access.

## 5. Permissions and RBAC

Keep the existing permission identifiers. Do not add a new role.

| Action | Permission | Scope | Credential gate |
| --- | --- | --- | --- |
| List catalog, list templates, list versions, validate a package or draft, list/read/export drafts | `workflow.read` in active org | Organization role in active org | `read` |
| Read package detail or export a published package | `workflow.read` in active org | Organization role in active org, or a project grant in the active org | `read` |
| Create, update, delete, import or publish a draft | `workflow.write` in active org | Organization role in active org | `admin` |
| Start a run, batch or draft test run | `workflow.execute` on the project | Project or organization role for the project organization | `run` |
| Read workflow contracts | `workflow.read` in active org | Organization role in active org | `read` |

Rules and consequences:

- Catalog list and builder routes must check an organization permission in the
  active organization. A project-level grant does not open the catalog list,
  builder, drafts or versions.
- Package detail and package export keep the existing project-role path.
  Project and run deliverable views call package detail, so a project-level
  `workflow.read` grant in the active organization may read published package
  detail and export from the active organization's visible catalog. This does
  not open the catalog list, builder or drafts. It avoids a UI regression for a
  project-only role.
- Project-level `workflow.execute` remains for project run routes.
- Add or rename an active-organization policy helper for workflow routes.
  `AnyOrganization` already uses the active organization but also accepts
  project grants for project-scoped permissions. Catalog list and builder
  routes need the organization-role check only. Package detail and export keep
  the active-organization check with the project-role path.
- The existing `admin` scope gate remains on builder writes. Service tokens and
  MCP credentials never have `admin`, so they can never author or publish.
  MCP stays read and run only.
- Run start, batch start and draft test keep the project check. The project
  organization is the package scope for the request.
- `workflow.write` stays organization-scoped. A project role cannot grant
  publishing.
- Denied attempts keep the existing audit and error format. Cross-organization
  lookups return `404`; missing permission returns `403`.

## 6. Storage and catalog resolution

### 6.1 Layout

```text
<WorkflowsDirectory>/                         # installation catalog, shipped or operator-installed
  <id>-v<version>/

<DataDirectory>/
  workflows/
    <organizationId>/                         # packages published by this organization
      <id>-v<version>/
  workflow-builder/
    organizations/
      <organizationId>/
        drafts/<draftId>.json
        tmp/                                  # draft validation and test materialization
```

The organization segment comes from the resolved active organization for user
requests, or from the bound organization for a service token. Validate the
segment and keep every write inside that organization's root. Request bodies,
draft ids, package ids and archive paths never choose the segment.

Moving organization publications into `<DataDirectory>` also makes them survive
an application upgrade and fit host backups. The installation root remains
read-only through the API.

### 6.2 Merged discovery

Add a catalog layer in the App that discovers both roots for the active
organization and returns one merged list. Keep `WorkflowPackageLoader`
per-directory; it does not need to know about organizations.

- Package summaries and details get a read-only `scope` field:
  `installation` or `organization`. The existing `path` stays relative to the
  owning root, so the API never exposes an absolute path or another
  organization's directory.
- Diagnostics come only from the visible roots. Duplicate identity collisions
  across roots fail closed as described in §4.2.
- `GET /api/workflows`, `GET /api/workflows/{id}/{version}`, package export,
  `GET /api/workflow-contracts` and the builder version list use the merged
  catalog. A lookup in another organization returns `404` and no diagnostics
  from that organization.
- `POST /api/workflows/validate` must resolve package-relative paths only in
  the active organization's visible roots. Add an optional `scope` field
  (`installation` or `organization`, default `installation`) to
  `WorkflowValidationRequestDto`. It selects the root in the active
  organization's visible catalog. Reject an unknown scope, an unavailable root
  or a path that leaves the root with `400`. Console commands that take
  `--workflows` keep operating on the installation root only.

### 6.3 Publishing, copy, import and export

- **Publish.** Validate the draft, check the merged catalog, and write
  `<organizationId>/<id>-v<version>/` atomically. A first publish creates an
  organization-owned id. An additional version is allowed only when the active
  organization already owns the id. Reject an installation id, an existing
  `id@version`, or an existing target directory with `409`. Published packages
  stay immutable.
- **Copy to builder.** A draft can copy a visible installation package or a
  package owned by the active organization. The new draft belongs to the active
  organization.
- **Import.** A zip becomes a draft in the active organization. Import never
  publishes and never grants ownership to the source organization.
- **Export.** Export works for a visible published package or a draft. The zip
  stays a canonical package with no owner metadata. Re-importing into another
  organization is an explicit copy; publish rules in §4.2 apply there.
- **Versions.** The builder version list shows visible installation versions
  and versions owned by the active organization, each with `scope`. Publishing
  checks conflicts against both sets.
- **Draft lifecycle.** Draft list, read, update, delete, validate, export and
  publish only look in the active organization's draft directory. A draft from
  another organization returns `404`.

## 7. Runs, batches and snapshots

- Resolve the project before the package. The project must be visible and
  active in the caller's active organization. Then resolve `workflowId` and
  `version` in that project organization's visible catalog.
- A package from another organization behaves like a missing package: `404`.
  Apply the same rule to `POST /api/runs`, batch start and draft test runs.
- A draft test run must use a draft owned by the project's organization. The
  draft test version suffix check uses the project organization's visible
  catalog so a test version stays distinct from published versions. Test runs
  still do not publish or change the catalog.
- The snapshot step does not change. The host copies the chosen package into
  `projects/<projectId>/packages/sha256/<hash>/` and records the hash. Retry and
  resume use the stored snapshot and never re-resolve the catalog.
- Existing runs and projects keep their snapshots and continue to work. Retry,
  resume and artifact reads use the stored snapshot and do not resolve the
  catalog. If a package later disappears from the catalog, those operations
  continue to work. A new run or batch cannot start.
- Disabling an organization blocks access through the existing project rules.
  Re-enabling it restores access to its catalog, drafts and projects. Removing
  an organization is a soft removal; keep its workflow directories for recovery
  and audit, and never show them to another organization.

## 8. Existing packages, migration and backups

### 8.1 Existing drafts

On host start, before serving requests, move each valid file from
`<DataDirectory>/workflow-builder/drafts/` to
`<DataDirectory>/workflow-builder/organizations/org_local/drafts/`. Use
per-file moves, never overwrite an existing target, and leave files with
invalid draft-id names untouched with a diagnostic in the log. A crash can be
retried safely because moved files are no longer in the legacy directory.
Remove the legacy directory when it is empty. Draft JSON needs no new field.

### 8.2 Existing published packages

Existing packages in `<WorkflowsDirectory>` have no origin record. The host
cannot reliably separate shipped packages from packages published by the
builder. Treat every existing package in that root as `installation` scope.
This preserves access for every current user and does not hide shipped
packages from new organizations.

Document an operator procedure for a legacy custom package that should become
organization-owned: stop the host, move its directory from the installation
root into `<DataDirectory>/workflows/<organizationId>/`, and start the host.
Do not edit a package in place. Existing run snapshots stay unchanged.

The installer previously pointed `--workflows` at a version directory.
Publishing no longer writes there. The installer now copies missing workflow
directories from the previous version into the new version before switching
`current`, so an upgrade does not strand legacy builder-published packages in
an old version folder.

### 8.3 Backups

Host backup and restore must include `<DataDirectory>/workflows` and
`<DataDirectory>/workflow-builder` (excluding `tmp`). Organization ids are stored
in `app.db` and `runs.db`, which travel in the same backup, so restored package
directories keep their owners. Project export stays project content plus
snapshots; it does not include organization drafts or other projects.

No database table is needed for workflow ownership. The directory root is the
authority. This avoids an ownership table that can drift from disk.

## 9. UI behavior

- The catalog and workflow builder render only the server-returned active
  organization catalog. They show a scope label from the new `scope` field so
  users can tell shared installation packages from organization packages.
- The builder draft list and version list are scoped to the active
  organization. Copy and import wording says that publishing makes the package
  available to this organization only.
- On an active-organization switch, cancel or invalidate cached workflow,
  draft and version queries and refetch before showing data. Never keep one
  organization's catalog cache while another organization is active.
- Keep existing read-only states and permission checks. Builder write controls
  still require `workflow.write` and the existing scope gate.
- Show `404` as not found for a cross-organization package or draft and a clear
  message for `409` installation-id and duplicate-version conflicts.

## 10. MCP behavior

MCP adds no organization filter and needs no new workflow code.

- `list_workflows` keeps calling `GET /api/workflows`. For an
  organization-bound service token or OAuth session, the host returns
  installation packages plus packages owned by that organization. Another
  organization's packages and all drafts are absent.
- `get_workflow` and workflow resources keep calling
  `GET /api/workflows/{id}/{version}`. A package from another organization
  returns the host's `404`; the gateway maps it like a missing package.
- `resources/list` and resource templates come from the host list result. They
  cannot expose a package the host did not return.
- A service identity token and a remote MCP delegation stay bound to their
  organization. MCP never switches organizations. Any short gateway cache must
  be keyed by caller and organization, or be disabled, so one caller's catalog
  cannot answer another caller's request.
- Start-run and artifact flows already use the project organization on the
  host. A cross-organization workflow or project returns `404`.
- The gateway still has no workflow-authoring or publish tools, and MCP
  credentials have no `admin` scope.

The MCP acceptance scenario gains one check: an organization-bound token sees
installation packages and its own published workflows only, and a token from a
second organization gets `404` for the first organization's workflow.

## 11. API and error behavior

| Situation | Result |
| --- | --- |
| No active organization | `403` on catalog and builder routes. |
| Caller lacks the route permission in the active organization | `403`. |
| Package or draft belongs to another organization | `404`, same body as a missing resource. |
| Publish reuses an installation workflow id | `409` with a message to choose a new id. |
| Publish reuses an existing `id@version` in the visible catalog | `409 Conflict`. |
| Installation workflow id collides with an organization-owned id after an operator change | The whole workflow id is hidden in that organization's catalog with a diagnostic; detail and run lookup for every version return `404`. |
| Package-relative validation path leaves the selected root | `400`; no absolute path in the response. |

The visible workflow summary and detail add `scope`. `WorkflowValidationRequestDto`
adds optional `scope` (`installation` or `organization`, default
`installation`). Existing fields keep their meanings. OpenAPI and the generated
C# client must be updated with these fields. No new catalog route or
organization-id query parameter is required.

## 12. Proposed implementation issues

These issues are not created on GitHub by this spike. Each can be scoped and
opened separately.

1. **Host workflow catalog and builder organization scoping.** Add the
   installation and organization roots, the merged catalog, per-organization
   draft storage, active-organization permissions, reserved installation ids,
   publish/copy/import/export/validate/version rules, collision handling, the
   `scope` field, and OpenAPI/client updates. Include unit and API tests for
   two organizations. Depends on: nothing.
2. **Organization-aware run, batch and draft-test package resolution.** Resolve
   the project before the package, resolve packages from the project
   organization's catalog, require the draft and project to share an
   organization for draft tests, keep retry and resume snapshot-only, and add
   cross-organization `404` tests. Depends on issue 1.
3. **Workflow data migration, backups and upgrade preservation.** Move legacy
   drafts to `org_local` at startup, document and support moving legacy custom
   packages from the installation root, preserve legacy builder packages across
   install/upgrade, include organization workflows and drafts in host backup
   and restore, and test crash-safe and repeated migration. Depends on issue 1.
4. **UI for organization-scoped workflow catalog and builder.** Show scope
   labels, clear and refetch workflow caches on active-organization switches,
   update copy/import/publish wording and error states, and regenerate UI types.
   Depends on issue 1.
5. **Host and MCP organization isolation acceptance coverage.** Add an end-to-end
   two-organization host test and a host-backed MCP test that confirm the
   gateway passes through the host-filtered catalog and resources without its
   own filter. Depends on issues 1 and 2.
6. **Workflow scoping documentation alignment.** Update the workflow builder,
   declarative workflow, organization RBAC (including the missing
   `workflow.write` matrix row) and MCP text where it still describes a global
   catalog. Depends on issue 1.

## 13. Out of scope

- Cross-organization grants, shared folders or publishing into another
  organization.
- A workflow marketplace, signing or trust policy. See
  [protected-workflows.md](protected-workflows.md).
- Splitting `workflow.write` into separate author and publish permissions.
  Existing roles and `workflow.write` stay in use for this change.
- Deleting or rewriting immutable published versions.
- Migrating existing run snapshots or storing ownership in run rows.
- Organization-aware console commands. The console keeps the installation
  root; the web API and UI use the organization catalog.
