# Declarative workflow packages

This document defines the foundation established by issue #400 and its follow-up
work. It separates four responsibilities:

| Owner | Responsibility |
|---|---|
| `StoryForge.Core` | Generic step-type contracts and package/data-model contracts. |
| Workflow package | The process: steps, dependencies, connections, configuration, models and metadata. |
| C# conductor (`StoryForge.Conductor`) | Supplies supported contracts, discovers and validates packages, and will coordinate execution. |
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

The repository contains two example packages. `workflows/example-story` is the
minimal reference. `workflows/short-drama-episode` expresses one existing
short-drama production sequence with general step types and package-local data
models. The complete short-drama implementation is not migrated yet. That
migration is a later change, made against these contracts.

## Existing short-drama workflow inventory

This inventory is documentation for the migration. It records the stages that
the current C# application executes. It does not move or change them.

| Stage | Purpose | Existing implementation | Current owner |
|---|---|---|---|
| Brief validation | Validate title, premise, length, cast and typed constraints. | `EpisodeBrief`, `BriefValidator` | `ShortDrama` domain, `App` input |
| Context assembly | Select story-bible characters, locations, canon and prior events. | `EpisodeContextAssembler` | `ShortDrama` |
| Planning | Produce an outline and scene beats from a brief and context. | `EpisodePlanningService`, `EpisodePlanParser` | `ShortDrama` |
| Outline-first plan | Build a reviewable outline with stable scene ids. | `EpisodeOutlineService`, `EpisodeOutlineParser` | `ShortDrama` |
| Outline approval | Record approve or reject before scene planning. | `EpisodeCommand`, outline store | `App` |
| Scene plan | Derive per-scene plans and word targets from an approved outline. | `EpisodeScenePlan`, `EpisodePlanParser` | `ShortDrama` |
| Drafting | Generate prose from a plan, with optional per-scene generation. | `EpisodeDraftingService`, `EpisodePromptBuilder` | `ShortDrama` |
| Repair and lint | Check banned terms, required mentions, scene count and length. | `DraftLinter`, repair path in `Application` | `ShortDrama` |
| Assembly | Join generated scenes in plan order without rewriting prose. | `EpisodeAssembler`, `EpisodeAssembly` | `ShortDrama` |
| QA | Deterministic checks, model judgment, ratings, review and continuity. | `QaDeterministicChecker`, `QaJudge`, `QaContinuityChecker`, `QaContinuityJudge` | `ShortDrama` |
| Revisions | Request, accept, reject and roll back artifact versions. | `ArtifactRevisionService` | `ShortDrama` |
| Shots and stills | Plan shots and call the media contract for stills. | `ShotPlanBuilder`, `ProjectStillsRunner` | `ShortDrama`, `App`, Python media |
| Voice | Cast voices, apply a lexicon and render dialogue. | `VoiceCastingMap`, `DialogueScriptParser`, `ProjectVoiceRunner` | `ShortDrama`, Python media |
| Music and effects | Plan cues, render music and validate sound-effect licences. | `CueSheetBuilder`, `SfxPlanBuilder`, `ProjectMusicRunner` | `ShortDrama`, Python media |
| Timeline | Build a frame-quantised episode timeline and render it. | `TimelineBuilder`, Python media assembly | `ShortDrama`, Python media |
| Packaging | Export approved episodes and seasons. | `ExportRenderer` | `ShortDrama` |
| Durable execution | Checkpoint jobs and batches. | `DraftJob`, batch runner and stores | `ShortDrama`, `App` |
| Provenance | Record artifact versions and input edges. | `ArtifactGraph`, SQLite recorder | `Core`, `App` |

The migration must describe these stages as workflow steps and data contracts.
It must not reproduce every C# service class in YAML.

## Package layout

```text
workflows/
  example-story/
    workflow.yaml
    models/
      brief.yaml
      character.yaml
      draft.yaml
      review.yaml
    README.md
  short-drama-episode/
    workflow.yaml
    models/
      episode-brief.yaml
      story-context.yaml
      episode-outline.yaml
      episode-draft.yaml
      qa-review.yaml
    README.md
```

Every path in a package is relative to the package root. Absolute paths, paths
that leave the package and symlinks that resolve outside it are rejected.
Copying or moving the directory does not change references.

Discovery scans the immediate child directories of a configured directory. It
also accepts the configured directory itself when it has a `workflow.yaml`.

## Workflow manifest

`workflow.yaml` uses schema `storyforge.workflow/v1`.

```yaml
schema: storyforge.workflow/v1
id: example-story
name: Example story pipeline
version: 1.0.0
description: Generates a short draft from a brief and reviews the result.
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

V1 does not accept conditional fields. The condition language is not defined
yet, so a package that needs conditional execution is not ready for execution.
An unknown `when` field is rejected like any other unknown YAML field.

`requirements.capabilities` lists the runtime capabilities the package needs.
Every capability required by a used step type must be listed. Capabilities are
platform requirements, not provider choices.

An entry is either `<capability>` or `<capability>@<version>`. The conductor
accepts only capabilities in its catalog. A declared version must be an exact
supported version. V1 has no version range.

Unknown YAML fields, duplicate YAML keys, unsupported schema versions and
unsupported runtime contracts are rejected.

### Metadata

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

V1 does not define array item types, nested object schemas or model reference
cycles. Those are open decisions, not silent behaviour.

## Step-type contracts

`StoryForge.Core` owns the contracts. The built-in platform contract set is in
`WorkflowStepTypes.Platform`, and the capability set is in
`WorkflowCapabilities.Platform`. `workflow types` prints both. A contract has:

Step types are declared by the platform, not by a package. The conductor
exposes the catalogue; Python maps the same identity and version to a handler.

- identity and version;
- purpose and description;
- named input and output ports with data kind and required flag;
- configuration definitions with type and required flag;
- execution requirements: runtime name and capabilities;
- validation requirements that Python applies when it executes the step.

The built-in types are:

| Step type | Inputs | Outputs | Required configuration |
|---|---|---|---|
| `text.generate@1.0.0` | `request` object, optional `plan` object and `context` text | `text` text | `instruction` string |
| `plan.generate@1.0.0` | `request` object, optional `context` object | `plan` object | `instruction` string |
| `text.review@1.0.0` | `text` text, optional `criteria` object | `result` object | `rubric` string |

The step-type contract describes the platform operation. It does not contain
the Python implementation, a provider id, a model id or a route. Python maps
the type and version to its own handler.

Step types stay model-agnostic: a port declares its data kind, and the workflow
binds a package model to that port. This keeps `StoryForge.Core` free of
project-specific data models.

A new step type is added in C# as a `WorkflowStepTypeDefinition`, and its
behaviour is added in Python. A workflow author cannot add a step type by
putting code or a route in YAML.

## Short-drama example

`workflows/short-drama-episode` uses the general step types for one production
sequence:

| Step | Step type | Purpose |
|---|---|---|
| `outline` | `plan.generate@1.0.0` | Plan acts and scenes from the brief and context. |
| `draft` | `text.generate@1.0.0` | Write the episode from the brief and the outline. |
| `review` | `text.review@1.0.0` | Review the draft against a short-drama rubric. |

All episode, scene, character and QA fields are package data models. The
platform contracts and the conductor contain no short-drama concepts. Workflow
and step `metadata` name the domain and the role of each step; they do not
control execution.

This package demonstrates the architecture. It does not replace the current
short-drama commands, services or tests, and it does not migrate assembly,
voice, music, effects, approvals or durable jobs. V1 arrays have no item
schema, so `acts`, `cast` and similar fields describe their contents in text.

## Validation

`WorkflowPackageLoader.Load` reports every problem it can find and returns a
package only when the package is valid. `Discover` treats each immediate child
directory as a package and reports invalid packages beside the valid ones.

Validation covers:

- manifest and model schema versions;
- required names, descriptions, ids and versions;
- step-type support and exact version compatibility;
- input and output port names, required ports and data kinds;
- package-relative model references and missing files;
- `from` connections to known steps and outputs;
- the declared input model and the source output model agree;
- dependency existence, self-dependency and cycles;
- required, unknown and wrongly typed configuration;
- required capabilities, their support and exact versions;
- metadata keys, values and entry counts;
- field names, field types, constraints and model references.

Each diagnostic has a stable code, a message and the package-relative file
where possible.

## C# to Python boundary

The conductor sends one resolved step request at a time. The proposed request
shape is:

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
    "instruction": "Write a short scene from the request."
  },
  "inputs": {
    "request": { "title": "The Quiet Part", "premise": "A call arrives." }
  }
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

This request and response are a documented boundary proposal. The runtime
endpoint, transport and error envelope are not implemented in this foundation.
The existing inference API stays unchanged.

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

`StoryForge.App web --workflows <dir>` serves the workflow API on the same
loopback origin as the review page:

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/workflows` | List valid packages and discovery diagnostics. |
| `GET` | `/api/workflows/{id}/{version}` | Inspect one package, its models and steps. |
| `POST` | `/api/workflows/validate` | Validate a package directory below the workflow root. |
| `GET` | `/api/workflow-contracts` | List supported step types and capabilities. |
| `GET` | `/openapi.app.json` | Read the application OpenAPI document. |

The API calls `WorkflowPackageLoader` and the platform catalogs. It does not
read YAML or repeat validation. Package and model paths in responses are
relative to the package root. The absolute package directory is not returned.

Each package summary and detail has a `path` directory relative to the workflow
root. Send that value to the validate endpoint. A package at the root has `path`
`.`. The detail also returns the package `schema` version. A discovery diagnostic
names its package in `package`, with the same relative path.

`POST /api/workflows/validate` takes `{ "path": "short-drama-episode" }`.
Absolute paths, inner `.` or `..` segments, and paths that leave the workflow
root return `400`.

`openapi.app.json` is the checked-in contract. The test suite checks that the
document covers every workflow route and that the host serves each route. The
existing review endpoints are not included in this document yet.

## Creating another package

1. Copy `workflows/example-story` to a new directory under `workflows/`.
2. Change `id`, `name` and `version` in `workflow.yaml`.
3. Add or replace model files under `models/`.
4. Compose the process from supported step types.
5. Use only relative paths.
6. Add optional descriptive `metadata`; do not put behaviour in it.
7. Run package discovery and fix every diagnostic.
8. Add no C# code, Python code or provider ids.

If the process needs an operation the platform does not support, add a step
type to `StoryForge.Core` and its handler to Python. Do not embed the operation
in a workflow package.

## Open decisions

These are implementation follow-ups. The target design is in
[StorivaraOS architecture](storivaraos-architecture.md).

- The condition expression syntax and its allowed references.
- Workflow-level run inputs and outputs. The target is schema v2 with named
  `inputs` and `outputs`; v1 declares inputs and outputs on each step only.
- Configuration values are strings in v1. Typed configuration needs a runtime
  representation.
- Array item types, nested object schemas and model reference cycles.
- Step-type and capability version ranges. V1 requires an exact version.
- Shared packages or dependencies between packages.
- A standard export/import archive. Copying the directory works in v1.
- The Python runtime endpoint and the concrete JSON serializer. The target is
  `POST /v1/workflow/steps/execute` with a JSON request and a step workspace.
- The C# conductor API or CLI that starts a package run. The target is
  `POST /api/runs` and `IWorkflowRunService`.
- Migration of the complete short-drama workflow into a package.

## Verification

The automated tests cover discovery, loading, relative references, package
copying, unsupported step types, unsupported capabilities and versions,
metadata validation, port compatibility, required configuration, dependencies,
cycles, connections, model constraints, model references and runtime
compatibility. The short-drama package is copied and loaded from another
directory, and the console host validates both example packages. Existing
short-drama tests remain in the same suite.
