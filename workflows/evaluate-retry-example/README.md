# Evaluate retry example package

This package shows the generic `evaluate@1.0.0` step. It is an example, not a
short-drama workflow.

The package has two steps:

1. `draft` writes a structured product note from `models/request.yaml`.
2. `quality` evaluates the note fields against deterministic conditions in
   `models/note.yaml`. When a condition fails, it routes back to `draft` with
   structured feedback once (`maxRetries: "1"`).

The failed evaluation feedback is rendered into the retried draft template with
`{{feedback}}`. The evaluation result and retry controls are internal runtime
metadata, not a package output model.

## Inputs and outputs

- Input: required `request` (object), for example
  `{"request": {"prompt": "Describe a short onboarding checklist."}}`.
- Output: `note` from `draft.plan` (`title`, `body`, `readinessScore`).

## Deterministic run path

Run the package end to end with the fake runtime:

```bash
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj \
  --filter "FullyQualifiedName~Evaluate_retry_example_runs"
```

A real CLI run uses the same input with a configured provider and model. The
conditions pass, or one retry runs with evaluation feedback. See the
[workflow authoring guide](../../docs/workflow-authoring.md#validate-run-and-accept)
for CLI commands and package acceptance details.

All references are relative to this directory. Copy or move the directory and
the package still loads. The package contains only YAML and documentation. It
contains no executable code and no provider selection.

The supported step types, evaluation contract and validation rules are
documented in
[`docs/design/declarative-workflows.md`](../../docs/design/declarative-workflows.md).
