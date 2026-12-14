# StoryForge .NET application

`StoryForge.App` is the console host for declarative workflow packages. It
discovers, validates and runs packages, and it serves a loopback workflow API.
The Python inference service does the model calls.

## Layout

```text
dotnet/
    InferencePlatform.sln
    src/
        InferencePlatform.Client/          # transport, SSE, DI
        InferencePlatform.Client.Generated/ # Kiota output; never edited by hand
        InferencePlatform.Contracts/       # provider-neutral contracts
        StoryForge.Conductor/              # package discovery, validation, run order
        StoryForge.Core/                   # workflow contracts, artifact graph, diff
        StoryForge.App/                    # console host and workflow API
    tests/
        InferencePlatform.Client.Tests/          # mock HTTP + SSE, no network
        InferencePlatform.Client.ContractTests/  # checked-in OpenAPI contract
        InferencePlatform.Client.LiveTests/      # opt-in live engine tests
        InferencePlatform.Client.StubServerTests/# stub server behaviour
        StoryForge.Tests/                        # host, package and run tests
```

Dependency direction:

```text
StoryForge.App        -> StoryForge.Conductor -> StoryForge.Core
StoryForge.App        -> StoryForge.Core
StoryForge.App        -> InferencePlatform.Client -> InferencePlatform.Contracts
```

`StoryForge.Core` does not reference `StoryForge.Conductor` or
`StoryForge.App`. A test enforces this direction and the ownership of
representative platform types.

## Commands

```text
StoryForge.App workflow types
StoryForge.App workflow list [--workflows <dir>]
StoryForge.App workflow validate [--workflows <dir>]
StoryForge.App workflow run --id <id> --version <v> --inputs <json>
    --project <projectId> [--workflows <dir>] [--provider <id>] [--model <id>]
    [--out <dir>] [--data <dir>]
StoryForge.App workflow runs [--data <dir>] [--limit <n>]
StoryForge.App workflow approve <runId> <stepId> --decision <approved|rejected>
    [--note <text>] [--actor <name>] [--data <dir>]
StoryForge.App workflow cancel <runId> [--data <dir>]
StoryForge.App workflow artifacts <runId> [--data <dir>]
StoryForge.App workflow batch --inputs <json> --project <projectId>
    [--episodes <n>] [--id <id>] [--version <v>] [--provider <id>]
    [--model <id>] [--out <dir>] [--data <dir>]
StoryForge.App diagnostics [--data <dir>] [--workflows <dir>] [--json]
StoryForge.App web [--workflows <dir>] [--data <dir>] [--ui <dir>]
    [--mode local|network] [--host <addr>] [--port <n>]
    [--cert <pfx>] [--cert-password-file <path>] [--create-cert]
    [--reset-owner]
```

`workflow types` prints the supported step types and capabilities with their
versions. `workflow list` prints each valid package identity, version and
directory. `workflow validate` also prints every diagnostic and exits 3 when any
package is invalid or no package is found.

`workflow run` reads a JSON object of named inputs, creates a run in
`<data>/runs.db`, executes the steps in dependency order and writes each step
output plus `run.json` when `--out` is set. Every new run needs `--project`: an
active project id from the Projects page of the web UI. Duplicate project names
are allowed, so use the id, not the name. An unknown or archived project id is
refused and creates no run. A run also stores the SHA-256 content hash of the
package directory it started from, so a later package edit does not change what
an old run reports it used. The run record holds the provider,
model and request id of every step. A run that reaches an approval step pauses
and exits 0; approve it with `workflow approve`. The run stores its `--out`
folder, so `workflow approve` and `workflow cancel` rewrite `run.json` there
with the final status, even without the flag.

`workflow batch` (alias `workflow season`) also needs `--project`, and files
every episode run under that project. It reads
`{ "episodes": [{ "brief", "context" }] }` and queues one
`short-drama-production` run per episode. It runs them one at a time and stops
at each approval. A failed episode does not stop the batch; it writes
`<out>/batch.json` with each episode's run id, status and error, and exits 4
when one failed.

`workflow artifacts` lists the results of a finished or paused run. Every
successful step result is stored as a JSON artifact under `<data>/artifacts`,
named by its SHA-256. Each row records the step, the attempt, the media type,
the byte length and a `source` link such as `step:outline#1`.

## Workflow commands and stages

| Command | Work |
|---|---|
| `workflow run --id <package> --project <projectId>` | Runs every step of the package in dependency order. |
| `workflow approve` | Records a `human.approval` step decision and rewrites the run snapshot. |
| `workflow batch` | Runs the whole package once per episode and reports each result. |
| `workflow artifacts` | Lists the stored result of every succeeded step. |
| `workflow runs` | Lists recent runs. |

`workflow approve --decision changes_requested --note "<reason>"` asks for
changes when the step has a `reviseStep` configuration. The run then marks the
named step and its dependents `superseded`, runs them again, and pauses at the
same approval for a new decision.

`diagnostics` prints versions, paths, package state, recent runs and the
inference health check. It exits 0 when the service is down, so it runs before
the host starts. For a packaged install, see
[Install and upgrade](../docs/install-and-upgrade.md).

`web` serves the workflow API. The default `--mode local` stays on a loopback
address: the workflow API has no authentication, so it refuses a non-loopback
bind.
`--mode network` allows a LAN address and adds a TLS certificate, an owner
login, sessions, CSRF checks, rate limits and device pairing. It refuses to
start until an owner account exists and a certificate is available; see
[Network security mode](../docs/security-network-mode.md).

With `--ui <dir>`, the host also serves a built UI at the root on the same
origin. The default is `ui/dist`. When the directory has no `index.html`, the
host serves the API only.

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 2 | Usage error |
| 3 | Unusable package, input or configuration |
| 4 | Inference or step failure |
| 130 | Cancelled |

## Running a package

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow run \
  --id short-drama-episode --version 1.0.0 \
  --inputs .experiments/workflow-run-e2e/inputs.json \
  --project <projectId> \
  --out out \
  --provider lmstudio \
  --model 'ae8045ac2bd216293ca49a3065da2c942dde4b68@q4_k_m'
```

`inputs.json` is an object with one value per required package input. The
`short-drama-episode` package needs `brief` and `context`. `--provider` and
`--model` select the inference target; without them the service chooses.

The package owns its prompts. Each step sets `system`, `template` and `format`
in `config`. The runtime fills `{{name}}` placeholders from the step
configuration and then from the step inputs, and writes the result under the
output name the step declares.

## Network mode

`--mode network --create-cert` makes a local CA and a certificate for the bind
address under `data/certs`. The first start in local mode prints a one-time
`setup token:` line. When its output is redirected to a log, the host writes the
token to `data/setup-token` instead, with owner-only permissions, and removes it
after setup. `POST /api/auth/setup` creates the owner over loopback.
The owner then signs in and pairs devices from **Settings**. The QR code carries
the certificate fingerprint. The trust boundary and the setup steps are in
[Network security mode](../docs/security-network-mode.md).

## Workflow API

`StoryForge.App web --workflows <dir> [--ui <dir>]` serves these routes. In
Network mode every route needs a session or token, and the host adds the
`/api/auth/*` and `/pair` routes; see
[Network security mode](../docs/security-network-mode.md).

| Method | Path | Purpose |
|---|---|---|
| `GET` | `/api/workflows` | List valid packages and discovery diagnostics. |
| `GET` | `/api/workflows/{id}/{version}` | Inspect one package, its models and steps. |
| `POST` | `/api/workflows/validate` | Validate a package directory below the workflow root. |
| `GET` | `/api/workflow-contracts` | List supported step types and capabilities. |
| `GET` | `/api/projects` | List projects, with run counts. |
| `POST` | `/api/projects` | Create a project. |
| `GET` | `/api/projects/{projectId}` | Inspect one project. |
| `PATCH` | `/api/projects/{projectId}` | Change a project name, description or safe settings. |
| `POST` | `/api/projects/{projectId}/archive` | Archive an active project; 409 with `blockingRunIds` while a run is active. |
| `POST` | `/api/projects/{projectId}/restore` | Restore an archived project; runs and artifacts stay. |
| `GET` | `/api/projects/{projectId}/approvals` | List pending approvals across the project's runs, oldest first. |
| `GET` | `/api/runs` | List runs; filter with `projectId` and `status`, page with `limit` and `offset`. |
| `GET` | `/api/projects/{projectId}/runs` | List the runs of one project. |
| `GET` | `/api/projects/{projectId}/artifacts` | List artifact families and versions; page with `limit` and `offset`. |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}` | Read version metadata and lineage; pass `projectId`. |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}/content` | Read the stored bytes; pass `projectId`. |
| `GET` | `/api/artifacts/{artifactId}/versions/{version}/diff` | Compare with the parent version; pass `projectId`. |
| `POST` | `/api/runs` | Start a run; `projectId` names an active project. |
| `GET` | `/api/runs/{runId}` | Inspect a run, its steps and approvals. |
| `GET` | `/api/runs/{runId}/events` | Stream run events as SSE. |
| `POST` | `/api/runs/{runId}/cancel` | Cancel a run. |
| `POST` | `/api/runs/{runId}/steps/{stepId}/decision` | Approve or reject a step. |
| `GET` | `/openapi.app.json` | Read the application OpenAPI document. |

The API calls `WorkflowPackageLoader` and the platform catalogs. It does not
read YAML or repeat validation. Package and model paths in responses are
relative to the package root. The absolute package directory is not returned.

A new run needs a `projectId` and is refused when the project is missing or
archived. Runs that predate projects are filed into one `Unfiled runs` project
when the host starts, so they stay visible without inventing one project per
run. Project responses never carry the host storage path.

## Configuration

`appsettings.json` holds the inference connection. Environment variables
override it:

```bash
STORYFORGE__INFERENCE__BASEADDRESS=http://127.0.0.1:8099
```

The host reads configuration from its own directory, not the working directory,
so a package directory cannot redirect the inference endpoint.

## Tests

```bash
dotnet test dotnet/InferencePlatform.sln
```

The suite covers package discovery and validation, the run engine, the run
store, approval pause and resume, the workflow command, the workflow API, the
host usage text and the inference client. It uses no network and no model. The mock harness always serves without authentication:
it has no API-key store, so it needs no key.

## Package format

The package format, step-type contracts, prompt templates and validation rules
are documented in
[`docs/design/declarative-workflows.md`](../docs/design/declarative-workflows.md).
