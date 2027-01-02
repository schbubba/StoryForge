# Python Inference Provider Layer

> Detailed README for the inference service. For the project overview, see
> [CronusFlow](../README.md). Paths and commands in this document are relative to the
> repository root.

Provider-independent inference infrastructure for a larger production system whose
primary application is C#/.NET. This service receives inference requests, executes them
through a selected inference engine, and returns results. It deliberately owns **no**
production state, story/character data, episode management or workflow orchestration.

**Current scope:** the common contracts, a working FastAPI service, provider and
model discovery, capability advertisement and model selection, endpoint
verification with a gated enablement, pricing and cost reporting, scoped API keys,
media generation, workflow step execution and the optional stdio MCP gateway
(`python -m inference.mcp`). The automated test suite needs no GPU and no
inference engine. OpenAI, Gemini, Groq, OpenRouter, Together, DeepSeek, Ollama,
LocalAI, LM Studio and llama.cpp share one OpenAI-compatible HTTP adapter;
Anthropic has its own Messages API adapter. The shared adapter has been exercised
against a live LM Studio server, and the automated suite uses stub transports
with no key or network.

## Layout

```text
CronusFlow repository root (Python package: python-inference):
    pyproject.toml
    README.md
    openapi.json                 # generated wire contract for the C# client
    scripts/                     # export_openapi.py, export_integration_schema.py, ...
    integrations/                # shipped inference and media definitions
    src/inference/
        __init__.py
        main.py                  # app factory + lifespan + entrypoint
        audit.py  json_output.py
        analysis/                # vocabulary.py
        api/                     # routes.py, schemas.py, dependencies.py, cors.py, limits.py, openapi.py
        configuration/           # settings.py, runtime.py
        contracts/               # Pydantic data contracts (no engine code)
            models.py  requests.py  responses.py  capabilities.py
            exceptions.py  version.py
        integrations/            # declarative catalog loader, definition, adapter and resolver
        mcp/                     # optional stdio MCP gateway and Network-mode adapter bridge
        media/                   # media engines, hosted REST adapter, catalog and service
        monitoring/              # logging.py, metrics.py
        providers/
            base.py  client_support.py  environment_checks.py
            limits.py  registration.py  registry.py
            openai_compatible/   # adapter.py, client.py, verification.py
            anthropic/           # adapter.py, client.py (Messages API)
        security/                # Bearer authentication and scopes
        services/
            admission.py          # per-provider and per-engine concurrency gate
            inference_service.py  # resolve → validate → load → execute → normalize
            model_registry.py     # cached model discovery + reference resolution
            provider_discovery.py # provider construction + descriptor aggregation
            capability_service.py # capability aggregation and enforcement
            model_selection.py    # filter-and-rank selection
            provider_verification.py # effective endpoint, health route, probe headers
            container.py          # composition root (also the test injection point)
        storage/                 # database.py, config.py, keys.py, verification.py,
                                 # connections.py, credentials.py, diagnostics.py,
                                 # vault.py, key_protection.py, permissions.py
        workflow/                # step contracts, handlers and artifact store
    tests/
        support.py
        unit/  integration/  mocks/
```

The Python package is named `python-inference` and lives at the repository root.

### Deliberate structural additions

A few small additions beyond the requested tree, each with a reason:

1. `services/model_selection.py` — section 6 asks for a model-selection service; a
   separate module keeps `inference_service.py` focused on execution.
2. `services/container.py` — one composition root. It is also the injection point that
   lets the whole API be tested with mock providers.
3. `GET /v1/metrics` — `monitoring/metrics.py` is required, and this is the only way to
   consume the counters it records. It is a plain Prometheus exposition endpoint and is
   not part of the inference contract.
4. `services/admission.py`, `services/provider_verification.py` and
   `storage/verification.py` — the concurrency gate, the resolved endpoint and probe
   headers, and the stored verification record. Each owns one rule that `routes.py`
   would otherwise hold.

No contract, endpoint shape or provider boundary was changed.

## Quick start

```bash
python -m venv .venv
# Windows (Git Bash):
#   .venv/Scripts/python -m pip install --require-hashes -r requirements-runtime.txt
#   .venv/Scripts/python -m pip install --require-hashes -r requirements-build.txt
#   .venv/Scripts/python -m pip install -e . --no-deps --no-build-isolation
# macOS/Linux: use .venv/bin/python for the same three commands.
# The third command adds the package itself; the hatchling build backend and its
# transitive dependencies are pinned and hash-verified in requirements-build.txt.

# on macOS/Linux use .venv/bin/python in place of .venv/Scripts/python
.venv/Scripts/python -m uvicorn inference.main:app --host 127.0.0.1 --port 8080
# or, which binds INFERENCE_HOST / INFERENCE_PORT
.venv/Scripts/python -m inference.main
```

For a development or test checkout, install the hashed CI lock instead of the
runtime lock (it includes the dev and mcp extras), then install the package
editable without dependency resolution or build isolation:

```bash
# Windows (Git Bash):
.venv/Scripts/python -m pip install --require-hashes -r requirements-ci.txt
.venv/Scripts/python -m pip install --require-hashes -r requirements-build.txt
.venv/Scripts/python -m pip install -e . --no-deps --no-build-isolation
# macOS/Linux: use .venv/bin/python for the same three commands.
```

A non-loopback bind is a network service: startup is refused unless
`INFERENCE_AUTH_ENABLED=true` and TLS is configured, either with
`INFERENCE_TLS_CERTFILE` and `INFERENCE_TLS_KEYFILE` or with
`INFERENCE_TRUST_PROXY_TLS=true` behind a TLS-terminating proxy. While
authentication is off the service also refuses requests from any client that is
not on this machine. The supported deployment topologies, the host-side
endpoint settings, remote runtime trust and the deployment threat model are in
[Deployment topologies](design/deployment-topologies.md). Keep the uvicorn
`--host` flag and `INFERENCE_HOST` in agreement; only the setting can be checked
at startup. Peer addresses come from the socket, so leave `--forwarded-allow-ips`
unset: it would let a client claim a loopback peer.

Run the tests:

```bash
.venv/Scripts/python -m pytest
```

No provider is required: with no configuration, no provider is registered, so
`/v1/providers` is empty. Every shipped definition starts disabled; enable one
with a `providers` entry after its endpoint test passes. Mock providers are used
by the tests.

On-demand loading stays off unless the operator sets `auto_load_models` in
`/v1/admin/config`, or issues
`POST /v1/providers/<provider>/models/<model_id>/load` where the engine owns the
model. The service never downloads weights for a request.

## Configuration

Configuration has two layers. The environment supplies only bootstrap values
and credentials: bind address, logging, database path, authentication bootstrap,
catalog path, and API keys or tokens. On first start the runtime defaults are
written to a local SQLite database; the environment does not seed them. Copy
`.env.example` to `.env` for those bootstrap values, then manage every runtime
setting through `/v1/admin/config`. A runtime setting in `.env` stops startup
with the variable named, so remove it before you start.

Stored documents carry a `config_version`. A version 1 document was written while
`auto_load_models` still defaulted to `true`, so a stored `true` recorded a
default rather than a decision: it is dropped once on the first read after the
upgrade, the new `false` default decides the setting, and the upgraded document is
written back. A value chosen through `/v1/admin/config` is
kept from then on. The service logs the one-time re-derivation.

A document written before version 3 can hold an `airllm` section from the removed
AirLLM provider. A version 3 read drops that section with a log line, and the
section is then rejected as unknown if it is sent again.

A document written before version 4 can hold the endpoint, display name or
locality that the old settings-group defaults seeded. A version 4 read drops
such a value when it still equals that default, and the integration definition
supplies it instead. A value the operator chose differently stays. After the
upgrade, a null identity value in `/v1/admin/config` means "use the definition".

A document written before version 5 can hold the five tuning values that moved
into a definition's `config`: the token field, `json_schema` support, the 503
meaning, per-model gating and the model exclusions. A version 5 read drops a
stored value that still equals the old seeded default, so the definition owns it
again; a custom value stays. Stored nulls read as unset.

A document written before version 6 could hold a provider key such as
`openai.api_key` in clear text. A version 6 read removes every stored provider
credential and saves the sanitized document only after validation. A current
document that somehow contains a key is also sanitized on load, and a stored key
never overrides the managed credential or the environment. Provider keys are
never seeded into the database, the first document is validated before its first
save, and the environment policy is checked before SQLite opens, so a failed
start writes no runtime document. Removing a stored key is a logical change; old SQLite bytes
can remain in free pages or WAL/sidecar files, so treat any previously stored
key as exposed and rotate it. If validation fails, the sanitized document is
not saved and the old document remains on disk.

A document written before version 7 can hold a top-level section for a provider
integration that has been removed. A version 7 read drops an unrecognised
top-level object section with a log line, and the section is then rejected as
unknown if it is sent again; an unknown scalar still fails validation.

Infrastructure values stay in the environment and are never stored:

| Variable | Default | Meaning |
|---|---|---|
| `INFERENCE_DATABASE_PATH` | `data/inference.db` | SQLite file for runtime settings and API-key hashes, in a dedicated directory; empty disables the runtime store, so code defaults apply |
| `INFERENCE_HOST` / `INFERENCE_PORT` | `127.0.0.1` / `8080` | Bind address; a non-loopback host requires authentication and TLS (or a trusted TLS proxy) or startup is refused |
| `INFERENCE_TLS_CERTFILE` / `INFERENCE_TLS_KEYFILE` | unset | Serve HTTPS directly; set both files or neither |
| `INFERENCE_TRUST_PROXY_TLS` | `false` | Confirm a TLS-terminating proxy fronts a non-loopback bind |
| `INFERENCE_LOG_LEVEL` / `INFERENCE_LOG_JSON` | `INFO` / `false` | Logging. `CRITICAL`, `ERROR`, `WARNING`, `INFO`, `DEBUG` and `NOTSET` are accepted; `NOTSET` logs everything in Python and starts uvicorn at `debug` |
| `INFERENCE_LOG_FILE` / `INFERENCE_LOG_DIR` | unset | Optional rotating JSONL runtime log sink. `INFERENCE_LOG_FILE` writes one explicit file; `INFERENCE_LOG_DIR` writes dated files in that directory. Lines are redacted and path-scrubbed, retention is 14 days, and log-write failures never fail a request. The diagnostics bundle captures these files |
| `INFERENCE_AUTH_ENABLED` | `false` | Require Bearer API keys |
| `INFERENCE_AUTH_BOOTSTRAP_TOKEN` | unset | Seeds the first admin key when the key table is empty; ignored afterwards |
| `INFERENCE_ARTIFACT_ROOT` | `data/artifacts` | Directory for workflow step artifacts written by the step runtime; a non-empty path is required |
| `INFERENCE_INTEGRATIONS_PATH` | `%APPDATA%\CronusFlow\integrations` on Windows, `~/.config/cronusflow/integrations` elsewhere | Directory read after the shipped catalog, holding definitions an operator added or replaced; empty reads no overrides |
| `INFERENCE_CAPABILITY_PUBLIC_KEY_FILE` | unset | Owner-only host public JWK set used to verify workflow connection capability tokens; when set, a missing, unreadable or invalid file stops startup. Unset disables capability verification for local direct step calls, and a step that presents a capability fails closed |
| `INFERENCE_AUDIT_SERVICE_URL` | unset | Base URL of the host's isolated audit service (for example `http://127.0.0.1:<port>/v1`). Must use HTTPS unless the host is loopback, and must be set together with `INFERENCE_AUDIT_SERVICE_TOKEN`. Infrastructure-only; never enters runtime configuration or the OpenAPI schema. When both audit variables are unset, the runtime runs un-audited for legacy loopback tests; when set, mandatory admin mutations fail closed with 503 `audit_unavailable` if the audit service is unavailable |
| `INFERENCE_AUDIT_SERVICE_TOKEN` | unset | Producer token for the audit service (the host writes it to `data/audit-runtime-token.json` with owner-only permissions). Service credential; never logged, returned or stored in SQLite |

The settings below live in SQLite. Read and write them through
`/v1/admin/config`; a change requires a restart because providers are
constructed during startup.

### Security audit producer

When the host runs its isolated audit service, point the runtime at it through
the two audit environment variables. The host writes the current URL and
contract to `<data>/audit-service.json` and the runtime producer token to
`<data>/audit-runtime-token.json` (owner-only). For example on the same machine:

```bash
INFERENCE_AUDIT_SERVICE_URL="$(python -c 'import json; print(json.load(open("data/audit-service.json"))["url"])')" \
INFERENCE_AUDIT_SERVICE_TOKEN="$(python -c 'import json; print(json.load(open("data/audit-runtime-token.json"))["token"])')" \
  .venv/Scripts/python -m inference.main
```

Set both or neither; one alone stops startup. The URL must be HTTPS unless the
host is loopback. In this release the host audit listener binds loopback only,
so a runtime on another machine needs the future audit process split or an
authenticated TLS gateway (do not expose the token file). With both variables
configured, mandatory admin changes and runtime API-key changes preflight the
audit service, fail closed with `503 audit_unavailable` when it is down, and
roll back a failed event write; best-effort events such as workflow step
execution use a bounded queue. When both are unset, the runtime
runs un-audited for legacy loopback use. The runtime never stores these values
in SQLite or the OpenAPI contract. See
[Platform security audit service](design/security-audit.md).

| Setting | Default | Meaning |
|---|---|---|
| `service_name` | `python-inference` | Name reported by `/v1/health` |
| `model_cache_ttl_seconds` | `30` | Model-list cache |
| `provider_health_cache_seconds` | `2` | Provider health-report cache; concurrent probes share one request |
| `auto_load_models` | `false` | Opt in to loading a NOT_LOADED model before inference, where the engine owns the model |
| `expose_metrics` | `true` | Enable `GET /v1/metrics` |
| `cors_allowed_origins` | `[]` | JSON array of allowed origins; empty leaves CORS disabled |
| `admission_queue_depth` | `2` | Waiters allowed behind a busy engine before `429` |
| `admission_wait_seconds` | `5` | Longest a waiter stays queued before `429` |
| `admission_retry_after_seconds` | `5` | `Retry-After` value (seconds) sent with a `429` |
| `max_request_bytes` | `1048576` | Largest accepted request body, checked before parsing |
| `pricing.models` | `{}` | Price book, keyed by `provider:model`, model, or wildcard; values have `input_per_million_tokens` and `output_per_million_tokens` |
| `providers` | `{}` | Definition id → enabled; an id without an entry falls back to its settings group, then the definition (off) |
| `integration_endpoints.<id>` | definition endpoint | The endpoint an operator chose for one definition; wins over the settings group and the definition |
| `openai.*` | definition defaults | Legacy OpenAI adapter tuning: `base_url`, `display_name`, `locality`, timeouts, TLS, concurrency, capability model lists and wire settings. `enabled` is a fallback for the `providers` map |

Provider API keys are not runtime settings. `/v1/admin/config` never stores a
key and rejects a plaintext key value. A credential resolves from the managed
vault first, then from the process environment; the managed credential wins and
a warning reports that the environment credential is ignored. Removing a managed
credential falls back to the environment, with a warning when that happens; an
unreadable vault fails closed. Environment credentials are deprecated after
migration: using one logs one non-secret deprecation warning per definition, the
service never copies environment values into the vault, and a future release
may remove the fallback. The environment supplies
`INFERENCE_OPENAI_API_KEY` and
`INFERENCE_INTEGRATIONS_<ID>__API_KEY`; `INFERENCE_INTEGRATIONS_<ID>__TOKEN` is
an alias at runtime. Anthropic has no settings group, so its key comes from the
last form. Catalog media definitions, including `deepgram-aura-2` and the REST
media engines, use the same precedence.

A write-only `PUT /v1/admin/integrations/{integration_id}/credential` sets
`{"api_key": "..."}` in the managed vault or removes it with
`{"api_key": null}`. It requires the `admin` scope, returns only non-secret
status (`api_key_set`, `api_key_source`, `restart_required`, `warning`), and
takes effect on the next provider or media request without a restart. For
inference providers, the host exposes the same operation as
`PUT /api/settings/providers/{providerId}/credential` with `{"apiKey": "..."}`
or `null`; media definitions have no host-proxy or Settings → Providers
credential route.

User service connections use the same vault, vault only, keyed by
`connection-<connectionId>`. `GET` and `PUT
/v1/admin/connections/{connection_id}/credential` report or set/remove one
connection secret with the same `api_key` body and non-secret status shape;
valid connection ids use lowercase letters, digits and hyphens. User connections
have no environment fallback: the environment policy refuses
`INFERENCE_CONNECTIONS_*`, a missing vault entry refuses use, and an unreadable
vault fails closed. The host proxies only the write-only update at
`PUT /api/connections/{connectionId}/credential`. Installation defaults keep
the provider credential route and environment fallback documented above.
`POST /v1/admin/connections/{connection_id}/verify` takes
`{"service_kind": "inference:openai"}` and asks the runtime to resolve the
vault secret and send the definition's declared health route. It returns a
non-secret summary (`service_kind`, `passed`, `status_code`, `latency_ms`,
`checked_at`, `detail`); HTTP 200 means the request was checked, and `passed`
reports the provider result. The runtime rejects an invalid connection id,
unknown definition, missing secret or unavailable vault with safe errors;
definitions without a declared health route, such as REST media definitions,
return a 400 error. It never returns or logs the secret or account header.
Run start resolves every provider or media step's declared `serviceKind` and
`operation` to a connection before queueing. An explicit `connections` map on
`POST /api/runs` or a batch must name a service kind declared by a step; with no
entry the single active grant for that service kind and operation is selected,
zero grants bind the installation-default connection id (`default-inference-<id>`
or `default-media-<id>`) and keep the provider credential path, and more than one
matching grant is refused with `workflow_connection_ambiguous`. A selected connection that is
disabled, ungranted, wrong for the operation or missing its secret refuses the
run; it never falls back to another connection or the installation default.

Before each step attempt or resume, the host re-checks the grant and credential
status and issues a short-lived ES256 capability JWT for the run, step, attempt,
project, connection and operation. A service step that presents no capability
token is refused by the runtime, and the token's connection id is bound to the
step request. The runtime verifies the host signature with
`INFERENCE_CAPABILITY_PUBLIC_KEY_FILE`, checks the audience
`storyforge-runtime`, expiry and every binding claim, and rejects a replayed
`jti` until the token expires. On first start the host creates an owner-only
EC P-256 private key at `<data>/capabilities/host-signing-key.json` (outside
SQLite and project data) and writes its public JWK set to
`<data>/capabilities/public-keys.json`, or to the path in the host's
`INFERENCE_CAPABILITY_PUBLIC_KEY_FILE`. Set the runtime process's
`INFERENCE_CAPABILITY_PUBLIC_KEY_FILE` to that same public file; the two
processes must agree on the path. The runtime stops at startup when the file
is missing or invalid. For a user connection the runtime resolves
`connection-<connectionId>` from the managed vault and fails closed with
`connection_secret_missing` or `connection_secret_unavailable` when the vault
entry is missing or unavailable. Installation-default connection ids
(`default-inference-<id>` and `default-media-<id>`) keep the provider credential
path and deprecated environment fallback. A provider or media engine rejects an
active connection whose service kind or operation does not match the call, and
never falls back to an installation credential.

`ConnectionSecretService.resolve` remains the vault-only resolver for connection
ids. Run detail records the resolved `connections` map from service kind to
connection id; step detail records `serviceKind`, `connectionId` and `operation`
for provenance without any secret value.

To migrate an environment credential, use manual re-entry only:

1. Store the key in the managed vault. For an inference provider, use
   Settings → Providers or the host proxy. For any definition, including media
   definitions (`deepgram-aura-2`, `openai-images`, `together-images`), use the
   runtime admin credential endpoint above; media definitions have no
   Settings → Providers or host-proxy credential route. The write is write-only
   and applies live; `api_key_source` becomes `managed` while any old
   environment value is ignored with a warning.
2. Verify the live key with `POST /v1/admin/integrations/{integration_id}/verify`
   or Settings → Providers Verify for an inference provider. Media definitions
   have no network verification route; check `api_key_set` and
   `api_key_source`, then use `/v1/capabilities` availability or a test media
   request.
3. Unset the old environment variable and restart when convenient so the
   process no longer receives it. The managed key stays active; a restart is
   needed only for runtime configuration changes, environment-only key changes
   or when status reports `restart_required`.

No startup or migration action copies environment values into the vault. The
vault and its key material under `data/secrets/` are excluded from host and
project backups, exports and diagnostics. A future explicit encrypted vault
export/restore is a documented follow-up only; it is not implemented and is not
an existing backup path.

The OpenAI-compatible provider is off by default because a remote endpoint is
metered. With a key it lists the account's models. A loopback endpoint may use
plain `http` and needs no key, so a local server such as LM Studio can be used:
enable `providers.openai` and set `openai.base_url` in `/v1/admin/config`.
Locality follows that endpoint. A remote endpoint without a key is reported as unhealthy and
never sends a request. A key sent over plain `http` is not
encrypted, so leave it unset unless the local server needs one. The provider does
not load or unload models. Its definition lives in `integrations/inference/openai/`.

OpenAI, LM Studio and llama.cpp share this adapter. The five wire settings
above come from each definition's `config`: OpenAI and LM Studio use
`max_completion_tokens`, verify `json_schema`, treat a 503 as unhealthy and hide
non-chat entries; llama.cpp uses `max_tokens`, verifies `json_schema`, treats a
503 as degraded because the server answers it while the model loads, claims the
whole chat contract and hides embedding models. When a definition names a legacy
group, a value an operator sets in that group's section of `/v1/admin/config`
replaces the definition value. LM Studio and llama.cpp name no group; their
definitions supply the tuning, and the `openai` section does not tune them.

### Catalog-driven providers

Every enabled `inference` definition in the catalog registers one provider, whose
id is the definition id. Its endpoint and name supply the default address and
display name for every definition, including the legacy ids. Locality follows
the effective endpoint. A legacy settings group supplies the endpoint and name
only when the operator set them in `/v1/admin/config`. The environment supplies one credential:

| Variable | Meaning |
| --- | --- |
| `INFERENCE_INTEGRATIONS_<ID>__API_KEY` | API key; sent as a bearer token, or in the adapter's own header for Anthropic. Optional for a loopback endpoint |

`<ID>` is the definition id in upper case with `-` replaced by `_`, for example
`INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY`. Two underscores separate the id from
the field, so the ids `a` and `a-b` cannot collide. An unknown id, or any other
field under the prefix, is a startup error.

The `openai` definition names its settings group with `legacySettings`, so it
keeps its tuning in `/v1/admin/config`. The `anthropic` definition names none:
its adapter owns the tuning, and no runtime section tunes it. An in-process
definition has no endpoint, so it rejects `__API_KEY`. A definition whose adapter
has no registered factory stops startup with an error that names the definition
and the adapter. A factory that fails is logged and skipped.

Each definition supplies its default endpoint and display name. For the
endpoint, highest precedence first: `integration_endpoints.<id>` in
`/v1/admin/config`, then a value in the named settings group in
`/v1/admin/config`, then the definition `endpoint`. For the display name,
highest precedence first: a value in the named settings group, then the
definition `name`.

An unset group field is not a value, so it cannot erase the definition default.
The group still supplies its enablement flag and adapter tuning. A null value in
`/v1/admin/config` therefore means "use the definition"; the `integrations`
report shows the resolved value. Locality always follows the effective endpoint;
a group `locality: local` is refused when that endpoint is remote.

### Provider enablement

Enablement is managed configuration. The runtime document holds a `providers`
map from definition id to `true` or `false`, and `/v1/admin/config` reads and
writes it:

```json
{"providers": {"lmstudio": true, "openai": false}}
```

Precedence, highest first:

1. a `providers` entry in the runtime document;
2. the named settings group's `enabled` value, set in `/v1/admin/config`;
3. the definition default, which is off.

An entry that names no inference definition is a startup error naming
`providers.<id>`. The environment has no enablement variable; a variable such as
`INFERENCE_INTEGRATIONS_<ID>__ENABLED` stops startup with the replacement named.

Every shipped inference definition starts disabled. A fresh installation starts
with no provider, and startup does not contact, probe, discover models for, or
validate credentials of a disabled provider. Disabling a provider keeps its
definition and the operator's values; enabling it again uses them unchanged.

A provider key is sent only to the origin the provider is configured for: a test
of a different scheme, host or port receives no key. A move that keeps the key
needs a pass that used it. Provider keys resolve from the managed vault and then
the deprecated environment fallback; a vault credential rotates live without a
restart, and the move order and SQLite residue notes are in
[provider-credentials.md](design/provider-credentials.md). A new key is never
set through `/v1/admin/config`.

Registration applies `required` to auth and config fields alike and refuses an
enabled definition whose required field has no value, naming the definition, the
field and the API-key variable to set when the missing field is the credential. Section 3 of
`docs/design/declarative-integrations.md` states the rule and its exemptions: a
loopback endpoint supplies a required `api_key`, and a `base_url` or `api_key`
held by the definition's named settings group also counts as supplied. The loader refuses
`required: true` where nothing could enforce it: on `display_name`, `locality`
and any name the adapter's settings model owns (for example `verify_tls`), which
always hold a value, and on a `kind: media` definition, whose built-in adapter
checks no required value. `base_url` and `api_key` keep the flag because a
definition whose named settings group supplies neither can still lack one.

An enabled `openai` definition with no key exits 3 at startup.

The shipped `lmstudio` definition is ready to enable: test the endpoint with
`POST /v1/admin/integrations/lmstudio/verify`, then set
`"providers": {"lmstudio": true}` in `/v1/admin/config`. Its endpoint defaults to
`http://127.0.0.1:1234/v1`, its locality is `local`, and it needs no key. The
definition and its README live in `integrations/inference/lmstudio/`. Its tuning
defaults come from the definition's `config`; because it names no legacy group,
the `openai` section does not tune it. To use another loopback base URL, set
`integration_endpoints.lmstudio` in `/v1/admin/config`. Use an override
definition to change locality or tuning.

The shipped `llamacpp` definition is ready to enable: test the endpoint with
`POST /v1/admin/integrations/llamacpp/verify`, then set
`"providers": {"llamacpp": true}` in `/v1/admin/config`. Its endpoint defaults
to `http://127.0.0.1:9931/v1`, its locality is `local`, and it needs no key
unless the server runs with `--api-key`. The definition defaults to port 9931; if
your server listens elsewhere, set the matching loopback base URL in
`integration_endpoints.llamacpp`. The definition and its README live in
`integrations/inference/llamacpp/`.

The shipped `anthropic` definition is ready to enable once its key is set. Run a
connection test, then set `"providers": {"anthropic": true}` in
`/v1/admin/config`. Its endpoint defaults to `https://api.anthropic.com`; use
`integration_endpoints.anthropic` to point it elsewhere. The key resolves from
the managed vault first, then the deprecated environment fallback
`INFERENCE_INTEGRATIONS_ANTHROPIC__API_KEY`, and the adapter sends it in
`x-api-key` with the `anthropic-version` header. The definition and its README
live in `integrations/inference/anthropic/`. The adapter maps the system prompt
to one top-level field and tool traffic to content blocks. It does not advertise
structured output, seed, token penalties, log probabilities, message names or
reasoning, so a request that needs one is rejected.

At startup the service loads the shipped integration catalog through
`shipped_catalog()`, then the override directory named by
`INFERENCE_INTEGRATIONS_PATH`, validates every definition, and registers the
enabled inference providers. `/v1/health` reports the content hash of the merged
catalog as `catalog_hash`, so an added or changed definition changes it. A bad
definition stops startup with the file and field named.

The override directory is optional. Unset uses the documented per-user
location, so dropping a file there is enough; an empty value reads no overrides
at all. The rest of the rule:

- A missing default directory is silent. It means this installation has no
  overrides.
- A missing configured path is a warning, because someone asked for it.
- A configured path that exists but is not a directory stops startup, with the
  path named.
- A path that contains the shipped catalog is a warning, and no overrides are
  read. Re-reading the shipped files as overrides would report every shipped
  definition as an override.

The startup log line names the count from each directory and every definition
read from the override, because nothing else in the service says where a
definition was read from. The
directory is environment-only: it is never stored in SQLite and never shown by
`/v1/admin/config`. A definition there must name an adapter this build knows, so
adding a provider reuses a shipped adapter (`openai-compatible` or `anthropic`);
a new adapter is code, not configuration. A settings group is a configuration
section, not an adapter id.

Provider health reports are cached briefly; concurrent callers still share a single
in-flight probe when caching is disabled with `0`. Health and model discovery use
their own short timeouts, so a hung server cannot make `/v1/health`, provider
metadata, or startup wait for the 300-second inference timeout.

### Database, authentication and admin API

The service creates `data/inference.db` (or `INFERENCE_DATABASE_PATH`) with WAL mode,
a versioned schema and owner-only permissions where the platform supports them. That
covers the database file at `0600`, the WAL and SHM files, which are created `0600`
before SQLite opens them so a write is never briefly readable by others, and the
database directory, which is created or tightened to `0700` when it holds nothing but
the database. A directory holding other files is left alone and named in a warning
that suggests a dedicated directory, the working directory is never chmodded even when
it holds only the database, and a directory or file that cannot be restricted is
reported at startup. Windows applies an explicit owner-only DACL, with inheritance
removed, to the database, WAL, SHM and rollback-journal files when they are created
and on each open. The Windows directory keeps its existing ACL, because changing it
could affect unrelated files.

The file stores one runtime-configuration document, API-key hashes and direct
runtime diagnostic occurrences, and no inference output or provider key. Schema
version 3 adds `diagnostic_occurrences` for errors owned by the inference HTTP
boundary (direct `/v1/inference`, admin and startup failures); workflow-step
occurrences remain host-owned and are not written here. Occurrences use the
30-day / 50,000-row retention and are queryable through
`GET /v1/admin/diagnostics/occurrences` under the `admin` scope, with fields
redacted before storage and at the response boundary. The runtime also lists
matching ids for exact host/runtime de-duplication and aggregates fingerprint
groups in SQL for the host fingerprint view and diagnostics bundle. Managed provider API keys
live in the encrypted vault under `data/secrets/`; the process environment is a
deprecated fallback. Stored documents are sanitized on load and the admin API
rejects a key value. Protect the database like a credential store because it
holds key hashes and runtime settings. A corrupt or invalid stored document fails
startup with the offending setting named, and it must be fixed by editing the file or
restoring a backup: startup happens before the admin API can serve a request. `data/`
is ignored by Git.

Authentication is opt-in, but the bind address is coupled to it: a host other than
`127.0.0.1`, `::1` or `localhost` - including a machine's LAN hostname - makes the
service a network service, so startup is refused unless `INFERENCE_AUTH_ENABLED=true`
and TLS is configured, directly or through `INFERENCE_TRUST_PROXY_TLS=true`; a
warning is logged when it does start. Independently of the setting, authentication-off requests from a client
whose address is not loopback are refused with `403 forbidden`, so a launcher that
binds wide by accident is not silently exposed. Loopback keeps the anonymous
default.

While authentication is off, a request must also send a `Host` header that names
this machine (`127.0.0.1`, `[::1]` or `localhost`, with any port); any other name
is refused with `400 invalid_host`. A browser keeps sending the attacker's name
when DNS rebinding points it at `127.0.0.1`, so this check keeps such a page out
of the anonymous admin API. The rule applies to every authentication-off request.
With authentication on, the key gate protects every sensitive route except the
public `/v1/health` probe, and a TLS proxy may present its own name.

With `INFERENCE_AUTH_ENABLED=true` and an empty key table,
set `INFERENCE_AUTH_BOOTSTRAP_TOKEN` (at least 16 characters) for the first start.
The token is stored with PBKDF2-HMAC-SHA256 and a per-record salt, so a copied
database does not allow a fast offline guess, and it can be used as an admin Bearer
token. A bootstrap row written by an older version keeps a fast SHA-256 digest; it
still authenticates and is upgraded to the slow hash on its next successful use.
Generated keys are high-entropy and stay on a fast SHA-256 digest.
Once any key exists the bootstrap value is ignored; create further keys through the
API. If authentication is enabled and no key can be loaded, startup fails with an
actionable error rather than exposing the service. Revoking every key locks out the
API; keep a recovery key or remove the database after backing it up.

Keys carry scopes: `read` (providers, models, capabilities, metrics),
`inference` (read plus inference, streaming, load and unload), and `admin`
(everything, including configuration and key management). `GET /v1/health` remains
public for liveness probes from this machine; while authentication is off, a probe
from a non-loopback client is refused like every other request. There is no separate
static `INFERENCE_API_TOKEN`: the scoped keys replace it.

Missing, unknown and revoked tokens all return the same `401 unauthorized` envelope
with `WWW-Authenticate: Bearer`; an authenticated key without the required scope gets
`403 forbidden`. Tokens are returned once when a key is created and are never logged
or exposed again.

The reusable .NET client sends a configured `CronusFlow:Inference:BearerToken` as
`Authorization: Bearer <token>` on every request, so CronusFlow works unchanged when
authentication is enabled. The token is never logged.

The client accepts a plaintext `http` base address only for a loopback host
(`localhost`, `127.0.0.0/8`, `::1`), where prompts never leave the machine. A
remote engine must use `https`; `InferenceServiceOptions.Validate()` rejects
`http` to any other host at startup. The host sets one validated runtime
endpoint for inference, media and workflow steps (`CronusFlow:Inference`);
point it at a remote runtime with an `https` base address and a bearer key.

`GET /v1/admin/config` shows `********` for a set `openai.api_key`, so a
provider key is never returned. Provider keys resolve from
the managed vault and then the deprecated environment fallback; the stored
document does not hold them.

The same response carries `integrations`: one read-only entry per inference
definition, with the definition id, the adapter, the display name, whether it is
enabled, its base URL, whether the definition accepts an API key, whether a key
is set, its source and locality. These
values come from the definition, the managed `providers` map and the runtime
document, so `PUT /v1/admin/config` does not take them; each entry says
`api_key_set` and `api_key_source` (`managed`, `environment` or `unset`), never
the key itself. Each entry also reports `restart_required` and a non-secret
`warning` when a managed credential hides an environment credential. A vault
credential change applies live and reports `restart_required: false`; a vault
change made by another process reports `restart_required: true` until restart.
Resolving a credential from the environment logs one non-secret deprecation
warning per definition; it never logs the value.

Endpoint and other runtime settings resolve at startup. A changed runtime setting
needs a restart, and the entries do not notice the change before then.
`integrations` is `null` when the process was started with explicit providers
instead of the catalog, because no definition settings were resolved; an empty
list is therefore never a stand-in for "not known here".

The same response carries `media_integrations`: one read-only entry per keyed
media definition (`deepgram-aura-2`, `openai-images`, `together-images`) with
its definition id, adapter, display name, whether a key is set, `api_key_source`
(`managed`, `environment` or `unset`), `restart_required` and `warning`. It never
returns a key. Media entries stay separate from `integrations` because media
definitions are not inference providers and have no `providers` enablement
entry.
`PUT /v1/admin/config` accepts a partial document: only the fields you send change, at
every level, so sending one provider setting leaves its siblings alone. `null` clears
an optional setting. An unknown key inside a provider section or a price entry is
rejected instead of silently dropped. A list, the free-form `pricing.models` map or
the `providers` map is replaced whole, so removing an entry means sending the map
without it. Plaintext key values are still rejected in `/v1/admin/config` with
`invalid_request` and the setting path; use the credential endpoint for managed
keys. The placeholder and `null` are accepted as no-ops and never written. The
validated result is stored complete, so `GET` immediately returns exactly what
took effect and the environment cannot put a cleared setting back. Both
operations require the `admin` scope; an update reports `restart_required` only
when the persisted values differ from the running ones. Precedence stays: a stored
value wins for non-secret settings, and provider keys come from the managed vault
and then the environment. Concurrent updates are last-write-wins: there is no
revision check, so read, change and write from one place.

## Contracts and capabilities

`contracts/` contains Pydantic models only. Requests and responses are provider-neutral:
`InferenceRequest`, `InferenceResponse`, `StreamChunk`/`StreamEvent`, `ModelInfo`,
`ProviderInfo`, `HealthReport`, `ResourceInfo`, `ErrorDetail`.

Capabilities are an **open set of identifiers**, not fixed booleans:

```json
"capabilities": {"values": ["chat", "streaming", "text_generation"]}
```

`CapabilitySet` accepts any identifier and preserves ones this service does not know,
so adding a capability is additive for the C# client and for future providers. The
`Capability` enum lists the identifiers this service currently understands; it is not a
closed wire schema. **Nothing is claimed by default**, and a request that needs a
capability the selected model does not advertise is rejected with HTTP 400
`capability_not_supported` — never silently ignored.

Self-contradictory requests are rejected before execution (422 `invalid_request`):
`tool_choice: "required"` without `tools`, and `model` together with `selection`
(selection used to be ignored whenever a model was named). Provider-level `values`
follow the latest successful model discovery: nothing is claimed before the first
model list, model-specific features disappear when their model does, and an empty
model list clears the provider capabilities. When per-model capability gating is
enabled, optional features are claimed only for the models an operator enables in
configuration, so a model is described as supporting stop sequences, JSON object
output or message names only when that claim is configured for it.

The OpenAI-compatible model list reports no per-model features, so each model entry
repeats the provider-wide set and says so in its notes. That entry is a claim for the
chat contract, not a probe of that model, and the provider notes say the same. A model
that rejects a claimed feature returns its own error, which is surfaced.
`/v1/capabilities` lists the union of these claims and has no note field, so read the
provider and model entries for that caveat.

A value the selected model cannot honour is rejected, never silently dropped:
`max_tokens` above the model's advertised maximum returns 400 `invalid_request`, and
`seed`/`top_k` on a model that does not advertise them returns 400
`capability_not_supported`.

The same strict check (`require_request_supported`) runs in the service and at every
adapter boundary, so a direct provider call cannot bypass it. Tool conversation history
and message names are rejected unless the model advertises `tool_calling` /
`message_names`; streaming rejects tools and structured output. The
OpenAI-compatible adapter raises a protocol error when a `json_object` request comes
back as non-JSON instead of returning text labelled as structured output. When the
definition allows `json_schema`, it wraps a bare schema in the named envelope OpenAI
requires; otherwise it rejects `json_schema` locally. `top_k` is always rejected, and
`reasoning` or message names are available only when enabled by per-model
configuration. Anthropic has its own adapter and a smaller set; see
`integrations/inference/anthropic/README.md`.

| Capability | OpenAI-compatible |
|---|---|
| `text_generation`, `chat` | yes |
| `streaming` | yes (SSE) |
| `stop_sequences` | yes; per model when per-model gating is on |
| `seed` | yes when per-model gating is off; no when on |
| `top_k` | no (rejected, not dropped) |
| `structured_output` | yes; per model when per-model gating is on, and `json_schema` only when the definition allows it |
| `tool_calling` | yes, non-streaming only; per model when per-model gating is on |
| `message_names` | no; per model opt-in when per-model gating is on |
| `penalties` | yes when per-model gating is off; no when on |
| `model_loading` | no (the provider owns its models) |
| `reasoning` | no; per model opt-in when per-model gating is on |
| `logprobs` | yes when per-model gating is off; per model opt-in when on; bounded to 64 tokens × 8 alternatives |

### Wire contract for the .NET client

- **OpenAPI 3.1.0, pinned:** FastAPI/Pydantic v2 emit JSON Schema 2020-12, so the
  document is intentionally 3.1 rather than a version string pasted onto 3.0-
  incompatible schemas. Generate the C# client with Kiota, which supports 3.1; NSwag's
  3.1 support is partial and is not the supported generation path for this artifact.
- **Contract version:** `CONTRACT_VERSION` is also the OpenAPI `info.version`, so the
  generated client is named and versioned by the wire contract. `/v1` is the major
  compatibility boundary: bump `CONTRACT_VERSION` and add a new route namespace only
  for a breaking schema change (a removed or renamed field, a narrower type, a new
  required field). Additive response fields keep the version; C# clients must tolerate
  unknown response fields. `/v1/health.version` remains the service build version.
- **Generated client shape:** nullable scalars are emitted as JSON Schema type arrays
  (`"type": ["string", "null"]`), which Kiota maps to `string?`, instead of
  `anyOf: [T, null]`, which produces one wrapper class per field. `$ref` nullables keep
  `anyOf` because a reference cannot carry a type array. `StreamEvent` is published in
  `components` and referenced by the streaming operation's 200 response, but Kiota only
  emits models reachable from a JSON media type, so it does **not** generate that frame
  DTO. The C# client mirrors the frame shape by hand and pins it against `openapi.json`
  in a contract test. `scripts/kiota_smoke.py` generates and compiles the client from
  the committed document.
- **64-bit counts:** byte counts, model sizes and token-adjacent counts publish
  `"format": "int64"` in the schema. Without it a generated client maps them to 32-bit
  integers, which cannot represent a real 30B model (~17 GB). The JSON value and the
  Python types are unchanged; only the published metadata is more precise.
- **Correlation id:** one id per request. The service accepts `x-request-id` (bounded to
  `[A-Za-z0-9._:-]{1,128}`) or generates `req_<uuid>`; a body `request_id` overrides
  both. The same value appears in the response `x-request-id`, the log context, the
  non-streaming `request_id`, and every stream frame. A malformed incoming header is
  replaced rather than logged. Workflow step calls carry the host request id as
  `trace_id` and bind `run_id`, `step_id`, `attempt`, `project_id`, `workflow_id` and
  `workflow_version` for the whole step call; provider `request_id` stays provenance.
- **Rolling upgrades:** requests reject unknown fields (`extra="forbid"`), so a newer
  client sending a field the deployed server does not know receives 422. Deploy the
  server before any client that uses a new request field; a client is never rolled
  forward first. The workflow step schema has its own compatibility version in
  `/v1/health` at `details.workflow_step_contract_version`. The host requires
  workflow step contract `1.1.0` (any compatible `1.x` runtime) and wire contract
  `1.0.0`. If the runtime is older, `/api/health/ready` reports `runtime` as
  `degraded` with the required and reported versions, and `diagnostics` shows the
  same detail. A run checks this contract before it sends a step and fails
  early with the same version mismatch. Upgrade the host and runtime together. Response objects may gain fields without a version bump, and clients
  must ignore unknown ones; capability identifiers are an open string set, so new
  capability names are additive. Closed enums are the exception: a new `finish_reason`,
  `status`, `role`, `state` or `response_format` value can fail to deserialize in an
  already-deployed C# client, so treat a response enum addition as breaking — bump
  `CONTRACT_VERSION` and add a route namespace — unless every deployed client is known
  to parse unknown values defensively.
- **Namespaced:** every route is served under `/v1`, so a future `/v2` can run beside a
  deployed client instead of breaking it.
- **Error envelope:** every declared non-2xx JSON operation response references
  `ErrorResponse` (`error` plus `contract_version`), including 422 validation failures
  instead of FastAPI's default `HTTPValidationError`. `/v1/health` is the exception on
  503 because its body is the health report itself. Runtime-owned operational failures
  may include an optional `diagnostic_events` array; workflow step responses keep
  their existing string `diagnostics` array and add optional `diagnostic_events` for
  structured occurrences. Both additions are backward-compatible.
- **Request extensions:** `RequestExtensions` explicitly recognizes `trace_id` (bound
  into logs and echoed in non-streaming response metadata). Unknown extension keys are
  rejected (422 `invalid_request`), so forward compatibility is a new optional field
  plus the code that honours it, never a free-form bag. Unknown top-level fields are
  rejected too, so typos stay visible. A request field can only be used once the server
  that accepts it is deployed (see **Rolling upgrades** above).
- **Repository compatibility policy:** contract versions, the deprecation and
  support windows, storage migration rules and the changelog process are in
  [Compatibility, deprecation and release notes](compatibility.md).
- **Checked-in OpenAPI document:** `openapi.json` is generated, committed and diffed by a
  test — the C# client is generated from an artifact under review, not from a running
  server.

Regenerate the artifact after any contract or route change:

```bash
.venv/Scripts/python scripts/export_openapi.py
```

Generate a C# client from the checked-in document and compile it as an opt-in
contract smoke test (requires the .NET SDK and NuGet access):

```bash
.venv/Scripts/python scripts/kiota_smoke.py
```

The reusable C# client lives in `dotnet/`; see
[`dotnet/README.md`](../dotnet/README.md) for its structure, generation command and
test matrix. Its generated project is committed, and CI
regenerates it from this document and fails on any drift.

## Provider integration

Adapters are integrated without knowing about each other. `InferenceProvider` is the
only shared surface; each adapter has a private `client.py` that contains every
engine-specific detail (imports, wire format, error vocabulary). The service layer does
not import an engine.

### Empty provider replies

A reply with no text and no tool calls is a completion when `finish_reason` is `length`
or `content_filter`. A token cap or a provider content filter can stop the model before
it writes anything, and the caller receives that reason instead of an error. A
structured-output request still fails in that case, because it has no JSON object to
parse. An empty reply whose reason is `stop` or absent is a protocol error, because it
hides a provider fault.

### Errors

Each adapter maps its engine's failures onto one hierarchy in
`contracts/exceptions.py` (`provider_unavailable`, `provider_timeout`,
`provider_authentication_failed`, `provider_protocol_error`, `provider_error`,
`provider_resource_exhausted`, `context_length_exceeded`, ...). The API returns a stable
envelope:

```json
{"error": {"code": "provider_error", "message": "The inference provider failed", "provider_id": "openai", "model_id": "gpt-4o-mini", "retryable": false, "details": {}}, "contract_version": "1.0.0"}
```

Upstream bodies, stack traces and provider messages that may contain paths are logged,
not returned. Every declared error status is described by the same `ErrorResponse`
schema in `openapi.json`. Admission rejections are `429` with that envelope, a
`Retry-After` header in whole seconds, and `details.reason` of `queue_full` or
`wait_timeout`. Oversized bodies are `413` `request_too_large`.

## API

All routes are served under `/v1`, including the generated document and the
interactive docs. `/v1/openapi.json` is the generated document;
the committed `openapi.json` is the same schema. Swagger UI is at `/v1/docs`
and ReDoc at `/v1/redoc`. While authentication is enabled the three document
routes do not exist and answer 404; they are served again when authentication is
off.

| Method | Path | Notes |
|---|---|---|
| GET | `/v1/health` | 200 healthy/degraded, 503 when no provider is available; includes `contract_version`, the merged catalog `catalog_hash`, and `details.workflow_step_contract_version` |
| GET | `/v1/providers` | Descriptors with capabilities, health, resources |
| GET | `/v1/providers/{provider_id}` | 404 `provider_not_found` |
| GET | `/v1/providers/{provider_id}/models` | `?refresh=true` bypasses the cache; concurrent refreshes coalesce unless invalidation supersedes the discovery |
| GET | `/v1/models` | `?provider_id=`, `?refresh=` |
| GET | `/v1/models/{model_id}` | Accepts `model`, `provider:model`, `provider/model` |
| POST | `/v1/providers/{provider_id}/models/{model_id}/load` | Loads or warms a model; returns refreshed metadata |
| POST | `/v1/providers/{provider_id}/models/{model_id}/unload` | Releases a model; 204 on success, `capability_not_supported` for engines that own their process |
| GET | `/v1/capabilities` | Aggregated provider/model capability report, plus every media engine and why an optional one is absent |
| POST | `/v1/inference` | `InferenceRequest` → `InferenceResponse` |
| POST | `/v1/inference/stream` | Server-Sent Events; request failures are 4xx, failures after the 200 arrive as an `error` event |
| POST | `/v1/media/generate` | `MediaRequest` → `MediaResponse`; images, speech, music, sound effects and video with engine/model/seed/licence provenance |
| POST | `/v1/workflow/steps/execute` | Run one resolved workflow step and return its outputs or a typed failure; requires the `inference` scope. A step that declares a connection binding must carry a host-signed capability token matching the run, step, attempt, project, connection and operation |
| POST | `/v1/workflow/artifacts` | Store raw bytes (`application/octet-stream`) as a workflow artifact with `?media_type=`; returns the relative artifact reference; requires the `inference` scope |
| GET | `/v1/workflow/artifacts/{artifact_id}` | Return one stored workflow artifact's bytes with its media type and an ETag; 404 when missing, 400 when the id is malformed, 500 when stored bytes are corrupt; requires the `inference` scope |
| GET | `/v1/metrics` | Prometheus text exposition |
| GET | `/v1/auth/me` | Key id, name and scopes for the calling token |
| GET | `/v1/admin/config` | Persisted runtime configuration with secrets redacted, plus each inference definition's endpoint, health route, verification state and declared `public_config` fields |
| PUT | `/v1/admin/config` | Validate and persist the supplied runtime settings; omitted ones stay stored. Refuses `providers.<id>: true` until the endpoint has passed verification and rejects plaintext provider keys |
| POST | `/v1/admin/integrations/{integration_id}/verify` | Send the definition's health route once with the live credential; an HTTP 200 with a compatible response body records a 24-hour pass. An optional `base_url` tests an endpoint before it is saved |
| GET | `/v1/admin/connections/{connection_id}/credential` | Read whether the vault holds a secret for one user connection; returns non-secret status only and requires the `admin` scope |
| PUT | `/v1/admin/connections/{connection_id}/credential` | Set `{"api_key": "..."}` in the vault or remove it with `{"api_key": null}`; write-only, returns non-secret status, applies live without a restart and requires the `admin` scope |
| POST | `/v1/admin/connections/{connection_id}/verify` | Resolve the user connection's vault secret and send the definition's declared health route; returns a non-secret pass/fail summary and never returns or logs the secret |
| GET | `/v1/admin/diagnostics/occurrences` | Direct runtime diagnostic occurrences with filters (`since`, `until`, `severity`, `category`, `boundary`, `run_id`, `step_id`, `provider_id`, `integration_id`, `fingerprint`, `trace_id`, `limit`, `offset`); requires the `admin` scope and returns redacted allowlisted fields only |
| GET | `/v1/admin/diagnostics/occurrences/{occurrence_id}` | Read one redacted direct-runtime diagnostic occurrence; 404 when missing and requires the `admin` scope |
| GET | `/v1/admin/diagnostics/occurrence-ids` | Matching runtime occurrence ids for exact merged paging and de-duplication; accepts the same filters as the occurrence list and requires the `admin` scope |
| POST | `/v1/admin/diagnostics/fingerprints/query` | Aggregated runtime fingerprint groups with optional id exclusions, accepting the occurrence filters plus `limit` (max 500); requires the `admin` scope |
| PUT | `/v1/admin/integrations/{integration_id}/credential` | Set `{"api_key": "..."}` in the managed vault or remove it with `{"api_key": null}`; write-only, returns non-secret status, applies live without a restart, and clears the provider's verification pass |
| PUT | `/v1/admin/integrations/connections/{organization_id}/{connection_id}/secret` | Set or remove one Operations integration connection secret with `{"secret": "..." | null}` in the managed vault; requires the `admin` scope, audits `integration.secret.updated`, and returns only non-secret set/removed status |
| POST | `/v1/admin/integrations/connections/{organization_id}/{connection_id}/secret/resolve` | Resolve one Operations integration connection secret for host inbound verification or action dispatch only; requires the `admin` scope, never logs the value, and fails closed when the entry is missing or unavailable |
| GET | `/v1/admin/keys` | Key metadata without hashes or plaintext |
| POST | `/v1/admin/keys` | Create a key; the plaintext token appears once in the response |
| DELETE | `/v1/admin/keys/{key_id}` | Revoke a key; 204 on success |

When authentication is enabled, all routes except `/v1/health` require a Bearer
key, and the document routes are not served at all.
Use `Authorization: Bearer <token>`; a missing or invalid token never falls back to
anonymous access.

### Speech engines

Speech is served through the same media contract. `fake-speech` is always available
for tests and stores a deterministic WAV tone. The real local engine, `kokoro`
(Kokoro-82M, Apache 2.0), joins the catalog when its optional packages are
installed manually and its `KPipeline` class imports. Kokoro is not a project
extra: its dependency tree is large and unpinned, and Kokoro 0.9.x requires
Python <3.13. Use Python 3.11 or 3.12; `numpy` is already a runtime dependency:

```bash
.venv/Scripts/python -m pip install kokoro soundfile
```

`POST /v1/media/generate` with `modality: "speech"`, `text`, `engine: "kokoro"`,
`voice_id` (for example `af_heart`) and parameters `speed` (0.5-2), `pitch`
(-12 to 12 semitones) and `loudness_dbfs` (-40 to -5) synthesizes the line with no
network access, applies pitch by resampling, normalizes RMS level, and returns a mono
16-bit WAV with its duration. An unknown Kokoro voice is a `400`; a synthesis failure
is a `502`. Provenance records the engine, model `kokoro-82m`, licence, voice and
parameters, so the orchestrator never performs audio processing. One pipeline
stays loaded per language code for the life of the engine, so a dialogue pays the
model load once per language, not once per line.

Deepgram Aura-2 is available as an explicit hosted quality pass only when its
credential is set in the managed vault or through
`INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY` (or its `__TOKEN` alias). The
old `DEEPGRAM_API_KEY` fallback was removed in issue #706 and is ignored. The
environment variable is a deprecated fallback after managed migration; store
the key in the vault, check the media status or make a test request, then unset
the old variable. Deepgram joins the catalog as `deepgram-aura-2`, declares
`execution: hosted` and records Deepgram's terms as the output licence; an
unnamed speech request stays ambiguous rather than falling back to a paid
service. It needs an explicit `voice_id` such as `aura-2-thalia-en`. The
orchestrator must name the engine to use it. The hosted adapter sends
`Authorization: Token <key>`.

A hosted media provider can join the catalog from a definition alone. The
`rest` adapter sends one synchronous POST, builds the body from a closed
builder and reads the result with one path. `openai-images` is the first such
definition. It joins only when
`INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY` is set; a missing key is an
unavailable row in `GET /v1/capabilities`, not a startup failure.

The optional `ace-step` music engine joins the catalog only when `diffusers`
provides `AceStepPipeline`. A `diffusers` install without that pipeline class does
not advertise the engine, so it is never offered as a choice that can only fail.

Both local optional engines ask the same availability check. When one cannot
run, the service logs the reason once, as the catalog is built: the package is
not installed (`INFO`), or an installed package is missing its pipeline class or
a dependency (`WARNING`). The hosted engine reports a missing
`INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY`. The same short reasons are
returned in the `media_engines`
list of `GET /v1/capabilities`; the underlying error text stays in the log, never
on the wire. A missing engine is therefore visible in the log and in the report
instead of only as a `404` when the first request names it. The check imports an
installed package while the catalog is built, so that import moves from the first
request to startup.

Inference request:

```json
{
  "model": "openai:gpt-4o-mini",
  "messages": [{"role": "user", "content": "Hello"}],
  "parameters": {"temperature": 0.2, "max_tokens": 128, "stop": ["\n\n"]}
}
```

Send `model` or `selection`, never both. `max_tokens` must stay within the selected
model's advertised maximum. `extensions` accepts only explicitly recognized keys
(`trace_id`); anything else is rejected. Omit `model` to let the selection service choose; supply `selection` to
constrain it.

`selection` supports `required_locality` and `preferred_locality` (`local`,
`cloud`, `unknown`), plus `objective` (`balanced`, `quality`, `cost`, `latency`),
`model_scores` and `min_quality_score`. Scores are measurements supplied by the
caller; the service does not invent quality, price or latency. A quality objective
with a minimum excludes unscored models rather than falling back to a cheaper one.

`parameters.include_reasoning`, `parameters.include_logprobs` and
`parameters.top_logprobs` are opt-in and capability-gated. A response keeps reasoning
in `output.reasoning`, separate from `output.text`, and returns bounded token log
probabilities in `output.logprobs`.

Streaming emits one SSE event per frame:

```text
event: metadata
data: {"type":"metadata","request_id":"req_...","provider_id":"openai","model_id":"gpt-4o-mini",...}

event: delta
data: {"type":"delta","delta":"Hel","index":0,...}

event: done
data: {"type":"done","finish_reason":"stop","usage":{...},...}
```

Requests are resolved and validated before the stream starts, so an unknown model, an
unadvertised capability, or an unsupported parameter returns the same 404/400 JSON
error envelope as `/v1/inference` — the status code means the same thing on both
endpoints. Once the response has started (`200` plus `text/event-stream`), a failure
arrives as a terminal `error` event carrying the same normalized detail object as the
JSON error envelope, so clients must dispatch on the event type as well as the status.
Each `data:` line is a `StreamEvent`, published in the OpenAPI components for client
generation.

## Model selection

`ModelSelectionService` filters then ranks, with every score component recorded in the
candidate's `reasons`:

1. Provider availability (health), unless disabled.
2. Required capabilities, derived from the request shape and parameters.
3. Minimum context window, maximum model size, hardware fit (only when the provider
   reports both a memory requirement and free memory).
4. Load state, preferred models, preferred providers, context headroom, capability
   breadth.

There is no speculative performance prediction or automatic optimisation. Bare model ids
that exist on more than one provider are reported as ambiguous rather than guessed.

## Admission control

A local engine serves one generation at a time, which is what it advertises through
`max_concurrency`. `InferenceService` enforces that advertisement with one gate per
provider, so the service cannot pile requests onto an engine whose own queue it does
not control. `MediaService` enforces the same bound in front of every media engine,
using the `max_concurrency` the engine advertises (one for a local engine that keeps
one model or pipeline resident):

- Capacity is the provider's or engine's advertised `max_concurrency`, read when its
  gate is created.
- At most `admission_queue_depth` requests wait for a slot, and a waiter gives up
  after `admission_wait_seconds`; both are in `/v1/admin/config`.
- A rejected request receives `429` `admission_rejected` with a `Retry-After` header and
  `details.reason` of `queue_full` or `wait_timeout`, instead of timing out behind a
  generation that may run for minutes.
- A stream holds its slot until its last frame or until the client disconnects.
- A media request holds the engine's slot for the whole generation, so a busy local
  engine cannot load a second pipeline; it waits within the same queue or gets the
  same `429` `admission_rejected` with `details.engine_id` naming the engine. An
  unknown engine is still a `404` before any slot is taken. The hosted
  `deepgram-aura-2` engine also advertises one slot: this service does not know the
  provider's quota, so it never opens more than one request per engine process.
- Text inference and media engines have separate gates, so a busy media engine never
  blocks a text request.

## Request limits

Ingress is bounded before a prompt reaches an engine or a log line:

- Request bodies above `max_request_bytes` (default 1 MiB) are rejected with
  `413` `request_too_large` before parsing. `Content-Length` is checked first, and a
  receive counter covers chunked uploads that declare no length.
- A request carries at most 256 messages, and each message `content` is at most 100,000
  characters. Both limits are published in the OpenAPI schema as `maxItems` /
  `maxLength`; a larger request is a 422 `invalid_request`.
- `request_id` and `trace_id` are capped at 128 characters, and `request_id` is
  restricted to `[A-Za-z0-9._:-]` because it is echoed into headers and logs.

## Testing

```bash
.venv/Scripts/python -m pytest
```

CI installs `requirements-ci.txt`, which pins every dependency including transitive
ones, instead of resolving `pyproject.toml`; a new upstream release therefore cannot
change a gate's outcome. Every entry also carries the sha256 of each artifact
published for that version, and CI installs the file with `--require-hashes`, so a
substituted upload cannot install either. The .NET solution commits a
`packages.lock.json` beside each project and restores in locked mode in CI, and each
workflow action is pinned to a commit SHA rather than a movable tag. The
`hatchling` build backend and its transitive dependencies are pinned and
hash-verified in `requirements-build.txt`; CI installs that lock with
`--require-hashes` and builds with `--no-isolation`. Running the service installs
`requirements-runtime.txt`; the optional MCP gateway also needs
`requirements-mcp.txt` (`mcp==2.3.0` plus the runtime set). To reproduce CI's
environment, install `requirements-ci.txt` instead of the `dev` extra; it includes
the MCP SDK. The HTTP adapters (`openai-compatible` and `anthropic`) are tested
against an `httpx.MockTransport` stub that follows the documented API; the suite
makes no live call. The live LM Studio run is recorded under Known limitations.
Regenerate and commit all five locks after changing dependencies or
`[build-system].requires`:

```bash
.venv/Scripts/python scripts/lock_requirements.py
```

Covered without a GPU or any inference engine:

- provider registration, lookup, lifecycle, duplicate/unknown providers
- provider construction and discovery failure isolation
- model discovery, caching/refresh, qualified and ambiguous references
- capability aggregation and enforcement
- admission control: capacity from the provider or media engine, bounded queue, wait
  timeout, and `429` + `Retry-After` over HTTP for both inference endpoints and for
  media generation
- request limits: body size including chunked uploads, message count, content length,
  and the `request_id`/`trace_id` bounds
- normal inference and streaming (metadata/delta/done, usage, finish reasons)
- unsupported capabilities, invalid requests, provider unavailable, provider errors
- model selection filtering/ranking and hardware-fit exclusion
- the shared HTTP client and OpenAI-compatible adapter settings against
  `httpx.MockTransport` (models, chat, SSE, error mapping, health states)
- concurrency exclusivity: a generation timeout cannot overlap a second generation, and
  `shutdown()` cannot deadlock behind one
- stream cancellation and bounded shutdown: a timed-out or closed stream leaves no
  non-daemon thread, shutdown returns even while a generation is stuck, and a paused
  client does not hold the engine lock once generation has finished
- the full REST surface under `/v1` including SSE and Prometheus output
- the checked-in `openapi.json` against the live application schema
- the CI dependency lock against `pyproject.toml`'s version ranges, offline
- the stdio MCP gateway against a fake host: configuration, discovery, tools,
  resources, templates, prompt, confirmation flow, error mapping, artifact
  content limits and log redaction
- two-provider integration flows

## Endpoint verification

A provider is enabled only after its configured endpoint passes a connection
test. The test runs in this service, not in the client:

- `POST /v1/admin/integrations/{id}/verify` sends the `health` route the
  definition declares (`GET`), with the adapter's protocol and credential.
- An optional `{"base_url": "..."}` body tests an endpoint before it is saved.
- HTTP 200 records a pass only when the response body matches the declared
  probe: a model-list route must return a JSON object with a `data` array of
  objects, and a dedicated health route must return a JSON object with status
  `ok`. A wrong or empty body is `provider_protocol_error`. Any non-200 answer
  is a typed provider error. Neither records a pass; a `503` while an engine
  loads is not a pass.
- A pass is tied to the endpoint, health route and whether the credential was
  sent, and expires after 24 hours. The running service keeps probing provider
  health; after expiry `GET /v1/admin/config` shows `verified: false`, and the
  operator runs Test connection again before enabling, moving or restarting.
- `PUT /v1/admin/config` refuses `providers.<id>: true` until a pass describes
  the endpoint and route the document would leave in place. A legacy settings
  group's own `enabled` flag and a group `base_url` change follow the same rule.
- Changing `integration_endpoints.<id>` clears an older pass. A provider that
  is already enabled must be disabled before its endpoint moves.
- Setting or removing a managed credential clears the provider's pass
  immediately. A later enable or endpoint move needs a new pass.
- The host Settings page exposes provider endpoint, credential, Test connection
  and Enable controls through the host provider routes.
- The pass is stored in SQLite and survives a restart inside the 24-hour
  window. Startup does not treat a stale or missing pass as valid: an enabled
  HTTP provider without a fresh, matching, credential-bearing pass (where a key
  is configured) is not registered. The service still starts and logs a
  warning naming the provider and reason, so the operator can test the
  connection again and restart. This also covers a definition whose health
  route changed or a provider enabled by editing the stored document.
- `GET /v1/admin/config` reports `base_url`, `health_route`, `verified` and
  `verified_at` for each definition.

The endpoint an operator chooses lives in `integration_endpoints`:

```json
{"integration_endpoints": {"lmstudio": "http://127.0.0.1:1234/v1"}}
```

It wins over the named settings group's `base_url`, which wins over the
definition's `endpoint.default`. Startup does not call a provider to decide
whether to start; it checks the stored pass instead and skips any enabled HTTP
provider that does not have a fresh, matching pass.

### Live provider acceptance

The opt-in harness is `scripts/live_provider_acceptance.py`. It uses the running
service and its configured provider credentials; the harness itself reads only
the service token from `CRONUSFLOW_LIVE_INFERENCE_TOKEN` and never prints
secrets, prompts or media bytes. It runs only cases explicitly selected with
`CRONUSFLOW_LIVE_TEXT_PROVIDER` and `CRONUSFLOW_LIVE_TEXT_MODEL`,
`CRONUSFLOW_LIVE_IMAGE_ENGINE`, `CRONUSFLOW_LIVE_SPEECH_ENGINE` and
`CRONUSFLOW_LIVE_MUSIC_ENGINE`. Missing configuration is reported as `skipped`;
skipped runs do not satisfy live acceptance. JSON evidence records the date,
commit, service context, provider/model, endpoint/protocol, request parameters,
pass/fail and latency/usage. Set provider credentials in the service
environment or managed vault before starting it; do not put keys in command
arguments or evidence files. See
[Live provider and media acceptance](reports/live-provider-acceptance.md).

## MCP stdio gateway

The optional MCP gateway is a separate process in this Python distribution,
started with `python -m inference.mcp`. It uses the official MCP SDK v2.3.x and
protocol revision `2026-07-28` over stdio. It opens no socket, writes only MCP
JSON-RPC to stdout, and sends redacted logs to stderr. It is not installed by
default.

Install the pinned optional set, the hashed build backend and the package into
the Python runtime that will launch the gateway:

```bash
python -m pip install --require-hashes -r requirements-mcp.txt
python -m pip install --require-hashes -r requirements-build.txt
python -m pip install --no-deps --no-build-isolation .
```

For a development checkout, install the hashed CI lock with
`python -m pip install --require-hashes -r requirements-ci.txt`, install the
hashed build backend with `python -m pip install --require-hashes -r
requirements-build.txt`, then install the package with
`python -m pip install -e . --no-deps --no-build-isolation`. The hatchling
build backend and its transitive dependencies are hash-verified in
`requirements-build.txt`. `requirements-mcp.txt` is the hashed deployment lock
and `requirements-ci.txt` includes the extra and the test tooling. The full client
setup, service-identity guidance and packaged smoke test are in the
[MCP gateway setup](install-and-upgrade.md#optional-mcp-gateway).

| Variable | Default | Meaning |
| --- | --- | --- |
| `CRONUSFLOW_MCP_HOST_URL` | `http://127.0.0.1:5180` | Host base URL. Only `http://` or `https://`; no credentials, query or fragment. |
| `CRONUSFLOW_MCP_TOKEN` | unset | Bearer token forwarded to the host on every request. Required for `https://` and non-loopback URLs. Optional only for loopback `http://` in local mode. |
| `CRONUSFLOW_MCP_CA_BUNDLE` | unset | Optional CA certificate file for a Network mode host with a local CA. TLS verification stays on. |
| `CRONUSFLOW_MCP_MAX_ARTIFACT_BYTES` | `10485760` | Maximum artifact content returned as a tool result or resource. |
| `CRONUSFLOW_MCP_REQUEST_TIMEOUT_SECONDS` | `30` | Timeout for ordinary host calls. |
| `CRONUSFLOW_MCP_ARTIFACT_TIMEOUT_SECONDS` | `60` | Timeout for artifact content reads. |

Configuration comes from the environment only. Tokens are never accepted as
command-line flags or tool arguments. Plain `http://` to a non-loopback host is
refused, redirects are not followed, and proxies from the environment are
ignored. Logs redact the token, bearer values and host paths.

The gateway maps MCP tools to host `/api` routes: `list_workflows`,
`get_workflow`, `list_projects`, `get_project`, `list_runs`, `get_run`,
`create_project`, `start_run`, `cancel_run`, `list_run_artifacts` and
`get_artifact`. It also serves workflow, project, run and project-scoped
artifact resources with resource templates, and the generic `run_workflow`
prompt. `start_run` and `cancel_run` require explicit user confirmation through
the MCP input-required flow and fail closed when the client cannot ask the user.

Security limits: the gateway never opens the host databases, reads a workflow
catalog or executes workflow steps. Host RBAC, organization and project
isolation, scopes and audit stay authoritative. There are no admin,
installation, approval or review-decision tools, and `approve` is not needed.
Workflow and artifact text is untrusted data. Text and JSON artifacts return
text, binary artifacts return base64 blob content under the byte cap, and an
over-limit artifact returns metadata plus a clear error. The stdio gateway has
no HTTP listener. In Network mode the host exposes Streamable HTTP `/mcp` with
OAuth 2.1/PKCE and a loopback-only adapter bridge that receives a short-lived
`/api` delegation per request; see
[Network security mode](security-network-mode.md#remote-mcp-endpoint-and-oauth).

## Branch and pull request workflow

`main` is protected by the ruleset **Protect main**. Every change lands through a pull
request:

1. Branch from an up-to-date `main` and push the branch.
2. Open a pull request. The ruleset requires `Python tests`, `OpenAPI drift`
   and `C# client` (the last also builds the solution and runs the stub-server
   and contract tests). The same run also executes `Ruff`,
   `Dependency audit`, `Python tests (Windows)`, `UI`, `Package build` and the
   `Package smoke` jobs; they are not required checks, but a red one is a
   regression to fix before merging.
3. Keep the branch current with `main`; the ruleset requires a pull request to be
   tested against the latest `main` before it can merge.
4. Merge once the run is green. No approving review is required (solo repository), and
   deletions and force pushes to `main` are blocked.

A push to a feature branch does not start CI: the pull request does, and a merge to
`main` builds the merged commit once. Repository admins are on the ruleset's bypass
list, so they are exempt from all of these rules and can push to `main` directly; every
other account must use a pull request.

## Adding a provider

### A definition for an existing adapter

If the provider speaks an adapter this build already has (`openai-compatible`,
which OpenAI, LM Studio and llama.cpp use, or `anthropic` for the Messages API),
add a definition only:

1. Add `integrations/inference/<id>/integration.yaml` with the adapter, endpoint,
   auth, capabilities and the five tuning values in `config`
   (`max_tokens_field`, `json_schema_supported`, `degraded_on_503`,
   `per_model_capabilities`, `excluded_model_patterns`).
2. Add the README in the shape `scripts/check_integration_docs.py` expects.
3. Set a credential in the managed vault (or the deprecated
   `INFERENCE_INTEGRATIONS_<ID>__API_KEY` fallback) if it needs one, test the
   endpoint with `POST /v1/admin/integrations/<id>/verify`, and enable it with a
   `providers` entry in `/v1/admin/config`.

No Python change is required. At startup the definition registers one provider
whose id is the definition id. `openai-compatible` is the adapter for an
OpenAI-compatible server such as LM Studio.

The catalog is the only registration path. A provider that no definition names
is never built. The shipped `openai` definition names its settings group with
`legacySettings`, which is a compatibility source for enablement and adapter
tuning. Its address and display name apply only when the operator set them in
`/v1/admin/config`; locality follows the effective endpoint.
The runtime document is the only source for enablement and tuning. The table
of groups is keyed by group name in `providers/registration.py`, not by
definition id, and an override definition may not name one.

### A value that differs between machines

A definition may point at a runtime value instead of hard-coding it:

```yaml
endpoint:
  default: "${settings.openai.base_url}"
config:
  - {name: timeout, default: "${settings.openai.request_timeout_seconds}"}
```

`${settings.dotted.path}` reads one scalar runtime setting. A `${NAME}`
reference may read the environment only when `NAME` ends in `_API_KEY` or
`_TOKEN`; any other environment reference stops the load with the rule named. A
reference may appear in `endpoint.default`, a `config[].default` or a non-secret
`auth.fields[].default`, and nowhere else.

A reference with no value stops startup and names the definition, the field and
the reference. A reference may not read a secret setting - keys resolve from
the managed vault or the deprecated `INFERENCE_INTEGRATIONS_<ID>__API_KEY`
environment path (or the legacy settings path).

A definition's literal default, or the value its reference supplied, is applied
over the adapter's settings group only where the operator did not set that
field. An explicit operator value always wins; a stored null reads as unset. A
list-valued setting (for example `openai.tool_capable_models`) can be set by a
literal list default, but a `${...}` reference still supplies one scalar. The full rules are in
[`docs/design/declarative-integrations.md`](design/declarative-integrations.md)
§13.

### A new adapter

1. Create `providers/<id>/` with `client.py` (the only engine-specific code) and
   `adapter.py` implementing `InferenceProvider`.
2. Advertise capability identifiers truthfully per model; advertise nothing the
   adapter does not honour.
3. Add the adapter's settings model (the `anthropic` adapter's is
   `AnthropicSettings`), register it as the spec's `settings_group`, and feed it
   from the definition's `config`. A shipped definition that must keep operator
   tuning in `/v1/admin/config` can instead name a legacy group with
   `legacySettings`, as `openai` does.
4. Add a factory to `src/inference/providers/registration.py` and bind it to the
   adapter's spec in `ADAPTER_REGISTRY`, keyed by the definition's `adapter`
   id. The import check refuses metadata and factories that do not match.
5. Add adapter tests with a fake runtime/transport.

No contract, service or API change is required.

## Known limitations

- **A definition-added provider shares its adapter's tuning.** The environment
  covers the credential only. The five wire values above come from the
  definition's `config`; other tuning, such as timeouts, TLS and concurrency,
  comes from the adapter's settings model. For `openai-compatible` that is the
  `openai` section in `/v1/admin/config`; `anthropic` has no section, so its model
  defaults decide. A second provider on the same adapter shares it. A definition can supply a scalar or a list of literal
  strings; a `${...}` reference still supplies one scalar.
- **Live provider and media acceptance is opt-in and not yet recorded with
  credentials.** The OpenAI-compatible adapter has been exercised against a
  local LM Studio; llama.cpp, Anthropic and the hosted media adapters are not
  live-tested in normal CI. OpenAI's own account behaviour, model limits and
  the `json_schema` envelope are checked against the stub transport and the
  published contract only. Run `scripts/live_provider_acceptance.py` with real
  credentials to record the required text, image, speech and music run; a
  skipped run leaves the live acceptance criterion open. See
  [Live provider and media acceptance](reports/live-provider-acceptance.md).
- **llama.cpp and Anthropic live runs remain to do.** Their definitions follow
  the documented contracts: llama.cpp port 9931, `/v1/health` status `ok`,
  `max_tokens`, `json_schema` and OpenAI-shaped errors; Anthropic `v1/messages`,
  `v1/models`, `x-api-key`, `anthropic-version`, content blocks and SSE event
  names. The automated tests use stub transports, so treat the first live run
  as the check of request, response and health-body shapes.
- Authentication is opt-in and there is no request-rate limiter. A non-loopback bind
  is refused without authentication and remote clients are refused while it is off, but
  any local process still shares the machine's quota. A limiter is deliberately not
  built: its identity (API key or client address) and limits are a product decision,
  and admission control already caps concurrent generations. Keep the service behind the
  .NET application or a trusted network. The SQLite file contains runtime settings
  and API-key hashes, not provider keys, so protect it like a credential store.
- Runtime configuration is applied at startup. The admin API persists changes but
  reports `restart_required: true`.
- The .NET client attaches a key only when `CronusFlow:Inference:BearerToken` is set;
  a caller using the generated Kiota client directly must add the header itself.
- No batching, persistent queues or multi-tenant scheduling: those belong to the C#
  orchestrator, not to inference infrastructure.
