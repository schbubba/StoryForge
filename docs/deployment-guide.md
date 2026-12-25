# Self-hosted deployment guide

This runbook covers supported local, LAN and remote-runtime deployments. It
collects the repeatable deployment steps and examples that are spread across
the install, security and topology documents.

Status: current commands and configuration checked against the repository on
2026-12-23; Clean-environment walkthrough recorded 2026-12-24. This guide is
for a private network or VPN. Public internet exposure and cloud orchestration
are out of scope.

For reference detail, see:

- [Security overview](security-overview.md) and [SECURITY.md](../SECURITY.md)
  for trust boundaries, disclosure, hardening checklist and residual risks.
- [Deployment topologies](design/deployment-topologies.md) for T1-T5, threat
  model and residual risks.
- [Install, upgrade and roll back](install-and-upgrade.md) for package layout,
  runtime configuration and upgrade commands.
- [Network security mode](security-network-mode.md) for sign-in, TLS, pairing
  and limits.
- [Platform security audit service](design/security-audit.md) for audit
  behavior.
- [Operator guide](operator-guide.md) for day-to-day operations.

## Supported deployments

| Topology | Host | Runtime | Clients | Notes |
|---|---|---|---|---|
| Local desktop (T1) | Same machine, loopback | Same machine, loopback | Local browser | Default install; no TLS or login |
| LAN host (T3) | Server or workstation, Network mode | Loopback or remote (T2) | Browsers, paired tablets/phones | Trusted LAN or VPN only |
| Self-hosted server (T4) | Separate server, Network mode | Loopback or remote (T2) | Browser or native clients | Use an explicit LAN IP, firewall and service supervision |
| Remote runtime (T2/T5) | Local or server host | Separate machine over HTTPS | Host clients | One runtime endpoint per host; needs TLS, auth and shared capability key |

The host serves the built UI itself. Do not put a second web server in front of
the UI files unless you also preserve the host security checks described below.

## Preflight before start or upgrade

`scripts/preflight.py` checks the host bind, data directory, disk space, TLS
files, runtime contract and audit reachability. It prints `PASS`, `WARN` or
`FAIL` lines and never prints tokens, passwords, request bodies or secret
values. Exit code `0` means no failures; exit code `1` means at least one
`FAIL`; usage errors exit with code `2`.

Run from a repository checkout with Python 3.11 or newer:

```bash
python scripts/preflight.py --mode local --data-dir data
python scripts/preflight.py --mode network --host 192.168.1.20 --port 5180 \
  --data-dir data --cert data/certs/host.pfx \
  --cert-password-file data/certs/host.pfx.password \
  --runtime-url https://runtime.example:8443 \
  --audit-url https://host.example:5443/v1/ \
  --ca-file data/certs/ca.crt
```

The script can also be copied next to an installed deployment; it uses only
Python's standard library plus an optional `cryptography` import for PFX and
PEM validation.

Useful options:

- `--mode local|network`, `--host`, `--port`, `--data-dir`.
- `--cert`, `--cert-password-file`, or `--create-cert` when the host will create
  or reuse its local certificate at startup.
- `--runtime-url`; the bearer token, when needed, comes only from
  `STORYFORGE__INFERENCE__BEARERTOKEN`, never from an argument.
- `--audit-url`; if omitted, the script reads `<data-dir>/audit-service.json`
  written by the running host. If no discovery file or URL exists it warns
  unless `--skip-audit` is used.
- `--runtime-tls-cert` and `--runtime-tls-key` to check a runtime PEM key pair.
- `--ca-file` for a private CA used by HTTPS runtime or audit checks.
- `--skip-runtime` and `--skip-audit` for checks made before those services
  start.
- `--min-free-mb` (default 1024) and `--timeout` (default 5 seconds).

`preflight.py` checks that the configured bind port is free, so run it before
start or upgrade. It cannot pass the `bind` check while the host already listens
on that port. The audit check reads the host-owned audit listener, which stops
with the host: use `--skip-audit` for a pre-start pass (warning), or run a full
check while the host is running only when checking a different free port.

The script refuses plain `http` URLs for non-loopback hosts, redirects on
health checks, non-loopback hosts in local mode, inaccessible data directories
and free space below the configured threshold. It warns about Network mode
binding `0.0.0.0` or `::`, looser POSIX permissions, and a host certificate
that expires within 30 days.

## Configuration and data layout

The installed package root normally contains `current/`, `versions/`,
`data/` and `python/`. Keep secrets out of command arguments and the process
list. Use an owner-only environment file for the service manager or the
service account environment.

Host settings:

| Setting | Environment example | Notes |
|---|---|---|
| Runtime base URL | `STORYFORGE__INFERENCE__BASEADDRESS=https://runtime.example:8443` | Remote runtime requires HTTPS with a trusted certificate |
| Runtime inference/step key | `STORYFORGE__INFERENCE__BEARERTOKEN=...` | `inference` scope; used for steps, reads and readiness; cannot call admin routes |
| Runtime admin key | `STORYFORGE__INFERENCE__ADMINBEARERTOKEN=...` | `admin` scope; used for proxied provider, model, connection and diagnostics routes; falls back to the bearer token when unset |
| Remote audit URL (host listener) | `STORYFORGE__AUDIT__REMOTEURL=https://host.example:5443/v1/` | Network mode only; port must differ from the web port; binds the host bind address and reuses the host TLS certificate |
| Host certificate password | `STORYFORGE_CERT_PASSWORD=...` or `--cert-password-file` | Prefer the password file with mode 0600 |
| Host bind/mode | CLI `--mode network --host <ip> --port 5180` | Saved host settings are reused when CLI options are not supplied |
| Rate limits | `STORYFORGE__RATELIMITING__*` | Defaults are 600 ordinary and 60 expensive requests per 60 seconds; see the Network security guide |

Runtime settings:

| Setting | Environment example | Notes |
|---|---|---|
| Bind address and port | `INFERENCE_HOST=127.0.0.1`, `INFERENCE_PORT=8080` | Non-loopback needs auth and TLS |
| State database | `INFERENCE_DATABASE_PATH=/var/lib/storyforge/runtime-data/inference.db` | Back up runtime state separately from host data |
| Runtime authentication | `INFERENCE_AUTH_ENABLED=true`, `INFERENCE_AUTH_BOOTSTRAP_TOKEN=...` | Seed the admin bootstrap token once; create scoped `inference` and `admin` keys through the runtime admin API |
| Runtime TLS | `INFERENCE_TLS_CERTFILE=...`, `INFERENCE_TLS_KEYFILE=...` | Or terminate TLS at a private proxy with `INFERENCE_TRUST_PROXY_TLS=true` |
| Capability public key | `INFERENCE_CAPABILITY_PUBLIC_KEY_FILE=...` | Copy `<host-data>/capabilities/public-keys.json` from the host |
| Audit URL and producer token | `INFERENCE_AUDIT_SERVICE_URL=https://host.example:5443/v1/`, `INFERENCE_AUDIT_SERVICE_TOKEN=...` | Set both or neither; keep the token in the service environment, never in logs |
| Audit TLS CA | `INFERENCE_AUDIT_SERVICE_CA_FILE=/etc/storyforge/host-ca.crt` | Copy of the host `data/certs/ca.crt` or a CA that signed the host certificate; TLS verification stays on and redirects are refused |
| Logs | `INFERENCE_LOG_DIR=/var/lib/storyforge/data/logs` | Logs redact secrets by default |

The host rejects a remote runtime URL that uses plain `http` or an untrusted
certificate at startup. It warns when Network mode binds all interfaces. The
runtime step client refuses automatic HTTP redirects; configure the final HTTPS
URL directly.

## Linux service supervision

Example unit files are in
[`docs/deploy/storyforge-host.service.example`](deploy/storyforge-host.service.example)
and
[`docs/deploy/storyforge-runtime.service.example`](deploy/storyforge-runtime.service.example).
They use an owner-only environment file and a dedicated `storyforge` user.
Install them only after editing paths, user, host address and environment
files:

```bash
sudo cp docs/deploy/storyforge-host.service.example /etc/systemd/system/storyforge-host.service
sudo cp docs/deploy/storyforge-runtime.service.example /etc/systemd/system/storyforge-runtime.service
sudo install -d -m 700 -o storyforge -g storyforge /etc/storyforge /var/lib/storyforge
sudo install -m 600 -o storyforge -g storyforge /dev/null /etc/storyforge/host.env
sudo install -m 600 -o storyforge -g storyforge /dev/null /etc/storyforge/runtime.env
# Edit the two environment files and the unit paths before enabling services.
sudo systemctl daemon-reload
sudo systemctl enable --now storyforge-runtime
sudo systemctl enable --now storyforge-host
systemctl status storyforge-host --no-pager
```

Use `journalctl -u storyforge-host -u storyforge-runtime` to inspect startup
errors. The service account needs write access only to its data directories.
The examples enable `NoNewPrivileges`, a private temp directory, a strict
system protection mode and mode `0077` for created files.

## Windows service supervision

The installer does not register a Windows service or scheduled task. The example
[`docs/deploy/windows-host-task.ps1.example`](deploy/windows-host-task.ps1.example)
registers a startup Scheduled Task for the host under a service account, using
an explicit data directory. Copy it outside the package, edit paths and the
host address, run it from an elevated PowerShell prompt, and inspect the task
history after the first start. The task example grants the service account write
access to the data/log directories and launches
[`docs/deploy/windows-host-start.ps1.example`](deploy/windows-host-start.ps1.example),
which loads a protected `host.env` file before starting the host. Copy and edit
that wrapper, create `host.env` with owner/service-account-only ACLs, and do not
put secrets in task arguments. Use the same pattern for the Python runtime, or
run the runtime under a separate service wrapper that keeps its environment
file private.

## Firewall and bind rules

- Use an explicit LAN or private-network address when possible.
- Open only the host port to client addresses, and the runtime port only to the
  host address.
- Do not forward a router port or publish the host on the public internet.
- On Linux, add an `nftables`/`ufw` rule limited to the trusted subnet. On
  Windows, use `New-NetFirewallRule` with `-RemoteAddress` set to the trusted
  subnet.
- Keep `0.0.0.0`/`::` only for a host where every network on every interface is
  trusted; the host prints a warning for this configuration.

## HTTPS reverse proxy example

The host checks `Host` and `Origin` and does not trust spoofable
`X-Forwarded-*` headers. A reverse proxy must forward HTTPS to the host and
preserve the browser authority. The public hostname must be the host machine
name or bind address, and the public port must match the host bind port.
For a reverse proxy on port 443, bind the proxy to the explicit LAN address on
port 443 and the host to loopback port 443 with the same machine hostname; the
example below uses port 5180 so no privileged port is needed. The example proxy
binds `192.168.1.20:5180` while the host binds `127.0.0.1:5180`; replace
`192.168.1.20` with the host's LAN address. Do not use a wildcard
`listen 5180 ssl;` in nginx: it collides with the host loopback bind on the
same port.

See
[`docs/deploy/nginx.storyforge.conf.example`](deploy/nginx.storyforge.conf.example).
It terminates TLS 1.2/1.3, verifies the host certificate against the StoryForge
CA, preserves the `Host` header, and does not add forwarded headers. Replace
`storyforge.internal` with the host's actual machine hostname and
`192.168.1.20` with the host's LAN address (the hostname must match a host
certificate SAN and the host's allowed host list). `proxy_ssl_name` is
`127.0.0.1` in the example because the host is bound to loopback with its local
certificate, which includes the loopback IP; if you use a certificate named for
the machine hostname, set `proxy_ssl_name` to that name as well. Keep the host
in Network mode; local mode is loopback-only and has no login or TLS.

Rate limits key on the authenticated principal when signed in, and on the
accepted socket address otherwise. Behind nginx, anonymous requests and login or
pairing failures arrive from `127.0.0.1`, so all clients share one anonymous
bucket and one login/pairing failure key; one client's failed logins can lock
out others through the proxy. Use direct HTTPS host access for multiple users,
or accept and document this shared limit. Forwarded-header trust is not
supported in v1; do not add `X-Forwarded-For` handling as a workaround.

## Remote runtime

The host calls one configured runtime endpoint. For a remote runtime:

1. On the runtime machine, set `INFERENCE_HOST`, `INFERENCE_PORT`,
   `INFERENCE_DATABASE_PATH`, `INFERENCE_AUTH_ENABLED=true`, TLS files and the
   capability public key file from the host.
2. Create two scoped runtime keys through the runtime admin API: an `inference`
   key for steps and reads, and an `admin` key for provider, model and
   connection administration. The host rejects an inference key on admin
   routes with 403.
3. On the host, set `STORYFORGE__INFERENCE__BASEADDRESS` to the final HTTPS URL,
   set `STORYFORGE__INFERENCE__BEARERTOKEN` to the inference key, and set
   `STORYFORGE__INFERENCE__ADMINBEARERTOKEN` to the admin key. Keep both keys in
   the host environment. If you are upgrading from a single admin key, add
   `ADMINBEARERTOKEN` first, then replace `BEARERTOKEN` with the narrower
   inference key and restart.
4. For runtime audit delivery, configure the host's authenticated audit TLS
   listener with `STORYFORGE__AUDIT__REMOTEURL=https://<host-name>:<audit-port>/v1/`
   on a Network mode host. The port must differ from the web port and the list
   address must be reachable from the runtime (the listener binds the same
   address as the host web listener). The listener reuses the host TLS
   certificate, requires `data/audit-runtime-token.json` and accepts only the
   configured Host. On the runtime set `INFERENCE_AUDIT_SERVICE_URL`,
   `INFERENCE_AUDIT_SERVICE_TOKEN` and `INFERENCE_AUDIT_SERVICE_CA_FILE` (a copy
   of the host `data/certs/ca.crt`). Without the remote URL, keep runtime audit
   unconfigured and accept that remote runtime admin changes are not delivered
   to the host audit store. The audit listener is still in the host process; a
   separate process or OS account remains a deferred hardening step.
5. Open only the runtime port to the host and the host audit port to the
   runtime host in the firewall. Do not expose the runtime or audit port
   directly to clients.
6. Check runtime readiness and contract:

   ```bash
   python scripts/preflight.py --mode network --host 192.168.1.20 --data-dir data \
     --cert data/certs/host.pfx --runtime-url https://runtime.example:8443 \
     --audit-url https://host.example:5443/v1/ \
     --runtime-tls-cert /etc/storyforge/runtime.crt \
     --runtime-tls-key /etc/storyforge/runtime.key
   ```
   On the runtime side, preflight can check its PEM key pair with
   `--runtime-tls-cert` and `--runtime-tls-key`; it reads the bearer token only
   from the environment and never prints it. The repeatable host/runtime
   acceptance test is
   `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj -c Release --filter FullyQualifiedName~RemoteRuntimeAcceptanceTests`.
   It uses an in-process HTTPS fake runtime and checks the HTTPS runtime and
   audit boundary, separate inference/admin keys, contract readiness, one signed
   step with host-issued capability verification and delegated audit metadata.
   It is not a full packaged Python-runtime deployment test.
   `python scripts/deployment_acceptance.py` checks preflight, synthetic
   certificate rotation and the service/proxy examples.

The runtime reports `/v1/health` with the wire contract version, catalog hash
and workflow step contract version. The host refuses an incompatible contract
at startup and preflight fails the check. Runtime admin audit events record
the runtime service principal and, when the host proxies the action, the
delegated human, agent or service subject. Never copy
`audit-runtime-token.json` to logs or clients.

## Backup and upgrade hooks

Before an upgrade or certificate change:

1. Run the preflight checks for the current deployment and record the output.
2. Back up the installation with the encrypted full-instance backup
   (`StoryForge.App backup create`) or back up host data (`<data>`), runtime
   state under `INFERENCE_DATABASE_PATH`, the vault and artifact root
   separately, and keep backups off the machine where possible. Use the
   passphrase-protected vault export for moves between OS users/machines. Project
   backups and partial host backups are not full-instance backups; see
   [Full-instance backup and restore](install-and-upgrade.md#full-instance-backup-and-restore).
3. Install the new package with the existing installer `--no-start` or
   `-NoStart` option, or the documented package upgrade flow, then restart the
   host and runtime through the service manager.
4. Run preflight and `/api/health/ready` (authenticated) or the public
   readiness summary, then run one test workflow step and check the run record.
5. Keep the previous package version available for the documented rollback
   command. Check that the data directory and legacy workflow packages are
   unchanged after rollback.

The service manager restarts failed processes, but it does not replace backups
or upgrade validation.

## Certificate rotation and re-pairing

Use this procedure for the host certificate or a reverse-proxy certificate:

1. Generate or import the replacement certificate for the host with **Settings
   > TLS** (requires `admin` scope), or stop the host and replace
   `<data>/certs/host.pfx` plus its owner-only password file. Setting a new
   certificate records `restartRequired`; restart the host to activate it.
2. Run `python scripts/preflight.py --mode network ... --cert ...` and confirm
   the certificate parses and is not expired. On Windows and Linux, confirm the
   host prints the new leaf SHA-256 fingerprint.
3. Compare the new fingerprint with the old value. Paired native devices pin the
   leaf fingerprint, so they must be paired again: open **Settings > Device
   access**, create a new one-time code or QR link, scan/confirm the new
   fingerprint on the device, and verify old pairings are no longer used.
4. Desktop browsers must trust the new CA/leaf certificate. A reverse proxy
   certificate change is separate from the host certificate change; update the
   proxy chain and trust bundle, then reload the proxy.
5. Verify a fresh login, a paired device connection and one protected API call
   work with the new fingerprint. Keep the old certificate until the rollback
   window closes.

The native client shows a certificate mismatch with recovery guidance and
refuses the connection until the operator pairs again. Do not disable
certificate validation as a workaround. The automated acceptance script checks
a synthetic PFX fingerprint replacement only; a real device re-pairing still
needs the manual steps above on physical or virtual clients.

## Clean-environment walkthrough

Use the following checklist on a fresh test machine or VM. No full fresh-machine
run of this checklist is recorded in the repository yet; a partial acceptance
record from 2026-12-24 is below. Record the result when you perform the full
checklist:

- [ ] Build/copy the package and install it with `--no-start`/`-NoStart`; the
      package includes the host, UI, workflows and Python runtime.
- [ ] Install the pinned Python dependencies and the matching
      `python_inference` wheel into the bundled runtime.
- [ ] Start the runtime under its service manager and confirm `/v1/health`
      reports contract `1.0.0`, a catalog hash and step contract `1.1.0` or
      compatible `1.x`.
- [ ] Complete first-run local setup, then switch the host to Network mode with
      a certificate and explicit LAN address.
- [ ] Run `scripts/preflight.py` with the data directory, certificate, runtime
      URL and audit URL; resolve every `FAIL`.
- [ ] Open the UI over HTTPS, sign in, create a project, validate a package,
      run one step or draft test, and open the run record.
- [ ] Pair a test device, revoke it, rotate the host certificate, and confirm
      re-pairing is required.
- [ ] Back up host and runtime state, stop the host, restore in a clean path,
      restart and verify data, audit integrity and one run.
- [ ] Run the deployment acceptance script from the repository:

  ```bash
  python scripts/deployment_acceptance.py
  # Optional package smoke on a machine with the built UI and runtime Python:
  python scripts/deployment_acceptance.py --package-smoke --python-runtime /opt/python-3.11
  ```

Record the machine, OS, commit, command output and any known limits in the pull
request or a dated report. The deployment acceptance script runs synthetic
preflight, certificate-rotation and reverse-proxy configuration checks; the
optional package smoke runs the existing clean-package smoke script.

### Acceptance record: 2026-12-24 (partial)

Run on a Windows workstation (`win32`) in an isolated temporary root, not on a
fresh machine or VM. Commit `ddc7fc8`; package version `1.0.0-manual` marked
`status: unsigned-local-build` in `SIGNING.txt`.

Observed:

- Built the UI (`npm ci`, `npm run build`), wheel and package stage with
  `scripts/package.ps1`; installed with `scripts/install.ps1 -NoStart` into a new
  root and got `current -> versions/1.0.0-manual`. Installed
  `requirements-runtime.txt` with `--break-system-packages` because the bundled
  `uv`-managed Python carried an externally managed marker, then installed the
  `python_inference` wheel.
- Started the installed runtime on `127.0.0.1:18080` and host on
  `127.0.0.1:15180` with a loopback OpenAI-compatible stub provider on
  `127.0.0.1:18081`. `/v1/health` reported healthy, contract `1.0.0`,
  catalog hash `dc135408472d330eb3ebd27748a391f8083d5139007519ff954695740d5df878`
  and step contract `1.1.0`. The stub is not a live provider.
- Completed first-run owner setup, created `Manual Acceptance Project`
  (`project_72b69e1b2cb14f009dc9cf51f02bbcc2`), validated all 5 shipped packages
  with `StoryForge.App workflow validate` (exit 0), and ran
  `statement-of-work@1.0.0` from the UI as
  `run_20261224T003046Z_3350a4c368bb40` (succeeded). Artifact
  `statement-of-work:draft@1` version 1 has content hash `fd2e04a558a7` and 70
  bytes; the artifact view rendered it.
- Switched the host to Network mode on loopback `127.0.0.1:15182` with
  `--create-cert`; the host printed fingerprint `7c12f7e5...984a1`,
  `/api/health/ready/summary` returned `{"status":"ready"}`, and the HTTPS root
  returned 200 with the local CA. Owner login over HTTPS worked. Created a
  pairing code; the pairing page showed the fingerprint and `read, run` scopes;
  pairing produced a paired-device session that `/api/auth/me` reported as
  `human` with `read, run` scopes, and it could read `/api/projects` (200). The
  device appeared in `/api/auth/devices`; deleting it returned 204 and that
  session then got 401 on `/api/projects` and `/api/auth/me`. Imported a
  replacement certificate with `/api/settings/tls/import`; the response showed
  fingerprint `9abba746...8396` and `restartRequired: true`. Stopped the host,
  ran `preflight.py --mode network` with the data directory, new PFX, runtime
  URL and `--skip-audit` (4 passed, 2 warnings, 0 failed; certificate expires
  within 30 days and audit check skipped before start), and restarted the host.
  The printed and served fingerprint matched the new value. A fresh pairing code
  used with the old fingerprint returned 400 `does not match`; the same code with
  the new fingerprint returned 200, and a new pairing succeeded. With the host
  running, a full network preflight on a free candidate port returned 5 passed,
  1 warning, 0 failed, with audit healthy.
- `StoryForge.App audit verify` before backup: valid, 9 events. Encrypted
  full-instance backup created with `--passphrase-file`:
  `full-20261224T005723465Z-469fb83b`, 66944 bytes, `encrypted: true`. Restored
  into a new empty directory: 27 files, `auditChainValid: true`, 9 events;
  `audit verify` passed; `workflow runs` and `workflow artifacts` showed the
  succeeded run and artifact. Started the restored host on `127.0.0.1:15181`
  with the runtime URL: `/api/health/ready` was `ready`, `/api/projects` and
  `/api/runs` returned the restored project and run, and `preflight.py --mode
  local` reported 6 passed, 0 failed.
- `scripts/deployment_acceptance.py`: 6 passed, 0 failed (preflight, secret
  handling, network PFX, certificate rotation, reverse proxy and service
  examples).
- Package archive finding: `package.ps1` failed once inside its own
  `Compress-Archive` on a copied Tcl data file (`tcl8.6\tzdata\Atlantic\Bermuda`)
  that was briefly locked. The staged folder was complete; a manual
  `Compress-Archive` from it produced the archive. A later change adds a
  bounded three-attempt retry around that step in `package.ps1`; if all attempts
  fail, rerun packaging or archive the completed staged folder. See the
  packaging note in
  [Install, upgrade and roll back](install-and-upgrade.md#limits).

Still open or not covered by this run:

- No fresh physical machine or VM. No explicit LAN address or firewall rule;
  Network mode was exercised on loopback and the HTTPS UI sign-in in Edge was
  not done because the test certificate was not trusted in the isolated
  browser profile (HTTPS login, pairing pages and protected APIs were checked
  with a CA-verified client).
- No physical Android/iOS device or native pinned-TLS client; physical device
  verification is in the [external-dependency backlog](backlog/README.md).
  Pairing, revocation, certificate change and old-fingerprint rejection were
  checked with HTTPS API calls and the pairing pages. The replacement test
  certificate had a blank subject and an IP SAN, and had 29 days remaining.
- No live model provider; workflow execution used the loopback stub. The
  artifact was opened in local mode before Network mode, not over HTTPS in Edge.
- Two-version package upgrade/rollback:
  `scripts/upgrade-rollback.ps1 -PythonRuntime <installed bundled Python> -Port
  15209` exited 0. It built packages A and B, installed A, seeded organization,
  role, project, run, draft, operations and connection data, upgraded to B with
  the legacy workflow preserved, verified the data, kept B usable after failed
  installs, rolled back to A and verified the data again, and reported the
  incompatible step-contract runtime as degraded with a clear detail. The script
  uses a loopback runtime stub, not a live provider or a fresh machine.
- The remaining clean-environment, owner/legal, production-signing and handover
  ownership items are in the [external-dependency backlog](backlog/README.md);
  this partial run does not complete them.
