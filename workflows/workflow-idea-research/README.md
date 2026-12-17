# Workflow idea research

This package researches candidate workflow packages for the StoryForge platform.
It turns a research brief into a set of workflow ideas, reviews and ranks them
against explicit criteria, and writes a Markdown research report.

## Steps

| Step | Type | Purpose |
|---|---|---|
| `plan` | `plan.generate@1.0.0` | Defines research questions, evaluation criteria and search areas from the brief. |
| `ideate` | `plan.generate@1.0.0` | Generates candidate workflow packages with inputs, outputs, steps, capabilities, value, risks and effort. |
| `quality` | `evaluate@1.0.0` | Validates the idea set against `models/workflow-idea-set.yaml` and retries `ideate` once with feedback when the shape is wrong. |
| `review` | `text.review@1.1.0` | Scores and ranks the candidate ideas against the brief and the plan's evaluation criteria. |
| `dossier` | `data.merge@1.0.0` | Combines the candidate idea set and the review into one research dossier. |
| `report` | `text.generate@1.0.0` | Writes the final Markdown report with the top recommendations and next workflow to build. |

The package uses only general platform step types and package-local data models.
It contains no executable code and no provider selection.

## Input

Supply one `brief` object. See [`examples/brief.json`](examples/brief.json) for
an example. Required fields are `topic`, `audience` and `goals`. Optional fields
are `constraints`, `existingWorkflows` and `candidateCount` (3 to 12).

## Outputs

- `report`: the final Markdown research report (`report.text`).
- `dossier`: the candidate ideas combined with the review and ranking
  (`dossier.result`).

## Run

```bash
StoryForge.App workflow validate --workflows workflows/workflow-idea-research
StoryForge.App workflow run --id workflow-idea-research --version 1.0.0 \
  --workflows workflows/workflow-idea-research \
  --inputs workflows/workflow-idea-research/examples/brief.json \
  --project <projectId> --provider <provider> --model <model-id> --out ./out --data ./data
```

Use a text model with enough output tokens for the idea set and the final report.
The package has no human approval gate, so a run completes on its own.

The supported step types and validation rules are documented in
[`docs/design/declarative-workflows.md`](../../docs/design/declarative-workflows.md).
