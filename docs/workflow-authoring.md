# Workflow authoring guide

This guide explains how to build, validate, run and accept a declarative
workflow package. Use it for installation packages under `workflows/` and for
organization-owned packages authored through the
[workflow builder](workflow-builder.md). The complete format contract is in
[declarative workflow packages](design/declarative-workflows.md); this guide
focuses on the authoring tasks and the shipped examples.

A package contains only data and prompts. It names platform step types; it
does not contain C# or Python code, provider ids, model ids, credentials,
connection ids or URLs. The host chooses the provider, model, connection or user
connection grant at run time. Package files may be `.yaml`, `.yml`, `.md`,
`.markdown`, `.json` or `.txt`; other files are rejected.

## Shipped packages

The default distribution has five packages under `workflows/`. Two historical
short-drama packages are archived under `archive/workflows/` and are not
shipped by default.

| Package | Schema | Category | Inputs -> outputs | Step types | Capabilities |
|---|---|---|---|---|---|
| `example-story` | `storyforge.workflow/v1` | `example` / `story` | direct `request` step input; no named outputs | `text.generate@1.0.0`, `text.review@1.0.0` | `text-generation@1.0.0` |
| `statement-of-work` | `storyforge.workflow/v2` | `business` / `professional-services` | `intake` -> `draft` | `text.generate@1.0.0` | `text-generation@1.0.0` |
| `freelancer-onboarding-kit` | `storyforge.workflow/v2` | `business` / `client-onboarding` | `brief` -> `kit`, `manifest` | `plan.generate@1.0.0`, `foreach.generate@1.1.0`, `data.collect@1.0.0`, `text.validate@1.0.0`, `text.generate@1.0.0`, `svg.sanitize@1.0.0`, `human.approval@1.0.0`, `bundle.package@1.0.0` | `text-generation@1.0.0`, `approval@1.0.0`, `packaging@1.0.0`, `validation@1.0.0`, `deterministic-transform@1.0.0` |
| `evaluate-retry-example` | `storyforge.workflow/v2` | `example` / `evaluation-retry` | `request` -> `note` | `plan.generate@1.0.0`, `evaluate@1.0.0` | `text-generation@1.0.0`, `evaluation@1.0.0` |
| `workflow-idea-research` | `storyforge.workflow/v2` | `platform` / `research` | `brief` -> `report`, `dossier` | `plan.generate@1.0.0`, `evaluate@1.0.0`, `text.review@1.1.0`, `data.merge@1.0.0`, `text.generate@1.0.0` | `text-generation@1.0.0`, `deterministic-transform@1.0.0`, `evaluation@1.0.0` |

| Archived package | Schema | Inputs | Main steps | Limits |
|---|---|---|---|---|
| `short-drama-episode` | `storyforge.workflow/v2` | `brief`, `context` | `plan.generate`, `text.generate`, `text.review` | Archived out of the default set; no approval or media step. |
| `short-drama-production` | `storyforge.workflow/v2` | `brief`, `context` | Plan, draft, two approvals, shots, voice, stills, music, effects, timeline, render, export | Archived out of the default set; needs image, speech, music and effect engines plus ffmpeg for a full media run. Real media output is not verified. |

See the [package index](../workflows/README.md) and each package README for
steps and examples, the [archive README](../archive/workflows/README.md) for
archived loading rules, and the
[story-production scope decision](design/story-production-scope.md) for why
those two packages are archived.

## Package layout

```text
workflows/
  my-package/
    workflow.yaml       required manifest
    README.md           optional but recommended
    models/
      input.yaml
      output.yaml
    examples/
      input.json        optional example run input
```

`workflow.yaml` lists every model file under `models:`. All paths are relative
to the package root. Absolute paths, paths that leave the package and symlinks
that resolve outside the package are rejected. Copying or moving the directory
does not change references.

### Package scopes and discovery

The loader scans immediate child directories of one configured directory. It
also accepts the configured directory itself when it contains `workflow.yaml`.

- **Installation packages** live under `<WorkflowsDirectory>` (normally
  `workflows/`). They are shared with every active organization and are
  read-only through the API.
- **Organization packages** are published through the workflow builder under
  `<DataDirectory>/workflows/<organizationId>/<id>-v<version>/`. Only their
  owning organization sees them. Builder drafts are stored separately and are
  never discovered as packages.

The host merges installation packages and the active organization's packages.
A package from another organization is omitted from lists and returns `404` by
direct lookup. If an installation package id matches an organization-owned id,
that workflow id is hidden in that organization's catalog with a
`package.scope-collision` diagnostic. Publishing an installation id or an
existing `id@version` returns `409 Conflict`. See
[workflow organization scoping](design/workflow-organization-scoping.md).

## Manifest essentials

Every manifest uses schema `storyforge.workflow/v1` or
`storyforge.workflow/v2`. `example-story` is the shipped v1 reference; new
packages should use v2.

```yaml
schema: storyforge.workflow/v2
id: my-example
name: My example workflow
version: 1.0.0
description: One sentence about the result.
category: business
subcategory: reporting
metadata:
  domain: example
  purpose: Show a typed input and output.
runtime:
  contract: storyforge.workflow-runtime/v1
requirements:
  capabilities:
    - text-generation@1.0.0
inputs:
  - name: request
    model: models/request.yaml
    required: true
    description: The request for this run.
outputs:
  - name: result
    model: models/result.yaml
    from: draft.text
models:
  - path: models/request.yaml
  - path: models/result.yaml
steps:
  - id: draft
    uses: text.generate@1.0.0
    description: Draft the result from the request.
    config:
      instruction: Write the result.
      format: text
      template: |
        {{instruction}}

        Request:
        {{request}}
    inputs:
      - name: request
        model: models/request.yaml
        from: inputs.request
    outputs:
      - name: text
        model: models/result.yaml
```

Manifest rules:

- `id` is the package identity and `version` is an exact version string.
  Unknown YAML keys and duplicate YAML keys are rejected.
- `runtime.contract` is `storyforge.workflow-runtime/v1` for current packages.
- `requirements.capabilities` lists every capability required by the used step
  types. Use `<capability>@<version>` for an exact version or `<capability>` for
  the supported default. Versions have no ranges.
- Optional `category` and `subcategory` are lowercase slugs of at most 64 ASCII
  letters, digits and single hyphens. `subcategory` requires `category`.
- Optional workflow and step `metadata` values are non-empty strings of at most
  200 characters, with at most three entries per object. Metadata is
  descriptive and does not change execution.
- Provider and media step types may declare optional `service-kind` and
  `operation` fields; when present, both must be supplied and match the step
  type category and operation. Deterministic and human step types declare
  neither.

### Schema v1 and v2

- **Schema v1** has no top-level `inputs` or `outputs`. A run supplies values
  for step input ports directly; for example `example-story` takes a top-level
  `request` object. Do not add workflow inputs, final outputs or output-schema
  features to a v1 manifest.
- **Schema v2** adds named run inputs. A step reads one with
  `from: inputs.<name>`, and the input model must match the bound step port
  model. A required input must be present before the run starts. Schema v2 also
  adds named workflow `outputs` that read a step output as `<step>.<output>`
  with the same model; a mismatch is `step.connection-model`.

Copy and import in the workflow builder preserve the source package schema.
To migrate a copied or imported v1 package to v2, change the draft schema field
from `storyforge.workflow/v1` to `storyforge.workflow/v2`, add inputs and
outputs where needed, validate and publish a new version. The full rule is in
the [compatibility policy](compatibility.md#package-schema-migration-path).

## Data models

Each model file uses schema `storyforge.data-model/v1`:

```yaml
schema: storyforge.data-model/v1
id: request
name: Request
version: 1.0.0
kind: object
description: The input request.
fields:
  - name: prompt
    type: string
    required: true
    description: What to write.
    constraints:
      min-length: 1
      max-length: 2000
```

- `kind` is `object` (at least one field), `text` (UTF-8 text, no fields) or
  `binary` (opaque bytes, no fields).
- Field types are `string`, `integer`, `number`, `boolean`, `array`, `object`
  and `reference`.
- Supported constraints are `min-length`, `max-length` and `pattern` for
  strings; `minimum` and `maximum` for numbers; `min-items` and `max-items` for
  arrays.
- A `reference` field names another model with a package-relative `model:`
  path. The target must be listed in the manifest, and a model must not refer to
  itself.
- An `array` field may declare `items` as a scalar type (`string`, `integer`,
  `number` or `boolean`) or as a model reference. Nested anonymous object
  schemas and reference cycles are not supported.
- Every model file listed in `models:` must exist. Step and workflow inputs and
  outputs refer to those package-relative paths.

## Steps, dependencies and conditions

Steps are declared in `steps:` with a unique `id` and an exact
`uses: <type>@<version>`. A package cannot add a step type or use an unsupported
version. `depends-on` makes execution order explicit; every `from: <step>.<output>`
source must be in `depends-on`, and dependency cycles are invalid.

A step input may declare a package model, an upstream source, or both:

```yaml
inputs:
  - name: plan
    model: models/plan.yaml
    from: draft.plan
```

If both are present, the source output model must match. A step output always
names a package model. `format: json` steps receive the declared output model as
JSON Schema where the provider supports it and still parse one JSON object from
the returned text; `format: text` returns trimmed text.

Optional `when` makes a step conditional. It compares one field from an earlier
step output with a literal:

```yaml
- id: revise
  uses: text.generate@1.0.0
  depends-on:
    - review
  when: "review.result.score < 4"
```

The left side is `<step>.<output>` with an optional dot path. Operators are
`==`, `!=`, `<`, `<=`, `>`, `>=` and `contains`. Literals are numbers, text,
`true`, `false` or `null`, and both sides must have the same type. `contains`
needs text on both sides or an array of text. Conditions are at most 512
characters. The source step must be in `depends-on`. A false condition marks the
step `skipped` and writes `step.skipped`; later dependents are also skipped. A
missing runtime value or mismatched type fails the run with a clear message.

### Prompt templates and limits

Prompt templates use `{{name}}` placeholders. A placeholder resolves first from
step configuration (`{{instruction}}`, `{{rubric}}`, `{{feedback}}`) and then
from step inputs by port name (`{{request}}`, `{{plan}}`, `{{text}}`). Dot paths
such as `{{data.title}}` and `{{plan.items.0}}` read fields or array indexes.
The loader rejects unknown placeholders. Text steps accept an optional `system`
prompt and `maxTokens`; the default is `8192` with a range of `256` to `65536`.
The package owns the prompts, and the runtime holds no domain prompt text.

### Special step contracts

- **`human.approval@1.0.0`** pauses the run in `waiting_for_approval`. A decision
  is `approved`, `rejected` (ends the run as `cancelled` with
  `approval.rejected`) or `changes_requested`. A change request needs
  `reviseStep` naming an earlier step; that step and its dependents run again,
  then the approval pauses for a new round. `allowReject`, `noteRequired` and
  `allowChanges` are string configuration values.
- **`bundle.package@1.0.0`** must depend on a `human.approval` step, and every
  bundle input must also be an input to that approval. `fileCount` counts
  bundled content files only and excludes `manifest.json`.
- **`evaluate@1.0.0`** checks deterministic `conditions` or model-mode `model`
  validation and can route a bounded retry with `retryStep` and `maxRetries`
  (`1` to `20`). `{{feedback}}` carries structured retry feedback. See the
  [evaluate section](../workflows/README.md#evaluate-steps) and the
  [evaluation contract](design/declarative-workflows.md#evaluation-and-retry-routing).
- **`svg.sanitize@1.0.0`** makes an SVG self-contained and reports each rewrite
  in `replacements`.
- **`text.validate@1.0.0`**, **`foreach.generate@1.1.0`**,
  **`data.collect@1.0.0`** and **`data.merge@1.0.0`** implement deterministic
  validation, per-item generation, collection and merging.

Run `workflow types` to print the current supported step types, descriptions and
capabilities. Do not copy a type or capability version from an old package
without checking that command. The step catalog is authoritative.

## Validate, test and publish

1. Validate without a model or provider:

   ```bash
   dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows workflows
   dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows workflows/my-package
   ```

   Fix every diagnostic and re-run until the exit code is `0`.
2. Inspect a package in the workflow catalog or open it in the workflow builder.
   New builder drafts use schema v2. A draft can be saved, validated, tested and
   published only through the normal loader and validation path.
3. Run a draft test in the builder to check typed inputs and execution without
   publishing a version. A draft test uses a temporary `-draft` version and
   does not change published versions.
4. Publish a new `id@version`. Published organization packages are immutable;
   change the version to publish an update. Publishing an existing version,
   installation id or path returns `409 Conflict`.
5. Export or import a package zip to copy it between organizations or for a
   backup. Import creates a draft in the active organization and preserves the
   source schema. Allowed archive files are `.yaml`, `.yml`, `.md`, `.markdown`,
   `.json` and `.txt`.

Validation checks manifest and model schemas, ids and versions, exact step-type
versions, ports and cards, package-relative paths, array item models, `from`
connections and model matches, dependencies and cycles, required and unknown
configuration, prompt placeholders, capabilities, metadata, category slugs,
model fields and constraints, and evaluate conditions and retry targets.

### Edge cases and recovery

- **Schema v1 errors:** remove workflow inputs or final outputs, or migrate the
  draft to v2 as described above. Models and steps are allowed in v1.
- **Unknown step or capability:** `step.type-unsupported`,
  `package.capability-missing` and `package.capability-unsupported` mean a
  declared type or capability is missing or unsupported. Run `workflow types`;
  change `uses` or `requirements.capabilities` to a supported exact version.
  Adding a step type is a platform change in `StoryForge.Core` and the Python
  runtime, not a YAML change.
- **Connection errors:** `step.connection-missing` means the named step output
  does not exist; `step.connection-model` means the source model differs from
  the destination model; `step.connection-dependency` means the source step is
  missing from `depends-on`. `step.dependency-cycle` means the dependency graph
  has a loop.
- **Configuration or template errors:** `step.config-missing`,
  `step.config-unknown`, `step.config-type` and template-placeholder
  diagnostics name the step. Use only declared configuration fields and
  placeholder names.
- **Model errors:** check `model.missing`, `model.field-invalid`,
  `model.field-reference` and `model.constraint-invalid` against the model
  files and `models:` list.
- **Runtime failures:** a provider/model failure, invalid JSON output, missing
  output field or failed evaluation leaves the run or step failed with
  diagnostics. Retry or resume from the run page or CLI when the failure is
  retryable; fix the package or inputs and publish a new version for a package
  defect.
- **Builder edge cases:** stale save conflicts, invalid imports, publish
  conflicts, draft-test failures, delete confirmation, read-only sessions,
  keyboard focus and every API route are described in the
  [workflow builder guide](workflow-builder.md#edge-cases-and-recovery).

## Validate, run and accept

### Commands

Use the installed `StoryForge.App` executable or the repository command
`dotnet run --project dotnet/src/StoryForge.App --`. Validate and list packages:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow types
dotnet run --project dotnet/src/StoryForge.App -- workflow list --workflows workflows
dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows workflows
```

A real run needs an active project, a configured provider and model, and an
inputs JSON file. The package never names the provider or model:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow run \
  --id statement-of-work --version 1.0.0 \
  --workflows workflows/statement-of-work \
  --inputs workflows/statement-of-work/examples/intake.json \
  --project <projectId> --provider <provider> --model <model-id> \
  --out ./out --data ./data
```

Schema v2 input files use the top-level input names declared by the package, for
example `{"intake": {...}}`. Schema v1 `example-story` takes a direct step input:
`{"request": {"title": "A Small Story", "premise": "A quiet room."}}`.
Approvals pause the run; decide them from the run page or CLI:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow approve <runId> <stepId> \
  --decision approved --data ./data
```

`workflow run` writes each step output and a `run.json` containing the provider,
model and request id for every step under `--out`. A real model output is not
deterministic; use the deterministic repository tests below for repeatable
acceptance evidence.

### Deterministic and reproducible acceptance by package

| Package | Deterministic CI coverage | Full run path and limits |
|---|---|---|
| `example-story` | `WorkflowPackageLoaderTests.Example_package_loads_with_all_models_and_steps` validates it. `WorkflowCommandRunTests.Batch_runs_different_packages_in_one_manifest` executes it with the deterministic `FakeStepRuntime` using the direct `request` input above. | Deterministic fake-runtime run is the batch test. A real CLI run needs a provider/model and `inputs.json` with `request`; `workflow validate` is model-free. |
| `statement-of-work` | `WorkflowPackageLoaderTests.Statement_of_work_pilot_package_loads_with_typed_intake_and_draft_output` validates it. `WorkflowCommandRunTests.Run_statement_of_work_package_maps_intake_and_writes_draft_artifact` executes it with `examples/intake.json` and `FakeStepRuntime`, then checks the `statement-of-work:draft` artifact. | Deterministic full run path: `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj --filter "FullyQualifiedName~Run_statement_of_work_package"` (the test suite runs it in CI). Real CLI run: use the command above and `examples/intake.json`; the draft is a review aid, not legal advice. |
| `freelancer-onboarding-kit` | `WorkflowPackageLoaderTests.Freelancer_kit_approval_names_every_bundled_input` and `WorkflowPackageLoaderTests.Freelancer_kit_declares_its_final_outputs` validate final outputs and the approval/bundle contract; the mutation tests also refuse a bundle input the approval does not name and a change request that does not re-run an approval input. `WorkflowExampleAcceptanceTests.Freelancer_onboarding_kit_runs_to_approval_and_finishes_bundle_with_deterministic_runtime` runs `examples/brief.json`, pauses at `approval`, approves it, finishes `bundle`, and checks the stored `application/zip` bundle artifact. | Deterministic fake-runtime full run path: `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj --filter "FullyQualifiedName~Freelancer_onboarding_kit_runs"` (the test suite runs it in CI). A real CLI run needs a provider with a large output limit, `examples/brief.json`, and a human decision at `approval`; the approval covers only the bundled inputs. Use the run and `workflow approve` commands in the [package README](../workflows/freelancer-onboarding-kit/README.md). |
| `evaluate-retry-example` | `WorkflowEvaluationTests.Evaluate_contract_and_example_package_load` validates the example and its deterministic evaluate configuration. `WorkflowEvaluationTests` also covers pass, retry, feedback, exhausted retry and bounded rerun behavior with the fake runtime. `WorkflowExampleAcceptanceTests.Evaluate_retry_example_runs_end_to_end_with_deterministic_runtime` runs the package with input `{"request": {"prompt": "Describe a short onboarding checklist."}}` and a deterministic evaluate result. | Deterministic fake-runtime full run path: `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj --filter "FullyQualifiedName~Evaluate_retry_example_runs"` (the test suite runs it in CI). A real run uses the same input with a provider/model; conditions pass or one retry runs with feedback. |
| `workflow-idea-research` | `WorkflowPackageLoaderTests.Workflow_idea_research_package_loads_with_generic_steps` validates the package, and `WorkflowApiTests.Service_exposes_the_shared_input_and_output_schemas` checks its input and output schemas. `WorkflowExampleAcceptanceTests.Workflow_idea_research_runs_end_to_end_with_deterministic_runtime` runs `examples/brief.json` with the deterministic runtime and checks the `report` and `dossier` artifacts. | Deterministic fake-runtime full run path: `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj --filter "FullyQualifiedName~Workflow_idea_research_runs"` (the test suite runs it in CI). A real run uses `examples/brief.json` and a provider/model with enough output tokens for the idea set and report; no approval step pauses the run. |

| Archived package | Acceptance coverage | Limits |
|---|---|---|
| `short-drama-episode` | `WorkflowCommandRunTests.Run_writes_outline_draft_and_review` executes the archived package with `FakeStepRuntime`; `WorkflowPackageLoaderTests.Copied_short_drama_package_resolves_relative_paths` checks portability; `WorkflowCommandTests.Validate_accepts_the_archived_story_packages` checks archive validation. | Not shipped by default. Validate with `--workflows archive/workflows`; a live text run needs a provider/model and both `brief` and `context` inputs. |
| `short-drama-production` | `WorkflowPackageLoaderTests.Archived_story_packages_validate_from_archive_directory` and `Short_drama_package_loads_with_general_step_types` validate its manifest, models and general step types; Python tests cover fake media engines. | Not shipped by default; no full end-to-end media acceptance is claimed. A real run needs image, speech, music and effect engines plus ffmpeg; that run is not verified. See the [package README](../archive/workflows/short-drama-production/README.md). |

The deterministic test filters can be run directly from the repository root,
for example:

```bash
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj \
  --filter "FullyQualifiedName~WorkflowPackageLoaderTests"
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj \
  --filter "FullyQualifiedName~Run_statement_of_work_package"
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj \
  --filter "FullyQualifiedName~WorkflowExampleAcceptanceTests"
```

The fake runtime replaces model and media providers with deterministic outputs;
it does not prove live provider quality, token limits, media rendering or
network behavior. A live acceptance run records the provider, model, exact
commit, inputs and output artifacts and keeps credentials out of logs and
issues.

### Add a package

1. Copy `workflows/example-story` or start a schema v2 draft in the workflow
   builder.
2. Set a unique `id`, `name` and `version`; keep new packages on
   `storyforge.workflow/v2`.
3. Add or edit models under `models/`, then reference every model in the
   manifest.
4. Compose the process from supported step types; add `depends-on`, typed
   `inputs`/`outputs`, conditions, prompts and required capabilities.
5. Use relative paths only. Do not add code, provider ids, credentials or
   connection ids.
6. Run `workflow validate`, add a README and example input, and provide a
   deterministic acceptance test or document the honest limit as this guide
   does.
7. Publish through the builder or install the directory in `workflows/`, then
   verify a run and its declared outputs.

See [declarative workflow packages](design/declarative-workflows.md) for every
field and step contract, [workflow builder](workflow-builder.md) for the UI
workflow, and [workflow packages](../workflows/README.md) for the package
index.
