# Provider credentials: managed vault with deprecated environment fallback

**Status:** Decided in issue #428; managed vault added in issue #703; write-only
credential API and host proxy added in issue #705; migration and deprecation
guidance updated in issue #706; vault-only user connection secret references
and additive installation-default mappings added in issue #708; project
connection defaults added in issue #719; run-start connection selection and
per-attempt capability authorization added in issue #715.

## Decision

Provider API keys and tokens resolve from the managed encrypted vault first,
then from the process environment of the Python inference service. The managed
vault stores encrypted entries under the `secrets/` directory anchored to
`data/inference.db`; it never stores a key in the SQLite runtime document,
`/v1/admin/config`, logs, run records, artifacts or exported configuration. The
deployment's optional `.env` file is read as environment at startup, like the
other documented credentials. Run records and artifacts store workflow inputs,
outputs and diagnostics, not runtime settings or provider keys.

Runtime settings stay in `data/inference.db`. Environment credentials come from
`INFERENCE_OPENAI_API_KEY` and `INFERENCE_INTEGRATIONS_<ID>__API_KEY`;
`INFERENCE_INTEGRATIONS_<ID>__TOKEN` is
accepted as an alias at runtime and maps to `api_key`. Environment fallback
remains a supported headless path, but it is deprecated after managed migration
and will be removed in a future release. No removal date is fixed in issue
#706. In the running service, using an environment credential logs one non-secret
deprecation warning per definition; an operator should move the key into the
managed vault, verify it, then unset the old variable. The service never copies
environment values into the vault at startup. A managed credential wins over an environment
credential; the service warns when both exist and warns again when removing the
managed credential exposes the environment credential. An unreadable vault
fails closed instead of falling back to the environment. The old
`DEEPGRAM_API_KEY` variable was removed in issue #706; Deepgram reads only
`INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY` and its `__TOKEN` alias.

A write-only `PUT /v1/admin/integrations/{integration_id}/credential` sets
`{"api_key": "..."}` or removes the managed key with `{"api_key": null}`. It
requires the `admin` scope, rejects unknown fields, blank values and invalid
integration ids, audits actor metadata without logging bodies or secrets, and
returns only non-secret status (`api_key_set`, `api_key_source`,
`restart_required`, `warning`). A credential change applies to providers and
media on the next request without a restart, reports `restart_required: false`
for the change, and verification uses the live credential immediately with no
separate candidate-key probe. For inference providers, the host proxy
`PUT /api/settings/providers/{providerId}/credential` accepts `{"apiKey": ...}`
or `{"apiKey": null}`, forwards only that field in memory with the runtime admin
token, needs host `admin` scope and Network CSRF, and never persists, logs or
echoes the value. Media definitions have no host-proxy or Settings → Providers
credential route; use the runtime endpoint directly.

## User service connections (issue #708)

User service connections use the same managed vault, vault only. A user
connection has a non-secret `secretRef` derived from its connection id,
`connection-<connectionId>`; the secret value exists only in the encrypted
vault. The runtime `GET`/`PUT /v1/admin/connections/{connectionId}/credential`
route reports or writes the vault entry and returns only non-secret status
(`api_key_set`, `api_key_source`, `restart_required`, `warning`). The host proxy
`PUT /api/connections/{connectionId}/credential` accepts `{"apiKey": ...}` or
`null`, forwards only that field in memory, and never persists, logs or echoes
the value. A managed connection change applies live. User connections have no
environment fallback: the environment policy refuses `INFERENCE_CONNECTIONS_*`,
a missing vault entry refuses use, and an unavailable or corrupt vault fails
closed. `POST /api/connections/{connectionId}/verify` asks the runtime to
resolve the vault secret only inside the runtime and send the definition's
declared health route; the host stores only a non-secret pass/fail summary and
updates `verifiedAt` only on a pass. The runtime never returns or logs the key
or account header, and connection `publicConfig` accepts only fields declared
by the service kind's integration definition.

Installation defaults map additively to one `owner_user_id = NULL` connection
row per keyed integration whose `secretRef` is the existing definition id. They
keep the managed-then-deprecated-environment provider credential path and remain
managed through provider settings; no secret is copied. Project grants store
only connection id, service kind and allowed operations, and disabling a user
connection revokes its grants. Host backups remove connection, grant and
project-default rows from the archived `app.db` copy; the vault and its key
stay excluded. The runtime `ConnectionSecretService.resolve` provides
vault-only resolution for connection ids. Run start resolves each declared step
service to a project connection grant or an installation default, the host
re-checks the grant before each attempt and issues a capability token, and the
runtime resolves the vault secret only inside the runtime. For a user
connection, a missing or revoked grant, an unavailable vault or a failed
connection refuses use; there is no fallback to another connection or
installation default. Project connection defaults select the connection for a
service kind when a run does not name one. A future explicit encrypted vault
export/restore remains a documented follow-up only.

## Calendar connection secrets

Google Calendar OAuth secret bundles use the same managed vault. The runtime
keeps them under a fixed-length `calendar-<sha256>` vault entry derived from
sanitized organization and connection segments, so the host still stores only
the opaque `vault://calendar/{org}/{conn}` reference. Admin-only routes
`PUT /v1/admin/calendar/connections/{organization_id}/{connection_id}/secret`
(set or remove with `{"secret": ... | null}`) and
`POST .../secret/resolve` (return one bundle for host provider dispatch only)
back the host `RuntimeCalendarSecretVault` adapter. The update route audits
only set/removed status and never returns or logs the secret. Calendar
connections have no environment fallback; an unavailable, corrupt or missing
vault entry fails closed. The resolve route returns the bundle only to the
trusted host over the runtime admin boundary and must never be exposed through
the host API.

## Operations integration connection secrets

Operations integration connection secrets use the same managed vault, vault
only, with no environment fallback. A connection stores the canonical reference
`vault://integrations/{organizationId}/{connectionId}`; the runtime derives a
fixed-length `connection-integration-<sha256>` vault entry from the validated
organization and connection segments. Creating a connection with a blank or
omitted `secretReference` selects that canonical reference. A custom reference
fails closed unless it matches the canonical form for the connection.

Admin-only runtime routes back the host `RuntimeIntegrationSecretResolver`, which resolves only when the reference names
the same organization and connection as the request:
`PUT /v1/admin/integrations/connections/{organization_id}/{connection_id}/secret`
sets or removes one secret with `{"secret": "..." | null}` and returns only
non-secret status; `POST .../secret/resolve` returns the secret only to the
trusted host over the runtime admin boundary. The update route audits
`integration.secret.updated` with set/removed status and never logs or returns
the secret. The resolve route must never be exposed through the host API. An
unavailable, corrupt or missing vault entry, a mismatched organization or a
nonsecret reference fails closed; inbound verification or dispatch records
`secret.unavailable` or fails the action visibly.

Migration from the retired `STORYFORGE_INTEGRATION_SECRET_*` environment
variables: update an existing connection's `secretReference` to the canonical
reference if it is not already canonical, write the value through the runtime
admin `PUT` route (or rotate it), and restart or retry as needed. Remove the old
environment variables after migration. Existing environment values are no
longer read and do not fall back.

## Why

`data/inference.db` once held `openai.api_key` in clear text on this host. The
key was cleared, but a key on disk must be treated as exposed. Copies and
backups carry it, and a failed start could save the environment key before
validation failed. Keeping credentials out of SQLite removes that at-rest
exposure. The managed vault gives operators rotation without a restart while
keeping the environment fallback for existing deployments during migration.

The other options were rejected:

- Runtime configuration document: copies the key into plain SQLite and its
  backups.
- OS key store: not portable across the supported Windows, Linux and macOS
  hosts, and it adds a platform dependency to the Python service.

## Migration from environment

Migration is manual re-entry only. There is no automatic startup copy and no
new CLI, API or UI import action.

1. Store the same key in the managed vault. For an inference provider, open
   Settings → Providers and save the key, or call the host proxy
   `PUT /api/settings/providers/{providerId}/credential` with
   `{"apiKey": "..."}` or the runtime endpoint
   `PUT /v1/admin/integrations/{integration_id}/credential` with
   `{"api_key": "..."}`. Media definitions (`deepgram-aura-2`,
   `openai-images`, `together-images`) have no Settings → Providers or
   host-proxy credential route; use only the runtime admin endpoint directly.
   The write is write-only and takes effect on the next provider or media
   request without a restart. `api_key_source` becomes `managed`; an
   environment value that is still set is ignored with a warning.
2. Verify the live credential. For an inference provider, call
   `POST /v1/admin/integrations/{integration_id}/verify` or use the Settings →
   Providers Verify action; verification uses the managed credential with no
   separate candidate-key probe. Media definitions have no network verification
   route; check `api_key_source` and `api_key_set`, then make a test media
   request or check `/v1/capabilities` availability.
3. Unset the old environment variable and restart when convenient so the
   process no longer receives it. The managed key stays active. A restart is
   needed only for runtime-configuration changes, environment-only key changes
   or when status reports `restart_required` (for example another process
   changed the vault).

The migration flow reports only non-secret integration id, status, source and
warnings; it never displays or logs a key. The service never copies an
environment value into the vault.

## Precedence, fallback and failure

- Managed credential > environment credential > unset. The admin and
  integration views report `api_key_source` and never return the key.
- When both a managed entry and an environment value exist, the managed entry
  wins. The status carries a non-secret warning that the environment value is
  ignored; the service logs one warning per definition id without the value.
- Removing the managed entry applies live and reveals a remaining environment
  value, with a non-secret warning. Environment fallback is deprecated; move
  the key back to the vault or complete migration rather than relying on it.
- A corrupt, unreadable or wrong-key vault fails closed at startup and on
  reads. It never silently falls back to the environment, and errors name only
  the vault path, never a secret value.
- Legacy names: `INFERENCE_INTEGRATIONS_<ID>__TOKEN` remains an alias for
  `INFERENCE_INTEGRATIONS_<ID>__API_KEY`. `DEEPGRAM_API_KEY` is no longer read.
- Headless deployments with environment credentials still work without a
  vault, with the deprecation warning, until the fallback is removed in a
  future release.

## Backup and export

Vault data and key material under `data/secrets/` are excluded from host
backups, project backups, project exports and diagnostics bundles. They are
outside project and artifact roots and are not part of an exported
configuration. Ordinary backups do not copy or restore managed keys. Do not
copy or archive the vault files or the vault key as an ad-hoc backup.

A future explicit encrypted vault export/restore feature is a documented
follow-up only. It is not implemented in issue #706, has no route or CLI
command, and is not an existing backup path.

## Behavior

- Startup checks the environment policy before opening SQLite or seeding a
  document. The first document is validated before its first save.
- Runtime document version 7 drops an unrecognised top-level object section
  (for example, one left by a removed provider integration), and version 6
  migration removes stored provider credentials when an older document is read. A current document that somehow contains a key is
  also sanitized on load. The sanitized document is saved only after validation,
  and a stored key never overrides the managed vault or the environment.
- `GET /v1/admin/config` shows `********` for a set legacy `openai.api_key`; each
  integration entry reports `api_key_set`,
  `api_key_source`, `restart_required` and `warning`, and never returns the key.
- `PUT /v1/admin/config` rejects a non-placeholder provider key with
  `invalid_request` and the setting path. The placeholder and `null` are
  accepted as no-ops and are never written.
- Logs, run records, artifacts and exported configuration never contain a
  provider key. Logs do not include credential values, including when a stored
  key is rejected or removed. Environment credential resolution logs one
  non-secret deprecation warning per definition, naming only the definition id.
  The desktop host stores no provider key either.
- The OpenAPI `RuntimeConfig` schema keeps the legacy key fields so a `GET` can
  show a placeholder and a client can echo it; only the placeholder or `null`
  is accepted on `PUT`, and a plaintext value is rejected with
  `invalid_request`.

## SQLite residue

Removing a credential field is a logical change in SQLite. Old bytes can remain
in free pages, WAL files or sidecars until those files are rewritten; the
migration does not VACUUM the database. Treat any key ever stored in the
database or a copy as exposed and rotate it. If a stored document fails
validation, the sanitized document is not saved and the key remains on disk
until the operator fixes the document and restarts.

## Rotation

If a key may have been stored in `data/inference.db` (including an old copy or
backup), revoke it at the provider, issue a new key and set it in the managed
vault through the credential endpoint or in the service environment. The next
successful start removes the stored field after validation. Verify the host
database contains no provider credential before closing the incident. A managed
key rotates live on the next provider or media request; an environment-only key
still needs an environment change and a service restart, and environment keys
are deprecated. Prefer the managed vault for rotated keys.

## Moving a keyed provider

To move a provider whose key comes from the environment, migrate the key to the
managed vault first with the sequence above, or disable it, stop the service,
unset its environment key and start it, move the endpoint, stop and set the new
environment key, start, test the new endpoint, then enable the provider. A
managed key can stay in the vault across the same endpoint move rules.
`PUT /v1/admin/config` rejects a plaintext key; use the credential endpoint.
