# Project model research

Status: research and design only. This report does not implement a project model
or change runtime behavior. It answers issue #452.

## 1. Executive summary

StoryForge currently treats a workflow package as the top-level unit of work.
A user selects a package, supplies its inputs, and starts a run. The run record
stores the package id, version and directory, but no project. The UI has a
workflow catalog, a run list and a run page; it has no project list or project
page.

The repository already contains two useful pieces for a project model:

- `docs/design/architecture.md` describes a target project service, project
  database and project-scoped artifact paths.
- `StoryForge.Core.Artifacts` already defines project-scoped artifact nodes and
  a lineage graph.

Those pieces are not connected to the current run store or API. The
recommendation is to add a first-class project record, make every new run belong
to one project, and make artifacts project-scoped while keeping workflow packages
global and reusable. The first slice should be additive: add projects and a
nullable `project_id` on runs, backfill existing runs into one legacy project,
and keep the current workflow execution path unchanged.

## 2. Definitions

| Term | Meaning for this design |
|---|---|
| **Project** | A durable container for one body of work. It owns its identity, settings, runs, artifacts and review history. A project can use more than one workflow package over time. |
| **Workflow package** | A portable, declarative definition of a process. It has an id, version, inputs, models, steps and metadata. It is reusable by many projects and is not project-specific. |
| **Workflow run** | One execution of one package version with one set of inputs. A run belongs to one project and pins the package identity and content. |
| **Step** | One operation in a run. A step uses one supported step type and produces named outputs. |
| **Artifact** | A stored result with content, a hash, a media type and lineage. An artifact belongs to a project and may be produced by a run step. |
| **Approval** | A recorded human decision on a waiting run step. It belongs to the run and step, and contributes to the project's review history. |

The important separation is:

```text
Project 1 --- * Workflow run * --- 1 Workflow package version
   |                  |
   |                  +--- * Step attempt
   |                  +--- * Approval
   |
   +--- * Artifact (content + lineage)
```

A workflow package is a definition. A project is an owned body of work. A run is
one execution. An artifact is a result that can outlive the run that produced it.

## 3. Current implementation

### 3.1 A run is the top-level record

`dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs` defines
`WorkflowRunRecord` with `RunId`, `WorkflowId`, `WorkflowVersion`,
`PackagePath`, status, provider, model, inputs, error and timestamps. It has no
project id.

`WorkflowRunStore.Initialize` creates these tables in `<data>/runs.db`:

- `runs`
- `run_steps`
- `run_events`
- `approvals`
- `run_artifacts`

The `runs` table has `package_path` but no `project_id`. The `run_artifacts`
table is keyed by `(run_id, step_id, attempt)` and stores a relative path,
media type, byte length and source. See
`dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunStore.cs`.

`WorkflowRunService.Start` creates a run id and calls `CreateRun` with the
package, serialized inputs, provider and model. `CreateRun` inserts the package
root directory into `package_path`. There is no project lookup or project
association. See
`dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunService.cs` and
`WorkflowRunStore.CreateRun`.

### 3.2 The API starts a package, not a project

`WorkflowRunStartRequestDto` in
`dotnet/src/StoryForge.App/Web/Workflows/WorkflowRunModels.cs` has
`WorkflowId`, `Version`, `Inputs`, `Provider` and `Model`. It has no
`ProjectId`.

`WorkflowRunApi.Start` discovers packages, finds the requested id and version,
and calls `WorkflowRunService.Start`. The run list and run detail are global:
`GET /api/runs` and `GET /api/runs/{runId}`. See
`dotnet/src/StoryForge.App/Web/Workflows/WorkflowRunApi.cs` and
`WorkflowRunEndpoints.cs`.

The current API has no project routes. The target route inventory in
`docs/design/architecture.md` already lists `/api/projects`,
`/api/projects/{projectId}/...`, project-scoped runs and project-scoped
artifacts, but those routes are not implemented.

### 3.3 Artifacts are run-scoped files

`WorkflowRunService.RecordStepArtifact` serializes a successful step's outputs
to JSON, hashes the bytes with SHA-256, writes `<data>/artifacts/<hash>.json`,
and inserts a `run_artifacts` row. The artifact is therefore tied to a run, a
step and an attempt. It is not tied to a project.

`WorkflowArtifactRecord` has `RunId`, `StepId`, `Attempt`, `ArtifactId`,
`MediaType`, `RelativePath`, `ByteLength`, `Source` and `CreatedAt`. It has no
project id and no lineage edge.

### 3.4 The Core artifact graph is ready but unused

`StoryForge.Core.Artifacts.ArtifactNode` already has:

- `ProjectId`
- `ArtifactRef` (artifact id and version)
- `ArtifactType`
- optional `EpisodeId`
- `Status`
- optional `RecordId`
- optional `ContentHash`
- `CreatedAt`

`ArtifactGraph` is an in-memory graph for one project. It rejects nodes or edges
from another project, duplicate nodes, missing endpoints, cycles and same-family
edges to an equal or newer version. See
`dotnet/src/StoryForge.Core/Artifacts/ArtifactNode.cs` and `ArtifactGraph.cs`.

No production code uses `ArtifactGraph` or `ArtifactNode`; only architecture
boundary tests reference the assembly. The graph is a good domain primitive, but
it is not connected to `runs.db`, the run service or the API.

### 3.5 The UI has no project level

`ui/src/App.tsx` routes only:

- `/` — workflow catalog
- `/runs` — run list
- `/runs/:runId` — run detail
- `/settings` — host settings

`CatalogPage` lists packages and starts a run directly. `RunsPage` lists all
runs. `RunPage` shows steps, approvals and events. No page groups runs or
artifacts by project. See `ui/src/App.tsx`, `ui/src/pages/CatalogPage.tsx`,
`ui/src/pages/RunsPage.tsx` and `ui/src/pages/RunPage.tsx`.

### 3.6 The target architecture already points the way

`docs/design/architecture.md` defines a target with:

- a `ProjectService` for hierarchy, story bible and canon;
- `projects/<projectId>/project.db` for the graph, runs, steps and approvals;
- `projects/<projectId>/artifacts/` for append-only files and manifests;
- project routes and project-scoped run and artifact routes.

This report does not replace that target. It narrows the first step and records
the decisions for the first slice.

## 4. Recommended domain model

### 4.1 Project

A project is a durable record with:

| Field | Purpose |
|---|---|
| `projectId` | Opaque stable id. Use a generated id, not a folder name. |
| `name` | Human-readable name. |
| `description` | Optional summary. |
| `status` | `active` or `archived`. |
| `createdAt`, `updatedAt` | Lifecycle timestamps. |
| `settings` | Project-level defaults that are safe to persist, such as preferred provider/model hints or review preferences. Do not duplicate host-wide provider credentials. |
| `rootDirectory` | Host-owned storage root for the project. Never returned as an absolute path by the API. |

A project does not own a workflow package. It references package versions
through its runs. A package can be used by many projects.

### 4.2 Workflow run

Add `projectId` to the run record and the `runs` table. A new run must name a
project. The run keeps:

- the package id, version and content hash;
- the package snapshot path used for that run;
- the run inputs;
- the provider and model actually used;
- status, error and timestamps.

The package id and version are not enough to reproduce a run. The run should
also pin a package content hash, as the target architecture already proposes.
The current `package_path` is a live directory path, not a content pin.

A project can have many runs over time, including runs from different packages.
The current conductor serializes execution with a `SemaphoreSlim` gate in
`WorkflowRunService.ExecuteAsync`, so the first project slice should allow many
queued runs but must not promise concurrent execution. Concurrency is a
scheduler concern, not part of project identity.

### 4.3 Artifact

An artifact belongs to a project, not only to a run. The existing
`ArtifactNode` shape is the right starting point:

- project id;
- artifact family id and version;
- artifact type;
- optional episode or scene scope;
- status;
- content hash;
- optional record id;
- creation time;
- lineage edges to parent artifacts.

A run step produces an artifact version. The run records which step and attempt
produced it. The project owns the artifact family and its history. This lets a
later run reuse or compare an earlier artifact without treating the old run as
the owner.

### 4.4 Approval and review

An approval remains attached to a run step. A project-level review view can
aggregate approvals across runs, but the source of truth stays the run record.
Do not create a second approval record at project level.

### 4.5 Relationship diagram

```text
Project
  ├── settings
  ├── runs
  │     ├── package id + version + content hash
  │     ├── inputs
  │     ├── steps and attempts
  │     └── approvals
  └── artifacts
        ├── artifact family + version
        ├── content hash + media type
        ├── produced-by run/step/attempt
        └── lineage edges to parent artifacts

Workflow package (global, reusable)
  └── referenced by many runs in many projects
```

### 4.6 Configuration boundaries

| Setting | Scope | Examples | Rule |
|---|---|---|---|
| Provider credentials, inference endpoint, TLS, authentication | Host-wide | API keys, base URL, certificate, owner account | Store once. Never copy a secret into a project or package. |
| Project identity and policy | Project | Name, description, status, default provider/model hints, review preferences, retention | Safe to persist. Hints may be overridden per run; they are not credentials. |
| Workflow definition | Workflow package | Input schema, step definitions, model references, required capabilities | Declarative and reusable. A package does not own project data. |
| Run values | Run | Input values, provider and model actually used, package snapshot, status | Immutable history. Record what ran, not what the current settings say. |
| Step output | Run step and artifact | Output values, content hash, media type, lineage | Owned by the project through the producing run. |

The rule is: secrets and host configuration stay host-wide; project settings
hold safe preferences; workflow packages hold definitions; runs hold the values
that actually ran. This avoids duplicating provider and model configuration
while keeping history reproducible.

The M11 settings shape is version 1. These keys are safe to persist:
`version`, `defaultProvider`, `defaultModel`, `requireApproval`, `reviewer`
and `retentionPolicy`. An unknown key is refused with the allowed list. A key
that names a credential or host setting (`apiKey`, `token`, `endpoint`,
`certificate`, `baseUrl` and similar) is refused with a host-wide reason, and so
is a value that looks like a credential: a known key prefix (`sk-`, `sk_live_`,
`ghp_`, `glpat-`, `AKIA`, `AIza`, `xoxb-`, `Bearer `), a JWT, or 40 or more
hex characters. Other long text, such as a hosted model path, is allowed.
Nothing is stored on a refusal.
`retentionPolicy` accepts only `archive`. The project review section shows
`requireApproval` and `reviewer`; these are policy notes, and they do not skip
or remove an approval step that a package defines.

A run start may give `provider` or `model`. The run value wins over the hint,
and the run records the value it used. The project settings do not change.
A PATCH that sends `settings` merges them into the stored object, so a partial
change keeps the other keys; a null value clears one key. Create replaces the
whole object with the submitted settings.

## 5. Responsibility map

| Layer | Owns | Must not own |
|---|---|---|
| `StoryForge.Core` | Project and artifact domain records, artifact lineage rules, shared ids and validation. | SQLite access, HTTP, UI, provider calls. |
| `StoryForge.Conductor` | Run planning and execution, run-to-project association, package pinning, step state. | Project CRUD UI, provider credentials, artifact content serving. |
| `StoryForge.App` API | Project service, project routes, run routes with project scope, artifact metadata and content routes. | Workflow step execution details, provider secrets. |
| Persistence | Projects, runs, steps, events, approvals, artifact metadata and lineage. | Business rules that belong in Core or the conductor. |
| Python runtime | Inference and media execution only. | Projects, runs, artifacts, package files. |
| UI | Project list, project detail, run history, artifact review and approvals. | Orchestration, credentials, direct runtime calls. |

The current code puts `WorkflowRunStore` in `StoryForge.Conductor`. The target
architecture puts `RunStore` in the host behind an `IRunStore` interface in
Core. The project model should not force that refactor in the first slice, but
the new project store should not make the boundary worse. A small
`IProjectStore` in Core, implemented beside `WorkflowRunStore`, keeps the
direction clean.

## 6. User journeys

### 6.1 Create a project and run one workflow

1. The user creates a project with a name and optional description.
2. The project page lists available workflow packages.
3. The user starts `short-drama-episode` with a brief.
4. The run records `projectId`, package id/version and inputs.
5. The project page shows the run and its artifacts.
6. The user approves a waiting step from the run page.

### 6.2 Use two workflows in one project

1. A project already has an episode outline run.
2. The user starts `freelancer-onboarding-kit` or another package in the same
   project.
3. Both runs appear in the project's run history.
4. Artifacts from both runs appear in the project artifact list, grouped by
   family and version.
5. The project does not copy or rename either workflow package.

### 6.3 Review and archive

1. The project page shows pending approvals across its runs.
2. The user opens an artifact version and compares it with its parent.
3. The user archives the project. The host refuses the archive while a run is
   queued, running or waiting for approval.
4. Archived projects are hidden by default and can be restored.

## 7. API implications

### 7.1 New project routes

The target inventory in `docs/design/architecture.md` is a good fit. Phase 1
added these routes; Phase 3 adds the settings object to create, PATCH and
detail, and the approvals view:

- `GET /api/projects`
- `POST /api/projects`
- `GET /api/projects/{projectId}`
- `PATCH /api/projects/{projectId}`
- `POST /api/projects/{projectId}/archive`
- `POST /api/projects/{projectId}/restore`
- `GET /api/projects/{projectId}/approvals`

Each queue item carries the run id, step id, decision round (`attempt`), age and
a run link that points at the step.

Create and PATCH accept a `settings` object and detail returns it. Archive
returns 409 with `blockingRunIds` while a run is active. The approvals route is
a read-only view across the project's waiting runs, oldest first; it adds no
approval record.

### 7.2 Run routes

Add `projectId` to the start request and to the run summary/detail response.
Keep the existing global run routes for compatibility, but add project filters:

- `GET /api/runs?projectId=...`
- `POST /api/runs` with `projectId`
- `GET /api/projects/{projectId}/runs`

A run without a project should be refused for new runs. Existing runs can be
backfilled into a legacy project.

### 7.3 Artifact routes

The first slice can keep the current run artifact list. The next slice should
add project-scoped artifact metadata and content:

- `GET /api/projects/{projectId}/artifacts`
- `GET /api/artifacts/{artifactId}/versions/{version}`
- `GET /api/artifacts/{artifactId}/versions/{version}/content`
- `GET /api/artifacts/{artifactId}/versions/{version}/diff`

Do not expose absolute paths. Return artifact ids, versions, media types, byte
lengths and relative links.

The list is paged by version row. A page returns `families`, `offset`, `limit`,
`total` and `hasMore`; a family can continue on the next page, so a client that
shows every version appends pages.

Artifact family ids are `packageId:stepId` for a step's JSON result, so two
packages with an `outline` step keep separate families. A binary output adds
its output slot: `packageId:stepId:<slot>`. The slot starts at the output name,
adds nested field names and array item ids or indexes, and omits a redundant
root object key that repeats the output name. One step can therefore own both
its JSON family and several media families. The same id can exist in two
projects. The version, content and diff routes therefore take a required
`projectId` query value; a version in another project returns 404. The diff
returns 409 when the version has no recorded parent or when either version is
not readable JSON, and 404 when either stored content file is missing. A stored
file that exists but cannot be read is a deliberate 500 on both the content and
diff routes.

## 8. Persistence and migration

### 8.1 First slice

Add a `projects` table and a nullable `project_id` column on `runs`:

```sql
CREATE TABLE projects (
    project_id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    description TEXT NULL,
    status TEXT NOT NULL,
    settings_json TEXT NOT NULL,
    root_directory TEXT NOT NULL,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);

ALTER TABLE runs ADD COLUMN project_id TEXT NULL;
```

Use a migration that is safe for an existing `runs.db`. The current store
already uses `ALTER TABLE` for `out_path` and the approval round, so the pattern
exists.

### 8.2 Backfill

Create one `legacy` project named "Unfiled runs" and assign every existing run
to it. Mark the project as legacy in its settings or description. Do not create
one project per run; that would turn old runs into noise and make the project
list unusable.

A later migration can let the owner move a legacy run to a real project. Until
then, the legacy project is a visible, honest container for pre-project data.

### 8.3 Artifact storage

Phases 1-3 kept the content-addressed files in the global directory and added
project ownership in metadata only. Phase 4 moves them to
`projects/<projectId>/artifacts/<hash>.<ext>` and writes a `manifest.json` in
the same directory. Content is never rewritten: the file name stays the
SHA-256 of the bytes.

The migration runs on host start. It copies one file, then updates its
`run_artifacts` row. A crash leaves the old file or the new file, so a later
start resumes without a second copy. Rows from before the move keep their data
and now point at the project path. Content lookup resolves a relative path
below the data directory only, so old and new runs both work and no absolute
path leaves the host.

The project directory is the backup unit. `project backup` writes the rows,
the artifact files and the package snapshots into one archive.

### 8.4 Package pinning

A run currently stores `package_path`. Add a package content hash to the run
record before project-scoped runs depend on package history. A package edit
must not silently change what an old run used. The target architecture already
requires a content hash.

Phase 2 implements the hash. Phase 4 copies the package into
`projects/<projectId>/packages/<packageHash>/` at run start and stores that
path in `package_snapshot_path`. A second run with the same hash reuses one
snapshot. A run resolves its package from the snapshot; a run from before the
copy falls back to its live package path when no snapshot exists. The hash, not
the path, is the identity for reproduction.

Restore rewrites the snapshot path to the restored project directory when the
snapshot hash is present. Backup and restore refuse an unknown format version
and an existing project without an explicit flag. They do not encrypt the
archive, and they do not cover inference service state, host credentials or
logs outside the project directory.

## 9. Alternatives and trade-offs

| Alternative | Benefit | Cost | Recommendation |
|---|---|---|---|
| Keep workflow as the top-level unit | No migration; smallest change. | Cannot group multiple workflows; project history is lost; UI stays workflow-first. | Reject. It is the current limitation. |
| One project per workflow run | Simple backfill. | Project list fills with one-run projects; no real grouping. | Reject. |
| Project as a folder only | Easy file layout. | No stable identity, no API, no settings, no archive state. | Reject as the only model. |
| Project as metadata only, runs stay global | Small API change. | Artifact ownership and project history remain ambiguous. | Use only as a migration step. |
| Project with its own database per project | Strong isolation and easy backup. | More files, more migrations, harder cross-project queries. | Consider after the first slice; the target architecture already suggests it. |
| Project record in the existing `runs.db` | One database, simple transactions. | Couples project lifecycle to run storage. | Recommended for the first slice. |

## 10. Risks and decisions

### Risks

- **Duplicate state.** Project settings must not duplicate host-wide provider
  credentials or model configuration.
- **Artifact ownership.** A run-scoped artifact table cannot answer "show this
  project's artifacts" without a project id or a join through runs.
- **Package drift.** A live `package_path` can change after a run. Pin a package
  hash before relying on project history.
- **Deletion and retention.** Deleting a project must define what happens to
  runs, artifacts, approvals and exported files.
- **UI migration.** Moving from a workflow-first catalog to a project-first home
  changes navigation and the start-run flow.
- **Legacy data.** Existing runs have no project. A visible legacy project is
  safer than hiding them or inventing many projects.

### Decisions

Recorded on the M11 decision issue (#476) on December 13, 2026. These answers
define the first slice.

1. **Hierarchy.** The project is flat in M11. Series, season and episode scope
   stays out of the first slice and can be added later as metadata. Reason: run
   association and artifact ownership are the goal, and hierarchy adds fields
   and UI that nothing in M11 uses.
2. **Projectless runs.** A new run must name a project. Only migrated legacy
   runs stay in the legacy project. Reason: run association is the point of the
   first slice, and the nullable column keeps old data safe.
3. **Artifact ownership.** The project owns the artifact family. The run records
   the producing step and attempt. Reason: `ArtifactGraph` is already
   project-scoped, and this lets a project compare versions from different runs.
4. **Deletion and retention.** M11 archives only. Hard delete comes later with
   an explicit policy and an audit entry. Reason: archive is already part of
   Phase 1 and Phase 3, and an irreversible delete is the riskiest path.
5. **Artifact file location.** Artifact files stay in the global directory for
   Phases 1-3. Phase 4 moves them under `projects/<projectId>/artifacts/`.
   Reason: metadata ownership is enough for the project views, and a file move
   changes paths, backup and restore at the same time.

These answers do not change the phase order or the M11 issue split.

### Retention policy in M11

M11 archives only. There is no hard delete route. A project is archived or
restored, and its runs, steps, approvals, artifacts, artifact files, package
snapshots and exported files stay. Archive is refused while a run is queued,
running or waiting for approval; the refusal names the blocking runs. Restore
always works and does not resume a run. A later milestone may add hard delete
with an explicit window and an audit entry, but only after a new decision.

## 11. Phased implementation plan

### Phase 1: Project record and run association

- Add `Project` domain record and validation in Core.
- Add `projects` table and nullable `project_id` on `runs`.
- Add project create/list/get/archive/restore API routes.
- Add `projectId` to the run start request and run summary/detail.
- Backfill existing runs into one legacy project.
- Add a project list page and a project detail page that lists runs.
- Keep workflow execution unchanged.

Acceptance: a new run belongs to a project; an old run is visible in the legacy
project; the workflow catalog still starts a run; all existing tests pass.

### Phase 2: Project-scoped history and artifacts

- Add project filters to run lists.
- Add project artifact metadata and content routes.
- Link `run_artifacts` to project-owned artifact records.
- Add artifact lineage using `ArtifactGraph`.
- Show artifact versions and lineage in the project page.

Acceptance: one project can show runs from two packages and their artifacts;
artifact content is served without absolute paths.

### Phase 3: Project settings and review

- Add safe project settings.
- Add a project review queue that aggregates approvals across runs.
- Add archive rules that refuse while a run is active.
- Record the archive-only retention policy; defer hard delete.

Acceptance: a project can be archived and restored without losing runs or
artifacts; active runs block archive.

### Phase 4: Storage isolation

- Move project artifacts under `projects/<projectId>/artifacts/` with a
  manifest; migrate old files and rows in a resumable pass.
- Add per-project backup and restore (`project backup`, `project restore`).
- Add package snapshot storage per project under
  `projects/<projectId>/packages/<packageHash>/`.
- Document the on-disk layout, backup, restore and limits in `dotnet/README.md`.

Acceptance: a project directory is a complete backup unit; old runs still
resolve their artifacts after migration; a second run with the same package
hash reuses one snapshot; an unknown format or an existing project is refused
with a clear message.

## 12. Evidence index

- `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs` — run,
  step, approval and artifact records; no project id.
- `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunStore.cs` — SQLite
  schema for `runs`, `run_steps`, `run_events`, `approvals`, `run_artifacts`;
  `CreateRun` stores `package_path`.
- `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunService.cs` —
  `Start` creates a run from a package; `RecordStepArtifact` writes
  `<data>/artifacts/<hash>.json`.
- `dotnet/src/StoryForge.App/Web/Workflows/WorkflowRunModels.cs` — start request
  has no `projectId`.
- `dotnet/src/StoryForge.App/Web/Workflows/WorkflowRunApi.cs` — package
  discovery and global run list/detail.
- `dotnet/src/StoryForge.App/Web/Workflows/WorkflowRunEndpoints.cs` — global
  `/api/runs` routes.
- `dotnet/src/StoryForge.Core/Artifacts/ArtifactNode.cs` — project-scoped
  artifact node with lineage fields.
- `dotnet/src/StoryForge.Core/Artifacts/ArtifactGraph.cs` — project-scoped
  lineage graph; not used by production code.
- `ui/src/App.tsx` — routes for catalog, runs and settings only.
- `ui/src/pages/CatalogPage.tsx` — starts a package directly.
- `ui/src/pages/RunsPage.tsx` — global run list.
- `docs/design/architecture.md` — target project service, project database,
  project routes and project-scoped artifact paths.
- `docs/design/declarative-workflows.md` — package ownership and declarative
  boundaries.
