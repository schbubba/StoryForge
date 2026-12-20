# M8: Security and Runtime Configuration (milestone #9) — Capability and Coverage Summary

**Status:** Historical snapshot. Implementation complete and milestone #9 is
closed. This is the security and runtime configuration milestone, which reused
the M8 label; it is separate from tools and distribution (milestone #8). This
summary records the delivered Python service code and local test coverage;
later changes are noted below. Required CI checks are confirmed on the pull
request before merge.

## What M8 delivered

- **SQLite runtime configuration (#131).** Runtime settings are read from
  `data/inference.db` (or `INFERENCE_DATABASE_PATH`). At M8 they were seeded from
  the existing `INFERENCE_*` environment variables and `.env` on first start. The
  environment policy changed later: on an empty database the runtime defaults are
  now written once, the environment does not seed them, and it refuses any variable
  that is not a bootstrap value or a credential. Infrastructure values — bind
  address, logging, database path and authentication bootstrap — always come from
  the process environment. The database uses WAL, a versioned schema and
  owner-only file permissions where supported; on Windows an explicit owner-only
  DACL covers the database, WAL, SHM and rollback journal. Invalid stored values
  fail startup with the failing setting named. At M8, provider API keys were read
  only from the process environment and stored keys were removed on load. Provider
  keys now resolve from the managed encrypted vault first with a deprecated
  environment fallback; see [provider credentials](design/provider-credentials.md). The
  database carries runtime settings and API-key hashes, not provider keys.
- **API-key authentication (#134).** Authentication is opt-in with
  `INFERENCE_AUTH_ENABLED`. Keys carry `read`, `inference` or `admin` scopes, are
  stored only as SHA-256 hashes, and are compared with `hmac.compare_digest`.
  A one-time bootstrap token seeds the first admin key when the table is empty;
  afterwards it is ignored. `/v1/health` stays public. Missing, unknown and revoked
  tokens return the same `401 unauthorized` envelope with `WWW-Authenticate: Bearer`;
  insufficient scope returns `403 forbidden`. `GET /v1/auth/me` describes the
  calling key.
- **Admin endpoints (#132).** `GET`/`PUT /v1/admin/config` read and update the
  persisted configuration; set provider secrets show as a placeholder and are
  never returned, and a plaintext key update is rejected. `GET`/`POST /v1/admin/keys` and
  `DELETE /v1/admin/keys/{key_id}` list, create and revoke keys. The created token is
  returned exactly once. All five operations require the `admin` scope, and config
  updates report whether a restart is required.
- **Contract and client.** The OpenAPI document now publishes the Bearer security
  scheme, auth route, admin routes and runtime-config/key schemas. The committed
  Kiota client was regenerated and its path/model/enum contract tests were updated.

## Verification

- Python unit suite: 241 passed, 1 skipped.
- `ruff check src tests`: clean.
- OpenAPI export succeeds; generated C# client builds.
- Client tests: 30 passed; contract tests: 6 passed; stub-server tests: 4 passed.
- StoryForge tests: 969 passed.

## Limits

- Authentication is opt-in and has no rate limiting. The service should still sit
  behind the .NET application or a trusted network.
- Configuration changes are persisted but applied only on restart; providers are
  constructed during startup.
- The SQLite file contains runtime settings and key hashes, not provider keys, so
  it is still a credential store even though only hashes are kept for API keys.
- No live inference engine was used for M8. This work changes configuration,
  persistence and request admission, not provider execution.
- The reusable .NET client sends `StoryForge:Inference:BearerToken` when configured.
  The generated Kiota client does not add the header itself.
