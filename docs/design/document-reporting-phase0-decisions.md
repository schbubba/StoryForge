# Document reporting — Phase 0 decisions

Status: **approved Phase 0 decisions for D1 and D2**. Date: 2026-12-24.
Design: [document-reporting-services.md](document-reporting-services.md).
Tracking: D1 issue #1074 (artifact ownership and QA/export gate) and D2 issue #1072 (snapshot retention and determinism).
Repository baseline checked: `origin/main` at `e8d7b3a`.

This record closes the two Phase 0 decision items that unblock R2, R3, R11 and
R13. It records policy and architecture directions only. It adds no runtime
code, database schema, migration, API route, UI, permission, audit code,
renderer adapter or dependency. The design document remains the reference for
existing behavior and proposed contracts.

**Outcome update (2026-12-26):** R10 and the first reporting slice are now
implemented with owner approval and recorded evidence. The PDF packaging and
768 MB worker cap gate below is resolved; see
[PDF renderer decision report](../reports/pdf-renderer-decision-2026-12-24.md),
[PDF renderer verification](../reports/pdf-renderer-verification.md) and
[Reporting POC acceptance evidence](../reports/reporting-poc-evidence.md).

## How to read this record

- **Existing:** already implemented by StoryForge today.
- **Approved:** accepted as the direction for the first Reporting slice and the
  follow-up issues named below.
- **Rejected:** considered and not selected; the reason is recorded.
- **Open gate:** not decided here; later work must stop at that gate.

## Decision summary

| # | Topic | Approved outcome | Follow-up impacts |
| --- | --- | --- | --- |
| D1.1 | Artifact producer and owner model | Approve explicit producer and owner metadata on the existing artifact subsystem: `workflow_step`, `upload` or `report_generation`; optional workflow origin; report generation id; exactly one owner scope (`project_id` or `organization_id`). | R3, R11, R13 |
| D1.2 | Organization document boundary | Organization-owned documents use a separate authenticated organization document route and storage boundary. They never appear through project routes and do not grant project access. | R3, R11, R13 |
| D1.3 | QA and export gate | Report-generated artifacts opt in to existing artifact review for report-specific delivery. Existing project Markdown export and `QaSummary` keep their current scope and explicitly exclude `report_generation` rows. | R3, R11, R13 |
| D2.1 | Snapshot storage, size and retention | Store bounded canonical snapshots in `reporting.db`, capped at 16 MB per generation with no spill to artifact storage in the first slice. Retain snapshots for 30 days after a terminal generation. | R2, R11, R13 |
| D2.2 | Generated document retention and deletion | Generated documents follow the owning project or organization artifact policy; the first slice adds no automatic age-based deletion. Delete metadata and bytes in a crash-safe order and keep snapshots and artifacts consistent. | R2, R11, R13 |
| D2.3 | Encryption, backup and restore | Use the existing data-directory filesystem permissions (no field-level encryption). Backups include `reporting.db`, snapshots and generated document bytes; restore verifies checksums and job state. | R2, R11, R13 |
| D2.4 | Determinism contract | Require a stable canonical model digest for every format. XLSX and DOCX use a documented canonical equivalence rule; PDF must be byte-identical after normalizing `/CreationDate` and `/ModDate` for the same host, renderer and pinned font set. | R2, R11, R13 |

The PDF packaging and memory gate from R9 was an **open gate** at the time of
this decision record. It is now resolved by owner approval of the
Playwright/Chromium package and the 768 MB PDF worker cap, recorded in the R9
and R10 evidence reports linked above.

## D1 — Artifact ownership and QA/export gate

### D1.1 Artifact producer and owner model

**Approved.** Extend the existing artifact subsystem with explicit producer and
owner metadata:

- `producer_kind` is one of `workflow_step`, `upload` or `report_generation`.
- Workflow origin fields (`run_id`, `step_id`, `attempt`) remain meaningful for
  `workflow_step` rows. They are nullable when the producer is not a workflow
  step. A generated report must never invent a workflow run, step or attempt.
- `report_generation_id` is set for `report_generation` rows and is absent for
  other producers.
- Owner scope is exactly one of `project_id` or `organization_id`. A row cannot
  have both or neither.

Existing `project_artifacts` rows keep their current identity, content,
versions, review state and API responses. The migration must preserve every
existing row and must make the producer and owner mapping explicit. Existing
upload behavior in `project_uploads` remains compatible; R3 must keep the
existing upload listing and reference behavior working while introducing the
shared producer/owner model.

**Rejected:** keeping generated documents only in Reporting or copying metadata
into the artifact browser. That creates two version, lineage, review, retention
and backup authorities.

**Rejected:** storing organization reports in a project. That would expose
organization documents to project members and make project removal or sharing
change organization access.

### D1.2 Organization document storage and route boundary

**Approved.** Organization-owned generated documents are stored by the existing
artifact subsystem under the organization document area. They are read and
written only through an authenticated organization document boundary:

- Organization document routes require an active organization role and
  `reporting.read`; project membership alone never grants access.
- Project-scoped documents keep project authorization and `artifact.read`.
- Organization document rows are never listed, counted or resolved through a
  project artifact route. Cross-organization and cross-project identifiers
  return not found without revealing their owner.
- Bytes remain content-addressed and immutable, under the existing size, backup
  and authenticated-download rules. No route exposes an absolute path.

The organization document boundary is a route and authorization boundary over
the same artifact store, not a second blob store or version table.

### D1.3 QA and export gate behavior

**Approved: opt-in artifact review, separate from the existing project QA gate.**

- The existing project Markdown export and `QaSummary` gate keep their current
  meaning and source set. Their queries explicitly include workflow-step
  artifacts as today and exclude `report_generation` rows. Report generation
  must not add blockers to an existing project export, and existing Markdown
  export must not start including generated reports. R3 must add regression
  tests for both directions.
- Report definitions record an explicit review policy: `none` (default) or
  `artifact_review_required`. Existing artifact review decisions and ratings
  remain the only review mechanism for generated project artifacts; Reporting
  does not create a second approval system.
- When a definition uses `artifact_review_required`, report-specific delivery
  or export paths require an approved review decision on the generated artifact
  version. The existing project Markdown export does not consume report
  artifacts in the first slice. Organization-scoped documents have no project
  QA gate and follow organization retention and permissions.
- Downloading an authorized generated document is not blocked by the QA gate
  unless its definition explicitly requires review for delivery. No unreviewed
  document is ever presented as approved.

**Rejected:** integrating `report_generation` into `QaSummary`. It would silently
change existing project export behavior and make an unrelated workflow deliverable
fail because a report draft lacks a review decision.

**Rejected:** a separate Reporting-only review workflow. It would duplicate the
artifact review authority, rulings and audit history.

### D1 impacts on R3, R11 and R13

- **R3:** add producer and owner metadata, nullable workflow origin, report
  generation id, organization document storage and route boundary, migration and
  backfill tests, and regression tests proving existing artifact APIs and
  project Markdown export are unchanged.
- **R11:** enforce the review policy on report-specific delivery paths, write
  organization-owned documents through the host adapter, and never create fake
  workflow runs.
- **R13:** show that a generated project report does not alter the existing
  project Markdown export gate, and show an opt-in reviewed report through the
  report delivery path.

## D2 — Snapshot retention and determinism policy

### D2.1 Snapshot storage, limits and retention

**Approved.** Each generation stores a bounded canonical input snapshot in
`reporting.db` in a dedicated snapshot table. The snapshot is the normalized
resolved data model plus source references, serialized as canonical UTF-8 JSON
and hashed with SHA-256. The snapshot is never returned in list responses, never
copied into audit metadata and uses the same access boundary as its generated
document.

Approved limits for the first slice:

- 1,000 rows default per dataset query and 5,000 rows maximum per table;
- 25 MB maximum generated document output;
- 16 MB maximum canonical snapshot serialized size;
- 50 sections maximum per report and 50 columns maximum per table;
- 20 assets maximum per document and 5 MB maximum per asset;
- 60-second render timeout and the PDF worker limit recorded by R9/R10.

A request that would exceed a limit fails before rendering with a typed limit
error. It does not truncate silently and does not create a partial artifact.
Snapshot data does not spill to artifact storage in the first slice; a snapshot
over 16 MB is rejected with `report.limit.exceeded`. Revisit spill storage only
with measured need and a separate storage decision.

**Approved retention:** snapshots are retained for 30 days after a generation
reaches a terminal state (completed, failed or cancelled). Expired snapshots are
deleted by idempotent cleanup; the generation record remains as provenance and
is marked snapshot-expired. Regeneration after expiry is unavailable; the user
must Refresh to create a new snapshot. A failed generation may use its retained
snapshot for a bounded retry until expiry.

### D2.2 Generated document retention and deletion

Generated document bytes and versions remain governed by the owning project or
organization artifact policy. The first slice adds no automatic age-based
deletion of generated documents. Authorized archive or delete actions follow
the existing artifact rules.

Deletion and cleanup are crash-safe and ordered:

1. Mark the generation or artifact version as deleted in a transaction; this
   immediately hides it from read and download paths.
2. Delete linked snapshot bytes when no remaining generation references them;
   expired-snapshot cleanup never deletes generated document bytes.
3. Delete artifact bytes and write the audit event. A retry of an interrupted
   cleanup is safe and leaves no visible partial version.

Deleting a snapshot does not rewrite or remove an existing generated document;
deleting an artifact version does not delete source artifacts or source data.
Provenance tombstones retain identifiers and hashes, not document bytes or
sensitive values.

### D2.3 Encryption at rest, backup and restore

**Approved:** follow the existing data-directory filesystem permissions and host
backup protection. This design does not claim field-level encryption at rest
and does not add a second vault or key hierarchy. Snapshots inherit the highest
sensitivity of their inputs. The host process enforces access; no API route
serves snapshot bytes.

Full-instance backup and restore include `reporting.db` (snapshots, generation
records and provenance), generated document bytes in the artifact subsystem,
and artifact metadata. Backups are protected by the existing backup encryption
and storage rules. Restore verifies snapshot and artifact hashes, preserves
idempotency keys and marks interrupted jobs failed or retryable rather than
leaving a partial artifact. Project-scoped backup and restore cover project
documents through existing artifact backup; organization-scoped documents are
covered by full-instance backup and organization removal/reset procedures.

### D2.4 Determinism contract per format

The following contract applies to every renderer:

- Record renderer id, exact renderer version, definition version, template
  version, snapshot hash, `asOf` and output SHA-256 with every generation.
- The canonical model digest is the lowercase SHA-256 of canonical UTF-8 JSON
  for the resolved model. The same snapshot, definition version, template
  version, locale, time zone and renderer version must produce the same
  canonical model digest.
- Fixed metadata timestamps come from the generation `asOf` or snapshot time,
  never from wall-clock time at render. No random identifiers or current-time
  fields enter output metadata. File names derive deterministically from the
  report title, version and format.
- Regeneration from the same snapshot, definition/template versions and
  renderer version reuses the existing artifact version when the output meets
  the format equivalence rule, unless the caller explicitly requests a new
  auditable version. A renderer upgrade creates a new artifact version and
  never silently rewrites old versions.
- Default fonts are pinned by the template fallback list and the deployed font
  package; renderer version and font environment are recorded in provenance.
  R10 must record Linux font packages and verify parity.

| Format | Equivalence rule | Fixed metadata and normalization | Required test |
| --- | --- | --- | --- |
| XLSX | **Canonical equivalence**, not byte identity. Compare all sheet names, cell values and types, styles, formulas-as-literal-text, named ranges and workbook structure, plus fixed core properties. Ignore only ZIP container timestamps, entry order and compression differences. | Set created/modified properties to the generation `asOf`; do not emit volatile GUIDs or auto-updating fields. Record library id/version. | Two renders of the same snapshot with the same library version pass canonical comparison; fixed properties match. |
| DOCX | **Canonical equivalence**, not byte identity. Compare `word/document.xml`, relationships, styles, numbering, headers/footers, media, and fixed core/app properties. Ignore only ZIP container timestamps, entry order and compression differences. | Set created/modified properties to the generation `asOf`; no external relationships or auto-updating fields. Record library id/version. | Two renders of the same snapshot with the same library version pass canonical comparison; fixed properties match and no external relationships exist. |
| PDF | **Byte-identical** for the same host, renderer version and pinned font set after normalizing only `/CreationDate` and `/ModDate` to the fixed generation timestamp. | Normalize `/CreationDate` and `/ModDate` to the generation `asOf`; document identifiers must not contain volatile values. If cross-platform font packages differ, compare canonical page count, text/layout content and metadata, and record the differing font package versions; R10 must approve the Linux result. | R9 measured byte-identical Playwright/Chromium output after date normalization on Windows; R10 must add the Linux golden check. |

The XLSX and DOCX rules are deliberately canonical rather than byte-identical
because ZIP container metadata can vary between otherwise identical documents.
They still forbid semantic drift: every visible value, style and fixed metadata
field must match. PDF raises the bar to byte identity where the renderer and
font set are controlled, following the measured R9 result.

**Rejected D2 options:**

- Spilling large snapshots to artifact storage in the first slice: rejected
  because 16 MB bounded snapshots do not need a second storage path, route
  boundary or backup rule yet. Revisit with measured demand.
- Automatic age-based deletion of generated documents: rejected because
  generated documents are evidence and follow explicit owning-scope artifact
  policy; snapshots have the 30-day expiry instead.
- Field-level encryption or a second vault for snapshots: rejected because the
  repository has no existing field-encryption mechanism and using one would
  imply a protection level the product does not provide. Snapshots use the
  existing data-directory and backup protection.
- Requiring byte-identical XLSX and DOCX: rejected because ZIP container
  timestamps and entry ordering can vary without changing visible content;
  canonical equivalence plus fixed metadata tests the semantic contract
  without forcing brittle container checks.

### D2 impacts on R2, R11 and R13

- **R2:** store bounded snapshots in `reporting.db`, enforce the size cap and
  the shared 60-second render timeout, compute snapshot hashes, keep 30-day
  retention and cleanup metadata, and cover backup/restore of snapshots with
  `reporting.db`.
- **R11:** enforce row, snapshot, section, asset and output limits; write
  renderer id/version and output hash; apply the review policy from D1; use the
  format equivalence rule for version reuse and golden tests.
- **R13:** demonstrate reproducible generation from a retained snapshot,
  canonical XLSX/DOCX equivalence, PDF date normalization, expiry/cleanup and
  backup/restore of `reporting.db` plus generated documents.

## Remaining open gates

- R10 PDF packaging and the 768 MB worker process-tree cap were approved and
  implemented; see the [R9 decision report](../reports/pdf-renderer-decision-2026-12-24.md)
  and [R10 verification](../reports/pdf-renderer-verification.md).
- Sensitive-field grants for `confidential` fields and any future organization
  classification policy remain outside the first slice; `restricted` fields
  never enter Reporting.
- Scheduled or rule-triggered generation remains outside the first slice and
  is a candidate in the
  [zero-paid-dependency feature opportunities report](../reports/no-paid-dependency-feature-opportunities-2026-12.md).
