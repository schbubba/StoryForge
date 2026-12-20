# Opt-in platform telemetry and user consent

Status: open design research; priority medium. Archived from GitHub issue
[#758](https://github.com/schbubba/StoryForge/issues/758) on 2026-12-20.
Local operational diagnostics are already implemented; see
[Platform diagnostics](../design/diagnostics.md) and
[platform-diagnostics.md](platform-diagnostics.md). This item covers only
optional telemetry sharing, which must stay disabled unless a user opts in.

## Summary

Design an opt-in telemetry capability for StoryForge that helps users and
maintainers understand platform performance, reliability, and aggregate usage
patterns without making telemetry sharing a requirement for normal platform
operation.

Telemetry must be separate from local operational diagnostics (errors, warnings,
and debug logs). Users must be able to run StoryForge with telemetry sharing
disabled while retaining the local diagnostics required to operate,
troubleshoot, and recover workflows.

This should begin as an architecture/design investigation. Do not implement
external telemetry transmission before consent, privacy, data minimization, and
lifecycle decisions are documented.

## Goals

- Define what StoryForge means by telemetry and distinguish metrics,
  measurements, and aggregate usage events from local diagnostic logs and
  durable error records.
- Make telemetry sharing explicitly opt-in, with clear disclosure of what is
  collected, why it is collected, where it is sent, and how long it is
  retained.
- Provide user-controllable consent and settings, including the ability to
  withdraw consent. Consider whether consent should be configurable by
  telemetry category.
- Ensure core platform functionality, local error handling, warnings, debug
  diagnostics, and workflow execution are unaffected when telemetry is
  disabled.
- Identify useful, privacy-conscious telemetry such as workflow and step
  duration, execution outcomes, queue wait time, retry counts, provider
  latency, token usage where available, resource utilization, and aggregate
  capability/integration usage.
- Define data minimization, aggregation, anonymization or pseudonymization
  where appropriate, and safeguards against collecting prompts, deliverables,
  user content, credentials, API keys, authorization headers, or sensitive
  payloads.
- Define transport, buffering, offline behavior, batching, backpressure,
  failure handling, and behavior when the telemetry destination is unavailable.
- Define retention, deletion, export, access controls, and any telemetry
  service/storage requirements.
- Consider local-only metrics and dashboards separately from optional sharing,
  so users can benefit from operational measurements without transmitting them.
- Ensure telemetry events can be correlated with local execution context when
  useful without transmitting direct identifiers or sensitive context by
  default.

## Design questions

1. Which telemetry signals materially help improve reliability, performance,
   and product decisions?
2. Which signals are collected locally, and which are eligible for optional
   sharing?
3. What does informed opt-in look like during setup and in user settings? Can
   users select categories and later withdraw consent?
4. What exact data is excluded from telemetry, and how is that enforced
   technically rather than relying only on convention?
5. What aggregation, anonymization, or pseudonymization is appropriate, and
   what re-identification risks remain?
6. Where is telemetry sent and stored? Is the receiving service operated by
   StoryForge, self-hosted, or configurable?
7. How are buffering, retries, offline operation, rate limits, and
   telemetry-service outages handled?
8. What are the retention, deletion, export, and access-control requirements?
9. How does telemetry remain independent of local diagnostics and core workflow
   execution?
10. What is the smallest useful first implementation, and which signals should
    be deferred?

## Acceptance criteria

- [ ] Local diagnostics and optional shared telemetry are explicitly separated
  in the architecture.
- [ ] A proposed telemetry event/metric contract and initial signal catalog are
  documented.
- [ ] Consent, disclosure, category preferences, and withdrawal behavior are
  specified.
- [ ] Data minimization, exclusions, redaction, aggregation, and privacy
  safeguards are documented.
- [ ] Transport, buffering, offline behavior, failure handling, retention, and
  deletion are specified.
- [ ] The design confirms that disabling telemetry does not impair local
  diagnostics or platform functionality.
- [ ] A phased implementation plan identifies a minimal opt-in first slice and
  follow-up work.

## Scope note

Design first. Do not implement external telemetry transmission before consent,
privacy, data minimization, and lifecycle decisions are documented. Telemetry
must remain disabled for external sharing unless the user explicitly opts in.
