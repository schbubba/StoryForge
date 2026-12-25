# UI Agent Notes

This supplements the root `AGENTS.md` with UI-specific knowledge. The root
file still owns the review, branch, PR, CI, and issue-tracking process.
Statements below were checked against the code and tests unless marked
**Unverified** or **Open question**.

## Maintenance

Update this file when you change a shared UI primitive, route contract, API
client, layout rule, build command, or test/browser procedure, or when you
verify a reusable UI-specific convention or edge case. Add confirmed facts to
the right section, keep assumptions labeled, and remove resolved items from the
open list. Do not copy generic React advice or duplicate the root process rules.

## Architecture and page map

- Stack: React 19, React Router 7, TypeScript strict mode, Vite 8, Vitest 4,
  jsdom 29. `ui/src/main.tsx` mounts `BrowserRouter` + `App` inside
  `React.StrictMode`.
- Routed screens in `src/pages/` render inside `Layout` and put `PageHeader`
  first:
  - `CatalogPage` (`/`): workflow packages, project selection, model-driven
    inputs, outputs, models, steps, diagnostics and run start. Object inputs use
    `WorkflowInputEditor` and the helpers in `src/lib/workflowInputs.ts`; the
    facade re-exports shared field helpers from `workflowInputFields.ts`,
    model validation from `workflowInputValidation.ts`, and markdown/upload
    mapping from `workflowInputMarkdown.ts`. A JSON editor remains for complex
    values. The page validates fields before start,
    sends a stable `Idempotency-Key` for an unchanged retry, and links to recent
    runs. A query project missing from the first 200 is fetched by id and added
    when active. `uploadReferenceValue` and `uploadInputKind` in
    `src/lib/uploadInput.ts` own the binary and text handoff; markdown briefs map
    to object fields through `objectFromUpload`.
  - `ProjectsPage` (`/projects`): project list with archived filter, creation,
    and offset load-more paging (50 rows shown per page).
  - `ProjectPage` (`/projects/:projectId`): coordinator for the overview,
    edit/archive/restore actions, uploads, runs, approval queue, deliverables,
    export, QA review, artifact list/pagination and selected artifact; delegates
    actions, edit, uploads, deliverables, export, QA review, and artifact
    detail/preview/diff/review,     and links to the project's artifact browser. It
    loads the session actor and scopes for review actions and refreshes
    artifacts plus the QA and export panels after review changes. The Reports
    section (`project-reports`) delegates to `ProjectReportsPanel`: it records
    a published organization template override (`reporting.manage`), chooses
    published project-scoped definitions, previews bounded redacted data,
    starts generation jobs (`reporting.generate`), and shows generation
    history, authorized `/download` links, lineage and version comparison.
  - `ArtifactsPage` (`/artifacts`): searchable artifact browser with URL query
    state (`project`, `q`, `artifact`, `version`, `compare`). A project selector
    defaults to the first project; it loads every artifact family page with
    `loadProjectFamilies`, filters families/versions across ids, names, types,
    media types, statuses, hashes, run/step and attempts, shows versions with
    links to runs and a compare action, and renders the selected `ArtifactDetail`
    with the family versions, session actor/scopes and review actions. Upload
    and `revision` versions do not get run or step links; revision detail says
    it is a revision version with no run.
  - `RunsPage` (`/runs`): recent runs with project/workflow/status URL
    filters, 50-row load-more paging, active markers and error summaries.
  - `RunPage` (`/runs/:runId`): run facts, declared workflow deliverables and
    produced artifact versions (`RunDeliverables`), ordered attempt history and
    output references (`RunHistory`, preferring structured step
    `diagnosticEvents` over legacy string diagnostics), polling, SSE events with
    reconnect state, approvals/decisions, cancel, and recovery actions.
  - `ApprovalsPage` (`/approvals`): approval inbox across active and archived
    projects, oldest first, with project/run links, `?run=...&step=...` deep
    links, refresh, stale/closed notices, and a focused `ApprovalReviewPanel`
    that shows the prompt, resolved input content and decision controls and
    reports the resulting run state and next step.
  - `BatchesPage` (`/batches`): batch list with project/status URL filters,
    50-row load-more paging and active markers. `BatchCreateForm` opens from the
    page header, the unfiltered empty state or `?create=1`, loads workflow
    packages and detail, selects a project, workflow, version and optional
    provider/model overrides, edits one batch item at a time with
    `WorkflowInputEditor`, blocks duplicate submits and navigates to
    `/batches/{batchId}` after success. `BatchPage` (`/batches/:batchId`):
    batch details, child-run links, cancel for queued children, and a link to
    start a new batch.
  - `WorkflowBuilderPage` (`/workflow-builder`): starter templates, copy a
    published package or import a package zip; edits workflow profile, required
    capabilities, models and typed fields, inputs, final outputs, steps
    (contract-driven configuration, inputs, outputs, dependencies, conditions
    and connection binding) and structure order; saves, validates, exports and
    deletes drafts; starts draft test runs; lists, inspects, exports and
    publishes versions. `?draft=` selects a draft and `?copy=` preloads a copy.
    It needs `workflow.read`; without `workflow.write` it shows a read-only
    notice and disabled edit controls but still validates and exports saved
    drafts, and draft test runs need `workflow.execute` with the `run` scope.
  - `ReportingPage` (`/reporting`): organization reporting workspace with
    `reporting.read`; sections for catalog-driven definition drafts/publishing/
    archiving/version selection (`DefinitionEditor` plus binding, block, create
    and form children), template versions/allowed blocks (`TemplateEditor`
    plus version, create and form children), branding (`BrandingPanel`) and
    generation history (`ReportGenerationHistory` plus detail/compare children).
    `reporting.manage` controls definition, template and branding edits;
    `reporting.generate` controls previews, generation, refresh/regenerate and
    cancel. The page loads `/api/organizations/{id}/reporting/catalog` first;
    no active organization or missing `reporting.read` renders an empty or
    permission-denied state without reporting requests.
  - `OrganizationsPage` (`/organizations`): pending invitations with
    accept/reject; organization list with active badge, status, roles and
    Make active/Manage actions; create organization; organization profile and
    lifecycle (disable/enable/remove, except `org_local`); members and role
    drafts with save/remove; create local user; invitations with create/revoke;
    and ownership transfer. Controls follow the selected organization's
    permissions; refreshes use an alive guard and an incrementing generation so
    older responses after rapid active-organization changes are ignored.
  - `SettingsPage` (`/settings`): host info/readiness, safe host settings,
    providers and models, user connections and installation defaults,
    preferences, TLS, backups, diagnostics bundle, queryable errors/warnings
    (`DiagnosticOccurrencesPanel` with filters, fingerprint groups, pagination,
    details and run/step links), password change, document, API tokens,
    devices/pairing, API details, data summary and sign-out. `NotFoundPage`: `*`
    route in shell.
- Auth/connect shells also live in `src/pages/`: `LoginPage`, `SetupPage`, and
  `ConnectPage` render `<main className="connect auth-shell">` with their own
  heading, not `Layout` or `PageHeader`. `ErrorBoundary` and session loading
  use `connect error-shell`.
- `src/components/` holds shared primitives (`Layout`, `PageHeader`,
  `Feedback`, `HostSummary`, `PasswordChange`, `ConfirmDialog`,
  `ErrorBoundary`, `BrandMark`, `StatusBadge`) and focused project children
  (`ProjectActions`, `ProjectEditForm`, `ProjectUploads`, `ProjectDeliverables`,
  `DeliverableList`, `ProjectExportPanel`, `ProjectQaPanel`, `ArtifactDetail`,
  `ArtifactPreview`, `ArtifactDiff`, `ArtifactReviewPanel`,
  `ArtifactDecisionPanel`, `ArtifactRatingPanel`, `ArtifactRevisionPanel`,
  `HostSettingsPanel`, `ProviderSettingsPanel`, `HostTlsPanel`,
  `HostBackupsPanel`, `HostDiagnosticsPanel`, `DiagnosticOccurrencesPanel`,
  `ApiTokensPanel`, `RunHistory`,
  `RunDeliverables`, `QaBlockerList`, `ApprovalReviewPanel`,
  `ApprovalOutcomeCard`, `BatchCreateForm`, `SectionNav`, the connection and
  preference panels (`ConnectionsPanel`, `ConnectionCard`,
  `CreateConnectionForm`, `ConnectionCredentialForm`, `GrantCard`, `GrantForm`,
  `ProjectConnectionsPanel`, `UserPreferencesPanel`) and the workflow builder
  components (`WorkflowBuilderControls`, `WorkflowBuilderModelEditor`,
  `WorkflowBuilderStepEditor`, `WorkflowPackageList`, `WorkflowPackageReference`,
  `WorkflowPackageTags`, `WorkflowRunForm`, `WorkflowInputEditor`,
  `PackageDiagnostics`)). `RunHistory` is
  presentational and renders step attempts and artifact references; the focused
  project children own their fetch, error, retry, and busy state; do not move
  that state back into `ProjectPage`. `ApprovalReviewPanel` owns approval
  content loading, choice/note state and the decision submit guard;
  `ApprovalsPage` owns the cross-project queue, URL selection and outcome;
  `ApprovalOutcomeCard` renders the decision or closed result and loads the
  workflow for the next step when needed. `ArtifactReviewPanel` composes
  `ArtifactDecisionPanel`, `ArtifactRatingPanel` and `ArtifactRevisionPanel`,
  which own their own fetch, draft, confirmation, busy and error state; shared
  error-title, scope-message and revision-status helpers live in
  `src/lib/reviewErrors.ts`.   `ProjectQaPanel` owns QA status, report generation
  and blocker links and is separate from the approval inbox; `QaBlockerList`
  is the shared blocker list used by QA and export panels. The settings panels
  own their fetch, draft, action, confirm and error state; `useAsyncLoad` and
  `useAlive` in `src/lib/useAsyncLoad.ts` own settings resource reload/retry and
  stale-response guards. `src/lib/hostOperations.ts` owns permission wording,
  security mode labels, model state labels and safe endpoint display using only
  protocol, host and path. `src/lib/download.ts` saves downloaded text as a
  browser file.
- `src/api/client.ts` is the main-app API facade: it composes domain modules
  (`authApi`, `settingsApi`, `diagnosticsApi`, `connectionsApi`,
  `organizationsApi`, `workflowsApi`, `workflowBuilderApi`, `runsApi`,
  `projectsApi`, `artifactsApi`, `batchesApi`, `reportingApi`) and re-exports API types.
  Transport and shared error handling live in `src/api/http.ts`; type aliases
  live in `src/api/types.ts`. `src/lib/` holds formatting,
  certificate error helpers, host and fingerprint storage, native bridging,
  host probing, and saved-host recovery. `src/connect.tsx` is the separate
  Capacitor shell entry; it imports only the connect screen.

## State, routing, async ownership

- Routes inside `Layout`: `/`, `/workflow-builder`, `/projects`,
  `/projects/:projectId`, `/artifacts`, `/runs`, `/runs/:runId`, `/approvals`,
  `/batches`, `/batches/:batchId`, `/reporting`, `/organizations`, `/settings`,
  `*`; the app
  root wraps content in `ErrorBoundary`. `/setup` is special: `App.tsx` checks
  `window.location.pathname === '/setup'` before the session check and renders
  `SetupPage` outside the main routes.
- `App.tsx` wraps the routes in `SessionPermissionsProvider` and
  `OrganizationProvider`. `Layout` reads the active organization from that
  context and keys the outlet by active organization (except `/organizations`).
  The header `Active organization` selector is shown when the session has
  visible organizations; switching reloads organization-scoped data and sends
  `/projects/:id`, `/runs/:id` and `/batches/:id` back to their list routes.
- Route-parameter pages use a thin wrapper that reads the parameter and keys
  the inner component: `ProjectPage` keys `ProjectPageContent` by `projectId`;
  `RunPage` keys `RunPageContent` by `runId`; `BatchPage` keys `BatchPageContent`
  by `batchId`. The keyed component starts fresh,
  so a route change unmounts the old screen instead of rendering stale data
  before an effect runs. Do not replace this with an effect that clears state
  after the prop changes.
- `selected` artifact state belongs to `ProjectPageContent` or the
  `ArtifactsPage` URL query; `ArtifactDetail` is keyed by
  `projectId:artifactId:version`, and its `ArtifactPreview` and `ArtifactDiff`
  children use distinct keys. Changing selection remounts detail; changing the
  compare baseline updates `ArtifactDiff` through its props.
- Guard async work against unmounts and overlapping requests. `ProjectPageContent`,
  `ProjectsPage`, `CatalogPage`, `ProjectEditForm`, `ProjectUploads`, `RunPageContent`,
  `BatchesPage`, `BatchPageContent`, `ProjectActions`, `ArtifactDetail`,
  `ArtifactPreview`, `ArtifactDiff`, `ArtifactReviewPanel`,
  `ArtifactDecisionPanel`, `ArtifactRatingPanel`, `ArtifactRevisionPanel`,
  `ProjectQaPanel`, `ApprovalsPage`, `ApprovalReviewPanel`,
  `ApprovalOutcomeCard`, `BatchCreateForm`, `HostSettingsPanel`,
  `ProviderSettingsPanel`, `HostTlsPanel`, `HostBackupsPanel`,
  `HostDiagnosticsPanel`, `DiagnosticOccurrencesPanel`, `ApiTokensPanel`,
  `ConnectionsPanel`, `ProjectConnectionsPanel`, `UserPreferencesPanel`,
  `WorkflowBuilderPageContent` and `OrganizationsPageContent` use
  `alive`/`active` refs or local flags. `BatchCreateForm` owns workflow list/detail loading, item drafts,
  validation, submit error retry with the latest values and the synchronous
  duplicate-submit guard; `BatchesPage` keeps the form open state in the URL
  (`create=1`) and clears that parameter when the form closes.
  Request counters invalidate old responses
  (`loadRequest`, `listRequest`, `refreshRequest`, `actionRequest`); cleanup
  increments them on unmount. Check the guard after every `await` and before
  setting state in `catch`/`finally`. Polling clears its interval; `EventSource`
  closes on cleanup. Keying does not cancel in-flight work.
- Retry closures must use latest form values: `CatalogPage` and `ProjectsPage`
  keep a `formRef` of current values; `ProjectEditForm` keeps `valuesRef`;
  `ProjectUploads` keeps `fileRef`; `SettingsPage` keeps `scopesRef` for pairing.
  Tests cover retrying with updated inputs and scopes.
- `CatalogPage` initializes its selected project from `?project=` and resolves a
  project outside the first 200 through `api.getProject`. `ProjectPage` links
  back to the catalog with encoded `project` and optional `upload` query values.
  A text model receives the uploaded text; a binary model receives the upload
  artifact reference `{"uploadArtifactId":"<id>"}` without downloading the
  file. An object model accepts a JSON object or maps a markdown brief by
  matching headings or `Field: value` lines to model field names, using bullets
  for text arrays and a leading level-one heading for `title` or the only
  remaining required text field. The owner reviews the filled form before start.
  `ProjectUploads` shows the handoff link for uploads on active projects;
  archived projects show download only. `RunPage` links back to `/runs`, and the
  catalog's Recent runs link filters `/runs` by the selected workflow.
- `RunsPage` keeps filters in the URL query (`project`, `workflow=id@version`,
  `status`) and calls `api.listRuns` with the query object. It requests 51 rows,
  shows 50, and appends the next page without duplicate run IDs. While any shown
  run is active, it refreshes the newest 50 rows in the background every 2000 ms
  and merges them by run ID without dropping loaded rows. `BatchesPage` uses the
  same 51/50 paging with `project` and `status` filters and `api.listBatches`;
  `BatchCreateForm` sends `api.createBatch` with items shaped as `{ inputs }`,
  keeps inputs on a failed create, exposes retry, and navigates to the new
  batch after success.
- `RunPage` owns initial load of the run, `/api/runs/{runId}/steps` and
  `/api/runs/{runId}/artifacts`; `run.steps` is the fallback when the steps
  request fails, without timing. Polling runs every 2000 ms while `run` is absent
  or `isActive(status)` (`queued`, `running`, `waiting_for_approval`). It opens
  `/api/runs/{runId}/events` through `EventSource`, keeps all unique events
  ordered by sequence number (no event cap), ignores non-JSON keep-alive frames,
  relies on browser reconnect/Last-Event-ID, and shows connecting/live/
  reconnecting/polling-only/finished stream state and renders known safe event
  payload fields (`eventDetail` in `src/lib/runs.ts`), never unknown payload
  fields. `RunHistory` shows attempts
  in host order (attempt history from the steps API, ordered by rowid) with
  timing, runtime, output names, diagnostics and request IDs; output artifacts
  are a separate table and runtime names are history details, not workflow
  outputs. `recoveryFor` in `src/lib/runs.ts` picks retry step (failed run with
  a failed step), retry run (failed run with no attempts), resume
  (queued/running), or an unavailable explanation. Recovery controls need the
  `run` scope. It separates `loadError`, `historyError` and `actionError`;
  decision, cancel, retry-run, retry-step and resume share the action counter so
  only the latest action updates state. A refused action shows the server error
  and refreshes the run. Cancel confirmation uses `ConfirmDialog`.
- `ApprovalsPage` loads all projects with `includeArchived=true` (200-row
  pages) and each project's `/approvals` queue, loads `getRun` for every queue
  row, removes rows whose run is no longer waiting on that step, and sorts by
  run `updatedAt` ascending with server `ageSeconds` as the fallback. Selecting
  a row writes `run` and `step` to the URL query; an initial deep link selects
  the matching row, and a missing one shows a clear closed/stale notice. A
  successful or refused-closed decision removes the row locally; refresh removes
  stale rows and reports why. Selecting a queue item moves focus to the review
  workspace so keyboard users do not tab through the remaining queue in the
  stacked narrow layout. Decision success replaces the panel with
  `ApprovalOutcomeCard`, which shows the returned run status and resolves the
  direct next step names from the workflow package (fetching the workflow if it
  was still loading or failed during review); rejection shows the cancelled
  state and no next step. A closed result keeps the draft choice and note
  visible even though the panel unmounts.
- `loadProjectFamilies` in `src/lib/artifactFamilies.ts` owns artifact paging and
  family merging for `ProjectPage`, `ArtifactsPage` and approvals, including the
  upload offset quirk. `ApprovalReviewPanel` and `src/lib/approvalContent.ts` load
  workflow detail and project artifact families, map pending inputs through
  `WorkflowStepInput.from` (`<step>.<output>`), pick the newest artifact version
  from this run and source step, and preview `text/*`, `application/json`,
  `+json` and `image/svg+xml` content through `artifactContent`. Content cards
  show only the input label and consumed output text, never artifact paths,
  model paths, package metadata or request details. Missing sources or
  artifacts show a clear unavailable message; workflow, artifact-list and
  per-input content failures all offer retry. The decision form requires an
  Approve/Reject radio choice, keeps the optional note, guards against
  duplicate submits with a synchronous ref plus busy state, and keeps the note,
  choice and item on a non-closed failure. On a failed decision it refreshes the
  run; when the run or pending step moved on it switches to the closed result
  with the server error and request ID.
- `BatchPage` polls while the batch is absent or `batchIsActive(status)`
  (`queued`, `running`), shows child-run links, links to `/batches?create=1` to
  start another batch, and cancels with a confirmation dialog that explains
  only queued children are cancelled. It needs the `run`
  scope and explains why a finished batch cannot be cancelled. `batchCanCancel`
  matches the host: finished means `succeeded`, `failed`, `cancelled` or
  `partial`; `empty` still offers cancel. Batch statuses `partial` and `empty`
  have `StatusBadge` labels and styles.
- `SettingsPage` owns independent state for document, devices/access, pairing,
  and password change, and picks section links from `can(...)` permissions.
  Settings panels read permissions via `useSessionPermissions`; admin controls
  are gated by the permission each panel needs, and read-only sessions see data
  with clear permission notes when an action is unavailable. `ApiTokensPanel`
  and `DeviceAccessPanel` render only in Network mode with `auth.manage`;
  `PasswordChange` renders for Network self-service sessions.
  `HostSettingsPanel` keeps its draft on save errors and shows
  `restartRequired`; `ProviderSettingsPanel` composes `ProviderCard` and
  `useProviderActions` in `src/lib/useProviderActions.ts`, which owns the
  provider action busy/error/success lifecycle and per-provider credential,
  endpoint and model state. The panel verifies the saved endpoint or an
  optional entered endpoint, saves endpoints, toggles enablement, inspects
  models and loads/unloads models; `HostTlsPanel` shows status, generates,
  imports and downloads the CA without showing key material; `HostBackupsPanel`
  lists and creates backups;   `HostDiagnosticsPanel` creates one bundle and
  downloads it by bundle id; `DiagnosticOccurrencesPanel` queries
  `/api/diagnostics/occurrences` with time/severity/category/boundary/workflow/
  run/step/provider/integration/fingerprint filters, 50-row paging, client-side
  fingerprint groups from the current page, redacted allowlisted detail fields
  and run/step deep links, and hides all debug records; `ApiTokensPanel` loads token metadata, shows a new
  token once until dismissed and revokes after confirmation; device revoke also
  confirms. `useHostStatus` owns host info/readiness for both `SettingsPage` and
  `HostSummary`; it loads sequentially with separate errors. `HostSummary` uses
  the public readiness summary; `SettingsPage` passes `{ full: true }` to keep
  the full component check details. `PasswordChange` refreshes the device list
  after a successful change.
- No global state library. Session state is server cookies;
  `SessionPermissionsProvider` supplies the session actor, scopes and
  permissions, and `OrganizationProvider` supplies visible organizations,
  active organization and switching state. The only persistent UI values are
  the legacy compatibility keys `storivara.host` and
  `storivara.hostFingerprint` in `localStorage` (`src/lib/host.ts`), the native
  pinned host store, and the export
  session-storage key in `src/lib/exportStorage.ts`. `api.me()` records the
  current scopes in `src/api/session.ts` for scope-error text;
  `src/api/session.ts` also owns the session-expiry listener set.

## API client and generated types

- Main-app calls use relative same-origin URLs through the domain modules in
  `src/api/`; `request()` and `requestText()` in `src/api/http.ts` handle
  transport and share one error builder. `client.ts` composes the domain objects
  as `api` and re-exports the aliases from `src/api/types.ts`. Path IDs use
  `encodeURIComponent`. The UI never calls Python or reads project files.
- Types come from committed `src/api/generated/schema.d.ts`, generated from
  `../openapi.app.json` by `npm run generate`. CI regenerates it and fails on
  drift. Define aliases in `src/api/types.ts` and re-export them from
  `client.ts`; never hand-edit generated types.
- Run/batch client methods include `listRuns` (query object with
  `workflowId`, `workflowVersion`, `projectId`, `status`, `limit`, `offset`),
  `getRun`, `getRunSteps`, `getRunArtifacts`, `retryRun`, `retryStep`,
  `resumeRun`, `cancelRun`, `decide`, `listBatches`, `createBatch`, `getBatch`
  and `cancelBatch`. The exported `BatchCreateRequest`/`BatchItem` aliases
  widen the generated `BatchItem.inputs` placeholder to a JSON object because
  the OpenAPI schema omits `additionalProperties`. `openapi.app.json` includes
  the `WorkflowRunArtifact` response
  schema for `/api/runs/{runId}/artifacts`. The UI shows artifact IDs and output
  names, not filesystem paths.
- `request()` sends JSON `Accept`, adds `Content-Type: application/json` for
  non-FormData bodies, and adds `X-CSRF-Token` from the `sf_csrf` cookie on
  non-GET/HEAD requests. `requestDetailed()` also reads the response `ETag`;
  `api.getProject`, `updateProject`, `archiveProject` and `restoreProject`
  return `{ project, etag }`, and mutations send `If-Match` when an ETag is
  known. `api.uploadProjectFile` posts one FormData file; `requestText()` fetches
  artifact and upload content and returns raw text.
- Reporting methods live in `src/api/reportingApi.ts`: organization and
  project catalogs (`reportCatalog`, `projectReportCatalog`), definition and
  template version list/get/create/update/publish/archive calls, branding,
  project template override get/save, generation list/get/request/refresh/
  regenerate/cancel for organization and project scopes, and non-persistent
  preview calls. Generation create/refresh/regenerate requests send a stable
  `Idempotency-Key` from `newReportingIdempotencyKey`. `reporting.read` maps to
  the `read` scope fallback, `reporting.manage` to `admin`, and
  `reporting.generate` to `run`. Generation downloads use the server-provided
  `outputContentUrl` in an anchor; the UI does not fetch document bytes or
  perform document rendering.
- Review methods cover `getArtifactRatings`, `recordArtifactDecision`,
  `rateArtifact`, `listProjectRevisions`, `requestArtifactRevision`,
  `decideArtifactRevision`, `getProjectQaStatus` and `runProjectQaReport`. All
  use relative same-origin paths with encoded ids and the `?projectId=` artifact
  query; request bodies carry the current session actor and omit empty notes.
- Settings methods cover `hostSettings`, `updateHostSettings`, `listProviders`,
  `verifyProvider`, `updateProvider`, `listProviderModels`, `listRuntimeModels`,
  `loadProviderModel`, `unloadProviderModel`, `listHostBackups`,
  `createHostBackup`, `createDiagnosticsBundle`, `downloadDiagnosticsBundle`,
  `listDiagnosticOccurrences`, `getDiagnosticOccurrence`, `tlsStatus`,
  `downloadLocalCa`, `generateHostCertificate`,
  `importHostCertificate`, `tokens`, `createToken` and `revokeToken`.
  `downloadLocalCa` and `downloadDiagnosticsBundle` use `requestText`; the
  latter fetches by encoded bundle id and ignores any external download URL.
  `saveTextFile` in `src/lib/download.ts` saves the response as a browser file.
- `ApiError` carries `status`, `diagnostics`, `blockingRunIds`, `blockers`,
  `requestId`; `requestId` comes from the response `X-Request-Id` header, not the
  body. `blockers` holds `QaBlocker` rows from a blocked export. Use
  `errorState(cause, retry?)` to preserve the request id.
- `/openapi.app.json` is fetched and proxied by Vite. `api.info()` reads
  `/api/info`, `api.readiness()` reads the full `/api/health/ready`, and
  `api.readinessSummary()` reads the public `/api/health/ready/summary`; setup, login,
  password change, devices, pairing, projects, runs, approvals, artifacts,
  content, diff, and export use `api`.
- `request()`/`requestText()` in `src/api/http.ts` share one error builder and
  notify `onSessionExpired` on a protected 401.
  `App.tsx` subscribes and switches to `LoginPage` with an expiry notice. A
  login, setup, `/api/auth/me`, or the exact wrong-current-password 401 does not
  notify. `api.me()` stores the current scopes for `errorMessage()`; a 403
  scope error names those scopes and suggests the owner or a new pairing.
- `api.artifactContent(detail.contentLink)` uses the detail's `contentLink`
  for text and JSON preview and for line-diff inputs. `ArtifactPreview` formats
  JSON for reading, parses JSON before limiting long formatted previews, bounds
  preview reads to 256 KiB and 200,000 characters, renders `image/*`, `audio/*`
  and `video/*` directly from the content link so the browser can send range
  requests for seeking, and shows a message plus the detail download action for
  large, binary or unsupported content. `ArtifactDetail` owns a per-version
  content-promise map (`loadContent`) shared by `ArtifactPreview` and
  `ArtifactDiff`; failed promises are evicted so preview or diff retry works,
  while concurrent or repeated reads of the same content link share one request
  in direct compare and `?compare=...` deep-link flows. `ArtifactDiff`
  builds line candidates from family versions and parent links, computes the
  line diff in `src/lib/lineDiff.ts` (bounded to 20,000 lines and 4M cells), and
  distinguishes first-version, missing-previous (404 on the baseline), oversized
  or non-text input, and retryable failures. A single `resetComparison` helper
  invalidates in-flight requests, clears busy/results and resets the auto-run
  guard when the baseline or an incoming `compare` value changes. The host
  `/diff` endpoint remains available but the UI line diff reads version content.
- On Windows, `npm run generate` can report an LF/CRLF line-ending warning even
  when content is unchanged. Verify
  `git diff --exit-code -- src/api/generated`; do not commit line-ending churn.

## Authentication and session behavior

- `App.tsx` calls `api.me()` once on mount: loading shows
  `Checking the host session…`; a 401 shows `LoginPage`; any other error is
  treated as ready so page-level errors can render. It also subscribes to
  `onSessionExpired`; a protected 401 after the app is ready shows `LoginPage`
  with "Your session expired. Sign in again to continue." The current URL is
  kept, so a successful sign-in reloads the same page.
- Login success and Settings sign-out call `window.location.reload()`. Do not
  write SPA-only tests that expect these flows to stay mounted.
- Login maps status 401 with an empty/generic fallback message to "The name or
  password is wrong.", preserves host lockout messages, and maps non-`ApiError`
  failures to "Cannot reach the host." It validates a non-empty owner name and
  password before sending. `HostSummary` shows product, version, security mode,
  and readiness from the public summary before sign-in; it shows `Ready` or
  `Degraded` and does not show component checks.
- Setup is loopback-only on `/setup`; it validates the token, a two-character
  owner name, and a 12-character password before sending. Success shows the
  restart instruction and does not navigate automatically.
- Password change is available in Settings for a Network self-service session
  (a human session with admin credentials). It requires the current password, a
  12-character new password, and a matching confirmation. A wrong current
  password is a 401 but is not treated as session expiry. Success keeps the
  current session, clears the fields, and refreshes the device list.
- Role- and scope-gated controls use `useSessionPermissions` (`can(permission,
  fallbackScope)`). The permission matrix lives in
  `docs/design/organization-rbac.md` and route policies; UI components check the
  permission each action needs. `ProjectActions` uses `project.archive` or
  `project.restore`; `ProjectEditForm` uses `project.update`; `ProjectUploads`
  uses `artifact.write`; `ProjectExportPanel` uses `project.export` to show
  export and `artifact.read` for download; `ProjectConnectionsPanel` uses
  `project.connections.manage`. Settings: `HostSettingsPanel`,
  `ProviderSettingsPanel`, `HostTlsPanel` and `HostBackupsPanel` read with
  `installation.read` and change with `installation.manage`;
  `HostDiagnosticsPanel` needs `installation.manage` for the whole card.
  `DiagnosticOccurrencesPanel` renders only when `installation.manage` is
  allowed, with no separate permission message. `ConnectionsPanel` gates
  management with `connection.manage`; `UserPreferencesPanel` uses the
  self-service session rule; `ApiTokensPanel` and `DeviceAccessPanel` render
  only in Network mode with `auth.manage`; `PasswordChange` renders for Network
  self-service sessions. `WorkflowBuilderPage` shows a read-only notice without
  `workflow.write`; `OrganizationsPage` gates each action with the selected
  organization's permissions. `ProjectExportPanel` hides export while the review
  gate is open or no artifact is approved and hides it for archived projects
  until restored.

## Errors, loading, busy, and confirmation

- Shared feedback lives in `src/components/Feedback.tsx`:
  - `errorState(cause, retry?)` creates `{ message, requestId, retry? }` from
    `ApiError`/other errors; `messageError(message, requestId?)` is for local
    validation errors without a retry.
  - `ErrorNotice` renders `role="alert"`, message, request ID when present,
    optional children, and a busy-aware retry button. `RunPage` passes
    `retryBusy`/`retryBusyLabel` while a load retry is in progress.
  -   `BusyButton` defaults to `type="button"`, disables while busy, sets
    `aria-busy`, and swaps to `busyLabel`; forms set `aria-busy={busy}`.
    `ApprovalsPage` uses `BusyButton` for refresh, and `ApprovalReviewPanel`
    keeps its form disabled while submitting.
  - `LoadingState` uses `role="status"` with polite live updates. Show it for
    initial loads without data; keep existing data during reloads and avoid
    empty states when load failed. `ProjectPage` hides project sections when
    the project load fails.
  - `EmptyState` is the shared empty presentation; `PermissionDenied` is a
    warning `role="status"` notice.
- Retry policy (verified): retry appears for load/refresh operations, failed
  run start/create/open, export, device revoke, pairing, artifact
  detail/diff/preview, project edit/upload, project archive/restore, and
  approval inbox content/workflow loads. Run
  recovery actions (retry step, retry run, resume) and batch cancel show the
  action error without a retry button and refresh the run or batch state; a
  refused state change keeps the server explanation and request ID. A
  stale 412 project write offers `Reload project`; a blocked archive shows its
  blocking run links and `Reload project`; other archive/restore failures retry
  the action.   Retry is omitted for validation errors, setup/login/connect/
  password form failures, run decisions/cancel, and approval decisions. `HostSummary`
  offers a compact retry for a failed host-info load; its failure text is a
  status, not an alert, so the sign-in form error remains the only alert.
- `errorMessage()` maps a 403 scope refusal to the current session scopes, a
  missing/expired CSRF token to a reload-and-sign-in instruction, and a
  `TypeError` network failure to "Cannot reach the host. Check that it is
  running and try again."
- Keep action errors separate from load errors and existing content. In
  `RunPage`, failed decision/cancel does not clear the run; in `SettingsPage`,
  host/document/access errors are independent. After a successful project
  create followed by a failed list refresh, `ProjectsPage` retries the reload,
  not the create.
- `ConfirmDialog` focuses Cancel for `danger` dialogs and Confirm otherwise,
  traps Tab/Shift+Tab inside, handles Escape and backdrop clicks unless busy,
  disables both buttons and focuses the dialog while busy, and restores focus
  on close. `RunPage` run cancel, `BatchPage` batch cancel, artifact
  approve/reject and revision accept/reject/rollback use it; archive and
  restore execute immediately.
- Artifact review actions are separate from run decisions. Conflict (409),
  missing artifact content or version (404), and timeout/runtime failures keep
  the draft decision note, rating note or revision instruction in place and
  show a titled `ErrorNotice` with the server message and request id. Project
  QA shows the export gate, blocker links to the artifact browser with project,
  artifact and version query values (built by `artifactBrowserUrl` in
  `src/lib/artifacts.ts`), stored reports and latest review/calibration; a
  blocked export names the open QA gate and lists its blockers with artifact
  links; `ProjectExportPanel` shows the same blocker links both before export
  when the gate is open and from a 409 refusal.
- `ErrorBoundary` is a class component at the app root. It catches render
  errors only, logs to the console, and shows Reload page / Go to workflows.
  Fetch failures stay local to pages.

## Responsive layout and accessibility

- Styling is one stylesheet, `src/styles.css`, with light/dark custom
  properties via `prefers-color-scheme` and reduced-motion overrides.
- `BrandMark` in `src/components/BrandMark.tsx` is the shared brand asset
  component. It renders `/brand/storyforge-emblem.svg` (compact mark; header and
  favicon) or `/brand/storyforge-hammer.svg` (sign-in, setup and connect
  screens). Both are transparent SVG files under `ui/public/brand/`. The
  component is decorative by default (`alt=""`, `aria-hidden="true"`) and
  accepts `label` for a meaningful image. Use `framed="sm" | "lg"` for the
  shared `.brand-mark-tile` dark tile and `BrandHeading` for auth screens; keep
  the brand link's accessible name `StoryForge` and do not add ad hoc icon
  image markup. `index.html` and `connect.html` set the emblem as the SVG
  favicon.
- `Layout` provides a skip link (`#main-content`), the organization selector
  when the session has visible organizations, a labeled primary `<nav>` with
  active `NavLink` state, and `<main id="main-content" tabIndex={-1}>`.
  The skip link is off-screen with `translateY` and becomes visible on focus.
  Preserve the target id and tabIndex when changing the shell. Route path
  changes focus `<main>` after the first render; the offline/online window
  events drive a `role="status"` `.offline-notice` in the shell. At or below
  800 px the eight primary links collapse into a labelled `Menu` disclosure
  (`aria-expanded`, `aria-controls="primary-navigation"`, `data-open`) that
  shows the active section label and expands into a full-width list; wider
  layouts keep the single-row nav.
  Escape, outside-click, toggle and same-route link close return focus to the
  Menu button; route changes close the menu and let the existing route focus
  stay on `<main>`. When the viewport widens past 800 px, the menu resets to
  closed so narrowing again does not reopen it.
- Focus-visible styling is a 3 px outline with 2 px offset on links, buttons,
  inputs, textareas, selects, and `[tabindex]`. Do not remove it; the main
  content's non-visible focus outline is intentional for skip-link focus.
- Selecting a workflow in `CatalogPage` or a version in `ArtifactsPage` or the
  Project artifact list moves focus to the named detail heading or region
  (`tabIndex={-1}`) and scrolls it into view through `focusDetailElement` in
  `src/lib/detailFocus.ts`. Smooth scrolling is skipped under
  `prefers-reduced-motion`; initial load and URL history changes do not move
  focus, and the detail stays in flow for the next Tab.
- `ProjectPage`, `RunPage` and `SettingsPage` render `SectionNav` with native
  anchor links to stable heading IDs (`tabIndex={-1}`) for their rendered major
  sections; Settings includes admin-only and loaded sections only when they
  render.   Activation updates the router hash (preserving path and search), focuses the
  heading and scrolls immediately through `focusDetailElement`. The existing
  `RunPage` hash effect only scrolls `#step-...` deep links. `.section-nav-list`
  wraps links without horizontal overflow.
- Pair labels with controls using `<label className="field"><span>…`; tests
  find inputs by label (`Password`, `Project`) and controls by role/name.
  Required auth inputs use a `.required-field` span whose CSS `::after` shows
  the marker; the DOM label text stays stable for tests, while Chromium may
  include the generated star in the accessible name. Other forms use the
  `.required` marker.
- Responsive rules: `.content` is fluid with `max-width: 1100px`,
  `min-width: 0`, and padding that drops at 600 px; `.page` is a column with
  `min-width: 0`; `.catalog` is two columns until 800 px; `.approvals-layout`
  stacks the queue over the review pane at 800 px, `.artifacts-layout` stacks
  the artifact list over the detail pane at 800 px and `.artifact-filters`
  stacks its fields at 800 px; `.approval-review-grid`
  stacks content over decision controls at 900 px; `.facts` collapses to one
  column at 600 px; `.connect` uses `min(420px, calc(100% - 2rem))` and tighter
  vertical margin below 600 px. At or below 800 px `.topbar` uses the compact
  Menu disclosure and hides the primary nav until it opens; `.section-nav-list`
  wraps so the in-page navigator does not overflow at 390 px.
- Tables must be wrapped in `.table-wrap` (`overflow-x: auto`, max-width 100%).
  `.table` has `min-width: 36rem`, so un-wrapped tables can overflow narrow
  pages. Every scrollable `.table-wrap` is a focusable `role="region"` with a
  descriptive `aria-label` and `tabIndex={0}` so keyboard users can scroll wide
  tables. Artifact previews use `<pre>` with internal horizontal scrolling.
  Headings, paragraphs, code, and facts use `overflow-wrap: anywhere`; inputs
  and media are capped at 100% width.
- Light/dark variables own text and control contrast: `--control-line` for
  inputs, selects and package cards (3:1 minimum) and `--neutral`,
  `--waiting-bg`/`--waiting-text`/`--waiting-border` for badges. Do not add
  hard-coded badge colors. `src/styles.test.ts` checks the contrast tokens and
  the focus/reduced-motion/table/coarse-pointer CSS contract.
- `@media (pointer: coarse), (any-pointer: coarse)` gives buttons, nav links,
  inputs, selects, check/radio fields, skip link, brand, table links and facts
  links a 44 px minimum target; checkboxes/radios are at least 24 px and their
  label rows are 44 px. Keep touch targets when changing control markup.
- Audio/video previews carry `aria-label="Preview of <name>"` and the pairing
  QR SVG carries `aria-label="Pairing QR code"` plus a title. Label every new
  media/icon control the same way.
- `ConfirmDialog` and `ErrorNotice` provide dialog/alert semantics;
  `LoadingState` provides status semantics.

## Capacitor shell

- `capacitor.config.ts`: legacy compatibility app id `dev.storivara.os`, app
  name `StoryForge`,
  `webDir: 'dist-connect'`, `CapacitorHttp.enabled: true`,
  `server.androidScheme: 'https'`, `server.allowNavigation: ['*']`. The wildcard
  lets the host UI receive the Capacitor bridge and `CapacitorHttp` injection;
  `StoryForgeNative` `shouldOverrideLoad` is the actual navigation allowlist
  (local app origin and the paired host origin only).
- `npm run build:shell` builds only `connect.html`/`src/connect.tsx` into
  `dist-connect`, then renames `connect.html` to `index.html`. The full app is
  not bundled into the native shell.
- Native pinning plugin: local package `@storyforge/capacitor-native` in
  `native/capacitor-native` (Java Android and Swift iOS). API:
  `probe({url, fingerprint?}) -> {status, body, fingerprint?}`,
  `setPinnedHost({origin, fingerprint?})`, `clearPinnedHost()`. The plugin
  stores one paired origin and its confirmed 64-hex leaf SHA-256 fingerprint
  (Android `storyforge_native` SharedPreferences; iOS `UserDefaults`).
  - Android: `PinnedTls` compares the leaf SHA-256 in a custom TrustManager;
    `probe` uses `HttpsURLConnection` with redirects off. With no expected pin,
    the discovery probe returns the observed leaf for user confirmation and
    does not store it. `PinnedWebViewClient` extends `BridgeWebViewClient`,
    pre-verifies requests to the pinned origin (including form POSTs) and
    proceeds on WebView SSL errors only for a valid matching leaf. A mismatch
    clears the pin and reloads the local shell. The recovery guard resets after
    scheduling the reload so later rotations recover again.
    `io.ionic.sslpinning.SSLPinning` supplies the pinned `SSLSocketFactory` to
    `CapacitorHttp` and fails closed with a rejecting socket factory when an
    HTTPS origin is stored but its fingerprint is missing or corrupt. The
    plugin manifest adds the Android `CAMERA` permission (camera feature not
    required).
  - iOS: `StoryForgeNativePlugin` implements `shouldOverrideLoad` and
    `handleWKWebViewURLAuthenticationChallenge`; `StoryForgeTls.evaluate`
    compares the leaf SHA-256, then validates the SSL policy (hostname and
    validity) with that leaf as the only anchor.
    `SSLPinningHttpRequestHandlerClass` is the CapacitorHttp reflection hook
    and routes patched fetch/XHR through the pinned URLSession delegate; a
    mismatch clears the pin and reloads the local app start URL. The generated
    `ios/App/App/Info.plist` needs `NSCameraUsageDescription` for scanning.
  - No CORS: the host UI and API share the host origin. Do not add CORS headers
    or use a plain cross-origin fetch for the native probe.
  - Native projects are not checked in and CI does not build them. Keep Swift
    and Java changes small and verify reflection hooks against the installed
    `@capacitor/*` sources.
- `@capacitor/barcode-scanner` provides camera QR scanning on Android and iOS
  through `src/lib/native.ts` (`scanPairingQr`). `ConnectPage` shows the native
  "Scan QR code" button only on native platforms. A scanned value must parse as
  a StoryForge pairing link; a cancelled scan is quiet, camera denial explains
  how to allow access, and other scan failures tell the user to paste the link.
  The paste-link, manual host URL and one-time code paths remain on every
  platform.
- `src/connect.tsx`: a saved non-native host loads directly via
  `window.location.replace`; a saved native host is probed by `resumeSavedHost`
  with the pin saved before the probe. The probe uses `GET {host}/api/info`, a
  public route, and checks the body is a StoryForge host, not only the status.
  A missing or invalid pin for a saved HTTPS host, a certificate mismatch,
  non-2xx, an invalid body or a network failure clears `storivara.host`,
  `storivara.hostFingerprint` and the native pin, and shows the connect screen
  with the saved host and a recovery message. Certificate failures use
  `src/lib/certificate.ts` messages: pair again with a new QR code, and warn
  about possible interception if unexpected. `format.ts` maps certificate API
  failures to the recovery message plus "Reopen the app to return to the
  connect screen." An API mismatch in an active session does not navigate back
  to the connect shell; reopening the app reruns `resumeSavedHost`.
- `ConnectPage` accepts a full `http://` or `https://` host URL, a pasted QR
  pairing link, or a host URL plus a one-time code. `src/lib/connect.ts` owns
  URL parsing, host probing and failure text; `ConnectHost` renders the found
  host and confirmation step. `probeHost` probes public `/api/info` and
  `/api/health/ready/summary` (native: plugin probe with 5 s timeouts and the
  expected pin; web: `fetch` with a 5 s abort timer). The summary shows `Ready`
  or `Degraded` before sign-in and never includes check details. A `/pair` link
  without a code or fingerprint is rejected. On native, an HTTPS QR link verifies the link fingerprint during
  the probe; a mismatch shows certificate recovery and stores nothing. For a
  manual HTTPS host URL or one-time code, the probe returns the observed leaf
  fingerprint, the user must compare it with the host's Settings page and
  confirm the checkbox before continuing, then `setPinnedHost` saves the pin.
  A manual-code pairing target gets the confirmed fingerprint added to
  `/pair?code=...&fingerprint=...`. `saveHostPairing` stores `url.origin` in
  `storivara.host` and the fingerprint in `storivara.hostFingerprint` only
  after the host check and confirmation. The WebView then runs on the host
  origin, so the main app can use same-origin relative `/api` calls.
- The host `/pair` page shows the scopes from the one-time code and the host
  certificate fingerprint. A supplied fingerprint that does not match the
  current host certificate is refused before the code is consumed. The form
  posts the fingerprint again so a certificate rotation mid-flow is refused.
- Do not import the full router/app into the connect-only shell.

## Testing, build, and browser verification

- From `ui/`, use Node 24+:
  - `npm test` — Vitest run.
  - `npm run build` — `tsc --noEmit` + Vite build to `dist/`.
  - `npm run build:shell` — connect-only build to `dist-connect/`.
  - `npm run generate` — write generated OpenAPI types; check for drift.
  - `npm run dev` — Vite on 5173, proxying `/api` and `/openapi.app.json` to
    the legacy compatibility variable `STORIVARA_HOST` (default
    `http://127.0.0.1:5180`).
- Test setup: Vitest globals, jsdom, `src/test/setup.ts` (jest-dom plus an
  in-memory `localStorage` shim for Node 25 runners), `css: false`. Tests live
  beside source as `*.test.ts` or `*.test.tsx`.
- Page tests use `MemoryRouter`/`Routes`/`Route`; route-transition tests use a
  wrapper with `useNavigate` and assert old route data is gone. Stub
  network/EventSource with `vi.stubGlobal`, clean up with
  `vi.unstubAllGlobals()`, and use `src/test/reply.ts` for lightweight Response
  mocks (lower-cased header lookups); use native `Response` for real header
  tests such as `X-Request-Id`. Tests cover retries with latest inputs/scopes,
  stale async actions during navigation, dialogs, errors, and streaming; they
  do not wrap pages in StrictMode. `ConnectPage.native.test.tsx` mocks
  `src/lib/native.ts` to cover native pinning, QR mismatch recovery, scanning,
  camera errors and manual-code fingerprint targets; `savedHost.test.ts` covers
  saved-host recovery and cleanup; `format.test.ts` covers certificate API
  error mapping. Clear both `storivara.host` and `storivara.hostFingerprint` in
  test cleanup.
- CI's `UI` job runs `npm ci`, `npm run generate` with a generated-files drift
  check, `npm test`, `npm run build`, and `npm run build:shell`. There is no UI
  lint script or automated layout browser test in the repo. `styles.test.ts`
  checks CSS tokens/contrast and the responsive contract, `Layout.test.tsx`
  covers skip/nav Tab order, route focus and online/offline notices, and
  `App.test.tsx` navigates all primary routes with one `h1` each. The root
  `AGENTS.md` owns PR/CI merge rules.
- Browser verification procedure:
  1. Build with `npm run build`.
  2. Stop the dev server and start the host with `dotnet run --project
     dotnet/src/StoryForge.App -- web --workflows workflows --data <temp-data> --ui ui/dist`.
     Use a temporary data directory outside the repo and delete it when done.
     For a layout-only pass, a temporary same-origin Node server can serve
     `ui/dist` and mock `/api/*` responses in the system temp folder; delete
     the script when done.
  3. Visit `/`, `/workflow-builder`, `/projects`, `/projects/{id}`, `/runs`,
     `/runs/{id}`, `/approvals`, `/artifacts`, `/batches`, `/batches/{id}`,
     `/reporting`, `/organizations`, `/settings`, and a missing route at about 375 px and
     1280 px. Check no page horizontal overflow, wide tables scroll only inside
     `.table-wrap`, no visible control is unlabeled, and every route has one
     `h1`.
  4. Check keyboard order and focus visibility in the real browser, including
     the first Tab landing on the skip link, route transitions and dialogs.
     Emulate offline/online, dark mode, reduced motion and coarse touch where
     the browser supports CDP `Network.emulateNetworkConditions`,
     `Emulation.setEmulatedMedia`, and `Emulation.setTouchEmulationEnabled`.
  5. Record what was viewed in a browser and what remains unverified in
     "Unverified and open items".

## Edge cases and lessons from #656

- Declared workflow deliverables come from `WorkflowPackageDetail.outputs`
  (`name`, relative `model` and `<step>.<output>` `from`). `ProjectPage` loads
  every project run page with `loadProjectRuns` (offset paging with run-id
  dedupe) so older workflow versions are not hidden by the 200-run page limit,
  loads every artifact family page once with `loadProjectFamilyPages`, keeps the
  first page for the paged Artifacts table and passes the complete family set
  to deliverables. `ProjectExportPanel` loads a fresh complete family set before
  each export so recorded lineage matches the request. The project view maps each output to the
  latest family version produced by a matching workflow run or to the latest
  accepted revision version in that source family (revision versions have a
  revision id as `runId` and no run link). A run view maps the run's artifacts
  (declared output names, then source step fallback) to project versions by run,
  step and attempt. Missing outputs show "Not produced yet." Run views only
  request project artifacts when the run has a `projectId` (the API requires
  one for new runs). Legacy runs without a `projectId` still show declared
  workflow outputs with run artifact IDs and attempts, without project-version
  links or project artifact requests. Never render `WorkflowRunArtifact.path`, workflow package
  `path`, or absolute paths.
- The host has one export route, `POST /api/projects/{projectId}/exports` (run
  scope), and one download route, `GET /api/exports/{exportId}` (read scope). It
  renders one Markdown file and has no profile or format query, no export list,
  and no artifact-specific export route. The format selector shows the single
  available Markdown option and the client sends no unsupported parameter. The
  project export action lives in `ProjectExportPanel`; `ProjectActions` now owns
  only archive/restore. `EXPORT_FORMAT_LABEL` in `src/lib/exportStorage.ts` owns
  the fixed format text.
- Export is not offered while `/qa/status` reports an open gate (blockers link
  to the artifact browser), while the gate reports no approved artifact, after
  a 409 refusal (with or without blockers), or after a gate refresh fails. A
  409 titles the alert `Export blocked` or `Export blocked by the QA gate`, keeps
  the server message and request ID, links blockers or the artifact browser,
  and has no retry; a failed gate refresh hides export controls until Try
  again succeeds. Archived projects show a restore message instead of export.
  A failed create shows an explicit titled error with retry and no download
  action.
- A successful create ignores `Export.downloadUrl` and builds the download link
  from encoded `exportId`: `/api/exports/{exportId}` with `download` set to a
  `baseName`-sanitized file name. The completed card shows `Export completed`,
  file name, format, size, time, one `Download export` link, and source lineage
  links to artifact versions and runs (latest family versions from a fresh
  complete artifact load at create time, including uploads; upload and revision
  versions have no run link).
  Export response fields other than the safe metadata are not stored or
  rendered.
- Export history has no API route, so `src/lib/exportStorage.ts` keeps the last
  completed export's safe metadata and lineage in `sessionStorage` under
  `storivara.lastExport.v1.<projectId>` (never `downloadUrl`, paths or secrets).
  The stored value is schema-validated, including the `export-` id pattern and
  project id, and sessionStorage errors are ignored. A reload restores the
  completed card and lineage while deliverables and the QA gate reload from the
  API. Tests cover reload persistence, malformed stored state, progress state,
  blocked gates, 409 with and without blockers, stale gate refresh failure,
  failure retry, format selection, revision versions, later artifact pages,
  later run pages and path refusal.

## Edge cases and lessons from #655

- Host settings reads show only the safe settings API fields (`securityMode`,
  `host`, `port`, `maxJsonBodyBytes`, `maxUploadBytes`, `restartRequired`,
  `featureFlags`); unknown response fields are ignored. A save keeps the draft on
  failure and shows `restartRequired` after a successful change. Security mode,
  bind address and port need a host restart.
- Provider verification posts an optional `baseUrl` or no body for the saved
  endpoint. The API returns no provider key or saved endpoint list; the UI never
  sends or shows credentials, and display of a returned endpoint uses only
  protocol, host and path (it drops user information, query and fragment).
  Provider update sends one field (`enabled` or `baseUrl`) per PATCH; model
  inspection requires an enabled provider, its button is disabled while the
  provider is disabled, and cached models/errors are hidden or cleared when it
  is disabled. Saving an endpoint clears the cached verification result, model
  list and model error for that provider so old state cannot follow the moved
  endpoint. Model load/unload updates the model row in place. Model states are
  `unknown`, `not_loaded`, `loading`, `loaded`, `unloading`, `unmanaged` and
  `error`; load is not offered while loaded, loading or unloading, and unload is
  offered for loaded models.
- TLS status never carries key material or paths. Generate, import and CA
  download are admin only. Import clears the private-key field on validation
  failure, request failure and success and clears the certificate field on
  success; a validation error keeps the certificate PEM for correction. CA
  download is fetched with `requestText` so a missing local CA shows the server
  error and request ID instead of navigating to a JSON page.
- Host backups are listed and created only; the host API has no backup download
  route. Diagnostics creation returns one bundle and its download action fetches
  `/api/settings/diagnostics/{bundleId}` by encoded bundle id, not by an
  arbitrary URL from the payload. Both backup creation and diagnostics actions
  are admin only; read sessions see a clear permission note.
- API tokens are Network-mode admin only. Creation offers read (always
  included), run, approve and admin scopes and an optional 1–3650 day expiry.
  The new secret lives only in component state, appears in a one-time reveal
  notice, is cleared by Dismiss token or unmount, and is never put in
  localStorage. The list shows only tokenId, name, prefix, scopes, timestamps
  and revoked state; unknown token/hash fields from a response are ignored.
  Token revoke and device revoke both use `ConfirmDialog` with danger styling.
  Settings tests include unknown secret/path fields in fixtures and assert they
  are not rendered.

## Edge cases and lessons from #652

- Artifact review state comes from the existing artifact detail (`decision`),
  project revision list (filtered by selected `artifactId`) and version ratings
  endpoint. The API requires the current session `actor` in every review
  mutation; `ArtifactsPage` and `ProjectPage` load `api.me()` for actor and
  scopes, and read-only sessions see the data with `PermissionDenied` action
  hints instead of controls. Uploads are not project artifacts and do not render
  the review panel.
- Decision and revision requests use confirmation dialogs; decision and rating
  forms and revision actions keep their draft note or instruction after a
  failed request. Title 409 errors as conflicts, 404 revision-request errors as
  missing artifact content, and 504/502 revision errors as timeout/runtime
  failures. A successful decision updates the detail in place and refreshes QA
  and artifact lists; a revision accept/reject/rollback also reloads detail
  without dropping the panel, and a revision request refreshes the   artifact list while keeping the current version open. A 409 decision conflict
  triggers a detail refresh, shows the winning decision and keeps the draft
  choice and note visible locally. Successful rating/revision-request writes
  clear an earlier load error and reload the list when the initial read was
  unavailable.
- `ProjectPage` review refreshes reuse `loadProjectFamilies` so all previously
  loaded artifact versions stay visible instead of resetting to the first page;
  a successful refresh or retry clears an earlier artifact refresh error.
- `ProjectQaPanel` reads `/api/projects/{projectId}/qa/status` for the gate,
  summary, reports and latest review/calibration. Blocker links open
  `/artifacts?project=...&artifact=...&version=...`. `ApiError.blockers` keeps
  the blocked-export blocker list for `ProjectExportPanel`, so a refused export
  names the open QA gate and links each blocker. Creating a QA report updates
  the list locally and reloads status so the gate and summary reconcile with
  the host. QA and artifact review never change run approval controls.

## Edge cases and lessons from #653

- Artifact browser search is client-side over all pages loaded by
  `loadProjectFamilies`; the project selector includes archived projects, and
  `q` filters versions by family and version fields without dropping a matching
  family. Selection and comparison baseline live in the URL (`artifact`,
  `version`, `compare`).
- Media elements use the content link directly rather than fetching a blob, so
  browser seeking can issue byte-range requests. Upload content uses the upload
  download route; artifact content uses the range-enabled artifact route.
- Preview and download never require each other: download is shown in
  `ArtifactDetail` whenever `contentLink` exists, including large, binary and
  unsupported files. Display names use `artifactDownloadName`/`baseName`; fetch
  errors do not expose the content URL or storage path.
- Line diff candidates combine same-family versions with parent lineage links.
  A 404 on the baseline version content shows a missing-previous message; other
  failures preserve the request ID and offer retry. Very large inputs or
  non-text versions show an explanation instead of a failed request. Baseline
  changes and incoming `compare` query changes cancel the in-flight request and
  clear busy so stale responses cannot replace the new state.
- `ArtifactDetail` keys its load effect on primitive selected fields rather than
  the `selected` object identity, so search edits or compare URL updates in
  `ArtifactsPage` keep the selected detail, preview and diff mounted without
  refetching the version detail.
- Run and step links point to `/runs/{runId}` and
  `/runs/{runId}#step-{stepId}-{attempt}`; `RunPage` scrolls to a matching hash
  target after step history renders (covered by a `RunPage` test mocking
  `scrollIntoView`). Uploads and `revision` versions have no producing run or
  step link.
- Tests that fetch the same content link more than once (preview then diff)
  must return a new `Response` per call; a shared `Response` body is consumed
  after the first read.

## Edge cases and lessons from #646

- Route-reset and archive-navigation lessons are covered under State, routing,
  async ownership: use keyed route components and stale-response guards.
- Distinct sibling keys matter: `ArtifactPreview` and `ArtifactDiff` originally
  shared the same key string in one section, causing duplicate-key warnings.
  Prefix keys when two children render from the same detail.
- Artifact pagination has a host quirk: an upload rides on the first page and
  must not advance the numeric offset. `VersionCount` excludes `upload`
  versions; `MergeFamilies` deduplicates by artifact/version and sorts
  versions ascending. `ProjectPage` shows upload families in the Uploads
  section and filters them from the Artifacts table and its shown/total count.
- Project list paging uses the API `limit` and `offset` query values. The UI
  requests 51 rows, shows 50, and uses the extra row only to decide whether
  Load more exists; this avoids an empty fetch when the total is exactly 50.
  Load-more failures keep the loaded rows and retry the next page.
- Uploads validate extension, emptiness and the host `maxUploadBytes` setting
  (25 MiB fallback) before sending. The settings read is skipped without `run`
  scope. Display names use `baseName()` so a path-like browser name never shows
  a directory. `src/lib/projectUploads.ts` owns the allowlist, URLs and the local
  `upload` family (`runId: ''` to match the server). The upload result is
  inserted into the Artifacts state and increments the total only when the
  content id is new.
- `ProjectEditForm` keeps an unsaved draft when the project ETag or `updatedAt`
  changes during a reload or action. On success or a 412 conflict it clears the
  dirty flag, so a later reload replaces the form with the server values.
- `run.error` and step diagnostics are multi-line server strings; `oneLine()`
  keeps the first line and bounds display length.

## Edge cases and lessons from #651

- Project approvals come from `GET /api/projects/{projectId}/approvals`, so the
  inbox must include archived projects and page through all projects with
  `includeArchived=true`; a single project list page can miss waiting approvals.
  `RunPage` and `ProjectPage` link to `/approvals?run=...&step=...` for deep links.
- Approval inputs are workflow step inputs whose `from` names a source step
  output (`collect.result`, `sanitize.svg`, `readme.text`). The project artifact
  family is keyed by the workflow and source step, and a run can have several
  versions for a retried step; filter by `runId` and `stepId` and pick the
  highest version for that run. Inputs from run `inputs.*` or missing artifacts
  are shown as unavailable rather than guessed.
- Previewing an SVG cover as text uses `image/svg+xml`; JSON content is
  pretty-printed for reading but is never rendered as HTML. Do not show
  `WorkflowPackageDetail.path`, model paths, family metadata or artifact paths in
  the approval panel.
- A refused decision can mean another reviewer already acted. Refresh the run
  before clearing state: if it is no longer waiting on that step, remove the
  queue item and show the closed result with the server message and request ID;
  otherwise keep the note and choice and show the action error.
- The content effect and decision submit are keyed to the selected approval
  (`ApprovalReviewPanel` is keyed by run, step and attempt). Keep the duplicate
  submit guard synchronous with a ref as well as `busy` state so two rapid
  submits before a render cannot both call `decide`.

## Edge cases and lessons from #645

- Run list paging requests 51 rows and shows 50, like project paging, and
  deduplicates loaded run IDs. Filters live in the URL so a refresh keeps the
  selected project, workflow or status. Batches use the same paging and filters.
- `WorkflowRunDetail.steps` contains only the latest step rows without timing;
  `/api/runs/{runId}/steps` returns every attempt with `startedAt`/`finishedAt`.
  `RunHistory` shows the attempt history and uses the detail steps only as a
  fallback. Evaluation failures and retries stay readable through attempt
  status, diagnostics and request IDs; runtime provider/model names are separate
  history details, not workflow output names.
- `durationText` formats attempt timing and reports `In progress` when
  `finishedAt` is absent. Output artifact references show the artifact ID,
  media type, byte size and output names, never a filesystem path.
- Event stream reconnect uses the browser `EventSource` with server
  `Last-Event-ID`/`after`; the UI removes duplicate sequence numbers and keeps
  every unique event in ascending sequence order. Do not cap the list or replace
  it with an arbitrary slice after reconnect.
- Refused run/state changes: the API client turns a 409 `{error, status}` body
  into `ApiError`; `RunPage` and `BatchPage` show that message and request ID,
  then reload the run/batch so the UI catches up with the host.
- Batch cancel only affects queued child runs; a child already running is not
  cancelled, and a finished batch returns 409 and shows the explanation. The
  host's finished set excludes `empty`, so the UI keeps cancel available there.
- Event payloads can carry evaluation summaries and retry counts. `eventDetail`
  renders only a known allowlist of fields (step, attempt, status, evaluation
  result/summary, retry counts, decision/actor, first diagnostic) as one line;
  it drops unknown fields so payload tokens or paths are not shown.

## Unverified and open items

- **Browser verification (#654):** Two headless Chrome passes were run at
  375x812 and 1280x900.
  - **Real .NET host, local mode (temporary data):** completed first-run setup
    through `/setup` with a one-time setup token, then used the local-mode
    owner session. The catalog showed 5 workflow packages and expanded a
    package, `/projects` created `Verification project` and loaded its project
    page, and `/settings` loaded the host panels. Setup, catalog, projects and
    settings had no page horizontal overflow, render/console exceptions,
    unlabeled visible controls, or missing first-Tab skip link on shell routes;
    mobile `/`, `/projects` and `/settings` also passed. Local mode
    auto-authenticated, so the Network-mode sign-in page was not visually
    exercised in this pass.
  - **Built `ui/dist` with a temporary same-origin mock API:** checked `/`,
    expanded workflow detail, `/projects`, `/projects/project_1`, `/runs`,
    `/runs/run_1`, `/approvals`,
    `/artifacts?project=project_1&artifact=outline&version=1`, `/batches`, and
    `/settings`. No route had page horizontal overflow, render or console
    exceptions, unlabeled visible form controls, or more than one `h1`. The
    only controls outside the viewport were links inside keyboard-focusable
    `.table-wrap` regions (the wrapper scrolled, not the page). First Tab
    focused the visible skip link with its 3 px outline on every route.
    Offline emulation showed and then cleared the `role="status"` notice;
    dark-mode colors used the new tokens; reduced-motion computed
    transitions/animations to `0s`; coarse touch emulation made all targeted
    controls at least 44 px high.
  - **Not visually verified:** Network-mode sign-in, connect/pairing, workflow
    start with typed inputs, live SSE monitoring/recovery, approval decisions,
    artifact review/rating/revision/diff/compare, export/download, confirmation
    dialogs, and real media playback/range seeking with real files. Those flows
    remain covered by jsdom tests and CI, not viewed in a browser here.
    Route-transition focus and skip link activation are jsdom-tested rather
    than manually traversed across every screen. Remaining platform and
    verification gaps are recorded in the
    [archived mobile-shell research](../docs/research/mobile-shell-device-verification.md).
- **Browser verification (#675):** Headless Chrome passes at 375x812 and
  1280x900 against the real .NET host with temporary data and a temporary
  scripted inference service on loopback.
  - **Local-mode full loop:** completed first-run setup with a setup token,
    created and edited a project, uploaded a Markdown brief, used it as a run
    input, filled typed workflow inputs in the catalog, and started a run.
    Live events and SSE stayed Live; stopping the host while the run waited at
    `outline-approval` showed `Stream: Reconnecting…`, and restarting it
    returned to Live with no duplicate events. Both run approval gates were
    approved in the Run page, and the run reached Succeeded including the
    timeline, render and export steps.
  - **Artifact review and export:** approved and rejected artifact decisions
    through confirmation dialogs (danger dialog focused Cancel), added a
    rating, requested a revision through the real runtime, accepted, rejected
    and rolled back revisions, compared versions with line diff, approved all
    latest artifact versions to open the QA gate, exported Markdown, and
    downloaded the export with its brief/artifact content.
  - **Media and fallbacks:** the real rendered 6-second MP4 and WAV from the
    run were attached to temporary host artifact records because host project
    artifact families store workflow step outputs as JSON only. Both played and
    sought at desktop and narrow widths; the browser sent Range requests and
    received 206 responses, and an explicit byte-range fetch returned
    `Content-Range: bytes 0-1023/<total>`. An unsupported ZIP and a 314.5 KiB
    JSON artifact showed clear download fallback messages with no content
    fetch, and no route had horizontal page overflow.
  - **Network-mode login, pairing and permissions:** against a copied host in
    Network mode, the login screen showed the host summary and visible focus,
    rejected a wrong password, signed in as owner, signed out back to login,
    paired a `read`-only device through the host pairing page, and showed
    Permission required messages (with action forms hidden) for artifact
    decision, rating, revision and export. A missing artifact showed a 404
    error with Retry; an unmatched search showed the empty state.
  - **Connect shell:** built with `npm run build:shell` and served through a
    temporary same-origin proxy to the real host. At 375 px the Host URL field
    had visible first-Tab focus, invalid URLs showed an error, probing showed
    the real host summary and readiness, Change host/Continue to host worked,
    and the manual one-time-code flow reached the host pairing page with its
    scopes and confirm redirect.
  - **Fixes from this pass:** workflow timeline effects use the declared
    singular `effect` track kind; idle SSE responses flush a keep-alive comment
    immediately so reconnects receive headers before the next event; artifact
    revision requests send the required `instruction` and `system` prompt and
    render `{{request.instruction}}`/`{{context}}`; accepting a revision no longer
    records an already-active result as its own rollback target.
  - **Remaining gap:** no host ingestion path exposes binary workflow media as
    project artifact families yet, so media preview was verified with the real
    run MP4/WAV attached to temporary host artifact records; binary media
    produced by runs remains in the runtime artifact store and is referenced by
    JSON step outputs.
- **Unverified:** on-device Android/iOS behavior for the native QR scanner,
  device camera permissions, and certificate pinning, mismatch recovery and
  rotation; iOS Swift compilation; and native CI builds (native projects are
  not checked in or built in CI). A generated Android debug project assembled
  locally, but its runtime behavior was not exercised, and jsdom tests mock the
  native bridge and cover the connect flows only. Build and test on real
  Android and iOS devices with a local-CA host, a mismatched certificate and a
  rotated certificate before treating the native path as verified. An API
  certificate mismatch during an active session requires reopening the app to
  return to the connect shell. On iOS, WebView navigation and `CapacitorHttp`
  requests are pinned; other WKWebView subresources such as the EventSource
  stream depend on WebView challenge handling and are not separately verified.
- **Open question:** StrictMode double-invokes effects in `main.tsx`, while
  tests render without StrictMode. Keep effects cleanup-safe and verify in a
  dev build when adding effect-heavy behavior.
- **Known UI follow-up debt:** repeated async lifecycle scaffolding; redundant
  guards/keys (`ArtifactDetail` project mismatch guard, `ProjectActions`
  `projectIdRef`, preview/diff keys inside already-keyed detail);
  `ProjectPageContent` still holds artifact-list helpers/markup; confirmation
  coverage is uneven (archive and restore execute immediately; see Errors,
  loading, busy, and confirmation). `PermissionDenied` is used
  across pages and components, and `request`/`requestText` share one error
  builder.
