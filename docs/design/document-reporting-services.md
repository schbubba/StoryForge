# Platform document and reporting services

Status: design record for issue #1005, written on 2026-12-24. The first slice
(R1–R14) is implemented on `main`; see
[Reporting POC and acceptance evidence](../reports/reporting-poc-evidence.md),
[Reporting foundation R7/R8](../reports/reporting-foundation-r7-r8.md),
[Reporting foundation R11](../reports/reporting-foundation-r11.md),
[Reporting audit durability](../reports/reporting-audit-durability.md) and
[PDF renderer verification](../reports/pdf-renderer-verification.md). The
original proposal below is kept as a design record; scheduling, workflow
triggers and external delivery remain unbuilt. Check current guides and the
evaluation remediation report for later status.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: a design option explored here. It is not built or approved.
- **Recommended**: a starting point for review, not an accepted decision.

Related documents: [target architecture](architecture.md),
[business operations layer](business-operations-layer.md),
[organization and RBAC](organization-rbac.md),
[declarative agents](declarative-agents.md),
[declarative workflow packages](declarative-workflows.md),
[MCP server](mcp-server.md),
[security audit](security-audit.md),
[user ownership layer](user-ownership-layer.md),
[compatibility policy](../compatibility.md),
[security overview](../security-overview.md),
[supply-chain and licence policy](../supply-chain/README.md), and
[documentation index](../README.md).

## 1. Summary and scope boundary

**Goal:** define one platform-level **Document & Reporting Services**
capability that turns structured workflow outputs, project artifacts and
Business Operations data into reusable, organization-ready documents. Workflows
and modules expose structured data. The platform service owns report
definitions, templates, data resolution, rendering, versioning, access control
and generated-document lifecycle.

**Scope boundary:** this is an exploratory design only. It is not
authorization to add production code, change the application API, alter the
artifact schema, add a dependency, add a UI page or start renderer work. Section
10 decomposes implementation into small follow-up issues. Existing export and
reporting paths remain as they are until those issues are approved.

Non-goals for this proposal:

- Adding export code to individual workflows.
- Replacing artifact storage, artifact review, QA reports, project export or the
  Business Operations reporting surface.
- A general-purpose BI tool, data warehouse, accounting system or document
  editing suite.
- A template language that runs code, calls arbitrary URLs, queries the
  database directly or bypasses RBAC.
- E-signature, document approval workflow outside the existing review model, or
  real-time co-authoring.
- Adding real sound-effect or video engines, or changing media providers.
- Scheduled or rule-triggered document generation in the first slice.

## 2. Current capability inventory and overlap

### 2.1 Existing workflow, project and artifact capabilities

| Capability | Current implementation and paths | Current behavior | Reuse decision |
| --- | --- | --- | --- |
| Run and project artifacts | `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunStore.cs` (`run_artifacts`, `project_artifacts`), `ProjectArtifactRow.cs`, `dotnet/src/StoryForge.Core/Artifacts/` | Workflow step outputs become project artifact families with immutable versions, SHA-256 content hash, media type, status and run/step/attempt origin. Bytes and manifests stay under `<data>/projects/<projectId>/artifacts/`. Uploads are separate references in `project_uploads` and join the artifact listing as families. | Reuse as the only artifact store. Extend the artifact producer/owner model in a migration rather than creating a second document store. |
| Artifact graph and lineage | `project_artifact_edges` in `WorkflowRunStore.cs`; `ArtifactNode`, `ArtifactEdge`, `ArtifactGraph`, `ArtifactEdgeRole` in `dotnet/src/StoryForge.Core/Artifacts/` | One directed edge records a child version produced from a parent version with role `primary` or `context`. Artifact version detail returns parents and children; JSON versions have a structured diff. | Reuse graph edges for artifact-to-artifact lineage. Add typed non-artifact provenance records for runs, operations and other source records. |
| Review, revisions and QA | `ArtifactReviewApi.cs`, `ArtifactRevisionApi.cs`, `WorkflowRunStore.Revisions.cs`; `QaStore.cs`, `QaApi.cs`, `QaSummary.cs` | Per-version approve/reject decisions, 1–5 ratings, revision requests with accept/reject/rollback and active versions; stored QA reports, judgments, calibration and reviews. `QaSummary` blocks project export when a latest artifact family version has no decision or was rejected. | Reuse artifact review and QA for generated documents where appropriate. Audit and Exports must not silently apply the workflow QA gate to report-generated artifacts. |
| Project deliverables view | `ui/src/lib/deliverables.ts`, `ui/src/components/DeliverableList.tsx`, `ProjectDeliverables.tsx`, `RunDeliverables.tsx` | Declared workflow outputs (schema v2) are matched client-side to produced artifact versions. There is no separate persisted deliverable record. | Keep this derived view. Reports can bind to declared outputs and produced artifact versions through a server-side provider with the same meaning. |
| Project export | `dotnet/src/StoryForge.App/Web/Exports/ExportService.cs`, `ExportEndpoints.cs`, `ExportModels.cs`; `ui/src/components/ProjectExportPanel.tsx` | Requires a clear QA gate and at least one approved latest artifact. Renders all approved artifact families into one Markdown file under `<data>/exports/<exportId>.md` with a `.project.json` sidecar. Download is authorization checked and audited. The UI keeps lineage metadata in session storage for reload consistency. | Retain as the current quick project export. Do not replace it with the reporting engine in the first slice. Fix its format/template limits separately if needed. |
| Artifact API | `dotnet/src/StoryForge.App/Web/Artifacts/ArtifactApi.cs`, `ArtifactEndpoints.cs`, `ArtifactModels.cs` | Lists paged artifact families, returns version detail with parents/children, serves content, JSON diff, decisions, ratings, and revision routes. Project authorization and `artifact.read` / `project.export` gates apply. | Reuse the version detail, content and review endpoints for project-scoped generated documents. Add producer metadata without breaking v1 response fields. |
| Uploads as inputs | `dotnet/src/StoryForge.App/Web/Uploads/ProjectUploadStore.cs` and artifact API upload merge | Uploads are project artifact references, including binary inputs and Markdown briefs mapped to workflow inputs. | Allow template/logo assets and report images only through validated project/organization artifact references, not arbitrary paths. |

### 2.2 Existing Business Operations reporting and export

| Capability | Current implementation and paths | Current behavior | Reuse decision |
| --- | --- | --- | --- |
| Operations summary reporting | `dotnet/src/StoryForge.Operations/OperationsStore.Phase7.Metrics.cs`; `OperationsEndpoints.Phase7.cs` (`GET /api/operations/home`, `GET /api/operations/reports/summary`); `ui/src/pages/OperationsReportsPage.tsx` | Derives current-state counts, aging buckets, queue summaries and attention links with an explicit `asOf` and organization time zone. It stores no analytics or alert-state copy. | Keep as the live summary view. Use the same allowlisted metric definitions as a report data provider; do not duplicate SQL in templates. |
| Saved views | `OperationsStore.SavedViews.cs`; `OperationsEndpoints.Phase7.cs` (`/api/operations/saved-views`); migration 14 in `operations.db` | Personal or shared read-only view records with bounded `filters` and `display` JSON, version, ETag and idempotency. Sharing does not grant access. | A report definition may save a layout, not reuse a saved view as authority. Apply the caller's permissions when resolving data. |
| Bounded operations exports | `OperationsStore.Phase7.Export.cs`; `OperationsEndpoints.Phase7.cs` (`GET /api/operations/export`) | Datasets `operations`, `work_items`, `commitments`, `reservations`, `resources`, `events`; formats JSON/CSV; limit default 1000, maximum 5000; allowlisted columns; personal/contact/assignee fields and oversized event payloads omitted; mandatory `operations.data.exported` audit with safe metadata. | Reuse this projection and audit pattern as the first Operations report provider. A report renderer must not query `operations.db` directly. |
| Operations UI and MCP | `OperationsReportsPage.tsx`; generic MCP tools in `src/inference/mcp/tools.py` | Reports page offers summary, saved views and JSON/CSV download. MCP exposes operations read and selected write tools, with no export/report tools. | Keep the page and MCP boundary. Reports UI is a separate additive surface or an extension, not a replacement for summary and export. Do not widen agent scopes or add MCP report tools in the first slice. |
| Operations design constraints | `docs/design/business-operations-layer.md` §11.11 | P7.0 records direct current-state reads, no second analytics store, and strict organization scope. | Reuse the read-only provider boundary and organization checks. A generated document is a snapshot deliverable, not a second live analytics store. |

### 2.3 Shared platform controls to reuse

**Existing:**

- Organizations own all tenant data and cross-organization lookups return 404
  (`docs/design/organization-rbac.md`). Projects are organization-owned and
  carry project roles; `project.export` and `artifact.read` are separate
  permissions.
- The central default-deny route map in
  `dotnet/src/StoryForge.App/Security/RbacAuthorization.cs` checks permission
  identifiers, not role names. API conventions are JSON, camelCase, UTC ISO
  8601, Problem Details, ETag/If-Match and idempotency keys.
- Security audit is append-only and hash-chained in `audit.db`, with closed
  categories and redacted safe metadata. Content, prompt, body and secret keys
  are not stored. Existing document-related events include
  `project.export.created`, `project.export.downloaded`,
  `artifact.content.read` and `operations.data.exported`.
- Storage boundaries are `runs.db` (projects, runs, artifacts, QA),
  `operations.db`, `app.db` and `audit.db`. Bytes live under the project
  directory; there is no separate blob service.
- Supply-chain policy checks dependency licences against
  `docs/supply-chain/licence-policy.json` (MIT, Apache-2.0, BSD, MPL-2.0 and
  similar expressions). A new renderer or native library needs a locked
  dependency entry, SBOM evidence and licence review.

### 2.4 Genuine gaps

| Gap | Current state | Effect |
| --- | --- | --- |
| Declarative report definitions | None. Exports are hardcoded Markdown or JSON/CSV. | Every new document shape needs code in App. Users cannot configure sections, columns, parameters or formats. |
| Versioned templates and branding | None. Export filename and fixed Markdown layout are code. | Organizations cannot share a standard report identity without new code. |
| Multi-format renderers | Markdown, JSON and CSV only; no XLSX, DOCX or PDF. | Business deliverables that need spreadsheets, editable documents or print layout require external tools. |
| Server-side data catalog | Operations export has a fixed dataset switch; deliverables are matched in the browser. | No safe reusable way to bind workflow outputs and Operations data to one document model. |
| Non-run generated artifacts | `project_artifacts` requires run, step and attempt, and uploads use a separate table. | Generated documents cannot be recorded cleanly as immutable project artifacts without faking a run step. |
| Organization-owned generated documents | Artifacts, uploads and exports are project-scoped only. | Organization-wide reports have no safe owner without exposing them through a project's members. |
| Generation lifecycle | Project export renders synchronously and stores a file with a temporary sidecar; no job state, snapshot, retry or regeneration record. | Large documents cannot be bounded and retried reliably; old exported output is not versioned or linked to source snapshots. |
| Field-sensitivity policy | Operations export allowlists columns; field-level permissions are documented as out of scope. | A configurable report could expose a field that the source endpoint deliberately omits. |
| Report-specific audit and permissions | No report permissions or events exist. | Publishing definitions, generating files and downloading org-scoped documents need explicit authority and audit. |

## 3. Proposed architecture and service boundaries

### 3.1 A host module with explicit ports

**Recommended:** add a `StoryForge.Reporting` host module that depends only on
`StoryForge.Core`. `StoryForge.App` composes it and implements its data-source
ports with adapters over existing services. `StoryForge.Operations` and
`StoryForge.Conductor` do not reference Reporting. Reporting never reads another
module's SQLite database directly.

```text
StoryForge.App -> StoryForge.Reporting -> StoryForge.Core
StoryForge.App -> StoryForge.Operations -> StoryForge.Core
StoryForge.App -> StoryForge.Conductor -> StoryForge.Core
StoryForge.Reporting -/-> StoryForge.Operations
StoryForge.Reporting -/-> StoryForge.Conductor
```

The host owns the adapters:

- `IArtifactReportSource`: artifact metadata, versions, lineage, approved
decisions, QA gate state and artifact bytes for validated media types.
- `IOperationsReportSource`: allowlisted Operations datasets and summary
  metrics, resolved with organization scope and an explicit `asOf`.
- `IProjectReportSource`: project metadata, declared workflow outputs,
  deliverables and run references.
- `IReportDocumentArtifactWriter`: writes a generated document into the existing
  artifact subsystem with producer and lineage metadata.

These interfaces live in Reporting or Core, not in Operations or Conductor. The
host adapter checks project/organization access and field projection on every
call using caller authority. A provider that cannot supply a requested binding
returns a typed validation error, not partial data.

### 3.2 Component responsibilities

| Component | Owns | Must not own |
| --- | --- | --- |
| `ReportCatalog` | Registered provider ids, datasets, typed fields, field sensitivity, supported blocks and limits. | Query execution, credentials or direct store access. |
| `ReportDefinitionService` | Organization-owned report definitions, draft/published versions, validation against catalog and renderer capabilities. | Data content, artifact bytes or RBAC grants. |
| `ReportTemplateService` | Organization templates, branding tokens/assets, immutable template versions and compatibility with block kinds. | Report data, organization membership or arbitrary HTML/CSS/scripts. |
| `ReportDataResolver` | Parameter validation, caller authority checks, field allowlist and sensitivity filtering, bounded queries, source references, `asOf` and snapshot hash. | Rendering bytes, bypassing source permissions or reading source databases. |
| `ReportGenerationService` | Idempotent generation requests, durable job rows and transitions, bounded worker claims, retry/cancel, snapshot persistence, output write and provenance. | Long-running work inside an HTTP request, workflow execution or QA decisions. |
| `IReportRenderer` adapters | Convert the canonical `ReportDocumentModel` into one format and declare block capabilities and renderer version. | Fetch data, choose permissions, read source stores or touch the network. |
| `ReportDocumentArtifactWriter` (host adapter) | Append a version to the existing artifact store and record report generation provenance links. | A competing blob store, direct SQL into the artifact store or mutation of old versions. |
| UI | Definition/template management, data preview, generation status, download, provenance and version comparison. | Client-side authorization, raw SQL or rendering final documents in the browser. |

### 3.3 Data flow

```text
Caller (API/UI)
  │ authorized request: definition, format, parameters, scope, idempotency key
  ▼
ReportDefinitionService ── validates published definition + template version
  ▼
ReportGenerationService ── records queued job (reporting.db)
  ▼
ReportDataResolver ── host providers: artifacts/projects/Operations
  │  caller scope check, field projection, sensitivity, row/doc caps
  │  records typed source refs + snapshot hash + canonical model input
  ▼
IReportRenderer(XLSX/DOCX/PDF) ── canonical ReportDocumentModel -> bytes
  ▼
ReportDocumentArtifactWriter ── immutable artifact version + lineage + metadata
  ▼
Caller downloads through existing artifact/document authorization and audit
```

The initial implementation should use a durable job with a bounded host worker
because rendering can be slow and memory-heavy. A generation request does not
hold an HTTP request open while rendering. The worker claims one job with a
lease and expected version in an immediate transaction, re-checks the initiator's
permissions, renders to a temporary file, hashes, atomically writes the artifact
version and finalizes the job. A crash leaves a recoverable failed or expired
job; it cannot leave a partial artifact version visible. Retry is bounded and
idempotent per request key. No second scheduler or distributed lock is needed.

### 3.4 Storage boundary

**Proposed storage split:**

- `reporting.db` in the host data directory holds report definitions and
  versions, templates and versions, generation jobs, snapshot records and
  report provenance links. It is owned by the Reporting module and migrated in
  the same release as its code.
- Generated document bytes stay in the existing artifact subsystem, under the
  owning project's artifact storage or the organization document area. The
  reporting service writes metadata and content through the artifact adapter,
  not through a new file tree or duplicate version table.
- Source data is not copied except for the bounded canonical snapshot needed to
  reproduce a generation (Section 7.3). Source artifacts remain the primary
  evidence and are referenced by id and version.

**Artifact model evolution (required before implementation):** the current
`project_artifacts` table requires `run_id`, `step_id` and `attempt`, and its
unique key is tied to a workflow step. A generated document must not invent a
fake workflow run. Two options were reviewed:

1. **Recommended:** extend the artifact subsystem with an explicit producer and
owner model. A generated document records `producer_kind`
(`workflow_step`, `upload`, `report_generation`), optional workflow origin, a
report generation id and an owner scope (`project_id` or `organization_id`).
The existing artifact API continues to expose project-scoped rows; a separate
organization document route serves organization-scoped rows. This is one
artifact store with a wider owner model, not a second store.
2. Keep generated documents only in Reporting and copy metadata into the
artifact browser. Rejected: it creates two version/lineage authorities and
splits review, retention and backup behavior.

A migration must preserve every existing row and API response. The artifact
query used by `QaSummary` states which producers it includes. The
[Phase 0 decision record](document-reporting-phase0-decisions.md) approves the
producer/owner model, the organization document boundary and opt-in report
review. Existing project Markdown export and `QaSummary` explicitly exclude
`report_generation` rows.

## 4. Declarative report definitions and data contracts

### 4.1 Report definition version

A report definition is organization-owned configuration. Publishing creates an
immutable version; drafts can be edited. A generation always pins exact report
definition, template and renderer versions.

Illustrative shape (field names are design placeholders, not a contract):

```json
{
  "schemaVersion": "storyforge.report-definition/v1-draft",
  "reportKey": "client-status-report",
  "version": 3,
  "status": "published",
  "title": "Client status report",
  "scope": { "kind": "project", "requiredPermission": "project.read" },
  "formats": ["xlsx", "docx", "pdf"],
  "parameters": [
    { "key": "from", "type": "timestamp", "required": false },
    { "key": "to", "type": "timestamp", "required": false }
  ],
  "bindings": [
    { "id": "workItems", "provider": "operations.work_items",
      "parameters": { "from": "param.from", "to": "param.to" } },
    { "id": "proposal", "provider": "project.deliverable",
      "parameters": { "name": "statement-of-work" } }
  ],
  "sections": [
    { "kind": "heading", "text": "Client status" },
    { "kind": "metrics", "binding": "workItems", "metrics": ["open", "overdue"] },
    { "kind": "table", "binding": "workItems",
      "columns": ["operation_id", "status", "priority", "due_at"] },
    { "kind": "artifactPreview", "binding": "proposal", "asset": "cover" }
  ],
  "template": { "key": "default-project", "version": 2 },
  "fieldPolicy": "provider-default",
  "sensitivity": "internal"
}
```

Validation rules:

- `reportKey`, template key and binding ids are stable identifiers; published
  versions are immutable and ordered with a monotonically increasing version.
- A definition cannot name a raw SQL query, URL, file path, script, secret or
  arbitrary provider. It can only bind catalog datasets and declared fields.
- Every section block must be supported by the selected template and by every
  requested renderer. Unsupported combinations fail validation before a job is
  queued.
- Required parameters, types, bounds, `from < to`, locale and time zone are
  validated server-side. Defaults are explicit, never inferred from the browser.
- A definition belongs to one organization. Project scope adds a project id at
  generation time; organization scope is visible only to organization-level
  report principals.
- Changing a published definition creates a new version. Old versions stay
  readable for provenance and regeneration, and may be archived from new use.

### 4.2 Data provider contract

**Proposed `ReportDataset`:** columns with type and sensitivity plus ordered rows
of typed values, total/returned row counts, truncation flag, `asOf`, time zone
and source references. Providers are server-side code, not user configuration.

Initial providers are limited to existing behavior:

| Provider | Backing source | Initial fields and limits |
| --- | --- | --- |
| `operations.summary` | Existing Phase 7 `asOf` summary metrics (`OperationsStore.Phase7.Metrics.cs`) | Counts, aging buckets and queue summaries; same org/time-zone rules. |
| `operations.<dataset>` | Existing allowlisted Operations export projection (`OperationsStore.Phase7.Export.cs`) | The six existing datasets; allowlisted columns only; same default 1000 / maximum 5000 limit; no personal/contact/assignee fields or oversized event payloads. |
| `project.deliverable` | Declared workflow outputs plus produced artifact versions, matching `ui/src/lib/deliverables.ts` semantics | Selected declared output name/version, artifact version metadata and validated content; no arbitrary step input or prompt unless explicitly cataloged and allowed. |
| `project.artifact` | Artifact API metadata and content | One selected artifact family/version and approved metadata; content blocks only for allowlisted text, JSON, image and supported attachment types. |
| `project.metadata` | Project summary/detail DTOs | Safe fields such as name, status and organization-visible descriptions; never secrets or full settings. |

Each field has a stable name, display label, value type and sensitivity. Providers
must not return canvas/raw request objects, HTML, scripts, prompts or vault
references. Values are normalized before rendering: dates in UTC ISO with an
explicit display time zone, numbers with a fixed locale policy, nulls with a
clear missing marker, and strings length-bounded. If a result is truncated,
both the model and the generated document show a visible truncation warning and
counts; silent truncation is forbidden.

### 4.3 Canonical document model and renderer interface

**Proposed:** one renderer-neutral `ReportDocumentModel` is produced from the
definition, template, resolved datasets and assets. It carries metadata (title,
subtitle, organization/project display labels, generation date, `asOf`, time
zone, locale, report/template/renderer versions and sensitivity), ordered
sections and assets. Supported initial blocks:

- heading, paragraph and key-value summary;
- metric cards from declared metrics;
- table with explicit columns, alignment, formatting and row limits;
- image from a validated artifact reference with alt text;
- page break and lineage/provenance appendix;
- simple bar/line chart only if every requested renderer supports it; tables
  are the safe fallback.

The renderer contract is:

```csharp
public interface IReportRenderer
{
    string RendererId { get; }
    string RendererVersion { get; }
    string Format { get; } // xlsx, docx or pdf
    IReadOnlySet<string> SupportedBlocks { get; }
    RenderResult Render(ReportDocumentModel model, ReportTemplateBinding template);
}
```

`RenderResult` returns bytes, media type, safe file name, warnings and a
canonical content descriptor. Renderers are pure with respect to data: they
receive no database, vault, HTTP client or filesystem path. They must reject
unknown blocks and invalid models. A renderer may use library-specific layout,
but the same model and template version must produce the same visible content
across formats. HTML is allowed only as an internal adapter input to a PDF
renderer; raw user HTML is never accepted.

### 4.4 Templates, branding and immutability

**Proposed:** templates are organization-owned declarative layout and style
configuration with immutable published versions. A template version declares:
page/orientation and margins, fonts with safe fallback families, color tokens,
header/footer text, optional logo asset reference, table styling, number/date
format policy and allowed blocks. Branding assets are organization-level and
must reference validated image artifacts or built-in assets, with media type,
size and alt-text checks.

- Organization defaults supply branding; a project can select a published
  organization template or a controlled project override. A project override
  cannot add data access, scripts or external resources.
- A report definition pins an exact template version. Publishing a template
  creates a new version; existing generations keep the old version and layout.
- Templates cannot fetch remote fonts, images, stylesheets or URLs. Generated
  output is self-contained. Fonts must ship with an allowed licence or use an
  installed, documented font fallback.
- Validation checks that the template supports every block in the definition
  and that the renderer can honor the template's declared capabilities. A
  renderer that cannot honor a template fails validation instead of silently
  dropping a logo, font, footer or page setting.
- The default template and its output are owned by the product code; an
  organization can copy it to create a local version.

## 5. Permissions, data boundaries, sensitive fields and audit

### 5.1 Permissions and scope

**Proposed:** add explicit Reporting permissions to the central RBAC catalog and
default-deny route map. Suggested names, following the existing dot-separated
style:

| Permission | Allows | Initial role intent (proposal) |
| --- | --- | --- |
| `reporting.read` | List definitions, templates, generation status and visible organization documents; read provenance. | Viewer and above for project-scoped work; organization document library follows organization read membership. |
| `reporting.manage` | Create, update, publish and archive definitions, templates and branding. | Owner and Administrator; Manager only if owner approves. |
| `reporting.generate` | Request generation, refresh or regeneration and cancel own queued job. | Owner, Administrator, Manager and Contributor where they can read the source scope; Viewer cannot generate. |

Generated bytes reuse artifact/document read authority: project-scoped
documents require project membership plus `artifact.read`; organization-scoped
documents require an active organization role with `reporting.read` and never
appear through project routes. Mutating decisions on a generated project
artifact continue to use existing `approval.review`; `artifact.write` does not
grant template or definition management. Exact role assignments must be checked
against `RbacCatalog.cs` and `RbacAuthorization.cs` before implementation.

Scope rules:

- Every definition, template, binding, job, snapshot, document and audit event
  belongs to exactly one organization. Cross-organization IDs return 404.
- A project-scoped generation checks the caller's project permission on the
  project and every source record. An organization-scoped generation requires
  organization-level authority and is never authorized through project
  membership alone.
- Sharing a template or saved view never grants access to another report's data
  or output. A template contains no data.
- The worker acts with the initiating caller's frozen identity and source
  scope, revalidates that authority when rendering starts and fails closed if
  the role, membership, project status or source permission changed. It never
  uses a broad installation/system principal. Service identities and agents
  keep `read`/`run`/`approve`/`agent` scopes; they cannot manage or generate
  reports, and MCP report tools stay out of the initial slice.
- Existing project export remains bound by `project.export` and its QA gate;
  report generation does not bypass either check for a workflow export.

### 5.2 Sensitive-field handling

**Proposed:** every catalog field carries one sensitivity class:
`public`, `internal`, `confidential` or `restricted`, plus an explicit
reportable flag. The provider applies projection before the model is built.
This is a catalog-level reporting boundary, not a new field-level RBAC system.

- `restricted` fields never enter Reporting. This includes credentials, vault
  references, tokens, authentication data, raw prompts, raw request/response
  bodies, audit metadata secrets and arbitrary event payloads.
- `confidential` fields require a published definition explicitly approved for
  reporting and an organization permission or sensitivity grant. If no grant
  policy is approved for the first slice, `confidential` fields are excluded by
  default and only anonymized/aggregate forms are available.
- `internal` fields are available only inside the owning organization/project
  scope; `public` fields may still require authentication because all current
  host routes do. The publication of a definition cannot lower a field's
  classification.
- Operations providers preserve the current export omissions: personal,
  contact and assignee fields are absent; event payloads use only the existing
  safe payload allowlist. Workflow prompts and unapproved artifact content are
  not exposed as generic fields.
- Preview and design-time validation use a redacted sample or count-only view.
  A preview must not expose real confidential values to a user who cannot
  generate that report.
- Data snapshots retain the highest sensitivity of their inputs and use the
  same access checks as their generated document. At-rest protection follows
  the existing data-directory filesystem permissions; this design does not
  claim field-level encryption at rest.
- Security tests must prove excluded fields are absent from the model, snapshot,
  generated bytes, API responses and audit metadata.

### 5.3 Audit and error behavior

**Proposed:** extend the audit contract through a compatible versioned update
with a `reporting` category or, if review prefers to avoid a new category, use
the existing `data_access` category. Recommended mandatory events:

| Event | Safe metadata |
| --- | --- |
| `report.definition.published`, `report.template.published` | Organization, project if any, report/template key and version, changed field names, outcome. |
| `report.generation.requested`, `report.generated`, `report.generation.failed`, `report.generation.cancelled` | Organization, project or organization scope, report and template versions, format, renderer id/version, generation id, source refs/hashes, row count, bytes, truncation flag and error code. |
| `report.document.read`, `report.document.downloaded` | Organization, scope, report key/version, artifact id/version and byte size. |
| `report.definition.archived`, `report.template.archived` | Key, version and outcome. |

Audit metadata never contains document bytes, row values, parameters with
sensitive values, prompts, file paths, secrets or signed URLs. Sensitive
mutation paths use the existing audit preflight and fail closed when the audit
store is unavailable. Errors use Problem Details with stable codes such as
`report.binding.not_found`, `report.field.not_allowed`,
`report.template.incompatible`, `report.limit.exceeded`,
`report.generation.forbidden` and `report.renderer.failed`; no source row or
secret is echoed in an error. Idempotency and ETag behavior follow existing API
conventions: generation requests require an idempotency key, definition and
template edits use version checks.

### 5.4 Renderer and artifact safety

- Rendering runs with bounded CPU, wall time, memory, rows, sections, images
  and output bytes. Initial proposed limits for review: 5,000 rows per table,
  25 MB generated output, 60 seconds per render, 512 MB worker memory and
  configured image limits. Limits return an explicit error or visible
  truncation, never a partial artifact version. The R9 PDF spike measured 501 MB
  process-tree memory for one Chromium context, so R10 uses the owner-approved
  **768 MB process-tree PDF limit**; the 512 MB default is too tight for the
  selected Chromium adapter. See the [R9 decision
  report](../reports/pdf-renderer-decision-2026-12-24.md) and the
  [R10 PDF renderer verification](../reports/pdf-renderer-verification.md).
- No renderer may access the network. HTML-to-PDF adapters disable JavaScript,
  remote requests, local file reads and browser extensions, and run in a
  separate bounded process with an isolated temporary profile. PDFs and DOCX
  must not embed external relationships or auto-updating fields.
- User data is always data, never markup or formulas. XML/OOXML libraries run
  with DTD and external entity resolution disabled; ZIP containers are checked
  for entry count, uncompressed size and traversal before extraction. Values
  beginning with spreadsheet formula prefixes (`=`, `+`, `-`, `@`, tab, CR) are
  written as literal text unless a definition uses an approved typed numeric
  value. User-provided formulas and macros are not supported.
- Safe file names are derived and sanitized server-side; `Content-Disposition`
  is escaped; no absolute path is returned. Bytes are served only through an
  authenticated response, with `nosniff` and an appropriate content type.

## 6. Renderer options and library comparison

Licences below were checked on 2026-12-24 against project and vendor pages.
This is engineering input, not legal advice. Any selected dependency must pass
the repository SBOM/licence gate and be recorded in the provenance review.

### 6.1 XLSX

| Option | Licence and deployment | Strengths | Costs and limits | Verdict |
| --- | --- | --- | --- | --- |
| ClosedXML | MIT; .NET Standard 2.0/2.1; no Office install; cross-platform | Readable API for worksheets, tables, styles, formulas, column widths and freeze panes. Good fit for declarative table metrics. | Memory use grows with workbook size; large exports need streaming limits. Pulls Open XML SDK and font dependencies; lock and audit transitively. | **Recommended initial XLSX adapter** for bounded reports. |
| DocumentFormat.OpenXml | MIT; official .NET Foundation library; no Office install; cross-platform | Low-level OOXML control, small dependency surface, precise workbook/sheet/styles control; already a likely transitive dependency. | Verbose XML APIs and more code to maintain for tables/styles. | Viable fallback or low-level helper; not first choice for formatting code. |
| EPPlus | Polyform Noncommercial 1.0.0 from v5; commercial licence required for commercial use, priced per developer | Broad spreadsheet features, charts, pivot tables. | Not on the repository's permissive SPDX allowlist; commercial licence keys and per-developer cost. Unsuitable for the proprietary distribution without a purchased licence and recorded exception. | Reject for the core adapter. |
| NPOI | Apache-2.0; cross-platform .NET; no Office install | Supports legacy `.xls` and `.xlsx`, one toolkit for Office formats. | Older API style; OOXML feature depth differs from Open XML SDK. | Consider only if legacy `.xls` becomes a requirement. |
| MiniExcel | Apache-2.0; cross-platform .NET | Low-memory streaming for large row-oriented workbooks. | Limited styling, layout and rich report features. | Optional future streaming path for very large tables, not the initial rich adapter. |

### 6.2 DOCX

| Option | Licence and deployment | Strengths | Costs and limits | Verdict |
| --- | --- | --- | --- | --- |
| Open XML SDK | MIT; official .NET Foundation library; cross-platform; no Word required | Direct DOCX package/WordprocessingML control, reliable structure, no vendor licence key. | Requires an internal DOCX builder for headings, tables, headers/footers, images and styles. | **Recommended initial DOCX adapter** with a small internal builder from `ReportDocumentModel`. |
| Xceed Words for .NET | Commercial subscription; per-developer licences (vendor lists from about USD 670 small-business to USD 1,230 blueprint); active subscription needed to build/distribute | Higher-level Word API and support. | Recurring commercial cost, key handling and per-developer licensing. | Not for the core; optional only if an owner buys a licence. |
| Aspose.Words | Commercial; developer and deployment/SaaS tiers; evaluation watermark and limits | Broad document conversion and layout features. | High cost, complex deployment licensing and metered options; overkill for structured reports. | Reject for the initial adapter. |
| NPOI XWPF | Apache-2.0; cross-platform | DOCX creation/editing without Office. | Lower-level document API and fewer rich layout helpers; another dependency surface. | Alternative if NPOI is already selected for XLSX; not first choice. |
| HTML-to-DOCX conversion | Depends on converter; often commercial or fidelity-limited | Reuse HTML templates. | Page layout, styles, headers and accessibility differ from PDF; conversion tools add licence and security surface. | Reject as the canonical DOCX path. |

### 6.3 PDF

| Option | Licence and deployment | Strengths | Costs and limits | Verdict |
| --- | --- | --- | --- | --- |
| QuestPDF | Code-first .NET layout; Community licence (not OSI) free for individuals and organizations under USD 1,000,000 annual gross revenue, charities, eligible academic/open-source projects; public-sector and publicly traded organizations excluded; Professional/Enterprise paid licences (from USD 1,999/year at time of check) | Pure .NET, no browser, strong paged table/layout API, easy Windows/Linux deployment. | Revenue/eligibility conditions, no SPDX allowlist entry, and a buyer may not qualify. Requires an owner licence decision and a recorded supply-chain exception or purchased licence. | Not the default for the proprietary transferable build unless the owner accepts the licence and distribution conditions. It remains a candidate adapter behind the renderer boundary. |
| Playwright for .NET with Chromium | `Microsoft.Playwright` MIT, bundled Playwright driver Apache-2.0, Node.js MIT, Chromium BSD-3-Clause plus third-party notices; cross-platform | High-fidelity HTML/CSS printing, paged tables, headers/footers through Playwright templates, CSS fonts, good match to UI templates. | Large browser binaries and OS dependencies (about 437 MB driver plus headless shell on win-x64 in the R9 spike), process lifecycle, memory near 500 MB for one context, sandbox hardening, update cadence and broader CVE surface. Must run isolated and offline. | **Selected for R10**; the R9 spike verified clean Windows packaging, allowed wrapper/driver licences, and deterministic output after normalizing Chromium dates. See [the R9 decision report](../reports/pdf-renderer-decision-2026-12-24.md). |
| WeasyPrint | BSD-3-Clause Python library; depends on native Pango/Cairo libraries | Print-oriented HTML/CSS with paged media, CSS margin boxes, no JavaScript, low memory (161 MB cold in the R9 spike); can run in the existing Python runtime boundary if packaged with native libraries. | Clean Windows pip install succeeded but import failed without MSYS2/Pango DLLs; Pyphen and Pillow fail the current licence allowlist and native libraries need review; slower warm render (about 4.4 s); output bytes differed across runs; CSS support differs from Chromium. | **Fallback only** if the owner accepts native-library packaging and licence exceptions and resolves deterministic output. See [the R9 decision report](../reports/pdf-renderer-decision-2026-12-24.md). |
| PuppeteerSharp | MIT; cross-platform | Headless Chrome/Firefox control; similar HTML-to-PDF approach. | Same browser footprint and hardening work as Playwright; smaller ecosystem in this repository. | Fallback only if Playwright is not suitable. |
| iText pdfHTML | AGPL or commercial licence | Feature-rich PDF/HTML, PDF/A and tagging options. | AGPL conflicts with the proprietary outbound licence unless a commercial licence is bought; complex licensing. | Reject unless a commercial licence and legal review exist. |
| PDFsharp | MIT; cross-platform | Lightweight low-level PDF drawing. | No modern HTML/CSS layout engine; tables, pagination and fonts need substantial custom work. | Not recommended for report documents. |

### 6.4 Recommendation

1. Keep the `IReportRenderer` adapter boundary and never expose a library type in
   report definitions or stored contracts.
2. Use **ClosedXML** for XLSX and **Open XML SDK** for DOCX first. Both are
   permissively licensed, cross-platform and fit the existing SBOM policy.
3. For PDF, the R9 spike selected **Playwright for .NET 1.66.1 with Chromium
   headless shell 161.0.8219.4**, and the owner approved the roughly 437 MB
   win-x64 package growth and the 768 MB PDF worker process-tree limit. R10
   implements the isolated PDF adapter and bundled headless shell; see the
   [R10 PDF renderer verification](../reports/pdf-renderer-verification.md).
   WeasyPrint 70.0 is the fallback only if native Pango/Cairo packaging and the
   Pyphen and Pillow licence blockers are accepted and resolved. See the [R9 decision
   report](../reports/pdf-renderer-decision-2026-12-24.md). Do not add QuestPDF
   to the core distribution without an explicit owner licence decision and
   recorded exception or paid licence; keep it as an optional adapter option
   only. Do not use AGPL or commercial-only PDF libraries.
4. HTML/CSS for PDF is generated from the canonical model and trusted template
   settings, not from report data or raw user HTML. Every PDF adapter disables
   network access and JavaScript and renders in a bounded child process.
5. Record renderer id, version and output content hash with every generation so
   a library upgrade is visible and does not silently rewrite old versions.

## 7. Generated-document storage, lineage, regeneration and version lifecycle

### 7.1 Artifact identity and ownership

**Proposed:**

- A generated document belongs to one **artifact family** per report key,
  scope and output format, for example a stable family derived from
  `report:<report-key>:<format>` with validated id characters. Each generation
  appends an immutable version. Different formats of the same logical
  generation are separate families because each has a different media type and
  extension; they share a `generation_id` and source references in reporting
  metadata.
- A project-scoped document is owned by a project and appears in the project
  artifact browser and artifact API with `producer_kind = report_generation`,
  its report version, template version, format and creation metadata. Existing
  `workflow_step` rows keep the same fields and behavior.
- An organization-scoped document is owned by the organization and appears only
  in the organization document library. It is never listed by a project route
  and does not grant project access. The artifact subsystem owns both scopes;
  Reporting does not create a parallel version store.
- Bytes are content-addressed and immutable. The artifact API content route,
  authenticated download route, size limits, range behavior where applicable
  and existing backup/restore coverage apply. No route exposes an absolute path.
- Artifact type is a validated opaque name such as `report.document`; media
  types are limited to the declared format list (`application/pdf`, DOCX and
  XLSX media types). File names are generated safely from the report title,
  version and format.

### 7.2 Lineage and provenance

**Proposed:** every generation records two complementary forms of lineage:

1. **Artifact graph edges:** when source artifact versions exist in the same
   owning project, record edges from each source version to the generated
   document version with role `primary` (the main source) or `context` (supporting
   evidence). A refreshed or regenerated document also links to the previous
   generated version as `context` or `primary` according to the definition, so
   users can follow the document history. Edges obey existing graph rules and
   do not cross projects or organizations.
2. **Typed source references:** `report_generation_sources` in `reporting.db`
   records typed references to sources that are not artifact nodes, including
   `run`, `operation`, `work_item`, `commitment`, `reservation`, `resource`,
   `event`, `project`, `qa_report` and `report_generation`. Each row stores
   source id/version or `asOf`, provider id, field-projection policy, returned
   row count and snapshot hash; it stores no duplicated sensitive values.

Lineage UI on the artifact version shows source artifacts, run/step links, the
report definition/template/format, renderer version, `asOf`, generation actor,
template key/version and refresh/regeneration reason. The existing artifact
version detail can add additive fields or a report-provenance sub-object under
API v1; generated documents remain inspectable through the existing artifact
browser. The existing project export lineage display stays unchanged for old
artifacts.

### 7.3 Snapshot and regeneration semantics

A workflow run should not need to run again to regenerate a document. To make
that true for mutable Business Operations data as well as immutable workflow
artifacts, a generation stores a bounded **canonical input snapshot** containing
the normalized resolved data model and source references, protected with the
same sensitivity and access rules as the output. The snapshot is a canonical
JSON document in Reporting storage or artifact-backed restricted storage; it is
never exposed in list responses and never copied into audit metadata. Limits and retention apply to snapshots as well as documents; the
[Phase 0 decision record](document-reporting-phase0-decisions.md) approves the
16 MB snapshot cap, storage in `reporting.db`, 30-day retention and no spill
storage in the first slice (§D2.1).

Three user actions have distinct meanings:

| Action | Inputs | Result |
| --- | --- | --- |
| **Generate** | Published definition, template, caller parameters, current source data | New job; first version of the document family or a new version linked to previous outputs. |
| **Regenerate** | Existing generation snapshot, same definition/template version, same or explicitly selected renderer version | New render attempt without re-reading source systems or rerunning a workflow; produces identical content for the same renderer version or records a new version if renderer output changed. |
| **Refresh** | Existing definition/template selection, current source data and current `asOf` | New generation with a new snapshot and a new version linked to the previous generated document. Old versions remain unchanged. |

A generation is durable and idempotent: repeated requests with the same
idempotency key return the same job; a failed render leaves no visible artifact
version; cancellation is allowed before rendering starts and is best-effort
while a bounded renderer finishes. Old versions are never overwritten or
silently regenerated. If regenerated bytes and metadata are identical to an
existing version, the job records reuse of that artifact version instead of
creating a duplicate, unless the caller explicitly requests a new version for
an auditable delivery.

### 7.4 Review, QA gate and retention

Generated project artifacts can reuse artifact review decisions and ratings.
Report definitions choose whether a document requires review before a
report-specific delivery or export uses it; by default reporting does not alter
the existing project Markdown export gate. The
[Phase 0 decision record](document-reporting-phase0-decisions.md) approves
opt-in review (`none` or `artifact_review_required`) and requires the QA gate
query and export service to change together with explicit tests so
report-generated rows do not cause unexpected blockers on existing workflow
deliverables. Organization-scoped documents have no project QA gate; they
follow organization retention and permission rules.

Retention follows the owning project or organization policy. A generation
record and its provenance references must remain consistent when a document is
archived or superseded; deletion is an explicit audited operation, not an
incidental file cleanup. The
[Phase 0 decision record](document-reporting-phase0-decisions.md) approves the
retention, deletion, filesystem/backup protection and per-format determinism
rules (§D2.1 to §D2.4). Full-instance backup and restore must include
`reporting.db`, snapshots and generated artifacts, and restore must validate
generation-to-artifact references.

## 8. API, MCP and user experience

### 8.1 Proposed API surface

Routes are illustrative and require OpenAPI/generated-client work in a
follow-up issue. Follow existing `/api` conventions, active-organization
resolution, Problem Details, ETag/If-Match and idempotency keys.

| Route (proposed) | Purpose |
| --- | --- |
| `GET/POST /api/reports/definitions`, `GET/PATCH /api/reports/definitions/{key}` | List, create drafts, read and edit; publish is an explicit versioned action. |
| `POST /api/reports/definitions/{key}/publish`, `POST .../archive` | Publish an immutable version or archive a version from new use. |
| `GET/POST /api/reports/templates`, `GET/PATCH .../{key}`, `POST .../{key}/publish` | Organization template and branding version management. |
| `GET /api/reports/catalog` | Catalog of providers, datasets, typed fields, sensitivity and supported blocks for the current scope. |
| `POST /api/reports/generations` | Request generation with definition/template versions, format, scope, parameters and idempotency key. Returns a queued generation resource, not the file bytes. |
| `GET /api/reports/generations/{generationId}`, `POST .../cancel`, `POST .../regenerate`, `POST .../refresh` | Poll status, cancel, and create linked regeneration or refresh jobs. |
| `GET /api/reports/documents/{documentId}` and `.../content` | Read metadata/provenance and download bytes for organization-scoped documents through document authorization. Project-scoped documents also remain available through the existing artifact routes. |

Existing `/api/operations/reports/summary`, saved views and
`/api/operations/export` stay additive and unchanged. Existing project export
routes remain unchanged. A future MCP extension may expose read-only report
catalog/status tools after a separate scope and security review; no reporter,
export or admin tool is exposed in the initial slice.

### 8.2 User experience

**Proposed initial UI:**

- A **Reports** area with definitions, templates/branding and a generation
  history, plus a project Reports section for project-scoped definitions. The
  existing `/operations/reports` page remains the home of live summary, saved
  views and JSON/CSV exports; a link can open report definitions without
  replacing it.
- A definition editor edits fields, sections, formats, parameters and template
  selection from the server catalog. It validates before publishing and never
  asks for SQL, URLs, scripts or raw HTML.
- A preview shows a redacted/synthetic sample or a permitted preview. Preview
  never bypasses generation permissions.
- Generation shows queued/running/succeeded/failed/cancelled state, truncation
  or renderer warnings, source count, format, version and download action.
- A generated document view shows version history, source artifact/run links,
  operations source references, definition/template/renderer versions and
  refresh/regenerate actions. Unsupported or missing data is explained in plain
  language. Errors name the report and field or binding without leaking values.
- Screens are keyboard accessible, use the existing design system and text
  guidance, and add screenshot/accessibility baseline updates only when the UI
  issue is approved.

## 9. Proof of concept and measurable acceptance criteria

**Proposed POC:** a small end-to-end slice in a test data directory, not a
broad production feature set. It uses two data shapes to prove the service is
not workflow-specific:

1. **Workflow-generated business plan (project scope).** Use an existing
   project workflow output (for example a workflow with a declared document
   deliverable, such as `statement-of-work` or a seeded project artifact pair)
   plus project metadata. Bind the declared output/artifact version, render DOCX
   and PDF with the same content model, and record lineage to the source
   artifact, run, step and previous report version.
2. **Operational status report (organization scope).** Bind the existing
   Operations summary metrics and allowlisted `work_items`/`commitments`
   datasets for a fixed `asOf`. Render XLSX and PDF or DOCX (at least two formats)
   with counts, aging, a table and visible truncation behavior at the row cap.
   The report excludes personal/contact/assignee fields and unsafe event
   payloads, and stores an organization-scoped document protected by reporting
   permissions.

The POC must not add workflow-specific document code. It may use only
allowlisted data, seeded fixtures and fake or absent external credentials.

Measurable acceptance criteria:

| Area | Criterion |
| --- | --- |
| Multi-format model | One canonical model renders XLSX, DOCX and PDF with all supported blocks; every block has a renderer conformance test; an unsupported block is rejected before a generation job exists. |
| Definition and template versions | Publishing a definition or template creates an immutable version; an existing generation still reports the old versions; editing a draft does not affect generated output. |
| No workflow rerun | Generating, regenerating and refreshing a report leaves the originating run count and run status unchanged; asserted through API/store checks. |
| Lineage | Each output has source artifact edges and typed non-artifact source refs; a refresh links to the previous generated document; a cross-organization or cross-project source id is rejected. |
| Immutability and determinism | Old artifact versions and hashes are unchanged after refresh; regenerating from the same snapshot and renderer version produces the same canonical model digest. Byte-identical output is required for adapters that declare deterministic output and otherwise the adapter must document and test its canonical equivalence rule. |
| Sensitive-field exclusion | The Operations POC contains zero personal/contact/assignee columns and zero raw event payloads; a confidential field without a reporting grant is absent from model, snapshot, file and audit; a restricted field cannot be bound. |
| Authorization | Matrix tests cover owner/admin/manager/contributor/viewer intent, `reporting.read`, `reporting.manage`, `reporting.generate`, project-scoped versus organization-scoped access, agent/service token denial for management and generation, and 404 for cross-organization ids. |
| Audit | Mandatory generation, publish and download events exist with safe metadata; no document bytes, row values, parameters with sensitive values, prompts, paths or secrets appear in audit or API errors. |
| Renderer isolation and limits | A renderer makes zero network requests in the test harness; JavaScript and local-file access are disabled for HTML-to-PDF; row, image, output-size and timeout caps produce explicit errors or truncation and never a partial artifact version. |
| Performance baseline | On the reference CI/workstation, a report with 500 rows and a small image generates XLSX in under 5 seconds and DOCX/PDF in under 15 seconds, excluding first-time process warm-up; memory stays under 512 MB; larger inputs obey the configured caps. Record actual hardware and renderer versions with the evidence. |
| Crash recovery | A worker stopped during rendering leaves no visible artifact version; restart recovers or marks the job failed with a safe error and bounded retry behavior; the idempotency key prevents duplicate outputs. |
| Existing behavior | Existing artifact, QA, project export, Operations summary/export and saved-view tests keep passing; existing OpenAPI v1 responses remain backward compatible. |

## 10. Historical follow-up decomposition

The first-slice follow-ups R1–R14 below were subsequently implemented and
evidenced; the table is kept as the original decomposition. Scheduling,
workflow-triggered generation and external delivery were not part of this
first slice and remain future work.

| Follow-up | Scope and independent outcome |
| --- | --- |
| R1. Reporting module skeleton and contracts | Create `StoryForge.Reporting` with pure domain types (`ReportDefinition`, `ReportTemplate`, `ReportDocumentModel`, `ReportDataset`, `IReportRenderer`), catalog contracts, validation errors and unit tests. No persistence or routes. |
| R2. Reporting store and migrations | Add `reporting.db`, version tables, generation jobs, snapshot records and source refs with migrations, backup/restore coverage and concurrency tests. No renderer. |
| R3. Artifact owner/producer evolution | Extend the artifact subsystem for `report_generation` and organization-owned documents, preserve existing rows/API and resolve QA/export gate compatibility with focused regression tests. |
| R4. Permissions and audit contract | Add proposed Reporting permissions, central route policies, closed-category audit update, mandatory event validation/redaction tests and docs; no handlers yet. |
| R5. Data providers and sensitivity | Implement `operations.summary`, the six allowlisted operations datasets, project deliverables/artifact providers, catalog metadata and field projection/sensitivity tests. Reuse existing store projections, no direct SQL from Reporting. |
| R6. Definition and template publication | Implement versioned definition/template validation, publish/archive, branding asset checks, template capability validation and API tests. |
| R7. XLSX renderer | Implement and license-review the ClosedXML adapter, deterministic model rendering, cell type/formula-injection safety, caps and golden tests. |
| R8. DOCX renderer | Implement the Open XML SDK adapter with internal styles/tables/headers/images, safety checks, caps and golden tests. |
| R9. PDF renderer decision spike | Compare WeasyPrint and Playwright/Chromium on Windows/Linux packaging, offline isolation, fonts, licence/SBOM and latency; record a dated decision and follow-up adapter issue. Do not choose QuestPDF without an owner licence decision. |
| R10. PDF renderer adapter | Implement the approved PDF adapter behind `IReportRenderer`, including process isolation, no-network enforcement, resource caps, deterministic metadata and golden tests. |
| R11. Generation worker and API | Implement durable job claiming, idempotency, snapshot capture, retry/cancel, permissions re-check, endpoints, OpenAPI and generated UI types. |
| R12. Reporting UI (project and organization) | Build definitions/templates, catalog-driven editor, preview, generation status, version/lineage view and downloads; add accessibility and browser E2E coverage. |
| R13. POC and evidence | Build one project report and one Operations report across all three formats, run the measurable acceptance matrix, record performance/security evidence and update docs/contracts. |
| R14. Operations and workflow integration polish | Add links from existing deliverables/Operations reports pages, guide updates, deprecation/limit notes and operational backup/restore acceptance. |

Each follow-up must keep changes small, check the existing contract and manifest
rules, and include focused tests. R9 is a blocking decision before R10; R3 must
settle the QA gate question before generated artifacts are enabled in a
release.

## 11. Risks and open decisions

1. **PDF licence and packaging:** resolved by owner approval of the
   Playwright/Chromium headless-shell adapter, the added package size and the
   768 MB PDF worker limit. R10 implements the adapter, bundled browser and
   licence/checksum evidence; see the [R9 decision
   report](../reports/pdf-renderer-decision-2026-12-24.md) and the
   [R10 PDF renderer verification](../reports/pdf-renderer-verification.md).
   A paid/copyleft-free PDF library is not selected.
2. **Organization document ownership:** resolved by the
   [Phase 0 decision record](document-reporting-phase0-decisions.md) (§D1.1 and
   §D1.2). R3 implements the producer/owner migration and the organization
   document boundary. Keeping organization reports in a project remains
   rejected.
3. **QA/export gate semantics:** resolved by the
   [Phase 0 decision record](document-reporting-phase0-decisions.md) (§D1.3).
   Report-generated artifacts use opt-in artifact review for report delivery;
   existing project Markdown export and `QaSummary` exclude `report_generation`
   rows.
4. **Sensitive-field classification:** the first slice should use provider
   defaults (Operations allowlist, no confidential fields). Organization-defined
   classifications and grants need their own policy review; do not imply
   field-level RBAC that does not exist.
5. **Snapshot retention and size:** resolved by the
   [Phase 0 decision record](document-reporting-phase0-decisions.md) (§D2.1 to
   §D2.3): bounded 16 MB snapshots in `reporting.db`, 30-day retention, no spill
   storage in the first slice, and existing filesystem/backup protection with
   crash-safe deletes.
6. **Deterministic output:** resolved by the
   [Phase 0 decision record](document-reporting-phase0-decisions.md) (§D2.4):
   stable canonical model digest for every format, canonical equivalence for
   XLSX/DOCX, and PDF byte identity after `/CreationDate` and `/ModDate`
   normalization on the same host/renderer/font set. Renderer versions remain
   in provenance.
7. **Template scope:** arbitrary fonts, logos, HTML/CSS and charts increase
   security and cross-format rendering risk. Start with typed blocks and
   controlled tokens; charts are optional.
8. **Automation:** scheduled or rule-triggered report generation is not in the
   first slice. It needs an explicit automation identity, permission and audit
   design rather than reusing a human job silently.
9. **Existing project export:** the current single Markdown export remains
   limited and is not migrated in this design. A later issue may redirect it to
   the new renderer only after compatibility and QA gate tests.
10. **Import/export of report definitions:** not proposed here. If added later,
    definitions and templates need schema validation, version compatibility and
    no executable content.

## 12. Sources reviewed

Repository sources checked for this design (paths relative to the repository
root):

- `dotnet/src/StoryForge.Core/Artifacts/ArtifactNode.cs`, `ArtifactEdge.cs`,
  `ArtifactEdgeRole.cs`, `ArtifactGraph.cs`, `ArtifactStatus.cs`,
  `ArtifactTypeName.cs`, `ArtifactIds.cs`
- `dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunStore.cs`,
  `WorkflowRunStore.Revisions.cs`, `ArtifactSchema.cs`, `ProjectArtifactRow.cs`,
  `QaStore.cs`
- `dotnet/src/StoryForge.App/Web/Artifacts/ArtifactApi.cs`,
  `ArtifactEndpoints.cs`, `ArtifactModels.cs`, `ArtifactReviewApi.cs`,
  `ArtifactRevisionApi.cs`
- `dotnet/src/StoryForge.App/Web/Exports/ExportService.cs`,
  `ExportEndpoints.cs`, `ExportModels.cs`
- `dotnet/src/StoryForge.App/Web/Projects/QaApi.cs`, `QaSummary.cs`,
  `QaEndpoints.cs`, `ProjectModels.cs`
- `dotnet/src/StoryForge.Operations/OperationsStore.Phase7.Metrics.cs`,
  `OperationsStore.Phase7.Export.cs`, `OperationsStore.SavedViews.cs`
- `dotnet/src/StoryForge.App/Web/Operations/OperationsEndpoints.Phase7.cs`,
  `OperationsDtos.cs`
- `dotnet/src/StoryForge.App/Security/RbacCatalog.cs`,
  `RbacAuthorization.cs`; `dotnet/src/StoryForge.App/Web/Uploads/ProjectUploadStore.cs`
- `ui/src/lib/deliverables.ts`, `ui/src/components/ProjectExportPanel.tsx`,
  `ui/src/components/ProjectDeliverables.tsx`, `ui/src/components/RunDeliverables.tsx`,
  `ui/src/pages/OperationsReportsPage.tsx`
- `src/inference/mcp/tools.py`
- `docs/design/architecture.md`, `business-operations-layer.md`,
  `organization-rbac.md`, `security-audit.md`, `declarative-workflows.md`,
  `user-ownership-layer.md`; `docs/compatibility.md`; `docs/supply-chain/README.md`
  and `licence-policy.json`

External library and licence references checked on 2026-12-24:

- ClosedXML: <https://github.com/ClosedXML/ClosedXML> and MIT licence
  <https://github.com/ClosedXML/ClosedXML/blob/develop/LICENSE>
- Open XML SDK: <https://github.com/dotnet/Open-XML-SDK> and MIT licence
  <https://github.com/dotnet/Open-XML-SDK/blob/main/LICENSE>
- EPPlus licence overview: <https://www.epplussoftware.com/LicenseOverview>
- QuestPDF community licence and pricing: <https://questpdf.com/license/community.html>
  and <https://questpdf.com/pricing.html>
- Playwright: <https://github.com/microsoft/playwright> and Apache-2.0 licence
  <https://github.com/microsoft/playwright/blob/main/LICENSE>
- PuppeteerSharp: <https://www.puppeteersharp.com/>
- WeasyPrint: <https://github.com/Kozea/WeasyPrint> (BSD-3-Clause)
- Xceed Words for .NET: <https://xceed.com/products/net/words-for-net>
- Aspose.Words licensing: <https://docs.aspose.com/words/net/licensing>
- NPOI: <https://github.com/apache/poi> and .NET port
  <https://github.com/nissl-lab/npoi>
- MiniExcel: <https://github.com/mini-software/MiniExcel>
