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

All references are relative to this directory. Copy or move the directory and
the package still loads. The package contains only YAML and documentation. It
contains no executable code and no provider selection.

The supported step types, evaluation contract and validation rules are
documented in
[`docs/design/declarative-workflows.md`](../../docs/design/declarative-workflows.md).
