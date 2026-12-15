# Provider credentials: process environment only

**Status:** Decided in issue #428.

## Decision

Provider API keys and tokens live only in the process environment of the
Python inference service. The deployment's optional `.env` file is read as
environment at startup, like the other documented credentials. The service
does not store a provider credential in `data/inference.db`,
`/v1/admin/config`, logs, run records, artifacts or exported configuration.
Run records and artifacts store workflow inputs, outputs and diagnostics, not
runtime settings or provider keys.

Runtime settings stay in `data/inference.db`. Provider keys come from
`INFERENCE_COLIBRI_API_KEY`, `INFERENCE_OPENAI_API_KEY` and
`INFERENCE_INTEGRATIONS_<ID>__API_KEY`. Changing a key needs an environment
change and a service restart.

## Why

`data/inference.db` once held `openai.api_key` in clear text on this host. The
key was cleared, but a key on disk must be treated as exposed. Copies and
backups carry it, and a failed start could save the environment key before
validation failed. Keeping credentials out of SQLite removes that at-rest
exposure and makes the environment the single credential source.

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
  a stored key never overrides the environment.
- `GET /v1/admin/config` shows `********` for a set legacy `colibri.api_key` or
  `openai.api_key`; each integration entry reports `api_key_set` and never
  returns the key.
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
backup), revoke it at the provider, issue a new key and set it only in the
service environment. The next successful start removes the stored field after
validation. Verify the host database contains no provider credential before
closing the incident.

## Moving a keyed provider

To move a provider whose key comes from the environment: disable it, stop the
service, unset its environment key and start it, move the endpoint, stop and set
the new environment key, start, test the new endpoint, then enable the provider.
`PUT /v1/admin/config` rejects a plaintext key.
