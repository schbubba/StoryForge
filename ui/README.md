# StoryForge UI

React 19, Vite and TypeScript. The UI uses only the application API served by
the .NET host. The product name is StoryForge. It never calls Python and never reads project files.

Use Node 24 or newer: Vite 8 requires Node 20.19+ or 22.12+, and Capacitor CLI 9
requires Node 24.

## Commands

```bash
cd ui
npm ci
npm run dev       # Vite dev server with a proxy to http://127.0.0.1:5180
npm test          # component tests
npm run test:coverage # component tests with raw coverage under ../coverage/raw/ui
npm run build     # typecheck and write dist/
npm run preview   # serve the built UI locally
npm run build:shell # build the mobile connect screen into dist-connect
npm run generate  # regenerate types from ../openapi.app.json
npm run test:e2e  # Playwright browser tests against a real local host
```

`npm run generate` writes `src/api/generated/schema.d.ts`. That file is
committed. CI regenerates it and fails when the result differs from the
committed file.

Coverage reports are sanitized and checked against the repository
[coverage baseline](../docs/quality/coverage.md). The coverage command writes
raw Vitest output under `../coverage/raw/ui`; `coverage/` is ignored by git.

## Organization and workflow builder UI

The **Organizations** page shows an **Organization setup** checklist for the
active organization. It uses live data, links to real sections, Settings and
Workflows, and stores dismissal in the browser for that organization only. Each
lifecycle action, ownership transfer and leave action shows a confirmation
dialog with consequences; failed actions show a recovery hint and keep safe
entries or the previous active organization. The **Service identities**
section uses `organization.service_identities.read` and `.manage` permissions.
It lists identities with status, roles and token metadata, and supports create,
update, organization roles, project roles, token rotation with one-time reveal,
and revoke. Tokens stay in component state only, never browser storage or the
URL, and **Dismiss token** removes the token text. Agent-linked identities are
read-only here and link to the Agents section.

The **Workflow builder** guards unsaved changes, protects stale versions,
warns about schema v1 limits and shows actionable recovery for validation,
import, draft test, provider, publish and delete errors. See the [workflow builder guide](../docs/workflow-builder.md) and
[workflow authoring guide](../docs/workflow-authoring.md).

## Browser end-to-end tests

Playwright tests live in `e2e/` and run against a real .NET host serving the
built UI, with the deterministic mock inference runtime. They do not call a
real provider, the internet or a real user account.

The harness starts all processes on loopback with fresh temporary data:

- the mock runtime from `e2e/support/mock_runtime.py`, with its SQLite runtime
  configuration enabled and a deterministic mock provider;
- a local-mode host used only to test the first-run setup page;
- a Network-mode host with an automatically generated local certificate for
  sign-in, organization, authoring, project, approval, artifact, operations and
  failure-path journeys.

The test owner account and password are fixed test-only values created in the
temporary data directory. The host and runtime are stopped and the temporary
directory is removed when the worker finishes. The browser ignores the
self-signed local certificate only for these loopback tests. Tests run with one
worker and no retries; browser traces and screenshots are disabled so one-time
tokens, login credentials and response bodies are not stored in failure
artifacts. Playwright keeps only text failure output, and tests redact one-time
tokens. Temporary test data stays under the system temp folder (not the browser
console or committed data).

Run it locally from the repository root after building the UI and host:

```bash
dotnet build dotnet/src/StoryForge.App/StoryForge.App.csproj -c Release
cd ui
npm ci
npx playwright install chromium
npm run build
npm run typecheck:e2e
npm run test:e2e
```

Optional environment variables: `E2E_PYTHON` (Python executable for the mock
runtime), `E2E_HOST_DLL` (path to a built `StoryForge.App.dll`) and
`E2E_KEEP_TEMP=1` (keep temporary host data and logs for debugging).

The suite covers first-run setup, sign-in/logout, organizations and service
identities, workflow builder authoring, project upload/run/approval/review/export
and operations journeys. One-time service-identity tokens are redacted, dismissed
in a `finally` block immediately after creation or rotation, and assertions
compare token lengths and hashes instead of raw values. Browser traces and
screenshots are disabled, so failure output does not contain a raw token. The CI
job `Browser E2E` runs the E2E typecheck and browser suite on Linux for pull
requests and uploads any files under `ui/test-results/` only on failure, with a
seven-day retention. `ui/test-results/` and `ui/playwright-report/` are ignored
by git.

## Toolchain compatibility

- `@testing-library/jest-dom` stays on 7.x because 8.x requires Vitest 5.
- `jsdom` stays on 29.x because 30.x and later require Node 22.22.2, 24.15.0,
  26 or later and do not support Node 25, while this package supports Node 24
  or newer.
- `typescript` stays on 5.9.x because `openapi-typescript` 7.13.0 declares a
  `typescript` peer range of `^5.x`. Upgrade both together when a release
  supports TypeScript 7.

`npm run dev` reads `STORIVARA_HOST` through `src/lib/devHost.ts` to change the
proxy target. The variable name is a legacy compatibility identifier; the
default is `http://127.0.0.1:5180`. Keep it unchanged for existing setups.

Other legacy compatibility identifiers are also preserved: localStorage keys
`storivara.host` and `storivara.hostFingerprint`, the sessionStorage prefix
`storivara.lastExport.v1.`, the Android app ID `dev.storivara.os`, and the
native package `dev.storivara.capacitornative`. See the
[brand decision](../docs/design/brand-decision.md) and its
[legacy identifier allowlist](../docs/design/legacy-brand-identifiers.json).

## Icons and brand marks

`src/components/BrandMark.tsx` is the shared SVG mark component.
`public/brand/storyforge-emblem.svg` is the compact flame-and-hammer mark used
in the app header and browser favicon. `public/brand/storyforge-hammer.svg` is
the holographic hammer used on the sign-in, setup and mobile connect screens.
Both SVGs have transparent backgrounds and include their own gradients and
glow filter. Use `BrandMark` instead of adding ad hoc icon image markup. Pass
`framed="sm"` or `framed="lg"` to place a mark in the shared dark tile; use
`BrandHeading` for the auth heading row with the large hammer tile. A mark is
decorative by default (`alt=""`, `aria-hidden="true"`); pass `label` only when
the icon carries meaning on its own. The tile keeps neon colors legible in
light and dark themes. See
[`docs/reports/ui-icons.md`](../docs/reports/ui-icons.md) for representative
screenshots.

## Serving the build

Stop the dev server, then start the host with the build directory:

```bash
dotnet run --project dotnet/src/StoryForge.App -- web \
  --workflows workflows --data data --ui ui/dist
```

The host serves `ui/dist` at `/` and the API at `/api/*` on the same origin.
The Host and Origin checks run before static files. Client-side routes fall
back to `index.html`. An unmatched `/api` path stays a 404.

## Pages

- `/`: workflow catalog. List packages visible to the active organization with
  their installation or organization scope label, inspect inputs, outputs,
  models, steps and diagnostics, and start a run. Object inputs use form
  controls from the package model, with a JSON editor for complex values. The
  form validates
  required fields and constraints before start and shows errors beside the
  field. A link from a project upload selects the project (including a project
  outside the first 200) and lets the owner fill a text input, map a markdown
  brief into object fields, or attach a file to a binary input as an upload
  artifact reference. A start request sends an idempotency key so an unchanged
  retry can reuse the host's stored response. The page links to recent runs.
- `/workflow-builder`: create an active-organization draft from a starter
  template, copy a visible published package, or import a package zip. Drafts
  and published versions are scoped to the active organization. Edit the
  workflow profile, required capabilities, models and typed fields, inputs,
  final outputs, steps,
  dependencies, conditions and structure order; save, validate, export or
  delete drafts; start a draft test run; and inspect, export or publish
  versions. The catalog links here with **New workflow** and **Copy this
  package to the workflow builder**. A read-only session sees a notice and
  disabled edit controls; editing and publishing need `workflow.write`, and a
  draft test run needs `workflow.execute` with the run scope. See the
  [workflow builder guide](../docs/workflow-builder.md).
- `/projects`: project list with archived filter, create action and offset
  load-more paging (50 rows shown per page).
- `/projects/{projectId}`: overview with edit, archive/restore, connection
  grants, file uploads, runs, approval queue, deliverables, export, QA review,
  artifact versions, preview and diff, with a link to the artifact browser for
  the project. The Connections section lists the project's connection grants,
  lets an admin edit allowed operations, set or clear the project default,
  grant an un-granted active connection, and revoke a grant; read-only sessions
  see the grants without edit controls. The deliverables section lists each
  workflow's declared final outputs with their
  latest produced artifact version (including accepted revision versions) and
  producing run links; it uses all project run pages and artifact family pages.
  The export section shows the review gate before offering export, offers the
  host's one available format (Markdown `.md`), shows export progress and a
  completed export with one download action, and links the completed file to
  its source artifact versions, uploaded files and runs. An open gate names its blockers and
  links them to the artifact versions; export is not offered while the gate is
  open, no artifact is approved, a 409 refusal occurs, or the gate refresh
  fails. The last completed export metadata and lineage stay in session storage
  so the page reload matches the server. The QA review section shows the
  export gate, approved/rejected/pending counts, latest QA review and
  calibration, and stored QA reports with a run-report action when the session
  has the run scope. Uploads show type, size, artifact id and download; uploads
  on active projects also offer a run-input handoff. Archived projects show
  download only and cannot export until restored. Filesystem paths are never
  shown. An unsaved edit draft stays in the form when the project reloads; a
  stale save shows a reload action.
- `/artifacts`: searchable artifact browser. The URL keeps `project`, `q`,
  `artifact`, `version` and `compare`. It lists artifact families and versions,
  links versions to their producing run and step, shows lineage parents and
  children, and offers download without a preview. The selected version shows
  its current decision with actor and note, and lets a reviewer approve or
  reject with a note and confirmation, add a 1–5 rating, request a revision,
  and accept, reject or roll back revisions where the API supports it. Artifact
  review actions are labelled separate from the run approval gate; failed
  actions keep the draft note or instruction and show conflict, missing-content
  and timeout errors clearly. Text and JSON preview is formatted and bounded;
  image, audio and video use the content endpoint directly for browser playback
  and seeking where byte ranges are supported. Large, binary and unsupported
  content shows a clear message. Version comparison shows a line diff, with
  first-version, missing-previous and failed-diff states, and is reachable from
  a version row.
- `/runs`: recent runs with project, workflow and status filters in the URL,
  50-row load-more paging, active-run count and row markers, error summaries
  and links to projects and run details. While a shown run is active, the list
  refreshes its newest rows in the background. Workflow catalog links keep the
  workflow filter. Run detail lists the workflow's declared deliverables with
  the artifact versions produced by the run and links to the artifact browser
  and run; artifact paths are never shown.
- `/approvals`: approval inbox across active and archived projects, oldest first,
  with project and run links and `?run=...&step=...` deep links. The focused
  review panel shows the approval prompt and available subject, cover and README
  content next to the decision controls. A reviewer chooses Approve or Reject
  and may add an optional note; duplicate submission is blocked, a failed
  decision keeps the note and choice, and a closed or already-decided approval
  refreshes with a clear message and leaves the queue. After a decision the
  panel shows the run state and next step. Content shows only workflow output,
  never filesystem paths or internal metadata.
- `/runs/{runId}`: run facts with the latest update time, ordered step attempts
  with timing, runtime, output names, diagnostics and request IDs, separate
  output-artifact references, approvals and decisions, live event stream with
  stream state and short evaluation/retry event details (reconnects without
  duplicate or reordered events), cancel with
  confirmation, and recovery actions. Recovery offers retry step for a failed
  run with a failed step, retry run for a failure before the first step, and
  resume for an interrupted queued/running run. Unavailable actions explain
  why, and a refused state change shows the server message, request ID and
  refreshes the run.
- `/batches`: batch list with project and status filters, 50-row load-more
  paging and active-batch markers.
- `/batches/{batchId}`: batch facts, child-run links and confirmation-based
  cancel for queued children. A finished batch explains why cancel is not
  available.
- `/organizations`: pending invitations with accept/reject; the organization
  list with active badge, status, roles and **Make active** or **Manage**
  actions; create organization form; onboarding checklist; organization profile
  and lifecycle actions with confirmations and recovery messages (disable,
  enable and remove; `org_local` cannot be removed); leave action for non-owner
  members; members and roles with per-member role save and removal; create
  local user form; organization invitations with create and revoke; ownership
  transfer; service identities with create, one-time token reveal, profile and
  organization-role edits, project-role assignment, rotation and revocation;
  and agents. Agent-linked service identities are read-only here and link to
  the Agents section. Action controls follow the selected organization's
  permissions; viewers see only what their role allows. Service-identity routes
  also remain available in the host API. See the
  [organization and RBAC model](../docs/design/organization-rbac.md).
- `/settings`: host mode and readiness; safe host settings with restart status;
  provider list, endpoint verification/save, write-only credential set/remove,
  enable/disable and model inspect/load/unload; user connections and read-only
  installation default connections with service kind, label, account label,
  status, credential-set state and verification summary, plus admin metadata
  create/edit, enable/disable, credential set/rotate/remove and verify;
  preferences for safe keys only (`locale`, `timezone`, `theme`, default
  provider/model/reviewer); TLS status with certificate generate, PEM import and
  CA download; partial host backup list/create; read-only full-instance backup
  schedule/status/archive list with restore-is-CLI-only help; diagnostics bundle
  create/download;
  queryable errors and warnings with filters, fingerprint groups and run/step
  links; password change; API token list/create with one-time reveal, dismissal
  and confirmed revoke; devices with confirmed revoke and pairing; application
  API details, data summary and sign out. Installation controls, tokens,
  devices and other admin actions show a permission message when the session
  cannot use them; errors and warnings are shown only to sessions with
  `installation.manage`. Provider keys, connection credentials, token hashes,
  setup tokens, password values and absolute paths are never shown.
  Credential inputs clear after submit, and entered values are redacted from
  errors.
- `/setup` and the login page: first-run owner setup and the Network mode
  sign-in. The mobile shell shows the connect screen before it navigates to a
  host. On Android and iOS the connect screen can scan the pairing QR code with
  the camera, or accept a pasted QR pairing link, a host URL, or a host URL plus
  a one-time code. It shows host identity, readiness and the certificate
  fingerprint before it continues. The connect and login screens show the host
  readiness status from the public `/api/health/ready/summary` route before
  sign-in. Settings keeps the full readiness check details from
  `/api/health/ready`.

The header shows the active organization selector when the session has visible
organizations. Switching the active organization reloads organization-scoped
data, including the workflow catalog and builder drafts, and sends project, run
and batch detail routes back to their list pages.
Pages get permissions and scopes from `/api/auth/me`; controls that need a
missing role or scope are hidden or disabled with a permission message. Project
and work resources are isolated to the active organization.

Artifact content is served by the app API (`/api/artifacts/{artifactId}/versions/
{version}/content`), with byte-range support for seeking. The artifact browser
and project page preview text, JSON, image, audio and video versions, and compare
text versions by line. The approval inbox resolves its pending inputs through
workflow step sources and previews the matching text, JSON or SVG content. The
run page, artifact views and approval inbox show artifact IDs, safe base names
and output names only, not filesystem paths or internal model names as workflow
outputs.

## Responsive layout and accessibility

The shell has a skip link, a single `h1` per route, and moves focus to `main`
after route changes. The main pages use labelled scrollable table regions
(`role="region"`, `tabIndex={0}`), labelled audio/video previews and pairing QR
code, a status banner when the browser goes offline, light/dark contrast tokens
checked by `src/styles.test.ts`, and 44 px touch targets on coarse pointers.
Keyboard order, route focus, offline notices and primary-route navigation are
covered by `Layout.test.tsx`, `App.test.tsx` and the page tests while preserving
reduced-motion and focus-visible styles. See `ui/AGENTS.md` for the verified
browser pass and remaining unverified device/media items. The current
screenshot and responsive baseline is in
[`docs/reports/ui-screenshots.md`](../docs/reports/ui-screenshots.md).

Automated accessibility checks live in `e2e/accessibility.spec.ts` and run in
the **Browser E2E** CI job. `@axe-core/playwright` scans the workflow catalog and
detail, workflow builder and its delete dialog, projects and project detail,
runs and run detail, approvals, operations, organizations (including its
confirmation dialog), and settings in light and dark themes with WCAG 2.2 AA
rules, and fails on serious or critical violations. The same spec checks skip
link and dialog focus behaviour, required-field error alerts, focus-visible
outlines, reduced-motion handling, and horizontal overflow at 320, 360, 768 and
1280 px widths. Verification evidence, including the manual keyboard, NVDA
screen-reader and 200% browser-zoom checks, is in
[`docs/reports/accessibility-verification.md`](../docs/reports/accessibility-verification.md),
with per-method scope and limits.

## Mobile shell

`capacitor.config.ts` defines the shell. `npm run build:shell` builds only the
connect screen into `dist-connect`, and the shell uses that as its `webDir`.
After the user confirms a reachable host and its certificate fingerprint, the
WebView navigates to the host origin, so the browser and the mobile app use one
origin and no CORS. A QR pairing link or a one-time code opens the host pairing
page, which shows the certificate fingerprint and the scopes before the device
is confirmed.

The local `@storyforge/capacitor-native` plugin (under `native/capacitor-native`)
stores the confirmed host origin and leaf SHA-256 fingerprint on the device. It
enforces the pin for the native connect probe, Android WebView request checks
and SSL errors, iOS WebView server-trust challenges, and native `CapacitorHttp`
requests. A certificate that does not match the pin stops the connection. A
failed probe or WebView navigation returns the shell to the connect screen with
recovery guidance; an API mismatch in the loaded host UI shows recovery guidance
in the app, and reopening the app returns to the connect screen. If the host
certificate is replaced, get a new QR code and pair the device again. On launch
the shell probes the last saved host through the public `/api/info` route with
the pinned native client and checks that the answer is a StoryForge host. A
missing or invalid saved fingerprint, certificate mismatch or unreachable host
clears the saved pairing and shows the connect screen with a recovery message.

Native QR scanning uses `@capacitor/barcode-scanner`. The connect screen also
keeps the paste-link, manual host URL and one-time code paths, so a device
without a camera or with camera access denied can still pair.

The native Android and iOS projects are not checked in. Generate them with:

```bash
cd ui
npm ci               # includes @capacitor/android and @capacitor/ios
npm run build:shell  # builds dist-connect, the connect screen only
npx cap add android
npx cap add ios
npx cap sync
```

The local plugin manifest adds the Android `CAMERA` permission with
`android.hardware.camera` marked not required. After `npx cap add ios`, add the
camera usage description to the generated `ios/App/App/Info.plist`:

```xml
<key>NSCameraUsageDescription</key>
<string>Scan the StoryForge pairing QR code.</string>
```

The shell probes the host with `CapacitorHttp`, so the host needs no CORS
headers. The wildcard `server.allowNavigation` setting lets the host UI receive
the Capacitor bridge; the native plugin's navigation hook allows only the
paired host origin and blocks other `http`/`https` navigation.

The generated projects need the Android or iOS toolchain. They are built on a
machine with that toolchain, not in this repository's CI. A generated Android
debug project assembled locally; iOS compilation and on-device scanner and
pinning behavior were not verified.
