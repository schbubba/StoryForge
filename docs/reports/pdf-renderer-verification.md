# PDF renderer verification: Playwright and Chromium headless shell

Date: 2026-12-25

Issue: #1079 (R10 PDF renderer adapter)

Base revision: `fd80762` (`origin/main` when the branch started)

Tested commit: `15d6ec4d4d602713a9137044c65ef952be9f70a6`

Status: adapter, isolation, packaging hooks and focused tests implemented. The
Windows local verification passed. Linux verification is wired into the CI
required and package-smoke jobs and is confirmed by those jobs; it was not
available locally in this worktree.

## Selected renderer

| Item | Value |
| --- | --- |
| Renderer id | `pdf.playwright` |
| Renderer version | `1.0.0+playwright.1.66.1+chromium.161.0.8219.4` |
| Playwright for .NET | 1.66.1 (MIT, NuGet package lock and SBOM) |
| Playwright driver | 1.66.1 (Apache-2.0, bundled under `app/.playwright/package`) |
| Node runtime | bundled Node.js driver runtime (MIT plus notices under `.playwright/node/LICENSE`) |
| Chromium headless shell | 161.0.8219.4, revision 1260 (`--only-shell`) |
| Chromium licence | BSD-3-Clause (`LICENSE.headless_shell` inside the browser directory) plus Chromium third-party notices |

No QuestPDF, AGPL or commercial-only PDF library is used. The R9 decision and
licence findings are in
[PDF renderer decision: WeasyPrint and Playwright/Chromium](pdf-renderer-decision-2026-12-24.md).

## Windows local verification

Environment: Windows 11 Pro 10.0.26300, .NET SDK 10.0.401, .NET 8.0.31
runtime, Ryzen 7 3800X, 16 GB RAM.

The packaged/self-contained apphost was built from the branch and the hidden
self-test ran through the real process-isolated worker:

```text
StoryForge.App.exe reporting-pdf-self-test --data <temp-data> --out <temp-pdf>
PDF self-test passed: bytes=33084 sha256=da91aabab157553e33073f74c4ef1a9d4baab326d2b17eff35f1e36bff91ba6a renderer=pdf.playwright@1.0.0+playwright.1.66.1+chromium.161.0.8219.4
```

A real `scripts/package.ps1 -Runtime win-x64 -PythonRuntime C:\Python312
-Output dist-r10` build then produced
`dist-r10/storyforge-1.0.0-win-x64.zip` (724,685,784 bytes). The archive
contained the browser executable, `LICENSE.headless_shell`, the Playwright
licence/notice files and `app/playwright-browsers/pdf-browser-evidence.json`
(rendered from the shared
`scripts/pdf-browser-evidence.template.json`). Extracting it with Windows
`Expand-Archive` into a clean temporary directory and running the extracted
`app/StoryForge.App.exe reporting-pdf-self-test` with no repository files
available returned exit code 0 and the same fixed SHA-256:

```text
PDF self-test passed: bytes=33084 sha256=da91aabab157553e33073f74c4ef1a9d4baab326d2b17eff35f1e36bff91ba6a renderer=pdf.playwright@1.0.0+playwright.1.66.1+chromium.161.0.8219.4
```

The output begins with `%PDF-`. The hidden self-test now renders through
`PdfReportRenderer` with fixed report metadata, so it covers HTML safety, the
isolated transport, metadata normalization and PDF output. Two local runs and
the extracted package run produced the same normalized bytes and SHA-256.
`PdfReportRenderer` rewrites `/CreationDate` and `/ModDate` to the report `asOf`
UTC value in `D:YYYYMMDDHHMMSS+00'00'` form with a fixed literal length.

The focused `ReportingPdfRendererTests` suite passes (7 passed, 0 failed) and
covers:

- real isolated child worker rendering, PDF header and normalized metadata;
- byte-identical output for the same snapshot, model, template and renderer
  version;
- a real Chromium context probe against a local HTTP listener, a `file:` URL
  and an inline script: zero HTTP requests, no file content in the DOM and the
  script marker absent (JavaScript disabled);
- timeout handling with safe error `report.renderer.timeout`;
- process-tree memory cap with the specific safe error
  `report.renderer.memory-limit`;
- HTML safety rejection of active content and non-data URLs with safe error
  `report.renderer.invalid-html`;
- HTML escaping of report values.

The POC acceptance run on the same build measured the project PDF at 1,291 ms
(38,554 bytes) and the 1,000-row Operations PDF at 2,094 ms (356,294 bytes).
See [Reporting POC and acceptance evidence](reporting-poc-evidence.md).

### Bundled browser evidence

The package installs the pinned Chromium build into
`app/playwright-browsers` after `dotnet publish` with:

```text
<app>/.playwright/node/win32_x64/node.exe <app>/.playwright/package/cli.js install --only-shell chromium
```

The local Windows headless shell binary observed for this verification:

| File | Size | SHA-256 |
| --- | --- | --- |
| `chromium_headless_shell-1260/chrome-headless-shell-win64/chrome-headless-shell.exe` | 232,057,856 bytes | `d5bdc79c2460b0b3019e206886dee7a8ae7a42f89121d0bc0a26579642ecd5bc` |

`scripts/package.ps1` and `scripts/package.sh` verify the browser executable and
bundled licence files, then write
`app/playwright-browsers/pdf-browser-evidence.json` with the renderer version,
Playwright version, Chromium version/revision, executable path/hash and
licence file paths. Package smoke tests unpack the archive and run
`reporting-pdf-self-test` with the packaged apphost, so a missing browser,
driver or licence file fails the package gate.

Licence files bundled with the package:

- `app/.playwright/package/LICENSE` — Playwright driver Apache-2.0 licence.
- `app/.playwright/package/NOTICE` and `ThirdPartyNotices.txt` — Playwright
  package notices and third-party notices.
- `app/.playwright/node/LICENSE` — Node.js MIT notice and third-party terms.
- `app/playwright-browsers/chromium_headless_shell-1260/.../LICENSE.headless_shell`
  — the Chromium BSD-3-Clause licence and bundled Chromium third-party
  notices (about 2.5 MB).

The NuGet package is included in the committed `packages.lock.json` and the
supply-chain SBOM/licence inventory generation, which enforces the repository
licence allowlist. The browser binary is not lock-resolved; its pinned
revision/version and per-package hash are captured by the evidence manifest
described above.

## Isolation and limits implemented

- Rendering runs in a hidden child `reporting-pdf-worker` process invoked by the
  host apphost, with a cleared environment, private temporary work directory
  and only job/output paths passed in.
- The worker launches Chromium headless shell with background networking,
  extensions, sync, component updates, first-run services and GPU disabled. The
  browser context disables JavaScript, runs offline, blocks service workers and
  aborts `http:`, `https:`, `file:`, `ws:`, `wss:` and `ftp:` routes; content is
  set only from in-memory HTML via `SetContentAsync`.
- Browser HTML, header and footer templates reject active content, event
  handlers and non-data URLs before rendering.
- The host enforces the 60-second render timeout, 25 MB output cap and 768 MB
  process-tree memory cap (owner-approved in R9), killing the process tree on
  cancellation, timeout or limit failure and never exposing a partial output.
  Windows sums process working-set bytes; Linux sums proportional set size
  (PSS) from `/proc/<pid>/smaps_rollup` with a resident fallback, so shared
  Chromium pages are counted once across the process tree.
- Headers and footers use Playwright `DisplayHeaderFooter` templates because
  Chromium does not honor CSS `@page` margin boxes.
- Fonts are system fonts with a documented Segoe UI/Arial/sans-serif stack; no
  remote fonts are allowed.

## Linux and CI verification

The Linux path is covered by CI, because the local workstation had no Linux
environment:

- **C# client (`ubuntu-latest`)**: builds the solution, then installs the
  pinned headless shell from the test output's Playwright driver
  (`install --only-shell chromium`) and Chromium system dependencies
  (`install-deps chromium`) before running all .NET tests, including the real
  PDF renderer and POC tests.
- **Package smoke (`ubuntu-latest`)**: installs Chromium system dependencies
  with `npx playwright install-deps chromium`, builds the real Linux package
  (including `app/playwright-browsers`), then runs the packaged
  `reporting-pdf-self-test` in `scripts/smoke-package.sh`.
- **Package smoke (`windows-latest`)**: builds and unpacks the Windows package
  and runs the same packaged PDF self-test.
- The Linux package build writes its own `pdf-browser-evidence.json` with the
  Linux headless shell executable SHA-256 and bundled licence paths; the
  Windows package writes the matching Windows manifest.

CI job names and logs are the authoritative Linux acceptance record for the
merge commit; this local report records only the Windows measurements above.

## Known limits

- Linux runtime execution was not available locally; the first verified Linux
  run is the CI jobs named above.
- Network isolation uses the cleared worker environment, Chromium offline mode
  and launch flags, route aborts for `http:`, `https:`, `file:`, `ws:`, `wss:`
  and `ftp:`, in-memory `SetContentAsync`, and HTML safety validation. No OS
  firewall, container or network namespace is added in this slice; that is an
  accepted residual risk documented for operators. The isolation probe test
  proves the application-level controls in a real Chromium context.
- Visual font parity across Windows and Linux is not guaranteed because the
  renderer uses system fonts. Tests check structure, metadata, isolation, caps
  and deterministic bytes, not pixel-identical cross-platform layout.
- Chromium system dependencies on Linux are installed by the package/smoke
  tooling and are not part of the Python or .NET locks; they remain an
  operator/package prerequisite documented in the supply-chain notes.
- The 768 MB PDF worker cap is an approved deviation from the original 512 MB
  proposal; if Chromium packaging or memory is later rejected, PDF remains an
  adapter slot behind XLSX/DOCX rather than a shipped format.
