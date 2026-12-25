# Supply-chain evidence and licence policy

StoryForge generates a CycloneDX software bill of materials (SBOM) and a
third-party licence inventory from its committed lock files. This is engineering
evidence for maintainers and buyers. It is **not** a legal opinion or a licence
clearance review.

## Generate locally

Install the pinned runtime dependency set (the script uses the same PyYAML as
the service), restore .NET packages from their lock files, then run:

```bash
python -m pip install --require-hashes -r requirements-runtime.txt
dotnet restore dotnet/InferencePlatform.sln
python scripts/generate_supply_chain_evidence.py --output-dir dist/supply-chain \
  --source-revision "$(git rev-parse HEAD)"
```

When a Python lock file changes, refresh the committed licence metadata snapshot
and commit it with the lock change:

```bash
python scripts/generate_supply_chain_evidence.py --refresh-pypi-metadata \
  --source-revision "$(git rev-parse HEAD)"
```

This is the only step that reads PyPI metadata. The normal generation command
uses `docs/supply-chain/pypi-licence-metadata.json`, so CI and local runs do not
depend on live PyPI responses.

Outputs:

- `dist/supply-chain/sbom.cdx.json` — CycloneDX 1.5 JSON with versions,
  artifact hashes, package URLs, licence expressions and dependency edges.
- `dist/supply-chain/licence-inventory.json` — machine-readable inventory.
- `dist/supply-chain/licence-inventory.md` — human-readable inventory.
- `dist/supply-chain/release-evidence.json` — SHA-256 checksums of the three
  evidence files and any build artifacts passed with repeatable `--artifact`.
  It stays outside the folder archive so it can include the final archive hash.

Pass each built package archive with `--artifact <path>` to bind it into the
manifest. The command is deterministic for a fixed repository tree, snapshot,
revision and artifact set: it adds no timestamp or local absolute path, and
components are sorted and artifacts are listed by file name. The CI job
**SBOM and licence inventory** runs the same command on every pull request and
on `main`, records `GITHUB_SHA` as the source revision, and uploads
`dist/supply-chain/` as the `supply-chain-evidence` artifact. The **Package
build** job builds the sdist and wheel, writes `release-evidence.json` with
their hashes, and uploads them together as the `release-evidence` artifact.
When `dist/supply-chain` exists before packaging, `scripts/package.sh` and
`scripts/package.ps1` embed the SBOM and licence files under `supply-chain/` in
the folder archive. Pass that archive with `--artifact` too so the manifest
binds the exact archive hash. See
[release evidence](../install-and-upgrade.md#supply-chain-evidence-for-a-release).

## What is covered

- **NuGet/.NET:** every `dotnet/**/packages.lock.json`, direct and transitive
  packages, versions, content hashes, dependency edges and `.nuspec` licences
  from the restored package cache.
- **Python:** `requirements-runtime.txt`, `requirements-mcp.txt`,
  `requirements-build.txt`, `requirements-ci.txt` and `requirements-audit.txt`,
  including artifact hashes. The build lock covers the `hatchling` backend and
  its transitive dependencies used by no-isolation package builds. The
  dependency advisory audit checks all five Python locks, including
  `requirements-audit.txt`, so advisories in the audit toolchain itself are
  covered; the audit lock remains scanner-only and is not installed with the
  runtime. Licence metadata comes from `docs/supply-chain/pypi-licence-metadata.json`, a
  committed snapshot normalized from PyPI metadata for each exact locked
  version. The generator fails when a locked version is missing from the
  snapshot, so a Python lock change requires refreshing it; direct packages come
  from `pyproject.toml`.
- **npm:** every package in `ui/package-lock.json`, production and development,
  with integrity hashes, licence and resolved dependency edges.
- **Native:** the local `@storyforge/capacitor-native` package is a
  first-party package under the root proprietary [LICENSE](../../LICENSE). Its
  package metadata declares `UNLICENSED`, and the generator reports it as
  `first-party` instead of checking it against the third-party licence
  allowlist. Capacitor native bridge packages in the npm graph remain listed
  with their own licences. The local plugin's source and dependency origin
  review is recorded in the [provenance register](../provenance.md). Direct
  declarations from `android/build.gradle`, `StoryforgeCapacitorNative.podspec`
  and `Package.swift` are listed separately in the inventory as native build
  dependency declarations with their versions and source; they are not
  lock-resolved and have no verified licence in this inventory. Android Gradle,
  CocoaPods and Swift Package transitive graphs are not resolved because native
  application projects are not built or locked in this repository.
- **PDF renderer payload:** `Microsoft.Playwright` 1.66.1 is a locked NuGet
  package (MIT) and appears in the .NET SBOM and licence inventory. The
  Playwright driver (Apache-2.0), bundled Node.js runtime (MIT) and pinned
  Chromium headless shell 161.0.8219.4 (revision 1260, BSD-3-Clause and
  Chromium third-party notices) are added to the release package by
  `scripts/package.sh` and `scripts/package.ps1` with `--only-shell chromium`.
  The browser binary is not lock-resolved; each package writes
  `app/playwright-browsers/pdf-browser-evidence.json` with the pinned versions,
  browser executable SHA-256 and licence file paths. The package smoke tests run
  a real PDF self-test from the unpacked archive. See
  [PDF renderer verification](../reports/pdf-renderer-verification.md).
- **Provider/model/media definitions:** declared licences and models from
  `integrations/**/integration.yaml` are listed in the licence inventory. These
  are service/model terms, not third-party code packages, and are not checked
  against the dependency allowlist.

## Policy and exceptions

[`licence-policy.json`](licence-policy.json) lists allowed SPDX licence
expressions and two documented metadata fallbacks for historical NuGet packages
whose `.nuspec` has only a licence URL. `AND`, `OR` and parentheses are
evaluated: every side of `AND` must be allowed, and one side of `OR` is enough.

A blocked or unknown licence fails the generator and CI. If legal review
approves a specific exception, add an exact entry to
[`licence-exceptions.json`](licence-exceptions.json) with `ecosystem`, `name`,
`version`, `licence`, `reason`, `approved_by` and `date`. The generator reports
the exception as a warning and marks the component `exception` in the
inventory; the exception stays reviewable in version control. Do not add a
broad blanket exception.

The dependency vulnerability audit is separate: a passing `Dependency audit`
does not mean licence clearance, and an allowed licence does not mean the
package has no security advisory.

## Known limits

- Licences are the declarations published in lock files, `.nuspec` files and
  the Python metadata snapshot. They are not a file-level audit, copyright
  review or legal opinion.
- The self-contained .NET runtime packs selected for a RID-specific publish are
  not in the committed `packages.lock.json` files; `scripts/package.sh` and
  `scripts/package.ps1` write a temporary publish lock under `obj/`. The bundled
  Python runtime is supplied by the operator. Neither the runtime packs nor the
  bundled Python runtime contents are enumerated in this inventory; record the
  publish lock or runtime manifest with the release package when needed.
- Chromium headless shell and Playwright driver files are bundled from the
  pinned install rather than the lock-file inventory; record each package's
  `pdf-browser-evidence.json` and bundled notices with release evidence. On
  Linux, Chromium shared-library dependencies are installed by the package
  smoke tooling (`npx playwright install-deps chromium`) and are not in the
  Python or .NET locks.
- The generated inventory covers locked dependencies. Python lock files flatten
  dependency relationships, so the SBOM records direct/transitive designation
  from `pyproject.toml` but not per-edge Python relationships. Optional manual
  engine installs (for example Kokoro speech packages documented in
  `docs/inference-service.md`) and external model weights are not in these lock
  files.
- The project's outbound licence, contribution terms and provenance register are
  in [LICENSE](../../LICENSE), [NOTICE](../../NOTICE),
  [CONTRIBUTING.md](../../CONTRIBUTING.md) and the
  [provenance and IP register](../provenance.md). This supply-chain evidence
  does not replace those documents or legal review.
