# Statement of work package

This package is the provider-neutral Phase 2 professional-services pilot
workflow. It turns typed engagement intake into a Markdown statement-of-work
draft that a person reviews. It uses one general step:

| Step | Type | Purpose |
|---|---|---|
| `draft` | `text.generate@1.0.0` | Read the typed `intake` input and draft the statement of work as text. |

The run output `draft` comes from `draft.text` and uses `models/draft.yaml`.
The package names no provider, model, credential, URL or organization id. The
host supplies the provider, model and connection outside the package.

## Input

Supply one required `intake` object that matches `models/intake.yaml`. See
[`examples/intake.json`](examples/intake.json) for a complete example.

| Field | Type | Required | Purpose |
|---|---|---|---|
| `clientName` | string | yes | Client or party display name. |
| `engagementTitle` | string | yes | Engagement title or summary. |
| `serviceLine` | string | yes | Primary service line. |
| `requestedServices` | string array | no | Services requested during intake. |
| `urgency` | string | no | Intake urgency. |
| `intakeSummary` | string | no | Requirements gathered during intake. |
| `budgetAmount` | number | no | Optional non-negative budget amount. |

The step template receives this object as `{{request}}`. The template and system
prompt in `workflow.yaml` tell the model to return Markdown with a title, client,
scope summary, requested services, urgency, assumptions, deliverables,
acceptance criteria and a fee placeholder. The draft is a review aid, not legal
advice. Prompts and business policy stay in this package.

## Output and evidence

The step result is stored as a normal project artifact in the artifact family
`statement-of-work:draft`. Operations links reference that artifact version as
evidence; operations never copies or edits the artifact content. A work item can
require a succeeded linked run and an artifact evidence reference before it
completes.

## Professional-services pilot mapping

The pilot sample definitions live in
`samples/business-operations/professional-services/v1/` (`manifest.json`) and
contain operation type `engagement` and record types `client`, `engagement`,
`engagement_intake` and `statement_of_work`. The host imports these samples only
through the explicit import action; it does not seed them into new
organizations.

Map the sample records and operation to the `intake` workflow input as follows:

| Workflow `intake` field | Source from the pilot sample and operation | Required |
|---|---|---|
| `clientName` | `client` record `legal_name`, or the linked client party display name when no client record exists. | yes |
| `engagementTitle` | `engagement` record `engagement_name`, or the `engagement` operation `title`. | yes |
| `serviceLine` | `engagement` operation field `service_line`, or the first `engagement_intake` record `requested_services` value. | yes |
| `requestedServices` | `engagement_intake` record field `requested_services`. | no |
| `urgency` | `engagement_intake` record field `urgency`. | no |
| `intakeSummary` | `engagement_intake` record field `intake_summary`; use the operation field `engagement_summary` as a fallback. | no |
| `budgetAmount` | `engagement` operation field `budget_amount`, or `engagement` record field `fee_amount`. | no |

Omit optional fields that have no source value. Then continue with a `task` work
item that has the `linked_run_succeeded` and `artifact_evidence` completion
criteria.

## Run from a work item

1. Create the `engagement` operation and its `client`, `engagement` and
   `engagement_intake` records. Route the draft work item to a team or queue and
   assign it to a person.
2. Start the published workflow through the operations bridge with
   `POST /api/operations/work-items/{workItemId}/runs` and a request key. Send
   `workflowId: "statement-of-work"`, `version: "1.0.0"`, the target `projectId`,
   and `inputs` with the mapped `intake` object. A repeated request key reuses
   the same queued request and run.
3. The host executes the `draft` step with its configured connection and model.
   On success it stores the draft in project artifact family
   `statement-of-work:draft`.
4. Link that artifact version to the work item or operation with relation
   `evidence`, target type `artifact`, the family id and its version. The
   evidence endpoints show read-only metadata and a content link. Workflow
   approval gates stay in the existing approval inbox and routes; operations
   does not store a duplicate approval decision.
5. When the linked run is `succeeded` and artifact evidence is linked, the work
   item readiness check passes and the work item can complete.

## Validate and run

```bash
StoryForge.App workflow validate --workflows workflows/statement-of-work
StoryForge.App workflow run --id statement-of-work --version 1.0.0 \
  --workflows workflows/statement-of-work \
  --inputs workflows/statement-of-work/examples/intake.json \
  --project <projectId> --provider <provider> --model <model-id> --out ./out --data ./data
```

`workflow validate` checks the package without a model or provider. A normal run
uses the host runtime path and real text generation when a provider and model
are configured. Tests use the repository fake runtime with the same example
input to verify the mapped fields and the `statement-of-work:draft` artifact.

The package format and validation rules are in
[`docs/design/declarative-workflows.md`](../../docs/design/declarative-workflows.md).
