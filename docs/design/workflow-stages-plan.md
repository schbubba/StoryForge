# Plan: shots, media, approvals and jobs as workflow stages

> **Status: implemented step types; story packages archived.** All five phases
> are in the host as general step types. Two choices differ from the first
> draft: `human.approval` takes its question as configuration (the package
> format has no literal step inputs), and `workflow batch` is a host command
> that queues generic runs (packages have no loop). The platform ships real
> image, speech and music engine definitions; effect and video stages still
> need real engines. The `short-drama-episode` and `short-drama-production`
> packages are archived under `archive/workflows/` and are not shipped in the
> default distribution (issue #989). Automated tests use fake media engines,
> which do not produce real generative video or effects. The real text run is
> recorded in `.experiments/workflow-run-e2e-runtime/`.
>
> **Update:** `shots.plan` was removed from the platform step catalog. The
> production package now plans shots with `plan.generate` and
> `models/shot-plan.yaml`.

The removal of `StoryForge.ShortDrama` deleted assembly, shots, media, approvals
and jobs. This document plans how to bring those stages back as general
workflow step types. It adds no C# domain project. Story production remains
outside core 1.0 scope.

## 1. What is missing

| Stage | Deleted code | Current state | Replacement |
|---|---|---|---|
| Shots | `ShotPlanBuilder`, `ShotPlan` | None | `plan.generate` package step and a `shot-plan` model |
| Stills | `StillGenerator` | None | `media.generate` with `modality: image` |
| Voice | `VoiceGenerator` | None | `media.generate` with `modality: speech` |
| Music | `MusicGenerator` | None | `media.generate` with `modality: music` |
| Effects | `SfxGenerator` | None | `media.generate` with `modality: sound_effect` |
| Assembly | `EpisodeAssembler`, ffmpeg concat | None | `timeline.build` and `timeline.render` |
| Approvals | `ApprovalService`, `approvals` table | None | `human.approval` step and a run store |
| Jobs | `JobService`, `jobs` table, `job` command | None | Run store, scheduler and run API |

The Python service already generates every media modality at
`POST /v1/media/generate`. The missing part is the workflow side: step types,
models, packages, a run store and a scheduler.

## 2. Rules

1. One step type per platform operation. Creative policy stays in the package.
2. A deterministic stage is a step type too, so a run is one ordered list.
3. One output per step. Provenance and usage go on the step record, not on a
   second port.
4. A `Binary` value is an artifact reference, not bytes in the run record. It
   holds the artifact id, SHA-256, media type, byte length and relative path.
5. Media moves between steps through the artifact store, not through the
   contract.
6. No new C# domain project. Models live in the package under `models/`.
7. A job is a queued run. Do not add a second job entity.

## 3. Step types

Add these to `WorkflowStepTypes.Platform`. Keep the existing three text types
unchanged.

### 3.1 Shots

Shots are a package concern. The archived `archive/workflows/short-drama-production`
package plans them with the general `plan.generate` step and
`models/shot-plan.yaml`. The platform has no `shots.plan` step.

### 3.2 `media.generate` 1.0.0

Generate one or more assets for a list of items. One step type covers image,
speech, music, effect and video.

- Inputs: `items` (Object, required), `reference` (Binary, optional).
- Output: `assets` (Object, required).
- Config: `modality` (`image`, `speech`, `music`, `sound_effect`, `video`),
  `engine`, `seed`, `durationSeconds`, `width`, `height`, `sampleRateHz`,
  `voiceId`, `style`, `parameters`.
- Requirement: `python`, capabilities `["media-generation"]`.
- Validation: `modality` is present and known; every item has a `prompt`;
  `text` is required for `speech`; `durationSeconds` is refused for `image`;
  `voiceId` is accepted only for `speech`; `width` and `height` come together.

`items` is a list of objects with `id`, `prompt`, optional `text`, and optional
per-item overrides of the config. The handler calls the media service once per
item and writes each result to the artifact store. The output `assets` is a
list of `{ id, artifact }` in item order. A single asset is a list of one.

Batch semantics keep the step list fixed. The package format has no loop, so
per-shot fan-out must live in the handler.

### 3.3 `timeline.build` 1.0.0

Turn shots and audio into a frame-quantised timeline. Deterministic.

- Inputs: `shots` (Object, required), `audio` (Object, optional), `style`
  (Object, optional).
- Output: `timeline` (Object, required).
- Config: `fps` (default `24`), `width` (default `1920`), `height` (default
  `1080`), `sampleRateHz` (default `48000`).
- Requirement: `python`, capabilities `["deterministic-transform"]`.
- Validation: every shot has an asset; every duration is above zero; the frame
  count is an integer; audio cues fall inside the timeline.

The handler replaces the old `EpisodeAssembler` timing work. It computes start
and end frames, lays the voice track per shot, places the music bed and the
effect cues, and refuses gaps or overlaps.

### 3.4 `timeline.render` 1.0.0

Render a timeline to one video file.

- Inputs: `timeline` (Object, required).
- Output: `video` (Binary, required).
- Config: `codec` (default `h264`), `crf` (default `20`), `audioBitrate`
  (default `192k`).
- Requirement: `python`, capabilities `["media-render"]`.
- Validation: the timeline names existing artifacts; the output size is below
  the configured limit.

The handler runs ffmpeg from the artifact store and writes one MP4. It reports
the command, duration and byte length on the step record.

### 3.5 `human.approval` 1.0.0

Pause a run for a person.

- Inputs: `subject` (Object, required), `prompt` (Text, required).
- Output: `decision` (Object, required).
- Config: `allowReject` (default `true`), `noteRequired` (default `false`),
  `allowChanges` (default `true`), `reviseStep` (required for a change request).
- Requirement: `python`, capabilities `["approval"]`.
- Validation: `prompt` is not empty.

The step returns `waiting_for_approval`. The run store records the pause. Each
decision is kept per round. An approval releases the run. A rejection ends the
run as `cancelled` with `approval.rejected`. A change request needs a note and a
`reviseStep` that the approval depends on: the host marks that step and its
dependents `superseded`, runs them again, and pauses at the same approval for a
new round. This follows section 7.6 of
[`architecture.md`](architecture.md).

### 3.6 New capabilities

| Capability | Version | Meaning |
|---|---|---|
| `deterministic-transform` | 1.0.0 | Runs in process with no provider. |
| `media-generation` | 1.0.0 | Calls a media engine. |
| `media-render` | 1.0.0 | Runs ffmpeg. |
| `approval` | 1.0.0 | Pauses for a person. |

## 4. Data models

Add these to the production package under `models/`. Each is a JSON Schema
file with `storyforge.data-model/v1`.

| Model | Fields |
|---|---|
| `shot-plan` | `shots[]`: `id`, `sceneId`, `index`, `seconds`, `location`, `timeOfDay`, `action`, `camera`, `prompt`, `aspect` |
| `voice-line` | `lines[]`: `shotId`, `speaker`, `text`, `voiceId` |
| `cue-sheet` | `music`: `prompt`, `seconds`; `effects[]`: `shotId`, `prompt`, `seconds` |
| `timeline` | `fps`, `width`, `height`, `sampleRateHz`, `durationFrames`, `tracks[]`: `kind`, `clips[]` with `artifactId`, `startFrame`, `endFrame` |
| `approval-decision` | `decision` (`approved` or `rejected`), `actor`, `note`, `decidedAt` |

The shot model keeps the fields the old `ShotPlan` had, so the creative output
does not change.

## 5. Archived packages

These packages are archived under `archive/workflows/` and are not part of the
default distribution (issue #989). Their identities and versions are preserved.

### 5.1 `archive/workflows/short-drama-episode` 1.0.0

Keep it as the historical text path: outline, draft, review. No change.

### 5.2 `archive/workflows/short-drama-production` 1.0.0

The historical full path, which is not shipped by default. Steps in order:

1. `outline` — `plan.generate`
2. `outline-approval` — `human.approval`
3. `draft` — `text.generate`
4. `review` — `text.review`
5. `draft-approval` — `human.approval`
6. `shots` — `plan.generate`
7. `stills` — `media.generate`, `modality: image`
8. `voice` — `media.generate`, `modality: speech`
9. `music` — `media.generate`, `modality: music`
10. `effects` — `media.generate`, `modality: sound_effect`
11. `timeline` — `timeline.build`
12. `render` — `timeline.render`
13. `export` — `export.package`

The archived production package repeats the three text steps from the archived
`short-drama-episode` package. That is accepted duplication until packages can
share steps. Package composition is a separate decision.

## 6. Host work: runs, approvals and jobs

### 6.1 Run store

One SQLite database at `<data>/runs.db`. Tables:

| Table | Content |
|---|---|
| `runs` | Id, package id and version, package hash, input hash, status, timestamps, error |
| `run_steps` | Run id, step id, attempt, status, input hash, outputs, diagnostics, usage |
| `run_events` | Run id, sequence, type, payload, time |
| `approvals` | Run id, step id, actor, decision, note, time |

The store is the only writer. Every status change writes an event in the same
transaction. This matches the architecture document.

### 6.2 Run API

Add to the workflow API:

| Method | Path | Purpose |
|---|---|---|
| `POST` | `/api/runs` | Start a run from a package id, version and inputs |
| `GET` | `/api/runs` | List runs with status |
| `GET` | `/api/runs/{runId}` | Read one run, its steps and outputs |
| `GET` | `/api/runs/{runId}/events` | Stream events as SSE |
| `POST` | `/api/runs/{runId}/cancel` | Cancel a queued or running run |
| `POST` | `/api/runs/{runId}/steps/{stepId}/decision` | Record an approval decision |

Update `openapi.app.json` and the route test.

### 6.3 Scheduler

- One run at a time per data directory. Queue the rest.
- On start, resume runs that are `queued` or `running`. A step that already
  succeeded is not repeated.
- A run that waits for approval does not block the queue.
- Cancel stops the current step at the next boundary.

### 6.4 CLI

- `workflow run` writes to the run store and prints the run id.
- When a run pauses, print the decision command and exit 0.
- Add `workflow runs`, `workflow approve <runId> <stepId> --decision approved`,
  and `workflow cancel <runId>`.
- `workflow run` executes until a pause or the end. There is no separate
  wait flag; a queued run is resumed by the host or by `workflow approve`.

### 6.5 Batch runs

Implemented as the host command `workflow batch`, not a package. The package
format has no loop, so the command reads `{ "runs": [...] }`. Each run names a
package `id`, a `version` and its `inputs`. Each run pauses at its own approvals.
A failed run does not stop the batch; `batch.json` records each status.

## 7. Runtime work: Python

- Add `POST /v1/workflow/steps/execute` with a handler registry keyed by step
  type and version.
- Handlers: `plan.generate`, `media.generate`, `timeline.build`,
  `timeline.render`, `human.approval`.
- Deterministic handlers run in Python so every step has one execution path.
- Add an artifact store: `artifacts/<sha256>.<ext>` plus a manifest. The step
  record holds references, never bytes.
- The media handler calls the existing media service in process, not over HTTP.
- The render handler needs ffmpeg on `PATH`. Check it at startup and report a
  clear error.
- Extend the contract with `artifacts`, `usage` and the `waiting_for_approval`
  status.

## 8. Contract changes

| Change | Reason | Schema impact |
|---|---|---|
| Typed config values | Media needs numbers and booleans | None: config stays a string map, and each step type declares a parser and range |
| `Binary` as artifact reference | Video is too large for JSON | None: the kind exists; define its value shape |
| `waiting_for_approval` status | Approval pause | Add one status value |
| `retry` config | Transient provider errors | Add `retry.attempts` and `retry.backoffSeconds` to step config |
| `usage` on the step record | Cost and time | Add a field to the step result |

Do not add named outputs. One output per step is enough because provenance and
usage live on the step record.

The original v1 plan excluded conditions and loops. Conditions and
`foreach.apply` arrived later; optional stages can still be separate packages.

## 9. Phases

### Phase 1: approvals and the run store

- Step type `human.approval`.
- Run store, run API, scheduler with one worker, CLI commands.
- Acceptance: a text run pauses at `outline-approval`, an approval releases
  it, the run reaches `succeeded`, and a restart resumes a paused run.
- Test: host test with a fake runtime; store test for every transition.

### Phase 2: shots and stills

- The package uses `plan.generate` and `media.generate` for images.
- Artifact store and the `shot-plan` model.
- Acceptance: a real run writes one still per shot, each with a hash, and a
  second run with the same seed writes the same hashes.
- Test: handler tests with a fake engine; one real run with a local image
  engine.

### Phase 3: audio

- `media.generate` for speech, music and effects.
- `voice-line` and `cue-sheet` models.
- Acceptance: one voice file per line, one music bed, and the planned effect
  cues, all inside the timeline length.
- Test: handler tests; one real run.

### Phase 4: assembly

- Step types `timeline.build` and `timeline.render`.
- Acceptance: the MP4 duration equals `durationFrames / fps` within one frame,
  the audio has the voice, music and effect tracks, and the file plays.
- Test: a short synthetic timeline with generated colour frames and a tone.

### Phase 5: jobs

- Queue, cancel, resume and the generic `runs` batch manifest.
- Acceptance: three runs are queued, one fails, the other two finish, and a
  restart keeps the queue.
- Test: scheduler tests with a fake runtime.

## 10. Risks and open decisions

1. ffmpeg is a new host dependency. Decide whether to ship it or require it.
2. Media engines have licences. The package must record the engine and the
   licence in the step record.
3. A long video can exceed memory if the contract carries bytes. The artifact
   store avoids this; keep it.
4. Per-shot fan-out lives in the `media.generate` handler. Package loops now
   use `foreach.apply` and `foreach.generate`; prefer those to more batch modes.
5. **Resolved:** approval identity arrived with sessions and organization
   roles. When this plan was written the host was single-user and loopback-only
   and the actor was a free string.
6. Package duplication between the text and production packages. Resolve with
   package composition, not with a shared C# project.

## 11. What not to do

- Do not restore `StoryForge.ShortDrama` or any of its services.
- Do not add a `jobs` table. A job is a run in the queue.
- Do not put prompts, shot rules or ffmpeg arguments in C#.
- Do not store media bytes in run records or events.
