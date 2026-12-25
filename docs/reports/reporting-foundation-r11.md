# Reporting foundation R11: durable generation worker and API

Date: 2026-12-25

Issue: #1083 (R11, report generation worker and API)

Base revision: `7ac8b98` (`origin/main` when the batch started)

Status: durable job storage, worker processing, generation HTTP routes,
OpenAPI contract and focused tests implemented. No UI, schedule, trigger
automation or workflow-specific code is added.

## Durable job and request model

- Reporting schema migration 3 (`reporting_generation_requests`) adds the
  frozen request record for each job: initiator type, id, name and bound
  organization, canonical parameters, `asOf`, time zone, locale, request kind
  (`generate`, `refresh`, `regenerate`) and optional previous generation id.
- `report_generation_jobs.row_version` is added and used with the expected
  version on worker claims and transitions, so stale workers cannot overwrite
  a cancelled, retried or recovered job.
- Idempotency keys are validated and stored per organization with the
  canonical request fingerprint (SHA-256). Replaying the same key and request
  returns the original job without a second output. Reusing a key with a
  different fingerprint returns `report.idempotency.conflict`.
- Parameter values are validated against the published definition parameters,
  including required values, types and allowed values. Parameter values are
  never written to audit metadata, job DTOs or snapshots.

## Worker processing and recovery

- The host worker claims runnable jobs with a lease and expected row version,
  re-checks the initiating caller's authority (active identity, role
  permission, project/org visibility and organization scope) and fails closed
  on denial. Write routes are human-only, so the initiating caller is a user.
- The worker captures a bounded canonical input snapshot from the approved
  reporting data providers under the initiating caller's authority. The
  snapshot stores labels, metadata, projected datasets and source references,
  not parameters or document bytes.
- Rendered output goes to a temporary file under the data directory
  (`tmp/reporting`), is hashed, and the temporary file is removed. The bytes
  are then written through the approved artifact writer
  (`AddReportGenerationArtifact` for projects or
  `AddOrganizationDocumentVersion` for organizations) in the hidden
  `pending` status. Only after the generation job records completion does the
  worker commit the artifact to the visible `draft` status. Source references
  and generation audit events are written after capture and completion.
- A stopped or crashed worker leaves no visible artifact. The pending row is
  hidden from artifact lists, detail, content and count routes. Lease recovery
  reuses a matching staged artifact, removes a mismatched or cancelled staged
  artifact, retries a running job within the bounded attempt limit, or marks
  it failed with the safe `report.lease_expired` error and writes the
  corresponding failed or cancelled audit event. The worker loop reconciles
  staged rows on each pass. A cancellation request is acknowledged by the
  worker and prevents a visible artifact. Hidden pending rows are also
  excluded from project artifact manifests.
- Regenerate copies the previous snapshot and reuses a completed artifact
  version when the snapshot and output hash match. Refresh captures fresh data
  and appends a new artifact version. Image blocks and template logos resolve
  validated project artifact versions (or organization documents) and fail
  with `report.document.asset-missing` when no validated bytes exist.
- Project definitions are listed only when published.
- Errors returned to clients and stored on jobs use the reporting error
  contract. They do not expose source data, parameter values, paths or
  internal exception text.

## HTTP routes

Organization routes under `/api/organizations/{organizationId}/reporting`:

- `GET /generations` and `POST /generations`
- `GET /generations/{generationId}`
- `POST /generations/{generationId}/refresh`
- `POST /generations/{generationId}/regenerate`
- `POST /generations/{generationId}/cancel`
- `GET /generations/{generationId}/download`

Project routes under `/api/projects/{projectId}/reporting`:

- `GET /definitions`
- `GET /generations` and `POST /generations`
- `GET /generations/{generationId}`
- `POST /generations/{generationId}/refresh`
- `POST /generations/{generationId}/regenerate`
- `POST /generations/{generationId}/cancel`
- `GET /generations/{generationId}/download`

Write routes require `Idempotency-Key` and return `202 Accepted` with a
`Location` header for a new job, or `200 OK` for an idempotent replay. List,
status and download routes require `reporting.read` with scope visibility, so
viewers can read generation output but cannot request, refresh, regenerate or
cancel jobs. Status detail includes generation provenance and source
references. Organization job detail returns its output document content link;
project job detail returns its download route. Download and completed status
reads write controlled reporting audit events. Only the initiating caller can
cancel a job; terminal jobs are unchanged by cancel.

## Tests added and updated

- `dotnet/tests/StoryForge.Tests/ReportingGenerationTests.cs` covers project
  XLSX and organization DOCX generation end to end through HTTP and the
  worker, idempotency replay and conflict, regenerate reuse and refresh new
  version, download bytes, source references, audit events without sensitive
  metadata, no workflow rerun, cross-scope rejection, viewer read access and
  write denial in network mode, safe parameter and provider errors,
  image/logo asset resolution and missing asset rejection, and restart
  recovery of an expired lease with a hidden staged artifact, terminal
  lease-expiry audit, cancellation and worker permission denial.
- Existing reporting schema migration assertions are updated to migration 3
  and the `reporting_generation_requests` migration name.
- Existing `ReportingStoreTests` continue to cover bounded retries, claim
  concurrency, cancellation states and expired lease recovery at the attempt
  limit.
