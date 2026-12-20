# Dynamic threat intelligence and malicious prompt detection

Status: open research; priority later. Archived from GitHub issue
[#356](https://github.com/schbubba/StoryForge/issues/356) on 2026-12-20.
No implementation work is planned yet.

## Objective

Investigate whether StoryForge should introduce an intentional security
capability for identifying and handling prompts submitted with malicious intent
before they are dispatched to inference providers.

This idea arose during provider integration work. StoryForge currently needs a
deliberate examination of its security architecture; this spike is a focused
research item, not a substitute for the upcoming comprehensive security review.

## Research scope

Explore a provider-neutral security inspection layer, potentially supported by
a locally stored policy or rule set that can be updated periodically from a
trusted external source.

Investigate:

- **Threat categories:** prompt injection, attempts to override
  system/developer instructions, requests to reveal secrets or internal
  configuration, attempts to misuse tools or cross authorization boundaries,
  and other deliberately malicious requests.
- **Detection approaches:** keyword and pattern indicators, structured rules,
  contextual or behavioral analysis, and the limitations and bypass risks of
  each. Do not assume keyword matching alone is sufficient.
- **Enforcement decisions:** distinguish confirmed violations from suspicious
  or ambiguous content; consider reject, flag, quarantine, or additional review
  outcomes and false-positive handling.
- **Architecture and placement:** determine an appropriate trust boundary in
  the Python request pipeline, before provider dispatch, so enforcement is
  consistent across hosted and local providers.
- **Threat intelligence distribution:** evaluate optional cloud distribution of
  versioned, authenticated or digitally signed policy packages; update
  intervals; rollback; expiry; source trust; and update failure behavior.
- **Local operation and privacy:** retain and enforce a verified local policy
  snapshot; support offline/local-only deployments; do not send user prompts or
  project content to the intelligence service merely to obtain updates.
- **Policy representation:** assess a declarative, validated rule format
  interpreted by trusted application code rather than downloading executable
  code.
- **Auditability:** consider recording policy version, matched rule, decision,
  and relevant request metadata while avoiding unnecessary retention of
  sensitive prompt contents.
- **Scope of inspection:** consider user prompts as the initial boundary and
  whether imported scripts, reference documents, or other untrusted project
  content should be covered separately.
- **Operational considerations:** policy updates, compatibility, performance,
  observability, testing, and administrative controls.

## Expected deliverables

1. A concise threat model and identified trust boundaries.
2. A comparison of detection approaches, including limitations and
   false-positive risks.
3. A recommended architecture and request-inspection location.
4. A proposed policy/rule format and update/distribution model, if justified.
5. Recommendations for offline behavior, update verification, rollback, and
   audit records.
6. A clear distinction between controls that belong in this capability and
   controls that should be addressed elsewhere in the security architecture.
7. A set of separately scoped implementation and follow-up issues, with
   dependencies where appropriate.

## Constraints

- Research only; do not implement the security engine or introduce runtime
  behavior in this spike.
- Do not assume that a cloud service is required. Compare local-only and
  cloud-assisted approaches.
- Do not treat a keyword match as conclusive evidence of malicious intent
  without evaluating context.
- Do not silently make architectural or policy decisions. Document alternatives
  and trade-offs for review.
- Coordinate findings with the planned comprehensive security review so this
  work complements rather than duplicates it.

## Completion criteria

The spike is complete when the research findings, recommendation, unresolved
decisions, and any proposed implementation backlog are documented and ready for
review.
