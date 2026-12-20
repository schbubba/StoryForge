# M8: Tools and Distribution (milestone #8) — Capability and Coverage Summary

**Status:** Historical snapshot. M8 implementation merged on 2026-12-07 in #159;
#66 and #67 are complete and milestone #8 is closed. This is the tools and
distribution milestone; the separate security and runtime configuration summary
is milestone #9, which also used the M8 label. No model, image, voice or video
provider was required at M8. The removed `StoryForge.ShortDrama` project, its
compile-time tools, the `tool` command, automatic `draft` integration and fake
media tool are recorded below. Current media generation uses `media.generate`
and `timeline.render` workflow steps; see the
[workflow builder guide](workflow-builder.md) and
[.NET application README](../dotnet/README.md).

## What M8 delivered (historical)

### Tool contract (#66)

The removed `StoryForge.ShortDrama/Tools` project defined the smallest contract
that the first two tools needed:

- a tool descriptor with a stable id, version, description and declared capabilities;
- an immutable request carrying exact input artifact versions, text, the project
  story bible and explicit parameters;
- a result containing status, summary, JSON output and provenance;
- provenance with the tool id/version, start and completion times, input content
  hashes and parameters;
- a runner that converts non-cancellation tool failures into stored `failed` results;
- an explicit catalog constructed in the composition root.

There is no plugin loader, assembly scanning or empty registry. Adding a tool means
adding one catalog entry and its tests.

### Character extraction

At M8, `character-extraction` read the project story bible, found canon character
names with whole-word, case-insensitive matching, counted mentions and kept up to
three short evidence spans per character. It did not infer unnamed characters or
write to the bible.

At M8, a project-scoped `draft` ran the tool after the draft record and graph
identity became durable. The tool result was stored under `tools/` and recorded
as a `toolResult` graph node linked to the exact draft version. A tool or graph
failure was reported on stderr and left the draft record and text intact.
`tool run` could also process any existing graph artifact explicitly.

### Media and audio seam (#67)

At M8, `media-generation` was a deterministic fake tool behind the same
contract. It wrote:

- a valid SVG still containing the input text and provenance metadata;
- a one-second 8 kHz mono WAV tone.

Media files are stored under `media/` and recorded as `media` graph nodes linked to
the input artifact and the tool result. Provider selection is explicit: media is
never run automatically by the text pipeline. The tool/model and parameters are in
the result provenance and the SVG metadata. A media write or graph failure does not
touch the text artifact.

### Commands at M8 (removed)

At M8, the console host exposed:

```text
StoryForge.App tool list
StoryForge.App tool run --project <slug> --artifact <artifact-id> --version <n>
    [--tool <id>] [--projects <dir>]
```

`tool run` defaulted to `character-extraction`; `--tool media-generation`
selected the placeholder media provider. The current host has no `tool`
command; see the [.NET application README](../dotnet/README.md) for current
commands.

## Verification

- StoryForge tests: 984 passed, 0 failed. New coverage includes the tool contract,
  character extraction, media fixtures, result provenance, result/media graph links,
  command parsing, CLI execution, and automatic project-draft integration.
- `dotnet build src/StoryForge.App` and the StoryForge test project complete with no
  warnings.
- `tool list` was run through the real console host and printed both registered tools.
- The Python inference service and its tests were not changed by M8.

## Limitations at M8

- The contract is deliberately compile-time only; third-party tools cannot be loaded
  without a code change.
- Character extraction runs automatically only for project-scoped `draft`. Flat
  drafts, jobs and existing artifacts use `tool run` explicitly.
- Media generation is a fake provider for seam and storage tests. It is not an image,
  voice or video engine, and it has no model selection beyond the tool id and the
  `model` parameter.
- Generated media is stored and graph-linked but there is no media preview or
  publishing integration in this milestone.
- Media nodes for binary files are readable by the artifact reader as base64 text;
  the SVG still is readable as text.
