# StoryForge

StoryForge runs declarative workflow packages. A package describes a process as
steps, data models and prompts. The C# host discovers, validates and runs the
package, and the Python inference service calls the model.

The repository contains six packages. `workflows/short-drama-episode` plans
one short-drama episode from a brief and story context, drafts it and reviews
the draft. `workflows/short-drama-production` adds approval gates, shots,
stills, voice, music, effects, a timeline and a rendered video.
`workflows/freelancer-onboarding-kit` drafts, reviews and bundles a set of
client documents. `workflows/evaluate-retry-example` shows the generic evaluate
step with bounded retry routing and structured feedback.
`workflows/workflow-idea-research` turns a research brief into ranked ideas for
additional platform workflows. `workflows/example-story` is the minimal
reference.

Model inference runs through a separate Python service with provider-neutral
contracts, so the same workflow can use a deterministic mock harness
(`scripts/serve_mock_inference.py`), Anthropic or a hosted
OpenAI-compatible API without changing the package.

**Status:** the text workflow path runs end to end through the Python runtime.
A real run of `short-drama-episode` produced an outline, a draft and a review
against a local LM Studio model. Runs are durable and can pause for approval.
An approval step can ask for changes: the host then re-opens the earlier
approval in the same set for a new round. The production package validates, but
a full media run needs an image, speech, music and effect engine; that run is
not yet verified. The old short-drama CLI and its review page are not part of
the current host. The host supports organizations, local users, built-in roles,
invitations and service identities as described below.

## What it does

- **Declarative packages:** a package holds the process, the data models and the
  prompts. It contains no executable code and no provider choice.
- **Validation before a run:** the conductor checks step types, ports, models,
  connections, configuration, capabilities and prompt placeholders.
- **User connections and preferences:** a user can add inference or media
  connections with non-secret metadata and a write-only credential in the
  runtime vault, verify them, grant allowed operations to projects and select a
  project default for each service kind. Installation defaults stay read-only.
  Safe preferences cover locale, timezone, theme and default provider, model
  and reviewer.
- **Organizations and roles:** each project belongs to one organization. The
  installation starts with the default organization `org_local`. Any active
  human user can create an organization and becomes its Owner. Human users can
  switch the active organization. Organization Owners and Administrators manage
  members and invitations; only Owners transfer organization ownership.
  Built-in roles (`owner`, `administrator`, `manager`, `contributor`,
  `viewer`) work at organization and project scope. Organization-owned service
  identities have limited scopes. Project and work resources are isolated to
  the active organization. See the
  [organization and RBAC model](docs/design/organization-rbac.md).
- **Step types:** text and plan steps (`text.generate`, `plan.generate`,
  `text.review`, `text.validate`, `foreach.generate`), deterministic steps
  (`template.render`, `foreach.apply`, `data.select`, `data.collect`, `data.merge`,
  `timeline.build`, `svg.sanitize`, `evaluate`), media steps (`media.generate`,
  `timeline.render`), packaging steps (`bundle.package`, `export.package`)
  and `human.approval`.
- **Durable runs:** a run, its steps, events and approvals live in
  `<data>/runs.db`. A run can pause for approval, resume after a restart and be
  cancelled.
- **Run records:** `workflow run --out <dir>` writes each step output and a
  `run.json` with the provider, model and request id of every step.
- **Workflow API:** the `web` host serves organizations, projects, workflow
  discovery, validation and the workflow builder, runs, batches, artifacts,
  exports, connections, preferences, settings, diagnostics, audit and approval
  decisions. Local mode is loopback-only; Network mode adds TLS, user login and
  device pairing.
- **Provider management:** the Python service discovers models, reports
  capability and locality, and enables a provider only after its endpoint passes
  a connection test.

## Architecture

StoryForge has three main layers: clients, a .NET host that owns state and the
application API, and a Python service that runs model calls, media engines and
workflow step handlers.

```text
Clients
    Desktop browser / Capacitor shell     same-origin HTTP + SSE
    API clients / automation              HTTP + bearer token
    CLI                                   console commands
                 │
                 ▼
StoryForge.App (.NET 8 host)
    ├── web host                  /api, SSE to browsers, static UI, auth, TLS
    ├── CLI commands              workflow, project, diagnostics, audit
    ├── StoryForge.Conductor      package discovery, validation, run order
    ├── StoryForge.Core           workflow contracts, projects, artifacts
    ├── InferencePlatform.Client  transport, SSE, typed contracts, DI
    │       └── HTTP ──> Python inference service (FastAPI)
    │                       ├── workflow step runtime
    │                       ├── inference and media adapters
    │                       └── provider configuration and vault
    ├── audit component           isolated /v1 audit API + loopback listener
    ├── runs.db / app.db          runs, projects, accounts, organizations, roles and grants
    ├── audit.db                  append-only hash-chained security audit trail
    └── workflows/ (input)        portable packages loaded by the host
```

- **Clients:** The React web client (`ui/`) is a single-page app served by the
  `web` host at the same origin. It covers workflows, the workflow builder,
  projects, runs, approvals, batches, artifacts, organizations and settings, and
  uses generated types from `openapi.app.json`. Human users can switch the
  active organization from the header. The Capacitor connect shell pairs a
  mobile device with a host before it loads the same UI. The CLI exposes the
  `workflow`, `project`, `diagnostics`, `audit` and `web` commands. API tokens
  let scripts and automation call the host API with scopes.
- **Host:** `StoryForge.App` is the .NET 8 console host and composition root.
  `web` uses ASP.NET Core Kestrel to serve `/api` and the built UI, and it
  streams run events to browsers over SSE. Local mode is loopback-only and acts
  as the local owner; Network mode adds TLS, user login, sessions, CSRF checks
  and device pairing. Every request acts for one human user or service identity,
  with role permissions and credential scopes enforced. Installation settings,
  provider credentials and audit access belong only to the installation owner.
- **Workflow engine:** `StoryForge.Conductor` discovers and validates packages,
  stores runs, orders steps and handles approvals, retries, leases and restart
  recovery. `StoryForge.Core` holds reusable platform primitives, workflow
  contracts, project and artifact models and the artifact graph. The host
  depends on the conductor; the conductor depends on core; core does not
  reference the conductor or the host.
- **Python inference service:** The FastAPI service owns provider
  communication, inference execution, media generation and workflow step
  handlers. It has no project or story state. It runs as a separate process;
  the host reaches it at one validated endpoint that defaults to loopback and
  can point to a remote HTTPS runtime with a bearer key. See the
  [deployment topologies](docs/design/deployment-topologies.md). `InferencePlatform.Contracts`
  defines the provider-neutral contracts; `InferencePlatform.Client` wraps the
  generated Kiota client and supports streaming inference over SSE. The host
  calls the service over HTTP or HTTPS for workflow steps and provider settings.
- **Storage:** Under `<data>`, `runs.db` holds projects (with their
  organization), runs, steps, events, artifacts, approvals, batches and
  reviews; `app.db` holds users, organizations, role assignments, invitations,
  active-organization selections, service identities, the owner account,
  sessions, API tokens, preferences, connection metadata and project grants;
  `audit.db` is the separate append-only, hash-chained security audit store.
  Project artifact files and package snapshots live under
  `<data>/projects/<projectId>/`. The Python service keeps runtime
  configuration and verification state in `inference.db` and credentials in a
  managed vault.
- **Packages:** `workflows/` holds portable installation packages shared with
  every active organization. They describe process and data contracts, contain
  no executable code and are not tied to a provider. Organization packages
  published through the builder live under `<data>/workflows/<organizationId>/`,
  and builder drafts are organization-scoped under
  `<data>/workflow-builder/organizations/<organizationId>/drafts/`. Legacy
  drafts migrate to `org_local` on host start. Host backups include both
  directories and exclude builder `tmp` directories. See the
  [package specification](docs/design/declarative-workflows.md) and
  [workflow organization scoping](docs/design/workflow-organization-scoping.md).

User-facing workflow authoring, validation, versioning and execution in the
app are described in the [workflow builder guide](docs/workflow-builder.md).
MCP server support is an optional stdio gateway in the Python runtime,
started with `python -m inference.mcp`. It exposes workflow discovery,
project and run tools, confirmed run start and cancel, and bounded artifact
content through host `/api` routes only. In Network mode the host also serves
Streamable HTTP at `/mcp` with OAuth 2.1/PKCE, consent, audience-bound MCP
tokens, per-request `/api` delegation and a loopback-only adapter bridge.
Setup, client configuration, OAuth clients, service-identity scopes and
security limits are in the
[MCP gateway setup](docs/install-and-upgrade.md#optional-mcp-gateway) and
[Network security mode](docs/security-network-mode.md#remote-mcp-endpoint-and-oauth),
with the design in the [MCP server design](docs/design/mcp-server.md).
Detailed command and storage documentation is in the
[.NET application README](dotnet/README.md). Provider adapters, the wire contract
and the inference API are in the
[Python inference service README](docs/inference-service.md), and the web client
is described in the [UI README](ui/README.md).

## Current capabilities

| Area | What is available |
|---|---|
| Packages | `workflow types`, `list`, `validate`, `run`, `runs`, `approve`, `cancel`, `batch`, `artifacts` |
| Step types | `workflow types` lists the catalog: text, deterministic, media, packaging and approval steps |
| Prompts | Package `system`, `template` and `format` configuration |
| Runs | Durable SQLite store, ordered steps, events, approval pause and resume |
| Run records | `--out` writes per-step outputs and `run.json` with provenance |
| Workflow API | `web` host for organizations, projects, workflows, workflow builder, runs, batches, artifacts, exports, connections, preferences, settings, diagnostics, audit, auth and decisions; loopback-only in local mode, TLS and sign-in in Network mode |
| Organizations and access | Default organization `org_local`; any active human user can create an organization and switch the active one; Owners and Administrators manage members and invitations; Owners transfer organization ownership; organization and project roles (`owner`, `administrator`, `manager`, `contributor`, `viewer`); organization-owned service identities; active-organization isolation |
| Workflow builder | Create, validate, draft-test and publish organization-scoped workflow packages from the web UI; drafts are organization-scoped under `<data>/workflow-builder/organizations/<organizationId>/drafts/` |
| MCP gateway | Optional stdio gateway (`python -m inference.mcp`) and Network-mode Streamable HTTP `/mcp` with OAuth 2.1/PKCE and per-request API delegation; read tools for workflows, projects and runs, write tools for project creation, confirmed run start and cancel, artifact tools and resource, and a generic `run_workflow` prompt; host `/api`, RBAC and audit stay authoritative; no database, catalog, execution engine or approval decisions |
| User connections | Per-user inference and media connections with metadata, write-only runtime-vault credentials, verification, project grants and project defaults; safe user preferences in Settings |
| Inference | Mock test harness (`scripts/serve_mock_inference.py`), plus 11 inference and 10 media definitions in the declarative integration catalog, with capability discovery |
| Inference security | Managed encrypted runtime vault for provider and user connection credentials, opt-in Bearer keys with scopes, SQLite runtime configuration and admin endpoints |
| Security audit | Dedicated loopback audit API and separate hash-chained `audit.db`, versioned event contract, restricted scopes/roles, integrity verification, retention, verified backup/restore and host/Python producers |

## Getting started

Prerequisites: .NET SDK 8.0.1xx, Python 3.11+ and Git. A GPU, model or inference
engine is not required for the test suites or `workflow validate`.

```bash
git clone https://github.com/schbubba/StoryForge.git
cd StoryForge

python -m venv .venv
# Windows (Git Bash):
.venv/Scripts/python -m pip install -e ".[dev,mcp]"
# macOS/Linux:
.venv/bin/python -m pip install -e ".[dev,mcp]"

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

Run the dependency advisory gates locally. They fail on high or critical .NET,
Python and npm advisories (matching the `Dependency audit` CI job). The npm gate
checks all npm packages, including dev dependencies. The Python gate audits all
three lock files, `requirements-runtime.txt`, `requirements-mcp.txt` and
`requirements-ci.txt`, with the pinned `pip-audit` from `requirements-audit.txt`:

```bash
.venv/Scripts/python -m pip install --require-hashes -r requirements-audit.txt
.venv/Scripts/python scripts/check_vulnerable_python.py
```

On macOS/Linux, use `.venv/bin/python` instead. For the npm gate, install Node
24 and the locked UI packages, then run the same command from `ui/`:

```bash
cd ui
npm ci
npm audit --audit-level=high
```

List the packages and their contracts:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow types
dotnet run --project dotnet/src/StoryForge.App -- workflow list --workflows workflows
```

Validate the packages without a model:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows workflows
```

A real run needs a model whose output limit fits the step. The mock harness
provider advertises a 128-token output limit, so it cannot complete the outline
step.
Use a local model with a larger limit, as the run evidence in
`.experiments/workflow-run-e2e-runtime/` does.

Start a run, list it and approve a waiting step:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow run \
  --id short-drama-production --version 1.0.0 --inputs inputs.json \
  --project <projectId> --data data
dotnet run --project dotnet/src/StoryForge.App -- workflow runs --data data
dotnet run --project dotnet/src/StoryForge.App -- workflow approve <runId> <stepId> \
  --decision approved --data data
```

## Repository layout

```text
dotnet/                 C# host, conductor, core, client, contracts and tests
src/inference/          Python inference service
ui/                     React web client and Capacitor connect shell
integrations/           Shipped declarative inference and media definitions
schemas/                JSON schema for declarative integrations
scripts/                OpenAPI export, mock service, install and CI helpers
tests/                  Python unit, integration and mock tests
workflows/              Declarative workflow packages
docs/                   Design, service and historical milestone documentation
openapi.json            Checked-in inference wire contract
openapi.app.json        Checked-in application API contract
.github/workflows/ci.yml Required checks for every pull request
```

## Documentation

- [StoryForge target architecture](docs/design/architecture.md)
- [Deployment topologies](docs/design/deployment-topologies.md)
- [Research and open backlog archive](docs/research/README.md)
- [Organizations, roles and RBAC](docs/design/organization-rbac.md)
- [Platform diagnostics and error history](docs/design/diagnostics.md)
- [Platform security audit service](docs/design/security-audit.md)
- [Declarative workflow packages](docs/design/declarative-workflows.md)
- [Workflow packages](workflows/README.md)
- [Workflow builder](docs/workflow-builder.md)
- [Workflow organization scoping](docs/design/workflow-organization-scoping.md)
- [Declarative integration catalog](docs/design/declarative-integrations.md)
- [UI](ui/README.md)
- [.NET application and CLI](dotnet/README.md)
- [Install, upgrade and roll back](docs/install-and-upgrade.md)
- [Network security mode](docs/security-network-mode.md)
- [Python inference service](docs/inference-service.md)
- [Provider credentials](docs/design/provider-credentials.md)
- [Integration responsibility model](docs/integration-responsibility-model.md)
- [Provider acceptance requirements](docs/provider-acceptance-requirements.md)
- [UI screenshots](docs/reports/ui-screenshots.md)
- [UI icon system](docs/reports/ui-icons.md)
- [OpenAPI contract](openapi.json)
- [Application API contract](openapi.app.json)
- [CI workflow](.github/workflows/ci.yml)

Historical research notes, design proposals and the M3–M9 milestone summaries
stay under `docs/` for the record.

## Contributing

`main` is protected. Every change lands through a pull request, and these checks
must pass: `Python tests`, `OpenAPI drift` and `C# client`. The same run also
executes `Ruff` (over `src`, `tests` and `scripts`), `Dependency audit`,
`Python tests (Windows)`, `UI`, `Package build` (which builds the sdist and
wheel and installs the wheel into a clean environment) and the `Package smoke`
jobs; they are not required checks, but a red one is a regression. `Package smoke`
includes the offline MCP gateway acceptance scenario.
The [CI workflow](.github/workflows/ci.yml) defines the gates; the detailed
branch workflow is in the
[inference service README](docs/inference-service.md#branch-and-pull-request-workflow).

## Known limitations

- The service is intended as an internal sidecar. Authentication is opt-in: set
  `INFERENCE_AUTH_ENABLED=true` and, while the key table is empty, a one-time
  `INFERENCE_AUTH_BOOTSTRAP_TOKEN` (at least 16 characters) to seed the first
  admin key; create further scoped keys through `POST /v1/admin/keys`.
  `/v1/health` stays public; startup refuses a non-loopback bind without authentication,
  and while authentication is off a non-loopback client is refused. There is no rate limiting, so keep it behind a trusted network rather
  than exposing it directly. The .NET client sends a configured
  `StoryForge:Inference:BearerToken` on every request. The `StoryForge.App web`
  host is one local installation. Local mode does not authenticate visitors and
  refuses to bind beyond loopback; it acts as the local owner and still applies
  organization and project roles. Network mode adds user login, TLS, paired
  devices and additional local users, as described in
  [Network security mode](docs/security-network-mode.md). Organizations, roles
  and service identities do not add cloud access or real-time shared editing.
  Setup steps are in the
  [inference service README](docs/inference-service.md#database-authentication-and-admin-api).
  The runtime endpoint is configurable and validated at startup: plain `http`
  is allowed only for loopback, and a remote runtime needs `https`, a bearer
  key and a trusted certificate. The host serves its own UI; native clients
  store one user-selected host address and pin its certificate. Supported
  topologies, remote service setup, the deployment threat model and the risk
  register are in
  [Deployment topologies](docs/design/deployment-topologies.md).
- Runs execute one at a time from the durable store. A run that waits for
  approval releases the worker; there is no parallel scheduler.
- User connections, grants and preferences are scoped to one user. The Python runtime
  vault holds provider and connection secrets; host backups exclude
  `inference.db`, the vault and its key and remove connection, grant and
  project-default rows from the copied `app.db`. Project backups also exclude
  connections and grants. Back up the vault and `app.db` separately if needed.
  Host and project backups also exclude `audit.db` and the runtime audit token
  files; back up the audit trail separately with `StoryForge.App audit backup`.
  The initial audit service runs inside the host process with its own loopback
  listener, API, tokens and database; see
  [Platform security audit service](docs/design/security-audit.md).
- The production package needs an image, speech, music and effect engine.
  Shipped definitions provide real image, speech and music engines; video and
  effect engines remain deterministic fakes. ffmpeg assembles the timeline from
  stills.
- For `format: json`, workflow text steps send the declared output model as a
  `json_schema` response format. If the provider rejects the schema shape, the
  runtime retries once without the schema and parses one JSON object from the
  response text. Providers without JSON Schema support do not get schema
  enforcement.
- Inference-time model loading is off by default (`auto_load_models` in
  `/v1/admin/config`), and the service never downloads weights for a request.
- There is no generative video engine. `timeline.render` assembles the stills
  and audio tracks into an MP4 with ffmpeg. Image generation has a
  deterministic fake engine only.
- Real Kokoro and ACE-Step runs are unverified. The test suites exercise the
  deterministic fake engines and the media contracts they implement.
