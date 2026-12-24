# Network security mode

The host has two access modes. The default is **local**. **Network** mode lets a
tablet or another computer on the same network use the host. Network mode adds a
sign-in, TLS and paired devices. Organizations, roles and service identities are
defined in [`design/organization-rbac.md`](design/organization-rbac.md); they do
not add cloud access. The supported topologies, remote runtime configuration,
threat model and risk register are in
[`design/deployment-topologies.md`](design/deployment-topologies.md).

## Modes

| Mode | Bind address | Sign-in | TLS |
|---|---|---|---|
| `local` (default) | Loopback only | No | No |
| `network` | Loopback or a LAN address | User login, paired device or bearer token | Yes |

Local mode keeps the behaviour of earlier releases. A non-loopback bind is
refused, so the workflow API cannot be exposed by accident.

Each request acts for one human user or service identity. Local mode resolves
the local owner user `user_local_owner`. In Network mode a user or owner
session, paired device session or bearer token resolves to the user linked to
that credential; a service token resolves to its service identity and
delegating user. Authorization checks the principal's role permissions and then
narrows them by the credential scopes.
`GET /api/auth/me` returns `userId`, `displayName`, `permissions`,
`principalType`, `serviceIdentityId`, `delegatedByUserId`,
`activeOrganizationId` and visible `organizations` with `status` and
`isActive`. Project and work resources are restricted to the active
organization. A resource in another organization, a removed organization, or a
project outside the active organization is reported as not found (404). A
visible resource without the required permission returns 403.

Network mode is stricter:

- It refuses to start until an owner account exists and a certificate is
  available.
- Requests need a session cookie or a bearer token, except the public routes:
  setup, login, pairing, `/api/health`, `/api/health/ready/summary`, `/api/info`
  and `/openapi.app.json`. `/api/health/ready` needs the `read` scope and the
  `installation.read` permission, so only the installation owner can call it.
- `GET /api/health/ready/summary` is the public readiness summary for the
  connect and login screens. It returns only `{"status":"ready"}` or
  `{"status":"degraded"}`. It does not return check names, check details,
  paths or secrets. The host caches the result for five seconds and shares one
  evaluation across concurrent callers, so unauthenticated calls cannot
  multiply database and runtime checks. The full component checks remain at
  `GET /api/health/ready` behind `read` and `installation.read`.
- Host and Origin are checked on every request. A DNS name that does not belong
  to the host is refused, and a change from another origin is refused.
- A change from a browser needs the `X-CSRF-Token` header that matches the
  `sf_csrf` cookie and the session.
- JSON request bodies are limited to 1 MiB by default. File uploads are
  limited to 25 MiB.
- Failed login attempts are limited separately per normalized account-and-address bucket and by client address. Five failures in one minute lock that key for one minute. A successful login clears only that account's failures and never clears the address-wide throttle. Failed pairing attempts are limited per client address. Counters are stored in `data/rate-limits.db` and survive a host restart (see [Rate limits and abuse controls](#rate-limits-and-abuse-controls)).
- Responses carry HSTS, and HTML also carries `X-Content-Type-Options: nosniff`,
  `X-Frame-Options: DENY` and a CSP that blocks framing, objects and foreign
  scripts.

## Rate limits and abuse controls

The host applies a general fixed-window limiter to `/api` requests. The
limiter uses the authenticated principal when one exists and the accepted
socket address otherwise. It never trusts `X-Forwarded-For` or other forwarded
headers. Exact defaults and settings:

| Setting | Default | Rule |
|---|---|---|
| `StoryForge:RateLimiting:Enabled` (`STORYFORGE__RATELIMITING__ENABLED`) | `true` | Turns the general limiter on or off. |
| `RequestsPerMinute` (`STORYFORGE__RATELIMITING__REQUESTSPERMINUTE`) | `600` | Ordinary API requests per window for one key. Between 1 and 100000. |
| `ExpensiveRequestsPerMinute` (`STORYFORGE__RATELIMITING__EXPENSIVEREQUESTSPERMINUTE`) | `60` | Requests per window for expensive and streaming routes. Between 1 and 100000. |
| `MaxConcurrentStreamsPerPrincipal` (`STORYFORGE__RATELIMITING__MAXCONCURRENTSTREAMSPERPRINCIPAL`) | `4` | Concurrent `GET /api/operations/events/stream` responses for one principal. Between 1 and 100. |
| `WindowSeconds` (`STORYFORGE__RATELIMITING__WINDOWSECONDS`) | `60` | Fixed window length in seconds. Between 1 and 3600. |
| `AuditAfterRejections` (`STORYFORGE__RATELIMITING__AUDITAFTERREJECTIONS`) | `5` | Rejected requests in one key window before a safe warning log and optional `rate_limit.exceeded` audit event are written. Between 1 and 1000. |

The general and expensive budgets are separate buckets per key. Expensive
routes include `POST /api/runs`, `POST /api/batches`, upload and export
creation, run retry/resume/cancel, run SSE events, the operations event stream
`GET /api/operations/events/stream`, artifact content reads, export downloads
and project upload downloads. The operations event stream also has a
per-principal concurrent connection cap; excess connections return a bounded
429 response with a `Retry-After` header. A rejected request returns HTTP 429
with `Content-Type: application/problem+json`, code `rate_limited` and a
`Retry-After` header in seconds. The response uses RFC 9457 Problem Details
fields (`type`, `title`, `status`, `detail`, `code`, `traceId`).

Exemptions keep their existing explicit policies:

- Static UI files and routes outside `/api`.
- `/openapi.app.json`, `/api/health` and `/api/health/ready*`.
- `/api/auth/login`, which uses the persistent login limiter.
- `/pair` routes, which use the persistent pairing limiter.
- `/api/operations/integrations/inbound/*`, which has per-endpoint limits.
- `/mcp`, which has its own limiter and request limits.

General limiter buckets live in host memory for one host process. A restart
resets them. Each host process has its own buckets, so with multiple workers
the effective general limit scales with the worker count; the login and
pairing state is shared through SQLite across processes using the same data
directory. Rate limiting is defense in depth: it does not replace login, RBAC,
audit, a firewall or a reverse proxy.

Sustained general throttling records an optional safe audit event
(`rate_limit.exceeded`) and a warning log. The event and log contain only the
policy name, limit, window, retry delay, rejection count, method, route group
and principal kind; they never contain tokens, request bodies, query strings,
raw addresses or forwarded headers.

## First setup

The owner account is created once, over loopback, with a one-time token. The
token is printed at startup and expires after 15 minutes.

1. Start the host in local mode:

   ```bash
   StoryForge.App web --data data
   ```

2. Read the `setup token:` line. Open `http://127.0.0.1:5180/setup` and enter
   the token, a name and a password of 12 or more characters. A terminal user
   can do the same with:

   ```bash
   curl -sS -X POST http://127.0.0.1:5180/api/auth/setup \
     -H "Content-Type: application/json" \
     -d '{"token":"<setup token>","name":"owner","password":"<12+ characters>"}'
   ```

3. Stop the host and start Network mode:

   ```bash
   StoryForge.App web --data data --mode network --host 192.168.1.20 \
     --create-cert
   ```

   `--create-cert` makes a local CA and a leaf certificate for the bind address.
   The files are `data/certs/ca.crt`, `data/certs/host.pfx` and
   `data/certs/host.pfx.password`. An existing certificate is reused, so the
   fingerprint stays stable; delete `data/certs` to make a new one. The host
   prints the leaf SHA-256 fingerprint.

4. Open `https://192.168.1.20:5180`, sign in, and go to **Settings**.

To use an existing certificate instead, pass `--cert <pfx>` and put the PFX
password in an owner-only (0600) file:

```bash
chmod 600 data/cert-password
StoryForge.App web --data data --mode network --host 192.168.1.20 \
  --cert data/certs/host.pfx --cert-password-file data/cert-password
```

The host also reads `STORYFORGE_CERT_PASSWORD`. There is no password argument,
so the secret does not appear in the process list or the shell history. On
Windows the file relies on the profile folder ACL; the host does not add a
separate ACL or DPAPI protection.

## Pair a device

1. In **Settings**, select **Pair a device**.
2. In **Device access**, choose what the device may do. `read` is always
   included and `run` is on by default. Grant `approve` or `admin` only on
   purpose. The device session lasts 30 days. The code expires after two minutes.
3. On the tablet or phone, open the StoryForge app and select **Scan QR code**
   on the connect screen. You can also paste the pairing link or enter the host
   URL and one-time code. The app probes the host through its native pinned TLS
   client before it opens the pairing page.
4. The QR link contains the certificate fingerprint: `/pair?code=...&fingerprint=...`.
   The native app checks that the host's leaf certificate SHA-256 fingerprint
   matches the link before it shows the host. For a manual HTTPS host URL or a
   one-time code, the app shows the leaf fingerprint it observed and requires
   confirmation against Settings before it pins the certificate.
5. The pairing page shows the certificate fingerprint and the scopes the code
   grants. Compare the fingerprint with the value in Settings on the host, then
   confirm the device name. A link whose fingerprint does not match the host
   certificate is refused. The tablet now holds a session cookie for that host.

After confirmation, the native app stores the host origin and the confirmed
leaf fingerprint and pins them for the WebView navigation and the native
`CapacitorHttp` requests used by the host UI. A certificate that does not match
the pin stops the connect probe, navigation and API requests. A failed probe or
WebView navigation returns the shell to the connect screen with certificate
recovery guidance. A mismatch on an API request from the loaded host UI stops
the request and shows certificate recovery guidance in the app; reopen the app
to return to the connect screen. If the host certificate is rotated, the owner
must create a new pairing code and QR link and the device must pair again.

The owner session lasts 12 hours. A paired device session lasts 30 days. The
**Devices** list shows each session and can revoke it immediately. A paired
device and an API token act for the user who created the pairing code or token.
`GET /api/user/preferences` needs `read` and `PATCH /api/user/preferences` needs
`admin`; preferences hold only versioned safe keys and never host settings or
credentials.

Bearer tokens for scripts are created at `POST /api/auth/tokens` with an
`admin`-scoped session or token for the installation owner. A token carries
`read`, `run`, `approve` or `admin`, and can carry the separate audit scopes
`audit-read`, `audit-export` and `audit-admin` when explicitly requested. A
credential scope is a gate: the role permissions still decide whether the
principal may use a route.

- `read`: read routes allowed by the principal's roles.
- `run`: start, cancel, retry or resume runs; create or update projects; export
  projects; write artifacts; execute workflows. Does not imply `read`.
- `approve`: approve, reject or request changes at a gate, and decide artifact
  versions. Does not imply `read`.
- `admin`: all ordinary non-audit permissions allowed by the principal's roles,
  and satisfies the narrower ordinary scopes. Installation permissions and
  device, token, pairing and audit administration still require the
  installation owner.
- `audit-read`: read the security audit trail and check its integrity. Does not
  include `admin` or any write scope.
- `audit-export`: export audit events as NDJSON. Also includes `audit-read`.
- `audit-admin`: change audit retention and use every audit operation. Also
  includes `audit-export` and `audit-read`; does not grant ordinary `admin`.

Except for `admin`, a scope does not imply another ordinary scope. A script that
must read and change work needs both `read` and the write scope. Ordinary `admin`
does not imply any audit scope. The owner login session and local mode have all
scopes; a paired device or bearer token needs an audit scope granted on purpose.
Only an `audit-admin` credential can grant audit scopes. Audit access is itself
recorded.

A paired device gets the scopes the owner chooses. The default is `read` and
`run`, so a tablet can start a run but cannot approve it, and cannot create more
devices or tokens unless the owner grants `approve` or `admin` on purpose.

A new token expires after 90 days by default. Pass `expiresInDays` (1 to 3650)
when creating it to choose another period. A token issued before expiry was added
has no expiry and does not expire. The token list shows `expiresAt` and
`lastUsedAt`, so an unused token is easy to find. An expired token gets 401.

## Users, organizations and roles

The host implements organization-aware roles and RBAC (issue #783). The full
model, permission names and built-in role matrix are in
[`design/organization-rbac.md`](design/organization-rbac.md).

- The installation owner is `user_local_owner`. The default organization is
  `org_local`, and existing projects are backfilled to it. A project belongs to
  exactly one organization. Any active human user can create an organization and
  becomes its initial owner. Organizations can be active, disabled or removed;
  `org_local` cannot be removed.
- The built-in roles are `owner`, `administrator`, `manager`, `contributor` and
  `viewer`. The same role names work at organization and project scope.
  Organization roles apply to every project in that organization; project roles
  add permissions on one project. Grants are additive and there are no explicit
  deny grants. Only Owners can remove an organization.
- Roles cover organization and project permissions only. Installation
  permissions (`installation.read`, `installation.manage`, `auth.manage`,
  `audit.read`, `audit.export`, `audit.manage`) belong only to the installation
  owner. Organization and project roles never grant them.
- Credential scopes narrow role permissions. They never grant a permission that
  the role does not have. Human login sessions carry the full scope set, and
  RBAC still decides what they can do; paired devices and API tokens use only
  the scopes chosen when they are created. Audit access also needs explicit
  audit scopes. API tokens and paired devices are bound to the active
  organization when created and cannot switch organizations, create
  organizations, or see, accept or reject invitations for another organization.
- Additional human users can be created in an organization with a login name
  and password of 12 or more characters. `POST /api/organizations/{organizationId}/users`
  creates a user. Owners and administrators invite existing users, manage
  members and roles, and transfer ownership through the organization and project
  member routes. An invitation can be accepted, rejected or revoked; ownership
  transfer requires an active member. Pending invitations for a disabled
  organization stay hidden until the organization is enabled again. An
  organization and each project keep at least one owner.
- Service identities are non-human principals owned by one organization. Their
  own `sf_svc_...` tokens can carry only `read`, `run` and `approve` scopes
  (default `read run`) and expire after 90 days by default. They cannot receive
  `admin` or audit scopes and cannot use human-only routes such as connections,
  token management, pairing, preferences, organization creation, lifecycle,
  invitations, membership management, ownership transfer or service-identity
  management. A run started by a service token records the delegating human
  separately from the service identity.
- A resource in another organization, a removed organization, or a project
  outside the active organization returns 404 so the API does not reveal that it
  exists. A visible resource without the required permission returns 403. Denied
  requests are recorded in the security audit trail. Security-relevant
  organization and membership changes are audited.

The UI uses the permissions returned by `GET /api/auth/me` to show or hide
actions. The **Organizations** page manages organization creation, active
organization switching, profiles, lifecycle, members and roles, invitations,
ownership transfer, service identities and agents. Human users can switch the
active organization from the header selector; the active organization filters
projects and work routes. Service identities support create, profile and role
updates, project roles, token rotation and revocation; agent-linked identities
are managed in the Agents section.

## Change the owner password

The owner can change the password without deleting data:

```bash
curl -sS -X POST https://192.168.1.20:5180/api/auth/password \
  -H "Content-Type: application/json" \
  -H "X-CSRF-Token: <csrf>" \
  --cookie "sf_session=<session>; sf_csrf=<csrf>" \
  -d '{"currentPassword":"<old>","newPassword":"<12+ characters>"}'
```

A wrong current password returns 401 and changes nothing. A new password shorter
than 12 characters returns 400. On success the host keeps the caller's session
and writes a `password_change` line to `data/auth.log`. For the owner account,
the change revokes every other active session and paired device, including
sessions of additional users. For an additional user, it revokes that user's
other sessions. Bearer tokens are not revoked. Additional users can use the
same route to change their own password.

Authentication events go to `data/auth.log` as JSON lines: time, event, actor or
device, remote address and result. Owner setup, login, lockout, password change,
owner reset, token creation and revocation, and pairing each write a line. No password, token, cookie or key
is recorded. The file survives a restart, and it rotates to `auth.log.1` at 1 MB
so a noisy client cannot fill the disk. The same security-relevant events are
recorded in the separate security audit trail (`data/audit.db`), which adds a
hash chain, restricted query/export scopes, integrity verification and dedicated
backup/restore; see
[Platform security audit service](design/security-audit.md).

## Remote MCP endpoint and OAuth

In Network mode the host exposes the MCP Streamable HTTP endpoint at `/mcp`.
Local mode does not map `/mcp`. The endpoint uses OAuth 2.1 authorization code
with PKCE S256, human login and consent, and organization-bound tokens. Only
`read` and `run` scopes are issued; `admin`, `approve`, and audit scopes are
never allowed for MCP.

Configure each MCP client in `data/oauth-clients.json`. The file is private
host data and holds no client secrets. For example:

```json
{"clients":[{"clientId":"my-mcp-client","clientName":"My MCP Client","redirectUris":["http://127.0.0.1:9999/callback"],"scopes":["read","run"]}]}
```

Redirect URIs must match exactly and use HTTPS or a loopback HTTP address. The
client needs a public-client OAuth flow with PKCE S256. Discovery metadata is at
`/.well-known/oauth-protected-resource`, `/.well-known/oauth-protected-resource/mcp`,
and `/.well-known/oauth-authorization-server`. The resource and audience is
`https://{host}/mcp`; the authorization server is `https://{host}`. Endpoints
are `/oauth/authorize`, `/oauth/login`, `/oauth/token`, and `/oauth/revoke`.

- Authorization codes expire after five minutes and are single use.
- MCP access tokens expire after 15 minutes and are accepted only on `/mcp`.
  They are rejected by `/api` and cannot be used as ordinary bearer tokens.
- Tokens are bound to the active organization and user session used at consent,
  and subject to the same roles and scopes as other credentials. The consent
  form binds the displayed organization; if the active organization changes
  before approval, the request is refused.
- Remote MCP uses human login and consent; service identity tokens are not used
  for the OAuth flow.
- Revoking a token with `POST /oauth/revoke` stops new `/mcp` calls immediately.
- Consent, authorization, token issuance, revocation and `/mcp` requests fail
  closed with 503 when the security audit store is unavailable.

For each `/mcp` request, the host validates the MCP token and creates a
short-lived two-minute `sf_del_...` delegation for `/api` with the same user,
organization, roles, and scopes. It sends that delegation only to the optional
Python MCP adapter over a loopback-only bridge, never the MCP token and never a
runtime admin token, and revokes the delegation when the request finishes.
The host starts the bridge on a random loopback port when a Python runtime is
available (bundled sibling `python/`, `STORYFORGE__PYTHON`, or a repository
virtual environment). The bridge requires a per-start secret and loopback Host,
rejects Origin headers, and caps bodies at 1 MiB. `/mcp` returns 503 when the
bridge is unavailable.

`/mcp` requires POST, `MCP-Protocol-Version: 2026-07-28`, `Accept` containing
both `application/json` and `text/event-stream`, and JSON content. GET returns
405. Requests are limited to 1 MiB, 120 per token per minute by default, and 60
seconds by default. Host and Origin checks still apply; authentication failures
return 401 with `WWW-Authenticate` protected-resource metadata. Requests,
denials, and token events are recorded in the security audit trail without
credentials.

## Remote runtime credentials and audit

A remote Python runtime is a separate trust boundary. It must use HTTPS with a
certificate the host trusts, `INFERENCE_AUTH_ENABLED=true`, TLS files and the
host's `capabilities/public-keys.json` as
`INFERENCE_CAPABILITY_PUBLIC_KEY_FILE`. The host sends two scoped bearer keys:

- `STORYFORGE__INFERENCE__BEARERTOKEN` (`inference` scope) for workflow steps,
  artifact reads, readiness and other inference/read calls.
- `STORYFORGE__INFERENCE__ADMINBEARERTOKEN` (`admin` scope) for proxied provider
  settings, model load/unload, connection verification, credentials and
  diagnostics. When unset, the host falls back to the bearer token for older
  single-key deployments.

The runtime rejects an inference key on `/v1/admin/*` with HTTP 403. Both
runtime clients refuse automatic HTTP redirects so a redirect cannot re-send a
key or prompt body. Keep both keys in an owner-only environment file or service
account environment, rotate one key at a time and revoke the old key after the
host restart.

To deliver runtime security and admin audit events over the network, enable
the host's authenticated audit TLS listener with `STORYFORGE__AUDIT__REMOTEURL`
(or `StoryForge:Audit:RemoteUrl`) as an HTTPS URL on a Network mode port that
differs from the host web port. It binds the host bind address, reuses the host
TLS certificate, requires the runtime producer token and accepts only the
configured Host; browser Origin headers are refused. On the runtime set
`INFERENCE_AUDIT_SERVICE_URL`, `INFERENCE_AUDIT_SERVICE_TOKEN` and
`INFERENCE_AUDIT_SERVICE_CA_FILE` (a copy of `data/certs/ca.crt` or a CA that
signed the host certificate). Runtime admin events record the runtime service
actor and, when the host proxies the action, the authenticated human, agent or
service caller in `delegation`. Without the remote URL, keep runtime audit
unset and accept that remote runtime admin changes are not delivered to the
host audit store. Never expose `audit-runtime-token.json` or copy it to logs or
clients. See [Platform security audit service](design/security-audit.md),
[Install, upgrade and roll back](install-and-upgrade.md#remote-runtime-and-host-access)
and the [self-hosted deployment guide](deployment-guide.md#remote-runtime).

## Trust boundary

The host is meant for a trusted local network such as a home or studio LAN. It
is not a public service:

- The certificate comes from a local CA. A paired Android or iOS app pins the
  confirmed leaf SHA-256 fingerprint, so the paired device does not need to
  install `ca.crt` for the host UI and API traffic. Desktop browsers still need
  to trust `ca.crt`. A mismatched host certificate stops the connection and
  shows recovery guidance; certificate rotation needs a new pairing.
- The installation owner is the only account with installation and audit
  authority. Additional human users and service identities act through
  organization and project roles. Organizations, membership, roles, invitations,
  lifecycle, service identities and agents are managed in the **Organizations**
  page. There is no real-time shared editing or cloud sharing.
- Login and pairing counters are shared through `data/rate-limits.db` and
  survive a host restart. The file stores only a SHA-256 hash of each key, not
  the raw address. `web --reset-owner` clears the stored counters; a normal
  restart does not. The authentication log keeps the earlier failures.
- Network mode accepts `0.0.0.0` and `::` as a bind address. That listens on
  every interface on the machine. The host logs a warning at startup for this
  configuration and `scripts/preflight.py` warns about it. Prefer one explicit
  LAN or private-network address and use an all-interface bind only when every
  network on the machine is trusted.
- Network mode is meant for a trusted LAN or a private network or VPN. A
  self-hosted host on a reachable private network is supported when the user
  turns on Network mode on purpose. Cloud access, a public CA, a reverse proxy
  that forwards plain HTTP, and opening the host to the public internet are out
  of scope for this release. A reverse proxy must forward HTTPS to the host,
  because the host does not accept `X-Forwarded-*` headers in v1. Anonymous
  and login/pairing rate-limit keys use the accepted socket address, so all
  clients behind a proxy share those buckets and failure locks. Do not add a
  router port forward for the host or runtime. See the threat model and risk
  register in
  [`design/deployment-topologies.md`](design/deployment-topologies.md).
- The `data` directory holds the owner and user password hashes, roles,
  service identities, sessions, tokens, OAuth client configuration
  (`oauth-clients.json`), OAuth authorization codes, MCP tokens and delegations,
  the certificate password file and the security audit data (`audit.db`, `audit-runtime-token.json`,
  `audit-service.json`) and the persistent login/pairing limiter state
  (`rate-limits.db`). Treat it as private data.

To reset the owner account and start setup again, stop the host and run:

```bash
StoryForge.App web --data data --reset-owner
```

This removes the owner account, additional users and login records,
organizations, role assignments, service identities, service-identity tokens,
sessions, ordinary API tokens, OAuth authorization codes, MCP tokens, MCP
delegations, pairing codes, connection records, project connection grants and
project connection defaults. It keeps the operator client file
`data/oauth-clients.json`, project records,
`runs.db`, artifacts, the local owner user record and the local owner's
preferences; the next setup links to `user_local_owner`. Project records owned
by removed users or organizations stay stored but are not visible to the new
owner. Secrets in a separate runtime vault and the separate audit service,
including its credentials and `audit.db`, are not changed by this command. The
persistent login and pairing counters in `rate-limits.db` are cleared. The
command prints a new setup token and exits. Start the host normally to complete
setup.
Remove `data/certs` only when the certificate must change. When stdout is
redirected to a log, the host writes the setup token to `data/setup-token`
instead, with owner-only permissions, and removes the file after setup.
