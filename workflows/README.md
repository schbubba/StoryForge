# Workflow packages

A workflow package is one directory with a `workflow.yaml` manifest, its model
files, optional example inputs and a README. Packages are portable: all
references use paths relative to the package root, and a package contains no
executable code and no provider, model, credential or connection selection.

`StoryForge.Conductor.Workflows.WorkflowPackageLoader.Discover` treats each
immediate child directory of a configured directory as a package. It also
accepts the configured directory itself when it has a manifest. The host
merges installation packages with packages owned by the active organization;
see [authoring guide](../docs/workflow-authoring.md#package-scopes-and-discovery).

## Default packages

The default distribution contains five packages under `workflows/`:

| Package | Schema | Category | Inputs -> outputs | Main steps | Purpose |
|---|---|---|---|---|---|
| [`evaluate-retry-example`](evaluate-retry-example/README.md) | `storyforge.workflow/v2` | `example` / `evaluation-retry` | `request` -> `note` | `plan.generate`, `evaluate` | Drafts a product note, checks deterministic conditions and retries the draft once with `{{feedback}}`. |
| [`example-story`](example-story/README.md) | `storyforge.workflow/v1` | `example` / `story` | direct step input `request`; no workflow outputs | `text.generate`, `text.review` | Minimal legacy-format reference package. |
| [`freelancer-onboarding-kit`](freelancer-onboarding-kit/README.md) | `storyforge.workflow/v2` | `business` / `client-onboarding` | `brief` -> `kit`, `manifest` | `plan.generate`, `foreach.generate`, `data.collect`, `text.validate`, `text.generate`, `svg.sanitize`, `human.approval`, `bundle.package` | Produces six coordinated client documents, a sanitized cover, a README and one zip after human approval. |
| [`statement-of-work`](statement-of-work/README.md) | `storyforge.workflow/v2` | `business` / `professional-services` | `intake` -> `draft` | `text.generate` | Turns typed engagement intake into a Markdown statement-of-work draft for review. |
| [`workflow-idea-research`](workflow-idea-research/README.md) | `storyforge.workflow/v2` | `platform` / `research` | `brief` -> `report`, `dossier` | `plan.generate`, `evaluate`, `text.review`, `data.merge`, `text.generate` | Researches, reviews and ranks candidate workflow packages. |

Each package README describes its inputs, outputs and steps. The
`statement-of-work`, `freelancer-onboarding-kit` and `workflow-idea-research`
READMEs include example input and run commands.
`workflows/statement-of-work/examples/intake.json`,
`workflows/freelancer-onboarding-kit/examples/brief.json` and
`workflows/workflow-idea-research/examples/brief.json` are example inputs.
`evaluate-retry-example` and `example-story` have no example input file; their
READMEs and the [authoring guide](../docs/workflow-authoring.md) give their
inputs and deterministic run commands. `example-story` is the shipped schema v1
reference; new packages should use schema v2.

## Archived packages

The two short-drama packages (`short-drama-episode` and
`short-drama-production`) are archived under `archive/workflows/`. They are not
part of the default distribution. Their identities and versions are preserved,
and [the archive README](../archive/workflows/README.md) explains how to load
them, their fake/live media limits and the story-production scope decision.

## Validate and list

From the repository root, validate every default package without a model or
provider:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow types
dotnet run --project dotnet/src/StoryForge.App -- workflow list --workflows workflows
dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows workflows
```

`workflow validate` prints every diagnostic and exits `3` when a package is
invalid. Validate the archived packages separately:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows archive/workflows
```

CI runs the package loader, validation, command and deterministic example
acceptance tests. Every non-media package has a documented deterministic run
path; the archived media package limits are also stated in the
[authoring guide](../docs/workflow-authoring.md#validate-run-and-accept).

## Authoring guide

The [workflow authoring guide](../docs/workflow-authoring.md) covers package
layout, schema v1/v2 rules, typed models, inputs and outputs, steps and
conditions, capabilities, validation, the builder publish flow, organization
scope and acceptance runs. The complete format specification is
[declarative workflow packages](../docs/design/declarative-workflows.md), the
schema support policy is the
[compatibility policy](../docs/compatibility.md#package-schema-migration-path),
and the UI authoring workflow is the
[workflow builder guide](../docs/workflow-builder.md).

All packages use general platform step types and package-local data models; the
old C# project and its commands are removed. Optional top-level `category` and
`subcategory` slugs group packages in the catalog; they do not change
execution.

## Evaluate steps

`evaluate@1.0.0` reads one required object input named `source` from an earlier
step output and checks a JSON array of conditions declared in configuration.
Each condition names a declared model `field`, an `operator`, a scalar `value`
and an optional `explanation`. Supported operators are `==`, `!=`, `<`, `<=`,
`>`, `>=` and `contains`; operators are exact. `conditions` accepts at most 64
conditions; ids are at most 64 characters, field paths at most 256 and
explanations at most 500. The result is internal structured metadata, not a
workflow output model:

```yaml
- id: quality
  uses: evaluate@1.0.0
  description: Check the drafted output and retry it once when needed.
  depends-on:
    - draft
  config:
    conditions: |
      [
        {
          "id": "score",
          "field": "score",
          "operator": ">=",
          "value": 4,
          "explanation": "The score must be at least 4."
        }
      ]
    retryStep: draft
    maxRetries: "1"
  inputs:
    - name: source
      model: models/review.yaml
      from: draft.review
```

`retryStep` must name an upstream step that the source step depends on, and
`maxRetries` must be at least `1` when it is set (at most `20`). A failed
evaluation marks the retry step and its dependents superseded, stores pending
feedback for the retry step, and runs them again in dependency order. Templates
can read that internal feedback with `{{feedback}}`; the value is JSON with the
evaluation step id, attempt, summary and condition results. Every evaluation
attempt is kept in run history. When retries are exhausted, the run fails with
the failed condition explanations.

An evaluate step can use deterministic `conditions` or model-mode validation
with `model`. Model mode validates the source against the declared package
object model and uses the same retry and feedback path. See
[declarative workflow packages](../docs/design/declarative-workflows.md#evaluation-and-retry-routing)
for the complete contract.
