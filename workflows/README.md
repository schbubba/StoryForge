# Workflow packages

A workflow package is one directory with a `workflow.yaml` manifest and its
model files. Packages are portable: all references use paths relative to the
package root.

`StoryForge.Conductor.Workflows.WorkflowPackageLoader.Discover` treats each immediate
child directory of a configured directory as a package. It also accepts the
configured directory itself when it has a manifest.

The package format, supported step types, validation rules and the C# to Python
boundary are documented in
[`docs/design/declarative-workflows.md`](../docs/design/declarative-workflows.md).

`example-story` is the minimal reference package. `statement-of-work` is the
provider-neutral professional-services pilot that drafts a statement of work from
typed intake; its [README](statement-of-work/README.md) maps the pilot sample
records and operation fields to the workflow input and shows the work-item run
path. `freelancer-onboarding-kit` drafts a set of client
documents, validates their word ranges, invites a change request at one
approval and bundles the result. `evaluate-retry-example` drafts a product note,
evaluates declared model fields with generic deterministic conditions, and
routes back to the draft with structured feedback once before failing.
`workflow-idea-research` turns a research brief into ranked ideas for additional
platform workflows and writes a research report.

The two short-drama packages (`short-drama-episode` and
`short-drama-production`) are archived under `archive/workflows/`. They are not
part of the default distribution. Their identities and versions are preserved,
and [the archive README](../archive/workflows/README.md) explains how to load
them. See [the story-production scope decision](../docs/design/story-production-scope.md).

Packages may declare optional `category` and `subcategory` slugs at the top of
`workflow.yaml` for catalog grouping and future filtering. They are descriptive
metadata only and do not change execution.

All packages use general platform step types and package-local data models; the
old C# project and its commands are removed.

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
`docs/design/declarative-workflows.md` for the complete contract.
