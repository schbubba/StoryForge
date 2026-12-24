# Deployment topologies

Status: current state checked against the code on 2026-12-20; this document
records what is supported today and what is planned. It answers issue #759.

Related documents: [target architecture](architecture.md),
[Network security mode](../security-network-mode.md),
[install and upgrade](../install-and-upgrade.md),
[Python inference service](../inference-service.md),
[Platform security audit service](security-audit.md) and
[MCP server](mcp-server.md).

The words in this document have these meanings:

- **Host**: the .NET process (`StoryForge.App`) that owns state, files, the API
  and the UI.
- **Runtime**: the Python service (FastAPI) that runs model inference, media
  engines and workflow step handlers.
- **Client**: a desktop browser, the Capacitor native shell or the MCP gateway.
  The CLI accesses the local data directory directly and is not a host API
  client.
- **Topology**: the placement of the host, the runtime and the clients on
  machines and networks.

## 1. Current deployment assumptions and endpoints

| Area | Current assumption | Hardcoded or default value | Where it lives | Status |
|---|---|---|---|---|
| Runtime address | Host calls one Python service over HTTP | `http://127.0.0.1:8080` | `appsettings.json`, `WebCommandOptions.InferenceBaseAddress`, `InferenceServiceOptions.BaseAddress` | Configurable and validated at startup |
| Runtime authentication | Runtime may be anonymous on loopback | `BearerToken` and `AdminBearerToken` unset | `StoryForge:Inference:BearerToken` / `AdminBearerToken` or `STORYFORGE__INFERENCE__BEARERTOKEN` / `STORYFORGE__INFERENCE__ADMINBEARERTOKEN` | Configurable; inference/step calls use the inference key; admin routes use the admin key with fallback to the bearer token |
| Runtime timeouts | One request timeout and one stream idle timeout | `RequestTimeout` 10 minutes, `StreamIdleTimeout` 5 minutes, `MaxResponseBodyBytes` 64 MiB | `StoryForge:Inference:*` | Configurable |
| Host bind address | Local desktop on loopback | `127.0.0.1:5180`, mode `local` | `WebCommandOptions`, `data/host-settings.json` | Configurable (`--host`, `--port`, `--mode`, Settings) |
| Host security mode | Local owner only | `local` (loopback, no login, no TLS) | `WebCommandOptions.Mode` | Configurable; `network` adds TLS, login and pairing |
| Host certificate | Created or supplied for Network mode | `data/certs/host.pfx` with local CA | `--create-cert`, `--cert`, `/api/settings/tls/*` | Configurable |
| Runtime bind address | Loopback sidecar | `INFERENCE_HOST=127.0.0.1`, `INFERENCE_PORT=8080` | Python environment only | Configurable; non-loopback needs auth and TLS |
| Runtime TLS | TLS off on loopback | `INFERENCE_TLS_CERTFILE` / `INFERENCE_TLS_KEYFILE` unset | Python environment | Configurable; or `INFERENCE_TRUST_PROXY_TLS=true` behind a TLS proxy |
| Audit service | Host runs the audit listener in process, loopback only by default | loopback random port, `data/audit-service.json`; optional `StoryForge:Audit:RemoteUrl` HTTPS listener | Host startup and `STORYFORGE__AUDIT__REMOTEURL` | Optional authenticated TLS listener in Network mode for remote runtimes; separate process is still deferred (R7 in §6.2) |
| MCP bridge | Host starts the loopback adapter bridge | random loopback port | Host startup | Loopback only |
| Python runtime location | Operator starts the runtime next to the host | `python/` folder in the package, `STORYFORGE__PYTHON` for the bridge | Installer and operator | Separate process; the host does not start the main runtime |
| UI origin | UI served by the host on the same origin | host origin | Host static file hosting | No separate web server; no CORS |
| Native client host | One saved host URL and pin | Legacy compatibility keys `storivara.host`, `storivara.hostFingerprint` in local storage | `ui/src/lib/host.ts` | Single host per app install; no host list; keys retained for compatibility |
| Native client pairing | Manual URL, one-time code or QR link | HTTPS with leaf fingerprint pin | Connect shell | Supported |
| CLI host | Local data directory commands; no remote host URL option | `--data <dir>` | `StoryForge.App` commands | Local only today |
| MCP gateway | Calls a host URL from the environment | `STORYFORGE_MCP_HOST_URL`, default `http://127.0.0.1:5180` | `inference.mcp` | Remote HTTPS supported with CA bundle and token |

The host does not start the Python runtime as a child process. The runtime is a
separate service, started by the installer or the operator. The host runs its
audit listener in process. In Network mode the host also starts one optional
loopback MCP adapter bridge process, which stays alive for the host lifetime.
The target architecture in [architecture.md](architecture.md) describes a
future child process for the runtime; that is not the current behavior.

## 2. Supported topologies

| # | Topology | Host | Runtime | Clients | Release status |
|---|---|---|---|---|---|
| T1 | Local desktop | Same machine, loopback | Same machine, loopback | Desktop browser on the same machine | Supported; default install |
| T2 | Remote Python services | Local machine or server | Another machine over HTTPS | Clients of the host | Configuration supported; deployment steps documented |
| T3 | Local host with remote clients | User's machine, Network mode | Loopback on the host machine, or a remote runtime (T2) | Browser on the LAN, paired tablet or phone | Supported on a trusted LAN or private network |
| T4 | Remote StoryForge host | Server or another machine, Network mode | Loopback on the host machine, or a remote runtime (T2) | Browser or native clients | Supported on a trusted network |
| T5 | Distributed deployment | One machine, Network mode | One or more separate machines over HTTPS | Clients connect to the host only | Configuration supported; one runtime endpoint per host today |
| Dev | Development | Loopback | Mock script or local runtime | Vite dev server with `/api` proxy | Supported |

### T1. Local desktop (default)

```text
Desktop browser -> http://127.0.0.1:<port> -> Host
Host -> http://127.0.0.1:<python-port> -> Runtime
```

- Both processes bind loopback only.
- Security mode is `local`. No login, no certificate.
- Host `Host` and `Origin` checks protect the browser boundary.
- The runtime may run without authentication because it is loopback only.
- The host serves the built UI itself. No separate web server is needed.
- The installer starts the host; the runtime is a separate process on the same
  machine.

This is the normal install. It needs no certificate and no account.

### T2. Remote Python services

```text
Host -> https://<runtime-host>:<port> -> Runtime
```

- The runtime runs on another machine.
- The host points to it with `StoryForge:Inference:BaseAddress` (for example
  `https://runtime.example:8443`) and `StoryForge:Inference:BearerToken`.
- Plaintext `http` to a non-loopback host is refused at host startup.
- The runtime must set `INFERENCE_AUTH_ENABLED=true` and serve TLS directly
  with `INFERENCE_TLS_CERTFILE` and `INFERENCE_TLS_KEYFILE`, or sit behind a
  TLS-terminating proxy with `INFERENCE_TRUST_PROXY_TLS=true`.
- Create two scoped runtime keys for the host: an `inference` key for steps and
  reads (`StoryForge:Inference:BearerToken`) and an `admin` key for proxied
  runtime administration (`StoryForge:Inference:AdminBearerToken`). The admin
  setting falls back to the bearer token for older single-key deployments
  (§3.4).
- The host trusts the runtime certificate through the operating system trust
  store. A private CA must be trusted by the host machine.
- The host still runs its own API, state and UI locally or wherever it runs.
- The runtime needs its own `inference.db`, artifact root and vault. Project
  state stays on the host.
- The workflow step capability public key must be shared: the host writes
  `<data>/capabilities/public-keys.json`; copy it to the runtime machine and set
  `INFERENCE_CAPABILITY_PUBLIC_KEY_FILE` to that path. The two processes must
  agree on the key.
- A remote runtime with host audit delivery needs the host's authenticated TLS
  listener (`STORYFORGE__AUDIT__REMOTEURL`) and the runtime settings
  `INFERENCE_AUDIT_SERVICE_URL`, `INFERENCE_AUDIT_SERVICE_TOKEN` and
  `INFERENCE_AUDIT_SERVICE_CA_FILE`. Without the remote URL, keep runtime audit
  unset because the default listener is loopback-only (§3.4, risk R7).

### T3. Local host with remote clients

```text
Capacitor app or LAN browser -> https://<host>:<port> -> Host
Host -> loopback or HTTPS -> Runtime
```

- Security mode is `network`.
- The host binds an explicit LAN or private-network address with TLS.
- The owner enables Network mode and pairs each device.
- A device gets a QR link with the leaf certificate fingerprint, pins the
  certificate and gets its own 30-day session.
- The runtime can stay on loopback on the host machine, or be remote as in T2.
- The host is the only listening service clients reach.
- Binding `0.0.0.0` or `::` is accepted in Network mode and listens on every
  interface. Use it only when every network on that machine is trusted. Prefer
  one explicit LAN or private-network address.

### T4. Remote StoryForge host

```text
Browser / native app / MCP -> HTTPS -> Host
Host -> loopback or HTTPS -> Runtime
```

- The host runs on a server or another machine in Network mode.
- Same host, API and UI as T3. There is no desktop shell requirement.
- The host terminates TLS. It does not read `X-Forwarded-*` headers in v1. A
  reverse proxy must forward HTTPS to the host, not plain HTTP.
- Backups, service supervision, firewall rules and certificate renewal are the
  operator's responsibility.
- A native client treats this host like any other host URL. No dedicated cloud
  service or vendor account is needed.
- Public internet exposure is out of scope for this release. Use a private
  network or VPN, or a firewall that limits source addresses.

### T5. Distributed deployment

```text
Clients -> HTTPS -> Host -> HTTPS -> Runtime A (inference and workflow steps)
                              -> audit service (planned separate process)
```

- Host and runtime run on separate machines, with clients connecting only to
  the host.
- One runtime endpoint serves inference, media and workflow steps today. The
  host cannot route different step types to different Python instances yet.
- Multiple runtime instances or per-role endpoints would need a service-role
  configuration and a health-aware selector. That is follow-up work; see §9
  follow-up 4.

### Development

```text
Vite dev server -> proxy /api -> Host -> loopback -> fake or real Runtime
```

- Vite runs on another port and proxies `/api` to keep calls same-origin.
- The host sends no CORS headers.
- The fake runtime (`scripts/serve_mock_inference.py`) needs no provider key.

## 3. Host to Python service configuration

### 3.1 Source and precedence

The host reads configuration from its own application directory, not the
working directory, so a workflow package cannot redirect the runtime endpoint.
Precedence, highest first:

1. Environment variables (`STORYFORGE__INFERENCE__BASEADDRESS`, and so on).
2. `appsettings.json` in the host application directory.
3. Built-in defaults.

There is no `web --inference` command-line flag. The `web` command binds
`StoryForge:Inference` into `WebCommandOptions` at startup. The `workflow`
commands bind the same section.

The inference endpoint is not stored in `data/host-settings.json` or `app.db`.
The Settings page shows host bind, port, mode and limits only. Changing the
runtime endpoint is a configuration-file or environment change followed by a
host restart.

### 3.2 Settings

| Setting | Default | Rule |
|---|---|---|
| `BaseAddress` | `http://127.0.0.1:8080` | Absolute `http` or `https` URI. Plain `http` is accepted only for a loopback host. Rejected at startup otherwise. |
| `BearerToken` | unset | Inference/step bearer token sent for steps, reads, readiness and other inference calls. Rejected at startup if it contains whitespace or control characters. Never logged. |
| `AdminBearerToken` | unset | Admin bearer token sent only for proxied runtime admin calls (provider settings, model lifecycle, connection verification, diagnostics). Falls back to `BearerToken` when unset. Rejected at startup if it contains whitespace or control characters. Never logged. |
| `RequestTimeout` | `00:10:00` | Positive or infinite. Upper bound for a non-streaming call, including the response body. Also the per-step timeout the `web` host uses. |
| `StreamIdleTimeout` | `00:05:00` | Positive or infinite. Longest wait for the next stream event. |
| `MaxResponseBodyBytes` | `67108864` (64 MiB) | Positive. Bound on a response body read. |

Validation runs at startup (`InferenceServiceOptions.Validate()`), so a bad
address or token fails before the first request. A failure exits with code 3.

### 3.3 Service roles and endpoint count

The Python service is one process that serves both inference and the workflow
step runtime. `/v1/inference`, `/v1/media/generate`, `/v1/workflow/steps/execute`
and `/v1/admin/*` share one listener, one key store and one database. Therefore
one validated endpoint covers both roles.

If the service is split later into separate inference and workflow-runtime
services, add separate validated endpoint settings (for example
`StoryForge:Inference:WorkflowRuntimeBaseAddress`), each with its own token,
timeout and readiness check. Do not overload one endpoint with two roles in
code before the service split exists.

### 3.4 Authentication and credentials

- A remote runtime needs `INFERENCE_AUTH_ENABLED=true`. Startup is refused for
  a non-loopback bind without authentication and TLS.
- The host uses `StoryForge:Inference:BearerToken` as the least-privilege
  inference/step key. It sends that key for step execution, upload staging,
  artifact reads, readiness and other read/inference calls.
- The host uses `StoryForge:Inference:AdminBearerToken` as the admin key. It
  sends that key only for provider settings, model load/unload, connection
  credential and verification routes and diagnostics. When the admin variable
  is unset, the host falls back to `BearerToken` for compatibility with
  earlier single-key deployments. Set both to separate privileges.
- The runtime enforces key scopes: an `inference` key gets HTTP 403 on
  `/v1/admin/*`; an `admin` key includes `read`, `inference` and `admin`.
  Missing, unknown and revoked keys return the same `401`. The host does not
  create or store runtime keys. The operator creates scoped keys in the runtime
  and supplies them to the host.
- When the host proxies runtime admin actions it sends advisory delegated
  actor metadata from the authenticated host request. The runtime audit event
  keeps the runtime service principal as actor and records the human, agent or
  service subject in `delegation`. The metadata is advisory and does not
  replace the admin key.
- Runtime audit delivery uses the host's optional authenticated HTTPS listener:
  set `StoryForge:Audit:RemoteUrl` (or `STORYFORGE__AUDIT__REMOTEURL`) in
  Network mode on a port different from the host web port. It binds the host
  bind address, reuses the host TLS certificate, requires the runtime producer
  token and accepts only the configured Host header. On the runtime set
  `INFERENCE_AUDIT_SERVICE_URL`, `INFERENCE_AUDIT_SERVICE_TOKEN` and
  `INFERENCE_AUDIT_SERVICE_CA_FILE`. TLS verification stays on and HTTP
  redirects are refused. Without this URL, the loopback listener remains the
  only audit endpoint and remote runtime admin changes are not delivered.
- The token comes from the environment or an owner-only host configuration
  file. Do not put it in a committed `appsettings.json`, a workflow package, a
  URL, a query string, a log line or a diagnostics bundle.
- Rotation: create a new runtime key through the runtime admin API, put it in
  the host configuration, restart the host, then revoke the old key. The
  runtime supports more than one active key during the overlap.
- Provider and user connection secrets stay in the runtime vault, never on the
  host. The host forwards a write-only credential update in memory.

### 3.5 TLS and trust

- A remote runtime must use `https`. The `.NET` client verifies the server
  certificate with the operating system trust store and the hostname.
- Use a certificate with the runtime's DNS name in the subject or SAN. A
  private CA certificate must be installed in the host machine's trust store.
- Do not turn off certificate validation to make a self-signed setup work. Use
  the host's local CA trust or a proper CA.
- If a TLS proxy fronts the runtime, set `INFERENCE_TRUST_PROXY_TLS=true` and
  keep `--forwarded-allow-ips` unset so a client cannot claim a loopback peer.
- Runtime HTTP clients refuse automatic redirects, so a redirect cannot re-send
  the bearer token or prompt body to another origin. The remote audit listener
  also checks Host and Origin, and the runtime audit emitter verifies TLS with
  the configured CA and refuses redirects.
- `GET /v1/health` on the runtime stays public while authentication is on, so
  a monitor can check liveness. While authentication is off, a runtime probe
  from a non-loopback client is refused.

### 3.6 Health, readiness and compatibility

- `GET /api/health` is host liveness only. It does not touch the runtime.
- `GET /api/health/ready` checks the host, database, catalogs and the runtime.
  The runtime probe has a 2-second timeout and reports `degraded` when it fails.
- `GET /api/health/ready/summary` returns only the status, cached for five
  seconds. It is the public readiness summary for connect and login screens.
- The host requires wire contract `1.0.0` and workflow step contract `1.1.0`
  (compatible `1.x`). `/v1/health` reports the step contract in
  `details.workflow_step_contract_version`. A mismatch shows `runtime` as
  `degraded` in readiness and in `diagnostics`, and a run fails early before it
  sends a step.
- `diagnostics` prints the configured runtime address and health without
  secrets.

### 3.7 Timeouts, failure behavior and reconnection

- The host has no automatic retry for a failed step call and no silent
  provider fallback. Retrying or degrading is a visible orchestration decision.
- For a workflow step, a runtime timeout or an unreachable runtime fails the
  step and the run with a retryable diagnostic (`host.runtime-timeout` or
  `host.runtime-unreachable`). No partial step result is written. A user
  retries the step or the run.
- For a synchronous runtime-backed host route (QA judgment, revision, provider
  settings, connection verification, MCP), a timeout returns `504` and a
  runtime or provider failure returns `502` or `503`. A failed run after it
  starts is a successful API response with `status: "failed"` and its error.
- A runtime outage does not corrupt project state. Runs and step attempts stay
  in the durable store. The once-a-minute sweep resumes queued or interrupted
  runs; it does not retry a run that was marked failed. That run needs an
  explicit retry.
- Each run holds a 5-minute lease, renewed once a minute, so a second host does
  not run the same run. An expired lease is taken over by the sweep.
- The host opens a new HTTP connection as needed; there is no long-lived
  session to rebuild. A restarted runtime is picked up on the next request.
- Readiness and diagnostics are the way to see an unreachable runtime. The UI
  shows the degraded state from the readiness summary.

### 3.8 Service discovery and endpoint changes

- The endpoint is static configuration per host install. There is no dynamic
  service discovery, DNS-SD, registry or automatic peer discovery.
- An endpoint change needs a host restart. Keep the old endpoint reachable
  during a staged move: start the new runtime, update the host configuration,
  restart the host, verify readiness and one test step, then stop the old
  runtime.
- The runtime's own state (`inference.db`, vault, artifact root) must move with
  it or be shared by the operator. Step artifacts are written to the runtime
  artifact root and referenced by the host; a remote runtime needs its own
  storage and backup plan.

## 4. Native and browser clients

### 4.1 Shared client contract

The desktop browser, the Capacitor shell and the MCP gateway are clients of
the same host API. The CLI is local only: it reads and writes the data directory
directly (`--data <dir>`) and does not call a remote host API. The native app
does not run or embed the .NET host or the Python runtime. It only loads the
host UI and calls host routes. There is no separate native backend.

The locally served web UI continues to work for a local install without a
separate server.

### 4.2 Configuring a host address

- On first start, the native shell shows a connect screen. The user enters a
  host URL (`http://127.0.0.1:5180` for a local loopback host, or
  `https://<host>:<port>` for a remote or Network-mode host), scans a pairing
  QR code, or enters a one-time pairing code.
- A manual HTTPS URL probes the host, shows the observed leaf certificate
  SHA-256 fingerprint, and requires the user to confirm it against the
  fingerprint shown in the host's Settings page before the app pins it.
- A host may be a user's PC, a dedicated server or another machine running the
  host. No dedicated cloud server or vendor-hosted endpoint is assumed.

### 4.3 Storage and host selection

- Today the native shell stores one host per app install under the legacy
  compatibility keys `storivara.host` (origin) and `storivara.hostFingerprint`
  in local storage. The key names are retained unchanged and are not product
  branding. See the canonical
  [legacy identifier list](legacy-brand-identifiers.json). When the app starts, it resumes this host and checks `/api/info`
  with the pin.
- A failed resume clears the saved host and pin and returns to the connect
  screen with guidance. The user then enters or scans a host again.
- Multiple saved hosts and switching between them are not implemented. The
  design decision: keep one active host for the initial release, because the
  UI has one same-origin API and one session. A follow-up can add a host list
  with an explicit "forget host" action, storing per-host URL, pin and label,
  and clearing cookies on switch. Do not silently reuse a pin across origins.
- The CLI is local only today (`--data <dir>`). A remote CLI host URL and token
  option is follow-up work.
- The MCP gateway already accepts a host URL through `STORYFORGE_MCP_HOST_URL`,
  with `STORYFORGE_MCP_CA_BUNDLE` and `STORYFORGE_MCP_TOKEN` for remote HTTPS.

### 4.4 Pairing, authentication and TLS pinning

- Network mode requires an owner account and TLS.
- The owner creates a pairing code with chosen scopes. The QR link carries the
  leaf certificate fingerprint.
- The native app pins the confirmed leaf SHA-256 fingerprint for the WebView
  navigation and native `CapacitorHttp` requests. A mismatched certificate
  stops the request and shows recovery guidance.
- A paired device gets a 30-day session. The default scopes are `read` and
  `run`. `approve` or `admin` requires the owner to grant them on purpose.
- Certificate rotation invalidates the pin. The owner creates a new pairing
  code and the device pairs again. Plan rotation outside active work.
- Desktop browsers trust the host through the operating system or the copied
  local CA (`data/certs/ca.crt`).

### 4.5 Reconnect and compatibility

- The native app checks `/api/info` on resume. An unreachable host returns to
  the connect screen. A certificate mismatch clears the saved pairing.
- A client checks `/api/info` for product identity and version. The API uses `/api` v1; a breaking change adds `/api/v2`.
  Clients must tolerate unknown response fields.
- A host and runtime version mismatch is reported by readiness and blocks a
  run before the first step; the client does not need its own version check.
- The native shell does not run workflows when the host is off.

## 5. Configuration and credential lifecycle

| Item | Where stored | Changed by | Restart needed |
|---|---|---|---|
| Runtime endpoint, token, timeouts | Host `appsettings.json` or environment | Operator (file or env) | Yes |
| Host bind, port, mode, body/upload limits | `data/host-settings.json` and start flags | Settings page or CLI | Yes for bind, port, mode |
| Host certificate and key | `data/certs/` or `--cert` file | `--create-cert`, TLS routes, file import | Yes in Network mode |
| Runtime bind, TLS, auth, database path (the vault is the sibling `secrets/` directory) | Runtime environment only | Operator | Yes |
| Runtime runtime settings and provider enablement | `data/inference.db` | `/v1/admin/config` | Yes for provider construction |
| Runtime provider keys and user connection secrets | Runtime vault under `data/secrets/` | Write-only credential routes | No for vault credential change |
| Host owner, users, sessions, tokens, devices | `data/app.db` | Setup, login, Settings, API | No |
| Pairing code and device pin | Host `app.db`; device local storage | Pairing flow | No |

Rules:

- Credentials never go into a URL, a query string, a workflow package, a
  diagnostics bundle, a log line or a client configuration file that is checked
  in.
- Backups: partial host and project backups exclude `inference.db`, the vault
  and its key material. The operator backs up runtime state and vault separately
  or uses the encrypted full-instance backup, which includes them inside its
  passphrase-protected archive.
- Diagnostics redact `Authorization`, cookies, provider keys, setup tokens and
  pairing codes, and remove absolute home paths.

## 6. Threat model and trust boundaries

### 6.1 Trust boundaries

| Boundary | Trust | Controls today |
|---|---|---|
| Browser or native WebView -> Host | Untrusted input | Host and Origin checks, login, sessions, CSRF, bearer scopes, RBAC, input limits |
| Host -> Python runtime | Internal service, trusted if on loopback; a remote runtime is a network peer | Separate inference/admin keys with scopes, TLS on non-loopback, redirect refusal, response body cap, request timeouts |
| Python runtime -> Host audit listener | Internal service; remote runtime crosses the network | Loopback listener by default; optional authenticated HTTPS listener with host TLS certificate, producer token, Host allowlist, Origin rejection and CA-verified runtime client |
| Host and runtime -> provider APIs | Untrusted network peers | HTTPS in provider definitions, explicit endpoint match for keys, timeouts |
| Local machine users and processes | Outside the security boundary in local mode | Owner-only file permissions; a same-user process can read the data directory |
| LAN clients | Untrusted in Network mode | Login or pairing, TLS, persistent login/pairing limiter, general host API rate limit, paired device sessions |
| Remote networks | Untrusted; public exposure out of scope | Network mode plus a private network or VPN and firewall rules |
| Reverse proxy or gateway | Trusted operator component | Must forward HTTPS; forwarded headers are not accepted |

Local mode does not defend against a program that runs as the owner. It
defends against a web page, DNS rebinding and a network peer. Network mode adds
authentication for network peers.

### 6.2 Risk register

Likelihood and impact are for the current release. "Initial" means the
mitigation is required for the first release that enables the topology.
"Deferred" means a recorded follow-up.

| ID | Threat | Topology / component | Likelihood / impact | Mitigation | Secure default | Status |
|---|---|---|---|---|---|---|
| R1 | A package or working directory redirects the runtime endpoint | Host config | Low / High | Host reads config from its application directory, not the working directory; startup validation; no CLI flag in package context | App-directory config | Initial; done |
| R2 | Prompt or token sent in clear text to a remote runtime | T2, T4, T5 | Medium / High | `http` to a non-loopback host rejected at startup; runtime refuses non-loopback bind without auth and TLS | Loopback `http` only | Initial; done |
| R3 | Endpoint user input reaches loopback, link-local or cloud metadata addresses (SSRF) | Workflow/steps, provider settings, user connections | Medium / High | Endpoints come from operator config or validated catalog definitions, not from workflow packages; runtime refuses non-loopback provider `http` with a key; provider keys bind to the configured origin; operations outbound webhook connections reject non-public literal and DNS addresses at save and dispatch, revalidate and pin the connected public address, and refuse redirects; do not accept arbitrary URLs from remote clients | Explicit allowlisted definitions | Operations webhook destinations covered; review other user-connection verification before remote clients can create connections |
| R4 | Host exposed to the internet by an accidental bind or port forward | T3, T4 | Medium / High | Local mode refuses non-loopback bind; Network mode needs owner, certificate and explicit address; no UPnP or automatic port mapping; Firewall/NAT is the operator's duty; docs prefer one explicit address over `0.0.0.0` | Loopback only | Initial; docs added in this change |
| R5 | Self-signed certificate bypass or pin ignored | Native clients, browser | Medium / High | Native TLS helper pins the confirmed leaf SHA-256; mismatches fail closed; docs tell users to trust the local CA rather than bypass warnings | Pin or CA trust | Initial; done |
| R6 | Certificate rotation locks out or misleads users | T3, native clients | Medium / Medium | Rotation needs a new pairing; clear recovery guidance; stale pin never silently accepted | Re-pair after rotation | Initial; done |
| R7 | Remote runtime cannot reach the loopback audit listener | T2, T5 | Medium / Medium | Loopback listener remains the default. Network mode can enable the authenticated HTTPS listener with the host TLS certificate, configured Host header, Origin rejection and runtime producer token. The runtime verifies TLS with a CA file and refuses redirects. Separate OS process/account isolation remains deferred. | Fail closed for mandatory admin changes when audit is configured | Remote TLS transport implemented; separate process deferred |
| R8 | Audit service or runtime unavailable hides a security event | T2, T5, host | Low / High | Mandatory admin mutations preflight audit and fail closed with 503; host denies security-sensitive operations when the audit store is down | Fail closed | Initial; done |
| R9 | Token or key leaks into logs, diagnostics or client files | All | Medium / High | Redaction in logs and diagnostics; write-only credential routes; tokens shown once; partial backups exclude vault and key files; encrypted full-instance backups protect them with a passphrase | Secrets off the host and out of files | Initial; done |
| R10 | Brute-force login or pairing on a reachable host | T3, T4 | Medium / Medium | Login failures tracked per normalized account-and-address bucket plus a separate address-wide throttle, both stored as hashed keys in `data/rate-limits.db`, shared across processes and persistent across restarts; a successful login clears only its account bucket; pairing runs per address; pairing codes expire in 2 minutes and work once; rate limits on `/pair`, `/mcp` and operations inbound routes | Rate limits on | Restart persistence implemented; general `/api` limiter is per process in memory |
| R11 | Hostile LAN device spoofs the host or runtime | T2, T3, T4 | Low / High | TLS verification against OS trust; native leaf pin; QR fingerprint confirm; users verify fingerprints in Settings | Certificate verification on | Initial; done |
| R12 | Compromised host redirects the runtime through a malicious proxy or DNS | T2, T5 | Low / High | Hostname verification with OS trust; pin or private CA on the host machine; shared capability signing key limits spoofed step calls | Verified TLS only | Initial; document firewall/DNS control |
| R13 | Resource abuse through large bodies, uploads, streams or concurrent runs | All | Medium / Medium | 1 MiB JSON default, 25 MiB upload cap, response body cap, admission queue and concurrency limits in runtime, step timeout, general host `/api` limiter with separate expensive/streaming budgets (defaults 600 and 60 per minute), operations event streams classified as expensive with a per-principal concurrent cap (default 4), all returning 429 Problem Details and `Retry-After` | Conservative limits | General host rate limit and operations stream cap implemented; per-user quotas deferred |
| R14 | Retry storm or unexpected provider cost after an outage | T2, T5 | Medium / Medium | No automatic step retry or provider fallback; explicit retry by a user; provider admission limits; readiness shows outage | No silent retry | Initial; done |
| R15 | Old host mixed with newer runtime, or the reverse | All | Medium / Medium | Contract version check in readiness, diagnostics and before a step; upgrade host and runtime together | Fail early | Initial; done |
| R16 | Unsigned packages or compromised Python dependency | All | Medium / High | Pinned hashed Python lock files, dependency audit CI, package smoke and signing smoke tests, operator-supplied Python runtime, no automatic update; optional external signing hooks and a manual verified update check exist, with no production certificate | Hash-pinned installs | Initial; production signing key and automatic updates deferred |
| R17 | Reverse proxy forwards plain HTTP or trusts spoofed headers | T4 | Medium / Medium | Host does not accept `X-Forwarded-*`; proxy must forward HTTPS; host/origin checks use the host certificate name; sample HTTPS nginx config added | HTTPS end to end to the host | Sample config documented and checked |
| R18 | Device or token keeps access after loss | T3, T4 | Medium / High | Device revoke, token revoke, 90-day token default, 12-hour owner session, 30-day device session, audit trail | Explicit revoke and expiry | Initial; done |
| R19 | Host follows a redirect from the runtime and sends its bearer token or step data elsewhere | Host step client, T2, T5 | Low / High | The reusable inference client, provider settings transport, diagnostics runtime client, MCP bridge, workflow step client, runtime audit emitter and operations webhook adapter refuse automatic redirects; tests cover the step and admin transports and webhook redirect refusal. Treat the runtime as a trusted origin, use HTTPS verification and restrict its port to the host | Trusted runtime origin | Fixed and tested |
| R20 | Binding to all interfaces exposes the host on every network | T3, T4 | Medium / High | Network mode accepts `0.0.0.0` and `::` but logs a startup warning and preflight warns; docs tell the operator to prefer one explicit LAN or private-network address and to use an all-interface bind only on a machine whose networks are all trusted | Explicit address in docs | Startup warning and preflight warning implemented |

Unresolved risks:

- R3 for user-created connections on a publicly reachable host: a remote
  client with `admin` can name an endpoint for verification. Restrict who can
  create connections and verify destinations before exposing a host beyond a
  trusted network.
- R7: the authenticated audit TLS listener runs in the host process and shares
  the host OS account; the separate audit process/OS account split is still
  deferred. A host bound to loopback behind a reverse proxy must expose a
  reachable audit bind address or a private forward for the audit port.
- R10: the general `/api` limiter is per process in memory; login and pairing
  state is persistent in SQLite, but distributed quotas across several host
  processes are not enforced.
- R16: no production code signing key/certificate; local builds are marked unsigned. Signing hooks and a manual verified update-check CLI exist, but there is no automatic background update or automatic install.
- R20: Network mode still accepts an all-interface bind (`0.0.0.0` or `::`);
  it now warns at startup and in preflight instead of blocking it.
- Public internet exposure, a public CA, and multi-tenant cloud hosting are out
  of scope. TLS and login are not a complete security model for a public
  endpoint.

### 6.3 Security validation before remote access

Before a host accepts clients beyond loopback:

- Review the trust boundaries in §6.1 and the risk register in §6.2 for the
  chosen topology.
- Use the OWASP API Security Top 10 as a checklist:
  - API1 Broken object level authorization: organization and project
    isolation returns 404 for another organization's object. Test each new
    route.
  - API2 Broken authentication: owner setup, sessions, token expiry, pairing
    rate limits and revocation.
  - API3 Broken object property level authorization: no secret, path or
    provider key in a response.
  - API4 Unrestricted resource consumption: body, upload, response body,
    concurrency, timeout and rate limits.
  - API5 Broken function level authorization: scopes narrow role permissions;
    installation and audit authority stay with the installation owner.
  - API6 Unrestricted access to sensitive business flows: no approval, admin,
    credential or pairing action from a read-only or run token.
  - API7 Server-side request forgery: endpoints come from operator config or
    the catalog, not from a workflow package. Check user-connection
    verification on a host open to remote clients. Check redirect handling.
  - API8 Security misconfiguration: Network mode needs owner and TLS; no
    public internet exposure, no port forwarding, no forwarded-header trust.
  - API9 Improper inventory management: `/api` is v1, `/api/v2` for a breaking
    change; `/mcp` exists only in Network mode.
  - API10 Unsafe consumption of downstream APIs: HTTPS verification, origin
    match for provider keys, no automatic retry and bounded bodies.
- Run automated checks: the dependency audit CI job, the Python and .NET test
  suites, the package smoke test and a configuration check of the chosen
  endpoint (`http` only on loopback, token set, certificate trusted).
- Before opening a host to remote clients, do a deployment review on the
  target network: confirm the bind address, firewall rules, certificate trust
  and pin, audit availability and backup plan.

## 7. Installation, configuration, upgrade and operations responsibilities

| Task | Host | Python runtime | Operator / user |
|---|---|---|---|
| Install and unpack | Package script (`package.sh` / `package.ps1`), `install.sh` / `install.ps1` | Same package or a separate machine; operator supplies Python 3.11 and installs the pinned dependencies and wheel | Runs the installer; chooses the host |
| Start and stop | Installer starts one host; no service unit or desktop shortcut | Separate process; no service unit | Supervises both (systemd, Task Scheduler, container or manual); keeps the host and runtime versions matched |
| Bind and network | Loopback by default; Network mode needs `--mode network`, an explicit address, owner and certificate | Loopback by default; remote bind needs auth and TLS | Opens only the required firewall port; no port forwarding to the internet; uses a private network or VPN |
| Certificate and trust | Creates local CA or imports a PFX; shows fingerprint in Settings | Serves its own certificate or sits behind a TLS proxy | Trusts the local CA on desktop; pairs devices through QR; rotates certificates and re-pairs |
| Secrets | Sends the operator-supplied inference/step key and admin key on their respective runtime routes (admin falls back to the bearer token when unset); creates and stores no runtime keys; never stores provider keys | Vault under `data/secrets/`; key hashes in `inference.db` | Creates scoped runtime keys, supplies both host tokens, supplies provider keys through write-only routes; backs up vault and runtime state separately |
| Configuration | `appsettings.json`, environment, `host-settings.json`; Settings page for bind/port/mode/limits | Environment for bootstrap; `/v1/admin/config` for runtime settings | Chooses endpoint, timeouts and provider enablement; restarts after config change |
| Upgrade | New version folder; `--rollback` restores the previous one | New runtime installed beside or on the runtime machine | Upgrades host and runtime together; checks readiness and contract versions; rolls both back together |
| Backup and recovery | Host and project backups; audit backup command | Runtime database and vault are not in host backups | Backs up runtime state and vault separately; keeps `audit.db` backups separate |
| Monitoring | `/api/health`, `/api/health/ready`, `/api/health/ready/summary`, `diagnostics` | `/v1/health`, runtime JSONL logs under the host log directory when configured | Checks readiness after a change; reads the diagnostics bundle; watches disk use and log retention |

## 8. Network exposure and safe defaults

- Loopback bind is the default for the host and the runtime.
- A non-loopback bind is explicit for both, and both require security controls
  before they accept traffic: Network mode for the host; auth and TLS for the
  runtime.
- The host and runtime have no UPnP or automatic port mapping, and no relay or
  tunnel service.
- Do not enable router port forwarding for the host or runtime. If remote
  access is needed, use a private network or VPN, or a firewall that limits
  source addresses, and keep the host in Network mode with TLS.
- The host has no CORS headers. Clients load the UI from the host origin or use
  the native shell.
- A reverse proxy must forward HTTPS to the host. The host does not accept
  `X-Forwarded-*` headers in v1.

## 9. Phased implementation plan

### Release-critical (before remote clients are a supported workflow)

1. Keep the default loopback host and runtime behavior and the installer path
   unchanged (done).
2. Keep startup validation of the runtime endpoint, bearer token and timeouts,
   with loopback-only `http` (done; regression test added with this design).
3. Document a remote runtime with auth and TLS, including the shared capability
   public key path, separate runtime state, split inference/admin keys, remote
   audit TLS transport and a repeatable end-to-end acceptance test (done).
4. Keep the native client single-host pairing, pin, reconnect and recovery path
   clear. The behavior is documented here and in
   [security-network-mode.md](../security-network-mode.md); CI covers the
   existing client tests.
5. Document the Network-mode exposure rules: trusted LAN or private network
   only, no port forwarding, HTTPS to the host, no forwarded-header trust. The
   rules are in this design and in
   [security-network-mode.md](../security-network-mode.md).
6. Keep audit fail-closed behavior for security-sensitive writes when audit is
   configured. See [security-audit.md](security-audit.md).
7. Keep startup validation for HTTPS, bearer token shape and timeouts, and use
   readiness and diagnostics for reachable health and contract version. Use
   `scripts/preflight.py` for bind, data-directory, TLS, runtime/contract, audit
   and disk checks (done).

### Follow-up work (issues to open from this design)

1. Move the audit service into a separately deployable process/OS account
   (the authenticated remote TLS listener is implemented in process; R7).
2. Add a multiple-host list and switch action to the native shell, with
   explicit "forget host" and cookie cleanup per origin.
3. Add a remote host URL and token option to the CLI, reusing the same HTTPS,
   CA and token rules as the MCP gateway.
4. Add optional separate endpoints and service roles if the Python service is
   split into inference and workflow-runtime processes, plus health-aware
   selection for more than one runtime instance.
5. Review and constrain user-created connection verification destinations for
   hosts that accept remote clients (R3).
6. Add code signing and a verified update path for host, runtime and packages
   (R16).

Completed in this release: local host rate limit and restart-persistent
login/pairing limiter (R10, R13); reverse-proxy HTTPS example (R17);
certificate rotation and re-pairing procedure plus deployment acceptance checks
(R6, R11); redirect refusal on runtime clients (R19); all-interface startup and
preflight warnings (R20); preflight script and remote-runtime acceptance test.

## 10. Open questions

- Should the initial release support more than one runtime instance behind a
  host? Today one endpoint covers all inference, media and step calls. Decide
  when a real split or scale-out need appears.
- Should a remote runtime keep provider secrets on the runtime machine
  (current design) or use a shared secret store for several hosts? Current
  design keeps secrets on the runtime.
- How much of the host CLI should be remote-capable? The MCP gateway already
  can call a remote host; the CLI is local today.
- What is the support boundary for public exposure? Current position: private
  network or VPN only; public internet exposure is out of scope until a
  dedicated security review and additional controls exist.
