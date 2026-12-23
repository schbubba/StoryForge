# Upgrade and rollback acceptance coverage

Date: 2026-12-23. Issue: #977.

## What the acceptance flow does

`scripts/upgrade-rollback.sh` (Linux) and `scripts/upgrade-rollback.ps1`
(Windows) exercise the real package layout and the packaged installers:

1. Build two real packages for the current OS with `scripts/package.sh` or
   `scripts/package.ps1`: version `0.0.0-upgrade-a` and version
   `0.0.0-upgrade-b`.
2. Extract each package, then install A into an isolated temporary root with
   the packaged installer and `--no-start` / `-NoStart`.
3. Put a legacy workflow directory beside A's shipped `workflows/`, add a data
   sentinel file, start a loopback runtime stub (health, runtime config and
   connection credential status), start A on loopback, and seed
   representative data through the real host API:
   - an organization and a local user with organization role `viewer`;
   - a project in that organization;
   - a workflow-builder draft from the `text-generation` starter;
   - a queued run of the shipped `example-story` package linked to the project;
   - an operations definition (draft, publish) and an operations record;
   - user connection metadata (`inference:openai`, label, account label and
     non-secret `organization`/`service_tier` public config) plus a default
     project grant for the `chat` operation. No secret or credential is set.
   The host API is LocalOwner mode, so no login or secret is needed. The run is
   only checked for record survival; its step execution is not expected to
   succeed against the loopback runtime stub.
4. Check readiness reports the runtime contract as compatible, then stop A.
5. Upgrade to B with B's packaged installer and `--no-start` / `-NoStart`.
   Check the current pointer, the "preserved legacy workflow" output, the
   copied legacy workflow in B, the unchanged copy in A, and the data sentinel.
6. Start B, check readiness and query every seeded record through the API,
   including connection metadata and the project connection grant, then stop B.
7. Check failed upgrades leave B usable: a package with no `VERSION` file, an
   invalid version package (covered by the installer unit test), and a repeat
   install of B must fail with a clear error and leave `current`, data and the
   seeded API records intact, including connection metadata and its project
   grant. B is started again after the failed installs to prove it still
   answers and the data is present.
8. Roll back to A with the installed B package's installer and `--rollback` /
   `-Rollback`. Check the current pointer, legacy workflow, retained B folder
   and data sentinel; start A and verify readiness and every seeded API record.
9. Start a runtime stub that advertises workflow step contract `9.9.9`, start A
   against it, and assert `/api/health/ready` reports `degraded` with a runtime
   detail that names the required `1.1.0` contract and the reported `9.9.9`
   value. Also assert the data sentinel is still intact.

The helper `scripts/seed_upgrade_data.py` uses only the Python standard library
and never prints passwords or tokens. It seeds non-secret connection metadata
and a default project connection grant, and verifies both after the upgrade,
failed-upgrade and rollback checks. The stub is a loopback HTTP responder on
the next port after the host port. It serves `/v1/health`, `/v1/admin/config`
(so the host syncs installation defaults before connection routes) and a
no-secret credential status for user connections; no model provider, inference
runtime wheel or live credential is required.

## Local verification on 2026-12-23

Run from the worktree on Windows (Git Bash + Windows PowerShell 5.1, Python
3.11.15 from the repository virtual environment):

- `bash -n scripts/upgrade-rollback.sh`: passed.
- PowerShell parser check of `scripts/upgrade-rollback.ps1`: passed.
- `python -m ruff check scripts/seed_upgrade_data.py tests/unit/test_seed_upgrade_data.py tests/unit/test_install_scripts.py`: passed.
- `python -m pytest -q tests/unit/test_seed_upgrade_data.py tests/unit/test_install_scripts.py`: 11 passed, 2 skipped.
  The two skipped tests are the bash installer tests, which are skipped on
  Windows by the existing suite. The focused connection tests cover the
  `POST /api/connections` and `PUT /api/projects/{projectId}/connections/{connectionId}`
  request payloads (no secret fields), the stored state metadata, verify
  success, and rejection when the connection or grant is missing, changed or
  no longer active/default. A stub test also checks the `/v1/admin/config`
  and connection credential status routes needed by real host connection
  sync/list. The new Windows PowerShell failure-path test passed: missing
  `VERSION`, invalid `VERSION` and repeat install all fail without changing
  `current` or the data sentinel.
- On 2026-12-23 the base helper (before the connection metadata additions in
  this batch) was exercised against a locally built host
  (`dotnet/src/StoryForge.App/bin/Release/net8.0/StoryForge.App.dll` from the
  base commit plus local changes) started with `web` in LocalOwner mode on
  loopback, with the helper serving the health stub:
  - `wait-host` -> host answered `/api/info`.
  - `check-readiness --expect ok` -> runtime compatibility reported `ok`.
  - `seed` -> created the organization, member role, project, draft, run and
    operations data (13 state fields at that time).
  - `verify` -> organization, role, project, run, draft and operations data
    survived a restart/host check.
  - `check-readiness --expect mismatch` against stub `9.9.9` -> reported
    `degraded` with the clear workflow step contract detail.

- With the updated connection metadata and grant additions, a locally built
  host was started against the updated loopback runtime stub on 2026-12-23:
  `wait-host` -> host answered; `seed` -> created the organization, member
  role, project, draft, run, operations data, connection metadata and project
  grant (19 state fields); `verify` -> all seeded records, including connection
  metadata and grant, survived the check. The updated stub served
  `/v1/admin/config` for connection defaults sync and the connection
  credential status route used by `GET /api/connections`.

The full `upgrade-rollback.sh` and `upgrade-rollback.ps1` runs that build two
real self-contained packages, including the new connection metadata and grant
seeding/verification, were **not** run locally. The Linux and Windows CI jobs
below run them; this report does not claim those package builds or
transitions ran outside CI.

## CI job

The `Upgrade rollback` matrix job is in `.github/workflows/ci.yml`. It builds
the UI first, as the package scripts require `ui/dist/index.html`, then runs
the matching script. It uses the runner Python prefix only as the bundle
directory supplied to the package script; the Python inference dependencies are
not needed.

```yaml
  upgrade-rollback:
    name: Upgrade rollback (${{ matrix.os }})
    runs-on: ${{ matrix.os }}
    timeout-minutes: 45
    strategy:
      fail-fast: false
      matrix:
        os: [ubuntu-latest, windows-latest]
    steps:
      - uses: actions/checkout@11d5960a326750d5838078e36cf38b85af677262 # v4.4.0

      - uses: actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9 # v4.3.1
        with:
          dotnet-version: 8.0.x

      - uses: actions/setup-python@a26af69be951a213d495a4c3e4e4022e16d87065 # v5.6.0
        with:
          python-version: "3.11"

      - uses: actions/setup-node@1e60f620b9541d16bece96c5465dc8ee9832be0b # v4.0.3
        with:
          node-version: "24"
          cache: npm
          cache-dependency-path: ui/package-lock.json

      - name: Build the UI
        working-directory: ui
        run: |
          npm ci --no-audit --no-fund
          npm run build

      - name: Install, upgrade, fail and roll back a real package (Linux)
        if: runner.os == 'Linux'
        run: |
          bash scripts/upgrade-rollback.sh \
            --python-runtime "$(python -c 'import sys; print(sys.prefix)')"

      - name: Install, upgrade, fail and roll back a real package (Windows)
        if: runner.os == 'Windows'
        shell: pwsh
        run: |
          $pythonRuntime = python -c "import sys; print(sys.prefix)"
          ./scripts/upgrade-rollback.ps1 -PythonRuntime $pythonRuntime
```

`--port` / `-Port` (default 5209; the stub uses the next port) can move the
loopback ports on a busy machine. `--keep` / `-Keep` keeps the temporary root
and built package files for inspection.

## Suggested documentation update

In `docs/install-and-upgrade.md` under **Test the package**, add:

> `scripts/upgrade-rollback.sh` and `scripts/upgrade-rollback.ps1` run a
> two-version acceptance flow on Linux and Windows. They build packages A and
> B, install A, seed organization, role, project, run, workflow-builder draft
> and operations data through the host API, upgrade to B and verify the data,
> legacy workflow preservation and startup, test that failed installs keep the
> prior version usable, roll back to A and verify the data again. They also
> check that a runtime with an incompatible workflow step contract is reported
> as a clear degraded readiness state. The script needs only the Python runtime
> directory for packaging; it uses a loopback runtime stub, not a model
> provider.

In the **Limits** list, replace the statement that upgrade and rollback are
only tested with fake packages with:

> Upgrade and rollback are tested as a real two-version install, upgrade and
> rollback flow on Linux and Windows in CI, including a failed upgrade and a
> runtime contract mismatch. The flow uses a loopback runtime stub, so it
> does not exercise a real inference runtime, model provider, physical clean
> machine or release-signing step.

## Remaining limits

- The flow uses a loopback runtime stub that serves health, runtime config and
  connection credential status, so it verifies record persistence,
  startup/readiness and connection sync/list but not a real inference step.
- It does not test published release artifacts, signing or a real clean
  machine/OS installation.
- Organize roles are checked through one local user with `viewer`; it is not
  an exhaustive RBAC matrix.
- Local package builds and the two-version transitions must be confirmed by
  the CI job on both OS runners.
