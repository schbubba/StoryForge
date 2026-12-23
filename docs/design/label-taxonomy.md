# Label taxonomy

Status: applied. The `system:*` labels listed here are active in GitHub, and
this document is the reference for assigning them. The inventory was first
taken on 2026-12-14 and updated on 2026-12-20.

## 1. Recommended taxonomy and naming convention

Keep the existing labels and add one family that names the systems a review can
select.

| Family | Kept or new | Purpose | Example |
|---|---|---|---|
| `system:<slug>` | new | One architectural system: the code a single focused review owns. | `system:host` |
| `area:<slug>` | kept | Product or domain area the issue or PR serves. | `area:qa` |
| `priority:<level>` | kept | Urgency and ordering. | `priority:high` |
| `spike` | kept | Research kept out of the active queue. | `spike` |
| `milestone:M<n>` | kept | One milestone. | `milestone:M11` |
| `bug`, `enhancement`, `documentation`, `question`, `good first issue`, `help wanted` | kept | Kind and triage state. | `bug` |

Rules:

- A `system:*` slug is lowercase, hyphenated and names the owner of the code,
  not a feature: `system:conductor`, not `system:approvals`.
- A `system:*` label exists only when a directory, project or service owns the
  code and has a boundary a reviewer can check.
- `area:*` labels stay as they are. They describe the user-facing product
  area, not the code location. An issue about a workflow package can be
  `area:story` and `system:workflow-runtime`.
- Do not use a label to mark a review as done. Reviews close their own issue.

The current `area:*` labels are `area:story`, `area:context`, `area:qa`,
`area:orchestration`, `area:inference`, `area:interface`, `area:packaging` and
`area:tools`. They all stay. `priority:essential`, `priority:high`,
`priority:medium`, `priority:low`, `priority:later` and `spike` also stay.

## 2. Proposed system labels

### `system:host`

The .NET host process and its application API.

- Composition root, command groups (`web`, `workflow`, `project`,
  `diagnostics`), host settings.
- Every HTTP route under `/api/*`, request guards, security headers, `X-Request-Id`
  and idempotency.
- Owner auth, sessions, bearer tokens, device pairing.
- Uploads, exports, batches, projects, artifacts, QA, settings, system routes,
  the UI hosting and the served `/openapi.app.json`.
- The C# output types returned by those routes.

### `system:conductor`

Workflow execution and durable state on the host side.

- `StoryForge.Core`: workflow value types, package constants, contracts.
- `StoryForge.Conductor`: package discovery and validation, run state machine,
  leases, approvals, batches, project store, artifact families and revisions,
  upload store, QA store, backup and restore, project storage and manifest.
- The SQLite schemas for `runs.db` and their migrations.

### `system:inference-runtime`

The Python HTTP service for inference.

- `src/inference/main.py`, `api`, `contracts`, `configuration`, `security`,
  `monitoring`, `services`, `providers`, `storage`.
- Requests for inference, provider verification, model load and unload, admin
  settings and the runtime configuration document.
- Provider adapters and provider-specific capabilities.

### `system:media`

Media generation and rendering.

- `src/inference/media` and its routes.
- `integrations/media` contracts.
- Image, speech and video renderers, their engines and the ffmpeg plumbing.

### `system:workflow-runtime`

The Python step runtime for workflow packages.

- `src/inference/workflow`: step handlers, the handler registry, the step
  runtime contract and its capabilities route.
- Default packages under `workflows/` (`example-story`, `statement-of-work`,
  `freelancer-onboarding-kit`, `evaluate-retry-example` and
  `workflow-idea-research`), archived packages under `archive/workflows/`, and
  the package and data-model formats.
- The agreement between `WorkflowStepTypeCatalog` in C# and the Python handler
  registry.
- Step handlers in `handlers.py`, `text_handlers.py`, `packaging_handlers.py`
  and later handler modules.

### `system:integrations`

Declarative integration definitions and their schema.

- `src/inference/integrations`.
- `integrations/inference` and `integrations/media`.
- `schemas/integration.schema.json`, the integration schema export script and
  the documentation check script.

### `system:client-sdk`

The generated and hand-written inference client.

- `InferencePlatform.Client`.
- `InferencePlatform.Client.Generated`.
- `InferencePlatform.Contracts`.
- Their tests: `Client.Tests`, `Client.StubServerTests`, `Client.ContractTests`.

### `system:ui`

The web client and mobile connect shell.

- `ui/src`: pages for the catalog, workflow builder, projects, artifacts, runs,
  approvals, batches, organizations and settings; shared components, API
  client, generated TypeScript types and host detection.
- `ui/native` and `ui/src/connect.tsx`: the Capacitor connect-only shell.
- `ui` tests and the Vite configuration.
- Not the API it calls: a change to a route belongs to `system:host`.

### `system:ops`

Build, packaging, install, CI and repository automation.

- `.github/workflows`, including `ci.yml` and `weekly-review.yml`.
- `scripts/` packaging, install, smoke and check scripts, and
  `scripts/weekly_review.py`.
- `pyproject.toml`, the requirement files and the UI lockfile.
- `.env.example` and repository configuration.

### `system:docs`

Design notes, guides and README files, when a change is documentation only.

- `docs/` including `docs/design/` and `docs/research/`, and the 24 tracked
  README files (`README.md`, `*/README.md` and package and integration READMEs).
- Documentation-only pull requests can use `documentation` plus
  `system:docs`. A doc edit inside a code change does not need it.

## 3. Components covered by each label

| Label | Directories and projects | Languages |
|---|---|---|
| `system:host` | `dotnet/src/StoryForge.App` (except `Workflows`), `openapi.app.json`, `dotnet/tests/StoryForge.Tests` tests of the host API | C# |
| `system:conductor` | `dotnet/src/StoryForge.Core`, `dotnet/src/StoryForge.Conductor`, conductor and store tests | C# |
| `system:inference-runtime` | `src/inference` except `media`, `workflow` and `integrations`; `tests/` for the service and providers | Python |
| `system:media` | `src/inference/media`, `integrations/media`, media tests | Python |
| `system:workflow-runtime` | `src/inference/workflow`, `workflows/`, `dotnet/src/StoryForge.App/Workflows`, workflow package tests | Python, YAML, C# |
| `system:integrations` | `src/inference/integrations`, `integrations/`, `schemas/` | Python, JSON, Markdown |
| `system:client-sdk` | `dotnet/src/InferencePlatform.*`, `dotnet/tests/InferencePlatform.*` | C# |
| `system:ui` | `ui/` | TypeScript, CSS |
| `system:ops` | `.github/`, `scripts/`, `pyproject.toml`, `requirements-*.txt`, `ui/package*.json` | YAML, Python, shell, PowerShell |
| `system:docs` | `docs/`, `README.md`, `*/README.md` | Markdown |

## 4. Dependencies and cross-system relationships

```text
            ui  --(openapi.app.json types)-->  host
                                              |  \
                                              |   \--> conductor --> core
                                              |         (runs.db, projects/)
                                              v
                                   workflow-runtime (HTTP step calls)
                                              |
                                              v
                                    inference-runtime --> providers
                                              |
                                              +--> media
                                              +--> integrations --> schemas/

        client-sdk <--(openapi.json)--> inference-runtime

        ops --> every system (CI runs their tests, scripts package the host and UI)
```

- `system:ui` consumes `system:host` through `openapi.app.json`. The document is
  checked in the repository root, so a route or DTO change touches both systems.
- `system:host` orchestrates through `system:conductor`; the conductor owns the
  database and project files and owns no HTTP surface.
- `system:host` calls `system:workflow-runtime` over HTTP for each step. The
  step catalog and the Python handler registry must agree. A new step type
  crosses `conductor` (catalog and validation), `workflow-runtime` (handler),
  and usually `host` and `ui`.
- `system:workflow-runtime` calls `system:inference-runtime` for text and
  provider work.
- `system:inference-runtime` owns provider access; `system:media` and
  `system:workflow-runtime` must not read provider keys or call providers
  directly.
- `system:client-sdk` is generated from `openapi.json`, which
  `system:inference-runtime` owns.
- `system:ops` runs the checks of every other system. A change to a CI gate
  usually crosses it with the system whose tests changed.

## 5. Rules for assigning labels

Issues:

- Apply always: one kind label (`bug`, `enhancement` or `documentation`), a
  priority when the ordering matters, and exactly one `milestone:M<n>` when the
  work belongs to a milestone.
- Apply one or more `system:*` labels: the systems the issue changes or the
  review must inspect. One is normal; list more when the change crosses a
  boundary in §4.
- Apply `area:*` when the issue has user-visible scope. Do not use `area:*` as
  a substitute for `system:*`.
- A research item keeps `spike`; it still carries the `system:*` labels of the
  systems it studies.

Pull requests:

- Apply one `system:*` label for every system with changed files. Derive it
  from the path table in §3.
- A pull request that touches more than four systems should be split unless it
  is a single mechanical change, such as a dependency bump or a generated-client
  refresh. When a split is not practical, keep every `system:*` label and name
  the boundary in the PR body.
- `area:*` on a pull request is optional; use it when the change alters
  user-visible behavior in that area.
- A PR that only updates a generated file gets the owning system's label, not
  the consumer's only: a regenerated `ui/src/api/generated` file is
  `system:host` and `system:ui`.

Using labels for scoped reviews:

- A code review of one system selects `system:<slug>` and reads every path in
  §3 for that label.
- A security review of one system keeps the same scope and adds the secret,
  auth and trust boundaries that cross into it, as listed in §4.
- The weekly review cycle can name systems by these labels in the findings it
  opens.

## 6. Gaps and ambiguous boundaries

- **The existing labels do not cover the code systems.** `area:inference`, for
  example, covers both the Python runtime and the client SDK; `area:interface`
  covers the UI but not the host routes it calls. The `system:*` family exists
  to close this gap without redefining `area:*`.
- **The issue template for #338 named `area:python`, `area:core`, `area:app`
  and `area:ops`.** These labels do not exist in the repository now. The
  proposal does not create them; `system:*` covers those code locations.
- **Shared database schema.** `runs.db` is written by the host and conductor
  and read by host routes. Schema changes belong to `system:conductor`; route
  changes that depend on them belong to `system:host`.
- **`openapi.app.json`** is owned by the host and consumed by the UI. A change
  to it nearly always touches `system:host` and `system:ui`.
- **`workflows/`** are data packages but also the documentation of the step
  contract. They sit in `system:workflow-runtime`; a package that needs a new
  capability also touches `system:conductor`.
- **Cross-cutting modules inside the Python service.** `storage`,
  `configuration`, `security` and `monitoring` are used by every Python
  feature. They stay under `system:inference-runtime`; a change there affects
  every system that calls the service.
- **Packaging touches the host.** `package.sh` and `install.sh` package and
  install the host and UI, but they live in `system:ops`. A packaging change
  that alters host configuration touches `system:host` too.
- **Tests live beside the systems.** Test projects and test directories follow
  the system under test; there is no `system:tests` label.

## 7. Keeping the taxonomy useful

- Keep one path-to-label table in this document in sync with the directories.
  If a directory moves, the table changes with it.
- Add a `system:*` label only when a new service, project or directory has a
  clear owner and a boundary. Do not add a label for a single module.
- Review the taxonomy at each milestone, or when a system splits or merges.
  Remove a label when its system has no code left.
- When a review keeps finding the same boundary problem, record it here and
  propose a split or a clearer owner; do not add a label to hide it.
- The documentation review track can check this document against the
  repository layout, as it does for the other design notes.
