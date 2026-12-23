# Short-drama episode package (archived)

> **Archived (issue #989, 2026-12-23).** This package is not part of the
default distribution. It is preserved under `archive/workflows/` with the same
identity and version for compatibility. See the
[archive README](../README.md) and the
[story-production scope decision](../../../docs/design/story-production-scope.md).

This package expresses one historical short-drama production sequence as a
declarative workflow. It is an example domain package, not part of the platform
contract.

The steps are:

1. `outline` uses `plan.generate@1.0.0` to plan the episode from the brief and
   the structured story context.
2. `draft` uses `text.generate@1.0.0` to write the episode from the brief, the
   outline and the structured story context.
3. `review` uses `text.review@1.0.0` to review the draft against the brief and
   the structured story context.

The package carries all short-drama data models. `StoryForge.Core` and the
conductor contain no episode, scene or character concepts. The workflow
`metadata` records the domain and purpose; it does not change execution.

The package also carries the prompts. Each step sets its `system` prompt and a
`template` user prompt with `{{name}}` placeholders. The placeholders read step
configuration such as `{{instruction}}` or `{{rubric}}`, and step inputs such
as `{{request}}`, `{{plan}}`, `{{text}}` and `{{structuredContext}}`. `format`
is `json` or `text`. The runtime fills the placeholders and writes the result
under the output name the step declares.

The arrays declare item schemas:

- `episode-brief.cast` uses `cast-member`.
- `episode-outline.acts` uses `episode-act`, and each act's `scenes` uses
  `episode-scene`.
- `story-context.characters`, `locations`, `canon` and `priorEvents` use their
  own item models.
- Text arrays such as `constraints`, `beats` and `characterIds` use `string`
  items.

`draft` has a `structuredContext` input with the same `story-context` model as
`outline`. `review` has `brief` and `context` inputs with the same
`episode-brief` and `story-context` models. These are workflow inputs, not
outputs of an earlier step, because `outline` does not expose its input context.
A run supplies each value once; the same models and values reach all three
steps.

A brief cast entry is now an object, not a name string:

```json
{
  "name": "Mara Vance",
  "role": "Dispatcher",
  "description": "Patient with strangers, impatient with herself."
}
```

The workflow declares two named inputs: `brief` (`episode-brief`) and `context`
(`story-context`). Every step reads them with `from: inputs.brief` or
`from: inputs.context`. A run supplies each value once.

Run the archived package from the repository root with the console host:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow run \
   --workflows archive/workflows \
   --id short-drama-episode --version 1.0.0 \
   --inputs inputs.json --project <projectId> --out out
```

`inputs.json` is an object with `brief` and `context` values. `--provider` and
`--model` select the inference target. The run uses the Python workflow runtime.

For a deterministic fake-runtime run path without a provider or model:

```bash
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj \
  --filter "FullyQualifiedName~Run_writes_outline_draft_and_review"
```

This test executes the archived package with `FakeStepRuntime` and checks the
outline draft and review. Validation without a provider is covered by
`WorkflowCommandTests.Validate_accepts_the_archived_story_packages` using
`--workflows archive/workflows`.

The old C# short-drama commands and services are removed. The
`short-drama-production` package adds approval, media, timeline and render
stages to this text path.

All references are relative to this directory. Copy or move the directory and
the package still loads. The package contains only YAML and documentation.

The package format and validation rules are documented in
[`docs/design/declarative-workflows.md`](../../../docs/design/declarative-workflows.md).
