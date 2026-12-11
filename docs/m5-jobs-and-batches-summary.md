# M5: Jobs and Batch Production — Capability and Coverage Summary

**Status:** M5 completed on 2026-12-07 with all four milestone issues closed. The
final slice merged as PR [#126](https://github.com/schbubba/StoryForge/pull/126).

## What M5 delivered

M5 turned the one-shot draft command into durable production work: a job survives a
restart, a season can run as a bounded batch, and expensive review can be sampled
without weakening mandatory deterministic QA.

| Capability | Completed behavior | Automated coverage |
|---|---|---|
| Persistent jobs | [#51](https://github.com/schbubba/StoryForge/issues/51) added `DraftJob`, plan/draft/QA checkpoints and an atomic file-backed `JobStore`. A job stores the brief it started with, records artifact paths per stage, and resumes from the last completed stage. Per-job mutation locks keep checkpoints and cancellation requests from overwriting each other. | [`JobStoreTests.cs`](../dotnet/tests/StoryForge.Tests/JobStoreTests.cs), [`DraftJobRunnerTests.cs`](../dotnet/tests/StoryForge.Tests/DraftJobRunnerTests.cs) |
| Job CLI | [#54](https://github.com/schbubba/StoryForge/issues/54) added `job start`, `list`, `status`, `cancel` and `resume`. `job start` prints the id before work begins; cancellation is observed from another process before the next stage. | [`JobCommandTests.cs`](../dotnet/tests/StoryForge.Tests/JobCommandTests.cs), [`JobCommandArgumentsTests.cs`](../dotnet/tests/StoryForge.Tests/JobCommandArgumentsTests.cs) |
| Batch production | [#52](https://github.com/schbubba/StoryForge/issues/52) added a manifest of episode briefs, up-front job creation with a shared batch id, a semaphore-bounded scheduler and per-episode failure isolation. Explicit providers cap concurrency at their advertised `max_concurrency`. | [`BatchSchedulerTests.cs`](../dotnet/tests/StoryForge.Tests/BatchSchedulerTests.cs), [`BatchManifestTests.cs`](../dotnet/tests/StoryForge.Tests/BatchManifestTests.cs), [`BatchCommandTests.cs`](../dotnet/tests/StoryForge.Tests/BatchCommandTests.cs), [`BatchCommandArgumentsTests.cs`](../dotnet/tests/StoryForge.Tests/BatchCommandArgumentsTests.cs) |
| QA sampling | [#53](https://github.com/schbubba/StoryForge/issues/53) added `none`, `first:N`, `quarters` and seeded `rate:R` plans. Deterministic QA still runs for every completed job; sampled jobs receive an additional judge report, and each job records whether it was sampled, why, and any review error. | [`QaSamplingPlanTests.cs`](../dotnet/tests/StoryForge.Tests/QaSamplingPlanTests.cs), [`BatchCommandTests.cs`](../dotnet/tests/StoryForge.Tests/BatchCommandTests.cs) |
| Batch reporting | `batch start`, `status` and `list` report each episode's job, status, sampling decision and reason, plus completed, failed, cancelled, sampled, unsampled and sample-failed counts. | [`BatchCommandTests.cs`](../dotnet/tests/StoryForge.Tests/BatchCommandTests.cs) |

## Verification at milestone close

- The full .NET solution passed with **937 StoryForge tests** plus **41 client,
  contract and stub-server tests**.
- M5 slices passed the required CI checks before merge: `Python tests`, `OpenAPI
  drift` and `C# client`.
- Job, batch and sampling tests use fake planning/drafting/judging services and local
  files. No GPU, model or inference engine is required.
- The sampling tests cover plan selection, seeded reproducibility, mandatory
  deterministic reports for unsampled jobs, sampled judgment, and sampled-review
  failure reporting.

## Coverage boundaries

"Complete" here means the behaviors above have automated regression coverage. No line
coverage percentage is claimed.

- Jobs are file-backed records in one project, not a distributed queue. There is no
  multi-tenant scheduling, remote worker handoff or automatic retry policy.
- `job cancel` is observed before the next checkpointed stage; it does not interrupt a
  model call already in flight.
- `job resume` does not restart a cancelled job. Start a new job for that brief.
- Batch status reconstructs its report from jobs. An item whose brief or episode fails
  validation before a job can be created appears in the `batch start` output but has no
  durable job to list later.
- Batch concurrency is capped at provider capacity only when `--provider` is explicit.
  If the service chooses the provider, it cannot expose `max_concurrency` through this
  request path, so the configured limit is the only cap.
- Sampled judge review runs after the deterministic job completes. A judge failure is
  reported as a batch sample failure and exits `3`, while the completed draft and its
  deterministic QA report remain intact.
- Batch runs were exercised with fakes, not a live engine. No manual live batch
  walkthrough was part of the milestone gate.

## Next milestone

M6 followed: [Model and provider management](m6-model-and-provider-management-summary.md).
M5 leaves the job and batch records ready to be driven by a scheduler or UI.
