# Network security mode

The host has two access modes. The default is **local**. **Network** mode lets a
tablet or another computer on the same network use the host. Network mode adds a
sign-in, TLS and paired devices. Organizations, roles and service identities are
defined in [`design/organization-rbac.md`](design/organization-rbac.md); they do
not add cloud access.

## Modes

| Mode | Bind address | Sign-in | TLS |
|---|---|---|---|
| `local` (default) | Loopback only | No | No |
| `network` | Loopback or a LAN address | Owner login or paired device | Yes |

Local mode keeps the behaviour of earlier releases. A non-loopback bind is
refused, so the workflow API cannot be exposed by accident.

Each request acts for one user or service identity. Local mode resolves the
local owner user `user_local_owner`. In Network mode the owner session, paired
device session or bearer token resolves to the user linked to that credential;
a service token resolves to its service identity and delegating user.
`GET /api/auth/me` returns `userId`, `displayName`, `permissions`,
`principalType`, `serviceIdentityId`, `delegatedByUserId` and visible
`organizations`. A project in another organization, or one the principal cannot
see, is reported as not found (404). A visible project without the required
permission returns 403.

Network mode is stricter:

- It refuses to start until an owner account exists and a certificate is
  available.
- Requests need a session cookie or a bearer token, except the public routes:
  setup, login, pairing, `/api/health`, `/api/health/ready/summary`, `/api/info`
  and `/openapi.app.json`. `/api/health/ready` needs the `read` scope.
- `GET /api/health/ready/summary` is the public readiness summary for the
  connect and login screens. It returns only `{"status":"ready"}` or
  `{"status":"degraded"}`. It does not return check names, check details,
  paths or secrets. The host caches the result for five seconds and shares one
  evaluation across concurrent callers, so unauthenticated calls cannot
  multiply database and runtime checks. The full component checks remain at
  `GET /api/health/ready` behind `read`.
- Host and Origin are checked on every request. A DNS name that does not belong
  to the host is refused, and a change from another origin is refused.
- A change from a browser needs the `X-CSRF-Token` header that matches the
  `sf_csrf` cookie and the session.
- JSON request bodies are limited to 1 MiB by default. File uploads are
  limited to 25 MiB.
- A failed login locks that client address for a short time.
- Responses carry HSTS, and HTML also carries `X-Content-Type-Options: nosniff`,
  `X-Frame-Options: DENY` and a CSP that blocks framing, objects and foreign
  scripts.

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

Bearer tokens for scripts are created at `POST /api/auth/tokens` with any
`admin`-scoped session or token. A token carries `read`, `run`, `approve` or
`admin`, and can carry the separate audit scopes `audit-read`, `audit-export`
and `audit-admin` when explicitly requested:

- `read`: list packages and runs.
- `run`: start and cancel a run. Also includes `read`.
- `approve`: approve, reject or request changes at an approval gate.
- `admin`: manage devices, tokens and pairing, and decide any run. Also includes
  `run` and `approve`.
- `audit-read`: read the security audit trail and check its integrity. Does not
  include `admin` or any write scope.
- `audit-export`: export audit events as NDJSON. Also includes `audit-read`.
- `audit-admin`: change audit retention and use every audit operation. Also
  includes `audit-export` and `audit-read`; does not grant ordinary `admin`.

Ordinary `admin` does not imply any audit scope. The owner login session and
local mode have all scopes; a paired device or bearer token needs an audit
scope granted on purpose. Audit access is itself recorded.

A paired device gets the scopes the owner chooses. The default is `read` and
`run`, so a tablet can start a run but cannot approve it, and cannot create more
devices or tokens unless the owner grants `approve` or `admin` on purpose.

A new token expires after 90 days by default. Pass `expiresInDays` (1 to 3650)
when creating it to choose another period. A token issued before expiry was added
has no expiry and does not expire. The token list shows `expiresAt` and
`lastUsedAt`, so an unused token is easy to find. An expired token gets 401.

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
than 12 characters returns 400. On success the host keeps the caller's session,
revokes every other owner session and paired device, and writes a
`password_change` line to `data/auth.log`. Bearer tokens are not revoked.

Authentication events go to `data/auth.log` as JSON lines: time, event, actor or
device, remote address and result. Owner setup, login, lockout, password change,
owner reset, token creation and revocation, and pairing each write a line. No password, token, cookie or key
is recorded. The file survives a restart, and it rotates to `auth.log.1` at 1 MB
so a noisy client cannot fill the disk. The same security-relevant events are
recorded in the separate security audit trail (`data/audit.db`), which adds a
hash chain, restricted query/export scopes, integrity verification and dedicated
backup/restore; see
[Platform security audit service](design/security-audit.md).

## Trust boundary

The host is meant for a trusted local network such as a home or studio LAN. It
is not a public service:

- The certificate comes from a local CA. A paired Android or iOS app pins the
  confirmed leaf SHA-256 fingerprint, so the paired device does not need to
  install `ca.crt` for the host UI and API traffic. Desktop browsers still need
  to trust `ca.crt`. A mismatched host certificate stops the connection and
  shows recovery guidance; certificate rotation needs a new pairing.
- There is one owner account. There are no roles, sharing or per-user data.
- The login limiter is in memory. A host restart clears every lockout; the
authentication log keeps the earlier failures.
- Cloud access, a public CA and remote access from outside the LAN are out of
  scope for this release.
- The `data` directory holds the owner password hash, sessions, tokens, the
  certificate password file and the security audit data (`audit.db`,
  `audit-runtime-token.json`, `audit-service.json`). Treat it as private data.

To reset access, stop the host and run:

```bash
StoryForge.App web --data data --reset-owner
```

This removes the owner, sessions, tokens and pairings, keeps `runs.db` and the
artifacts, prints a new setup token and exits. Start the host normally to
complete setup. Remove `data/certs` only when the certificate must change. When
stdout is redirected to a log, the host writes the setup token to
`data/setup-token` instead, with owner-only permissions, and removes the file
after setup.
