# Provider credentials: managed vault with environment fallback

**Status:** Decided in issue #428; managed vault added in issue #703; write-only
credential API and host proxy added in issue #705.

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
`INFERENCE_COLIBRI_API_KEY`, `INFERENCE_OPENAI_API_KEY` and
`INFERENCE_INTEGRATIONS_<ID>__API_KEY`. Environment fallback stays supported
indefinitely. A managed credential wins over an environment credential; the
service warns when both exist and warns again when removing the managed
credential exposes the environment credential. An unreadable vault fails closed
instead of falling back to the environment.

A write-only `PUT /v1/admin/integrations/{integration_id}/credential` sets
`{"api_key": "..."}` or removes the managed key with `{"api_key": null}`. It
requires the `admin` scope, rejects unknown fields, blank values and invalid
integration ids, audits actor metadata without logging bodies or secrets, and
returns only non-secret status (`api_key_set`, `api_key_source`,
`restart_required`, `warning`). A credential change applies to providers and
media on the next request without a restart, reports `restart_required: false`
for the change, and verification uses the live credential immediately with no
separate candidate-key probe. The host proxy
`PUT /api/settings/providers/{providerId}/credential` accepts `{"apiKey": ...}`
or `{"apiKey": null}`, forwards only that field in memory with the runtime admin
token, needs host `admin` scope and Network CSRF, and never persists, logs or
echoes the value.

## Why

`data/inference.db` once held `openai.api_key` in clear text on this host. The
key was cleared, but a key on disk must be treated as exposed. Copies and
backups carry it, and a failed start could save the environment key before
validation failed. Keeping credentials out of SQLite removes that at-rest
exposure. The managed vault gives operators rotation without a restart while
keeping the environment fallback for existing deployments.

The other options were rejected:

- Runtime configuration document: copies the key into plain SQLite and its
  backups.
- OS key store: not portable across the supported Windows, Linux and macOS
  hosts, and it adds a platform dependency to the Python service.

## Behavior

- Startup checks the environment policy before opening SQLite or seeding a
  document. The first document is validated before its first save.
- Runtime document version 6 removes stored provider credentials when an older
  document is read. A current document that somehow contains a key is also
  sanitized on load. The sanitized document is saved only after validation, and
  a stored key never overrides the managed vault or the environment.
- `GET /v1/admin/config` shows `********` for a set legacy `colibri.api_key` or
  `openai.api_key`; each integration entry reports `api_key_set`,
  `api_key_source`, `restart_required` and `warning`, and never returns the key.
- `PUT /v1/admin/config` rejects a non-placeholder provider key with
  `invalid_request` and the setting path. The placeholder and `null` are
  accepted as no-ops and are never written.
- Logs, run records, artifacts and exported configuration never contain a
  provider key. Logs do not include credential values, including when a stored
  key is rejected or removed. The desktop host stores no provider key either.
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
still needs an environment change and a service restart.

## Moving a keyed provider

To move a provider whose key comes from the environment: disable it, stop the
service, unset its environment key and start it, move the endpoint, stop and set
the new environment key, start, test the new endpoint, then enable the provider.
A managed key can stay in the vault across the same endpoint move rules.
`PUT /v1/admin/config` rejects a plaintext key; use the credential endpoint.
