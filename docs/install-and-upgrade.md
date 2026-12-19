# Install, upgrade and roll back

The host ships as a folder distribution. It includes a self-contained .NET
runtime, so the target machine does not need .NET installed. A Python 3.11
runtime is bundled for the inference service.

## Build the package

Build the UI first:

```bash
cd ui
npm ci
npm run build
cd ..
```

Then package for the target platform. The Python runtime comes from the
operator; the script does not download it.

```bash
scripts/package.sh --runtime linux-x64 --python-runtime /opt/python-3.11
scripts/package.ps1 -Runtime win-x64 -PythonRuntime C:\Python311
```

Add `--version 1.2.3` or `-Version 1.2.3` to override the version. The default
comes from `dotnet/src/StoryForge.App/StoryForge.App.csproj`, or is `1.0.0` when
the project has no `<Version>`.

The publish runs from `dotnet/`, so it uses the SDK pinned in
`dotnet/global.json` and not the newest SDK on the machine.

A runtime-specific publish needs RID packages the repository lock files do not
carry. The package script writes a per-project publish lock under `obj/`, so
the checked-in `packages.lock.json` files cover normal builds and never change.

The result is `dist/storyforge-<version>-<runtime>.tar.gz` (or `.zip`) and an
unpacked folder. The layout is:

```
app/          self-contained host
ui/           built UI
workflows/    workflow packages
python/       Python runtime from the operator
VERSION
install.sh
install.ps1
```

## Install

Linux:

```bash
./install.sh --package dist/storyforge-1.0.0-linux-x64.tar.gz
```

Windows:

```powershell
powershell -File install.ps1 -Package dist\storyforge-1.0.0-win-x64.zip
```

The default install root is:

- Linux: `${XDG_DATA_HOME:-$HOME/.local/share}/storivaraos`
- Windows: `%LOCALAPPDATA%\StorivaraOS`

Pass `--root <dir>` or `-Root <dir>` to choose another root. These folder
names are historical. They stay unchanged so an existing installation
keeps its data.

The installer:

1. Copies the package to `<root>/versions/<version>`.
2. Points `<root>/current` at that version.
3. Starts the host on `127.0.0.1:5180` with `--data <root>/data`.
4. Opens `http://127.0.0.1:5180`.

Use `--no-start` or `-NoStart` to install without starting the host. The host
writes `<root>/data/logs/host-<date>.jsonl` itself, so a diagnostics bundle
includes it. The host deletes a dated log file once it is 14 days old. The
installer also captures stdout in `<root>/data/logs/host.log`, which it
truncates at each start. The separate legacy auth audit stream is
`<root>/data/auth.log`; a diagnostics bundle includes it as a clearly labeled
audit artifact, not as error history.

## Upgrade

Build and install the new version the same way. Each version gets its own
folder. User data in `<root>/data` is not changed, so runs, approvals and the
owner account survive an upgrade.

The host and the Python inference runtime must be paired. This host requires
wire contract `1.0.0` and workflow step contract `1.1.0` (a compatible `1.x`
runtime). `/v1/health` reports the step contract in
`details.workflow_step_contract_version`. If an older runtime is still running,
`/api/health/ready` reports `runtime` as `degraded` with the version mismatch
and `diagnostics` prints the same detail. Runs also check this contract before
they send a step and fail early with the same mismatch. Upgrade the host and
runtime together, and roll both back together. Do not mix an older runtime with
a newer host.

## Roll back

Linux:

```bash
./install.sh --rollback
```

Windows:

```powershell
powershell -File install.ps1 -Rollback
```

Rollback switches `<root>/current` to the previous version in
`<root>/history` and starts it. User data is unchanged. To go further back, run
rollback again.

## Data and ports

- `--data <root>/data` holds `runs.db`, `app.db`, `host-settings.json`,
  `projects/`, `logs/`, `backups/`, `diagnostics/`, `certs/`, and, when present,
  `auth.log` and `setup-token`.
- Host backups scrub `diagnostic_occurrences` from the copied `runs.db` (and
  vacuum it when the table exists) and exclude `inference.db`, `auth.log`,
  `data/logs/` and `data/diagnostics/`. Project backups omit
  `diagnostic_occurrences`; restoring either backup does not recreate past
  diagnostics or overwrite the live diagnostics table. Normal startup
  initializes the schema and repopulates occurrences.
- The host listens on `127.0.0.1:5180` by default.
- The inference service is a separate process. Point the host at it with
  `STORYFORGE__INFERENCE__BASEADDRESS`, or run it on the default address
  `http://127.0.0.1:8080`.

## Python runtime

The package contains the Python runtime the operator supplied, but not this
project's Python package, `requirements-runtime.txt` or this documentation.
Take them from the repository at the same version. Build the wheel
from a checkout with `python -m build --wheel --outdir dist` (the package name
is `python-inference`, so the file is `python_inference-*.whl`). Install the
pinned set and the wheel into the bundled runtime:

Linux:

```bash
<root>/current/python/bin/python -m pip install --require-hashes \
  -r requirements-runtime.txt
<root>/current/python/bin/python -m pip install python_inference-*.whl
```

Windows:

```powershell
<root>\current\python\python.exe -m pip install --require-hashes `
  -r requirements-runtime.txt
<root>\current\python\python.exe -m pip install python_inference-*.whl
```

Start it with uvicorn (Linux paths shown; on Windows use
`<root>\current\python\python.exe`). To let diagnostics bundles capture runtime
logs, point the optional JSONL sink at the host log directory:

```bash
INFERENCE_LOG_DIR=<root>/data/logs \
  <root>/current/python/bin/python -m uvicorn inference.main:create_app --factory \
  --host 127.0.0.1 --port 8080
```

`INFERENCE_LOG_FILE` selects one explicit JSONL file instead. The sink redacts
and path-scrubs lines, rotates files and keeps 14 days; log-write failures never
fail requests. Diagnostics bundles include the captured runtime log files and
`auth.log` separately from host logs. Without a sink, the operator can still
redirect runtime stdout into a file under `data/logs/`.

Then run `<root>/current/app/StoryForge.App diagnostics` (or the `.exe` on
Windows) to check the version, paths, ports and provider state.

## Network mode and certificates

Network mode uses a local CA and a self-signed leaf certificate. The first
start with `--mode network --create-cert` writes `data/certs/ca.crt`,
`host.pfx` and the PFX password file. A tablet must trust `ca.crt` or show a
certificate warning. The QR pairing link carries the leaf fingerprint.

To use your own PFX, pass `--cert <pfx>` and set the password in a 0600 file
with `--cert-password-file <path>` or in `STORYFORGE_CERT_PASSWORD`. Never put
the password on the command line. On Windows the file depends on the profile
folder ACL. See [Network security mode](security-network-mode.md).

## Test the package

`scripts/smoke-package.sh` and `scripts/smoke-package.ps1` build a real package,
unpack it into a temporary directory, run `diagnostics`, start `web`, and load
the UI index and its main script. They exit non-zero when a step fails.

```bash
scripts/smoke-package.sh --python-runtime /opt/python-3.11
powershell -File scripts/smoke-package.ps1 -PythonRuntime C:\Python311
```

Use `--port` or `-Port` when port 5199 is busy. Add `--keep` or `-Keep` to
keep the built package. The CI job `Package smoke` runs the same test on a
fresh Linux and Windows runner for every pull request.

## Signing

Code signing is an operator step. Sign `app/StoryForge.App` (or `.exe`) and the
archive with the platform tool before distribution. This repository has no
signing key and the packaging scripts do not sign anything.

## Limits

- The package smoke test builds, unpacks and starts a real package with its UI
  on Windows and on Linux CI runners. It does not test a physical clean
  machine, a Windows service, or a certificate in network mode.
- No code signing key is available, so the artifacts are unsigned.
- The Python runtime is not downloaded or built by the scripts. The operator
  supplies a Python 3.11 runtime and installs the inference dependencies.
- The installer starts one host. It does not install a service, a firewall
  rule, or a desktop shortcut.
- `install.sh` needs real symbolic links. On Windows use `install.ps1`, which
  uses a junction.
- Upgrade and rollback are tested with fake packages and the real scripts. The
  smoke test does not upgrade or roll back a real package.
