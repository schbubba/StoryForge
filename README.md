# StoryForge

StoryForge is a local-first story-production application. It turns an episode brief into
a reviewable outline and scene plan, drafts the episode scene by scene, assembles the
result, and records the quality, lineage and revision history of every artifact.

The application is a C#/.NET console host backed by SQLite project storage. Model
inference runs through a separate Python service with provider-neutral contracts, so
the same workflow can use a deterministic mock, Colibri, Anthropic or a hosted
OpenAI-compatible API without changing the story pipeline.

**Status:** M9 (media production) is complete for stills, dialogue, music, effects
and episode assembly; generated video and a real image engine are not built. The
earlier milestone work is complete and unchanged: model and provider management
(M6), packaging and review UI (M7), tools and distribution (milestone #8, closed),
and the later security and runtime configuration milestone (milestone #9, closed; it reused
the M8 label at the time). The Python service can require scoped Bearer API keys
and keeps its runtime configuration in local SQLite with admin endpoints. It owns
every media contract and engine selection, with deterministic fakes for stills,
speech, music, effects and video, and StoryForge stores each returned asset with
provenance. An episode now runs end to end: deterministic shot list, generated
stills, voice-rendered dialogue, planned and rendered music cues, licence-checked
sound effects, and a frame-quantised timeline that the Python service renders and
encodes to MP4 with ffmpeg. Generated video and a real image engine need model
weights and real GPU runs, so both contracts have only deterministic fake engines.

## What it does

- **Brief to episode:** validates a brief, builds the planning prompt, generates an
  outline and scene beats, then drafts and assembles the episode. A plan cut off by
  the model's output limit gets one compact retry before the stage fails.
- **Reviewable stages:** the outline-first workflow supports outline approval,
  deterministic scene planning, per-scene generation and assembly without rewriting
  approved content.
- **Project memory:** per-project SQLite storage holds the series/season/episode
  hierarchy, story bible, locations, canon facts and artifact lineage.
- **Quality checks:** deterministic lint and QA reports, rubric-based model judgment,
  human ratings, calibration, review decisions and continuity checks.
- **Versioning and revisions:** every artifact version is preserved in a graph;
  revision requests create linked versions, and accept, reject and rollback decisions
  are recorded without deleting history.
- **Deterministic comparison:** run-level `compare` reports and artifact `diff` show
  prose or field-level changes with QA and length deltas, without calling a model.
- **Explicit tools:** a small compile-time tool contract stores results with
  provenance and graph links. Project drafts run deterministic character extraction,
  and `tool run` can process any recorded artifact; the media seam has a
  deterministic SVG/WAV placeholder.
- **Media production:** the pipeline's stills, dialogue, music and effects are
  generated only in the Python service, which owns the contracts, engine selection
  and fake engines (the `tool run` media fixture is a local placeholder, not an
  engine);
  StoryForge requests one item at a time and records each returned asset with
  provenance and linked `image`, `audio` or `video` graph nodes; the on-disk
  layout is in the [.NET application README](dotnet/README.md#media-production).
  Shots are planned deterministically, dialogue is cast and rendered line by line
  from a pronunciation lexicon, music is planned per scene and ducked under
  speech, effects are licence-checked and placed, and `episode assemble`
  builds a frame-accurate timeline that Python renders and returns a receipt for.
- **Durable production:** `job` commands checkpoint plan, draft and QA stages, resume
  interrupted work and allow cancellation from another process; `batch` runs a season
  of briefs with bounded concurrency, a durable per-item report, resume and optional
  reproducible QA sampling.
- **Packaging and review:** approved episodes and seasons export to Markdown or
  Fountain with project credits and destination profiles, and a loopback-only `web`
  UI browses versions, QA evidence and approvals without calling a model.
- **Model management:** `start all` and the `colibri/` model directory share one
  `--models-root`; the REST API loads and unloads models where the engine owns them;
  `/v1/providers` reports explicit local, cloud or unknown locality; and the admin
  API enables a provider only after its endpoint passes a connection test.
- **Cost and policy:** pricing is operator-configurable, missing prices stay unknown
  rather than zero, jobs aggregate tokens and cost across stages, and selection can
  rank by balanced, quality, cost or latency measurements with a hard quality floor.
- **Verified optional features:** reasoning content and token log probabilities are
  opt-in, capability-gated and verified per model against a live Colibri engine.

## Architecture

```text
StoryForge.App (CLI / console host)
    ├── StoryForge.Conductor     workflow package discovery and validation
    │       └── StoryForge.Core  workflow contracts
    ├── StoryForge.ShortDrama    episodes, story bible, drafting, QA, media, timelines
    │       └── StoryForge.Core  artifact graph, diff, workflow contracts
    ├── StoryForge.Core          reusable platform primitives
    ├── InferencePlatform.Client transport, SSE, typed contracts, DI
    │       └── HTTP / SSE ──> Python inference service (FastAPI)
    │                              ├── OpenAI-compatible adapter (Colibri, OpenAI, LM Studio, llama.cpp)
    │                              └── Anthropic adapter (Messages API)
    └── SQLite project.db        hierarchy, story bible, canon, artifact graph
```

- `StoryForge.App` is the console host and owns the command line, file layout and
  composition.
- `StoryForge.ShortDrama` owns short-drama rules and depends on `StoryForge.Core`.
- `StoryForge.Core` owns reusable platform primitives, including generic workflow
  step-type contracts, and does not depend on the domain or an engine.
- `StoryForge.Conductor` is the reusable C# conductor: it discovers and validates
  workflow packages and will coordinate their steps with the Python runtime.
- `workflows/` holds portable declarative packages. They describe process and data
  contracts, contain no executable code and are not tied to a provider. See the
  [package specification](docs/design/declarative-workflows.md).
- `InferencePlatform.Contracts` is the provider-neutral interface; the generated Kiota
  client stays behind `InferencePlatform.Client`.
- The Python service owns provider communication, inference execution and media
  generation. It has no story or production state.

Detailed architecture, command reference and storage schemas are in the
[.NET application README](dotnet/README.md). Provider adapters, the wire contract and
the inference API are in the [Python inference service README](docs/inference-service.md).

## Current capabilities

| Area | What is available |
|---|---|
| Drafting | `draft`, offline `validate`, service/model preflight with `doctor`, and `compare` |
| Projects | `project` lifecycle, hierarchy, story bible, locations, canon facts and context assembly |
| Outline-first | `episode outline`, `show`, `approve`, `reject`, `plan`, `generate`, `assemble` |
| QA | `qa report`, `judge`, `rate`, `calibrate`, `review`, `status`, `gate` and `continuity` |
| Versions | `graph` lineage queries, `revision` request/accept/reject/rollback and `diff` |
| Jobs | Durable checkpoints, `job` start/list/status/cancel/resume and per-stage progress |
| Batches | Manifest-driven season production with bounded concurrency, durable reports and resume |
| QA sampling | `first:N`, `quarters` and seeded `rate:R` plans for expensive judge review |
| Media production | `episode shots`, `voice`, `music`, `sfx` and `episode assemble` into an MP4 |
| Packaging | Approved Markdown/Fountain episode and season `export`, credits and named profiles |
| Review UI | Loopback `web` page for artifacts, diffs, QA evidence and approvals |
| Inference | Mock provider, plus Colibri, OpenAI, LM Studio and llama.cpp over the OpenAI-compatible adapter, and Anthropic over its own Messages API adapter, with capability discovery |
| Inference security | Opt-in Bearer keys with scopes, SQLite runtime configuration and admin endpoints |

The CLI reports artifact identity, prompt versions and request provenance for every
stage. Exit codes distinguish usage errors, unusable inputs, service failures and
cancellation; the complete table is in the [.NET application README](dotnet/README.md).

## Getting started

Prerequisites: .NET SDK 8.0.1xx, Python 3.11+ and Git. A GPU, model or inference engine
is not required for the test suites or the mock workflow.

```bash
git clone https://github.com/schbubba/StoryForge.git
cd StoryForge

python -m venv .venv
# Windows (Git Bash):
.venv/Scripts/python -m pip install -e ".[dev]"
# macOS/Linux:
.venv/bin/python -m pip install -e ".[dev]"

dotnet build dotnet/InferencePlatform.sln
```

To run the service without the test tooling, install the hashed runtime lock and
then the package itself without resolving dependencies:
`.venv/Scripts/python -m pip install --require-hashes -r requirements-runtime.txt`
and `.venv/Scripts/python -m pip install -e . --no-deps`. The test command below
needs the `dev` extra instead.

Run both test suites:

```bash
.venv/Scripts/python -m pytest
dotnet test dotnet/InferencePlatform.sln
```

Run the no-GPU drafting walkthrough with the deterministic mock provider:

```bash
# Terminal 1, from the repository root
PYTHONPATH=src .venv/Scripts/python scripts/serve_mock_inference.py --port 8099

# Terminal 2
cd dotnet
STORYFORGE__INFERENCE__BASEADDRESS=http://127.0.0.1:8099 \
  dotnet run --project src/StoryForge.App -- \
  draft --brief src/StoryForge.App/briefs/example.json
```

For project-scoped work, create a project first and add `--project <slug>` to the
draft command. The full project, outline, QA and revision walkthroughs are in the
[.NET application README](dotnet/README.md).

## Repository layout

```text
dotnet/                 C# application, client, contracts and tests
src/inference/          Python inference service
scripts/                OpenAPI export, mock service, engine and CI helpers
tests/                  Python unit, integration and mock tests
docs/                   Detailed milestone and service documentation
openapi.json            Checked-in inference wire contract
.github/workflows/ci.yml Required checks for every pull request
```

## Documentation

- [StorivaraOS target architecture](docs/design/storivaraos-architecture.md)
- [.NET application, CLI and storage](dotnet/README.md)
- [Python inference service](docs/inference-service.md)
- [Integration responsibility model](docs/integration-responsibility-model.md)
- [Provider acceptance requirements](docs/provider-acceptance-requirements.md)
- [M9: media production summary](docs/m9-media-production-summary.md)
- [Tools and distribution summary (milestone #8)](docs/m8-tools-and-distribution-summary.md)
- [Security and runtime configuration summary (milestone #9)](docs/m8-security-and-runtime-configuration-summary.md)
- [M6: model and provider management summary](docs/m6-model-and-provider-management-summary.md)
- [M7: packaging and interface summary](docs/m7-packaging-and-interface-summary.md)
- [M5: jobs and batch production summary](docs/m5-jobs-and-batches-summary.md)
- [M4: versions and revisions summary](docs/m4-versions-and-revisions-summary.md)
- [M3: QA and review summary](docs/m3-qa-and-review-summary.md)
- [OpenAPI contract](openapi.json)
- [CI workflow](.github/workflows/ci.yml)

## Contributing

`main` is protected. Every change lands through a pull request, and these checks must
pass: `Python tests`, `OpenAPI drift` and `C# client`. The same run also executes
`Ruff` (over `src`, `tests` and `scripts`), `Python tests (Windows)` and
`Package build` (which builds the sdist and wheel and installs the wheel into a
clean environment); they are not required checks, but a red one is a regression. The
[CI workflow](.github/workflows/ci.yml)
defines the gates; the detailed branch workflow is in the
[inference service README](docs/inference-service.md#branch-and-pull-request-workflow).

## Known limitations

- The service is intended as an internal sidecar. Authentication is opt-in: set
  `INFERENCE_AUTH_ENABLED=true` and, while the key table is empty, a one-time
  `INFERENCE_AUTH_BOOTSTRAP_TOKEN` (at least 16 characters) to seed the first admin
  key; create further scoped keys through `POST /v1/admin/keys`. `/v1/health` stays
  public; startup refuses a non-loopback bind without authentication, and while
  authentication is off a non-loopback client is refused. There is no rate limiting,
  so keep it behind the .NET application or a trusted network rather than exposing it
  directly. The .NET client sends a configured
  `StoryForge:Inference:BearerToken` on every request. The review UI
  (`StoryForge.App web`) remains a single-user local tool: it does not authenticate
  visitors and refuses to bind beyond loopback. Setup steps are in the
  [inference service README](docs/inference-service.md#database-authentication-and-admin-api).
- Colibri live coverage is limited to the model and hardware documented in
  the [inference service README](docs/inference-service.md#known-limitations).
- Inference-time model loading is off by default (`auto_load_models` in `/v1/admin/config`),
  and the service never downloads weights for a request. Prefetch the Colibri model
  with `scripts/engines.py install colibri --download-models`, or opt in explicitly.
- Jobs and batches are file-backed and single-project. There is no multi-tenant queue,
  remote worker handoff or retry scheduler yet.
- Batch concurrency is capped by the provider's advertised `max_concurrency` only when
  `--provider` is explicit; otherwise the service chooses the provider and the locally
  configured limit is the only cap. Batch resume is manual; batches do not retry in the
  background.
- Sampled QA review runs after the deterministic job completes. A judge failure is
  reported by the batch and leaves the deterministic report and completed draft intact.
- Generated video is not implemented, and there is no image engine either: both
  contracts have deterministic fake engines only. Episode assembly composes stills
  with approximate moves rather than true camera parallax, and music ducking is
  speech-keyed gain automation rather than a mix decision.
- Real Kokoro and ACE-Step runs are unverified. The test suites exercise the
  deterministic fake engines and the media contracts they implement.
