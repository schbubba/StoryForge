# Hosted shared state and runtime admission

Status: implemented for Phase 3 issues #1485 and #1487 on 2027-01-02. The
stores are in `CronusFlow.HostedData` under `State/` and are disabled by
default. Self-hosted mode keeps its process-local stores and has no dependency
on these tables.

## Explicit scope

Every row is tagged with either a tenant scope (`organization_id`, verified
server-side) or a closed server-owned trusted tag. `HostedSharedScope` rejects
missing scopes, client-supplied organization ids and unknown trusted tags.
Wrong-tenant requests fail closed and never see another tenant's rows.

## Shared stores

- `HostedIdempotencyStore` stores a hashed key in
  `hosted_shared_idempotency_keys` with an atomic claim, request fingerprint
  check, 24-hour retention and a short claim lease. A duplicate with the same
  fingerprint replays the first response. A fingerprint mismatch fails closed.
  A crashed claim is recoverable after lease expiry.
- `HostedRateLimitStore` stores fixed-window counters in
  `hosted_shared_rate_limits` keyed by scope, policy and a hashed
  principal/route/job partition. Windows start at the first request, match the
  existing host limiter semantics, and count rejected requests for audit.
- `HostedOAuthStateStore` stores only the hashed OAuth state in
  `hosted_shared_oauth_states` with provider, user, redirect URI, callback
  origin, return route, nonce, encrypted PKCE verifier and expiry. The PKCE
  verifier is AES-GCM encrypted at rest with the shared server key from
  `CRONUSFLOW_HOSTED_OAUTH_STATE_CODE_VERIFIER_KEY`; a missing or invalid key
  fails closed when OAuth shared state is enabled. Consume is atomic once
  across hosts; replay, expiry and binding mismatch fail closed.
- `HostedSharedLeaseStore` and `HostedSchedulerLockStore` store tenant-tagged
  leased claims in `hosted_shared_leases` with renewal, owner-fenced release,
  takeover after expiry and expired-lease recovery.
- `HostedMergeEventStore` stores merge/event deduplication state in
  `hosted_shared_merge_events`: one host claims an event key, a duplicate gets
  `Duplicate` or `InProgress`, retryable failure releases the claim and a
  non-retryable failure is terminal.
- `HostedRuntimeAdmissionService` stores per-tenant leased slots in
  `hosted_shared_admission_slots`, enforcing concurrency caps across hosts,
  renewing and releasing by owner/admission id, and recovering expired slots.

All mutating state changes use a transaction-owned SQL Server application lock
per logical key, so two host processes cannot both win a duplicate request or
limit race. Tables contain no prompts, secrets or raw provider content.

## Feature flags and guardrails

The hosted shared paths are default-off through
`CRONUSFLOW_HOSTED_SHARED_STATE_<FEATURE>_ENABLED` for `idempotency`,
`rate_limit`, `oauth_state`, `scheduler_lock`, `merge_event` and
`runtime_admission`. Only `true` or `1` enables a feature. Queue read and
metrics APIs require an explicit verified tenant or trusted scope and set the
matching SQL session context before reading. Host seams remain disabled by
default when no explicit feature flag is set, and the managed PostgreSQL option
remains deferred under #1326.

## Tests

`HostedSharedStateTests` runs multi-instance simulations against live SQL
Server (two store instances on the same database) for concurrent duplicate
requests, retries, restarts, limit races, tenant isolation, OAuth replay and
expiry, scheduler claims, merge/event deduplication, admission caps, crash and
lease expiry, missing scope and wrong tenant denial.

`HostedRouteSqlAcceptanceTests` covers the real host route path against live SQL
Server in the `Module SQL Server schema` CI job. Hosted-session project creation
with an `Idempotency-Key` stores the completed response in
`dbo.hosted_shared_idempotency_keys`, replays it on the first host, and replays
the same project id after the host restarts. The shared rate-limit route test
stores the tenant bucket in `dbo.hosted_shared_rate_limits`, returns 429 after
the configured limit, and returns 429 from the persisted bucket after the host
restarts.
