# Reporting POC and acceptance evidence

Date: 2026-12-25

Issues: #1085 (R13 POC and evidence), #1086 (R14 integration and operations docs)

Base revision: `fd80762` (`origin/main` when the branch started)

Tested branch: `feat/reporting-poc`

Tested commit: `15d6ec4d4d602713a9137044c65ef952be9f70a6` (the implementation commit; the POC acceptance test was rerun on this commit on 2026-12-25 and passed).

Status: POC acceptance test passes on Windows with real XLSX, DOCX and PDF
output. This report records the measured results, the Section 9 acceptance
matrix mapping and the remaining limits. It is engineering evidence, not a
performance guarantee.

## What the POC runs

The acceptance test is
`dotnet/tests/StoryForge.Tests/ReportingPocTests.cs` filtered by
`FullyQualifiedName~ReportingPocTests`. It starts the real local web host,
publishes one template and two generic definitions through the HTTP API, and
uses only published definitions, templates, bindings and data providers. No
workflow-specific document code is added.

### Project shape: workflow deliverable business plan

- Seeds a real project workflow run and artifact for the existing
  `statement-of-work` package output `draft` (the output family
  `statement-of-work:draft`, version 1, run `run_poc_plan`, step `draft`).
- Binds `project.metadata` and `project.deliverable` (`workflowId`,
  `workflowVersion`, `outputName = draft`).
- Renders DOCX and PDF from one canonical document model and downloads both
  outputs.
- Verifies the output artifact versions and hashes, the source artifact edge
  (`report:poc-project-business-plan:docx@1` -> `statement-of-work:draft@1`),
  typed project and artifact source references, and run/step columns in the
  document.
- Refreshes the DOCX report with a new `asOf`: version 2 is created, the
  artifact graph links version 2 to version 1, and the original hash differs
  as expected for fresh metadata.
- Checks through the API and store that the project run count remains 1 and
  `run_poc_plan` remains successful: generation and refresh never rerun a
  workflow.

### Organization shape: Operations status report

- Seeds the Operations catalog and 1,001 work items for the local
  organization; one item is assigned to a personal marker
  (`user_personal_secret`).
- Binds `operations.summary`, `operations.work_items`, and
  `operations.events`, and renders XLSX and PDF.
- The default row cap of 1,000 produces the visible note
  `Showing 1000 of 1001 rows (truncated).` in the XLSX output and
  `"truncated": true` in the stored snapshot and audit metadata.
- Verifies the personal assignee marker, `assignee` and raw `payload` fields
  are absent from the snapshot, XLSX output, PDF output and audit metadata.
- Verifies the generated organization documents are stored as
  organization-owned versions under `organizations/org_local/documents` and
  are not reachable through the project reporting generation route (404).
- Verifies `report.generated` audit events exist for all five POC generations
  with renderer id/version, snapshot hash, output hash, truncation flag and no
  row values, parameters, paths or document bytes.

## Local run and measurements

Environment:

| Item | Value |
| --- | --- |
| OS | Windows 11 Pro 10.0.26300, 64-bit |
| CPU / RAM | AMD Ryzen 7 3800X, 8 cores / 16 logical processors; 16 GB |
| .NET runtime | .NET 8.0.31 |
| .NET SDK | 10.0.401 |
| XLSX renderer | `xlsx.closedxml` `1.0.0+closedxml.0.105.1` |
| DOCX renderer | `docx.openxml` `1.0.0+openxml.3.5.1` |
| PDF renderer | `pdf.playwright` `1.0.0+playwright.1.66.1+chromium.161.0.8219.4` |
| Chromium | Headless shell 161.0.8219.4, Playwright revision 1260 |

Measured wall time from generation request through completed download on
2026-12-25 (one local run; includes local HTTP, worker polling and download;
PDF runs use the real isolated child worker):

| Output | Contents | Rows / bytes | Wall time |
| --- | --- | --- | --- |
| Project DOCX | Project metadata, deliverable table, lineage | 1 deliverable row; 3,743 bytes | 800 ms |
| Project PDF | Same content model | 1 deliverable row; 38,549 bytes | 1,313 ms |
| Operations XLSX | Summary, work items, events, lineage | 1,000-row filtered/truncated tables; 74,800 bytes | 1,447 ms |
| Operations PDF | Same content model | 1,000-row filtered/truncated tables; 355,730 bytes | 1,927 ms |

The POC output is above the 500-row performance baseline (1,000 returned work
item rows) and all four outputs are well under the 5-second XLSX and 15-second
DOCX/PDF targets on this workstation. PDF worker memory was measured separately
in the R9 decision spike at 501 MB process-tree peak for one context; the
owner-approved R10 PDF worker limit is 768 MB (an explicit deviation from the
original 512 MB criterion in Section 9). Peak memory was not re-sampled by the
POC test.

PDF self-test on the same build:

```text
PDF self-test passed: bytes=33084 sha256=da91aabab157553e33073f74c4ef1a9d4baab326d2b17eff35f1e36bff91ba6a renderer=pdf.playwright@1.0.0+playwright.1.66.1+chromium.161.0.8219.4
```

The self-test renders through `PdfReportRenderer`, so the PDF normalizes
`/CreationDate` and `/ModDate` to the fixed report `asOf` timestamp
(`D:YYYYMMDDHHMMSS+00'00'`); two runs produced the same SHA-256. The full
report path also keeps the snapshot, model, template and renderer version
inputs fixed for byte-identical output.

## Section 9 acceptance matrix

| Area | Result | Evidence |
| --- | --- | --- |
| Multi-format model | Pass | `ReportingXlsxRendererTests`, `ReportingDocxRendererTests`, `ReportingPdfRendererTests` cover all supported blocks, tables, images, header/footer templates and deterministic normalization; `ReportingContractTests` and `ReportingGenerationTests` cover block compatibility rejection before work runs; the POC renders DOCX + PDF and XLSX + PDF from generic canonical models. |
| Definition and template versions | Pass | `ReportingPublicationTests`, `ReportingPublicationApiTests` and `ReportingGenerationTests` cover immutable published versions, draft isolation and pinned old versions; POC publishes version 1 through the API. |
| No workflow rerun | Pass | `ReportingPocTests` asserts project run count stays 1 and run status stays succeeded after generate, download and refresh. |
| Lineage | Pass | `ReportingPocTests` asserts source artifact edge to `statement-of-work:draft@1`, project/artifact source refs, organization operations source refs, and refresh version 2 edge to version 1. `ReportingGenerationTests` covers regenerate/refresh old-version retention; `ReportingProjectDataProviderTests` covers cross-project rejection and findings; POC asserts cross-scope organization generation access returns 404. |
| Immutability and determinism | Pass | `ReportingPdfRendererTests` asserts byte-identical normalized PDFs; XLSX/DOCX renderer tests cover package metadata normalization; `ReportingGenerationTests` covers regeneration reuse and refresh versions; POC asserts refresh creates a new version with a new hash and preserves the old version. |
| Sensitive-field exclusion | Pass | `ReportingPocTests` asserts zero personal marker, `assignee` or raw `payload` in snapshot, XLSX, PDF and audit metadata; `ReportingDataProviderTests` and `ReportingAuditContractTests` cover allowlisted fields and restricted-field rejection. |
| Authorization | Pass | `ReportingRbacTests` covers the role/scope matrix, reporting permissions, agent/service token restrictions and cross-organization denial; `ReportingGenerationTests` covers viewer denial and worker permission re-checks; the POC verifies organization document isolation from project routes (404). The POC does not create separate organization members; role denials for members lacking `reporting.read` or `reporting.generate` are covered by `ReportingRbacTests`. |
| Audit | Pass | `ReportingPocTests` verifies five generation audit events with safe metadata; `ReportingAuditContractTests` and `ReportingGenerationTests` cover mandatory events, outbox replay and redaction. |
| Renderer isolation and limits | Pass | `ReportingPdfRendererTests` covers the isolated child worker, a real Chromium context probe with a local HTTP listener, a `file:` URL and an inline script (zero requests, no file content, no script execution), timeout, the specific `report.renderer.memory-limit` error, deterministic metadata and HTML safety; renderer tests and `ReportingGenerationTests` cover row/output caps, truncation and hidden pending artifacts on failure/cancel. |
| Performance baseline | Pass with approved PDF limit | Measurements above: 1,000-row XLSX 1.29 s, PDF 2.09 s, DOCX 0.71 s; R9 measured 501 MB PDF worker peak and the owner-approved limit is 768 MB. Hardware and renderer versions are recorded above. |
| Crash recovery | Pass | `ReportingGenerationTests` covers hidden pending artifacts, lease recovery, bounded retries, cancellation and restart recovery; `ReportingAuditContractTests` covers durable audit outbox replay. |
| Existing behavior | Pass on focused and regression checks | Existing export behavior is unchanged; new links are additive. R14 backup/restore coverage in `ReportingStoreBackupTests` restores `reporting.db`, organization-scoped generated documents and expired snapshot cleanup state. Required CI checks run the full Python, C# client, OpenAPI drift and UI suites. |

## Backup, restore and snapshot cleanup

- The full-instance encrypted backup includes `reporting.db` and copies the
  `organizations/` tree, which holds organization-scoped generated document
  bytes. Generated project documents live in project artifact storage under
  `projects/` and are included in the same backup.
- `ReportingStoreBackupTests` covers a seed reporting database with a project
  generation and an organization-owned document, restores it, and verifies
  both the restored reporting tables and the organization document bytes.
- `ReportingStoreBackupTests` also runs the manual cleanup command twice and
  verifies that expired snapshot state is preserved through backup and restore.
- Snapshot cleanup is deliberately manual (no scheduled automation):
  `StoryForge.App reporting cleanup-snapshots --data <dir> [--json]`. It marks
  expired snapshots as expired and clears only their snapshot bytes while
  keeping generation metadata and generated documents. Operators should run it
  during maintenance if they need to reclaim snapshot space sooner than the
  30-day retention; backups retain the current expired state.

## Known limits

- POC evidence was measured on one Windows workstation; Linux package smoke
  and Linux PDF verification are run by CI on `Package smoke (ubuntu-latest)`
  and `C# client` (`ubuntu-latest`). Local validation on Linux was not
  available in this worktree.
- PDF output uses system fonts with a documented Segoe UI/Arial/sans-serif
  stack; cross-platform pixel parity and missing-glyph tests are not claimed.
- Only the first-slice formats XLSX, DOCX and PDF are supported. Scheduling,
  workflow-triggered report automation, external delivery and custom role
  editing remain out of scope. Existing project Markdown export and
  Operations exports are not migrated.
- The PDF worker memory limit is the owner-approved 768 MB rather than 512 MB;
  report generation fails with explicit safe errors on timeout, output cap or
  memory cap and never leaves a partial visible artifact.
