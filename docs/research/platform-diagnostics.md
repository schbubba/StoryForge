# Platform-wide diagnostic logging for errors, warnings and debug events

Status: implemented. Archived from GitHub issue
[#739](https://github.com/schbubba/StoryForge/issues/739) on 2026-12-20.
The source of truth for the design and implementation status is
[Platform diagnostics](../design/diagnostics.md). Follow-ups #763, #777 and
#778 are complete. No open work remains for this item.

## Summary

Define a consistent, platform-wide approach to capturing, classifying, logging,
and persisting diagnostic information across StoryForge. This covers operational
diagnostics: errors, warnings, and debug-level records. The goal is to preserve
useful boundary and operation context for diagnosis, while keeping durable error
history queryable independently of routine diagnostic output.

## Goals

- Capture diagnostic events at meaningful boundaries across the .NET host/API,
  conductor and workflow execution, Python workflow runtime, inference service,
  integrations/providers, and persistence.
- Define distinct semantics for:
  - **Errors:** failed operations, unexpected exceptions, and conditions
    requiring intervention. Preserve durable, queryable error occurrences.
  - **Warnings:** degraded or potentially problematic conditions where execution
    may continue, including recoverable conditions, approaching limits,
    compatibility concerns, and non-fatal omissions.
  - **Debug diagnostics:** detailed execution and troubleshooting context useful
    during development or targeted support investigations. Define how debug
    output is enabled, scoped, and retained so it does not create unbounded
    noise or expose sensitive data.
- Establish shared structured diagnostic contracts usable consistently across
  C# and Python, including event timestamp, severity/level, stable
  code/category where applicable, source boundary, operation,
  correlation/trace identifiers, workflow/run/step/integration identifiers, and
  safe contextual metadata.
- Preserve origin boundary and relevant operation context as diagnostic events
  and failures propagate across service boundaries.
- Distinguish individual error occurrences from normalized fingerprints so
  recurring failures can be grouped without losing occurrence-level history.
- Define classification rules that distinguish expected business outcomes and
  validation results from warnings, recoverable operational failures, and
  unexpected application defects. Not every unsuccessful workflow outcome is an
  application error.
- Define which diagnostic records are durable and queryable, versus transient
  or routinely rotated debug output. Avoid treating every debug message as a
  persistent error record.
- Evaluate persistence and logging infrastructure. Prefer reusing existing
  SQLite persistence and logging facilities where appropriate; justify separate
  stores only where there is a concrete need.
- Define query and reporting capabilities for errors and warnings by time,
  category, severity, boundary, workflow/run/step, integration/provider, and
  fingerprint. Identify appropriate access to debug diagnostics.
- Establish retention, cleanup, migration, and backup/restore expectations for
  durable records and diagnostic logs.
- Ensure sensitive data is redacted before persistence or logging. Credentials,
  API keys, authorization headers, tokens, and sensitive request/response
  payloads must never be captured.

## Design questions

1. What are the shared diagnostic event and error occurrence contracts, and how
   are they represented consistently across C# and Python?
2. Which boundaries emit diagnostics, and how do we prevent duplicate error
   occurrences as failures propagate?
3. How are correlation IDs and causal relationships preserved across
   host/runtime/service calls?
4. What belongs at error, warning, and debug levels? How are expected domain
   outcomes represented without misclassifying them?
5. Which warnings should be visible to users, operators, or developers, and how
   are they associated with workflow/run/step context?
6. How is debug logging enabled and scoped, and what are its retention, volume,
   and privacy controls?
7. How are error fingerprints generated and versioned without hiding materially
   different failures?
8. Which records require durable persistence, and should they share the existing
   run-state database or use a separate store?
9. What information is safe and useful to retain, and how is redaction enforced
   centrally?
10. What APIs or UI capabilities are needed initially, and what can remain
    future work?

## Original acceptance criteria

All criteria are satisfied by the design and implementation in
[Platform diagnostics](../design/diagnostics.md).

- [x] Current error handling, warning behavior, and diagnostic logging are
  inventoried across the host, conductor, workflow runtime, inference service,
  and integrations.
- [x] Shared structured diagnostic and error occurrence contracts are
  proposed.
- [x] Error, warning, and debug semantics and classification rules are
  documented.
- [x] Boundary ownership and propagation rules preserve context and prevent
  duplicate error occurrences.
- [x] Persistence and logging options are evaluated, including reuse of
  existing SQLite infrastructure where appropriate.
- [x] Correlation, fingerprinting, redaction, retention, and backup/restore
  behavior are specified.
- [x] Design explicitly distinguishes expected workflow/business outcomes from
  warnings and unexpected application defects.
- [x] A phased implementation plan identifies the minimum useful first slice
  and focused follow-up work.

## Scope note

This item covers local platform diagnostics and operational error handling:
errors, warnings, and debug-level diagnostic output. Opt-in telemetry
collection, consent, and any sharing or export of telemetry data are tracked
separately in
[Opt-in platform telemetry](opt-in-platform-telemetry.md) so telemetry consent
is not confused with the platform's ability to diagnose and operate reliably.
