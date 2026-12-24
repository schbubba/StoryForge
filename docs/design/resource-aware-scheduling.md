# Resource-aware scheduling research

Status: research and design only. This report does not implement a scheduler or
change runtime behavior. It answers issue #286.

## 1. Executive summary

StoryForge executes one workflow run at a time. A step that fails ends the run as
`failed`, and a failed run is terminal until an operator retries it. The Python
runtime retries a rate-limited text call up to three times inside the step
handler. The host receives structured diagnostic occurrences with retryable
metadata, but no provider-neutral resource constraint from the workflow-step
path. A run therefore cannot wait for a quota reset, and the operator cannot see
why a call is worth retrying.

The recommendation is one deferred run state, a durable wait record, and a host
scheduler loop that reads due retries from the run store. The scheduler handles a
generic resource constraint, not a named vendor. Alternative provider selection is
a separate, explicit policy and is never silent. The work is additive.

## 2. What exists today

All statements in this section come from the files named.

### 2.1 Run lifecycle

`dotnet/src/StoryForge.Conductor/Workflows/Runs/WorkflowRunRecords.cs:6-20`
defines the run states and `IsTerminal`.

| Status | Meaning | Terminal |
|---|---|---|
| `queued` | The run record exists and no step has started. | No |
| `running` | A step is executing, or the run is between steps. | No |
| `waiting_for_approval` | A `human.approval` step waits for a decision. | No |
| `succeeded` | Every step finished. | Yes |
| `failed` | A step or the plan failed. | Yes |
| `cancelled` | The operator cancelled the run, or an approval was rejected. | Yes |

`skipped` and `superseded` are step states. There is no `interrupted` state and no
resource wait state. `architecture.md` §7.1 shows `interrupted`; the code does not.

### 2.2 Durable store

`WorkflowRunStore` (`WorkflowRunStore.cs:11`) is the only writer of run state. Its
`Initialize` method creates the core run tables `runs`, `run_steps`, `run_events`,
`run_leases`, `run_feedback`, `approvals` and `run_artifacts`, plus artifact
tables (`project_artifacts`, `project_artifact_edges`, `artifact_decisions`,
`artifact_ratings`, `artifact_revisions`, `artifact_active_versions`) and
`diagnostic_occurrences`. `Transition` changes the run status and appends one
`run_events` row in one transaction. Every event has a per-run sequence number,
and `GetEvents` returns events after a sequence. A deferred state can use the
same mechanism: one transition plus a typed event, no new writer.

### 2.3 Execution order and concurrency

`WorkflowRunService.ExecuteAsync` takes a process-wide semaphore
(`WorkflowRunService.cs:23`: `new SemaphoreSlim(1, 1)`). One run executes at a
time per host process. Before execution it takes a lease in `run_leases` with
`TryAcquireLease`; the default lease is five minutes and is renewed once a
minute (`DefaultLeaseDuration`, `DefaultLeaseHeartbeat`). A live lease stops a
second host or a manual resume from running the same run, and an expired lease
can be taken over.

- `workflow run` executes the run before it returns. The web host starts a run
  from `POST /api/runs` and executes it in the background
  (`WorkflowRunApi.cs:151`).
- A second request waits on the semaphore in memory. The wait is not durable, and
  a host restart loses it.
- `ResumeAsync` iterates `ListResumableRuns()`, which selects `queued` and
  `running` runs in SQL, oldest first, and executes each one;
  `waiting_for_approval` and terminal runs stay out of the sweep. The web host
  runs `ResumeLoopAsync` once a minute from startup (`WebCommand.cs:844`), so a
  lease left by a crashed host is picked up after it expires.

There is no durable queue table, next-run claim, ordering or fairness rule. The
lease only prevents duplicate execution of the same run. The architecture
document names `RunStore.ClaimNextStep`, but the store has no such method.

### 2.4 Failure and retry today

A failed step fails the run at once. `ExecuteCoreAsync` records the failed
attempt, then `Fail` moves the run to `failed`. `ExecuteCoreAsync` returns early
for a terminal run, so the sweep does not execute a failed run again. The host
exposes explicit retry routes: `POST /api/runs/{runId}/retry` reopens a failed
run that has not started a step, and
`POST /api/runs/{runId}/steps/{stepId}/retry` reopens one failed step and
continues the run. A new run remains the way to change inputs.

One text step handler retries (`src/inference/workflow/text_handlers.py`):

- A retryable `InferenceError` is retried up to three times.
- The delay is the error's `retry_after_seconds` when it is at most 120 seconds.
  When the error has no delay, successive retries wait 15, 45 and 90 seconds.
- An error whose delay is above 120 seconds is not retried. A non-retryable
  error, such as an unavailable model, fails at once.
- After the last try, the handler returns a failed step response with text
  diagnostics plus structured diagnostic events for earlier retries and the
  terminal failure. Those events carry the provider error code, `retryable` and
  safe details including `retry_after_seconds` when present. The conductor
  records them as occurrences but still treats the step as failed; it does not
  defer the run.

The transport client has no retry policy by design.
`dotnet/src/InferencePlatform.Contracts/InferenceServiceOptions.cs:7-11` states
that retrying, degrading or substituting an engine belongs to orchestration, not
to the transport.

### 2.5 Provider resource signals

The Python runtime normalises provider failures into typed errors
(`src/inference/contracts/exceptions.py`). The resource-relevant ones are:

| Error | Code | HTTP status | Retryable | Retry delay |
|---|---|---|---|---|
| `ResourceExhaustedError` (`exceptions.py:235`) | `provider_resource_exhausted` | 503 | Yes | None by default |
| `ProviderUnavailableError` (`exceptions.py:197`) | `provider_unavailable` | 503 | Yes | None |
| `ProviderTimeoutError` (`exceptions.py:216`) | `provider_timeout` | 504 | Yes | None |
| `AdmissionRejectedError` (`exceptions.py:260`) | `admission_rejected` | 429 | Yes | The admission setting |

Provider clients map a 429 to `ResourceExhaustedError`, a 503 to
`ProviderUnavailableError`, and a 504 to `ProviderTimeoutError`, and copy the
upstream `Retry-After` header (seconds or HTTP date) into
`retry_after_seconds` and `details.retry_after`
(`src/inference/providers/openai_compatible/client.py` and
`src/inference/providers/anthropic/client.py`). A 404 or missing-model error
becomes a non-retryable `ModelNotFoundError`. Admission rejection supplies a
delay: `services/admission.py` sets `retry_after_seconds` from the admission
configuration, and `src/inference/main.py` turns it into an HTTP `Retry-After`
header.

### 2.6 Where the signal is lost

`WorkflowStepRuntimeClient.ExecuteAsync`
(`dotnet/src/StoryForge.App/Workflows/WorkflowStepRuntimeClient.cs`) turns a
non-success HTTP response into a failed `WorkflowStepResponse` and parses the
structured `diagnostic_events` array. The runtime's warning and terminal events
carry the provider error code, the `retryable` flag and safe details such as
`retry_after_seconds`; the conductor converts them to host occurrences.

The direct inference client is different: `InferenceServiceException` exposes
`Retryable` and `RetryAfter`
(`dotnet/src/InferencePlatform.Contracts/InferenceServiceException.cs:50-60`).
The workflow-step path does not use that client. The host can now record "the
provider is out of quota until 14:20 UTC" in occurrence details, but no
orchestration code reads that value, there is no provider-neutral resource key,
and the run still ends `failed`. A scheduler cannot be built on the current
signal.

## 3. Gaps

1. No durable queue: the execution gate is an in-memory semaphore; leases only
   prevent duplicate execution.
2. No deferred state: a temporary constraint and a bad package both end `failed`.
3. No provider-neutral resource constraint: diagnostics record provider and model
   identifiers, but no generic kind/key for scheduling.
4. No scheduling use of reset time: `Retry-After` survives in diagnostic details,
   but the host does not use it to defer or resume.
5. No automatic host retry policy for resource constraints: manual run and step
   retry routes exist, and automatic in-step retries cover text steps only.
6. No visibility: a failed run does not separate "wait" from "fix the input".
7. No safe substitute decision: provider and model are fixed on the run record.

## 4. Proposed deferred execution

This section is a proposal. Nothing here exists today unless a file is cited.

### 4.1 Terms

| Term | Meaning |
|---|---|
| **Resource kind** | A provider-neutral category: cloud quota, request rate, token rate, concurrency limit, local engine capacity, local memory, provider outage. |
| **Resource key** | The concrete subject of a constraint: provider id, model id, engine id or host. |
| **Constraint** | A resource key plus a kind, a reason, and an optional availability time. |
| **Deferral** | A run state and a due time, recorded so the run can continue later. |
| **Resume check** | A cheap probe before a retry. It proves the resource is likely available, or it moves the due time. |

A constraint must not name a vendor in the scheduler. The provider adapter or the
runtime maps a vendor response to a generic kind and key.

### 4.2 New run state

Add one run state, `waiting_for_resource`. Do not add one state per cause.

```text
queued -> running
running -> waiting_for_resource -> running
running -> waiting_for_approval -> running
waiting_for_resource -> cancelled
waiting_for_resource -> failed        (deadline passed, or the operator gives up)
```

Keep `IsTerminal` unchanged: only `succeeded`, `failed` and `cancelled` are
terminal. A waiting run is not terminal, so cancel, list and event streaming keep
their current behaviour. Use one state and one due time, not a second
`scheduled` state: a second name would only duplicate the same wait.

### 4.3 Durable record

Add one table, for example `run_waits`, with these fields:

| Field | Purpose |
|---|---|
| `run_id`, `step_id`, `attempt` | The step attempt that was deferred. |
| `resource_kind` | Generic kind from §4.1. |
| `resource_key` | Provider, model, engine or host id. |
| `reason` | Stable code such as `quota_exhausted` or `rate_limited`. |
| `available_at` | Expected availability in UTC, or null when unknown. |
| `attempts` | Number of deferrals for this step. |
| `created_at`, `updated_at` | History and ordering. |

The alternative is to extend `runs` with a due time and a constraint JSON
column. The table is better because one run can be deferred more than once and
the history stays queryable. A deferral writes the run status change and the
wait row in one transaction, plus a `run.deferred` event with the kind, key,
reason and due time. That event is what the UI and CLI show.

### 4.4 Scheduler loop

The host owns one scheduler loop. It is not a second execution system. It asks
the run store for due work and then calls the existing `ExecuteAsync`.

1. Read runs in `waiting_for_resource` with `available_at` at or before now.
2. For each one, run a resume check when the resource is local or cheap to probe.
3. On success, set the run to `queued` and execute it through the existing gate.
4. On failure, compute the next due time and update the wait row.

The loop must respect the current one-run gate. Parallel execution is a separate
change and is out of scope for this issue. On host start, the loop reads waiting
runs as well as the existing `queued` and `running` runs. A wait that passed
while the host was down is due at once. This extends `ResumeAsync`; it does not
replace it.

## 5. Retry and availability policy

### 5.1 Delay rules

1. If the provider gives a reset time (`Retry-After` or a reset header), use it.
   Do not add jitter to a fixed reset.
2. If the provider gives no time, use exponential backoff from a configured base
   delay: 30 seconds, 2 minutes, 8 minutes, then a cap.
3. Cap the wait per attempt, for example one hour, and cap the total deferral,
   for example 24 hours. A run that passes either cap becomes `failed` with a
   clear reason.
4. Never retry a validation error, a policy refusal, an authentication error or
   a cancelled step. Do not poll a provider before its due time.

### 5.2 Quota shapes

| Shape | Signal | Deferral |
|---|---|---|
| Fixed window (daily or monthly) | Reset time or a period in the error | Wait to the reset, then retry once. |
| Replenishing rate limit | Retry delay or a rate header | Wait the delay, then retry with backoff. |
| Concurrency limit | Local admission rejection | Wait for a slot, then retry with a short delay. |
| Local memory or GPU | Local check before the call | Wait for capacity; never preload a model to force a fit. |
| Provider outage | 503 or a health check | Back off; do not treat it as a quota. |

A fixed window with no reset time is the hard case. Treat it as unknown, back off
to the cap, and show the operator that the reset time is unknown. Do not guess a
daily reset from the local clock.

### 5.3 Attempts, cancellation and manual control

A deferred step must not overwrite its earlier attempt. The store keeps one row
per `(run_id, step_id, attempt)`, and a deferral is not a failed attempt: keep the
attempt open and let the existing cancel and timeout paths close it.

- Cancel works on a waiting run: it writes `cancelled` and clears the wait.
- "Retry now" sets the due time to now and runs the resume check.
- "Give up" moves a waiting run to `failed` with an operator note.
- A reschedule never changes the step inputs; new inputs are a new run.

## 6. Alternative provider selection

Provider substitution is a production decision, not a retry. It is allowed only
when all of these gates pass:

1. **Capability:** the alternative advertises the same step capability and
   version.
2. **Model compatibility:** the alternative supports the model's input and output
   contract, context size and response format.
3. **Quality:** the alternative meets the quality tier the run asked for. A cheap
   fallback that changes output quality is not equivalent.
4. **Authorization:** the owner allowed substitution for this run or workflow. A
   new provider or model is never selected silently.
5. **Cost:** the alternative stays inside the configured budget.
6. **Visibility:** the run records the original provider, the substitute and the
   reason. The substitute is never reported as the original.

If a gate fails, the run waits or fails. It does not guess. The run record
already stores `provider` and `model`, so a substitution needs one additional
record for the requested and the actual pair; the step attempt already stores the
actual pair.

## 7. Visibility and user control

The operator sees a run through `GET /api/runs`, `GET /api/runs/{runId}`,
`GET /api/runs/{runId}/events` (SSE) and `GET /api/runs/{runId}/artifacts`, and
through the CLI commands `workflow runs`, `workflow artifacts`, `workflow cancel`
and `workflow approve`.

A waiting run should add `statusReason` and the `wait.*` fields (resource kind,
key, available time, attempts, last check) to the run detail and list. SSE emits
`run.deferred` and `run.resumed` per deferral. The UI shows what is constrained,
since when, the next try, and the actions "retry now" and "cancel". A failed run
must separate "the resource never came back" from "the request was invalid".

## 8. API and configuration

Existing routes stay as they are. `POST /api/runs/{runId}/retry` already retries
a failed run that has not started a step, and
`POST /api/runs/{runId}/steps/{stepId}/retry` retries one failed step. Neither
implements a deferred wait. The additions are proposals and the wait-retry route
needs a distinct path or explicit extended semantics:

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/runs/{runId}/retry` | Retry a waiting run now. |
| `POST` | `/api/runs/{runId}/give-up` | End a waiting run as failed with a note. |
| `GET` | `/api/runs/{runId}/waits` | The wait history of one run. |

Do not add a general job-scheduling endpoint. The run endpoints already own the
run lifecycle. Configuration, all with defaults and validation:

| Setting | Default | Meaning |
|---|---|---|
| `scheduler.enabled` | `true` | Read due waits and resume them. |
| `scheduler.pollSeconds` | `30` | How often to look for due work. |
| `scheduler.baseDelaySeconds` | `30` | First backoff when no reset time is known. |
| `scheduler.maxDelaySeconds` | `3600` | Cap for one deferral. |
| `scheduler.maxWaitHours` | `24` | Cap for the total wait of one run. |
| `scheduler.allowProviderSubstitution` | `false` | The default for new runs. |

Provider-specific reset parsing belongs in the provider adapter or the runtime,
not in the scheduler. The adapter returns a generic constraint; the scheduler
reads only the generic fields.

## 9. Phased plan

| Phase | Work | Depends on | Proof |
|---|---|---|---|
| 1 | Carry the typed error across the workflow-step boundary: `code`, `retryable`, `retryAfter` and the resource key in the step response and the C# client. Read the upstream `Retry-After` header in both provider clients. | Nothing | Unit tests for both provider clients and the step client. No behaviour change in the runner. |
| 2 | Add `waiting_for_resource`, the wait table, the `run.deferred` event and the run detail fields. No scheduler yet. | Phase 1 | Store tests for the new state and event. |
| 3 | Add the scheduler loop with backoff, caps and the startup due check. Keep the one-run gate. | Phase 2 | A fake runtime that returns a resource error, then succeeds, proves defer and resume. A restart test proves the wait survives. |
| 4 | Add manual retry and give-up endpoints, the CLI forms and the UI line. | Phase 3 | API tests; one UI test for the waiting state. |
| 5 | Add the alternative provider policy and the requested-versus-actual record. | Phases 1-4 and a quality tier per workflow | A policy test that refuses a lower quality tier and allows an approved substitute. |
| 6 | Optional: parallel execution and a real queue. | Phase 3 | Out of scope here. |

Phase 1 is the cheapest and gives value alone: an operator sees "rate limited,
retry after 40 s" instead of a generic failure.

## Open questions

1. What is the exact availability time for a fixed-window quota when the provider
   sends no reset header?
2. Should a deferral keep the step attempt open, or close it and open a new
   attempt on resume?
3. Who may approve a provider substitution: the owner per run, or a workflow
   policy set at package level?
4. Does the quality tier per workflow belong in this design or in the provider
   specialization research (#301)?
