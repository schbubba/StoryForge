# Diagnostics Phase 3 evaluation

This note records the Phase 3 evaluation from `docs/design/diagnostics.md`
(issue #774): whether diagnostic occurrence volume or query patterns justify
fingerprint summary tables, and whether cross-process tracing needs W3C
`traceparent`. The measurement script is
[`scripts/measure_diagnostics.py`](../../scripts/measure_diagnostics.py).

## Measurement setup

Run on 2026-12-18:

```bash
python scripts/measure_diagnostics.py --rows 50000 --runs 7 --json
```

- Environment: Windows 10 (`Windows-10-10.0.26300-SP0`), Python 3.11.15,
  SQLite 3.53.1.
- Dataset: 50,000 deterministic synthetic occurrences over 30 days, matching
  the `diagnostic_occurrences` schema and indexes in
  `docs/design/diagnostics.md` §8.2 (11 indexes, no summary table).
- Storage: 41.215 MiB (`43,216,896` bytes), insert time 4,940 ms.
- Timing method: 7 repetitions per query after inserts, single process, warm
  page cache, no concurrent writers. All planned queries used an index.

| Query pattern | Rows returned | Median (ms) | Min (ms) | Max (ms) |
| --- | ---: | ---: | ---: | ---: |
| Time range, last 24 h, limit 50 | 50 | 0.205 | 0.201 | 0.645 |
| Severity + category, last 7 days | 50 | 0.226 | 0.218 | 0.581 |
| Source boundary, last 24 h | 50 | 0.201 | 0.200 | 0.392 |
| Run detail by `run_id` | 12 | 0.068 | 0.067 | 0.236 |
| Step + attempt | 100 | 4.376 | 4.193 | 4.673 |
| Provider, last 24 h | 50 | 4.240 | 4.060 | 4.574 |
| Integration, last 7 days | 50 | 4.169 | 4.090 | 4.598 |
| Fingerprint group aggregate, last 30 days, top 50 | 50 | 24.959 | 24.835 | 25.398 |
| Occurrences for one fingerprint, last 30 days | 50 | 0.209 | 0.206 | 0.620 |
| Trace id | 2 | 0.023 | 0.022 | 0.103 |
| Detail by `occurrence_id` | 1 | 0.013 | 0.013 | 0.059 |

The fingerprint group aggregate counts and finds first/last seen from the
`(fingerprint_version, fingerprint, created_at)` index. Fetching a sample
message or status for each of the top 50 groups uses the same indexed lookup as
the per-fingerprint query, about 0.21 ms each (roughly 10.5 ms for 50 groups).
A variant that computed `MIN(message)` directly over all 50,000 rows took
about 340 ms because it required a table lookup per row; implementations should
use the aggregate plus representative-row lookup instead of scanning messages
in the group query.

## Decisions

### Fingerprint summary/materialized tables: not adopted

**Decision:** keep `diagnostic_occurrences` rows as the source of truth and
compute fingerprint groups on read. Do not add a fingerprint summary table in
this phase.

**Rationale:** at the current hard retention cap (50,000 rows per store), the
indexed aggregate takes about 25 ms, and the representative-row lookups add
about 11 ms for 50 groups. This is well within the interactive Settings/CLI
budget for a local, user-triggered query, and keeps occurrence insert paths
simple. The 11 existing indexes keep time, run, step, provider, integration,
trace and detail queries in the sub-5 ms range on the measured dataset.

**Revisit triggers:** adopt a derived summary table with its own migration if
any of these hold after real usage:

- retained occurrence rows per store exceed the current 50,000 cap (for
  example a future retention change raises it above roughly 200,000 rows);
- the fingerprint summary query exceeds 250 ms p95 on a typical user machine
  at maximum retained volume;
- fingerprint summary requests become a sustained UI/CLI hot path (for
  example more than about 10 requests per minute while the Settings page is
  open), or measurement shows the host must avoid scanning occurrences on
  read.

If adopted later, occurrences remain the source of truth; a summary table must
be derived, backfillable from occurrence rows, and must not change fingerprint
inputs unless a separate fingerprint version bump is made. Any migration bumps
the store schema in `runs.db`/`inference.db`; old occurrence rows keep their
`fingerprint_version`.

### W3C `traceparent`: not adopted

**Decision:** keep the existing opaque `X-Request-Id`/`trace_id` propagation.
Do not adopt W3C `traceparent` in this phase.

**Rationale:** the current contract already carries one trace id from the host
request through the conductor and `WorkflowStepRequest` to the Python workflow
service and provider request extensions, and persists it on occurrences and
logs. Background runs get a fresh UUID. The measured volume is one local host
and one local runtime process; support queries use `trace_id` plus
`run_id`/`step_id`/`attempt` and do not require a span tree, parent span ids or
third-party trace exporters.

**Revisit triggers:** adopt `traceparent` (additively, without renaming
`trace_id`) if StoryForge needs multi-hop distributed spans across more than
one process boundary, span-level timing/child spans, or compatibility with an
external W3C trace collector. A future adoption would validate the header
conservatively, keep the incoming `trace_id` as the correlation id or map it
explicitly, and leave existing `X-Request-Id` clients working.

### Schema and fingerprint version

No schema change and no fingerprint version bump are adopted by this
evaluation. Fingerprint inputs and normalization stay at `v1`. If a future
decision changes fingerprint inputs or normalization, bump
`fingerprint_version` to `v2` and keep grouping by
`(fingerprint_version, fingerprint)` so old rows remain readable; no backfill
is required for occurrence rows.

## Caveats

- The dataset is synthetic and deterministic; timings show relative query cost
  and index behavior, not production disk or concurrency.
- Measurements ran in a single process with a warm cache and no concurrent
  writers. Host runtime queries can add network/proxy time when merging
  `inference.db` occurrences.
- The script uses a temporary database and does not read or modify live
  `runs.db` or `inference.db` files.
- Re-run `scripts/measure_diagnostics.py` before revisiting either decision,
  and record any new environment, row count and timings here.
