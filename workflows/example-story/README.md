# Example story package

This package shows the declarative package format. It is a small example, not
the short-drama production workflow.

The package has two steps:

1. `draft` generates text from `models/brief.yaml`.
2. `review` reads `draft.text` and writes `models/review.yaml`.

All references are relative to this directory. Copy or move the directory and
the package still loads. The package contains only YAML and documentation. It
contains no executable code and no provider selection.

The supported step types and validation rules are documented in
[`docs/design/declarative-workflows.md`](../../docs/design/declarative-workflows.md).
