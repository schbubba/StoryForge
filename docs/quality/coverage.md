# Coverage baseline and reporting

This repository records line coverage for three production stacks: the Python
inference service, the .NET application and the UI. The baseline exists so a
change that removes a material amount of tested production code is visible in
review. It is **not a claim of full coverage**, a quality score or a substitute
for tests that check behaviour.

The committed numbers, test counts and tolerance are in
[`coverage-baseline.json`](coverage-baseline.json).

## Scope and exclusions

| Stack | Measured source | Tools | Included tests | Exclusions and limits |
|---|---|---|---|---|
| Python | `src/inference` | `pytest-cov 7.1.0` and `coverage 7.18.0` | Unit, integration and mock suites run by the Linux `Python tests` job | Tests, `scripts/`, YAML integration catalog data, fake-only media engines in `src/inference/media/fakes.py`, optional speech packages (`kokoro`, `soundfile`), external model weights, device tests and live-provider runs. Media tests that need `ffmpeg` run only when it is installed. |
| .NET | `dotnet/src` | `coverlet.collector 6.0.4` | Offline `InferencePlatform.Client.Tests`, `InferencePlatform.Client.StubServerTests`, `InferencePlatform.Client.ContractTests` and `StoryForge.Tests` in the `C# client` job | Test projects, `obj/` and `bin/` build output, `.g.cs` generated sources, the generated Kiota client (`InferencePlatform.Client.Generated`), opt-in `LiveTests`, device tests and package smoke tests. |
| UI | Handwritten TypeScript and TSX under `ui/src` | `@vitest/coverage-v8 4.1.12` | jsdom component and library tests in the `UI` job | Tests, setup and `.d.ts` files, generated API types under `src/api/generated`, `dist/` and `dist-connect/`, browser tests, device tests and live-host E2E tests. |

Raw collector output stays under the ignored `coverage/` directory. The
sanitizing script keeps only repository-relative paths and filters each stack to
the measured source tree, so artifacts contain no local absolute paths. The
Python and UI loaders fail the check if a raw report path cannot be normalized
to the repository; the .NET Cobertura loader skips a class entry whose path does
not map to `dotnet/src` rather than counting it.

The Windows `Python tests (Windows)` job still runs the full suite without
coverage collection. Coverage is collected on Linux in CI for each stack; the
committed baseline was recorded with the same pinned tools on a local machine
with ffmpeg available, and the Linux Python job installs ffmpeg for the same
media tests. Platform-specific skips, test selection and tool versions can make
individual test counts, skip counts and line percentages differ slightly
between machines; the summary reports the current run's counts, the baseline
records the measurement run's counts, and the tolerance absorbs small line
differences.

## Regression policy

CI runs `scripts/coverage_summary.py` after each measured stack's tests. The
script writes `coverage/<stack>/coverage.json` and `coverage/<stack>/summary.md`,
appends a short summary section to the GitHub step summary, and compares line
coverage with the committed baseline.

- A stack passes when its overall line coverage is at or above the baseline, or
  no more than `policy.tolerancePoints` (currently **2.0 percentage points**)
  below it. The tolerance absorbs small differences from platform skips and
  tool rounding; it does not hide a material drop.
- A stack whose line coverage drops more than the tolerance exits non-zero and
  fails the job. The report and summary are still written before the failure so
  the uploaded artifact explains what changed.
- Missing raw collector files, unreadable reports or a missing baseline fail the
  check instead of silently skipping the gate.
- The test suite itself must still pass. Coverage does not override a test
  failure, and a failing or missing test is not counted as a pass.
- The baseline records the latest observed passing test counts and skips for
  each stack. Update the baseline deliberately in the same pull request when an
  accepted change adds or removes measured code or tests, when the measured
  scope changes, or when a legitimate coverage improvement should become the
  new floor. Do not raise a baseline just to hide a regression, and do not add
  blanket exclusions to make a check pass.
- There are no per-file thresholds in this baseline. The gate checks the
  aggregate line coverage for each stack; per-file differences remain visible
  in `coverage.json` and in review.

This baseline covers line coverage only and does not measure branch, mutation or
runtime performance. It is engineering evidence, not a warranty that every path
is tested.

## Local commands

Install the CI-locked Python tools for local Python collection:

```bash
python -m pip install --require-hashes -r requirements-ci.txt
mkdir -p coverage/raw/python
python -m pytest -q --cov \
  --cov-report=json:coverage/raw/python/coverage.json \
  --junitxml=coverage/raw/python/junit.xml
python scripts/coverage_summary.py --stack python \
  --input coverage/raw/python --output coverage/python \
  --baseline docs/quality/coverage-baseline.json
```

For .NET, build once and run the four offline projects with the collector:

```bash
mkdir -p coverage/raw/dotnet/{client,stub,contract,host}
dotnet build dotnet/InferencePlatform.sln --configuration Release --nologo
cd dotnet
dotnet test tests/InferencePlatform.Client.Tests --configuration Release --no-build \
  --collect:"XPlat Code Coverage" --results-directory ../coverage/raw/dotnet/client \
  --logger "trx;LogFileName=client.trx"
dotnet test tests/InferencePlatform.Client.StubServerTests --configuration Release --no-build \
  --collect:"XPlat Code Coverage" --results-directory ../coverage/raw/dotnet/stub \
  --logger "trx;LogFileName=stub.trx"
dotnet test tests/InferencePlatform.Client.ContractTests --configuration Release --no-build \
  --collect:"XPlat Code Coverage" --results-directory ../coverage/raw/dotnet/contract \
  --logger "trx;LogFileName=contract.trx"
dotnet test tests/StoryForge.Tests --configuration Release --no-build \
  --collect:"XPlat Code Coverage" --results-directory ../coverage/raw/dotnet/host \
  --logger "trx;LogFileName=host.trx"
cd ..
python scripts/coverage_summary.py --stack dotnet \
  --input coverage/raw/dotnet --output coverage/dotnet \
  --baseline docs/quality/coverage-baseline.json
```

For the UI:

```bash
cd ui
npm ci --no-audit --no-fund
mkdir -p ../coverage/raw/ui
npm run test:coverage
cd ..
python scripts/coverage_summary.py --stack ui \
  --input coverage/raw/ui --output coverage/ui \
  --baseline docs/quality/coverage-baseline.json
```

The `test:coverage` script passes a 15-second test timeout for the run so the
longest jsdom interaction test does not time out under instrumentation on
slower machines; its assertions and the normal `npm test` timeout are unchanged.

## CI artifacts and summaries

The `Python tests`, `C# client` and `UI` jobs run the collection and summary
steps. Each measured job uploads a 30-day artifact named `coverage-python`,
`coverage-dotnet` or `coverage-ui` containing:

- `coverage.json` — source revision, measured files with covered/total lines,
  overall line percentage, test totals/passes/failures/skips and baseline status.
- `summary.md` — the same result in human-readable form, including the
  documented exclusions.

The raw collector files are not uploaded. The summary step records the commit
SHA (`--source-revision "$GITHUB_SHA"`) and appends its summary section to the
workflow step summary, including when the baseline check fails. The artifacts
and baseline do not contain tokens, secrets or local absolute paths.

## Updating the baseline

After a deliberate scope, test or tool change:

1. Run the stack's local commands above, or inspect the CI artifact, and confirm
   the tests pass.
2. Update only the affected stack entry in `docs/quality/coverage-baseline.json`
   with the observed `linePercent`, covered/total lines, test counts, skips,
   tools and measurement date.
3. Explain in the pull request why the new baseline is the right floor.
4. Keep `policy.tolerancePoints` at 2.0 unless a reviewed policy change is
   agreed; a tolerance change is a separate, explicit decision.
