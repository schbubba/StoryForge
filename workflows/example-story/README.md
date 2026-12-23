# Example story package

This package shows the declarative package format. It is a small example, not
the short-drama production workflow.

The package has two steps:

1. `draft` generates text from `models/brief.yaml`.
2. `review` reads `draft.text` and writes `models/review.yaml`.

## Inputs and outputs

- Input: direct step input `request` (object), for example
  `{"request": {"title": "A Small Story", "premise": "A quiet room."}}`.
  Schema v1 has no top-level workflow inputs or named workflow outputs.
- Step outputs: `draft.text` and `review.result`.

## Deterministic run path

Run the package with the fake runtime in the batch command test:

```bash
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj \
  --filter "FullyQualifiedName~Batch_runs_different_packages_in_one_manifest"
```

Validate without a provider with
`dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows workflows`.
A real CLI run needs a configured provider and model and the direct `request`
input above. See the
[workflow authoring guide](../../docs/workflow-authoring.md#validate-run-and-accept)
for details.

All references are relative to this directory. Copy or move the directory and
the package still loads. The package contains only YAML and documentation. It
contains no executable code and no provider selection.

The supported step types and validation rules are documented in
[`docs/design/declarative-workflows.md`](../../docs/design/declarative-workflows.md).
