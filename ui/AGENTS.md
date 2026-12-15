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
  - `CatalogPage` (`/`): workflow packages, project selection, inputs/detail,
    and run start.
  - `ProjectsPage` (`/projects`): project list, archived filter, creation.
  - `ProjectPage` (`/projects/:projectId`): coordinator for project detail,
    runs, approval queue, artifact list/pagination, selected artifact;
    delegates actions and artifact detail/preview/diff.
  - `RunsPage` (`/runs`): recent runs. `RunPage` (`/runs/:runId`): polling,
    SSE events, steps, approvals/decisions, and cancel.
  - `SettingsPage` (`/settings`): host info/readiness, password change,
    document, session, devices/pairing, API details, sign-out. `NotFoundPage`:
    `*` route in shell.
- Auth/connect shells also live in `src/pages/`: `LoginPage`, `SetupPage`, and
  `ConnectPage` render `<main className="connect auth-shell">` with their own
  heading, not `Layout` or `PageHeader`. `ErrorBoundary` and session loading
  use `connect error-shell`.
- `src/components/` holds shared primitives (`Layout`, `PageHeader`,
  `Feedback`, `HostSummary`, `PasswordChange`, `ConfirmDialog`,
  `ErrorBoundary`, `StatusBadge`) and focused project children
  (`ProjectActions`, `ArtifactDetail`, `ArtifactPreview`, `ArtifactDiff`). The
  focused children own their fetch, error, retry, and busy state; do not move
  that state back into `ProjectPage`.
- `src/api/client.ts` is the main-app API layer; `src/lib/` holds formatting
  and the saved-host key. `src/connect.tsx` is the separate Capacitor shell
  entry; it imports only the connect screen.

## State, routing, async ownership

- Routes inside `Layout`: `/`, `/projects`, `/projects/:projectId`, `/runs`,
  `/runs/:runId`, `/settings`, `*`; the app root wraps content in
  `ErrorBoundary`. `/setup` is special: `App.tsx` checks
  `window.location.pathname === '/setup'` before the session check and renders
  `SetupPage` outside the main routes.
- Route-parameter pages use a thin wrapper that reads the parameter and keys
  the inner component: `ProjectPage` keys `ProjectPageContent` by `projectId`;
  `RunPage` keys `RunPageContent` by `runId`. The keyed component starts fresh,
  so a route change unmounts the old screen instead of rendering stale data
  before an effect runs. Do not replace this with an effect that clears state
  after the prop changes.
- `selected` artifact state belongs to `ProjectPageContent`; `ArtifactDetail`
  is keyed by `projectId:artifactId:version`, and its `ArtifactPreview` and
  `ArtifactDiff` children use distinct keys. Changing selection remounts detail.
- Guard async work against unmounts and overlapping requests. `ProjectPageContent`,
  `RunPageContent`, `ProjectActions`, `ArtifactDetail`, `ArtifactPreview`, and
  `ArtifactDiff` use `alive`/`active` refs or local flags. Request counters
  invalidate old responses (`loadRequest`, `refreshRequest`, `actionRequest`);
  cleanup increments them on unmount. Check the guard after every `await` and
  before setting state in `catch`/`finally`. Polling clears its interval;
  `EventSource` closes on cleanup. Keying does not cancel in-flight work.
- Retry closures must use latest form values: `CatalogPage` and `ProjectsPage`
  keep a `formRef` of current values; `SettingsPage` keeps `scopesRef` for
  pairing. Tests cover retrying with updated inputs and scopes.
- `CatalogPage` initializes its selected project from `?project=`. `ProjectPage`
  links back to the catalog with an encoded `project` query value; `RunPage`
  links back to `/runs`.
- `RunPage` owns initial load, 2000 ms polling while `run` is absent or
  `isActive(status)` (`queued`, `running`, `waiting_for_approval`), and
  `/api/runs/{runId}/events` through `EventSource` (latest 100 unique sequence
  numbers, ignores non-JSON keep-alive frames, relies on browser
  reconnect/Last-Event-ID). It separates `loadError` from `actionError`;
  decision and cancel share the action counter so only the latest action
  updates state.
- `SettingsPage` owns independent state for document, devices/access, pairing,
  and password change. `useHostStatus` owns host info/readiness for both
  `SettingsPage` and `HostSummary`; it loads sequentially with separate errors.
  Non-admin network users see `PermissionDenied` and do not load devices.
  `PasswordChange` refreshes the device list after a successful change.
- No global state library/context. Session state is server cookies; the only
  persistent UI value is `storivara.host` in `localStorage` (`src/lib/host.ts`).
  `api.me()` records the current scopes in `src/api/session.ts` for scope-error
  text; `src/api/session.ts` also owns the session-expiry listener set.

## API client and generated types

- Main-app calls use relative same-origin URLs through `request()` or
  `requestText()` in `src/api/client.ts`; path IDs use `encodeURIComponent`.
  The UI never calls Python or reads project files.
- Types come from committed `src/api/generated/schema.d.ts`, generated from
  `../openapi.app.json` by `npm run generate`. CI regenerates it and fails on
  drift. Export aliases from `client.ts`; never hand-edit generated types.
- `request()` sends JSON `Accept`, adds `Content-Type: application/json` when a
  body exists, and adds `X-CSRF-Token` from the `sf_csrf` cookie on non-GET/HEAD
  requests. `requestText()` fetches artifact content from the server-provided
  link path and returns raw text.
- `ApiError` carries `status`, `diagnostics`, `blockingRunIds`, `requestId`;
  `requestId` comes from the response `X-Request-Id` header, not the body. Use
  `errorState(cause, retry?)` to preserve it.
- `/openapi.app.json` is fetched and proxied by Vite. `api.info()` reads
  `/api/info`, `api.readiness()` reads `/api/health/ready`; setup, login,
  password change, devices, pairing, projects, runs, approvals, artifacts,
  content, diff, and export use `api`.
- `request()`/`requestText()` notify `onSessionExpired` on a protected 401.
  `App.tsx` subscribes and switches to `LoginPage` with an expiry notice. A
  login, setup, `/api/auth/me`, or the exact wrong-current-password 401 does not
  notify. `api.me()` stores the current scopes for `errorMessage()`; a 403
  scope error names those scopes and suggests the owner or a new pairing.
- `api.artifactContent(detail.contentLink)` uses the detail's `contentLink`.
  Preview renders only for `text/*` or `application/json`; other media types
  render nothing. Diff is requested only when the version reports parents.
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
  and readiness; a readiness 401/403 in Network mode reads "Sign in to check
  readiness."
- Setup is loopback-only on `/setup`; it validates the token, a two-character
  owner name, and a 12-character password before sending. Success shows the
  restart instruction and does not navigate automatically.
- Password change is available in Settings for a Network admin session. It
  requires the current password, a 12-character new password, and a matching
  confirmation. A wrong current password is a 401 but is not treated as session
  expiry. Success keeps the current session, clears the fields, and refreshes
  the device list.
- Admin capabilities are hidden without an `admin` scope: `ProjectPage`
  silently hides archive/restore if `api.me()` fails or lacks `admin`;
  `SettingsPage` hides device management and password change and shows
  `PermissionDenied` with the current scopes for network non-admins.
  `ProjectActions` renders archive/restore only for admins and disables export
  on archived projects.

## Errors, loading, busy, and confirmation

- Shared feedback lives in `src/components/Feedback.tsx`:
  - `errorState(cause, retry?)` creates `{ message, requestId, retry? }` from
    `ApiError`/other errors; `messageError(message, requestId?)` is for local
    validation errors without a retry.
  - `ErrorNotice` renders `role="alert"`, message, request ID when present,
    optional children, and a busy-aware retry button. `RunPage` passes
    `retryBusy`/`retryBusyLabel` while a load retry is in progress.
  - `BusyButton` defaults to `type="button"`, disables while busy, sets
    `aria-busy`, and swaps to `busyLabel`; forms set `aria-busy={busy}`.
  - `LoadingState` uses `role="status"` with polite live updates. Show it for
    initial loads without data; keep existing data during reloads and avoid
    empty states when load failed. `ProjectPage` hides project sections when
    the project load fails.
  - `EmptyState` is the shared empty presentation; `PermissionDenied` is a
    warning `role="status"` notice.
- Retry policy (verified): retry appears for load/refresh operations, failed
  run start/create/open, export, device revoke, pairing, artifact
  detail/diff/preview, and project archive/restore only when no
  `blockingRunIds` are present (blocking run links are shown instead). Retry
  is omitted for validation errors, setup/login/connect/password form failures,
  run decisions/cancel, and blocked project status changes. `HostSummary`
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
  on close. `RunPage` cancel uses it; archive, restore, and device revoke
  execute immediately.
- `ErrorBoundary` is a class component at the app root. It catches render
  errors only, logs to the console, and shows Reload page / Go to workflows.
  Fetch failures stay local to pages.

## Responsive layout and accessibility

- Styling is one stylesheet, `src/styles.css`, with light/dark custom
  properties via `prefers-color-scheme` and reduced-motion overrides.
- `Layout` provides a skip link (`#main-content`), a labeled primary `<nav>`
  with active `NavLink` state, and `<main id="main-content" tabIndex={-1}>`.
  The skip link is off-screen with `translateY` and becomes visible on focus.
  Preserve the target id and tabIndex when changing the shell.
- Focus-visible styling is a 3 px outline with 2 px offset on links, buttons,
  inputs, textareas, selects, and `[tabindex]`. Do not remove it; the main
  content's non-visible focus outline is intentional for skip-link focus.
- Pair labels with controls using `<label className="field"><span>…`; tests
  find inputs by label (`Password`, `Project`) and controls by role/name.
  Required auth inputs use a `.required-field` span whose CSS `::after` shows
  the marker; the DOM label text stays stable for tests, while Chromium may
  include the generated star in the accessible name. Other forms use the
  `.required` marker.
- Responsive rules: `.content` is fluid with `max-width: 1100px`,
  `min-width: 0`, and padding that drops at 600 px; `.page` is a column with
  `min-width: 0`; `.catalog` is two columns until 800 px; `.facts` collapses
  to one column at 600 px; `.connect` uses `min(420px, calc(100% - 2rem))` and
  tighter vertical margin below 600 px.
- Tables must be wrapped in `.table-wrap` (`overflow-x: auto`, max-width 100%).
  `.table` has `min-width: 36rem`, so un-wrapped tables can overflow narrow
  pages. Artifact previews use `<pre>` with internal horizontal scrolling.
  Headings, paragraphs, code, and facts use `overflow-wrap: anywhere`; inputs
  and media are capped at 100% width.
- `ConfirmDialog` and `ErrorNotice` provide dialog/alert semantics;
  `LoadingState` provides status semantics. `QRCodeSVG` renders the pairing QR
  code.

## Capacitor shell

- `capacitor.config.ts`: app id `dev.storivara.os`, app name `StoryForge`,
  `webDir: 'dist-connect'`, `CapacitorHttp.enabled: true`,
  `server.androidScheme: 'https'`, navigation allowed to `127.0.0.1` and
  `localhost`.
- `npm run build:shell` builds only `connect.html`/`src/connect.tsx` into
  `dist-connect`, then renames `connect.html` to `index.html`. The full app is
  not bundled into the native shell.
- `src/connect.tsx`: a saved non-native host loads directly via
  `window.location.replace`; a saved native host is probed with `CapacitorHttp`
  (`GET {host}/api/info`, a public route). The probe checks the body is a
  StoryForge host, not only the status. Non-2xx, an invalid body or a network
  failure clears `storivara.host` and shows the connect screen with the saved
  host and a recovery message.
- `ConnectPage` accepts a full `http://` or `https://` host URL, a pasted QR
  pairing link, or a host URL plus a one-time code. `src/lib/connect.ts` owns
  URL parsing, host probing and failure text; `ConnectHost` renders the found
  host and confirmation step. It probes public `/api/info` and
  `/api/health/ready` (native: `CapacitorHttp` with 5 s connect/read timeouts;
  web: `fetch` with a 5 s abort timer), then shows host product/version/security
  mode and readiness before saving. A readiness 401/403 reads "Sign in to check
  readiness." A `/pair` link without a code is rejected. A QR link's fingerprint
  is shown and must be confirmed before continuing. It saves `url.origin` only
  after the host check and navigates to the host or the
  `/pair?code=...&fingerprint=...` link. The WebView then runs on the host
  origin, so the main app can use same-origin relative `/api` calls.
- The host `/pair` page shows the scopes from the one-time code and the host
  certificate fingerprint. A supplied fingerprint that does not match the
  current host certificate is refused before the code is consumed. The form
  posts the fingerprint again so a certificate rotation mid-flow is refused.
- Do not add CORS headers or use a plain cross-origin fetch for the native
  probe: the host intentionally has no CORS headers. Do not import the full
  router/app into the connect-only shell.

## Testing, build, and browser verification

- From `ui/`, use Node 24+:
  - `npm test` — Vitest run.
  - `npm run build` — `tsc --noEmit` + Vite build to `dist/`.
  - `npm run build:shell` — connect-only build to `dist-connect/`.
  - `npm run generate` — write generated OpenAPI types; check for drift.
  - `npm run dev` — Vite on 5173, proxying `/api` and `/openapi.app.json` to
    `STORIVARA_HOST` (default `http://127.0.0.1:5180`).
- Test setup: Vitest globals, jsdom, `src/test/setup.ts` (jest-dom plus an
  in-memory `localStorage` shim for Node 25 runners), `css: false`. Tests live
  beside source as `*.test.tsx`.
- Page tests use `MemoryRouter`/`Routes`/`Route`; route-transition tests use a
  wrapper with `useNavigate` and assert old route data is gone. Stub
  network/EventSource with `vi.stubGlobal`, clean up with
  `vi.unstubAllGlobals()`, and use `src/test/reply.ts` for lightweight Response
  mocks (lower-cased header lookups); use native `Response` for real header
  tests such as `X-Request-Id`. Tests cover retries with latest inputs/scopes,
  stale async actions during navigation, dialogs, errors, and streaming; they
  do not wrap pages in StrictMode.
- CI's `UI` job runs `npm ci`, `npm run generate` with a generated-files drift
  check, `npm test`, `npm run build`, and `npm run build:shell`. There is no UI
  lint script or browser/layout test in the repo. The root `AGENTS.md` owns
  PR/CI merge rules.
- Browser verification procedure:
  1. Build with `npm run build`.
  2. Stop the dev server and start the host with `dotnet run --project
     dotnet/src/StoryForge.App -- web --workflows workflows --data <temp-data> --ui ui/dist`.
     Use a temporary data directory outside the repo and delete it when done.
  3. Visit `/`, `/projects`, `/projects/{id}`, `/runs`, `/settings`, and a
     missing route at about 375 px and 1280 px. Check no page horizontal
     overflow, wide tables scroll inside `.table-wrap`, and the skip link
     becomes visible on focus and moves focus to `main`.
  4. Check keyboard order and focus visibility in the real browser, including
     route transitions and dialogs.

## Edge cases and lessons from #646

- Route-reset and archive-navigation lessons are covered under State, routing,
  async ownership: use keyed route components and stale-response guards.
- Distinct sibling keys matter: `ArtifactPreview` and `ArtifactDiff` originally
  shared the same key string in one section, causing duplicate-key warnings.
  Prefix keys when two children render from the same detail.
- Artifact pagination has a host quirk: an upload rides on the first page and
  must not advance the numeric offset. `VersionCount` excludes `upload`
  versions; `MergeFamilies` deduplicates by artifact/version and sorts
  versions ascending.
- `run.error` and step diagnostics are multi-line server strings; `oneLine()`
  keeps the first line and bounds display length.

## Unverified and open items

- **Unverified browser check:** the pre-extraction #646 pass found no page
  overflow at 375/1280 px on core routes and verified `.table-wrap` scrolling
  and skip-link focus/activation. The extracted build and real Chromium
  Tab/Shift+Tab/Enter traversal remain unverified; jsdom covers dialog
  Escape/focus trap/restoration and skip-link markup/existence, not full tab
  order or layout overflow.
- **Unverified:** native Android/iOS Capacitor builds and the native
  `CapacitorHttp` probe path; native projects are not checked in or built in
  CI, and jsdom covers only the non-native connect path. The native shell still
  has no TLS certificate pinning or camera QR scanner (#660); the connect screen
  accepts a pasted QR link or a one-time code. `docs/security-network-mode.md`
  records the pinning gap. The fingerprint checkbox is user confirmation, not
  cryptographic pinning.
- **Platform gap (#659):** `/api/health/ready` needs `read`, so the connect and
  login screens cannot show readiness before sign-in. They show "Sign in to
  check readiness" and Settings shows the full result. A public readiness
  summary needs a separate host security decision.
- **Open question:** StrictMode double-invokes effects in `main.tsx`, while
  tests render without StrictMode. Keep effects cleanup-safe and verify in a
  dev build when adding effect-heavy behavior.
- **Known #646 audit follow-ups not implemented:** repeated async lifecycle
  scaffolding; redundant guards/keys (`ArtifactDetail` project mismatch guard,
  `ProjectActions` `projectIdRef`, preview/diff keys inside already-keyed
  detail); `ProjectPageContent` still holds artifact-list helpers/markup;
  duplicated problem-body parsing in `request`/`requestText`; confirmation
  coverage (see Errors, loading, busy, and confirmation); `PermissionDenied`
  is used in `SettingsPage`, `RunPage` and `ProjectActions`.
