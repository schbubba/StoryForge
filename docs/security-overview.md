# Security overview and trust boundaries

Status: current controls checked against the source tree on 2026-12-23. This
page gives operators and buyers one place for assets, actors, trust boundaries,
implemented controls, residual risks and the operator hardening checklist. It
does not certify compliance and does not replace the detailed design records:
[deployment topologies and risk register](design/deployment-topologies.md),
[Network security mode](security-network-mode.md),
[security audit service](design/security-audit.md),
[provider credentials](design/provider-credentials.md),
[MCP server](design/mcp-server.md) and [self-hosted deployment guide](deployment-guide.md).

## Assets and actors

| Asset | Why it matters | Primary protection |
|---|---|---|
| Owner and user credentials, sessions and paired devices | Access to projects, runs, approvals and administration | Password hashing, short-lived owner session, device pairing with pinned certificate, token hashes, CSRF, persistent login/pairing limiter |
| Project records, artifacts, uploads and exports | Private creative and business content | Host RBAC, organization/project isolation, owner/group file permissions, bounded JSON and upload bodies, audit |
| Security audit trail (`audit.db`) | Tamper-evident record of security actions | Append-only SQLite triggers, hash chain and checkpoint, separate database, scoped audit tokens, dedicated backup/restore, fail-closed mandatory writes |
| Runtime provider and connection secrets | Paid provider access and user accounts | Managed runtime vault, write-only credential routes, no vault in partial host backups, vault files protected inside encrypted full-instance backups, passphrase-protected vault export/import/rotation, runtime admin key separated from inference key |
| Host TLS key and certificate (`data/certs/`) | Server identity and pinned device trust | Owner-only files/password file, host fingerprints, pair verification, rotation + re-pairing procedure |
| Runtime capability signing key | Authorization of signed workflow steps | Host-issued capability token, public key shared with runtime, step verification |
| Workflow packages and drafts | Instructions and run behavior | Validation before run, read-only snapshots at run start, no cloud plugin marketplace, audit of validation |
| Audit/runtime service tokens | Internal service authority | Hashed service tokens, producer/reader/exporter/admin roles, owner-only token files, token rotation |

Actors are the installation owner, additional human users and organization
members, paired native devices, service identities, agents (external callers
with scoped agent tokens; no autonomous host loop), the host process, the Python
runtime process, the audit service and external provider endpoints. A browser,
LAN client, package or provider response is untrusted input. Local processes
running as the same OS user are outside the local-mode boundary.

## Trust boundaries by topology

### Desktop and local mode

The host binds loopback only (`127.0.0.1:5180` by default), has no login and
acts as the local owner `user_local_owner`. It checks `Host` and `Origin` to
block DNS rebinding and cross-origin browser writes, applies RBAC, body limits
and the `/api` rate limiter, and runs the audit listener on loopback. The
runtime defaults to loopback HTTP. The local-mode boundary does **not** protect
against another program or user with access to the same OS account or data
directory; `data/` must be private.

### Network mode

Network mode adds TLS, owner login, sessions, CSRF checks, paired device
sessions, bearer tokens, organization RBAC and scoped service/agent/OAuth
tokens. It requires an owner account and a host certificate before starting.
Host and Origin checks accept only loopback, the machine hostname and machine
addresses, and the accepted port. `X-Forwarded-*` headers are not trusted.

Rate limits include persistent login/pairing counters in `data/rate-limits.db`
(hashed keys; login failures tracked per normalized account-and-address bucket
plus a separate address-wide throttle, five failures per minute then a
one-minute lock, with a successful login clearing only its account bucket) and
a general `/api` limiter (default 600 ordinary and 60 expensive/streaming
requests per 60 seconds per authenticated principal or accepted socket
address, plus a default cap of 4 concurrent operations event streams per
principal). Throttling returns HTTP 429 with Problem Details, code `rate_limited`
and `Retry-After`; sustained rejections write a safe optional
`rate_limit.exceeded` audit event. Static UI, health, OpenAPI, login/pairing,
operations inbound and `/mcp` keep their own explicit policies. `0.0.0.0` and
`::` are accepted with a startup warning and preflight warning; use one explicit
LAN address and firewall rules.

Network mode is for a trusted LAN, private network or VPN. A reverse proxy must
forward HTTPS to the host; see the
[deployment guide](deployment-guide.md#https-reverse-proxy-example). Public
internet exposure is out of scope.

### Remote runtime

The host calls one runtime endpoint and does not start the main runtime. A
remote runtime must use HTTPS with a certificate the host trusts (OS trust store
or private CA), `INFERENCE_AUTH_ENABLED=true`, TLS files, and the host's
`capabilities/public-keys.json` as `INFERENCE_CAPABILITY_PUBLIC_KEY_FILE`.

The host sends two least-privilege keys: `BearerToken`
(`STORYFORGE__INFERENCE__BEARERTOKEN`, `inference` scope) for steps, reads and
readiness, and `AdminBearerToken` (`STORYFORGE__INFERENCE__ADMINBEARERTOKEN`,
`admin` scope) for proxied provider settings, model lifecycle, connection
verification and diagnostics. If the admin variable is unset, the host falls
back to the bearer token for older single-key deployments. The runtime rejects
an inference key on admin routes with HTTP 403. Runtime clients refuse HTTP
redirects, so a redirect cannot re-send a bearer token or step data elsewhere.

For audited remote administration, the host can enable an authenticated HTTPS
audit listener with `STORYFORGE__AUDIT__REMOTEURL` on a Network mode port that
differs from the web port. It binds the host bind address, reuses the host TLS
certificate, accepts only the configured Host, rejects browser Origin headers
and requires the runtime producer token. The runtime uses
`INFERENCE_AUDIT_SERVICE_URL`, `INFERENCE_AUDIT_SERVICE_TOKEN` and
`INFERENCE_AUDIT_SERVICE_CA_FILE`, verifies TLS and refuses redirects. The
runtime records its service principal as the audit actor and, when the host
proxies an admin action, the authenticated human/agent/service caller as
advisory `delegation`. Without the remote audit URL, runtime audit stays
loopback-only and remote runtime admin actions are not delivered to the host
audit store. The audit listener still runs in the host process; a separate OS
process/account remains deferred.

### MCP gateway

The stdio gateway (`python -m inference.mcp`) has no listening socket and calls
the host `/api` with the caller's bearer token or a short-lived per-request
delegation; it has no runtime admin token. Network mode also exposes the host
`/mcp` Streamable HTTP endpoint with OAuth 2.1/PKCE, audience-bound MCP tokens,
its own limiter and mandatory `mcp.request` audit. Host RBAC and token scopes
decide tool access; the tool catalog itself is not a per-identity grant. Keep
the MCP adapter bridge loopback-only and do not expose the runtime admin port to
MCP clients.

### Packages and plugins

Workflow packages are declarative inputs, name step types rather than code, and
are validated before use. Each run stores a content-hash snapshot of the package
it started from. Validation is audited as optional `workflow.package.validated`
and package install/uninstall management is not built; there is no plugin
marketplace or third-party code loading in v1. Treat package files and the
workflows directory as trusted operator content, keep secrets out of packages,
and review imported packages before running them. Cloud plugins and untrusted
package execution are out of scope.

### Providers and outbound network

Provider and media credentials live in the runtime encrypted vault under
`data/secrets/` (or deprecated environment fallback), never in the runtime
configuration document, logs or partial host backups. Workflows select catalog
definitions; they do not supply arbitrary provider URLs. Provider endpoints must
match configured definitions and use HTTPS where required. User-created
connection verification can name an endpoint, so restrict who can create
connections on a host reachable by remote clients. Provider outages and terms
are outside the project's control.

### Cloud and out-of-scope boundaries

There is no cloud multi-tenancy, SaaS hosting, public internet exposure, public
CA service, automatic background update service, production code signing key,
plugin marketplace or multiple runtime instances behind one host. Release
signing hooks and a manual verified update-check CLI exist, but production
signing secrets are supplied only by the release owner. Organizations and RBAC are local to
the host and do not add cloud access. Do not port-forward the host or runtime,
and do not rely on TLS plus login as a complete public-endpoint security model.

## Implemented controls and audit guarantees

- Authentication/RBAC: local owner mode; Network owner/user login, sessions,
  CSRF, paired devices, bearer tokens with scopes, organizations, service
  identities, agents, OAuth 2.1/PKCE for `/mcp`.
- Data protection: owner-only `data/` and secret files, bounded JSON bodies
  (1 MiB default), upload cap (25 MiB), response body bounds, redirect refusal
  on runtime clients, write-only credential routes and a managed vault.
- Abuse controls: persistent login/pairing limiter in `rate-limits.db`; general
  `/api` limiter with separate expensive/streaming budgets; existing `/pair`,
  `/mcp` and operations inbound limits; 429 Problem Details with `Retry-After`.
- Audit: separate hash-chained `audit.db` with mandatory and best-effort event
  families documented in the
  [event coverage matrix](design/security-audit.md#4-event-coverage-matrix).
  Mandatory host mutations preflight audit and fail closed with 503 when the
  audit store is unavailable; a durable owner-only outbox covers transient host
  write failures. Python mandatory admin mutations preflight and roll back on a
  failed mandatory write; optional events are best effort with a bounded queue.
- Remote administration: optional authenticated TLS audit listener, separate
  inference and admin runtime keys, delegated operator metadata, loopback
  defaults and firewall guidance.
- Operations: `scripts/preflight.py`, `scripts/deployment_acceptance.py`,
  service/proxy examples, certificate rotation/re-pairing procedure, dedicated
  audit backup/restore, encrypted full-instance backup/restore with scheduled
  retention, vault export/import/rotation, partial host backups, host diagnostics
  bundles with redaction, dependency audit CI, release signing hooks and release
  SBOM/licence evidence.

## Residual risks and independent testing status

No independent penetration test or external security audit has been completed;
this remains an external dependency in the [external-dependency backlog](backlog/README.md). The repository has automated unit/integration tests,
CI dependency audit, package smoke tests and SBOM/licence evidence; these are
not a penetration test, certification or guarantee. StoryForge is not certified
as HIPAA, SOC 2, ISO 27001 or any other standard, and the audit service uses
HIPAA/OWASP concepts only as design references.

Known residual risks are tracked in the
[deployment risk register](design/deployment-topologies.md#62-risk-register)
and [audit risk register](design/security-audit.md#6-threat-model-and-risk-register).
The most important current limits are:

- No independent penetration test; no production release-signing certificate
  is configured (ephemeral test signing is smoke-tested), and the verified
  update check is manual CLI only, not an automatic background/self-update path.
  Full-instance backups (including audit) are passphrase-encrypted with schedule
  and retention; the partial Settings host backup remains unencrypted and
  narrower, and a manual screen-reader accessibility walkthrough remains open.
- A same-OS-account attacker can read data/token files; the audit service and
  optional remote audit listener run in the host process, not a separate OS
  account.
- General `/api` limiter buckets are per host process in memory; distributed or
  per-user quotas are not enforced. Login/pairing state is persistent.
- Delegated audit metadata from host-proxied runtime calls is advisory; a
  compromised runtime admin key can omit or forge the delegated name. The
  runtime service principal remains the primary audited actor.
- Certificate rotation requires device re-pairing; old pin/host certificate
  material must be removed deliberately.
- Host network mode binding all interfaces still listens on every interface; it
  warns but is not blocked.
- Public internet exposure, cloud hosting, plugin marketplace and arbitrary
  user-connection destinations on a remote-reachable host remain out of scope or
  constrained by operator policy.

## Operator hardening checklist

Use this checklist with the [deployment guide](deployment-guide.md). Configuration
names match the current host and runtime.

- [ ] **Patch and verify:** update host and Python runtime together, check
  `/api/health/ready` and `diagnostics`, keep the previous package for rollback,
  and use CI dependency audit and SBOM evidence from the same commit.
- [ ] **Bind and trust network:** keep local mode loopback-only; in Network mode
  bind one explicit LAN/private address (`--mode network --host <ip> --port
  5180`), avoid `0.0.0.0`/`::` or accept the startup warning deliberately, use a
  trusted LAN/VPN and firewall rules, and never port-forward or expose the host
  publicly.
- [ ] **TLS and certificates:** enable Network mode with `--create-cert`,
  `--cert` plus `--cert-password-file`/`STORYFORGE_CERT_PASSWORD`; trust the
  local CA on desktop browsers or pair native devices with fingerprint
  confirmation; do not disable certificate validation. Rotate the host
  certificate, update the fingerprint/trust bundle and re-pair devices; see
  [certificate rotation](deployment-guide.md#certificate-rotation-and-re-pairing).
- [ ] **Reverse proxy:** forward HTTPS to the host on the same hostname/port,
  verify the host certificate, preserve `Host`, do not trust or rely on
  `X-Forwarded-*`, and restrict the host port in the firewall. Use the
  [nginx example](deploy/nginx.storyforge.conf.example) as a template. Note
  that anonymous and login/pairing rate-limit keys use the proxy's loopback
  address, so all proxied clients share those buckets and failure locks.
- [ ] **Owner, users and tokens:** use a unique owner password (12+ characters),
  protect the one-time setup token, review users/roles/service identities/agents,
  grant `read`, `run`, `approve`, `admin`, `audit-*` and pairing scopes only on
  purpose, revoke lost devices/tokens, and keep tokens out of URLs, logs and
  source files.
- [ ] **Runtime credentials:** set `INFERENCE_AUTH_ENABLED=true`, seed the admin
  bootstrap token once, create scoped `inference` and `admin` keys, set
  `STORYFORGE__INFERENCE__BEARERTOKEN` to the inference key and
  `STORYFORGE__INFERENCE__ADMINBEARERTOKEN` to the admin key, and rotate/revoke
  through the runtime admin API. Keep secrets in owner-only environment files
  or the service account, not command arguments.
- [ ] **Remote runtime:** use HTTPS with a trusted runtime certificate, copy
  `capabilities/public-keys.json` to `INFERENCE_CAPABILITY_PUBLIC_KEY_FILE`,
  keep runtime state/vault/artifacts off partial host backups (or in encrypted
  full-instance backups/transfer exports), open only the runtime port to the
  host, and run the remote-runtime acceptance test.
- [ ] **Runtime audit:** configure `STORYFORGE__AUDIT__REMOTEURL` on the host,
  set `INFERENCE_AUDIT_SERVICE_URL`, `INFERENCE_AUDIT_SERVICE_TOKEN` and
  `INFERENCE_AUDIT_SERVICE_CA_FILE` on the runtime, open only the audit port to
  the runtime host, and never expose `audit-runtime-token.json`. Verify one
  proxied runtime admin action appears in `/api/audit/events` with delegation.
- [ ] **Audit access and backup:** limit `audit-read`, `audit-export` and
  `audit-admin`; run `StoryForge.App audit verify --data <data>`; use
  `StoryForge.App audit backup --data <data> --to <path>` and store audit
  backups separately with owner-only permissions; test restore; treat `audit.db`
  as sensitive and not tamper-proof against a full filesystem attacker.
- [ ] **Backups:** take encrypted full-instance backups (or separate partial
  host, audit and runtime database/vault/artifact backups); protect the backup
  passphrase separately, keep off-host copies, test restore before upgrades or
  certificate changes, and never label a project or partial host backup as a
  full-instance backup. For moves between OS users/machines use the
  passphrase-protected vault export/import CLI.
- [ ] **Provider endpoints and vault:** verify providers before enabling, store
  keys in the managed vault, retire deprecated environment fallback where
  possible, restrict user-connection creation and verification destinations,
  protect the vault with encrypted full-instance backups or the
  passphrase-protected export CLI and rotate the vault key when needed, and
  limit outbound network access to required provider endpoints.
- [ ] **Rate limits and preflight:** keep `StoryForge:RateLimiting` enabled,
  tune `RequestsPerMinute`, `ExpensiveRequestsPerMinute`,
  `MaxConcurrentStreamsPerPrincipal`, `WindowSeconds` and
  `AuditAfterRejections` for expected load, and run `python scripts/preflight.py`
  before start, upgrade and firewall changes. Resolve every `FAIL`; review every
  `WARN`.
- [ ] **Deployment acceptance:** run `python scripts/deployment_acceptance.py`
  (and `--package-smoke --python-runtime <path>` where available), then complete
  the [clean-environment walkthrough](deployment-guide.md#clean-environment-walkthrough)
  and record the result.
