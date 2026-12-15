# StoryForge UI

React 19, Vite and TypeScript. The UI uses only the application API served by
the .NET host. It never calls Python and never reads project files.

Use Node 24 or newer: Vite 8 requires Node 20.19+ or 22.12+, and Capacitor CLI 9
requires Node 24.

## Commands

```bash
cd ui
npm ci
npm run dev       # Vite dev server with a proxy to http://127.0.0.1:5180
npm test          # component tests
npm run build     # typecheck and write dist/
npm run generate  # regenerate types from ../openapi.app.json
```

`npm run generate` writes `src/api/generated/schema.d.ts`. That file is
committed. CI regenerates it and fails when the result differs from the
committed file.

## Toolchain compatibility

- `@testing-library/jest-dom` stays on 7.x because 8.x requires Vitest 5.
- `jsdom` stays on 29.x because 30.x and later require Node 22.22.2, 24.15.0,
  26 or later and do not support Node 25, while this package supports Node 24
  or newer.
- `typescript` stays on 5.9.x because `openapi-typescript` 7.13.0 declares a
  `typescript` peer range of `^5.x`. Upgrade both together when a release
  supports TypeScript 7.

`npm run dev` reads `STORIVARA_HOST` to change the proxy target. The variable
name is historical; the default is `http://127.0.0.1:5180`.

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

- `/`: workflow catalog. List packages, inspect inputs and steps, and start a run.
- `/projects`: project list and create action.
- `/projects/{projectId}`: project runs, approval queue, artifact versions,
  text preview, diff, export, archive and restore.
- `/runs`: recent runs.
- `/runs/{runId}`: steps, approvals, decisions, cancel and the event stream.
- `/settings`: host mode, readiness, password change, devices and pairing,
  application API details and sign out.
- `/setup` and the login page: first-run owner setup and the Network mode
  sign-in. The mobile shell shows the connect screen before it navigates to a
  host. The connect screen accepts a host URL, a pasted QR pairing link, or a
  host URL plus a one-time code, then shows host identity and readiness before
  it continues. Readiness needs a session in Network mode, so the connect and
  login screens show a sign-in prompt instead (#659). Native camera scanning is
  not implemented yet (#660).

Artifact content is served by the app API (`/api/artifacts/{artifactId}/versions/
{version}/content`), and the project page previews text artifacts and diffs.

## Mobile shell

`capacitor.config.ts` defines the shell. `npm run build:shell` builds only the
connect screen into `dist-connect`, and the shell uses that as its `webDir`.
After the user enters a reachable host URL, the WebView navigates to the host
origin, so the browser and the mobile app use one origin and no CORS. A QR
pairing link or a one-time code opens the host pairing page, which shows the
certificate fingerprint and the scopes before the device is confirmed. The
native shell does not pin the certificate yet (#660); compare the fingerprint
with the host's Settings page. On launch the shell probes the last saved host through the
public `/api/info` route and checks that the answer is a StoryForge host; if it
does not answer, the shell clears it and shows the connect screen with a
recovery message.

The native Android and iOS projects are not checked in. Generate them with:

```bash
cd ui
npm ci               # includes @capacitor/android and @capacitor/ios
npm run build:shell  # builds dist-connect, the connect screen only
npx cap add android
npx cap add ios
npx cap sync
```

The shell probes the host with `CapacitorHttp`, so the host needs no CORS
headers.

The generated projects need the Android or iOS toolchain. They are built on a
machine with that toolchain, not in this repository's CI.
