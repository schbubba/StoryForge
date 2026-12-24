# PDF renderer decision: WeasyPrint and Playwright/Chromium

Date: 2026-12-24

Issue: #1073 (R9)

Base revision: `b87da2c` (`origin/main` when the spike started)

Status: decision spike complete; no production renderer code, package, or runtime dependency was added.

This report compares **WeasyPrint 70.0** and **Playwright for .NET 1.66.1 with Chromium** for the PDF adapter in the [document and reporting services design](../design/document-reporting-services.md). It records the measured Windows results, the Linux packaging review, licence/SBOM findings, and the constraints R10 must follow.

## Decision

**Selected adapter for R10: Playwright for .NET 1.66.1 with Chromium headless shell 161.0.8219.4 (Playwright revision 1260).**

- **First-slice scope:** PDF remains an adapter slot in the first slice by default. It ships in the first slice using the Chromium headless shell only after owner approval of the distribution-size and memory changes below; if approved, R13 includes PDF, and if rejected, R13 covers XLSX and DOCX only.
- **Owner approval gate:** the win-x64 package grows by about **437 MB** for the Playwright driver plus headless shell. The measured PDF worker process tree used **501 MB** for one browser context (590 MB when a second context was open), so the proposed 512 MB worker limit is too tight. R10 must use an owner-approved PDF worker limit of **768 MB process-tree memory** (or a smaller measured limit).
- **Fallback option:** WeasyPrint 70.0 in a separate Python worker. It has much lower memory use (161 MB cold process peak) and remains under the 15-second target (4.4–4.5 seconds warm), but it failed to import after a clean Windows pip install, fails the repository licence allowlist on required Python dependencies, and needs native Pango/Cairo/fontconfig packaging. Use it only if the owner accepts those packaging and licence costs and resolves the allowlist items.
- **Do not choose QuestPDF** without an explicit owner licence decision and recorded exception or paid licence.

## Test setup

| Item | Value |
| --- | --- |
| Host | Windows 11 Pro 10.0.26300, 64-bit |
| CPU / memory | AMD Ryzen 7 3800X, 8 cores / 16 logical processors; 16 GB RAM |
| .NET | .NET SDK 10.0.401; test console targeted `net8.0` |
| Python | Python 3.11.15 (uv-managed) |
| WeasyPrint | 70.0; `uv pip install weasyprint==70.0` |
| Playwright | `Microsoft.Playwright` 1.66.1 from NuGet; Chromium 161.0.8219.4 (`chrome-headless-shell` revision 1260) |
| Sample report | 94,197-byte HTML fragment: A4, headings, paragraph, four KPI cards, 96 × 48 PNG image, 500-row table with repeated header and footer text; output was 24 pages |
| Rendering mode | Warm measurements: one warm-up render, then three measured renders with about 1.1 seconds between runs |
| Memory | RSS sampled from Python `psutil`; for Playwright, all child processes in the process tree were summed every 20–30 ms |
| Temporary work | Test fixture and temporary console project were kept outside the repository under the system temp directory and removed after the spike |

Windows font environment: 544 files in `C:\Windows\Fonts`, including Segoe UI and Arial. WeasyPrint also emitted `Fontconfig error: Cannot load default config file` because no fontconfig configuration was installed in this clean environment.

The measured Playwright run used the locally cached Chromium headless shell revision 1260. `--only-shell` is the recommended clean-install command for release packaging; it was not used to refresh the existing UI test cache in this workstation run.

### Limits of this run

- Windows measurements were executed on the host above.
- **Linux runtime was not executed.** Docker Desktop's daemon was not running and no Linux distribution was available for WSL. The Linux comparison below is a packaging and requirements review from official WeasyPrint and Playwright documentation and the package metadata. R10 must verify the selected Linux package in a real Linux build and run before release.
- Measurements exclude first-time process warm-up from the warm figures. Cold figures include process startup, import, and browser launch where stated. They are from one workstation, not a benchmark guarantee.

## Windows measurements

### Warm render time and output

| Metric | WeasyPrint 70.0 | Playwright/Chromium 1.66.1 |
| --- | --- | --- |
| Warm render, run 1 | 4.372 s | 0.198 s |
| Warm render, run 2 | 4.466 s | 0.163 s |
| Warm render, run 3 | 4.374 s | 0.176 s |
| Process memory after warm render | 144.0 / 149.1 / 144.9 MB RSS | 500.9 MB peak process tree (clean single-context run) |
| Output pages / bytes | 24 pages; 164,135–164,136 bytes | 24 pages; 162,251 bytes |
| PDF header | `%PDF-1.7` | `%PDF-1.4` |
| Embedded fonts observed | Segoe UI, Segoe UI Bold, Cascadia Code | Segoe UI, Segoe UI Bold, Times New Roman PSMT (fallback) |
| PDF metadata | Producer `WeasyPrint 70.0`, Title; no CreationDate, ModDate, or ID | Title, Creator `Chromium`, Producer `Skia/PDF m161`, CreationDate and ModDate |

The Playwright memory peak was split across the host process (63.8 MB), the Playwright Node driver (106.7 MB), four `chrome-headless-shell.exe` processes (175.4, 60.7, 53.0, and 33.6 MB), and a console helper (7.8 MB). With a second browser context open for the positive network control, the peak was 590.3 MB.

WeasyPrint cold process (venv interpreter, including import and render): **4.995 seconds** inside the process, **5.135 seconds** from spawn to exit, peak process-tree memory **161.2 MB** (another cold attempt measured 6.275 seconds wall time under load). Playwright cold start measured **344–350 ms** for `Playwright.CreateAsync` and **458–462 ms** to a launched browser, before the first warm render.

### Repeatability

- **Playwright/Chromium:** three consecutive renders had the same byte length but different SHA-256 hashes because `/CreationDate` and `/ModDate` were in the PDF metadata. After normalizing both date fields to a fixed value, all three PDFs were byte-identical. A deterministic adapter can normalize or strip those fields; otherwise it must declare a canonical equivalence rule and hash the normalized model.
- **WeasyPrint:** three consecutive renders differed in SHA-256 and by one byte (164,135 vs 164,136 bytes), despite identical font names and no CreationDate/ModDate/ID metadata. The first difference was inside a Flate-compressed stream at offset 145,465, with 17,582 differing bytes. The exact source of the non-deterministic stream was not isolated in this spike; WeasyPrint therefore needs either deeper normalization or a documented canonical-equivalence test.

### No-network, JavaScript, and file isolation

- **WeasyPrint:** the default fetcher can retrieve URLs, so an adapter must pass a custom `URLFetcher`. Using `URLFetcher(allowed_protocols={'data'}, fail_on_errors=True)` rejected an HTTP probe image with `FatalURLFetchingError`; the local HTTP listener received **0 requests**. The same allowlist also rejects `file:` URLs. WeasyPrint has no JavaScript engine.
- **Playwright/Chromium:** with `JavaScriptEnabled = false` and `Context.RouteAsync("**/*", route => route.AbortAsync())`, a local HTTP probe received **0 requests**. The positive control page with no request blocking reached the listener **1 time**, so the test detected network attempts. Chromium also ran with background networking, component updates, sync, and first-run services disabled. Route interception is necessary but should not be the only control; R10 should also isolate egress at the worker/process level.
- **Paged-media difference:** WeasyPrint honored the CSS `@page` margin box and page counter (`Page N of M`). Chromium ignored that margin box; R10 must use Playwright's `DisplayHeaderFooter` and header/footer templates for page numbers and headers. Both outputs were 24 pages.

## Packaging review

### Windows

| Aspect | WeasyPrint 70.0 | Playwright/Chromium 1.66.1 |
| --- | --- | --- |
| Install method | Python package, plus Pango/fontconfig native libraries | NuGet package, plus browser binaries installed by `playwright.ps1 install` |
| Clean install result | `uv pip install` installed 14 packages, but import failed: `OSError: cannot load library '...libgobject-2.0-0.dll': error 0x7e` | NuGet restore, build, and browser launch succeeded |
| What was needed to run | Point `WEASYPRINT_DLL_DIRECTORIES` and `os.add_dll_directory` at a separate installed Tesseract GTK/Pango DLL directory; still emitted fontconfig warnings | Managed Playwright package and Chromium headless shell; no extra native runtime |
| Published footprint | About 40 MB Python packages, plus native Pango/Cairo/fontconfig DLLs not included | 113 MB published win-x64 output (110 MB `.playwright` driver including 100.5 MB `node.exe`, 2.4 MB Playwright DLL), plus 324 MB Chromium headless shell (688 MB full Chromium is not needed with `--only-shell`) |
| Update path | Python packages plus separate native library maintenance | Playwright version pins browser revision; browser and driver update together |

The official WeasyPrint Windows instructions require the standalone WeasyPrint executable or MSYS2 UCRT64 with `mingw-w64-ucrt-x86_64-pango`; plain pip is not sufficient. For StoryForge that would add a native GTK/Pango runtime to the Windows package that is not in the Python lock or .NET package.

Playwright's published output does not include browser binaries. R10 must pin, install with `--only-shell`, verify checksums/manifests, and copy the headless shell into the release package rather than relying on the UI test cache.

### Linux

Requirements were compared from official documentation; no Linux runtime was available for measurement.

- **WeasyPrint:** distro package or virtualenv with `apt install python3-pip libpango-1.0-0 libpangoft2-1.0-0 libharfbuzz-subset0` (Ubuntu 24.04 also lists `libharfbuzz0b`); requires Python 3.11+ and Pango 1.44+. The approximate package footprint is much smaller than Chromium, but the same native Pango/HarfBuzz/fontconfig and licence inventory work applies. The Python wheel itself is only 328,889 bytes.
- **Playwright:** supported on Debian 12/13 and Ubuntu 22.04/24.04/26.04; browser binaries live in `~/.cache/ms-playwright`; system dependencies require `playwright.ps1 install-deps chromium` (or `install --with-deps --only-shell chromium`) with root privileges. Those apt packages are outside the repository lock files and must be listed in packaging and SBOM evidence. Browser footprint on Linux was not measured.
- **Fonts:** both engines use system fonts. Linux packages must install and pin required fonts (for example, a documented fallback set), test missing-glyph behavior, and avoid remote fonts. Chromium embedded a Times New Roman fallback in this Windows run where WeasyPrint embedded Cascadia Code; visual parity tests across platforms are required.

## Licence and SBOM review

This is engineering input from the repository allowlist and package metadata, not legal advice. The repository allowlist is in `docs/supply-chain/licence-policy.json`.

| Component | Licence evidence | Repository allowlist result |
| --- | --- | --- |
| WeasyPrint 70.0 | BSD-3-Clause (`licenses/LICENSE` in the wheel) | Allowed |
| Pyphen 0.19.0 | PyPI metadata: `GPL-2.0-or-later OR LGPL-2.1-or-later OR MPL-1.1` | **Blocked:** none of those expressions is on the allowlist (MPL-2.0 is allowed, not MPL-1.1) |
| Pillow 13.0.0 | PyPI metadata: `MIT-CMU` | **Blocked:** not on the allowlist |
| Other WeasyPrint Python dependencies | pydyf, tinycss2, cssselect2 BSD; tinyhtml5 MIT; cffi MIT-0 (already in runtime lock); fonttools MIT; zopfli Apache-2.0; brotli MIT | Allowed by metadata |
| Pango/Cairo/fontconfig native libraries | LGPL-family native stack; versions and notices must be reviewed per platform | Not covered by current lock/SBOM; requires owner/legal review and notices |
| Microsoft.Playwright 1.66.1 | NuGet nuspec: MIT | Allowed |
| Playwright driver package | `.playwright/package/LICENSE`: Apache-2.0 | Allowed |
| Bundled Node.js driver | `.playwright/node/LICENSE`: Node.js MIT plus third-party notices | Allowed; include notices |
| Chromium headless shell 161.0.8219.4 | Chromium BSD-3-Clause plus third-party notices | BSD-3-Clause allowed; browser binary is not lock-resolved, so R10 must record its version/hash and bundle third-party notices |

The previous design text called the Playwright wrapper Apache-2.0. The measured NuGet and bundled licence files show: **MIT for `Microsoft.Playwright`, Apache-2.0 for the bundled Playwright driver, Node.js MIT for the driver runtime, and BSD-3-Clause plus third-party notices for Chromium.** The design is corrected with this report.

## Findings and trade-offs

1. **WeasyPrint fails clean Windows deployment.** The only successful Windows run required reusing Tesseract's unrelated Pango DLLs and setting a nonstandard DLL directory; the official supported path needs MSYS2 or the standalone executable. This does not meet a self-contained Windows package without significant new native-runtime work.
2. **WeasyPrint has licence-allowlist blockers.** Pyphen and Pillow fail the current allowlist, and the native Pango/Cairo stack needs notice and licence review. A resolution would need owner/legal exceptions or replacement work, not just a lock update.
3. **Playwright has an allowed wrapper/driver licence path and clean Windows packaging.** Its wrapper, driver, and runtime licences are allowed; Chromium needs its BSD-3-Clause and third-party notices bundled and included in the SBOM, which is normal release work for a browser payload.
4. **Chromium is about 20 times faster for warm renders** (0.16–0.20 s vs 4.4–4.5 s) and is far below the 15-second target. WeasyPrint is also below 15 seconds but has a larger cold-start cost.
5. **Chromium uses more memory and disk.** The clean PDF worker measured 501 MB process-tree peak, close to and sometimes above the proposed 512 MB limit when another context existed; the headless shell plus driver is about 437 MB on win-x64. WeasyPrint used 161 MB cold but needs native libraries.
6. **Both need deterministic metadata handling.** Chromium is byte-identical after normalizing CreationDate/ModDate; WeasyPrint needs further work because its compressed stream differed across runs.
7. **Both need explicit isolation and font controls.** Playwright's browser processes are naturally separate from the host, but the adapter must still enforce no network, no JavaScript, no file access, isolated profiles, and process-tree cleanup. WeasyPrint is JavaScript-free and supports a protocol allowlist, but needs a child process and native-library hardening.
8. **Chromium needs Playwright's header/footer templates instead of CSS page margin boxes.** R10 must test the canonical model's header, footer, page count, and provenance appendix through those templates.

## R10 constraints (updated by this spike)

R10 must treat these as required acceptance constraints, in addition to the issue's existing criteria:

1. **Adapter and pinned versions:** use `Microsoft.Playwright` 1.66.1 with Chromium headless shell revision 1260 (browser version 161.0.8219.4) for the initial PDF adapter. Pin the Playwright/browser versions, install `--only-shell` for release packaging, record the browser revision/hash, and do not depend on the UI E2E browser cache.
2. **Process isolation:** render in a dedicated bounded child worker process with a fresh temporary profile and temporary output directory per job. The worker must have no host database, vault, or application filesystem access beyond its assigned input/output paths; kill the entire process tree on timeout, cancellation, or failure; never leave a partial artifact visible.
3. **No network, JavaScript, or local-file reads:** set `JavaScriptEnabled = false`, abort every browser request through context routing, allow only embedded `data:` images/assets generated by the host, navigate only to in-memory HTML via `SetContentAsync`, disable Chromium background networking/component updates/sync/extensions, and enforce egress blocking at the worker or OS level as defense in depth. Add a local-server test with a positive control proving blocked requests reach the server zero times.
4. **Resource caps:** enforce 60-second timeout, 25 MB output cap, 5,000-row table cap, image/section caps, and a **768 MB process-tree memory cap for PDF** (owner approval required; 512 MB measured too low for Chromium with one context and is exceeded when extra contexts are open). Return an explicit safe error or visible truncation, never a partial artifact.
5. **Deterministic metadata:** normalize or remove `/CreationDate` and `/ModDate` (and any other run-dependent metadata) before hashing; require byte-identical normalized PDFs for the same snapshot, model, template, and renderer version, or record and test a documented canonical-equivalence rule. Store renderer id/version and the output hash with every generation so a browser upgrade is visible.
6. **Fonts and paged media:** ship or document a pinned font set/fallback on Windows and Linux, reject remote fonts, test missing glyphs and text extraction, and use Playwright `DisplayHeaderFooter`/header/footer templates for page numbers and headers because Chromium does not honor CSS `@page` margin boxes. Test headers, footers, page counts, images, tables, and lineage appendix in golden tests.
7. **Packaging and SBOM:** bundle the Chromium headless shell and Playwright driver in release packages, include Node, Playwright driver, Chromium BSD-3-Clause and third-party notices, record the browser binary/checksum in supply-chain evidence, and document the Linux system dependency installation. Measure the final Linux package before release; R9 did not run a Linux runtime.
8. **Fallback gate:** if the owner rejects the package growth or the 768 MB PDF cap, do not ship the adapter in the first slice. Record the decision in R10 and keep PDF as an adapter slot. Do not add QuestPDF or AGPL/commercial-only PDF libraries without the required owner/legal decision.
9. **Linux verification:** R10 must execute the Windows and Linux package checks, offline rendering, font checks, resource caps, and deterministic-output tests on both platforms before PDF is enabled in a release.

## Reproduction summary

The following temporary commands reproduce the main comparison outside the repository; they add no project dependency. Fixture: a 94,197-byte HTML file with 500 table rows, four KPI cards, one 96 × 48 PNG embedded as a `data:image/png;base64,` URL, A4 CSS, and page footer; the harness renders once as warm-up and then three times, with 1.1 seconds between runs.

```bash
# WeasyPrint in a temporary Python 3.11 environment
uv venv --python 3.11 wvenv
uv pip install --python wvenv/Scripts/python.exe weasyprint==70.0
# In a temporary Python script: import weasyprint, set WEASYPRINT_DLL_DIRECTORIES only for the unsupported Windows test path,
# call weasyprint.HTML(string=html).write_pdf(), and measure with psutil.Process().memory_info().rss.
# Blocked-network check: URLFetcher(allowed_protocols={'data'}, fail_on_errors=True) against a local HTTP image URL.

# Playwright .NET in a temporary net8.0 console project
dotnet new console -n PdfSpike -o PdfSpike --framework net8.0 --no-restore
cd PdfSpike
dotnet add package Microsoft.Playwright --version 1.66.1
dotnet build -c Release --nologo
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./bin/Release/net8.0/playwright.ps1 install --only-shell chromium
# In Program.cs: Chromium.LaunchAsync(headless: true), BrowserNewContextOptions { JavaScriptEnabled = false },
# Context.RouteAsync("**/*", route => route.AbortAsync()), Page.SetContentAsync(html), Page.PdfAsync(path,
# PrintBackground = true, PreferCSSPageSize = true). Sample child processes with psutil every 20-30 ms.
# Positive network control: render the same HTML with a local HTTP image in a context without route blocking;
# then render with route blocking and count TCP listener accepts.
```

PDF metadata and hashes were read with Python `pypdf` and SHA-256. For Playwright, normalizing `/CreationDate` and `/ModDate` to a fixed value made the three PDFs byte-identical. The sample report, temporary source, virtual environment, console project, and outputs were deleted after recording these results.

## Related items

- Design: [document and reporting services](../design/document-reporting-services.md)
- R10 adapter issue: #1079
- D2 snapshot and determinism policy: #1072
- R13 proof of concept and evidence: #1085
