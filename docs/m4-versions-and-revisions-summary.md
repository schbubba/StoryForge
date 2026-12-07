# M4: Versions and Revisions — Capability and Coverage Summary

**Status:** M4 completed on 2026-12-07 with all three milestone issues closed. The
final slice merged as PR [#121](https://github.com/schbubba/StoryForge/pull/121).

## What M4 delivered

M4 made creative iteration safe: every change is an immutable, linked version, and a
reviewer can inspect what changed before accepting it.

| Capability | Completed behavior | Automated coverage |
|---|---|---|
| Artifact graph and lineage | [#48](https://github.com/schbubba/StoryForge/issues/48) added immutable artifact nodes and child-to-parent edges in the project database. Every version is preserved, regeneration appends a linked version, and `graph` can query lineage without scanning draft records. `project graph backfill` repairs legacy records and missing identity links. | [`ArtifactGraphTests.cs`](../dotnet/tests/StoryForge.Tests/ArtifactGraphTests.cs), [`ArtifactGraphRepositoryTests.cs`](../dotnet/tests/StoryForge.Tests/ArtifactGraphRepositoryTests.cs), [`ArtifactGraphCommandTests.cs`](../dotnet/tests/StoryForge.Tests/ArtifactGraphCommandTests.cs), [`ProjectGraphCommandTests.cs`](../dotnet/tests/StoryForge.Tests/ProjectGraphCommandTests.cs) |
| Revision requests | [#49](https://github.com/schbubba/StoryForge/issues/49) added `revision request` with a target artifact/version, instruction, author and reason. A request generates a complete replacement linked to the target and leaves the original content untouched. | [`ArtifactRevisionServiceTests.cs`](../dotnet/tests/StoryForge.Tests/ArtifactRevisionServiceTests.cs), [`RevisionCommandTests.cs`](../dotnet/tests/StoryForge.Tests/RevisionCommandTests.cs) |
| Revision decisions | `revision accept`, `reject` and `rollback` record append-only decisions. Rejecting leaves the prior approved version active; rollback restores the version that was approved when the request was made without deleting history. `revision repair` completes interrupted request or decision commits. | [`RevisionCommandTests.cs`](../dotnet/tests/StoryForge.Tests/RevisionCommandTests.cs), [`RevisionApplicationTests.cs`](../dotnet/tests/StoryForge.Tests/RevisionApplicationTests.cs) |
| Artifact diff | [#50](https://github.com/schbubba/StoryForge/issues/50) added `diff` between two graph versions without a model call. Prose uses a deterministic line diff with a word-level summary for one-line edits; briefs, outline-first outlines and scene plans use structured content for field-level changes. Prose versions show word-count, target and matching QA deltas. | [`ArtifactDiffTests.cs`](../dotnet/tests/StoryForge.Tests/ArtifactDiffTests.cs), [`ArtifactDiffCommandTests.cs`](../dotnet/tests/StoryForge.Tests/ArtifactDiffCommandTests.cs), [`ArtifactDiffArgumentsTests.cs`](../dotnet/tests/StoryForge.Tests/ArtifactDiffArgumentsTests.cs) |
| Outline and scene-plan versions | `episode outline` and `episode plan` record their stages in the graph. Approval and rejection sync the outline node status, and scene plans link to the outline version they were derived from. | [`ArtifactDiffCommandTests.cs`](../dotnet/tests/StoryForge.Tests/ArtifactDiffCommandTests.cs) |

The existing run-level `compare` table is unchanged; `diff` is a separate,
read-only artifact comparison.

## Verification at milestone close

- The full .NET solution passed with **897 StoryForge tests** plus **41 client,
  contract and stub-server tests**.
- PR [#120](https://github.com/schbubba/StoryForge/pull/120) (revision workflow) and
  PR [#121](https://github.com/schbubba/StoryForge/pull/121) (artifact diff) passed
  all three required CI checks: `Python tests`, `OpenAPI drift` and `C# client`.
- Revision and diff tests use fake generation, local records and loopback services.
  No GPU, model or engine is required.
- The final review gate covered prose, briefs, structured outlines, scene plans, the
  real `episode outline`/`episode plan` paths, and episode-scoped lineage.

## Coverage boundaries

"Complete" here means the behaviors above have automated regression coverage. No line
coverage percentage is claimed.

- `diff` does not call a model. It compares stored content and matching QA reports for
  the exact content hash.
- A brief has no prose length or QA delta; its diff reports field changes only.
- An outline created by the one-shot `draft` command is planner prose and uses the text
  diff. Structured field diffs apply to the outline-first `episode outline` stage.
- No manual CLI walkthrough of `diff` was part of the milestone gate; the command and
  its parser are covered by automated tests.

## Next milestone

M5 is [Jobs and batch production](https://github.com/schbubba/StoryForge/milestone/5):
persistent jobs, resume, batch scheduling, QA sampling and CLI job control.
