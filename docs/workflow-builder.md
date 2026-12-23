# Workflow builder

The workflow builder lets a user create, validate, version and publish workflow
packages from the StoryForge app. A user does not need to edit YAML. The canonical workflow package stays the source of truth: the builder writes the
same `workflow.yaml` and model files that the package loader discovers. For a
task-by-task package walkthrough, see the
[workflow authoring guide](workflow-authoring.md).

## Access

The workflow builder is at `/workflow-builder`. The Workflow catalog links to
it with **New workflow** and with **Copy this package to the workflow builder**
on a package detail.

| Action | RBAC permission | Credential scope |
|---|---|---|
| List templates, active-organization drafts and visible published versions; validate a draft; export | `workflow.read` | `read` |
| Create, save, delete, import or publish a draft | `workflow.write` | `admin` |
| Start a draft test run | `workflow.execute` for the project | `run` |

Owner, administrator and manager roles include `workflow.write` by default.
A session without `workflow.write` can browse drafts and published versions,
validate and export saved drafts, and start a draft test run when it has
`workflow.execute`. In the UI, editing controls are disabled in read-only mode.
Saving, creating, deleting, importing and publishing need `workflow.write`.

## Authoring

A draft is stored as JSON under
`<DataDirectory>/workflow-builder/organizations/<organizationId>/drafts/<draftId>.json`.
Published organization packages live under
`<DataDirectory>/workflows/<organizationId>/<id>-v<version>/`. The loader
never discovers a draft. A draft becomes a workflow only when the user
publishes it.

On host start, before requests are served, legacy drafts under
`<DataDirectory>/workflow-builder/drafts/*.json` move one file at a time into
the `org_local` organization draft directory. The migration does not overwrite
an existing target. A file whose name is not a valid draft id stays untouched
and logs a warning. Repeated or interrupted starts retry safely; the legacy
directory is removed when it is empty.

Packages already in the configured `--workflows` installation root stay in
installation scope and remain visible to every active organization. To make a
legacy builder-published package organization-owned, stop the host, move its
package directory from the installation root to
`<DataDirectory>/workflows/<organizationId>/`, and start the host. Existing run
snapshots stay unchanged.

Drafts and builder-published packages belong to the active organization. The
builder lists only that organization's drafts, and a draft or package owned by
another organization returns `404`. Copying a package creates a draft in the
active organization from any package visible to it: an installation package or
one owned by the active organization. Import creates a draft in the active
organization and never publishes or grants ownership to another organization.
Export produces a portable zip with no owner metadata; importing it into
another organization is an explicit copy. The catalog and builder show each
package's `scope` label: `installation` packages are shared with every active
organization, while `organization` packages are visible only to their owner.
See [workflow organization scoping](design/workflow-organization-scoping.md).

1. Start from a template: **Blank workflow**, **Text generation starter** or
   **Draft and review starter**.
2. Copy a published package to start from an existing workflow.
3. Import a workflow package zip as a draft.

The editor has these sections:

- **Workflow profile:** id, name, version, description, category, subcategory,
  schema and optional metadata.
- **Required capabilities:** what the host must provide. Choosing a step type
  adds its capabilities automatically. Do not put provider credentials in a
  workflow. Credentials belong in Connections.
- **Models:** each model has an id, display name, version, kind (`text`,
  `object` or `binary`), description, file path and, for object models, typed
  fields. Field controls depend on the field type. They cover string length,
  number ranges, array limits, array item types and object references.
  Renaming a model id also updates references in inputs, outputs, steps and
  fields.
- **Inputs:** run-start values. Each input points to a model in the package and
  has a name, required flag and description.
- **Final outputs:** each output names a model and reads one step output as
  `<step>.<output>`. Final outputs need schema `storyforge.workflow/v2`.
  Publishing without final outputs gives a warning.
- **Steps:** each step uses a declared step type contract. The editor shows the
  contract purpose, validation rules and typed configuration controls. It
  filters model and connection choices by port kind, prevents dependency
  cycles, and adds dependencies that inputs or conditions imply.
- **Structure and execution order:** shows the dependency order, final outputs,
  conditions and any dependency cycle before publish.
- **Draft test run:** starts a real draft run with supplied inputs (see
  Execution).
- **Published versions:** lists published versions for the workflow id. A user
  can inspect and export any version.
- **Publish lifecycle:** a reminder of the save, validate and publish order; the
  action buttons are at the top of the draft.

Step controls include:

- **Step type and description:** select a contract type. Its required input and
  output ports are added automatically. Optional ports can be added later.
- **Configuration:** text, long text, number, integer, boolean, format select,
  model select or step select as the contract declares. Minimum, maximum and
  default values from the contract appear as help. Template help explains
  `{{name}}` placeholders. Per-step timeouts are not part of the package
  contract; use host runtime limits.
- **Inputs:** choose a workflow input or earlier step output with a compatible
  kind, or select a model directly. A connection sets the input model and adds
  a step dependency. Only choices that cannot create a cycle are shown.
- **Outputs:** select the output port and a model of the port kind.
- **Dependencies:** check the steps that must finish first. Dependencies from
  connections and conditions stay checked.
- **Condition:** optional comparison
  `<step>.<output>[.<field>] <operator> <value>`. Operators are `>=`, `>`,
  `<=`, `<`, `==`, `!=` and `contains`. The step is skipped when the condition
  is false. Numbers, `true`, `false` and `null` are typed values; other text is
  text. The editor adds the source step as a dependency.
- **Connection binding:** for step types that use a connection, set
  `serviceKind` as `<prefix>:<integration-id>`. The operation comes from the
  step contract. Leave it blank to use host provider settings. Credentials are
  never written to the workflow.

## Supported step types

The host step contract catalog (`GET /api/workflow-contracts`) is the
authority. The current catalog includes:

| Area | Step types |
|---|---|
| Text and plans | `text.generate`, `plan.generate`, `text.review`, `text.validate`, `foreach.generate` |
| Deterministic data | `template.render`, `foreach.apply`, `data.select`, `data.collect`, `data.merge`, `evaluate` |
| Media and timeline | `media.generate`, `timeline.build`, `timeline.render`, `svg.sanitize` |
| Packaging | `bundle.package`, `export.package` |
| Human review | `human.approval` |

A step type has versioned ports (`text`, `object` or `binary`), required,
optional or defaulted configuration, runtime capability requirements and
validation requirements. The builder reads these rules from the contract. It
does not carry step-specific logic for one workflow.

## Validation

Validation uses the real package loader. The builder materializes the draft to
a temporary canonical package, then loads it with the same catalog as
published packages. Publish uses the same validation path and refuses a draft
with any error diagnostic.

Diagnostics have a severity, code, message and, when known, a file, model id or
step id. The UI shows workflow diagnostics at the top and anchored diagnostics
on the matching model or step card. Common checks include:

- package identity, version, schema, paths and file rules;
- models, fields, references, constraints and duplicate ids;
- workflow inputs and final outputs;
- step types, ports, connections, configuration, capabilities, dependencies,
  conditions and template placeholders;
- credential-like keys in metadata, configuration or model fields
  (`builder.credential-field`);
- missing final outputs (`builder.no-final-outputs`, warning);
- schema `storyforge.workflow/v1` rules: workflow inputs and final outputs are
  not allowed in v1; models and steps are allowed.

## Versioning and publish

1. Edit the draft and select **Save draft**.
2. Select **Validate** and fix errors.
3. Select **Publish version**. Change the version first when that id@version
   already exists, and use a new id when the id belongs to an installation
   package.
4. Published organization packages are immutable directories under
   `<DataDirectory>/workflows/<organizationId>/<id>-v<version>/`, with
   canonical `workflow.yaml` and model YAML files. Extra allowed package files
   from an import are preserved.
5. Publishing an existing id@version, an existing package directory, or an
   installation package id returns `409 Conflict`. Published versions are never
   overwritten. Different organizations can own the same workflow id in their
   separate catalogs.

The published versions panel lists versions visible to the active organization
newest first, each with its `scope`. A user can view a version, export it as a
zip, or open runs filtered to that version. Installation versions are read-only
and shared; only the owning organization can publish new versions of an
organization package. Existing projects and runs keep their package snapshots.
New runs can select any published version visible in the active organization's
workflow catalog. To publish changes, change the draft version and publish
again.

## Execution

### Draft test runs

**Start draft test run** validates the current draft, materializes it to a
temporary package with version `<version>-draft`, and starts it through the
normal run API (`WorkflowRunApi.StartPackageAsync`). If that id and version are
already published, the builder adds a numeric suffix such as
`<version>-draft-2` so the test version stays distinct. A draft test run:

- needs an active project and `workflow.execute` permission plus `run` scope;
- needs a draft owned by the active organization, which must match the
  project's organization;
- accepts typed test inputs built from the workflow inputs and models;
- runs the normal pipeline and produces normal run records, artifacts and
  events;
- uses a free `-draft` version suffix, so it is distinct from every published
  version;
- is never discovered as a published package and does not change published
  versions.

Open the test run link to inspect status, steps and artifacts like any other
run.

### Published runs

Published packages run through the workflow catalog and normal run APIs. A run
selects `workflowId` and `version`; the host snapshots the package for that
run. Select a published version in the catalog to start a run. To inspect runs
for one version, use **Runs for this version** or `/runs?workflow=<id>@<version>`.

## Import and export

Export returns a portable zip archive encoded as base64 JSON
(`WorkflowBuilderExport`). Import accepts the same shape
(`WorkflowBuilderImportRequest`). The API routes are:

- `GET /api/workflow-builder/drafts/{draftId}/export`
- `GET /api/workflows/{id}/{version}/export`
- `POST /api/workflow-builder/import`

The archive contains canonical package files. Import limits are 500 entries,
2 MiB per file and 10 MiB total. Allowed extensions are `.yaml`, `.yml`, `.md`,
`.markdown`, `.json` and `.txt`. Absolute paths, parent paths and unsafe
entries are rejected. Import validates the package and creates a draft in the
active organization; it does not publish. Extra allowed files are kept in the
draft and exported again. Export contains no owner metadata. A draft or package
owned by another organization is not visible and returns `404`. Publishing an
imported draft follows the publish rules above: an installation id or duplicate
id@version returns `409`.

In the UI, use **Export zip** on a draft, **Export version** on a published
version, and **Import as draft** in the sidebar.

## API routes

All builder routes are in `openapi.app.json` and require RBAC route policies.

| Method | Route | Permission | Scope |
|---|---|---|---|
| `GET` | `/api/workflow-builder/templates` | `workflow.read` | `read` |
| `GET` | `/api/workflow-builder/drafts` | `workflow.read` | `read` |
| `POST` | `/api/workflow-builder/drafts` | `workflow.write` | `admin` |
| `GET` | `/api/workflow-builder/drafts/{draftId}` | `workflow.read` | `read` |
| `PUT` | `/api/workflow-builder/drafts/{draftId}` | `workflow.write` | `admin` |
| `DELETE` | `/api/workflow-builder/drafts/{draftId}` | `workflow.write` | `admin` |
| `POST` | `/api/workflow-builder/drafts/{draftId}/validate` | `workflow.read` | `read` |
| `GET` | `/api/workflow-builder/drafts/{draftId}/export` | `workflow.read` | `read` |
| `POST` | `/api/workflow-builder/drafts/{draftId}/publish` | `workflow.write` | `admin` |
| `POST` | `/api/workflow-builder/import` | `workflow.write` | `admin` |
| `GET` | `/api/workflow-builder/versions/{id}` | `workflow.read` | `read` |
| `POST` | `/api/workflow-builder/drafts/{draftId}/test` | `workflow.execute` | `run` |
| `GET` | `/api/workflows/{id}/{version}/export` | `workflow.read` | `read` |

All workflow catalog and builder routes use the caller's active organization.
Package, draft and version lookups outside the active organization return `404`.
Builder writes also require the `admin` credential scope.
`POST /api/workflows/validate` accepts an optional `scope` (`installation` or
`organization`, default `installation`) to select a root in the active
organization's visible catalog.

## Edge cases and recovery

- **Unsaved changes:** editing a section changes the local draft only.
  **Save draft**, **Validate**, **Publish version**, **Start draft test run** and
  **Export zip** save the draft first in a write session. If the draft has
  unsaved changes, opening another draft, creating another draft or importing an
  archive asks for confirmation first. Cancel keeps the current edits; Discard
  and continue drops them and runs the requested action. The browser also warns
  before a refresh or close while edits are unsaved. The overview shows an
  **Unsaved changes** notice.
- **Save failures:** a failed save keeps the edited draft in the form and shows
the error and request id. Use **Save draft** again after fixing the cause; edits
are not discarded. Draft reads and saves use strong ETags. The builder sends
`If-Match` on each save. If another session saved the draft first, the server
answers `412 Precondition Failed` and the builder keeps your edits in the form.
Copy changes you want to keep, then select **Try again** to reload the latest
saved draft. The builder does not merge the two edits.
- **Stale version data:** switching drafts ignores late version responses from
the previous draft. If you change the workflow id in the profile, the published
versions panel shows which id the current list belongs to and asks you to select
**Refresh versions** for the new id. A version detail clears when that version is
no longer in the refreshed list.
- **Schema v1:** selecting `storyforge.workflow/v1` while workflow inputs or
final outputs still exist shows an immediate warning. Models and steps are
allowed in v1. Remove those fields or change the schema to
`storyforge.workflow/v2` before validating.
- **Import failures:** an unreadable archive, unsafe path, unsupported file,
size limit or invalid `workflow.yaml` shows the server error with a **Try again**
action. The selected archive stays selected and the current draft stays open, so
another draft is not replaced by a failed import. The sidebar lists the allowed
archive files: `.yaml`, `.yml`, `.md`, `.markdown`, `.json` and `.txt`.
- **Draft test prerequisites:** an active project is required. With no active
project, the section links to the projects page; with a project list but no
selected project, it asks you to select one. Invalid typed inputs show inline
field errors and block the request. A failed start shows the error and refreshes
validation diagnostics when the server returned diagnostics; an existing draft
test run stays linked separately.
- **Provider unavailable:** a draft test run can fail before a step completes
  when the selected provider is unreachable, disabled, missing credentials or
  returns an error. The draft stays open with your edits and the error and
  request id stay visible. Check provider readiness and credentials in Settings,
  then start the draft test again. If the failed start returned validation
  diagnostics, fix them before you retry.
- **Publish conflicts:** publishing a reserved installation id or an existing
id@version returns `409` with the server message. The draft stays open with your
edits; choose a new id or version before publishing again. Publish validation
errors show at the top and on the matching model or step cards.
- **Delete:** **Delete draft** opens a confirmation dialog with the draft name.
Cancel leaves the draft and its edits untouched. If deletion fails, the dialog
closes, the draft stays open and the error is shown; delete again to retry.
Published versions stay unchanged after deletion.
- **Read-only sessions:** edit controls, Create draft and Delete draft are not
available; browse, validate and export still work without saving. The publish
lifecycle section explains the restriction instead of showing duplicate action
buttons.
- **Keyboard and focus:** the builder uses one set of Save draft, Validate and
Publish version buttons; duplicate lifecycle buttons are not rendered. Confirm
dialogs trap focus, close with Escape when not busy, and return focus to the
previous control. Validation results and status notices use alert/status roles.

## End-to-end check

1. Open `/workflow-builder`, create a **Text generation starter** draft, set a
   unique workflow id, validate and publish version `1.0.0`.
2. Open the workflow catalog, select the published workflow version and create
   a project.
3. Start a run with a brief input.
4. Open the run page and inspect the step output, run events and artifacts.

For a draft check, use **Start draft test run** on the same draft. The run shows
a `-draft` test version (normally `1.0.0-draft`) and does not create or change
a published version.
