# M3: QA and Review — Capability and Coverage Summary

**Status:** M3 closed on 2026-12-07 at 05:05 UTC with all five milestone issues
closed.

This summary includes the post-close hardening that followed it: PR
[#118](https://github.com/schbubba/StoryForge/pull/118) added an
application-level regression proving QA inference failures return exit code 4
instead of an unhandled exception. That PR did not close M3; the milestone was
already closed.

## What M3 delivered

M3 made quality measurable and reviewable without giving a model authority over
the story. The delivered capabilities are:

| Capability | Completed behavior | Automated coverage |
|---|---|---|
| Durable QA reports | `qa report` and `qa list` create append-only reports for an assembled episode or one scene. A report records the artifact type, version or content hash, word count and target, deterministic findings, and pass/fail state. Re-running QA adds a report instead of overwriting one. | [`QaTests.cs`](../dotnet/tests/StoryForge.Tests/QaTests.cs) |
| Rubric-based AI judgment | `qa judge` scores coherence, character consistency, dialogue, pacing and brief adherence with a 1–5 score and evidence per dimension. Strict JSON is validated before storage; malformed, partial or out-of-range output is rejected. Provenance includes provider, model, request id, prompt version/hash, usage and time. The judge cannot approve or rewrite an artifact. | [`QaJudgeTests.cs`](../dotnet/tests/StoryForge.Tests/QaJudgeTests.cs) |
| Judge calibration | `qa rate` binds a human score to the exact artifact hash. `qa calibrate` reports sample count, mean judge and human scores, signed bias with a 95% interval, mean absolute difference, Pearson correlation, and per-dimension comparisons. Configurations are separated by provider, model and prompt version, and judge scores cannot influence routing or approval below the configured minimum sample. | [`QaCalibrationTests.cs`](../dotnet/tests/StoryForge.Tests/QaCalibrationTests.cs) |
| Human review and gating | `qa review`, `qa status` and `qa gate` implement append-only, hash-bound approval. Decisions support approve, reject and request-revision; rejection and revision require notes. Status distinguishes pending, approved, rejected, revision-requested and stale. The gate exits 0 only when the current content hash is approved, so regenerating or editing an artifact makes the old approval stale. | [`QaReviewTests.cs`](../dotnet/tests/StoryForge.Tests/QaReviewTests.cs), [`QaReviewArgumentsTests.cs`](../dotnet/tests/StoryForge.Tests/QaReviewArgumentsTests.cs) |
| Continuity review | Deterministic continuity checks planned character, location and prop references, cast establishment, permanent and scene knowledge, and simple approved canon statements, reporting hard versus possible findings. `qa continuity --ai` uses a separate judge that must return strict findings with exact artifact evidence and may cite only approved facts. Proposed facts are excluded, and no finding is promoted to canon. | [`QaContinuityTests.cs`](../dotnet/tests/StoryForge.Tests/QaContinuityTests.cs) |
| Inference-failure behavior | A failed inference call during QA produces a diagnostic and exit code 4 rather than escaping as an unhandled exception. The regression runs the public application entry point against a real loopback service returning a 500 inference error envelope. | [`QaInferenceFailureTests.cs`](../dotnet/tests/StoryForge.Tests/QaInferenceFailureTests.cs) |

## Verification at milestone close

- The full .NET solution passed with **849 StoryForge tests** plus **41 client,
  contract and stub-server tests**.
- PR #118 passed all three required CI checks: `Python tests`, `OpenAPI drift`
  and `C# client`.
- The QA suites run offline with fake judges, fake inference clients and local
  HTTP stubs. No GPU, model, engine or running Python service is required.
- The live judge path was also exercised manually against the real Colibri
  `inkling-2-mini-colibri` model: both `qa judge` and `qa continuity --ai`
  completed without unsupported request parameters and returned exit 0.

## Coverage boundaries

"Complete" here means the behaviors above have automated regression coverage. No
line-coverage percentage is claimed.

- Live model quality is validated manually, not in CI. CI verifies the judge and
  continuity contracts with controlled fakes; it does not prove a particular
  local model will produce good judgments.
- Calibration reports uncertainty and gates judge influence below the minimum
  sample size. Meeting the threshold is not a guarantee that the judge is valid
  for every genre or model.
- The new exit-code regression directly exercises `qa judge`. `qa continuity
  --ai` shares the same application failure handler, but it does not yet have a
  continuity-specific failure test. The transport-timeout and connection-failure
  variants are also not separately covered.
- M3 does not implement revision workflows, version rollback or artifact diffs.
  Those are the next milestone.

## Next goal: M4 — Versions and revisions

M4 is in progress. The artifact graph and lineage work is complete; two issues
remain:

1. **[#49 — Revision requests that create new versions](https://github.com/schbubba/StoryForge/issues/49).**
   Add a revision request with target artifact/version, instruction, author and
   reason; generate a linked new version while keeping the original intact;
   support accept, reject and rollback with recorded decisions. Rejecting a
   revision must leave the prior approved version active, and rollback must
   restore an earlier version without deleting history.
2. **[#50 — Artifact comparison and diff](https://github.com/schbubba/StoryForge/issues/50).**
   Add deterministic prose and structured-artifact diffs between two versions,
   including field-level changes and QA/length deltas, without calling a model.

The sequence is #49 first, then #50. Both build on the completed artifact graph
from [#48](https://github.com/schbubba/StoryForge/issues/48).

M4 is complete when creative iteration is safe: every revision is a new linked
version, no original is silently overwritten, rejection preserves the prior
approved version, rollback restores history rather than erasing it, and reviewers
can see exactly what changed between versions.
