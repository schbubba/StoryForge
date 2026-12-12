# C# inference client

A reusable .NET client for the Python inference service. It is the first component of
the production application, so it is deliberately small and boundary-focused: it owns
transport, typed contracts and streaming, and owns no production state, provider logic
or scheduling.

## Layout

```text
dotnet/
    InferencePlatform.sln
    global.json                      # SDK baseline (8.0.1xx feature band)
    dotnet-tools.json                # pinned Kiota generator (1.39.0)
    src/
        InferencePlatform.Contracts/ # IInferenceServiceClient, records, enums, errors
        InferencePlatform.Client/    # HTTP transport, SSE reader, mapping, DI
        InferencePlatform.Client.Generated/ # Kiota output; never edited by hand
        StoryForge.Conductor/        # workflow package discovery, validation and execution coordination
        StoryForge.Core/             # artifact graph, diff, workflow contracts
        StoryForge.ShortDrama/       # episode brief, prompt builder, drafting, QA, media, timelines
        StoryForge.App/              # console host: draft, episode and media commands, jobs, batches, QA, projects
    tests/
        InferencePlatform.Client.Tests/          # mock HTTP + SSE, no network
        InferencePlatform.Client.StubServerTests/ # real loopback HTTP server
        InferencePlatform.Client.ContractTests/  # pinned to ../../openapi.json
        InferencePlatform.Client.LiveTests/      # opt-in, needs a running service
        StoryForge.Tests/                        # brief, prompt, drafting, config, CLI
```

`InferencePlatform.Contracts` has no dependency on generated code or on HTTP, so future
Managers depend on the interface and records only. Generated models stay inside
`InferencePlatform.Client`.

## Project boundary

`StoryForge.Core` is the reusable platform layer. It owns the artifact lineage graph,
the deterministic artifact diff, artifact type-name validation, shared identifier
and text helpers, and generic workflow step-type contracts. It has no dependency
on short-drama rules.

`StoryForge.Conductor` is the reusable C# conductor. It discovers and validates
workflow packages from a configured directory, and will coordinate their steps
with Python. `StoryForge.App` is the console host and composition root.

`StoryForge.ShortDrama` owns the short-drama domain: episodes, scenes, outlines,
planning, drafting, repair, story bibles, characters, locations, canon, continuity and
QA rules, shots, timelines, voice, music, sound effects, exports, production tools and
the short-drama artifact families and type names.

The dependency direction is:

```text
StoryForge.App        -> StoryForge.Conductor -> StoryForge.Core
StoryForge.App        -> StoryForge.ShortDrama -> StoryForge.Core
StoryForge.App        -> StoryForge.Core
StoryForge.App        -> InferencePlatform.Contracts
StoryForge.ShortDrama -> InferencePlatform.Contracts
```

`StoryForge.Core` does not reference `StoryForge.ShortDrama`. A test enforces this
direction and the ownership of representative platform and domain types.

One classification remains open: the graph's optional `EpisodeId` scope and the
`EpisodeId` field on `ArtifactFamilySummary` name a short-drama concept inside the
platform graph. They stay unchanged for now because renaming them would change the
stored column and public reads. A later platform decision should replace that field
with a generic scope identifier.

## Declarative workflow packages

`StoryForge.Core` defines generic workflow step-type contracts. `StoryForge.Conductor`
discovers and validates portable packages from a configured directory. A package
has a `workflow.yaml` manifest, package-relative model files and no executable
code. Workflow definitions name supported step types; they never name Python
functions, REST paths or providers.

```csharp
var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
var discovery = loader.Discover("workflows");
```

`WorkflowPackageLoader` is in `StoryForge.Conductor.Workflows`; the step-type and
data contracts are in `StoryForge.Core.Workflows`. From the console host:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows workflows
```

The complete format, validation rules and C# to Python boundary are in
[`docs/design/declarative-workflows.md`](../docs/design/declarative-workflows.md).
The target host, API, run, UI and security design is in
[`docs/design/storivaraos-architecture.md`](../docs/design/storivaraos-architecture.md).
`workflows/example-story` is the minimal reference package.
`workflows/short-drama-episode` expresses one short-drama production sequence
with general step types and package-local models. It is an example, not a
migration of the complete short-drama implementation.

The `web` host serves these packages under `/api/workflows` and
`/api/workflow-contracts`. The application contract is
[`openapi.app.json`](../openapi.app.json).

Target framework: `net8.0`. The workspace pins SDK `8.0.100` with `latestFeature`
roll-forward; .NET 10 SDKs can build the solution but are not the baseline.

## Architectural decisions

### Kiota generation is a checked-in build artifact

The client is generated from the committed `openapi.json` with Kiota 1.39.0 and
`Microsoft.Kiota.Bundle` 2.0.0. Both are pinned. The output is committed so a contract
change is reviewable as a diff, and CI regenerates it and fails if the result differs
(including new files). Do not edit `src/InferencePlatform.Client.Generated` by hand.

Regenerate after any contract change:

```bash
cd dotnet
dotnet tool restore
dotnet tool run kiota generate -l CSharp -d ../openapi.json \
  -o src/InferencePlatform.Client.Generated \
  -n InferencePlatform.Generated -c InferenceApiClient \
  --clean-output --ll Warning
```

### Requests come from generated builders; execution does not

URLs, query parameters, headers and request bodies are built by the generated
`RequestInformation` builders, so the wire shape comes from the contract. Execution
uses a small transport rather than Kiota's `SendAsync` adapter because this client
promises timing and termination behaviour the adapter does not express:

- a non-streaming call has one budget covering the body read, while a stream has an
  idle budget between frames; the adapter only knows `HttpClient.Timeout`, which stops
  at the headers once the body is read incrementally;
- iteration ends only after a terminal event, so an idle or truncated stream fails
  instead of looking complete;
- a malformed success body is reported with its status and a bounded excerpt rather
  than a generic deserialisation error.

Neither of the reasons often assumed applies: for a `Stream` response Kiota's adapter
sends with `ResponseHeadersRead` and returns the live stream, and for declared error
statuses it throws the generated `ErrorResponse`, which carries the normalised
envelope. Neither is a reason for this transport.

Execution lives in `InferenceServiceClient`: it materialises the builder's
`RequestInformation` into an `HttpRequestMessage`, always uses `ResponseHeadersRead`,
maps failures itself, and deserialises success bodies with `KiotaJsonSerializer`.
Generated models remain the runtime types for every typed field.

Kiota needs one thing its adapter normally supplies: `RequestInformation` requires
`baseurl` in `PathParameters` before `URI` resolves. The transport injects it per
request.

### Streaming is a dedicated SSE component

`StreamEvent` is published in the OpenAPI document but is only reachable from
`text/event-stream`, and Kiota ignores non-JSON success media types. It therefore never
appears in the generated project, so `SseReader` and `StreamEventParser` implement the
published format directly:

- `event:` / `data:` fields, multi-line data, comment keep-alives, blank-line framing,
  CRLF;
- frame types `metadata`, `delta`, `done`, `error`;
- the payload `type` must agree with the `event:` field;
- unknown frame types, malformed JSON, and error frames without `code`/`message` throw.

Iteration semantics are strict on purpose. `StreamAsync` ends normally only after a
`done` event. A terminal `error` event is yielded and then thrown as
`InferenceStreamException`. A stream that closes without a terminal event throws. A
silent stream is abandoned after `StreamIdleTimeout` and throws. A caller can therefore
never mistake a truncated generation for a completed one.

The hand-written frame mirror is pinned to `openapi.json` by a contract test; if a
future Kiota version starts generating `StreamEvent`, that test fails on purpose.

### Errors and cancellation

- Service failures become `InferenceServiceException` carrying status, `code`,
  `provider_id`, `model_id`, `retryable`, `details`, `Retry-After` and `x-request-id`.
- A non-envelope failure (proxy page, truncated body) keeps the status and a bounded
  512-character `ResponseSnippet`; it is never logged.
- A 200 body that does not match the contract raises the same exception type rather
  than returning a partially-filled result.
- A body larger than `MaxResponseBodyBytes` fails the same way, before it is buffered.
- Cancellation propagates as `OperationCanceledException`.
- Client-side timeouts raise `TimeoutException`.
- There is no automatic retry, provider substitution or degradation. Those are
  production decisions that must be visible to orchestration.

### Timeouts and logging

`InferenceServiceOptions.RequestTimeout` bounds a non-streaming call including body
read. `StreamIdleTimeout` bounds the gap between stream frames, so a long generation is
not cut off by a single wall-clock limit. `HttpClient.Timeout` is disabled in the DI
registration because the client owns both timers.

`MaxResponseBodyBytes` caps every response body the client reads, success or error,
including metrics and the diagnostic body of a failed stream. The body is read as a
bounded stream, so a misconfigured or hostile service fails with
`InferenceServiceException` naming the limit instead of growing the process; an
oversized error body reports the status and the limit, so its service envelope is
not parsed and no error code is attached. The
default is 64 MiB (67108864), enough for a base64 video artifact; raise it when a
longer or larger video is expected, and keep it below the memory the machine can
spare.

A media response must carry `status` and `provenance.execution`. The generated model
defaults both, so an absent field would read as a succeeded local result; the client
checks the received JSON and rejects either omission. An unknown value is rejected by
the enum bridge rather than mapped to a default.

Logging uses counters and identifiers only: request id, provider id, model id, finish
reason, token totals, status codes, latency. Prompts, generated text and error bodies
are never logged.

### Wire-fidelity choices

- The Python schema publishes `format: int64` for byte counts and model sizes. Without
  it Kiota generates `int?`, and a real 30B model (~17 GB) cannot be represented.
- Capability identifiers in reports stay an open `IReadOnlyList<string>`; request-side
  capabilities are a closed enum because the service rejects unknown identifiers.
- Structured output, tool arguments and per-model metadata are exposed as
  `JsonElement`, not dictionaries of strings, so nested objects and arrays survive.
  Kiota represents these as `UntypedNode`/`UntypedArray`; the client converts them
  losslessly.

## Build and test

```bash
cd dotnet
dotnet build InferencePlatform.sln
dotnet test tests/InferencePlatform.Client.Tests
dotnet test tests/InferencePlatform.Client.StubServerTests
dotnet test tests/InferencePlatform.Client.ContractTests
dotnet test tests/StoryForge.Tests
```

None of these suites needs a GPU, a model, Colibri or a running Python
service.

`StubServerTests` starts a real `HttpListener` on a loopback port and answers the
published contract directly. It exercises discovery (health, providers, models,
capabilities), synchronous inference, Server-Sent Events over a chunked socket, and a
`404` error envelope. The streaming test deliberately holds the response open after the
first frames, so a client that buffers the body fails instead of passing.

The contract suite reads the committed `openapi.json` and checks:

- `info.version` matches `InferenceContract.Version`;
- every published path is reachable through a generated request builder;
- every object schema and every field exists in the generated model;
- every enum member matches the published values;
- the hand-written `StreamEvent` mirror covers the published schema, and confirms Kiota
  did not generate it.

CI runs all four offline suites; only the live suite needs `INFERENCE_SERVICE_URL`.

## Drafting pipeline

`StoryForge.App` is a thin console host for the first application use case: turn an
episode brief into an outline and scene beats, then draft the episode from them,
streamed from the inference service. `StoryForge.ShortDrama` holds the brief, the
prompt builders, the planning and drafting services, the lint and the record shape;
the host writes each run to disk. Flat drafts remain supported, while
`--project` links a run to a project and optional episode in its SQLite database.

```bash
cd dotnet

# Terminal 1: the deterministic mock provider (no GPU, no model).
PYTHONPATH=../src ../.venv/Scripts/python ../scripts/serve_mock_inference.py --port 8099

The mock harness always serves without authentication: it has no API-key store, so it
states `auth_enabled=False` instead of inheriting `INFERENCE_AUTH_ENABLED=true`, and
says so at startup when the shell sets it. Leave `StoryForge:Inference:BearerToken`
unset against it.

# Terminal 2
STORYFORGE__INFERENCE__BASEADDRESS=http://127.0.0.1:8099 \
  dotnet run --project src/StoryForge.App -- draft --brief src/StoryForge.App/briefs/example.json
# --drafts <dir> writes records somewhere other than ./drafts
# --provider <id> and --model <id> pin the service selection for one run

# Project-scoped draft: resolves the project and optional episode, then writes
# under projects/demo/drafts/.
dotnet run --project src/StoryForge.App -- draft --brief src/StoryForge.App/briefs/example.json \
  --project demo --episode episode-1

# Validate a brief offline: every bad field by path, plus planning-prompt size.
dotnet run --project src/StoryForge.App -- validate --brief src/StoryForge.App/briefs/example.json

# Validate a stored project offline: schema, hierarchy, story bible and canon.
dotnet run --project src/StoryForge.App -- validate --project demo

# Validate project and episode selection without writing or calling the service.
dotnet run --project src/StoryForge.App -- validate --brief src/StoryForge.App/briefs/example.json \
  --project demo --episode episode-1

# Check the service, its models and whether the brief's budget fits any model.
STORYFORGE__INFERENCE__BASEADDRESS=http://127.0.0.1:8099 \
  dotnet run --project src/StoryForge.App -- doctor --brief src/StoryForge.App/briefs/example.json
# Restrict the check with --provider <id> / --model <id>; add --smoke for a live call

# One row per stored draft: length, lint, rating, finish reason, tokens, budget, model,
# engine provenance and speed.
dotnet run --project src/StoryForge.App -- compare

# Score an existing record; the id is the compare row's id.
dotnet run --project src/StoryForge.App -- rate --id 20261206T093000Z-req9 \
  --score 4 --notes "Tight middle, weak ending."

# Project lifecycle: a per-project SQLite database.
dotnet run --project src/StoryForge.App -- project create --id demo --title "Demo"
dotnet run --project src/StoryForge.App -- project open --id demo
dotnet run --project src/StoryForge.App -- project list
dotnet run --project src/StoryForge.App -- project show --id demo

# Add hierarchy nodes and inspect the resulting tree.
dotnet run --project src/StoryForge.App -- project series create \
  --project demo --id series-one --title "Series One"
dotnet run --project src/StoryForge.App -- project series create \
  --project demo --id series-two --title "Series Two"
dotnet run --project src/StoryForge.App -- project season create \
  --project demo --series series-one --id season-one --title "Season One"
dotnet run --project src/StoryForge.App -- project episode create \
  --project demo --series series-one --season season-one \
  --id episode-one --title "Episode One"
dotnet run --project src/StoryForge.App -- project series move \
  --project demo --id series-one --after series-two
dotnet run --project src/StoryForge.App -- project tree --project demo

# Read the persisted artifact graph directly; no draft-record scan.
dotnet run --project src/StoryForge.App -- graph --project demo
dotnet run --project src/StoryForge.App -- graph --project demo \
  --artifact episode-one:episodeDraft
dotnet run --project src/StoryForge.App -- graph --project demo \
  --artifact episode-one:episodeDraft --version 2 --inputs
dotnet run --project src/StoryForge.App -- graph --project demo \
  --artifact episode-one:episodeDraft --trace

# Durable job: start prints the id before work, then status/resume/cancel use it.
dotnet run --project src/StoryForge.App -- job start --project demo \
  --episode episode-one --brief briefs/episode-one.json
dotnet run --project src/StoryForge.App -- job list --project demo
dotnet run --project src/StoryForge.App -- job status --project demo --id <job-id>
dotnet run --project src/StoryForge.App -- job cancel --project demo --id <job-id>
dotnet run --project src/StoryForge.App -- job resume --project demo --id <job-id>

# Batch a season with two concurrent jobs and sample the first episode for judge review.
dotnet run --project src/StoryForge.App -- batch start --project demo \
  --manifest batch.json --concurrency 2 --qa-sample first:1

# Resume the batch's failed or interrupted items from its saved report.
dotnet run --project src/StoryForge.App -- batch resume --project demo --id <batch-id>

# Validate existing draft records without importing them.
dotnet run --project src/StoryForge.App -- project import --id demo --drafts drafts --dry-run

# Repair legacy records and graph/record identity gaps.
dotnet run --project src/StoryForge.App -- project graph backfill --project demo --dry-run
dotnet run --project src/StoryForge.App -- project graph backfill --project demo

# Add characters to the story bible and inspect them.
dotnet run --project src/StoryForge.App -- project character create --project demo \
    --id mara --name "Mara Vance" --appearance "Tall, tired eyes." \
    --motivation "Find the caller" --knowledge "The routing table"
dotnet run --project src/StoryForge.App -- project character list --project demo
dotnet run --project src/StoryForge.App -- project character show --project demo --id mara
dotnet run --project src/StoryForge.App -- project character show --project demo \
    --id mara --episode episode-1 --scene 2
dotnet run --project src/StoryForge.App -- project character update --project demo \
    --id mara --voice "Low and measured."

# Add locations to the story bible, record a change and inspect them.
dotnet run --project src/StoryForge.App -- project location create --project demo \
    --id mill --name "The Mill" --description "A stone mill on the river." \
    --prop Rope --prop Lantern --condition "Flooded cellar" --character mara
dotnet run --project src/StoryForge.App -- project location change --project demo \
    --id mill --summary "The east window was broken" --episode episode-1
dotnet run --project src/StoryForge.App -- project location list --project demo
dotnet run --project src/StoryForge.App -- project location show --project demo --id mill

# Record canon facts, approve them and inspect the register.
dotnet run --project src/StoryForge.App -- project canon propose --project demo \
    --id mara-night-desk --statement "Mara worked eleven years on the night desk." \
    --subject "Mara Vance" --source "episode-1:draft@2"
dotnet run --project src/StoryForge.App -- project canon approve --project demo \
    --id mara-night-desk --note "Matches the outline."
dotnet run --project src/StoryForge.App -- project canon list --project demo

# Assemble an episode's context and show why each item was included.
# Save a brief first, for example:
#   {"title":"Episode One","premise":"Mara waits.","cast":[{"name":"Mara Vance"}]}
dotnet run --project src/StoryForge.App -- project context --project demo \
    --episode episode-one --brief briefs/episode-one.json --max-characters 6000

# Deleting a character also unlinks it from every location.
dotnet run --project src/StoryForge.App -- project character delete --project demo --id mara
```

When lint fails with errors from `banned_term`, `required_mention` or
`too_many_scenes`, `draft` makes exactly one repair request with every error
finding, including a length error when present. If that repair still has a length
error, it expands the repaired draft up to twice. Length-only failures, and length
plus non-typed errors such as a missing cast member or a truncated ending, expand
directly. Candidates are ranked by lint result first: a longer draft never
replaces a passing one, and an expansion that introduces a new error or a
truncated ending is rejected. A second failure is recorded rather than retried
indefinitely. If the repair request itself fails, the initial draft is kept and
the failure is recorded with its reason. For a brief with typed constraints or a
length target the first attempt is buffered so stdout and `draft.md` contain only
the final attempt; briefs with neither keep the normal live stream.

For `draft`, only the episode text goes to stdout; `validate`, `doctor` and `compare`
write their reports there instead. Provenance (`request`, `provider`, `model`, `finish`, `tokens`),
lint findings and logs go to stderr, and no prompt or generated text is logged. Exit
codes: `0` success, `1` the draft stream ended without a completion, `2` usage, `3`
unusable brief, record or configuration, `4` inference service failure, `5` doctor found
problems, `130` cancelled with Ctrl+C. `validate` returns `3` for field or prompt-limit
errors. Lint errors do not change the draft exit code:
the draft and its record are still saved, and the findings say why it is weak.

### Projects

`project` manages the per-project SQLite database. It stores project identity,
the optional series/season/episode hierarchy with stable sibling positions, and
the artifact lineage graph. Project-scoped draft records live under the project
directory.

```text
projects/demo/
    project.db
    drafts/
```

`project.db` uses `PRAGMA user_version = 8`; there is no migration-history table yet.
Schema v3 adds optional `series`, `seasons` and `episodes` tables with a 1-based
contiguous `position` within each sibling scope to the original `projects` table.
Schema v4 adds `artifact_nodes` and `artifact_edges`: one row per immutable artifact
version and one row per child-to-parent input edge. Schema v5 adds the story bible:
`story_bible_meta`, `characters`, `character_relationships` and `character_states`.
Schema v6 adds `locations` and `location_changes`; a location's props, conditions and
character ids are JSON lists on its row, and its change history is ordered rows.
Schema v7 adds `canon_facts`: one ordered row per fact with its statement, subject,
source, approval state, decision time, optional note and supersede link.
Schema v8 adds `episode_id` to `location_changes`, so a change records which
episode it belongs to; entries written before the column existed have no
provenance and read as prior history.
Characters, relationships and states carry a 1-based `position`, so the order a story
bible was saved with is the order it is read back in; locations, their changes and
canon facts carry a `position` the same way. The story-bible content schema
is versioned separately; this build reads version 1.
Hierarchy ids are lowercase slugs unique within the project; each project database
is its own boundary, so the hierarchy tables have no project id.
Seasons belong to a series; episodes may attach directly to the project, to a series,
or to a season, and an episode with a season must also name its series. Series
positions are scoped to the project, season positions to their series, and episode
positions to their season, series or the project when no parent is set.
Titles are trimmed, non-empty and at most 200 characters. A v1 database is migrated
through v2, v3, v4, v5, v6 and v7 to v8 when opened for writing; a v2 database migrates
through v3 to v8. v2 positions are assigned from the existing `created_at, id` order.
Read-only opens of v1 report identity only and refuse hierarchy reads; a read-only v2
open derives positions in memory without migrating, a read-only v3 open has no
artifact graph tables, a read-only v4 open has no story-bible tables, a read-only
v5 open has no location tables, a read-only v6 open has no canon facts, and a
read-only v7 open refuses story-bible reads until the project is migrated.
Commands accept `--projects <dir>`; the default is `projects`
(`StoryForge:Projects:Directory`). Project ids are lowercase slugs. Creation stages a
temporary directory and renames it into place, so a failed create leaves no
half-project. `project open` rejects a missing project, a database with no `projects`
table, or a schema newer than this build. `project show` is an alias for `project
open`. `project list` scans immediate project directories, ignores directories
without a `project.db`, and reports any unreadable project database as an error rather
than silently hiding it.

`draft --project <slug>` writes records under `projects/<id>/drafts/` and records
the project and optional episode ids. `validate --brief <path> --project <slug>`
checks the same project and episode selection read-only, while `validate --project
<slug>` without a brief validates the stored project itself. `--project` and
`--drafts` are mutually exclusive; `--episode` requires `--project`.

`project series create`, `project season create` and `project episode create` append
nodes to the v3 hierarchy. Seasons require a series; episodes may be project-level,
series-level or season-level. `project series move`, `project season move` and
`project episode move` reorder nodes within their sibling scope using `--before` or
`--after`; cross-parent moves are rejected. `project tree` reads the hierarchy
without writing, orders each group by `position, id`, and prints derived `#N`
numbers. Positions and display numbers are stable until a move or new append.

`graph --project <slug>` reads the persisted graph directly, without scanning draft
records. It opens the project read-only once and lists every artifact family with its
head and version count. Adding `--artifact <artifact-id>` lists every stored version
and the head; `--version <n>` prints one node, `--inputs` prints that node's direct
input edges, and `--trace` prints the lineage for that version, or the head when no
version is given, followed by the stored input edges. A draft trace includes its
outline and `scene-N` versions, so
`graph --project demo --artifact episode-one:episodeDraft --trace` prints the full
`brief -> outline -> scenes -> draft` path. `--projects <dir>` selects the workspace.

Draft graph writes compare a canonical graph revision inside an immediate SQLite
write transaction. If another writer committed first, the stale write is rejected
before any rows change; the recorder reloads the graph, re-plans versions, and
retries up to three times. A terminal conflict is reported like any other storage
error and the already-written record remains readable without an artifact identity.

`project graph backfill --project <slug>` scans the project's draft records and
repairs two cases. A record with no identity gets a new artifact node with its
content hash, previous family head as an input edge, and any recorded parent edge,
then the identity is attached to `record.json`. A graph node that names a record
whose identity attach never completed is adopted instead, so a crash between the
graph commit and the record write does not create a duplicate version. A manifest
record whose outline, scenes or brief cannot be read still gets a draft-only node, so
the draft is never dropped. The full build runs on a copy of the graph, so a failure
partway through cannot save partial brief, outline or scene nodes. The graph is
committed before identities are attached; if an attach still fails, rerunning the
command reconciles the node. `--dry-run` opens the project read-only and reports the
same work without writing. Records whose identity has no matching graph node, or
whose scope is inconsistent, are reported and skipped. If a graph commit succeeds
but an identity attach then fails, the node remains and the next run adopts it; the
command reports it as unlinked. The command exits 3 when anything was skipped or
unlinked.

The story bible lives in the same project database. `StoryBible` contains validated
`Character` entities addressed by stable slug id. A character keeps permanent traits
(appearance, voice, personality, background, motivations, knowledge and
relationships); clothing, injuries and temporary knowledge live in separate
`CharacterState` rows scoped to an episode and optional scene. A `Location` keeps a
name, description, layout, atmosphere, props and conditions, the characters tied to
it and an append-only change history. Character and location ids and names must be
unique in the bible, names compare case-insensitively, relationships must point at
another character, every character a location names must exist, and permanent text or
list fields are length-bounded. Removing a character also unlinks it from every
location. A `CanonFact` keeps a statement, its subject, the artifact or run it came
from, an approval state and an optional supersede link; a proposed fact is not canon
until it is approved, and supersede links must name an existing fact and stay
acyclic. An approved fact that supersedes another marks the earlier fact superseded
in reads without rewriting its stored status. The source is a free-text label for
the artifact, version or run that produced the fact.
`SqliteProjectStore.SaveStoryBibleAsync` replaces the bible in one
transaction; `LoadStoryBibleAsync` reads it without migrating, and
`LoadStoryBibleForWritingAsync` migrates an older project before returning it.

`project character create`, `list`, `show`, `update` and `delete` manage those
characters. `create` appends in story order and `update` replaces the same position,
keeping the id, creation time, relationships and temporary state; `list` prints one
row per character with relationship and state counts; `show` prints one character,
its lists and its relationship and state rows; `delete` removes the character and
every relationship that names it, so the remaining bible stays valid. Every option is
trimmed and validated by the same `Character` rules the database enforces. An
omitted option leaves the stored value alone, an empty text value or an all-blank
repeatable option clears it, and repeating `--motivation` or `--knowledge` replaces
the whole list. `--name` is required by the model and cannot be cleared. A character
id or name already in the bible, or a missing character, exits 3.

`project character relate` sets a relationship by `--target` and `--kind`, updating
the description when that pair already exists instead of adding a duplicate; an
omitted `--description` keeps the stored description and an empty one clears it.
`unrelate` removes that pair. Kinds are compared ignoring case: relating a pair that
already exists as `Former Partner` from `former partner` updates it and keeps the
first-written spelling, and a bible holding both spellings is rejected on load.
`project character state set` writes the whole state for one `--episode` and
optional `--scene` (no scene means the whole episode), keeping the lists whose
options were omitted, and `state clear` removes that state. Clothing, injuries and
temporary knowledge are authored with `--clothing`, `--injury` and `--learned`,
which repeat and follow the same empty-value rule. Stored states stay independent,
so `show --episode <slug> [--scene <n>]` prints the state in effect there and its
`origin`: `exact`, `inherited from scene N` (the nearest lower scene state) or
`whole episode`, without rewriting any stored row.

`project location create`, `list`, `show`, `update` and `delete` manage persistent
places. `create` appends in story order and `update` replaces the same position,
keeping the id, creation time and change history; `list` prints one row per location
with prop, condition, character and change counts; `show` prints one location with
its details, lists and history. Description, layout and atmosphere are authored with
`--description`, `--layout` and `--atmosphere`, and props, conditions and tied
characters with repeatable `--prop`, `--condition` and `--character` options. Every
option follows the same omitted/empty rule as `project character`, and naming a
character that is not in the bible exits 3. Props and conditions are free-text
labels owned by the location, so only character references can be missing and are
validated. `project location change --summary`
appends one entry with the current time, so a story event changes the record without
rewriting the original description. `--episode` records which episode the change
belongs to; it must be in the project hierarchy. Episode context only treats a
change as prior history when it was recorded for the same or an earlier episode, so
a later episode's change never reaches an earlier episode's prompt. Entries written
before `--episode` existed have no provenance and are treated as prior history.
`show` prints the episode each history entry was recorded for, and `validate`
reports an entry whose episode is not in the project hierarchy.

`project canon propose`, `list`, `show`, `approve` and `reject` manage canon facts.
`propose` stores the statement, subject and source as a proposal and may link the
fact it supersedes with `--supersedes`; `list` prints one row per fact with its
status, subject, supersede link and the approved fact that supersedes it; `show`
prints one fact with its provenance, decision time and note. `approve` and `reject`
record the decision time and an optional `--note` and are the only way a fact becomes
authoritative or closed. A fact that was already decided, an unknown fact, a
decision time before the fact or a supersede link to a missing fact exits 3;
proposed and rejected facts are never treated as canon.

`project context` assembles the story-bible context for one episode. The brief cast
names required characters; their relationships and episode states add supporting
characters, and locations tied to any selected character are included. An approved,
unsuperseded canon fact is required when its subject matches a required character, supporting when
it matches a selected character or location or was recorded from the episode. Location
change history is carried as prior events, and the brief's prose and typed constraints
(banned terms, required mentions and the scene limit) are required. Every included
item records a reason, printed before the prompt-ready text. Required context still in
effect is rendered first; approved canon superseded by a newer fact is listed under
`omitted` instead. Optional context is then added in a fixed order (selected
locations, supporting characters, supporting canon, prior events) and each item is
dropped, with a reason, as soon as the rendered text would exceed `--max-characters`
(default 6000). If the required characters, canon and constraints alone exceed the
budget, the command exits 3 with the required size instead of truncating. A brief cast
name that is not in the story bible is reported under `unresolved` and exits 3.
`draft` with both `--project` and `--episode` assembles this same context and sends
it in the planning, drafting and repair prompts. Prompt versions `episode-v5` and
`episode-repair-v3` identify that template. A flat draft, or a project draft without
an episode, still sends the brief (and plan) only. Context-bearing prompts allow up
to 24000 characters so the context, plan and any previous draft fit together;
flat prompts retain the 12000-character limit. An oversized prompt is rejected
rather than truncated.

`project import --dry-run` reads existing `drafts/*/record.json` files, checks their
record schema versions, ids, text paths and text, and reports what a future import
would accept, skip or conflict on. It opens the project read-only and writes nothing.
`--dry-run` is required; actual import is not implemented yet. A clean scan exits 0;
any skipped or conflicting record exits 3 after the complete report.

The brief is a JSON object:

```json
{
  "title": "The Quiet Part",
  "premise": "A night-shift dispatcher takes a call from a voice she has not heard in eleven years.",
  "tone": "Grounded, wry, quietly tense.",
  "targetMinutes": 8,
  "cast": [
    { "name": "Mara Vance", "role": "Dispatcher", "description": "Patient with strangers." },
    { "name": "Ellis" }
  ],
  "constraints": ["No supernatural explanation."],
  "bannedTerms": ["ghost"],
  "requiredMentions": ["switchboard"],
  "maxScenes": 8
}
```

`title` and `premise` are required. `tone` is at most 500 characters and is trimmed;
`targetMinutes` and `targetWords` must be positive when given, and either, both or
neither may be set; `targetMinutes` is at most 1,440 (one day) and `targetWords` at
most 201,600 (that day at 140 words per minute), so no accepted length can overflow
the converted word target. Up to 50 constraints of 200 characters each are accepted.
`cast`
accepts up to 24 members in billing order: `name` is required (1–100 characters), and
`role` (100) and `description` (500) are optional. A brief whose assembled prompt would
exceed 12,000 characters is rejected rather than truncated. A repair prompt that
would exceed the ceiling first abbreviates the generated plan; the previous draft
and findings are never truncated.

Typed constraints sit alongside the prose ones. `bannedTerms` and
`requiredMentions` accept up to 50 entries each of 1–100 characters; they are
trimmed, internal whitespace is collapsed, duplicates are dropped
case-insensitively, and the same term cannot be both banned and required.
`maxScenes` (1–200) counts scene breaks, which are lines containing only `***`;
when it is set, the prompt tells the model to separate scenes that way. These
are checkable, so lint enforces them. Prose `constraints` stay prose: whether a
draft honours "no supernatural explanation" remains a judgement call for the
model judge rather than a string check.

Before drafting, `draft` sends one planning request and expects a JSON object with
an `outline` and a `scenes` array of scene beats. A beat names the scene's
objective, who is present and the key action or turn; it is not full prose. The
plan must have at least one scene and must not exceed `maxScenes`; a truncated,
malformed or empty plan, or one that did not finish normally, fails before the
draft stage starts. The planning request uses the draft's token budget plus an
outline allowance. The same plan is supplied to the drafting prompt (and to a
repair prompt) and written unchanged as `outline.md` and `scene-NN.md`; the draft
stage expands the beats into the episode prose. The plan stage is written before
drafting starts, so a failed or cancelled draft leaves the plan intact.

### Outline-first workflow

`episode` adds a reviewable outline stage beside the one-shot `draft` command.
It is intentionally separate: the existing `draft` behavior is unchanged.

```text
StoryForge.App episode outline --brief <path> [--project <slug> [--episode <slug>]]
StoryForge.App episode show --id <outline-id> [--drafts <dir>]
StoryForge.App episode approve --id <outline-id> [--approver <name>] [--notes <text>]
StoryForge.App episode reject --id <outline-id> [--approver <name>] [--notes <text>]
StoryForge.App episode plan --id <outline-id> [--drafts <dir>]
StoryForge.App episode generate --id <outline-id> [--scene <scene-id>]
StoryForge.App episode assemble --id <outline-id> [--drafts <dir>]
```

`outline` writes `outline.json` and `outline.md` under a new draft directory. The
JSON records the act/scene structure, stable scene ids, character and location
ids, continuity constraints, the review state and the outline prompt version and
hash. When `--project` and `--episode` are supplied, the story-bible ids are
listed in the prompt and every reference is checked before the outline is saved;
a scene that names an unknown id is rejected with its scene id.

`approve` and `reject` record the approver, time and optional notes without
rewriting the outline content. A rejected outline cannot be approved; generate a
new outline to get a new directory. `plan` refuses a draft or rejected outline
with exit code 3. Once approved, it derives `scene-plan.json` and `scene-plan.md`
from the outline and writes them without touching the approved outline. Scene
plans preserve outline order and ids, add per-scene word targets when the brief
has a length target, and reject unknown character or location ids with the scene
id. The scene-plan stage records its own deterministic prompt/renderer version
and hash.

`generate` writes each scene as `scene-<scene-id>.md` plus
`scene-<scene-id>.json`, carrying that scene's own prompt version, prompt hash
and request provenance. Each prompt receives the scene objective, beats, props,
continuity and only the context for that scene plus required canon. Scenes are
generated in plan order; completed scenes are skipped on a later run, and
`--scene` regenerates one scene without rerunning the others. A failed scene
leaves every earlier scene on disk and blocks assembly. `assemble` refuses a
missing, empty or truncated scene, joins the generated scenes in plan order into
`draft.md`, and records deterministic findings with the scene id they came from
in `assembly.json`. Assembly never rewrites prose. Every stage artifact records
its prompt version and hash, and an artifact naming a prompt version this build
does not know is reported instead of guessed.

### QA reports

`qa` produces independent, append-only quality reports for a saved artifact.

```text
StoryForge.App qa report --id <outline-or-record-id> [--scene <scene-id>]
StoryForge.App qa list --id <outline-or-record-id>
```

`qa report` runs deterministic checks over the exact saved text and writes a JSON
report under `qa/` beside the episode or legacy draft record. It works on a
complete episode (`draft.md` / `assembly.json`) or, with `--scene`, on one
generated scene, which is checked against its own planned word target without
requiring the episode's whole cast to appear. Reports record the artifact type,
the artifact version or content hash, word count, target, findings and whether
the deterministic checks passed. Report ids are unique and files are created
exclusively, so running QA again adds a report instead of overwriting the
previous one. `qa list` prints the durable reports already stored for that
artifact. Deterministic findings never carry a model score. `qa judge` adds the model
judgment:

```text
StoryForge.App qa judge --id <outline-or-record-id> [--scene <scene-id>]
    [--provider <id>] [--model <id>]
```

`qa judge` evaluates the same exact artifact text against the fixed rubric
(`coherence`, `characterConsistency`, `dialogue`, `pacing`, `briefAdherence`),
with a 1–5 score and evidence for each dimension. The response must be a
single JSON object with all five dimensions; malformed, incomplete or
out-of-range output is rejected and no report is written. A successful judgment
is stored in a new report alongside the deterministic findings, with the
provider, model, request id, prompt version and hash, token usage, and the time
of judgment. The judge only scores: it cannot approve, reject or rewrite the
artifact. The deterministic report written by `qa report` is never updated.

`qa rate` records a human score for either workflow and binds it to the exact
artifact content hash:

```text
StoryForge.App qa rate --id <outline-or-record-id> --score <1-5>
    [--notes <text>] [--scene <scene-id>]
```

Ratings are stored append-only under `qa/ratings/`, so an edited artifact gets a
new hash and does not inherit the old score. The legacy `rate` command still
writes its rating into `record.json` for old drafts.

Calibration compares the latest judge report with the human rating for the same
content hash. `qa calibrate` prints the sample count, mean judge and human
scores, signed bias, mean absolute difference, a 95% interval for the bias, and
Pearson correlation. It also prints each rubric dimension against the overall
human score, labelled `human-overall` and `bias-vs-overall-human`: only one
overall human rating is recorded, so a dimension row is a judge-dimension
versus overall-human comparison, not a measurement against a per-dimension
human score. `--min-samples` defaults to 10; `meets-minimum=false` means the
sample is not strong enough to justify routing or approval on the judge alone.
A report whose text no longer matches its hash is skipped, and multiple
judgments of one artifact hash count once per judge configuration. Output is
split by provider, model and prompt version, so changing any of them never
silently pools incompatible samples. `CanInfluenceRouting` and
`CanInfluenceApproval` remain false until the minimum sample count is met.

### Human review

```text
StoryForge.App qa review --id <episode-or-record-id>
    --decision <approve|reject|revision> --reviewer <name>
    [--notes <text>] [--scene <scene-id>]
StoryForge.App qa status --id <episode-or-record-id> [--scene <scene-id>]
StoryForge.App qa gate --id <episode-or-record-id> [--scene <scene-id>]
```

Reviews are append-only and bound to the exact artifact hash. With an outline
id the reviewed artifact is the assembled episode draft, matching `qa report`;
add `--scene` to review one generated scene. `episode approve` remains the
separate gate for the outline itself, before a scene plan can be generated.
`approve` accepts an artifact, while `reject` and `revision` require notes.
Both record a revision request; the decision keeps them distinguishable. The
newest decision for the hash is effective. `qa status` prints `pending`,
`approved`, `rejected`, `revision-requested`, or `stale` once the artifact has
changed, with the earlier decision as `previous`. `qa gate` is the primitive
export and publishing must use: it exits `0` only when the current content hash
is approved and exits `3` otherwise. Regenerating or editing an artifact
therefore makes an old approval stale instead of silently inheriting it.

### Continuity

```text
StoryForge.App qa continuity --project <slug> --id <episode-or-record-id>
    [--scene <scene-id>] [--ai] [--provider <id>] [--model <id>]
```

Without `--ai`, continuity is deterministic. It checks the planned character,
location and prop references against the story bible, flags brief cast members
not established there, checks permanent and scene knowledge against negations
or newly invented knowledge, and compares simple approved canon statements
(`subject is/has/knows ...`) with the artifact text. Findings are printed as
`hard` or `possible`; a hard canon finding includes the approved fact id and the
scene id. These checks never write to the story bible or change a fact's status.

With `--ai`, the same approved canon and scene context are sent to a separate
continuity judge. The judge returns strict JSON findings with evidence and may
only cite approved facts. Proposed facts are not authoritative, a hard canon
contradiction without an approved fact id is rejected, evidence must be an exact
quote from the artifact, and no finding is promoted to canon. `--project` is
required: continuity without a project story bible is an error, not a silent
empty check.

### Tools

```text
StoryForge.App tool list
StoryForge.App tool run --project <slug> --artifact <artifact-id> --version <n>
    [--tool <id>] [--projects <dir>]
```

Tools are an explicit, compile-time set in `StoryForge.ShortDrama/Tools`; there is no
plugin discovery or loading from disk. `tool list` prints each tool's id, version
and declared capabilities. `tool run` reads one exact graph artifact, runs the
selected tool, writes a JSON result under the project's `tools/` directory and
records a `toolResult` graph node linked to the input version. The result includes
the tool id/version, start and completion times, input artifact hashes and any
parameters. A failing tool still writes a `failed` result and does not change the
input artifact.

`character-extraction` is deterministic and reads the project story bible. It
finds canon character names in the text, counts mentions and keeps short evidence
spans. Project-scoped `draft` runs it automatically after recording the draft; the
tool result is additional lineage and never rewrites the draft. Flat drafts and
existing artifacts can be processed explicitly with `tool run`.

`media-generation` is a fake provider used to prove the media seam, not a live
image, voice or video engine. It writes a deterministic SVG still and a one-second
WAV tone under `media/`, with `media` graph nodes linked to the input scene and the
`toolResult`. Select it explicitly with `--tool media-generation`; no media tool
runs as part of the text pipeline.

### Media production

Media work is split: StoryForge decides what to produce and where it sits, and the
Python service produces every pixel and sample. No image, speech, music, effect or
video engine runs in this process; the `media-generation` tool above is a
placeholder fixture, not an engine.

```text
StoryForge.App episode shots plan --project <slug> --outline <outline-id>
StoryForge.App episode shots generate --project <slug> --outline <outline-id>
    (--shot <shot-id> | --all)
StoryForge.App episode shots style --project <slug>
    [--style <text>] [--palette <text>] [--era <text>] [--aspect <text>]
    [--reference <path>]
StoryForge.App voice cast set --project <slug> --character <id> --engine <id>
    --voice <id> [--rate <n>] [--pitch <n>] [--loudness <n>]
StoryForge.App voice cast show --project <slug>
StoryForge.App voice lexicon set --project <slug> --term <text> --replacement <text>
StoryForge.App voice lexicon show --project <slug>
StoryForge.App voice render --project <slug> --outline <id> (--line <id> | --all)
StoryForge.App music plan|cues --project <slug> --outline <id>
StoryForge.App music render --project <slug> --outline <id>
    (--cue <cue-id> | --all) [--engine <id>]
StoryForge.App sfx add --project <slug> --id <effect> --source <text>
    --licence <text> --path <relative>
StoryForge.App sfx list|validate --project <slug> [--profile personal|commercial]
StoryForge.App sfx credits --project <slug> --outline <id>
StoryForge.App sfx plan --project <slug> --outline <id>
StoryForge.App sfx render --project <slug> --outline <id>
    (--cue <cue-id> | --all) [--profile personal|commercial]
    [--generate-missing <engine>] [--episode <slug>]
StoryForge.App episode assemble --id <outline-id> --project <slug> --out <file.mp4>
    [--fps <n>] [--loudness <lufs>]
```

Every project keeps media output under its project directory:

```text
projects/<id>/
    drafts/<outline-id>/shots.json       # with shots.md, beside scene-plan.json
    style-bible.json                     # shot style bible
    media/<media-id>/asset.<ext>         # one returned file, append-only
    media/<media-id>/manifest.json       # media type, bytes, duration, dimensions
    media/results/<result-id>.json       # one invocation record per request
    voice/manifest.json                  # rendered lines; reusable cache
    music/<outline-id>/cue-sheet.json    # planned cues; cue-sheet.md beside it
    music/<outline-id>/cues.json         # rendered cues
    sfx/manifest.json                    # curated effects, licences, paths
    sfx/library/                         # effect files the manifest names
    sfx/<outline-id>/placements.json     # with placements.md and results.json
    assembly/<outline-id>/timeline.json  # with timeline.md and timeline.hash
    voices.json, lexicon.json            # casting and pronunciation
```

`episode shots plan` turns the approved scene plan into a deterministic shot list
and `episode shots generate` renders one still for the named shot or every shot.
`episode shots style` writes a style bible instead, and prints the stored one when
called with no fields.

A shot records the style-bible reference image of each character it names in
`shots.json` and `shots.md`, and its prompt names the reference by description.
The media contract has no image input, so no still engine receives the file:
no `reference_*` parameter is sent. `episode shots plan` prints `references=` with
the count when shots name a reference, and a `referencesNote=` line that says no
engine reads them.

`voice` casts a project's characters, keeps a pronunciation lexicon, and renders
dialogue line by line. `voice cast set --project <id> --character <id> --engine
kokoro --voice af_heart` records one engine and voice per character, and `voice
lexicon set --project <id> --term <text> --replacement <text>` records
pronunciation replacements. `voice render --project
<id> --outline <id> --all` (or `--line <line-id>`) extracts `character: line`
dialogue from the generated scenes, applies the lexicon, resolves exactly one cast
voice per character, and sends each line to the Python service. The returned WAV is
stored as a media asset, linked to its scene, and recorded in the voice manifest;
identical text with identical voice settings and lexicon is reused from that
manifest without a second request. An uncast character or an unknown speaker is
reported with its line id and does not stop the other lines. Speech synthesis,
pitch and loudness normalization run only in Python; install the optional `kokoro`
and `soundfile` packages there for the real engine, otherwise use `--engine
fake-speech` explicitly.

`music plan` writes a deterministic cue sheet and `music render` stores one result
per cue. `sfx` stores licensed effects, plans placements per scene and renders
them, refusing a placement that the selected licence profile does not allow.
`--profile commercial` accepts only these exact licence names: CC0, public domain
or unlicense; CC BY or CC BY-SA with version 1.0, 2.0, 2.5, 3.0 or 4.0; `commercial`
or `royalty-free`. Case, spaces and hyphens do not matter, but long forms such as
`Creative Commons Attribution 4.0` are not aliases. Any other licence, including
`All rights reserved` or a typo, is refused and named.

`sfx credits` and the file `sfx render` writes come from the stored result rows, so
an effect generated by `--generate-missing` is credited with the licence and
attribution the service reported, even though the manifest does not list it. Both
use the attribution recorded at render time, so a later manifest change shows up
after the next `sfx render`, and `sfx credits` needs no manifest at all. A generated
effect names its engine as the source; a library effect names its recorded source.
A result with no attribution for a licence that needs one, or with no recorded
licence, stops the credit file with a message that names the effect instead of
dropping it. The credit file is written to a temporary file and moved into place.
If only the credit write fails, `sfx render` keeps the `placed` rows in
`results.json`, reports `credits=warning error=...`, and keeps exit code 0 for the
placements.

`episode assemble --out <file.mp4>` builds the timeline from the shot list, stills,
voice manifest, cue sheet and effect plan, writes the timeline record with a
content hash, then sends the timeline to the Python service, which renders the file
with ffmpeg and returns a receipt. The C# side checks that receipt against the
timeline's frame count and duration before reporting success. Without `--out`,
`episode assemble` writes the episode text instead of a video. The timeline is
deterministic and frame-quantised, so the same inputs always produce the same JSON
and the same frame count.

The media contract itself lives in the Python service
(`POST /v1/media/generate`). `ProjectMediaRunner` sends the request through
`IInferenceServiceClient`, stores each returned file append-only, writes the
invocation record, and records `image`, `audio` or `video` graph nodes linked to
the input scene. Each result records the engine, model version, parameters, seed,
licence and every input content hash. The artifact reader resolves those nodes to a
path and metadata, never to base64 in memory.

### Jobs and batches

`job` wraps the existing plan, draft and deterministic QA pipeline in a durable,
resumable record. The job id is printed before work starts, so another process can
inspect or cancel a long run.

```text
StoryForge.App job start --project <slug> [--episode <slug>] --brief <path>
    [--provider <id>] [--model <id>] [--projects <dir>]
StoryForge.App job list --project <slug> [--projects <dir>]
StoryForge.App job status --project <slug> --id <job-id> [--projects <dir>]
StoryForge.App job cancel --project <slug> --id <job-id> [--projects <dir>]
StoryForge.App job resume --project <slug> --id <job-id>
    [--provider <id>] [--model <id>] [--projects <dir>]
```

A job stores the brief exactly as it was read under
`projects/<id>/jobs/<job-id>/job.json`, with `plan`, `draft` and `qa` stages. The
plan directory, draft record and deterministic QA report are checkpointed as each
stage completes. `job resume` continues from the last completed stage; a completed
plan is not regenerated, and a cancelled or completed job is reported without
running again. If a batch was interrupted after a completed job but before its
sampled judge review, `job resume` runs that missing review. `job cancel` sets a durable request that a running job observes before
its next stage. Job files are replaced atomically under a per-job mutation lock, so a
checkpoint and a cancellation request cannot overwrite each other. `job status`
prints each stage, progress, artifact paths and any error; `job list` is ordered by
creation time.

`batch` produces a season or list of episode briefs from a manifest:

```json
{
  "season": "season-one",
  "briefs": [
    { "episode": "episode-one", "brief": "briefs/episode-one.json" },
    { "episode": "episode-two", "brief": "briefs/episode-two.json" }
  ]
}
```

```text
StoryForge.App batch start --project <slug> --manifest <path>
    [--concurrency <n>] [--qa-sample <plan>] [--sample-seed <n>]
    [--provider <id>] [--model <id>] [--projects <dir>]
StoryForge.App batch resume --project <slug> --id <batch-id>
    [--provider <id>] [--model <id>] [--projects <dir>]
StoryForge.App batch status --project <slug> --id <batch-id> [--projects <dir>]
StoryForge.App batch list --project <slug> [--projects <dir>]
```

Brief paths resolve beside the manifest unless they are absolute. Every valid brief
creates a job up front with a shared `batchId`; `--concurrency` defaults to 2. When
`--provider` is explicit, the effective concurrency is capped by that provider's
advertised `max_concurrency`; otherwise the service selects the provider and the
requested limit is the only cap. A missing brief, unknown episode or failed draft is
reported and does not cancel jobs that already completed or are still running.

Every batch writes `projects/<slug>/batches/<batch-id>/batch.json` before the first
job is created and updates it after every item. The report records the manifest
order, brief path, job id, item status and QA sampling state, so an item that failed
validation still appears in `batch status`. `batch start` and `batch status` print the
report path. `batch resume` reads that report: it retries preparation when a brief was
missing, resumes pending or failed jobs from their last checkpoint, and completes a
sampled review left pending or failed. Completed items are left untouched, so resume
is safe to run more than once. Batches created before reports existed still work in
`batch status` and `batch list` by reconstructing their state from jobs.

Deterministic QA always runs for every completed job. Expensive judge review is
selected by `--qa-sample`:

| Plan | Selection |
|---|---|
| `none` (default) | no judge review |
| `first:N` | the first N episodes in manifest order |
| `quarters` | episodes at positions 0, ⌊n/4⌋, ⌊n/2⌋ and ⌊3n/4⌋ |
| `rate:R` | a deterministic SHA-256 hash per episode, reproducible with `--sample-seed` |

Each job records `qaSampleStatus`, `qaSampleReason` and, on failure, `qaSampleError`.
A sampled review writes a second QA report with the judgment; the deterministic report
is already durable, so a judge failure does not remove mandatory checks. `batch start`
and `batch status` print `sampled`, `unsampled` and `sampleFailed` counts, and exit `3`
when any item failed or a sampled review failed.

### Exports and review UI

`export` turns an approved artifact into a deterministic file without calling a
model. An episode or a whole season can be written as Markdown or Fountain; an
unapproved draft is refused rather than exported.

```text
StoryForge.App export episode --project <slug> --episode <slug> --out <path>
    [--profile <name>] [--projects <dir>]
StoryForge.App export season --project <slug> --season <slug> --out <path>
    [--profile <name>] [--projects <dir>]
StoryForge.App export settings --project <slug> [--projects <dir>]
StoryForge.App export credits --project <slug> --credit '<role>=<name>'
    [--credit '<role>=<name>' ...] [--rolling] [--projects <dir>]
StoryForge.App export profile --project <slug> --name <slug>
    [--format markdown|fountain] [--platform <name>] [--marker <text>]
    [--no-credits] [--projects <dir>]
```

A season export preserves hierarchy order and includes each episode's metadata; it
fails before writing anything if one episode has no approved draft. Credits and
custom profiles are stored in `projects/<slug>/export-settings.json`, separate from
technical provenance. A profile can add a destination platform and an optional
one-line insertion marker, and can omit credits. Missing optional credits never
block an export.

`web` serves a loopback-only review page and the workflow API over the same
project storage and services as the CLI:

```text
StoryForge.App web [--projects <dir>] [--workflows <dir>]
    [--host 127.0.0.1] [--port 5180]
```

The page can browse projects, episodes, artifacts, versions, QA evidence and jobs,
show the deterministic diff between two artifact versions, and approve or reject an
artifact. The workflow API is under `/api/workflows` and `/api/workflow-contracts`,
and the checked-in `openapi.app.json` is served at `/openapi.app.json`. It never
calls an inference provider. The page has no authentication and refuses to bind to
a non-loopback host.

### Draft records

Every completed flat run writes one directory under `drafts/` (or `--drafts`).
A project-scoped run writes the same layout plus the generated outline and scene
files under `projects/<id>/drafts/`:

```text
drafts/20261206T093000Z-req9/
    draft.md        # the final episode text
    outline.md      # the planner's outline, used as a drafting input
    scene-01.md     # a planned scene beat, used as a drafting input
    scene-02.md
    plan-stage.json # plan prompt version, hash and request provenance
    record.json     # brief, provenance, lint, prompt version and attempts

projects/demo/drafts/20261206T093000Z-req9/
    draft.md        # the final episode text
    outline.md      # the planner's outline, used as a drafting input
    scene-01.md     # a planned scene beat, used as a drafting input
    scene-02.md
    plan-stage.json # plan prompt version, hash and request provenance
    record.json     # also carries projectId and, when selected, episodeId
```

Owner-only permissions apply on Unix: a record directory is created `0700`
and each artifact inside it `0600`, so another user on the host cannot read a
brief or a generated episode. Rating a record replaces its file atomically and
the replacement keeps that mode. Windows has no Unix file mode, so record
creation there is unchanged and the directory ACL inherited from where it was
created applies. A record directory that already exists keeps the mode its
owner gave it; new files written into it are still `0600`.

`outline.md` and `scene-NN.md` are the planner's output. One non-streaming planning
request produces a JSON outline and scene beats; the drafting prompt receives the
same values, and the files are written unchanged before the episode record. The
plan stage also writes `plan-stage.json` before drafting starts.

`record.json` carries `schemaVersion` (currently 9), the directory id, the creation
time in UTC, `promptVersion` (the kept draft's template), optional `projectId` and
`episodeId` scope fields for project-scoped runs, `artifactType` (currently
`episodeDraft`), `artifactId`/`artifactVersion` for the draft's own identity on
project-scoped schema 8 and later saves (absent in flat saves and earlier records), a `files`
manifest naming the content files (`artifactType`, `fileName`, and one-based `scene`
for scenes), and
optional `parentArtifactId`/`parentArtifactVersion` lineage fields, the full brief
(including cast and constraints), a `request` object (`maxTokens`, optional
`providerId`/`modelId`, `temperature`, `seed`, `promptHash`), the draft's actual
provider/model/request id, token usage and finish reason, a `timing` object
(`durationMs`, `firstTokenMs`), an `engine` object (`providerVersion`, `backend`,
`device`) and the lint report. The plan stage's prompt version, hash and request
provenance live in `plan-stage.json`; the draft's prompt version/hash and request
provenance stay in `record.json`. When a typed repair ran, an `attempts` array records
each attempt: `number`, `kind` (`initial` or `repair`), its `promptVersion`,
request/provider/model provenance, finish reason, usage, prompt hash and lint
report. A failed repair has a `failure` object (`code`, `type`, `message`, plus
optional `requestId`/`errorCode`/`statusCode` when the service reported them)
instead of provenance and lint, and the record's draft and lint stay the initial
attempt's. A dropped connection, unreadable response and incomplete repair stream
are recorded as `transport`, `invalid_response` and `incomplete_stream`.
A `rating` object (`score`, `notes`, `ratedAt`) appears once
the draft is rated. The text lives in `draft.md` so it stays diffable and editable.
A record is replaced atomically: the store writes a uniquely named temporary file
in the record's own directory and renames it over `record.json`, and it refuses a
record directory whose attributes include `ReparsePoint`, so a rating or an
identity attach cannot be written through a link to a path outside the drafts
directory.
Same-second runs get a numeric suffix rather than overwriting each other.
`promptHash` is the SHA-256 of the assembled system and user messages, so a draft
stays tied to the exact prompt even after the template changes. Records written
before schema 2 have no `request` object; records before schema 3 have no `timing`
or `engine` object; records before schema 4 have no `attempts` array; records
before schema 5 only list completed attempts; records before schema 6 have no
project scope fields; records before schema 7 have no `artifactType` or parent
artifact fields; records before schema 8 have no own artifact identity; records
before schema 9 have no `files` manifest, and flat drafts from those versions
omit outline and scene files. All remain readable by `compare` and `rate`.

Every drafting run writes the planned outline and scenes beside `draft.md` and
names them in `record.json`. A project-scoped save also records the brief, planned
outline, the planned scenes, and the draft in the project's artifact graph. The
brief is
content-addressed: an unchanged brief reuses its version, while changed content
appends a new version linked to the one it replaces. Each run appends a version to
its `<episode>:outline` family, one version to each `<episode>:scene-N` family, and
a version to its `<episode>:episodeDraft` family (`project:*` when no episode is
selected). The outline links the brief and its previous outline; each scene links
the outline and its previous scene; the draft links its brief, every scene in that
draft, the previous draft version and any resolvable explicit parent. A trace from
the draft therefore reaches the brief through the outline and scenes. Flat drafts
write the same text files but no graph. The record is written before graph work, so
a graph failure leaves the draft readable without an artifact identity rather than
claiming a version that was not stored.

Timing starts when the request is sent. `durationMs` ends at the completed frame;
`firstTokenMs` ends at the first non-empty delta. Engine provenance is read from the
provider and model descriptors after a successful stream and is best-effort: a
provider that does not report a version, backend or device leaves that field absent.

### Deterministic lint

`DraftLinter` checks what needs no judgement against the brief:

| Code | Severity | Checks |
|---|---|---|
| `empty_draft` | error | no words at all |
| `length_too_short` / `length_too_long` | error / warning | outside ±25% of the target |
| `cast_missing` | error | a cast member's name never appears (case-insensitive) |
| `banned_term` | error | a banned word or phrase appears (whole-word, case-insensitive) |
| `required_mention` | error | a required word or phrase does not appear |
| `too_many_scenes` | error | more scenes than `maxScenes`, counted by `***` dividers |
| `truncated` | error | finish reason `Length` |
| `finish_reason` | warning | finished some other way than `Stop` |
| `markdown_heading`, `markdown_emphasis`, `code_fence` | warning | markdown leaked into prose |
| `meta_text` | warning | opens with `Title:`, `Here is`, … |
| `repeated_sentence` | warning | the same 40+ character sentence twice |

The word target is `targetWords` when set, otherwise `targetMinutes × 140` words per
minute. That rate is an explicit assumption (`LintOptions.WordsPerMinute`), not a
measured property of the model, and ±25% is the tolerance (`LengthTolerance`).
Prose constraints are not linted: whether a draft honours "no supernatural explanation"
is a judgement call, not a string check, and it belongs to the later evaluation
milestone. Typed constraints are linted because they can be checked exactly; a scene
divider is not treated as markdown emphasis.

### Preflight and comparison

`validate --brief <path>` is the offline gate. It parses the file without contacting
the inference service, reports every bad JSON field by path (`title`,
`cast[0].name`, `constraints[1]`, ...), then assembles the planning prompt that
`draft` sends first and rejects one over the 12,000-character ceiling. A usable
brief prints its planning-prompt size and `validate: ok`.
Any invalid field or over-limit prompt exits `3`, so it can run before a model is loaded
or a generation request is sent. A brief file larger than 1 MiB is rejected
before it is parsed, so a mistaken path to a huge or shared file cannot
exhaust memory.

`validate --project <slug>` without `--brief` is the stored-project gate. It opens
the database read-only (it never migrates), then checks the schema version, the
project row and directory id, the hierarchy, the story bible (characters,
relationships, locations and canon facts), and character-state episode references
against the hierarchy. A project behind the current schema
is reported instead of migrated. Every problem prints the file, area and, when the
domain error names one, the field: `project.db`, `project.db/schema`,
`project.db/hierarchy/episodes`, `project.db/story-bible/name`, or
`project.db/story-bible/characters/mara/states/episode-1`. A usable project prints
a compact count summary and `validate: ok`; any problem exits `3`.

`doctor` reads the configured service before any engine time is spent. It reports health,
contract version, every model with its state and `max_output_tokens`, and — when given
`--brief` — the derived planning budget and whether each model's output cap can hold it. With
`--provider` and/or `--model` it restricts the model list, budget fit and smoke request
to that selection; a selection that matches nothing is a problem. It is read-only by
default and exits `5` when health is not healthy, no models are available, or every
known cap is below the budget. An unknown cap is reported as such and does not fail the
check, because it cannot be verified.

`doctor --smoke` is the opt-in live check. It sends one generation request using
`briefs/smoke.json` (or the `--brief` path when supplied), capped at 16 output tokens,
and requires a non-empty streamed delta plus non-zero token usage on the completed
frame. It reports the time from request start to the first stream frame (`load`), to the
first text delta (`first-token`) and to the completed frame (`total`). A missing delta,
missing usage, stream error or transport failure is a doctor problem and exits `5`;
the smoke check is skipped unless `--smoke` is passed.

`compare` reads every `record.json` under the drafts directory and prints a table ordered
by creation time: project and episode scope, artifact type, artifact identity,
parent artifact/version, words against target, lint verdict (`fail 2e/1w` counts errors
and warnings), human rating, finish reason, total tokens, requested budget,
provider/model, engine version, backend, device, duration, first-token time and prompt
version. Records from before request parameters existed show `-` for budget and tokens;
records from before schema 3 show `-` for timing and engine fields; records from before
schema 7 show `-` for artifact type and lineage; flat drafts and records from before
schema 8 show `-` for artifact identity. A malformed record fails the command with its
path instead of being skipped silently. The scan never enters a linked
directory, so a junction or symlink under the drafts root cannot make it read
or count records outside that root, and a record file larger than 4 MiB is
rejected instead of read into memory. Title, scope, lineage and engine fields
are stripped of control characters before printing, and so are rating notes
and the error messages from every command, so an escape sequence in a shared
record or a model reply prints as inert text instead of acting on the terminal.

`diff --project <slug> --artifact <id> --from <n> --to <n>` compares two recorded graph
versions without calling a model. `episode outline` and `episode plan` record those
stages in the project graph, so generated outlines and their scene plans can be
selected by version. Prose and scenes use a deterministic line diff; a one-line prose
change also shows the changed words. An `episode outline` or scene plan stage uses its
structured JSON sidecar for a path-level field diff, so a changed scene objective, cast
list or beat is shown by field rather than as one rewritten block. An outline planned
by `draft` has no JSON sidecar and is compared as planner prose. The command prints word-count and target deltas beside the latest QA
report for each exact content hash; versions without QA show `none`. `diff` is
read-only, and it leaves the run-level `compare` table unchanged.

### Ratings

`rate --id <id> --score <1-5> [--notes <text>]` writes a writer's verdict into an
existing record, atomically and without touching any other field. The id is the
directory name shown by `compare`. Notes are trimmed, capped at 2,000 characters and
stored with the score and a UTC `ratedAt`; rating the same record again replaces the
rating rather than appending. It prints the record's project/episode scope, artifact
type, artifact identity and parent lineage, using `-` for fields a flat draft or older
record does not have. An unknown id fails instead of creating a record, and an id that
is not a single directory name (`..`, a nested path) is rejected.

The point is calibration: these ratings are the human signal a model judge must agree
with later, so they live with the drafts from the first batch instead of being
reconstructed afterwards.

Configuration lives under `StoryForge:Inference` in `appsettings.json`, overridden by
environment variables using `__` as the separator. The host validates it at startup:

| Setting | Default |
|---|---|
| `StoryForge:Inference:BaseAddress` | `http://127.0.0.1:8080` |
| `StoryForge:Inference:RequestTimeout` | `00:10:00` |
| `StoryForge:Inference:StreamIdleTimeout` | `00:05:00` |
| `StoryForge:Inference:MaxResponseBodyBytes` | `67108864` |
| `StoryForge:Inference:BearerToken` | unset |
| `StoryForge:Drafting:TokensPerWord` | `2.0` |
| `StoryForge:Drafting:Temperature` | unset (provider default) |
| `StoryForge:Drafting:Seed` | unset (provider default) |
| `StoryForge:Drafts:Directory` | `drafts` |

`BaseAddress` may be plaintext `http` only for a loopback host written without
a trailing dot (`localhost`, an address in `127.0.0.0/8`, or `::1`), where the
prompts never leave the machine. A remote engine must be reached over `https`:
startup rejects `http` to any other host, and `0.0.0.0` counts as non-loopback,
so an existing plaintext LAN address must move to https. The rule lives in the
reusable client's `InferenceServiceOptions.Validate()` as well, so a bad
address fails before the first request instead of sending prompts in clear
text.

If the Python service has `INFERENCE_AUTH_ENABLED=true`, set
`StoryForge:Inference:BearerToken` (for example
`STORYFORGE__INFERENCE__BEARERTOKEN`) to an API key created by the service. The client
sends it as `Authorization: Bearer <token>` on every request and never logs it. A key
with the `inference` scope covers health, model discovery and drafting; `read` is
enough for doctor-only use. Leave it unset when authentication is disabled.

By default the provider and model are not chosen here: the request leaves them unset so
the service selects from what is available, and the record captures which model
answered. `draft --provider` / `--model` (and the same flags on `doctor`) pin that
selection for one run without changing configuration.

Selection can also carry a deployment constraint or a ranking policy:

```text
--local-only     require a local provider
--cloud-only     require a cloud provider
--prefer-local   rank local providers first, allow cloud fallback
--prefer-cloud   rank cloud providers first, allow local fallback
--policy balanced|quality|cost|latency
```

A required locality and a contradictory preference are a usage error, and a model pin
cannot be combined with a required locality. `--policy` ranks only measurements the
request supplies (quality, per-million prices and latency); a quality policy with a
minimum score excludes unscored models instead of quietly choosing a cheaper one. A
model pin remains a manual override. Stage provenance records the selected provider's
locality, selection reason and policy.

The request's `max_tokens` is derived from the brief so a draft can reach the requested
runtime instead of stopping at the provider's default: `targetWords` when given,
otherwise `targetMinutes × 140`, multiplied by `TokensPerWord` (default 2.0) and
rounded up. The default leaves room for prose that needs more than 1.5 tokens per
word; a live Colibri scene that ran past that ratio hit the token limit before it
finished. The planning request adds `PlanOutlineTokens` (512) to that estimate for
the outline above the final scene prose. A brief that asks for no length sends no
budget. The estimate is not clamped to the selected model's own output limit — the
service rejects a request above it, and that failure is better than a budget silently
cut to the point that lint reports a truncated draft. If the planner still reports
`finish=length`, it makes one compact retry with an 80-word outline and short scene
beats before failing; a second truncation is reported as an error.

Records are files, not a database; projects, revisions and model evaluation are later
milestones.

## Live boundary test

`InferencePlatform.Client.LiveTests` is opt-in. With no `INFERENCE_SERVICE_URL` it
returns without asserting and prints that it was skipped.

Without an engine, run the real service and verify catalog plus the standardised error
path:

```bash
PYTHONPATH=src \
  .venv/Scripts/python -m uvicorn inference.main:app --host 127.0.0.1 --port 8098
INFERENCE_SERVICE_URL=http://127.0.0.1:8098 \
  dotnet test tests/InferencePlatform.Client.LiveTests --logger "console;verbosity=detailed"
```

For the full success path (sync inference and streaming) without a GPU, serve the
deterministic mock provider the Python suite already uses:

```bash
.venv/Scripts/python scripts/serve_mock_inference.py --port 8099
INFERENCE_SERVICE_URL=http://127.0.0.1:8099 \
  dotnet test tests/InferencePlatform.Client.LiveTests --logger "console;verbosity=detailed"
```

The mock harness is served unauthenticated (see above), so leave `StoryForge:Inference:BearerToken` unset for this run.

The test discovers providers and models, prefers a streaming-capable model, and never
hardcodes an engine or model id. It exercises health, providers, models, capabilities,
synchronous inference, streaming through `done`, a `404` envelope, and a clean shutdown.

## Known limitations

- Kiota cannot generate the SSE frame model (see above); it is mirrored and tested but
  not generated.
- A model id is sent as one escaped path segment (`org/model` becomes `org%2Fmodel`).
  This matches the service's `{model_id:path}` route, but a model id containing a slash
  is not exercised by the live mock, which has a flat id.
- Token counts are `int`, following the published schema. Only byte counts and model
  sizes are `int64`.
- Authentication is optional on both sides. `InferenceServiceOptions.BearerToken` is
  sent as a Bearer token when set, and omitted entirely when it is unset, which is the
  default because the service only checks keys when it is configured to.
- Response enum additions are breaking for an already-deployed client; this is a
  contract policy documented in the root README, not something the client can absorb.
- The client does not own metrics collection or health polling loops; both belong to
  orchestration.
- Jobs and batches are file-backed and single-project. There is no multi-tenant queue,
  remote worker handoff or automatic retry scheduler; a batch interruption leaves
  already-created jobs available for `job resume`.
- Batch concurrency is capped by a provider only when `--provider` is explicit. An
  omitted provider is selected by the inference service, so the client cannot know its
  `max_concurrency`.
