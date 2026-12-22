# Statement of work package

This package is the provider-neutral Phase 2 professional-services pilot
workflow. It takes one typed `intake` input and runs one general text step:

1. `draft` reads `inputs.intake` and writes `models/draft.yaml` as text.

The run output `draft` is the statement-of-work draft text. The package names no
provider, model, credential or industry code. A host run stores the step result
as a normal project artifact that an operations work item or operation can link
as evidence.

The package format and validation rules are in
[`docs/design/declarative-workflows.md`](../../docs/design/declarative-workflows.md).
