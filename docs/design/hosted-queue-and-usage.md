# Hosted leased queue and tenant usage snapshots

Status: Phase 3 shared data-plane foundation (`P3DP-16` #1486 and `P3DP-19` #1489).
Hosted traffic, billing and pooled routes stay disabled. Self-hosted mode does
not construct these components and needs no hosted queue or usage tables.

## Shared job/outbox queue

`CronusFlow.HostedData.Queue.HostedJobQueue` implements `IHostedJobQueue` on
Microsoft SQL Server (`dbo.hosted_jobs`). The table stores explicit tenant tags:

- A tenant job has a non-empty `organization_id` and `trusted = 0`.
- A server-owned trusted job has `organization_id IS NULL` and `trusted = 1`.
- Check constraints reject missing scope, mixed scope, invalid states, negative
  attempts, invalid max attempts, payloads over 1 MiB and inconsistent leases.
- `dbo.HostedJobScopePolicy` applies filter and insert/update block predicates
  through `dbo.fn_cronusflow_hosted_job_predicate`. Tenant rows need the matching
  `SESSION_CONTEXT(N'organization_id')`; trusted rows need the server-owned
  `SESSION_CONTEXT(N'hosted_worker_trusted') = N'1'` marker. The service sets and
  clears both context keys around each operation.

Enqueue validates explicit scope, queue, job type, payload size and max attempts.
Supplying an idempotency key returns the existing job for the same queue and
tenant (or trusted namespace). Claims use `UPDLOCK, READPAST, ROWLOCK` inside a
transaction so concurrent workers cannot claim the same job twice. A claim sets
the lease owner and expiry and increments attempts. Heartbeats renew only an
active lease owned by the caller. Complete and fail also require the owning lease
and an unexpired lease. Fail moves jobs to `retrying` with a retry time/backoff,
or to `dead_letter` after max attempts or an explicit dead-letter request. Lease
recovery moves expired `leased` jobs back to `retrying`, or to `dead_letter` when
no attempts remain. `GetMetricsAsync` exposes queued, leased, retrying, dead
letter and failed counts plus the oldest active timestamp.

## Shared leased workers

`HostedLeasedWorkerLoop` registers one loop from `HostedBackgroundLoopCatalog`:
run resume, operations/webhooks/email/reporting outboxes, webhook inbound,
calendar and organization sync, diagnostics/retention, backup schedule and usage
snapshots. Every loop is default-off behind `CRONUSFLOW_HOSTED_WORKERS_ENABLED`
plus `CRONUSFLOW_HOSTED_WORKER_<LOOP>_ENABLED`. An unknown loop or missing flag
fails closed. The worker claims one job, validates that the job carries an
explicit tenant or trusted scope (`HostedJobScope`), passes that scope to the
handler, renews the lease with a heartbeat and completes or retries the job.
Client input cannot create a `HostedJobScope`; it is derived only from the
claimed stored job. Handlers must use the supplied scope and must not rely on an
ambient tenant value.

`CronusFlow.App.Web.HostedDataPlane.HostedLoopHandlers` registers concrete
handlers for the existing host services: run resume, operations outbox,
integration and rules/timer, webhook event relay/outbound/inbound, email
outbox/inbound, reporting outbox, calendar sync, organization sync,
diagnostics/retention and backup schedule. Each handler calls the existing
process-once service method instead of starting a local timer. Tenant handlers
(calendar sync) require an explicit tenant job, bind `TenantContextScope` for
the call and clear it afterwards; host-wide sweeps require a server-owned
trusted job. Handlers reject payload/organization mismatches and invalid JSON
before touching services. Optional shared scheduler locks, merge-event
deduplication and runtime admission slots are acquired from the job's verified
scope; lock contention or a reached admission cap fails retryably. `WebCommand`
registers these concrete handlers once its services exist, starts the shared
leases only when workers are enabled, and skips the corresponding local timer
when its hosted loop is enabled. `HostedLoopProducer` then enqueues one job per
enabled loop/job/tenant/interval bucket with a queue idempotency key, so
multiple hosts cannot create duplicate ticks. Tenant calendar sync jobs use
active organizations; usage snapshot jobs use active Platform
account-to-organization links supplied through `HostedIdentityHost`. Idempotency
keys hash the tenant suffix (account and organization for usage) so valid long
ids stay within the 128-character limit. A usage job without an active account
mapping is skipped rather than guessed. When hosted workers are disabled, the
host keeps the original self-hosted timers and never starts producer or worker
loops.

## Tenant usage and storage snapshots

`HostedUsageSnapshotService` persists `dbo.hosted_usage_snapshots` rows with an
explicit `account_id` and `organization_id`, storage object count/bytes read from
`IHostedObjectStorage.GetUsageAsync`, and read-only counters from
`IHostedUsageMetricsSource` (seats, organizations, projects, jobs, runs and
provider input/output tokens plus estimated cost). The model contains only
counts and references; prompts, secrets, credentials, raw provider content,
prices, charges and plan enforcement are excluded. Writes are idempotent per
account, organization and idempotency key. Reads return only the requested
tenant. `PurgeExpiredAsync` removes rows older than the retention window
(default 90 days). `dbo.HostedUsageScopePolicy` filters and blocks access by
`SESSION_CONTEXT(N'organization_id')` or the server-owned trusted worker marker.

`HostedUsageSnapshotJobHandler` runs snapshot capture as a leased usage job with
only account id, organization id and idempotency key in the payload. It rejects
trusted jobs and payload/organization mismatches. `HostedLoopProducer` now
produces tenant-scoped usage snapshot jobs for active account-organization
links, with the same per-bucket idempotency key as other loops. The loop stays
default-off, and self-hosted mode does not register the job or open a hosted
database connection.
