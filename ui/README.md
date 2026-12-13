# StoryForge UI

React 18, Vite and TypeScript. The UI uses only the application API served by
the .NET host. It never calls Python and never reads project files.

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

- `Workflows`: list packages, inspect inputs and steps, and start a run.
- `Runs`: recent runs.
- `Runs/{id}`: steps, approvals, decisions, cancel and the event stream.
- `Settings`: host origin, access rule and API version.

The app API has no project resource yet, so the UI has no project list page.
The catalog lists workflow packages and the runs page lists runs. Artifact
content is not served by the app API yet, so the run page shows output names
only; content is tracked on #410.

## Mobile shell

`capacitor.config.ts` defines the shell. `npm run build:shell` builds only the
connect screen into `dist-connect`, and the shell uses that as its `webDir`.
After the user enters a reachable host URL, the WebView navigates to the host
origin, so the browser and the mobile app use one origin and no CORS. On
launch the shell probes the last saved host; if it does not answer, the shell
clears it and shows the connect screen again.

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
