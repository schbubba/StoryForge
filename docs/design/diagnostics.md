# Platform diagnostics: errors, warnings, debug records and error history

**Status:** implemented for issue #739 and its follow-ups (#763, #777, #778).
This document keeps the original research and design as the design record.
Sections written in the design-time tense, including §2 and §10, describe the
state before implementation unless marked implemented. Current capabilities are
described in the README and the .NET application README. Direct runtime
occurrence persistence in `inference.db` (schema version 3), the merged
host/runtime read APIs, and the Settings UI **Errors and warnings** panel are
implemented, not follow-ups.

**Scope:** local operational diagnostics across the .NET host, conductor, Python
workflow runtime, inference service, integrations and persistence. Opt-in
telemetry collection, consent, export and remote sharing are separate and are
not part of this design.

## 1. Decision summary

At design time StoryForge had useful pieces: typed Python inference errors,
stable package validation codes, structured run events, JSON host logs, secret
redaction, a diagnostics bundle and an authentication log. They did not yet
form one diagnostic system. Errors were mostly strings in `runs.db`, runtime
errors were logged to stdout or dropped, host background failures were
swallowed, and no record was classified, fingerprinted or queryable across
boundaries.

The original design proposed:

1. One versioned diagnostic envelope shared by C# and Python, with severity
   `error`, `warning` or `debug` and a stable `code`, `category`,
   `source_boundary` and `operation`.
2. Separate **durable occurrences** (warnings and errors) from **transient log
   output** (debug and informational logs). Only occurrences are queryable
   history; debug never enters SQLite.
3. One owner per occurrence. Propagation passes the same occurrence or a causal
   `parent_occurrence_id` rather than creating a new warning or error at every
   layer; runtime non-2xx envelopes carry the occurrence back to the host.
4. Explicit classification for expected workflow and validation outcomes, so a
   failed evaluation, a skipped step or a rejected approval is not a defect.
5. Correlation from the host `X-Request-Id` through the workflow request to the
   runtime and provider call, plus versioned fingerprints over stable fields.
   Occurrence rows keep their own ids, timestamps and run/step links.
6. Reuse existing SQLite by owner: host and run-linked occurrences in `runs.db`,
   and Python-owned direct runtime occurrences in `inference.db`. No new
   database file is required for the first slice.
7. Central redaction/path scrubbing before logging or persistence, plus a
   minimal read-only reporting surface (`diagnostics --errors`, host API routes
   and the Settings UI **Errors and warnings** panel). Runtime direct-error
   persistence is also implemented.

## 2. Design-time inventory (historical)

This section records the state before issue #739 was implemented. It is not
the current behavior.

### 2.1 Host and application API

| Area | Current behavior | Gap |
|---|---|---|
| Console composition | `StoryForge.App/Application.cs` sends command output to provided writers and wraps stderr in `SanitizingTextWriter`. A console logging host helper exists but `CreateHost` is unused; `web` and CLI paths compose services directly. | Command failures are printed as text and returned as exit codes; they do not create structured records. There is no shared error reporting for CLI and API. |
| Web logging | `WebCommand.StartAsync` clears logging providers and adds only `HostLogFileProvider(data/logs)`. `HostLogFileProvider` appends one JSON line per `ILogger` entry with UTC time, level, category, event id, redacted message and redacted exception. Files are `host-yyyyMMdd.jsonl`; today and the previous 13 days are kept. | No scopes or structured fields beyond category/message; no correlation id on lines; no run/step/request context; write failures are swallowed; runtime logs are not in the host directory. |
| Application logging | `InferencePlatform.Client/InferenceServiceClient.cs` is the only production C# code using `ILogger`; it logs request/model/token metadata and stream failures. The workflow path uses `WorkflowStepRuntimeClient`, which has no logger. Host services and the conductor hold no `ILogger`. | Most host and conductor failures never reach a log. Only framework logging and the client library reach `HostLogFileProvider`. |
| API errors | Endpoints return ad-hoc `WorkflowErrorResponseDto { error, diagnostics, code? }`. Expected exceptions are caught per endpoint and mapped to statuses such as 400/404/409, plus 413/502/503 on upload, staging and runtime transport paths; other endpoint families have their own mappings. `WorkflowErrorResponseDto` is not RFC 9457. There is no host-wide exception handler or application error middleware. | Unexpected exceptions rely on the framework default response and are not recorded as structured host faults. Error codes are inconsistently present. The target RFC 9457 shape in `architecture.md` is not implemented. |
| Background runs | `WorkflowRunApi.RunInBackground` catches every exception and ignores it because “the store holds the failure”. `WorkflowRunService` lease heartbeats and `ResumeLoopAsync` also swallow store errors. | A failure before `Fail(...)` writes anything, or a store error during execution, disappears. There is no occurrence or log for background exceptions. |
| Request correlation | `SystemEndpoints.UseRequestId` accepts a valid `X-Request-Id` or creates one, sets `context.TraceIdentifier` and echoes the header. | The value is not forwarded to the runtime, stored on a run or attached to logs/errors. |
| Diagnostics command | `DiagnosticsCommand` reports versions, paths, package counts, recent run errors and probes runtime `/health`. It exits 0 when the runtime is down. | Probes `/health`, but the runtime serves health only at `/v1/health` (`router.get("/health")` plus `/v1` prefix), so a healthy runtime answers 404 and the report says `reachable (404)` / “check the token”. No query for errors/warnings by time, boundary, code, run or fingerprint. No log inspection. |
| Diagnostics bundle | `DiagnosticsBundleService` writes `data/diagnostics/diag-*.json` for 24 hours; includes host facts, runtime `/health` probe and the tails (7 files, 200 lines each) of `.log`/`.jsonl` files in `data/logs`; strips secrets and data/home paths. | Same `/health` vs `/v1/health` probe mismatch. Bundle reads only `data/logs`; `auth.log` in the data root is not included. No errors/warnings summary, fingerprint counts or runtime log capture unless the operator redirected stdout there. |
| Host readiness | The host readiness endpoints (`/api/health/ready`, `/api/health/ready/summary`) call `SystemService.RuntimeAsync`, which sends its own runtime `/health` GET and treats any status >= 400 as `runtime degraded`. | Same `/health` vs `/v1/health` mismatch makes a healthy runtime look degraded in readiness. Three call sites (`DiagnosticsCommand`, `DiagnosticsBundleService`, `SystemService`) duplicate the probe URL/status logic instead of sharing one helper. |
| Auth audit | `AuthEventLog` writes one JSON line per auth event to `data/auth.log`, always with `level="warning"`, and rotates to `auth.log.1` at 1 MiB. `SecurityService` uses it for setup, login, lockout, password change, owner reset, token and pairing events. | It is an audit log, not an operational diagnostic stream. Its fixed warning level would distort warning counts if merged directly. It is excluded from the diagnostics bundle. |

### 2.2 Conductor and workflow execution

- `WorkflowRunService` executes package steps and records transitions. It does
  not use `ILogger`. Failures become `string` diagnostics:
  - package reload/validation failures use diagnostic messages;
  - missing inputs call `Fail(..., invalidInput: true)`;
  - connection binding/authorization refusals become strings such as
    `workflow_connection_binding_missing: ...`;
  - runtime exceptions become `WorkflowStepResponse` failures with
    `exception.Message`;
  - runtime step failures use the runtime's string diagnostics;
  - evaluation retries keep `evaluation.failed` events and run events.
- `WorkflowRunStore` owns `runs.db` tables `runs`, `run_steps`, `run_events`,
  `run_leases`, `run_feedback`, `approvals`, `run_artifacts`,
  `project_artifacts` and related tables. `runs.error` holds the first
  diagnostic string; `run_steps.diagnostics_json` is a JSON array of strings;
  `run_events` stores `step.finished`, `step.succeeded`, `step.skipped`,
  `run.failed` and evaluation events; evaluation events carry structured
  evaluation payloads, while step/run diagnostic fields are string arrays.
- `WorkflowDiagnostic` already provides stable package-validation codes such as
  `package.discovery-failed` and `step.type-unsupported`, but these are separate
  from runtime diagnostics and have no severity or occurrence identity.
- `WorkflowRunSession` returns validation diagnostics as strings. The run
  status (`queued`, `running`, `waiting_for_approval`, `succeeded`, `failed`,
  `cancelled`) describes workflow state, not diagnostic severity.
- Expected outcomes already stay separate in behavior: `evaluate` failure is a
  normal structured result and retry route until retries are exhausted;
  `human.approval` pauses or cancels with `approval.rejected`; a false `when`
  skips a step with `step.skipped`. Only their representation as string
  diagnostics and run error text blurs business outcome and defect.

### 2.3 C# to Python workflow boundary

- `WorkflowRunSession.CreateRequest` builds `WorkflowStepRequest` with run,
  workflow, step, type, attempt, project, provider, model, service connection
  and capability fields. It leaves `request_id` unset.
- `WorkflowStepRuntimeClient` posts to `/v1/workflow/steps/execute`. It does not
  send `X-Request-Id`. Non-2xx responses become a failed step with the truncated
  response body (300 characters). It parses `diagnostics` only as `string[]`;
  structured code, retryable, severity and occurrence identity cannot cross the
  boundary even if Python adds them.
- `WorkflowStepResult` in Python has `status`, `outputs`, `diagnostics:
  list[str]`, `provider`, `model`, `request_id` and `evaluation`. There is no
  structured diagnostic field.
- `WorkflowStepService` catches `InferenceError` and calls
  `failed_from_error`, which appends `provider=`, `model=` and `request_id=` to
  a redacted string. It catches every other `Exception` and returns a redacted
  string without logging or recording the exception. Those unexpected
  exceptions are therefore invisible outside the run record.
- `step_support.failed` and `step_support.failed_from_error` apply
  `monitoring.logging.redact` to text. The Python redactor handles credential
  markers, provider key shapes and secret field names, but not local filesystem
  paths. `InferenceError.to_error_detail` strips paths from public details, but
  log lines can carry the internal `details` object through the formatter.
- `text_handlers` retries retryable provider failures up to 3 times with waits
  of 15/45/90 seconds (or provider `retry_after_seconds` up to 120 seconds),
  drops a rejected JSON schema once and retries, and converts failures to
  string diagnostics. Retry attempts and schema fallback are not logged.
- `handlers` returns `waiting_for_approval` for `human.approval`;
  `evaluation_handlers` returns deterministic evaluation results as normal
  output.

### 2.4 Python inference service

- `inference/monitoring/logging.py` configures stdlib logging to stdout with a
  plain or JSON formatter. `bind_log_context` uses context variables for
  request-scoped fields. `redact` and formatter field-name checks remove
  credentials from messages, exceptions, context fields and `extra` containers.
  There is no file persistence, rotation, severity mapping to a shared contract,
  or scoped per-category debug control beyond the global log level.
- `inference/main.py` accepts/generates `x-request-id`, binds only `request_id`
  into log context, echoes the id, maps `InferenceError` to a stable error
  envelope and logs a warning with internal message/details; logs
  `logger.exception` for unhandled 500s; does not log 422 validation errors or
  ordinary Starlette HTTP errors; logs startup/shutdown and some configuration
  warnings. Its request context does not bind run, step or attempt for workflow
  execution.
- `contracts/exceptions.py` is a typed hierarchy (`provider_unavailable`,
  `provider_timeout`, `provider_authentication_failed`, `provider_protocol_error`,
  `provider_error`, `provider_resource_exhausted`, `context_length_exceeded`,
  and others) with `code`, `http_status`, `retryable`, optional
  `retry_after_seconds`, public message and internal details. This is the best
  existing base for shared occurrence codes, but it has no severity, category,
  occurrence id or fingerprint.
- `services/inference_service.py` binds `request_id`, `provider_id`, `model_id`
  and optional `trace_id`, records metrics and logs one warning for an
  `InferenceError` plus a stack trace for an unexpected provider failure. The
  streaming path does the same. Provider adapters also log warnings on HTTP
  failures and rejected requests. A single failed provider call can therefore
  produce several warning lines at different boundaries, and no queryable
  occurrence exists.
- `api/routes.py` and other services log warnings for streaming failures, model
  discovery failures, provider health failures, provider startup failures and
  auth failures. There is no shared code registry across these messages; most
  log sites rely on message text and `extra` keys.
- `storage/database.py` owns `inference.db` schema v2 with `runtime_config`,
  `api_keys` and `integration_verification`; WAL, foreign keys, busy timeout and
  owner-only permissions are configured. There is no diagnostics or occurrence
  table.
- `configuration/settings.py` makes `log_level` and `log_json` bootstrap
  environment settings (`INFERENCE_LOG_LEVEL`, `INFERENCE_LOG_JSON`), not
  runtime settings. Accepted levels include `NOTSET`; `main` maps it for
  uvicorn. There is no per-boundary or temporary debug scope.

### 2.5 Integrations and providers

- Shipped definitions live under `integrations/`; the runtime catalog loader
  validates overrides and logs warnings for a missing/non-directory override
  path or an override that contains the shipped catalog. Catalog load logs one
  info line with catalog hash and override names. Invalid catalog definitions
  raise `ConfigurationError`; startup failure is printed by the process.
- Provider adapters translate HTTP/engine failures into typed `InferenceError`
  instances. Adapter logs include warnings on request and streaming failures
  and warnings when a provider rejects a request; they carry provider/model
  context and sometimes raw upstream detail.
- Host connection verification stores only a non-secret pass/fail summary in
  `app.db`; the runtime verification store keeps pass/fail state. There is no
  structured warning/error occurrence for a failed verification, a degraded
  health probe or a deprecated environment credential, even though operator
  messaging exists in several places.
- `ProviderSettingsTransport` and connection/host proxy endpoints catch errors
  and translate them into API errors; failures are not centrally recorded.

### 2.6 Persistence, logs, backups and existing tests

- `runs.db`: host-only writer, stores durable run state and string diagnostics.
  It is copied by host backup and project backup copies selected tables
  (`runs`, `run_steps`, `run_feedback`, `run_events`, `approvals`,
  `run_artifacts`, project artifacts/edges/uploads).
- `app.db`: owner/session/token/pairing hashes, user preferences, connection
  metadata and project grants; host backup scrubs connection tables from its
  copy. Not a diagnostic store.
- `inference.db`: runtime config, API keys and verification state; host backup
  excludes it. The encrypted vault under `data/secrets/` is excluded from host
  and project backups, exports, artifacts and diagnostics.
- `data/logs/host-<date>.jsonl`: 14-day host logs, excluded from host and
  project backups. Installer stdout capture `data/logs/host.log` is truncated
  each start. `data/auth.log` rotates at 1 MiB and has one previous file.
- `data/diagnostics/`: 24-hour support bundles, also excluded from backups.
  There is no diagnostics occurrence table.
- Existing tests cover host log day rollover, retention, redaction and bundle
  contents (`HostLogFileProviderTests`, `DiagnosticsApiTests`) and Python log
  redaction/levels (`tests/unit/test_logging_redaction.py`,
  `test_log_levels.py`). There are no shared-contract, fingerprint, occurrence
  persistence or cross-process correlation tests yet.

## 3. Diagnostic model and shared contracts

### 3.1 One envelope, two uses

Use one canonical JSON schema, `storyforge.diagnostic/v1`, checked into
`schemas/` and validated with fixtures in both languages.

- A **diagnostic event** is emitted to a log sink. It has a severity of `error`,
  `warning` or `debug`. Logging also keeps ordinary informational lifecycle
  output, but informational output is not an occurrence and is not persisted.
- An **error occurrence** is the durable projection of a `warning` or `error`
  event. It keeps individual history: unique occurrence id, time, boundary,
  code, severity, correlation and run/step context. `debug` events are never
  persisted to SQLite. Warnings and errors are persisted unless explicitly
  classified as expected business/validation outcomes (see §4).

§8.2 is the authoritative storage column list. The table below defines the
wire/log envelope and maps to those stored columns; storage-only columns
(`occurrence_id` primary key, nullable run/step fields, `details_json`,
`exception_type`) are listed in §8.2.

Common fields:

| Field | Required | Meaning |
|---|---|---|
| `schema` | yes | `storyforge.diagnostic/v1` |
| `occurrence_id` | durable records; optional on debug logs | Host-generated or runtime-generated unique id, prefixed by boundary (for example `occ_host_...`, `occ_rt_...`). Used for deduplication across layers. |
| `timestamp` | yes | UTC ISO 8601 timestamp at creation. |
| `severity` | yes | `error`, `warning` or `debug`. |
| `code` | warning/error; debug when known | Stable dotted code from a shared registry, e.g. `workflow.evaluation-failed`, `inference.provider-timeout`, `host.unhandled-exception`, `storage.write-failed`. Messages never replace codes. |
| `category` | yes | Coarse category for filtering: `workflow`, `validation`, `inference`, `provider`, `integration`, `configuration`, `security`, `storage`, `host`, `runtime`. |
| `source_boundary` | yes | Boundary that owns the record: `host.api`, `host.cli`, `host.conductor`, `host.persistence`, `workflow.runtime`, `inference.service`, `provider.adapter`, `integration.catalog`. |
| `operation` | yes | Operation being attempted, e.g. `run.execute`, `workflow.step.execute`, `inference.chat`, `provider.health`, `settings.save`, `backup.create`. |
| `message` | yes | Safe, human-readable summary, redacted and path-scrubbed. No generated content, prompts, user payloads or stack traces. |
| `trace_id` | when available | Correlation id for one API/request chain. The host request id is the default trace/request id; Python accepts/returns `x-request-id` and carries it through `WorkflowStepRequest` and provider `RequestExtensions.trace_id` where supported. |
| `request_id` | when available | Runtime/provider request id, distinct from `trace_id`. The runtime already returns one per inference call. |
| `parent_occurrence_id` | only for a causal new occurrence | Id of the occurrence that caused a newly created occurrence (a distinct higher-level wrapper, or the terminal error linked to a preceding retried-attempt warning). Pure propagation keeps the same `occurrence_id` and leaves this field null. |
| `run_id`, `step_id`, `attempt` | when in workflow context | Durable workflow context; bind into Python log context for the whole step call, not only the HTTP middleware. |
| `workflow_id`, `workflow_version`, `project_id` | when in workflow context | Safe identifiers for filtering. |
| `provider_id`, `model_id`, `integration_id`, `connection_id` | when applicable | Safe provider/integration identifiers. Model ids are treated as opaque identifiers and redacted/path-scrubbed if they contain path-like text. |
| `retryable` | optional | Whether retrying may succeed, matching the Python error hierarchy. |
| `fingerprint`, `fingerprint_version` | warning/error | Versioned grouping key (§7). `fingerprint_version` is `v1` initially. |
| `details` | optional | Strictly allowlisted small scalar fields (status code, attempt number, setting name, counts, limit names, error family). No free-form request/response bodies, prompts, headers, credentials, SQL parameters or artifact content. |
| `exception` | error only, debug log optional | Exception type and stack trace only in logs. Durable occurrences keep only exception type and a safe summary; stack traces remain in debug/error log output, never in the queryable table by default. |

**Non-2xx and transport propagation.** The runtime exception handlers create
one owned occurrence for an operational failure and include it in the
`diagnostic_events` array of the `ErrorResponse` envelope. The host client reads
that array for every non-2xx response. If the array contains an occurrence id,
the host stores that occurrence once under the same id and does not create a
host error for the same failure; the failed step still records its status and
message in run state, but run/step state is not a second occurrence. If no event
is present (old runtime, transport failure, timeout, TLS/auth refusal before
the runtime handler, or malformed body), the host owns exactly one error
occurrence at the host boundary (`host.runtime-unreachable`,
`host.runtime-timeout`, `host.runtime-invalid-response`, etc.). Expected
runtime validation failures for direct API calls follow §4; for the workflow
step endpoint, an invalid request is a contract defect and produces a runtime
error occurrence.

Existing string lists stay for compatibility: `run_steps.diagnostics_json`,
`run_events` payloads and `WorkflowStepResult.diagnostics` remain string arrays
in the first follow-up. Structured records are added beside them as an optional
`diagnostic_events` array on `WorkflowStepResult` and the runtime
`ErrorResponse` envelope, plus occurrence rows in `runs.db`. New readers prefer
structured records and fall back to strings for old runs. This avoids a breaking
OpenAPI change during rollout.

### 3.2 C# and Python placement

- **C#:** add `StoryForge.Core.Diagnostics` with the immutable records/enums
  (`DiagnosticEvent`, `ErrorOccurrence`, `DiagnosticSeverity`,
  `DiagnosticCategory`, `DiagnosticSourceBoundary`), the stable code registry,
  fingerprint builder and redaction/allowlist helpers. `StoryForge.Core` stays
  free of host, conductor and storage dependencies. The host and conductor
  depend on it; the host owns persistence and API serialization. A narrow
  `IDiagnosticSink` abstraction lets the conductor emit occurrences without
  knowing whether the destination is `runs.db`; the host supplies the sink.
- **Python:** add `inference.contracts.diagnostics` with Pydantic models,
  severity/code constants, a redacting factory and the same fingerprint
  algorithm. `monitoring.logging` accepts a diagnostic event or a mapping with
  the canonical fields and keeps existing `extra` compatibility. Workflow
  handlers return structured event objects beside string diagnostics.
- **Contract check:** a shared JSON Schema plus fixture files are validated by
  a C# unit test and a Python unit test. Both implementations must produce the
  same fingerprint for the same fixture and the same redacted output for a
  shared corpus of secret/path samples.
- **API shape:** storage and the workflow wire use the canonical snake_case
  fields. The host application API maps them to camelCase DTOs, matching the
  existing API convention.

## 4. Semantics and classification rules

Severity describes the operation, not the workflow status. This keeps a
business rejection or failed quality check from inflating defect counts.

| Kind of event | Severity/record | Examples | Notes |
|---|---|---|---|
| Unexpected application defect | `error` occurrence; log with stack | unhandled exception → 500; SQLite read/write failure; invalid stored JSON that should be impossible; runtime returned invalid JSON; missing required internal service; unhandled background exception | Requires investigation. Category is `host`, `runtime`, `storage`, etc. Source boundary is where it was caught. |
| Operational failure requiring action | `error` occurrence; log | runtime unreachable; provider credentials rejected; provider unavailable after retries; step timeout; connection vault unavailable; backup write failure; migration failure | Failure may be caused by configuration or an external service; still an error for the failed operation. |
| Recoverable/degraded condition | `warning` occurrence; log | retryable provider call failed then retry succeeded; JSON schema dropped and retry succeeded; provider health probe degraded; environment credential deprecated; integration override directory missing; config migration rewrote a field; connection verification failed but service continues | Record once per attempt/scenario that emits it, not once at every layer. A later success does not erase the warning; it can be linked to the run/step and resolved by context. |
| Expected validation/business outcome | Run/step/API result only; no operational occurrence (debug log optional) | invalid request body; missing required workflow input; package validation diagnostics; `evaluate` conditions failing; automatic evaluation retry; approval rejected; change requested; false `when` skip; waiting for approval; directory/file not found for a user-supplied path | Preserve as typed API error or run event/step state. Do not assign `error` severity. A validation failure that reveals a broken package can still produce an explicit `warning`/`error` only when it indicates an operational problem (for example package discovery unexpectedly throws I/O error). |
| Normal step notes | `debug` log or step output only; no occurrence | `svg.sanitize` rewrites (the rewrites are already returned as `replacements`); normal plan output parsing; mode/model selection details | These are useful context, not warnings. |
| Diagnostic noise | `debug` only; never SQLite | request flow details, retry delays, model selection scores, safe configuration summaries, provider request/response metadata (no bodies) | Enabled for targeted support; controlled by log level/category, bounded and rotated. |

Specific classifications:

- **Package validation** keeps its existing `WorkflowDiagnostic` codes and
  messages. It is an expected input/package result; `workflow validate` exit 3
  and API 400/422 responses are not defects. An I/O failure while discovering
  packages (unreadable directory, unexpected exception) is an operational
  warning or error occurrence with its own code.
- **Run input validation** (`invalidInput: true`, missing step input) is an
  expected input outcome. It remains a failed run with its diagnostic message
  and event, but does not create an operational error occurrence.
- **Evaluation and retry routing** stays normal. A failed `evaluate` condition
  is a structured result and `evaluation.failed` event; a retry is not a
  warning unless the underlying provider attempt itself failed (which is a
  recoverable provider warning). Exhausted evaluation retries end the run as
  failed with an explanatory business outcome; they are not an application
  defect. The run's `error` text remains useful for the UI, but occurrence
  reporting treats it as a workflow outcome, not a defect.
- **Approval decisions** are business outcomes: `approval.rejected` cancels the
  run as expected; change requests reset steps as expected. No error or warning
  occurrence.
- **Skipped steps** are expected routing. `step.skipped` is an event, not an
  error.
- **Provider failures:** the workflow runtime owns a step attempt's provider
  retry lifecycle and creates exactly one occurrence per failed provider call.
  A failed call that is followed by a retry is a `warning` occurrence (with the
  call's attempt index in safe `details`); the final failed call that ends the
  step attempt is the single `error` occurrence for that attempt (with
  `parent_occurrence_id` pointing to the prior retried warning, if any). A call
  that succeeds after retries leaves the retried warnings in history and no
  error. The final error occurrence is the same record as the last failed call,
  not an additional wrapper. Adapters and the inference service do not also log
  or persist an unlinked warning for the same provider call.
- **Connection/capability refusals** are operational configuration errors
  (`workflow.connection-binding-missing`,
  `workflow.connection-authorization-failed`, etc.) with a code and run/step
  context; they are not generic validation-outcome errors.
- **Warnings visible where:** users see actionable warnings in run/step
  diagnostics (for example provider rate limit or degraded provider) as a
  short message and suggested action; operators see them via diagnostics
  command/API and logs; developers see stack/causal detail only in debug/error
  logs. Stack traces and internal details are never shown in user-facing API
  responses.
- **Workflow status versus diagnostic:** a run can be `failed` with only
  expected business/validation diagnostics (no operational error), and a run
  can be `succeeded` while carrying a warning occurrence (for example a retry
  recovered or an SVG was sanitized). Never derive occurrence severity from
  `runs.status`.

## 5. Boundary ownership, propagation and deduplication

Every failing operation has one **owning boundary** that creates the occurrence.
The rule is “create where the outcome is known, not where an exception first
appears”.

| Boundary | Owns occurrences for | Must not do |
|---|---|---|
| Host API middleware / endpoint wrapper | uncaught host request exceptions, request validation not handled by a domain rule, body/security middleware failures | Re-label an expected 4xx domain outcome as an application error |
| Host CLI | command-level unexpected failures and operational failures not already recorded by a run | Duplicate a run failure that is already recorded through the conductor |
| Conductor / run service | failures where no runtime occurrence exists: background/lease/store failures, package reload failures, missing connection authorization during execution, own pre-dispatch errors; it persists runtime occurrences returned to it but creates no new occurrence for a failed runtime step or run | Log a new error for a runtime error that it forwards; create a second occurrence for a failed step/run whose runtime occurrence was already returned; persist a business/validation outcome as an operational error |
| Python workflow runtime | step-level unexpected exceptions, each failed provider call with its retry/terminal severity, non-provider step failures, structured step diagnostics; it sends these in `WorkflowStepResult.diagnostic_events` or the HTTP `ErrorResponse.diagnostic_events` | Re-log the same exception at handler, service and request middleware layers; create a second occurrence for a provider call already logged/persisted by the service; wrap a returned runtime failure in a new host occurrence |
| Inference service HTTP boundary | direct `/v1/inference` and `/v1/admin` failures, unexpected 500s, request-level validation only if not an expected outcome | Log a second unlinked error for a typed error already turned into a step failure; log unhandled exceptions twice (service + middleware) |
| Provider adapter | no separate durable occurrence by default; attaches typed error, status family, retryability and safe provider details to the exception | Emit warning/error lines for the same `InferenceError` already owned by the service/workflow boundary |
| Integration catalog | startup/config warnings and validation errors that prevent or degrade catalog loading | Duplicate warnings for each request that later discovers the same disabled integration |

Propagation rules:

1. An occurrence is created once with a unique `occurrence_id`, its owning
   `source_boundary`, code, category, operation and safe context.
2. When an error crosses a boundary, the upper layer keeps the same occurrence
   (or sets `parent_occurrence_id` when wrapping a different failure) and adds
   identifiers/context. It does not increment a count by creating a new
   occurrence or log line for the same event.
3. Logging is a projection of the occurrence at the owning boundary; it is not
   a separate occurrence. A lower layer may log a debug line, but no warning or
   error duplicate. For the current Python pattern where adapters, service and
   request middleware each log, consolidate existing warning logs at the
   owning boundary during implementation.
4. The workflow response or HTTP error envelope carries structured events (and
   their ids) back to the host. The host persists run-linked runtime
   occurrences in `runs.db` in the step/run transaction savepoint defined in
   §8.2, using the occurrence id for idempotent/deduplicated storage
   (`occurrence_id` primary key or unique index). Retries, replays and repeated
   runtime responses therefore cannot insert duplicates.
5. If the runtime must persist its own direct-runtime occurrences in
   `inference.db` (follow-up), it stores only failures owned by the inference
   HTTP boundary. Workflow-step failures are owned by the workflow/host run
   path and are not duplicated into `inference.db`.
6. **Retry and run-level rule:** §4 is the single normative retry lifecycle
   rule. The conductor records the step/run outcome and persists returned
   occurrences without emitting a second occurrence for the same failed step
   or run. A background worker catch emits an occurrence only if it aborts an
   operation that has no owned occurrence yet (for example a store error before
   a run result is written).
7. **Host wrapper rule:** the host creates a new occurrence for a runtime call
   only when the runtime provided no occurrence id (transport failure, timeout,
   invalid response, or an older runtime without structured events). When a
   runtime error envelope already carries an occurrence id, the host links the
   run/step to that occurrence and does not create a wrapper.
8. `AuthEventLog` stays an audit stream with its own file and semantics. It is
   not merged into occurrence counts or reclassified; a future operator view
   can show it separately.

## 6. Correlation and causal context

Decided wire contract:

- **Host request chain:** `SystemEndpoints.UseRequestId` sets
  `context.TraceIdentifier` from a valid incoming `X-Request-Id` or a new UUID.
  Store that value in an async-local request context and use it as `trace_id`
  for host logs, API error responses and host-created occurrences. Responses
  continue to echo `X-Request-Id`.
- **Host → runtime:** `WorkflowStepRuntimeClient` sends the header
  `X-Request-Id: <trace_id>` on every workflow step call. Add an optional
  `trace_id` field to `WorkflowStepRequest` (`^[A-Za-z0-9._:-]{1,128}$`) and
  set it to the same host trace id. Do **not** repurpose the existing
  `WorkflowStepRequest.request_id` or inference `request_id`: those remain
  provider/runtime provenance ids and the host leaves the step request's
  `request_id` unset unless it explicitly has a provenance id. The runtime
  `request_context` middleware accepts the header, binds `trace_id` and the
  request's own correlation/`request_id` into log context, and echoes the
  authoritative header value. Malformed header values are replaced, never
  logged.
- **Background and restart execution:** when a run executes without an HTTP
  request, generate a fresh valid UUID (`N` format) as `trace_id` at the start
  of `ExecuteAsync`/resume and reuse it for every runtime call and occurrence in
  that execution. It does not need to be stable across retries; each execution
  gets its own trace id while `run_id`/`step_id`/`attempt` provide durable
  linkage.
- **Workflow service:** before dispatch, bind `run_id`, `step_id`, `attempt`,
  `project_id`, `workflow_id`, `workflow_version` and `trace_id` so every log in
  the handler, inference service call and provider adapter shares the workflow
  context, not only the HTTP request id. Clear context in `finally`.
- **Provider calls:** propagate the step's `trace_id` through existing
  `RequestExtensions.trace_id` when constructing inference requests (where the
  request contract supports it); preserve provider `request_id` separately.
  Provider adapters put upstream request ids in `request_id`/safe details, never
  in `trace_id`.
- **Causal links:** set `parent_occurrence_id` only when a new occurrence is
  causally linked to an existing one: a distinct higher-level wrapper (for
  example a host recovery failure caused by a storage error), or a terminal
  provider error linked to the preceding retried-attempt warning (§4). When an
  error is simply propagated, retain the same occurrence id and leave the field
  null. Run events keep their existing `sequence`; an optional `traceId` on run
  events can link events to the request that caused them.
- **Durable run context:** runs already have `run_id`, workflow id/version,
  project id and step/attempt. Persist `trace_id` on occurrences and on the
  originating run event/step row where available; do not add required columns
  to existing API DTOs in the first slice.

This uses the existing opaque `X-Request-Id`; adopting W3C `traceparent` later
would add a new optional field, not rename `trace_id`.

## 7. Fingerprinting

- Fingerprints group repeated occurrences without replacing individual rows.
  Store `fingerprint` and `fingerprint_version` on each occurrence; aggregate on
  read (`COUNT(*)`, first/last seen, affected runs). Do not add a separate
  summary table unless volume or query measurements require it.
- **Version and digest:** `fingerprint_version = "v1"`. The canonical input is
  a JSON object with exactly these eight keys:
  `{"category":...,"code":...,"error_family":...,"http_status":...,
  "integration_id":...,"operation":...,"provider_id":...,
  "source_boundary":...}` (keys sorted alphabetically in the serialized form).
  All seven string values are trimmed, Unicode NFC and lower-cased; absent
  values are the empty string. String values are ASCII-constrained by the code
  registry/identifier rules (any non-ASCII input is replaced with `?` before
  hashing so C# and Python produce identical bytes). `http_status` is an
  integer or JSON `null`. Serialize the object with no insignificant
  whitespace (separators `:` and `,`), RFC 8259 string escaping, and UTF-8;
  compute SHA-256 and set `fingerprint = "v1:" + first 32 lowercase hex
  characters` (128 bits). The shared fixture files are authoritative for the
  exact bytes and escaping (implementations must disable encoder-specific HTML
  escaping such as .NET's `<`, `>`, `&` escaping and match the fixtures). The
  full digest is not stored.
- **Exact v1 inputs:**
  - `category` — `category` field;
  - `code` — stable registry code;
  - `error_family` — exception class name or provider error family (for
    example `sqliteexception`, `providertimeouterror`), empty for non-exception
    operational results;
  - `http_status` — HTTP/upstream status when one exists, otherwise null;
  - `integration_id` — normalized integration identifier when present;
  - `operation` — `operation` field;
  - `provider_id` — normalized provider identifier when present;
  - `source_boundary` — owning boundary, not each forwarding layer.
- **Explicitly excluded:** `severity` (a code has stable severity semantics;
  the same code can be warning on a recovered retry and error on the terminal
  call while grouping together), user/connection ids, project/run/step/attempt
  ids, timestamps, request/trace/occurrence ids, absolute or relative paths,
  model ids, messages, prompts, model output, SQL text, count/duration values
  and all free-form `details`. This keeps retries and different runs in one
  group while `code`, `error_family`, boundary, operation and provider keep
  materially different failures apart.
- The canonical normalization and fingerprint vectors live in the shared
  contract artifact (`schemas/diagnostics.schema.json` plus
  `schemas/fixtures/diagnostics/`); C# and Python tests consume the same
  fixture vectors, and neither implementation owns normalization independently.
  Any change to keys or normalization bumps the fingerprint version; old rows
  keep their old fingerprint/version and queries group by
  `(fingerprint_version, fingerprint)`.
- `code` and `category` come from a shared registry; unknown third-party or new
  codes are accepted as strings but flagged in contract tests so typos are
  caught.   Package validation codes can be mapped to `validation` category
  without changing their existing values.

**Phase 3 evaluation:** see
[diagnostics-evaluation.md](diagnostics-evaluation.md) for measurements and the
recorded decision. At the 50,000-row retention cap, indexed fingerprint groups
aggregate in about 25 ms; no summary table and no W3C `traceparent` are adopted
now. Occurrence rows remain the source of truth, `fingerprint_version` stays
`v1`, and no schema change is needed for this evaluation.

## 8. Persistence and logging options

### 8.1 Options evaluated

| Option | Durable query | Boundary fit | Backup/retention | Verdict |
|---|---|---|---|---|
| A. Reuse existing SQLite by owner: host `runs.db` for host/conductor and run-linked step occurrences; Python `inference.db` later for runtime-owned direct errors. First slice uses the host half only (A1). | Yes | Host owns `runs.db`; Python owns `inference.db`; no cross-process writer on one database. Runtime step occurrences cross the existing response boundary as structured events. | Host backup scrubs occurrences from copied `runs.db`; `inference.db` stays excluded. Retention per store; existing migration mechanisms apply. | **Recommended.** Reuses existing SQLite infrastructure and ownership, no new file, matches existing project/host boundaries. |
| B. New host-owned `diagnostics.db`. | Yes | Single store, but Python cannot write it safely without a host ingest path; direct runtime failures would still need a second local store or logs. | New file must be excluded/documented in backups; another database to open, migrate, secure and vacuum. | Rejected for now: a separate store only pays off with a measured need and still does not solve runtime ownership by itself. |
| C. File-only JSONL logs queried by scanning files. | Weak | Easy, but rotation/deletion loses history; filtering/grouping by run/step/fingerprint requires scanning and parsing; concurrent writers and partial lines complicate queries. | Log rotation is simple; no transactional update with step state. | Keep for transient debug/info logs, not durable occurrences. |
| D. Put occurrences in `app.db` only. | Yes | `app.db` holds owner/session/token hashes, preferences, connection metadata and grants; wrong owner and lifecycle. | Mixes security state with operational history; host backup already scrubs parts of `app.db`. | Rejected. |
| E. Put all occurrences in `inference.db` only. | Yes | Host would depend on the Python runtime being available to record host/CLI/API errors; mixes host and runtime ownership; the file is excluded from host backups. | Wrong lifecycle and a runtime outage would lose host diagnostics. | Rejected. |

### 8.2 Recommended storage layout

**Host `runs.db` (first slice):**

Add `diagnostic_occurrences` with fields sufficient to query without joining
logs:

```text
occurrence_id TEXT PRIMARY KEY
created_at TEXT NOT NULL              -- UTC ISO 8601
severity TEXT NOT NULL                -- 'error' | 'warning'
category TEXT NOT NULL
source_boundary TEXT NOT NULL
operation TEXT NOT NULL
code TEXT NOT NULL
message TEXT NOT NULL                 -- redacted, path-scrubbed, bounded length
trace_id TEXT NULL
request_id TEXT NULL
parent_occurrence_id TEXT NULL
run_id TEXT NULL
step_id TEXT NULL
attempt INTEGER NULL
project_id TEXT NULL
workflow_id TEXT NULL
workflow_version TEXT NULL
provider_id TEXT NULL
model_id TEXT NULL
integration_id TEXT NULL
connection_id TEXT NULL
retryable INTEGER NULL
fingerprint TEXT NOT NULL
fingerprint_version TEXT NOT NULL
details_json TEXT NULL                -- allowlisted safe fields only
exception_type TEXT NULL
```

Add indexes for the planned queries: `(created_at)`, `(severity, created_at)`,
`(category, created_at)`, `(source_boundary, created_at)`, `(run_id)`,
`(step_id, attempt)`, `(workflow_id, created_at)`, `(provider_id)` /
`(integration_id)`, `(fingerprint_version, fingerprint, created_at)`. Nullable
columns keep non-run host errors possible.

Host and conductor writes use a parameterized `INSERT OR IGNORE` inside a
SQLite `SAVEPOINT diagnostic_occurrences` in the existing finalize path:

- `FinishStepAttempt` (used by `FinishStep`, `FinishStepWithArtifact` and
  `FinishFailedEvaluation`) inserts the runtime-returned occurrences in the
  same outer transaction as the step row and `step.finished` event, populating
  `run_id`/`step_id`/`attempt` from the step context when missing. The later
  `Fail`/`Transition(run.failed)` call passes no occurrences, so it updates run
  status and the event without creating a second record.
- `Transition` (used by `Fail` and conductor-owned run failures) inserts any
  conductor-owned occurrences in the same transaction as the status update and
  event; `RecordRefusedAttempt` goes through `StartStep` + `FinishStep` so its
  occurrence shares the step transaction.
- CLI/startup/API failures without a run use a separate best-effort insert with
  nullable run/step fields.

The savepoint is released before the outer transaction commits. If an
occurrence insert fails (for example a serialization or constraint error), only
the savepoint rolls back; the step result or run transition still commits, and
the failure is sent to the host log file if available. The outer commit still
requires SQLite itself to be writable: a disk-full failure at commit affects
the user operation itself, not only diagnostics. Phase 1 item 3 tests must
cover occurrence-insert failure and outer-commit failure explicitly. Inserts
use the unique occurrence id so a retried response or reconciliation cannot
duplicate an occurrence. This preserves the rule that a diagnostic write never
breaks the user operation when the database can still commit.

**Python `inference.db` (direct runtime history):**

A `diagnostic_occurrences` table with the same columns and indexes stores errors
owned by the inference HTTP boundary (direct `/v1/inference`, admin and startup
failures). It is not written for workflow-step errors that the host persists.
The table uses the existing `PRAGMA user_version` migration pattern (schema v3)
and WAL/busy-timeout settings; no foreign keys to runtime config. It applies the
same 30-day / 50,000-row retention and exposes
`GET /v1/admin/diagnostics/occurrences` with filters and redaction under the
existing `admin` scope. The host CLI/API query path merges local `runs.db`
occurrences with runtime occurrences when the runtime is reachable, orders by
time and dedupes by `occurrence_id` (host wins on a duplicate). An unreachable
runtime returns host records plus a non-fatal `runtimeUnavailable` indicator.

**Transient logs (existing JSONL + Python stdout):**

- Host log remains `data/logs/host-yyyyMMdd.jsonl` with 14-day retention. Add
  optional scopes and the shared structured fields to lines where available;
  keep raw framework logs compatible. Redact before write. No SQLite insert
  for `debug` or informational entries.
- Python keeps stdout JSON/plain logging and supports an optional rotating
  JSONL file sink in `data/logs/`. Set `INFERENCE_LOG_FILE` for one explicit
  JSONL file or `INFERENCE_LOG_DIR` for dated files in a directory; rotation
  and 14-day retention apply. Lines are redacted and path-scrubbed before
  write, write failures never fail a request, and the file is not the durable
  occurrence store. The diagnostics bundle captures the runtime log files from
  `data/logs/`; packaged installs can also redirect runtime stdout to a file
  there.
- Keep `auth.log` separate; do not fold its audit lines into warning counts.
  The diagnostics bundle includes `auth.log` as a clearly labeled audit
  artifact (secrets are absent by contract), not as error history.

### 8.3 Queries and reporting

Minimum query dimensions, all backed by table indexes:

- time range (default last 24 hours, max 30 days);
- severity (error, warning, both);
- category and source boundary;
- stable code and operation;
- workflow id/version, run id, step id, attempt, project id;
- provider/integration/connection id;
- fingerprint (grouped count, first/last seen, sample/related occurrences);
- trace/request id for a support incident.

Access (host and run-linked workflow occurrences, merged with direct runtime
occurrences when the runtime is reachable):

- CLI: `StoryForge.App diagnostics --errors [--since <duration>] [--severity
  error|warning] [--category ...] [--boundary ...] [--run <id>] [--step <id>]
  [--workflow <id[@version]>] [--provider <id>] [--fingerprint <id>] [--json]`.
  Reuse `DiagnosticsOptions` parsing and output style. Text output is compact;
  JSON output contains the canonical fields.
- Host API: `GET /api/diagnostics/occurrences` with the same filters and
  `limit`/`offset` (default 50, max 100), requiring `read` scope in Network
  mode; `GET /api/diagnostics/occurrences/{occurrenceId}` for detail; optional
  `GET /api/diagnostics/fingerprints` summary. No mutation routes. OpenAPI
  contract must be regenerated when implemented.
- Diagnostics bundle: includes a bounded recent error/warning summary (counts
  by severity/fingerprint and last N occurrences, redacted), `auth.log`
  separately and the captured runtime logs, so a support bundle answers “what
  failed recently” without scanning logs; the 24-hour lifetime and size bounds
  stay in place.
- Settings UI: shows a filtered error/warning list, fingerprint groups and
  run/step links; the Run detail page shows structured codes/severity alongside
  existing step diagnostics when available. Debug records never appear in the
  occurrence API or UI.
- Debug diagnostics: accessed only through log files/stdout as described in
  §8.4, never through the occurrence API.

### 8.4 Debug controls, volume and privacy

- Default log level remains informational for host and runtime. Debug is
  opt-in through existing configuration patterns: host logging configuration
  from `appsettings.json` (`Logging:LogLevel`) or environment keys such as
  `Logging__LogLevel__Default=Debug` and
  `Logging__LogLevel__StoryForge=Debug` (for example to target only
  `StoryForge.Conductor` logger categories), and runtime
  `INFERENCE_LOG_LEVEL=DEBUG` and `INFERENCE_LOG_JSON=true` (bootstrap
  environment, already validated). There is no new per-request debug switch;
  per-category debug presets are not added yet because global `DEBUG` plus
  normal logger categories cover supported support sessions. The optional
  JSONL sink uses the same redaction and path scrubbing as stdout.
- Debug output never includes generated content, prompt text, full request or
  response bodies, headers, tokens or local file paths. Use safe metadata
  (ids, counts, durations, selection names, model/provider identifiers).
- Debug entries are rotated/deleted with their log files (14 days host;
  bounded runtime log), not stored in SQLite. Bound individual messages and
  exception traces; avoid logging in hot loops per token/chunk unless behind an
  explicit debug category and rate limit.
- No remote telemetry, upload or consent flow is included; opt-in telemetry is
  a separate issue. Diagnostics bundles are local files and remain explicit
  user-initiated support artifacts.

## 9. Redaction, safety and retention

### 9.1 Central redaction

- One shared redaction specification in C# (`SecretRedaction` extended or
  wrapped by `StoryForge.Core.Diagnostics`) and Python
  (`monitoring.logging.redact`), tested against a shared corpus:
  - `Authorization` headers, `Bearer` tokens, cookies, `sf_session`/`sf_csrf`,
    `X-API-Key`, API keys and provider key shapes, setup/pairing tokens,
    sensitive query parameters, secret-named JSON/YAML fields.
  - Python and C# patterns must cover the same documented samples; add tests
    for both when a new pattern is introduced. Do not rely on one language's
    regexes being a superset.
- Redact before a log line is written and before an occurrence row is inserted.
  Run redaction again at every output boundary (API response, CLI output,
  diagnostics bundle) as defense in depth. Existing bundle path scrubbing and
  secret removal tests must continue to pass.
- **Path handling:** normalize data directory, home directory, package roots
  and absolute artifact paths to stable placeholders (`<data>`, `<home>`,
  `<package>`, `<artifact>`) before persisting/logging where the path is not
  needed for diagnosis. Never store arbitrary exception messages without
  scrubbing paths; Python `redact` must gain path scrubbing to match the
  public error detail behavior in `InferenceError`.
- **Allowlist metadata:** only named safe keys in `details` survive. Reject or
  drop unknown keys, nested free-form objects, arrays of content, request/response
  bodies, prompts, generated text, SQL parameters, file bytes, authorization
  headers and settings values. Store setting *names* and limits, not values
  that may be secret.
- **Length bounds:** cap `message` (for example 1,000 characters), code and
  identifiers (128 characters), `details_json` (for example 4 KiB) and stack
  traces in logs; reject or truncate with an explicit marker, never split a
  UTF-8 sequence or leave a secret at a truncation boundary.
- **Identifiers:** validate request/trace ids with the existing conservative
  pattern (`[A-Za-z0-9._:-]{1,128}`) and generate occurrence ids locally; do
  not accept free-form caller text as an id.

### 9.2 Retention and cleanup

The occurrence retention defaults below are implemented in both host and
runtime stores (30 days or 50,000 rows, whichever comes first). Other rows
describe existing behavior or remaining work:

| Data | Retention | Cleanup | Notes |
|---|---|---|---|
| Durable error/warning occurrences in `runs.db` | 30 days or 50,000 rows per store, whichever comes first | Daily and at startup; delete oldest by `created_at`, then optionally `PRAGMA optimize`; no hard-delete guarantee for SQLite free pages | Runs/steps/events keep their own diagnostics; occurrence cleanup does not alter run history. |
| Runtime direct occurrences in `inference.db` | 30 days or 50,000 rows | Same schedule inside runtime startup/request timer | Implemented in runtime schema version 3; same table shape, no cross-store joins at runtime. |
| Host JSONL logs | 14 days (existing) | On date rollover (existing) | Keep current behavior. |
| Runtime stdout / JSONL log file | 14 days | Date/size rotation cleanup | Optional sink via `INFERENCE_LOG_FILE`/`INFERENCE_LOG_DIR`; write failures never fail requests. |
| Diagnostics bundles | 24 hours (existing) | On create/download (existing) | Keep current behavior. |
| Auth audit log | 1 MiB active + one previous file (existing) | Rotation (existing) | Separate from occurrence retention. |

Cleanup must be best-effort and never break a request or startup. Log cleanup
failures only at debug level (or a single warning occurrence if the store is
healthy) to avoid recursive diagnostic failures. Cap occurrence counts so a
crash loop cannot grow SQLite without bound. Do not VACUUM on every cleanup;
if disk reclamation is required, schedule a bounded optimize/vacuum policy in
follow-up.

### 9.3 Migration

- **Host (implemented):** add the table/index creation to
  `WorkflowRunStore.Initialize` using `CREATE TABLE IF NOT EXISTS` and
  `CREATE INDEX IF NOT EXISTS`, following the store's existing additive
  migration style. No existing column changes are required. Older hosts
  ignore the table; downgrade leaves it harmlessly in place.
- **Runtime (implemented; schema version 3):** add a new `PRAGMA user_version`
  schema step with the same table and indices. Older runtime builds ignore the
  table. No backfill is required in the first slice: historic
  `diagnostics_json` strings lack codes, boundaries, severity and safe
  classifications, and copying them could import unredacted legacy text. Old
  runs remain readable through their existing fields; their diagnostics can be
  mapped lazily in future if needed.
- Existing API and workflow string diagnostics remain valid during rollout;
  new structured fields are optional and additive. Contract tests and OpenAPI
  drift regeneration are required when the schemas change.

### 9.4 Backup and restore

- **Project backup/exports:** exclude diagnostic occurrences and logs. They
  describe the local installation and time-limited failures, not project
  content; the existing project backup table list must not include
  `diagnostic_occurrences`. Restore must not import stale occurrences or
  overwrite the current diagnostics table. Run history already carries the
  run/step events and failure text needed for project recovery.
- **Host backup:** operational occurrences and logs are excluded from the
  archive. Host backup copies `runs.db` as a whole, so it runs a scrub step
  (analogous to `ScrubConnectionTables` for `app.db`) that deletes
  `diagnostic_occurrences` rows and vacuums the copied `runs.db` when the table
  exists; this avoids carrying host paths, provider ids and stale errors into
  backups. Project backup table lists omit `diagnostic_occurrences`. Restore
  does not recreate past diagnostics and never imports stale occurrences or
  overwrites the live diagnostics table; normal startup initializes the schema
  and the live host repopulates occurrences. `inference.db` remains excluded as
  today, so runtime direct occurrences are not backed up either. `auth.log`,
  `data/logs/` and `data/diagnostics/` remain excluded.
- **Diagnostics bundles:** include current errors/warnings summary, separated
  `auth.log` and captured runtime logs as an explicit support artifact; bundles
  are not backups and expire after 24 hours. Never include the vault, keys,
  `inference.db` copies or secrets.
- **No restore endpoint for diagnostics.** Restoring a host backup must leave
  or initialize the diagnostics schema through normal startup, not copy old
  rows from the archive.

## 10. Phased implementation plan (historical)

The phases below record the original plan. Implemented work includes the shared
envelope and registry, correlation, host and direct-runtime occurrence
persistence, merged read APIs and diagnostics bundle summaries, backup
scrubbing, the runtime log sink, and the Settings UI **Errors and warnings**
panel. Other items remain design proposals or deferred work. Each phase was
split into focused follow-up issues with their own tests and review; the
original design issue changed no runtime behavior.

**First concrete follow-up:** the Phase 1 item 1 contract/code-registry issue
must land first; it defines the shared envelope, fixtures, redaction and
fingerprint required by items 2–5. Item 2 (correlation/transport) follows, then
items 3 (persistence), 4 (read surface) and 5 (swallowed failures). Item 3 is
the largest work item. The health-probe correction in item 4 is independent of
the rest and can ship as a small prerequisite fix. The minimum useful first
slice is all five Phase 1 items; item 1 alone adds no queryable history.

### Minimum useful first slice (Phase 1)

1. **Shared diagnostic contract and code registry:** add
   `schemas/diagnostics.schema.json`, C# `StoryForge.Core.Diagnostics` and
   Python `inference.contracts.diagnostics`, shared fixtures, redaction/path
   scrubbing and fingerprint tests.
2. **Correlation across the workflow boundary:** host generates/passes
   `trace_id`/`X-Request-Id`; runtime middleware and workflow service bind
   request/run/step/attempt context; host client parses structured diagnostics
   and preserves error code/retryable; keep string diagnostics compatible.
3. **Host/conductor occurrence persistence:** add `diagnostic_occurrences` to
   `runs.db`; persist errors/warnings from API middleware, background run
   failures, conductor failures and structured runtime step results in the
   owning transaction/path; classify expected business/validation outcomes so
   they do not create operational occurrences; add bounded cleanup.
4. **Minimum read surface:** `diagnostics --errors` with filters and JSON, plus
   the additive read-only host routes `GET /api/diagnostics/occurrences` and
   `GET /api/diagnostics/occurrences/{occurrenceId}` (OpenAPI regenerated), and
   a redacted recent summary in the diagnostics bundle. Correct the existing
   diagnostics command, bundle and readiness probes from `/health` to
   `/v1/health` through one shared runtime health-probe helper, so a healthy
   runtime is not reported as `reachable (404)` or `runtime degraded` in
   `/api/health/ready` and readiness summary. Add tests with a healthy runtime
   (not only an unreachable one).
5. **Observability of swallowed failures:** replace silent background/loop
   catches with one owned occurrence/log, while preserving the rule that a
   diagnostic write failure never breaks the operation. Consolidate duplicate
   Python provider/service warning logs at the owning boundary.

Why this is the minimum: it delivers end-to-end correlation, structured
occurrences for real failures, queryable error history without a new database,
and no duplicate logging across the main C#→Python path. It deliberately
leaves UI and direct runtime-history persistence out; direct runtime errors
stay in structured stdout until Phase 2 adds `inference.db` persistence and a
capture path (the packaged installer does not capture runtime stdout today).

### Phase 2: runtime and integration coverage

- **Implemented (runtime schema version 3):** add `diagnostic_occurrences` to
  `inference.db` for direct inference/admin/startup failures, with retention and
  an admin-scoped runtime route
  `GET /v1/admin/diagnostics/occurrences`, with matching id listing for exact
  cross-store de-duplication and SQL fingerprint aggregation for the host
  summary and diagnostics bundle. The host CLI/API presents a unified result:
  it queries local `runs.db`, proxies the runtime admin routes when the runtime
  is reachable, merges records ordered by time and dedupes by `occurrence_id`
  (host wins if an id is somehow present in both) without a fixed row cap; if
  the runtime is unreachable, it returns host records plus a non-fatal
  `runtimeUnavailable` indicator. The diagnostics bundle summary also merges
  runtime direct occurrences with host occurrences. Workflow-step occurrences
  remain host-owned and are not written to `inference.db`.
- Add stable codes/severity for integration catalog, provider health,
  verification, credential deprecation and configuration migration warnings.
- Add structured host API exception middleware/unhandled exception capture and
  RFC 9457 error envelope alignment with `code`/`traceId`/`diagnostics` where
  compatible (follow `architecture.md` §6.2).
- **Implemented:** include `auth.log` separately in diagnostics bundles and
  add runtime log capture guidance/file sink if needed.
- **Implemented:** add host backup scrub for `diagnostic_occurrences` and
  verify restore leaves the schema clean; add project backup exclusion tests.

### Phase 3: reporting and developer experience

- **Implemented:** Settings UI error/warning list, fingerprint groups and
  run/step deep links using the Phase 1/2 API; show structured step diagnostics
  in run detail.
- **Implemented:** optional runtime JSONL log file sink with rotation/14-day
  retention and bundle inclusion (`INFERENCE_LOG_FILE`/`INFERENCE_LOG_DIR`);
  optional debug category presets remain deferred.
- Evaluate fingerprint summary tables or W3C traceparent if measured volume or
  cross-process tracing requires them; decision and measurements are in
  [diagnostics-evaluation.md](diagnostics-evaluation.md). Neither is adopted
  now; revisit triggers and migration/versioning notes are recorded there.
- Add retention/volume metrics and a diagnostics health check (for example
  counts of recent errors, store write failures, log directory size).

Each phase item above becomes a focused follow-up issue; Phase 1 items 1–5 are
proposed as separate issues so contract, transport, persistence, query and
log-consolidation changes can be reviewed and tested independently.

## 11. Open questions

1. Confirm the retention defaults (30 days / 50,000 occurrences) and whether
   warnings and errors should share one cap or have separate caps.
2. Should expected validation failures be queryable through the same
   `diagnostics --errors` command as a separate `--include-business-outcomes`
   view, or stay only in run/step history? This design keeps them out of
   operational occurrence rows to protect defect counts.
3. How should the packaged installer capture Python runtime stdout (redirect
   to `data/logs/runtime.log`, rotate, or rely on the service manager)? A file
   sink or redirection is needed for troubleshooting runtime startup failures
   when the host is down; the Phase 2 runtime store only covers direct API
   errors once the runtime has started sufficiently to serve them.
4. Which warnings are user-visible in the run UI versus operator-only in
   diagnostics? Proposed: actionable degraded-run warnings appear in run/step
   details; storage/backup/lease/config migration warnings are operator-only.

## 12. Evidence index

| Area | Primary files |
|---|---|
| Host/API/logging | `Application.cs`, `Web/WebCommand.cs`, `DiagnosticsCommand.cs`, `HostLogFileProvider.cs`, `DiagnosticsBundleService.cs`, `SystemEndpoints.cs`, `SystemService.cs`, `SecretRedaction.cs`, `AuthEventLog.cs`, `WorkflowRunEndpoints.cs`, `WorkflowRunApi.cs`, `WorkflowApiModels.cs`, `ProviderSettingsTransport.cs` |
| Conductor/client | `WorkflowRunService.cs`, `WorkflowRunStore.cs`, `WorkflowRunSession.cs`, `WorkflowDiagnostic.cs`, `WorkflowStepRuntimeClient.cs`, `InferenceServiceClient.cs` |
| Python | `src/inference/main.py`, `monitoring/logging.py`, `contracts/exceptions.py`, `services/inference_service.py`, `api/routes.py`, `workflow/service.py`, `workflow/contracts.py`, `workflow/step_support.py`, `workflow/text_handlers.py`, `configuration/settings.py`, `storage/database.py`, `integrations/loader.py` |
| Persistence/backup/docs | `HostBackupService.cs`, `ProjectBackup.cs`, `docs/security-network-mode.md`, `docs/design/provider-credentials.md`, `docs/design/architecture.md` (§5.9, §6.2), `docs/inference-service.md`, `docs/install-and-upgrade.md` |
| Existing tests | `HostLogFileProviderTests.cs`, `DiagnosticsApiTests.cs`, `SystemApiTests.cs`, `tests/unit/test_logging_redaction.py`, `tests/unit/test_log_levels.py` |

## 13. Acceptance criteria mapping

Inventory §2; contracts §3; semantics/classification §4; ownership and
duplicate prevention §5; persistence/logging options §8; correlation,
fingerprinting, redaction, retention and backup/restore §6, §7, §9; phased
plan and first slice §10. Scope is local diagnostics only (§8.4, §10); telemetry
consent/export is separate.
