# Declarative workflow packages

This document defines the foundation established by issue #400 and its follow-up
work. It separates four responsibilities:

| Owner | Responsibility |
|---|---|
| `StoryForge.Core` | Generic step-type contracts and package/data-model contracts. |
| Workflow package | The process: steps, dependencies, connections, configuration, models and metadata. |
| C# conductor (`StoryForge.Conductor`) | Supplies supported contracts, discovers and validates packages, and coordinates execution. |
| Python service | Implements and routes supported step types at runtime. |

A package contains no executable code. It names supported step types; it does
not name Python functions, REST paths or provider adapters. Provider selection
stays outside workflow identity and outside the package. V1 permits only YAML,
Markdown, JSON and text files inside a package; any other file is rejected.

A package can be listed or validated from the console host:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow types
dotnet run --project dotnet/src/StoryForge.App -- workflow list --workflows workflows
dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows workflows
```

`workflow types` prints the supported step types and capabilities with their
versions. A package author or tool can use it instead of reading C# source.
`workflow list` prints each valid package identity, version and directory.
`workflow validate` also prints every diagnostic and exits 3 when any package is
invalid or no package is found.

The default distribution contains five example packages.
`workflows/example-story` is the minimal reference.
`workflows/statement-of-work` is the provider-neutral professional-services
pilot that turns typed intake into a draft.
`workflows/freelancer-onboarding-kit` shows approvals and document bundling,
`workflows/evaluate-retry-example` shows the generic evaluate step, and
`workflows/workflow-idea-research` shows a plan, generate, review, merge and
report sequence that researches ideas for additional platform workflows.

Two historical story examples, `short-drama-episode` and
`short-drama-production`, are archived under `archive/workflows/`. They are not
part of the default distribution (issue #989). Their identities and versions are
preserved. See [the story-production scope decision](story-production-scope.md).

## Removed short-drama path

The earlier `StoryForge.ShortDrama` project and the commands that used it are
removed. That path owned brief validation, context assembly, planning, outline
approval, scene plans, drafting, lint and repair, assembly, QA, revisions,
shots and stills, voice, music, effects, timelines, exports, jobs and batches.
The workflow host now covers text, shots, media, timelines, rendering and
approval as general platform steps. The archived `short-drama-production`
example composes them into a reference path; it is not shipped by default, and
a full media run with real effect and video engines is not verified.

## Package layout

```text
workflows/                  default distribution packages
  example-story/
    workflow.yaml
    models/
      brief.yaml
      character.yaml
      draft.yaml
      review.yaml
    README.md
  statement-of-work/
    workflow.yaml
    models/
      intake.yaml
      draft.yaml
    examples/
      intake.json
    README.md
  freelancer-onboarding-kit/
    workflow.yaml
    models/
    README.md
  evaluate-retry-example/
    workflow.yaml
    models/
      request.yaml
      note.yaml
    README.md
  workflow-idea-research/
    workflow.yaml
    models/
    examples/
      brief.json
    README.md
archive/workflows/          archived story packages, not shipped by default
  short-drama-episode/
    workflow.yaml
    models/
    README.md
  short-drama-production/
    workflow.yaml
    models/
    README.md
```

Every path in a package is relative to the package root. Absolute paths, paths
that leave the package and symlinks that resolve outside it are rejected.
Copying or moving the directory does not change references.

Discovery scans the immediate child directories of a configured directory. It
also accepts the configured directory itself when it has a `workflow.yaml`.
The package loader scans one directory. The host workflow API merges the
installation root with the active organization's root.

## Package scopes

Every valid package has one `scope`:

- **`installation`**: a package under the configured `<WorkflowsDirectory>`.
  Shipped and operator-installed packages are shared with every active
  organization. API routes never write to this root, and the console
  `workflow list` and `workflow validate` commands scan only this root.
- **`organization`**: a package under
  `<DataDirectory>/workflows/<organizationId>/`, published through the workflow
  builder. It is visible only to that organization. Builder drafts are also
  owned by one organization and are never discovered as packages.

The host resolves the caller's active organization for each request.
`GET /api/workflows` returns installation packages plus packages owned by the
active organization, and package summaries and details include `scope`. A
package or draft owned by another organization is omitted from lists and
returns `404` by direct lookup. `path` stays relative to the owning root. If an
installation package id matches an organization-owned id, the whole workflow id
is hidden in that organization's catalog with a `package.scope-collision`
diagnostic. Publishing an installation id or duplicate id@version returns
`409`. The full rule is in
[workflow organization scoping](workflow-organization-scoping.md).

## Workflow manifest

`workflow.yaml` uses schema `storyforge.workflow/v1` or
`storyforge.workflow/v2`. The loader and validator accept both; v2 adds named
workflow inputs and typed outputs. The
[compatibility policy](../compatibility.md#package-schema-migration-path)
records the support and migration rules.

```yaml
schema: storyforge.workflow/v1
id: example-story
name: Example story pipeline
version: 1.0.0
description: Generates a short draft from a brief and reviews the result.
category: example
subcategory: story
metadata:
  domain: example
  purpose: Minimal reference package for the workflow format.
runtime:
  contract: storyforge.workflow-runtime/v1
requirements:
  capabilities:
    - text-generation@1.0.0
models:
  - path: models/brief.yaml
  - path: models/character.yaml
  - path: models/draft.yaml
  - path: models/review.yaml
steps:
  - id: draft
    uses: text.generate@1.0.0
    description: Turn the brief into a short draft.
    config:
      instruction: Write a short scene from the request.
      format: text
      template: |
        {{instruction}}

        Request:
        {{request}}
    inputs:
      - name: request
        model: models/brief.yaml
    outputs:
      - name: text
        model: models/draft.yaml
  - id: review
    uses: text.review@1.0.0
    description: Review the draft against a clarity and pacing rubric.
    depends-on:
      - draft
    config:
      rubric: Check clarity, character voice and pacing.
      format: json
      template: |
        {{rubric}}

        Draft:
        {{text}}

        Return one JSON object with score and notes.
    inputs:
      - name: text
        model: models/draft.yaml
        from: draft.text
    outputs:
      - name: result
        model: models/review.yaml
```

The array order is authoring order. `depends-on` is the execution dependency.
A later runtime must execute only after every dependency succeeds.

`uses` is exactly `<step-type>@<version>`. A package cannot define a step type,
and a package cannot refer to a version the conductor does not support.

Provider and media step types may declare optional `service-kind` and
`operation` fields. The pair names the runtime service kind a step needs, such
as `service-kind: inference:openai` with `operation: chat` for a text step, or
`service-kind: media:deepseek-images` with `operation: generate` for a media
step. Both fields are optional on the step type; when present, both are
required and must match the step type's category and operation. Deterministic
and human step types declare neither. A package never names a connection id or
credential: the host selects the project's granted user connection at run
start, or keeps the installation-default path when no user grant exists.

`inputs` bind a package model, an upstream step output, or both:

- `model: models/brief.yaml` supplies a package data model.
- `from: draft.text` reads output `text` of step `draft`.

An input may name both. `from` supplies the value and `model` declares the
expected type. The source output must use the same model. A mismatch is
reported as `step.connection-model`.

A `from` connection requires the source step in `depends-on`. This makes the
order explicit and prevents a hidden edge.

`outputs` always name a package model. They are the typed values a later step
can read.

A step may have one `when` condition. It compares one field of an earlier step
output with a literal. There is no expression language.

```yaml
  - id: revise
    uses: text.generate@1.0.0
    description: Revise the draft when the review score is low.
    depends-on:
      - review
    when: "review.result.score < 4"
```

The left side is `<step>.<output>` with an optional dot path, such as
`review.result.score` or `plan.items.0`. The operators are `==`, `!=`, `<`,
`<=`, `>`, `>=` and `contains`. The right side is a number, text, `true`,
`false` or `null`. Quote text that contains spaces. The two sides must have the
same type: number with number, text with text, boolean with boolean. `contains`
needs text on both sides, or an array of text. The condition is at most 512
characters.

The source step must be in `depends-on`. A false condition marks the step
`skipped` and the run continues. A later step that depends on a skipped step,
through `depends-on` or a `from` input, is also skipped. A skipped step writes a
record with status `skipped` and no outputs. The event is `step.skipped`.

The conductor checks the source step, the output and the dot path against the
output model when it loads the package. A typo is a validation error. A
condition that names a missing value at run time or compares two different
types fails the run with a clear message.

`requirements.capabilities` lists the runtime capabilities the package needs.
Every capability required by a used step type must be listed. Capabilities are
platform requirements, not provider choices.

An entry is either `<capability>` or `<capability>@<version>`. The conductor
accepts only capabilities in its catalog. A declared version must be an exact
supported version. V1 has no version range.

Unknown YAML fields, duplicate YAML keys, unsupported schema versions and
unsupported runtime contracts are rejected.

### Metadata

`workflow.yaml` may declare optional top-level `category` and `subcategory`
values for catalog organization and future filtering. Both are package-defined
lowercase slugs of at most 64 characters, using ASCII letters, digits and single
hyphens. `subcategory` requires `category`; the conductor does not require a
fixed category list or pair values from a taxonomy.

```yaml
category: video
subcategory: short-drama
```

`metadata` is optional on the workflow and on each step. It records descriptive
facts such as `domain`, `purpose`, `classification` or `role`.

```yaml
metadata:
  domain: short-drama
  purpose: Draft and review one short-drama episode.
```

Metadata keys must be valid field names. Values are non-empty strings of at
most 200 characters. One workflow or step may have at most 32 entries.

Metadata never changes execution. The conductor validates and preserves it for
clients and tooling. It is not part of the runtime request, so the runtime
cannot use it to select behaviour. If a value must change runtime behaviour, it
belongs in `config` or in the step-type contract, not in metadata.

Workflow discovery summaries and detail responses expose `category` and
`subcategory` as nullable top-level fields alongside `metadata`. Missing values
are `null`.

## Data models

Each model file uses schema `storyforge.data-model/v1`.

```yaml
schema: storyforge.data-model/v1
id: brief
name: Story brief
version: 1.0.0
kind: object
description: The request for one short story.
fields:
  - name: title
    type: string
    required: true
    description: Working title.
    constraints:
      min-length: 1
      max-length: 200
  - name: targetMinutes
    type: number
    required: false
    constraints:
      minimum: 0.1
      maximum: 1440
  - name: narrator
    type: reference
    required: false
    model: models/character.yaml
  - name: cast
    type: array
    required: false
    constraints:
      max-items: 24
    items:
      model: models/character.yaml
```

A model has one `kind`:

- `object`: a structured value with at least one field.
- `text`: UTF-8 text with no fields.
- `binary`: opaque bytes with no fields.

A field has one `type`: `string`, `integer`, `number`, `boolean`, `array`,
`object` or `reference`. V1 supports these constraints:

| Type | Constraints |
|---|---|
| `string` | `min-length`, `max-length`, `pattern` |
| `integer`, `number` | `minimum`, `maximum` |
| `array` | `min-items`, `max-items` |

A `reference` field names another model with `model:`. The path is relative to
the package root. The referenced model must be listed in the manifest. A model
must not reference itself.

An `array` field may declare `items`. It names a scalar type or another model:

```yaml
  - name: tags
    type: array
    items:
      type: string
  - name: cast
    type: array
    items:
      model: models/character.yaml
```

A scalar item type is `string`, `integer`, `number` or `boolean`. A `model` item
is a reference to an object model; the path is package-relative and the model
must be listed. An array without `items` stays untyped for compatibility. V1
still does not define nested anonymous object schemas or model reference cycles.

## Step-type contracts

`StoryForge.Core` owns the contracts. The built-in platform contract set is in
`WorkflowStepTypes.Platform`, and the capability set is in
`WorkflowCapabilities.Platform`. `workflow types` prints both. A contract has:

Step types are declared by the platform, not by a package. The conductor
exposes the catalogue; Python maps the same identity and version to a handler.

- identity and version;
- purpose and description;
- named input and output ports with data kind and required flag;
- configuration definitions with type, required flag, optional default and optional range;
- execution requirements: runtime name and capabilities;
- validation requirements that Python applies when it executes the step.

Schema v2 adds named run inputs:

```yaml
schema: storyforge.workflow/v2
inputs:
  - name: brief
    model: models/episode-brief.yaml
    required: true
    description: The episode brief.
steps:
  - id: outline
    uses: plan.generate@1.0.0
    inputs:
      - name: request
        model: models/episode-brief.yaml
        from: inputs.brief
```

`from: inputs.<name>` reads a run input. The model must match the input model.
A required input must be present before a step runs. Schema v1 packages stay
valid for discovery and validation, but they cannot start a run until they
declare named inputs.

Schema v2 also declares named workflow outputs:

```yaml
outputs:
  - name: draft
    model: models/episode-draft.yaml
    from: draft.text
```

`from` names a step output. The step output must use the same model; a mismatch
is `step.connection-model`. The workflow detail lists the outputs, and a
run artifact carries the names of the declared outputs whose source step
produced it. A v1 package cannot declare outputs. Run artifact responses list
media types, byte lengths and hashes without storage paths.

The built-in types are:

| Step type | Inputs | Outputs | Required configuration |
|---|---|---|---|
| `text.generate@1.0.0` | `request` object, optional `plan` object, `context` text and `structuredContext` object | `text` text | `instruction`, `template`, `format` |
| `plan.generate@1.0.0` | `request` object, optional `context` object | `plan` object | `instruction`, `template`, `format` |
| `text.review@1.0.0` | `text` text, optional `criteria`, `brief` and `context` objects | `result` object | `rubric`, `template`, `format` |
| `text.review@1.1.0` | optional `text` text or `documents` object, plus optional `criteria`, `brief` and `context` objects | `result` object | `rubric`, `template`, `format` |
| `text.validate@1.0.0` | optional `text` text or `documents` object | `report` object | none |
| `template.render@1.0.0` | optional `data` object and `text` text | `text` text | `template` |
| `svg.sanitize@1.0.0` | `svg` text | `svg` text, `replacements` object | none |
| `foreach.generate@1.1.0` | `items` object, optional `context` object | `results` object | `template` |
| `foreach.apply@1.0.0` | `items` object or array, optional `context` object | `result` object | `operation`, plus `fields` or `template` |
| `data.select@1.0.0` | `source` object | `result` object | `fields` |
| `data.collect@1.0.0` | `source` object with `items` | `result` object with `files` | `nameField`, `mediaType` |
| `data.merge@1.0.0` | `base` object, `overlay` object | `result` object | none |
| `media.generate@1.0.0` | `items` object, optional `reference` binary | `assets` object | `modality` |
| `timeline.build@1.0.0` | `shots` object, optional `stills`, `voice`, `music`, `effects` and `style` objects | `timeline` object | none |
| `timeline.render@1.0.0` | `timeline` object | `video` binary | none |
| `export.package@1.0.0` | `video` binary | `video` binary, `manifest` binary | `fileName` |
| `bundle.package@1.0.0` | `documents` object, optional `readme` text and `cover` text | `bundle` binary, `manifest` binary | none |
| `evaluate@1.0.0` | `source` object | none | `conditions` or `model` |
| `human.approval@1.0.0` | `subject` object; optional `cover` and `readme` text | `decision` object | `prompt` |

`human.approval` also accepts optional `allowChanges` (default true) and
`reviseStep`, the earlier step that a change request runs again. Optional
`cover` and `readme` inputs let one approval cover every file a later bundle
packages, not only the main subject.

A numeric configuration can declare a default and a minimum and maximum. The
catalog refuses a contract when the minimum is above the maximum, or when the
declared default is not valid for its type or falls outside the range. `workflow types`
and package validation use the same catalog, so a bad contract fails before a
package runs.

`bundle.package` writes `manifest.json` after the content files. Its
`fileCount` counts the content files only and does not include `manifest.json`,
so the zip has one more entry than `fileCount`. A bundle must depend on a
`human.approval` step, and every bundle input must also be an input to that
approval. Package validation refuses a bundle that packages an input no
approval names, and refuses an approval whose `reviseStep` does not re-run a
bundled input it names.

Every text step type also accepts an optional `system` prompt.

A `binary` value is an artifact reference, not bytes in the run record. It has
`artifactId`, `sha256`, `mediaType`, `path` and `byteLength`; the path is
relative to the runtime artifact root. On a successful step in a project, the
host reads each valid non-JSON, non-text binary reference from the runtime,
verifies its hash, media type and byte length, and stores its bytes as a
project artifact version with lineage to the producing run, step and attempt.
The step's JSON result keeps its existing family, while each binary output uses
its own family with the output slot. A runtime read, hash or media-type failure
becomes a step diagnostic and does not discard the JSON result; unsupported
binary media types are stored so the artifact browser can offer a download and
explain that preview is unsupported.

### Upload references in run inputs

For an active project, a client can send a project upload artifact id as a
run input value:

```json
{"uploadArtifactId":"<64 lowercase hex characters>"}
```

The host checks that the id names an upload in the run's project and that the
stored bytes still match the id. A missing upload returns `404`, an archived
project or changed upload returns `409`, and a malformed id returns `400`.
For a binary input, the host stages the bytes through
`POST /v1/workflow/artifacts` and replaces the value with the canonical artifact
reference before the run is queued; paths in that reference are relative to the
runtime artifact root. A text input receives the decoded UTF-8 text, and an
object input receives the parsed JSON object. Runtime staging failures return
`413` when the upload is too large, `502` for an invalid runtime response or
refusal, and `503` when the runtime cannot be reached. The workflow catalog can
fill an object input from an uploaded markdown brief. It maps headings or
`Field: value` lines to model field names, ignoring case and spacing, uses
bullet lines for text arrays, parses numeric and boolean values into their
model types, and uses a leading level-one heading for a `title` field or the
only remaining required text field. The owner reviews the filled form before
starting the run. The host upload-reference contract itself
accepts a JSON object for an object input.

Artifact writes are capped. `artifact_max_bytes` limits one artifact and
`artifact_store_max_bytes` limits the whole artifact directory. The defaults are
64 MiB and 1 GiB. A step that crosses either limit fails with a diagnostic that
names the limit, and the store writes no new file. Both values are in
`/v1/admin/config`; the store reads them at startup, so a change needs a
restart. `media.generate` accepts a shot plan, a
voice-line list, a cue sheet or an `items` list and returns one asset per item.

### Prompt templates

The package owns the prompts. A step gives its user prompt as `template` and
its optional system prompt as `system`. The runtime only fills placeholders and
calls the model, so it holds no domain prompt text.

`template` uses `{{name}}` placeholders. A placeholder resolves from the step
configuration first, so `{{instruction}}` and `{{rubric}}` work, and then from
the step inputs by port name, so `{{request}}`, `{{plan}}` and `{{text}}` work.
A dot path reads a field or an array index, so `{{data.title}}` and
`{{plan.items.0}}` work. `text.validate` checks word counts and regular
expressions on one text or every file in a document set. `foreach.generate`
runs the same text step once per item and returns an `items` array of
`{id, text}`, in order. `foreach.apply` runs one deterministic operation per
item: `select` reads `fields` from each item, while `template` renders a
`template` with `{{item}}`, `{{index}}` and optional `{{context}}`. It returns
one `{id, index, result}` entry per item in order, uses an item `id` or `name`
when present, and stops with the failing item index and id on an error.
`data.collect` maps a generated `items` array to a `files` array of
`{name, mediaType, text}`.
A text input renders as its own text. An object or array input renders as
indented JSON. The loader rejects a placeholder that names no configuration
value and no input, so a typo cannot reach the model.

`format` is `json` or `text`. With `json`, the runtime strips an optional code
fence, parses one JSON object and returns it as the step output. The conductor
also sends the declared output model as `output_schema` in the runtime request.
JSON-capable providers receive that JSON Schema in `response_format`. When a
provider rejects the schema shape, the runtime retries once without the schema
and still parses the JSON object from the text. With `text`, it returns the
trimmed prose. The output takes the first output name the step declares in
`outputs`; the runtime does not choose the name.

Provider retry policy is bounded. The runtime retries a retryable provider
failure up to three times. A provider `retry_after_seconds` up to 120 seconds is
used for the next retry; a delay above 120 seconds stops immediately without
another try. When the error has no delay, successive retries wait 15, 45 and 90
seconds. A model that is not found or another non-retryable failure stops at
once. A failed step diagnostic includes the provider, model and request id when
they are available, and credential-looking text is redacted. To use another
provider or model, change the project connection or inference settings outside
the package; package files never name a provider or model.

`maxTokens` is optional. The text step contracts declare a default of 8192 and
a range of 256 to 65536. The conductor fills the default when a package leaves
the value out, and a package may set its own value. The runtime reads the
resolved value and holds no default of its own.

A direct `POST /v1/workflow/steps/execute` call does not pass through the
conductor. If its configuration leaves `maxTokens` out, the provider default
applies. Send `maxTokens` on a direct call when the step must match a conductor
run.

`svg.sanitize` makes an SVG self-contained without failing the run. It removes
`@import`, external font URLs, external images, links and scripts. It maps each
requested font family to `serif`, `sans-serif` or `monospace` and keeps shapes,
colours, text and internal `url(#...)` references. Each rewrite is returned in
the `replacements` output and as a diagnostic note.

The step-type contract describes the platform operation. It does not contain
the Python implementation, a provider id, a model id or a route. Python maps
the type and version to its own handler.

Step types stay model-agnostic: a port declares its data kind, and the workflow
binds a package model to that port. This keeps `StoryForge.Core` free of
project-specific data models.

A new step type is added in C# as a `WorkflowStepTypeDefinition`, and its
behaviour is added in Python. A workflow author cannot add a step type by
putting code or a route in YAML.

## Archived short-drama example

`archive/workflows/short-drama-episode` uses the general step types for one
historical production sequence. The package is archived and is not shipped in
the default distribution:

| Step | Step type | Purpose |
|---|---|---|
| `outline` | `plan.generate@1.0.0` | Plan acts and scenes from the brief and context. |
| `draft` | `text.generate@1.0.0` | Write the episode from the brief, the outline and the structured story context. |
| `review` | `text.review@1.0.0` | Review the draft against the brief, the story context and a short-drama rubric. |

All episode, scene, character and QA fields are package data models. The
platform contracts and the conductor contain no short-drama concepts. Each
step carries its own system prompt and user prompt template in `config`, so the
outline, draft and review prompts are package content. Workflow and step
`metadata` name the domain and the role of each step; they do not control
execution.

This package covers the text outline, draft and review stages. The separate
archived `short-drama-production` package adds approval gates, shots, stills,
voice, music, effects, a timeline and a render. It needs image, speech, music
and effect engines; tests use fake media engines, which do not produce real
generative video or effects. It plans shots with `plan.generate` and its own
`shot-plan` model. Its arrays declare item schemas: `cast`
uses `cast-member`, `acts` uses `episode-act`, scenes use `episode-scene`, and
the story-context arrays use their own item models.

`draft` receives the `story-context` object through `structuredContext`.
`review` receives the same `episode-brief` and `story-context` objects through
its `brief` and `context` ports. Both are workflow inputs, because the outline
step does not output its input context.

## Professional-services pilot example

`workflows/statement-of-work` is the provider-neutral Phase 2 pilot package. One
`text.generate@1.0.0` step reads the typed `intake` object and writes the
`draft` text output. The package metadata marks domain `professional-services`
and category `business`; the prompts and policy live in the package step
configuration, and the package names no provider, model or organization.

The package README maps the explicitly imported sample definitions in
`samples/business-operations/professional-services/v1/` to the workflow input:
operation type `engagement`; record types `client`, `engagement`,
`engagement_intake` and `statement_of_work`. A work item starts the published
`statement-of-work` workflow through `POST /api/operations/work-items/{workItemId}/runs`
with a request key and the mapped `intake` input. When the run succeeds, the
step result is the project artifact family `statement-of-work:draft`; a link to
that artifact version supplies work-item or operation evidence. The package is
explicitly imported through the sample definitions and never seeded into new
organizations.

## Evaluation and retry routing

`evaluate@1.0.0` is a generic quality-control step. A package must declare the
`evaluation@1.0.0` capability when it uses the step. It has one required object
input, `source`, which must connect to an earlier step's object output. The step
declares no package output port: its structured result is internal runtime
metadata, so later steps and workflow outputs cannot bind to it as ordinary
workflow data.

The step configuration defines what is checked and what happens on failure:

- `conditions` is a non-empty JSON array of at most 64 conditions. Each object
  has an `id` (at most 64 characters), a declared source-model field path (at
  most 256 characters), an `operator`, a scalar `value`, and an optional
  `explanation` (at most 500 characters). Duplicate ids and unknown keys are
  rejected. Supported operators are `==`, `!=`, `<`, `<=`, `>`, `>=` and
  `contains`; operators are exact and are not trimmed. Field paths follow
  object references and array indices; their declared types must match the
  literal value. Null comparisons need `==` or `!=`; `contains` applies to text
  or scalar arrays. Condition evaluation is deterministic and has no expression
  language.
- `model` names the package object model that the conductor validates against
  the source value. A model-mode step must use the same model as the source
  input and cannot also set `conditions`. Validation runs in the conductor,
  where the package models live, and uses the same bounded retry and feedback
  path as deterministic evaluation. The source producer defers its own output
  model check when a downstream model-mode evaluate step reads that output, so
  a bad output becomes retry feedback instead of an immediate hard failure.
- `method` is optional. It defaults to `deterministic` with `conditions` and to
  `model` with `model`. A package must set `method: deterministic` with
  `conditions` and `method: model` (or leave it out) with `model`.
- `retryStep` optionally names an upstream step that the source step depends on.
  Validation rejects an unknown step, the evaluate step itself, or a step that
  cannot affect the evaluated source output. In model mode, a step that reads
  the source connection directly must depend on the evaluate step.
- `maxRetries` is optional, defaults to `0`, and is bounded from `0` to `20`. It
  must be at least `1` when `retryStep` is set, and `maxRetries` above zero needs
  a `retryStep`.

Each evaluation attempt stores an internal result with per-condition results
and explanations:

```json
{
  "method": "deterministic",
  "passed": false,
  "summary": "1 of 2 condition(s) failed: score: The score must be at least 4.",
  "conditions": [
    {
      "id": "score",
      "field": "score",
      "operator": ">=",
      "expected": 4,
      "actual": 3,
      "passed": false,
      "explanation": "The score must be at least 4."
    }
  ]
}
```

The runtime request has an internal optional `feedback` field and the response
has an internal optional `evaluation` field. Neither is a package data-model
field. On a failed evaluation with automatic retries remaining, the conductor
records the evaluation attempt, marks the retry step and its dependents
`superseded`, stores pending feedback for the retry step, re-opens any approval
in that reset set for a new round, and runs the reset steps again in dependency
order. The automatic retry budget counts retries already performed by that
evaluate step (`evaluation.failed` events with `retrying: true`), so re-running
it after a manual retry or an upstream change does not consume the configured
`maxRetries` without an automatic retry. The retried step receives the feedback
with the evaluation step id, attempt, summary and condition results; a template
can render it with `{{feedback}}`. Only the configured retry step receives that
pending feedback, and it is cleared when the step succeeds or skips. Evaluation
attempts keep their own `run_steps` rows and internal `evaluation_json`, so
earlier results and attempt numbers stay in history. A successful evaluation
has no package output, so it writes no empty step artifact. When retries are
exhausted, the evaluate step fails and the run fails with the failed condition
explanations and the retry bound in the error.

The example package `workflows/evaluate-retry-example` shows the complete
configuration without any domain-specific step or conductor rule.

## Validation

`WorkflowPackageLoader.Load` reports every problem it can find and returns a
package only when the package is valid. `Discover` treats each immediate child
directory as a package and reports invalid packages beside the valid ones.

Validation covers:

- manifest and model schema versions;
- required names, descriptions, ids and versions;
- step-type support and exact version compatibility;
- input and output port names, required ports and data kinds;
- package-relative model references, array item models and missing files;
- `from` connections to known steps and outputs;
- the declared input model and the source output model agree;
- dependency existence, self-dependency and cycles;
- required, unknown and wrongly typed configuration;
- evaluate condition JSON, operators, declared field paths/types, model references and retry targets;
- the `format` value and every `template` placeholder, including the internal `{{feedback}}` value;
- required capabilities, their support and exact versions;
- metadata keys, values and entry counts;
- optional category and subcategory slugs, and their parent relationship;
- field names, field types, constraints and model references.

Each diagnostic has a stable code, a message and the package-relative file
where possible.

## C# to Python boundary

The conductor sends one resolved step request at a time. The request shape is:

```json
{
  "contract": "storyforge.workflow-runtime/v1",
  "workflow": { "id": "example-story", "version": "1.0.0" },
  "step": {
    "id": "draft",
    "type": "text.generate",
    "version": "1.0.0"
  },
  "requirements": {
    "runtime": "python",
    "capabilities": ["text-generation"],
    "validation": ["request-non-empty"]
  },
  "config": {
    "instruction": "Write a short scene from the request.",
    "format": "text",
    "template": "{{instruction}}\n\nRequest:\n{{request}}"
  },
  "inputs": {
    "request": { "title": "The Quiet Part", "premise": "A call arrives." }
  },
  "outputs": ["text"]
}
```

The proposed response shape is:

```json
{
  "contract": "storyforge.workflow-runtime/v1",
  "step": "draft",
  "status": "succeeded",
  "outputs": {
    "text": "The switchboard hummed."
  },
  "provenance": {
    "provider": "mock",
    "model": "mock-text",
    "requestId": "req-1"
  }
}
```

Python owns the mapping from `(step.type, step.version)` to a handler. It owns
internal routing and provider selection. The package never contains those
details.

This request and response are the implemented boundary. The endpoint is
`POST /v1/workflow/steps/execute`. The existing inference API is unchanged.
`GET /v1/workflow/artifacts/{artifact_id}` returns stored artifact bytes and
their media type so the host can import successful binary outputs; it requires
the `inference` scope and hides storage paths.

## Using discovery

```csharp
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;

var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
var discovery = loader.Discover("workflows");

foreach (var package in discovery.Packages)
{
    Console.WriteLine($"{package.Id}@{package.Version}");
}

foreach (var diagnostic in discovery.Diagnostics)
{
    Console.Error.WriteLine($"{diagnostic.Code}: {diagnostic.Message}");
}
```

For one directory, use `loader.Load(path)`. The returned package is `null` when
any diagnostic is present. Use `IsValid` and the diagnostics to report why.

## Application API

`StoryForge.App web --workflows <dir>` serves the workflow API on a loopback
address in local mode; Network mode binds a LAN address with TLS and sign-in.
The core routes are:

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/workflows` | List valid packages visible to the active organization and discovery diagnostics. |
| `GET` | `/api/workflows/{id}/{version}` | Inspect one visible package, its models, steps and scope. |
| `POST` | `/api/workflows/validate` | Validate a package directory below a visible workflow root; optional `scope` (`installation` or `organization`, default `installation`). |
| `GET` | `/api/workflow-contracts` | List supported step types and capabilities. |
| `GET` | `/api/runs` | List recent runs. |
| `POST` | `/api/runs` | Start a run from a package id, version and inputs. |
| `GET` | `/api/runs/{runId}` | Inspect a run, its steps and approvals. |
| `GET` | `/api/runs/{runId}/events` | Stream run events as SSE. |
| `POST` | `/api/runs/{runId}/cancel` | Cancel a run. |
| `POST` | `/api/runs/{runId}/steps/{stepId}/decision` | Approve, reject or request changes to a step. |
| `GET` | `/openapi.app.json` | Read the application OpenAPI document. |

The API calls `WorkflowPackageLoader` on the installation root and the active
organization's root, then merges the visible catalog with the platform
catalogs. It does not read YAML or repeat validation. Package and model paths in
responses are relative to the owning package root. The absolute package
directory is not returned.

`StoryForge.App web --ui <dir>` also serves a built UI from `<dir>` at the root.
The UI and the API share one origin, so no CORS is needed. The host serves
`index.html` for client-side routes. A path under `/api` that matches no
endpoint stays a 404. When `<dir>` has no `index.html`, the host serves the API
only. The default is `ui/dist`.

Each package summary and detail has a `scope` and a `path` directory relative to
the owning root. Send that value and an optional `scope` to the validate
endpoint. A package at the root has `path` `.`. The detail also returns the
package `schema` version. A discovery diagnostic names its package in `package`,
with the same relative path.

`POST /api/workflows/validate` takes
`{ "path": "example-story", "scope": "installation" }`. `scope` defaults
to `installation` and may select the active organization's root. An unknown
scope, an unavailable root, absolute paths, inner `.` or `..` segments, and
paths that leave the selected root return `400`.

`openapi.app.json` is the checked-in contract. The test suite checks that the
document covers every workflow route and that the host serves each route.

## Runs and approvals

Run start, batch start and draft test runs resolve the project first, then the
package in the project organization's visible catalog. A workflow package from
another organization returns `404`.

A run is durable. `workflow run` creates a row in `<data>/runs.db` and executes
the steps in dependency order. Runs, step attempts, events and approvals are
tables in that store; the host is the only writer. Run statuses are `queued`,
`running`, `waiting_for_approval`, `succeeded`, `failed` and `cancelled`. A step
can also be `skipped`.

An `evaluate` step can fail its conditions after the evaluate step itself ran
successfully. If `retryStep` and `maxRetries` allow another retry, the engine
records the failed evaluation, supersedes the configured upstream step and its
dependents, stores structured feedback for that step, and reruns them in
dependency order. Every evaluation attempt remains in the step history. With no
retry left, the run becomes `failed` and reports each failed condition. This
routing is driven by the internal evaluation result and configuration, not by a
conductor rule for any workflow package.

`human.approval` pauses the run before it writes a step result. Each decision
is recorded once per round and never changes: `approved` releases the run, and
`rejected` ends it as `cancelled` with `approval.rejected`. A change request is
`changes_requested` with a note. It needs the step's `reviseStep` configuration,
which names an earlier step that the approval depends on. The host marks that
step and every step that depends on it `superseded` and runs them again in
dependency order; then the same approval pauses for a new round. An approval
that already decided and sits in that set is re-opened with `changes_requested`
from the actor `system`. The `approvals` table keeps every round. A run that is
`queued` or `running` resumes when the host starts. A waiting run does not block
the worker.

`POST /api/runs/{runId}/steps/{stepId}/decision` needs the `approve` scope;
`run` covers start and cancel. A paired device has `run` by default, so it
cannot approve a run unless the owner grants `approve` (or `admin`).

`workflow batch` queues one run per entry in a `runs` manifest. It is a host
command, not a package: the package format has no loop. Each entry names a
package `id`, a `version` and an `inputs` object. Entries may name different
packages. It writes `batch.json` with each run status and continues when one run
fails. The design record for these
stages is in
[`workflow-stages-plan.md`](workflow-stages-plan.md).

## Creating another package

1. For an installation package, copy `workflows/example-story` to a new
   directory under `workflows/`. For an organization-owned package, author and
   publish it in the workflow builder or move a legacy package directory into
   `<DataDirectory>/workflows/<organizationId>/`; see the
   [workflow builder guide](../workflow-builder.md).
2. Change `id`, `name` and `version` in `workflow.yaml`.
3. Add or replace model files under `models/`.
4. Compose the process from supported step types.
5. Use only relative paths.
6. Add optional `category`, `subcategory` and descriptive `metadata`; do not put behaviour in them.
7. Run package discovery and fix every diagnostic.
8. Add no C# code, Python code or provider ids.

If the process needs an operation the platform does not support, add a step
type to `StoryForge.Core` and its handler to Python. Do not embed the operation
in a workflow package.

## Open decisions

These are implementation follow-ups. The target design is in
[StoryForge architecture](architecture.md).

- Typed runtime configuration. Step contracts declare types, defaults and
  ranges, and the conductor validates package values and supplies defaults,
  but the runtime request still carries configuration as a string map.
- Nested object schemas and model reference cycles.
- Step-type and capability version ranges. V1 requires an exact version.
- Shared packages or dependencies between packages.
- Shared steps or package composition. The text and production packages
  duplicate the outline, draft and review steps.
- A parallel scheduler. Runs execute one at a time from the store.
- A change-request control in the web UI. The API and the CLI accept
  `changes_requested`; the UI shows approve and reject only.
- Approval identity. The actor is a free string that defaults to `local` in
  local mode; in Network mode a decision records the authenticated actor (owner,
  device or token name).

## Verification

The automated tests cover discovery, loading, relative references, package
copying, unsupported step types, unsupported capabilities and versions,
metadata validation, port compatibility, required configuration, dependencies,
cycles, connections, model constraints, model references and runtime
compatibility. The archived short-drama package is copied and loaded from
another directory, and the console host validates all default example packages.
Default discovery excludes the archived story packages, while the archived
packages still validate and load from `archive/workflows/`.
