# Python Inference Provider Layer

> Detailed README for the inference service. For the project overview, see
> [StoryForge](../README.md). Paths and commands in this document are relative to the
> repository root.

Provider-independent inference infrastructure for a larger production system whose
primary application is C#/.NET. This service receives inference requests, executes them
through a selected inference engine, and returns results. It deliberately owns **no**
production state, story/character data, episode management or workflow orchestration.

**Milestone 1 (this codebase):** complete common contracts, a working FastAPI service,
provider and model discovery, capability advertisement, basic model selection, and an
automated test suite that needs no GPU and no inference engine. AirLLM runs in
process. Colibri, OpenAI and LM Studio share one OpenAI-compatible HTTP adapter;
Colibri's engine facts live in its settings group, not in a second adapter. Colibri
and the shared adapter have been exercised against live servers (LM Studio for the
hosted shape), and the automated suite uses stub transports with no key or network.
See [Live engine validation](#live-engine-validation).

## Layout

```text
python-inference/
    pyproject.toml
    README.md
    openapi.json                 # generated wire contract for the C# client
    scripts/export_openapi.py    # regenerates openapi.json
    scripts/colibri_smoke.py     # live Colibri health/model/inference/streaming check
    src/inference/
        __init__.py
        main.py                  # app factory + lifespan + entrypoint
        contracts/               # Pydantic data contracts (no engine code)
            models.py  requests.py  responses.py  capabilities.py
            exceptions.py  version.py
        providers/
            base.py              # InferenceProvider ABC + parameter/capability checks
            registry.py           # provider lookup and lifecycle
            airllm/  adapter.py, client.py
            openai_compatible/ adapter.py, client.py, verification.py
        services/
            inference_service.py  # resolve → validate → load → execute → normalize
            model_registry.py     # cached model discovery + reference resolution
            provider_discovery.py # provider construction + descriptor aggregation
            capability_service.py # capability aggregation and enforcement
            model_selection.py    # filter-and-rank selection
            container.py          # composition root (also the test injection point)
        api/  routes.py, schemas.py, dependencies.py, cors.py, limits.py
        configuration/ settings.py, runtime.py
        security/ __init__.py            # Bearer authentication and scopes
        storage/ database.py, config.py, keys.py
        monitoring/ logging.py, metrics.py
    tests/
        unit/  integration/  mocks/
```

The workspace root is the `python-inference` project root.

### Deliberate structural additions

Three small additions beyond the requested tree, each with a reason:

1. `services/model_selection.py` — section 6 asks for a model-selection service; a
   separate module keeps `inference_service.py` focused on execution.
2. `services/container.py` — one composition root. It is also the injection point that
   lets the whole API be tested with mock providers.
3. `GET /metrics` — `monitoring/metrics.py` is required, and this is the only way to
   consume the counters it records. It is a plain Prometheus exposition endpoint and is
   not part of the inference contract.

No contract, endpoint shape or provider boundary was changed.

## Quick start

```bash
python -m venv .venv
# Windows (Git Bash):
#   .venv/Scripts/python -m pip install --require-hashes -r requirements-runtime.txt
#   .venv/Scripts/python -m pip install -e . --no-deps
# macOS/Linux: use .venv/bin/python for the same two commands.
# The second command adds the package itself; the build backend is pinned in
pyproject.toml. Add the `dev` extra (see README) when you also want the test
tooling.

# on macOS/Linux use .venv/bin/python in place of .venv/Scripts/python
.venv/Scripts/python -m uvicorn inference.main:app --host 127.0.0.1 --port 8080
# or, which binds INFERENCE_HOST / INFERENCE_PORT
.venv/Scripts/python -m inference.main
```

A non-loopback bind is a network service: startup is refused unless
`INFERENCE_AUTH_ENABLED=true`, and while authentication is off the service also
refuses requests from any client that is not on this machine. Keep the uvicorn
`--host` flag and `INFERENCE_HOST` in agreement; only the setting can be checked
at startup. Peer addresses come from the socket, so leave `--forwarded-allow-ips`
unset: it would let a client claim a loopback peer.

Run the tests:

```bash
.venv/Scripts/python -m pytest
```

No provider is required: with no configuration, both providers register as unavailable
and `/v1/providers` explains why. Mock providers are used by the tests.

### Colibri live smoke test

With `coli serve` running, verify the live engine without starting the Python service:

```bash
.venv/Scripts/python scripts/colibri_smoke.py
```

The script checks `GET /health`, `GET /v1/models`, non-streaming
`POST /v1/chat/completions`, and the same endpoint with `stream: true`. It exits 0 only
when all four checks pass. A stream must return at least one data frame with delta
content and then close cleanly; whether the engine sent the `[DONE]` terminator is
reported but not required, matching the Colibri provider's behaviour. Use `--base-url`,
`--model`, `--api-key`, or `--timeout` to override the defaults; without `--model`, it
uses the first discovered model. The base URL defaults to
`INFERENCE_COLIBRI_BASE_URL`, then `http://127.0.0.1:8000`.

### Local engine setup (Colibri and AirLLM)

`scripts/engines.py` is an operator script, kept outside `src/`, for installing,
starting, stopping and checking the two locally validated engines. It pins the
versions that were tested on this machine; `install` never downloads model
weights unless `--download-models` is passed, and that flag still requires an
interactive `download` confirmation (or `--yes`).

| Engine | Pin | Model |
|---|---|---|
| Colibri | `v2.3.0` Windows x86_64, SHA-256 `541ea0a8f268ef6eabfb73a579123a9180ffdabe3b8a47c8c449c4d1883fec7b` | `inkling2-mini-iq2` (9.1 GB), API id `inkling-2-mini-colibri` |
| AirLLM | `4.0.1`, torch `2.5.1+cu121`, transformers `4.49.0`, accelerate `1.2.1` | `qwen25-15b-instruct` -> `Qwen/Qwen2.5-1.5B-Instruct` |

Install the engine runtime only:

```bash
.venv/Scripts/python scripts/engines.py install colibri
.venv/Scripts/python scripts/engines.py install airllm
```

Fetch weights explicitly after reviewing the source and size:

```bash
.venv/Scripts/python scripts/engines.py install colibri --download-models
.venv/Scripts/python scripts/engines.py install airllm --download-models
# Non-interactive: --download-models --yes
```

The Colibri install puts the pinned release in `--colibri-home`
(default `C:/tools/colibri`) and verifies its SHA-256. `--download-models` runs
`coli setup --model inkling2-mini-iq2 --backend vulkan --no-start` into
`--colibri-models` (default `C:/colibri-models`). The AirLLM install creates
`.venv` if needed, installs the pinned dependency set in the order that repairs
AirLLM's unpinned requirements, and verifies `torch.cuda.is_available()`.

Prefetching is the only download path the default configuration permits, and it
still requires `--download-models`. `start` never loads weights, and a request
naming an AirLLM model that was not prefetched is refused with an error naming
this remedy rather than fetching gigabytes from Hugging Face. The two explicit opt-ins are a prefetch
(`install airllm --download-models`) and an on-demand load: either
`INFERENCE_AUTO_LOAD_MODELS=true` for every request, or
`POST /v1/providers/airllm/models/<model_id>/load` for one model.

```bash
# Start and check the Colibri engine on 127.0.0.1:8000.
.venv/Scripts/python scripts/engines.py start colibri
.venv/Scripts/python scripts/engines.py status colibri

# AirLLM is in-process: this starts the Python service on 127.0.0.1:8098.
# Starting it does not load weights, and unprefetched models are refused
# unless INFERENCE_AUTO_LOAD_MODELS=true is set.
.venv/Scripts/python scripts/engines.py start airllm
.venv/Scripts/python scripts/engines.py status airllm

# Check both, then stop only the processes this script started.
.venv/Scripts/python scripts/engines.py status
.venv/Scripts/python scripts/engines.py stop all
```

`start` waits for the engine's health endpoint, and `status` checks `/health` or
`/v1/health` plus `/v1/models`. `status` exits 0 only when every selected engine
is healthy; `--json` prints the same information for tooling. PIDs and logs live
in `.engine-state/`, which is gitignored. `stop` uses the recorded PID and its
process tree, so it does not kill an engine started outside the script.

Known traps encoded by the script:

- Colibri `start` always sets `COLI_VULKAN=1` and
  `COLI_VK_SHADERS=<colibri-home>/shaders`. Without the first, `coli serve` logs
  that Vulkan stays unused and falls back to CPU. The shipped CUDA DLL requires
  compute 8.0+; the validated RTX 2080 SUPER is compute 7.5, so Vulkan is the
  supported backend.
- Colibri `/health` can report `gpus: 0` and `vram_total_gb: 0.0` while Vulkan is
  active. `status` treats that as a warning and looks for the Vulkan line in the
  log rather than declaring the engine unhealthy.
- AirLLM's own requirements pull a CPU torch wheel and transformers 5.x, which
  fails on import. The install order ends by repinning torch
  `2.5.1+cu121`, transformers `4.49.0` and accelerate `1.2.1`; `status` reports
  any drift.
- Only Qwen2.5-1.5B is validated here. 0.5B fails with
  `tensor a (32) must match tensor b (28)`, and 3B decodes at about 0.07
  tokens/s. AirLLM is integration-only on this machine.

## Configuration

Configuration has two layers. On first start, every runtime setting is read from
environment variables (a `.env` file in the working directory is also read) and
written to a local SQLite database. On later starts the stored document wins;
environment variables only fill values that are absent. Copy `.env.example` to
`.env` for the first start, then manage runtime settings through
`/v1/admin/config` or by recreating the database.

Stored documents carry a `config_version`. A version 1 document was written while
`auto_load_models` still defaulted to `true`, so that stored value recorded a
default rather than a decision: it is dropped once on the first read after the
upgrade, the environment (or the new `false` default) decides the setting, and the
upgraded document is written back. A value chosen through `/v1/admin/config` is
kept from then on. The service logs the one-time re-derivation.

Infrastructure values stay in the environment and are never stored:

| Variable | Default | Meaning |
|---|---|---|
| `INFERENCE_DATABASE_PATH` | `data/inference.db` | SQLite file for runtime settings and API-key hashes, in a dedicated directory; empty keeps environment-only mode |
| `INFERENCE_HOST` / `INFERENCE_PORT` | `127.0.0.1` / `8080` | Bind address; a non-loopback host requires authentication or startup is refused |
| `INFERENCE_LOG_LEVEL` / `INFERENCE_LOG_JSON` | `INFO` / `false` | Logging. `CRITICAL`, `ERROR`, `WARNING`, `INFO`, `DEBUG` and `NOTSET` are accepted; `NOTSET` logs everything in Python and starts uvicorn at `debug` |
| `INFERENCE_AUTH_ENABLED` | `false` | Require Bearer API keys |
| `INFERENCE_AUTH_BOOTSTRAP_TOKEN` | unset | Seeds the first admin key when the key table is empty; ignored afterwards |
| `INFERENCE_INTEGRATIONS_PATH` | `%APPDATA%\StoryForge\integrations` on Windows, `~/.config/storyforge/integrations` elsewhere | Directory read after the shipped catalog, holding definitions an operator added or replaced; empty reads no overrides |

The remaining settings below are persisted in SQLite. Changing one through the API
requires a restart because providers are constructed during startup.

| Variable | Default | Meaning |
|---|---|---|
| `INFERENCE_SERVICE_NAME` | `python-inference` | Name reported by `/v1/health` |
| `INFERENCE_MODEL_CACHE_TTL_SECONDS` | `30` | Model-list cache |
| `INFERENCE_PROVIDER_HEALTH_CACHE_SECONDS` | `2` | Provider health-report cache; concurrent probes share one request |
| `INFERENCE_AUTO_LOAD_MODELS` | `false` | Opt in to loading a NOT_LOADED model before inference; an AirLLM load can download multi-gigabyte weights |
| `INFERENCE_EXPOSE_METRICS` | `true` | Enable `GET /v1/metrics` |
| `INFERENCE_CORS_ALLOWED_ORIGINS` | `[]` | JSON array of allowed origins; empty leaves CORS disabled |
| `INFERENCE_ADMISSION_QUEUE_DEPTH` | `2` | Waiters allowed behind a busy engine before `429` |
| `INFERENCE_ADMISSION_WAIT_SECONDS` | `5` | Longest a waiter stays queued before `429` |
| `INFERENCE_ADMISSION_RETRY_AFTER_SECONDS` | `5` | `Retry-After` value (seconds) sent with a `429` |
| `INFERENCE_MAX_REQUEST_BYTES` | `1048576` | Largest accepted request body, checked before parsing |
| `INFERENCE_AIRLLM_ENABLED` | `true` | Register the AirLLM provider |
| `INFERENCE_AIRLLM_MODELS` | `[]` | JSON array of model entries (see below) |
| `INFERENCE_AIRLLM_DEVICE` | unset | e.g. `cuda:0`; unset lets AirLLM choose |
| `INFERENCE_AIRLLM_COMPRESSION` | unset | `4bit` or `8bit` |
| `INFERENCE_AIRLLM_LAYER_SHARDS_PATH` | unset | AirLLM shard cache directory |
| `INFERENCE_AIRLLM_HF_TOKEN` | unset | Hugging Face token for gated models |
| `INFERENCE_AIRLLM_GENERATION_TIMEOUT_SECONDS` | `600` | Generation timeout, including time spent queued behind another request |
| `INFERENCE_AIRLLM_LOAD_TIMEOUT_SECONDS` | `900` | Model load and unload timeout, including queue wait |
| `INFERENCE_PRICING_MODELS` | `{}` | Price book, keyed by `provider:model`, model, or wildcard; values have `input_per_million_tokens` and `output_per_million_tokens` |
| `INFERENCE_COLIBRI_ENABLED` | `true` | Register the Colibri provider |
| `INFERENCE_COLIBRI_BASE_URL` | unset | `coli serve` root, e.g. `http://127.0.0.1:8000` |
| `INFERENCE_COLIBRI_API_KEY` | unset | Bearer token, if `COLI_API_KEY` is set |
| `INFERENCE_COLIBRI_DISPLAY_NAME` | `Colibri` | Display name in provider descriptors |
| `INFERENCE_COLIBRI_REQUEST_TIMEOUT_SECONDS` | `300` | HTTP/stream read timeout |
| `INFERENCE_COLIBRI_HEALTH_TIMEOUT_SECONDS` | `2` | Short health-probe timeout, independent of inference |
| `INFERENCE_COLIBRI_DISCOVERY_TIMEOUT_SECONDS` | `5` | Model-list timeout used by discovery and startup |
| `INFERENCE_COLIBRI_CONNECT_TIMEOUT_SECONDS` | `5` | TCP connect timeout, capped by the shorter probe timeouts |
| `INFERENCE_COLIBRI_TOOL_CAPABLE_MODELS` | `[]` | fnmatch patterns for tool-capable models |
| `INFERENCE_COLIBRI_STOP_SEQUENCE_CAPABLE_MODELS` | `[]` | fnmatch patterns for models verified to honour a stop list |
| `INFERENCE_COLIBRI_STRUCTURED_OUTPUT_CAPABLE_MODELS` | `[]` | fnmatch patterns for models verified to return a JSON object |
| `INFERENCE_COLIBRI_MESSAGE_NAME_CAPABLE_MODELS` | `[]` | fnmatch patterns for models whose template uses message `name` |
| `INFERENCE_COLIBRI_REASONING_CAPABLE_MODELS` | `[]` | fnmatch patterns for models that return separate reasoning content |
| `INFERENCE_COLIBRI_LOGPROB_CAPABLE_MODELS` | `[]` | fnmatch patterns for models that return token log probabilities |
| `INFERENCE_COLIBRI_VERIFY_TLS` | `true` | Verify TLS certificates for an `https://` Colibri endpoint |
| `INFERENCE_OPENAI_ENABLED` | `false` | Register the hosted OpenAI-compatible provider |
| `INFERENCE_OPENAI_BASE_URL` | `https://api.openai.com/v1` | Base URL including the API version; `https` is required unless the host is loopback (`127.0.0.1`, `::1`, `localhost`) |
| `INFERENCE_OPENAI_API_KEY` | unset | Bearer token for a remote API; optional for a loopback endpoint, which sends no `Authorization` header |
| `INFERENCE_OPENAI_DISPLAY_NAME` | `OpenAI` | Display name in provider descriptors |
| `INFERENCE_OPENAI_LOCALITY` | `cloud` | `local` or `cloud`; explicit deployment posture, never inferred from the base URL |
| `INFERENCE_OPENAI_REQUEST_TIMEOUT_SECONDS` | `300` | HTTP and stream read timeout |
| `INFERENCE_OPENAI_DISCOVERY_TIMEOUT_SECONDS` | `10` | Model-list timeout used by discovery and startup |
| `INFERENCE_OPENAI_HEALTH_TIMEOUT_SECONDS` | `10` | Health-probe timeout, independent of inference and discovery |
| `INFERENCE_OPENAI_CONNECT_TIMEOUT_SECONDS` | `5` | TCP connect timeout, capped by the shorter probe timeout |
| `INFERENCE_OPENAI_VERIFY_TLS` | `true` | Verify TLS certificates |
| `INFERENCE_OPENAI_MAX_CONCURRENCY` | `8` | Concurrent requests this service sends to the hosted API |
| `INFERENCE_OPENAI_EXCLUDED_MODEL_PATTERNS` | non-chat families | fnmatch patterns hidden from the chat catalogue (embeddings, audio, image, moderation and similar); set to `[]` to list everything |
| `INFERENCE_OPENAI_PER_MODEL_CAPABILITIES` | `false` | Claim the base set plus only the features a model's pattern matches, instead of the whole chat contract |
| `INFERENCE_OPENAI_MAX_TOKENS_FIELD` | `max_completion_tokens` | The request field that carries the output token cap; set `max_tokens` for an older server |
| `INFERENCE_OPENAI_JSON_SCHEMA_SUPPORTED` | `true` | Whether a `json_schema` response format is verified; when false the request is refused |
| `INFERENCE_OPENAI_DEGRADED_ON_503` | `false` | Whether a 503 on the health route means degraded instead of unhealthy |

The OpenAI-compatible provider is off by default because a remote endpoint is
metered. With a key it lists the account's models. A loopback endpoint may use
plain `http` and needs no key, so a local server such as LM Studio can be used:
set `INFERENCE_OPENAI_ENABLED=true`,
`INFERENCE_OPENAI_BASE_URL=http://127.0.0.1:1234/v1` and
`INFERENCE_OPENAI_LOCALITY=local`. A remote endpoint without a key is reported as
unhealthy and never sends a request. A key sent over plain `http` is not
encrypted, so leave it unset unless the local server needs one. The provider does
not load or unload models. Its definition lives in `integrations/inference/openai/`.

Colibri, OpenAI and LM Studio share this adapter. The Colibri group is the same
settings model with engine defaults: per-model capability gating on, `max_tokens`
as the output cap field, no `json_schema` verification, a 503 on the health route
means degraded, concurrency 1 and no hidden catalogue entries. All four wire
settings above exist in the `INFERENCE_COLIBRI_*` group too.

### Catalog-driven providers

Every enabled `inference` definition in the catalog registers one provider, whose
id is the definition id. For a new definition, its endpoint, name and
`endpoint.local` flag supply the default address, display name and locality; the
legacy ids keep their existing groups. Runtime values use this block:

| Setting | Default | Meaning |
| --- | --- | --- |
| `INFERENCE_INTEGRATIONS_<ID>__ENABLED` | `false` for a new definition | Register the provider |
| `INFERENCE_INTEGRATIONS_<ID>__BASE_URL` | the definition endpoint | Endpoint override |
| `INFERENCE_INTEGRATIONS_<ID>__API_KEY` | unset | Bearer token; optional for a loopback endpoint |
| `INFERENCE_INTEGRATIONS_<ID>__DISPLAY_NAME` | the definition `name` | Display name in descriptors |
| `INFERENCE_INTEGRATIONS_<ID>__LOCALITY` | `local` if `endpoint.local`, else `cloud` | Deployment posture, never inferred |

`<ID>` is the definition id in upper case with `-` replaced by `_`, for example
`INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED`. Two underscores separate the id from
the field, so the ids `a` and `a-b` cannot collide. The block is read from the
process environment, not from the `.env` file. An unknown field under the prefix
is a startup error, so a typo cannot be ignored.

The ids `airllm`, `colibri` and `openai` keep their existing settings groups and
tuning; the generic block overrides the values above that the adapter uses. An
in-process definition has no endpoint, so it rejects `__BASE_URL`, `__API_KEY`
and `__LOCALITY`. A new definition is disabled until its `__ENABLED` is true. A
definition whose adapter has no factory is skipped with a warning. A factory
that fails is logged and skipped. The block is not stored in the runtime
configuration store and is not part of the configuration API.

Registration applies `required` to auth and config fields alike and refuses an
enabled definition whose required field has no value, naming the definition, the
field and the environment variable to set when the
`INFERENCE_INTEGRATIONS_<ID>__*` block carries that field. Section 3 of
`docs/design/declarative-integrations.md` states the rule and its exemptions: a
loopback endpoint supplies a required `api_key`, and a `base_url` or `api_key`
held by the id's settings group also counts as supplied. The loader refuses
`required: true` where nothing could enforce it: on `display_name`, `locality`
and any name the adapter's settings model owns (for example `verify_tls`), which
always hold a value, and on a `kind: media` definition, which is not registered
yet. `base_url` and `api_key` keep the flag because an id whose settings group
supplies neither can still lack one.

The shipped AirLLM definition marks `models` optional, so a start with no models
is legal and reports degraded instead of failing. An enabled `openai` definition
with no key exits 3 at startup.

The shipped `lmstudio` definition is ready to enable: set
`INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED=true`. Its endpoint defaults to
`http://127.0.0.1:1234/v1`, its locality is `local`, and it needs no key. The
definition and its README live in `integrations/inference/lmstudio/`. Adapter
tuning for it comes from `INFERENCE_OPENAI_*`.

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
adding a provider reuses `airllm`, `colibri` or `openai-compatible`; a new
adapter is code, not configuration.

Provider health reports are cached briefly; concurrent callers still share a single
in-flight probe when caching is disabled with `0`. Colibri health and model discovery
use their own short timeouts, so a hung server cannot make `/v1/health`, provider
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
reported at startup. It
stores one runtime-configuration document and API-key hashes, and no inference output.
Back up the file if the configuration and keys matter to you. A corrupt or invalid
stored document fails startup with the offending setting named, and it must be fixed by
editing the file or restoring a backup: startup happens before the admin API can
serve a request. `data/` is ignored by Git.

Authentication is opt-in, but the bind address is coupled to it: a host other than
`127.0.0.1`, `::1` or `localhost` - including a machine's LAN hostname - makes the
service a network service, so startup is refused unless `INFERENCE_AUTH_ENABLED=true`,
and a warning is logged when it does start. Independently of the setting, authentication-off requests from a client
whose address is not loopback are refused with `403 forbidden`, so a launcher that
binds wide by accident is not silently exposed. Loopback keeps the anonymous
default.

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

The reusable .NET client sends a configured `StoryForge:Inference:BearerToken` as
`Authorization: Bearer <token>` on every request, so StoryForge works unchanged when
authentication is enabled. The token is never logged.

The client accepts a plaintext `http` base address only for a loopback host
(`localhost`, `127.0.0.0/8`, `::1`), where prompts never leave the machine. A
remote engine must use `https`; `InferenceServiceOptions.Validate()` rejects
`http` to any other host at startup.

`GET /v1/admin/config` redacts `airllm.hf_token`, `colibri.api_key` and
`openai.api_key` as `********`.

The same response carries `integrations`: one read-only entry per inference
definition, with the definition id, the adapter, the display name, whether it is
enabled, its base URL, whether a key is set, and its locality. These values come
from the definition and the environment, so `PUT /v1/admin/config` does not take
them; each entry says `api_key_set`, never the key itself.

The integration entries are the values resolved at startup. A changed
`INFERENCE_INTEGRATIONS_*` variable needs a restart, and neither the entries nor
`restart_required` notice the change before then. `integrations` is `null` when the
process was started with explicit providers instead of the catalog, because no
definition settings were resolved; an empty list is therefore never a stand-in for
"not known here".
`PUT /v1/admin/config` accepts a partial document: only the fields you send change, at
every level, so sending one provider setting leaves its siblings and its stored secret
alone. `null` clears an optional setting. An unknown key inside a provider section, a
catalogue entry or a price entry is rejected instead of silently dropped. A list or the
free-form `pricing.models` map is replaced whole, so removing an entry means sending
the map without it. The validated result is stored complete, so `GET` immediately
returns exactly what took effect and the environment cannot put a cleared setting
back; sending the placeholder back preserves the stored secret, while `null` clears
it. Both operations require the `admin` scope; an update reports `restart_required`
only when the persisted values differ from the running ones. Precedence stays: a
stored value wins, an absent key comes from the environment (or the field default) at
startup. Concurrent updates are last-write-wins: there is no revision check, so read,
change and write from one place.

AirLLM model catalogue example:

```json
[
  {
    "model_id": "qwen3-32b",
    "reference": "Qwen/Qwen3-32B",
    "display_name": "Qwen3 32B (AirLLM)",
    "context_window": 4096,
    "max_output_tokens": 256,
    "parameter_count": 32000000000,
    "memory_requirement_bytes": 8000000000
  }
]
```

AirLLM has **no model registry and no HTTP API**; `reference` is a Hugging Face repo id or
a local checkpoint path. The catalogue is therefore configuration, not discovery. This
service does not pretend otherwise.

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
(selection used to be ignored whenever a model was named). Colibri's provider-level
`values` follow the latest successful model discovery: nothing is claimed before the
first model list, model-specific features disappear when their model does, and an
empty model list clears the provider capabilities. Optional Colibri features are
gated per model by configuration, so a model is described as supporting stop
sequences, JSON object output or message names only when an operator has enabled that
claim for it.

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
`message_names`; streaming rejects tools and structured output; and AirLLM rejects
`top_p`/`top_k` unless `temperature` is positive, because it would otherwise decode
greedily and drop them. Colibri raises a protocol error when a `json_object` request
comes back as non-JSON instead of returning text labelled as structured output. The
hosted adapter wraps a bare `json_schema` in the named envelope OpenAI requires, and
rejects `reasoning`, `top_k` and message names locally.

| Capability | AirLLM | Colibri | OpenAI-compatible |
|---|---|---|---|
| `text_generation`, `chat` | yes (tokenizer chat template, plain transcript fallback) | yes | yes |
| `streaming` | yes (`transformers.TextIteratorStreamer`) | yes (SSE) | yes (SSE) |
| `stop_sequences` | no | per model, opt-in via configuration | yes (a model may reject) |
| `seed`, `top_k` | yes | no (rejected, not dropped) | seed yes; `top_k` rejected |
| `structured_output` | no | per model, opt-in; JSON object only (`json_schema` rejected) | yes; `json_object` and `json_schema` |
| `tool_calling` | no | per model, opt-in via configuration (also gates tool history) | yes, non-streaming only |
| `message_names` | no | per model, opt-in via configuration | no (rejected) |
| `penalties` | no | no (Colibri refuses token penalties) | yes (a model may reject) |
| `model_loading` | yes | no (the Colibri process owns its model) | no (the provider owns its models) |
| `reasoning` | no | per model, opt-in via configuration and surfaced only on request | no (rejected) |
| `logprobs` | no | per model, opt-in via configuration; bounded to 64 tokens × 8 alternatives | yes; bounded the same way |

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
  replaced rather than logged.
- **Rolling upgrades:** requests reject unknown fields (`extra="forbid"`), so a newer
  client sending a field the deployed server does not know receives 422. Deploy the
  server before any client that uses a new request field; a client is never rolled
  forward first. Response objects may gain fields without a version bump, and clients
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
  503 because its body is the health report itself.
- **Request extensions:** `RequestExtensions` explicitly recognizes `trace_id` (bound
  into logs and echoed in non-streaming response metadata). Unknown extension keys are
  rejected (422 `invalid_request`), so forward compatibility is a new optional field
  plus the code that honours it, never a free-form bag. Unknown top-level fields are
  rejected too, so typos stay visible. A request field can only be used once the server
  that accepts it is deployed (see **Rolling upgrades** above).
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

The two engines are integrated without knowing about each other. `InferenceProvider` is
the only shared surface; each adapter has a private `client.py` that contains every
engine-specific detail (imports, wire format, error vocabulary). Neither adapter imports
the other, and the service layer imports neither engine.

### Empty provider replies

A reply with no text and no tool calls is a completion when `finish_reason` is `length`
or `content_filter`. A token cap or a provider content filter can stop the model before
it writes anything, and the caller receives that reason instead of an error. A
structured-output request still fails in that case, because it has no JSON object to
parse. An empty reply whose reason is `stop` or absent is a protocol error, because it
hides a provider fault.

### AirLLM (in-process Python library)

Investigated behaviour (`airllm >= 3.0`):

- `pip install airllm`; `from airllm import AutoModel`;
  `AutoModel.from_pretrained(repo_id_or_path, max_seq_len=..., device=..., compression=...)`.
- `model.generate(...)` delegates directly to `transformers`, so ordinary `generate`
  keyword arguments and `TextIteratorStreamer` apply. Streaming is therefore real
  token streaming, not simulated.
- `model.tokenizer` is a normal Hugging Face tokenizer; chat prompts use its chat
  template when the checkpoint ships one.
- One model is resident at a time and generation is serialised behind a lock. A
  request's timeout covers waiting for that lock as well as the engine call, so a
  queued request past its budget fails with a timeout error instead of waiting for a
  free engine; unload is bounded by the load timeout. A generation already running when
  the service shuts down still finishes (the engine cannot be interrupted) - shutdown
  stops the wait, not the engine; requests that arrive once shutdown has begun are
  rejected as unavailable.

`providers/airllm/client.py` is the only module that imports `airllm`/`torch`
(lazily). The adapter depends on the `AirLLMRuntime` protocol, so the full adapter is
tested with a fake runtime.

### Colibri (external HTTP engine)

Investigated behaviour of `coli serve`:

- `GET /health` (503 `{"status":"restarting"}` while the engine reloads),
  `GET /v1/models` (includes `context_length`/`max_model_len`),
  `POST /v1/chat/completions` with SSE when `stream: true`.
- OpenAI-shaped errors (`{"error": {"message", "type", "code"}}`), 429 for a saturated
  admission queue, `context_length_exceeded` for oversized prompts.
- Authentication via `Authorization: Bearer` or `x-api-key`.
- The server serves one generation at a time and owns its model process.

The adapter only calls those endpoints. It never starts the engine, never loads or
unloads models, and never reimplements generation. Health, models and per-model
capabilities are discovered from the running service. The engine is only assumed to do
what every Colibri model does: text generation, chat and streaming. Optional features
(tool calling, stop sequences, JSON object output, message names) are claimed per model
only when an operator enables that model with an `INFERENCE_COLIBRI_*_CAPABLE_MODELS`
pattern, because support depends on the engine build and the model's chat template. An
unverified feature is never advertised.

#### Live engine validation

Colibri was run against a real `coli serve` process with:

- **Model:** `inkling-2-mini-colibri` (`Inkling-2-Mini UD-IQ2_XXS`, 9.1 GB,
  16,384-token context).
- **Runtime:** Colibri v2.3.0 Windows release, **Vulkan** backend on an NVIDIA RTX 2080
  SUPER (compute 7.5). The prebuilt CUDA DLL requires compute 8.0 or newer, so CUDA was
  not available for this card.
- **Engine endpoints verified:** `GET /health` (200), `GET /v1/models` (200), and
  `POST /v1/chat/completions` (200; non-streaming directly, and SSE streaming through the
  adapter).
- **Provider endpoints verified:** `GET /v1/health`, `GET /v1/providers/colibri`,
  `GET /v1/models`, `POST /v1/inference`, and `POST /v1/inference/stream`; inference
  returned normalized text and token usage.
- **Hardware-reporting caveat:** the startup plan warned that the VRAM tier was not
  applied and that the engine had no GPU backend, while the Vulkan log showed the device
  initialized and the expert tier active. `/health` reported `gpus: 0` and
  `vram_total_gb: 0.0` on the same run. Treat Colibri's `/health` hardware fields as
  unreliable for placement or scheduling decisions; verify the backend from the server
  log instead.

### Errors

Each adapter maps its engine's failures onto one hierarchy in
`contracts/exceptions.py` (`provider_unavailable`, `provider_timeout`,
`provider_authentication_failed`, `provider_protocol_error`, `provider_error`,
`provider_resource_exhausted`, `context_length_exceeded`, ...). The API returns a stable
envelope:

```json
{"error": {"code": "provider_error", "message": "The inference provider failed", "provider_id": "colibri", "model_id": "glm-5.2-colibri", "retryable": false, "details": {}}, "contract_version": "1.0.0"}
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
and ReDoc at `/v1/redoc`.

| Method | Path | Notes |
|---|---|---|
| GET | `/v1/health` | 200 healthy/degraded, 503 when no provider is available; includes the shipped `catalog_hash` |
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
| GET | `/v1/metrics` | Prometheus text exposition |
| GET | `/v1/auth/me` | Key id, name and scopes for the calling token |
| GET | `/v1/admin/config` | Persisted runtime configuration with secrets redacted, plus the read-only settings of every inference definition |
| PUT | `/v1/admin/config` | Validate and persist the supplied runtime settings; omitted ones stay stored |
| GET | `/v1/admin/keys` | Key metadata without hashes or plaintext |
| POST | `/v1/admin/keys` | Create a key; the plaintext token appears once in the response |
| DELETE | `/v1/admin/keys/{key_id}` | Revoke a key; 204 on success |

All routes except `/v1/health` require a Bearer key when authentication is enabled.
Use `Authorization: Bearer <token>`; a missing or invalid token never falls back to
anonymous access.

### Speech engines

Speech is served through the same media contract. `fake-speech` is always available
for tests and stores a deterministic WAV tone. The real local engine, `kokoro`
(Kokoro-82M, Apache 2.0), joins the catalog when its optional packages are
installed and its `KPipeline` class imports:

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

Deepgram Aura-2 is available as an explicit hosted quality pass only when
`DEEPGRAM_API_KEY` is set. It joins the catalog as `deepgram-aura-2`, declares
`execution: hosted` and records Deepgram's terms as the output licence; an
unnamed speech request stays ambiguous rather than falling back to a paid service.
It needs an explicit `voice_id` such as `aura-2-thalia-en`. The orchestrator must
name the engine to use it.

The optional `ace-step` music engine joins the catalog only when `diffusers`
provides `AceStepPipeline`. A `diffusers` install without that pipeline class does
not advertise the engine, so it is never offered as a choice that can only fail.

Both local optional engines ask the same availability check. When one cannot
run, the service logs the reason once, as the catalog is built: the package is
not installed (`INFO`), or an installed package is missing its pipeline class or
a dependency (`WARNING`). The hosted engine reports a missing
`DEEPGRAM_API_KEY`. The same short reasons are returned in the `media_engines`
list of `GET /v1/capabilities`; the underlying error text stays in the log, never
on the wire. A missing engine is therefore visible in the log and in the report
instead of only as a `404` when the first request names it. The check imports an
installed package while the catalog is built, so that import moves from the first
request to startup.

Inference request:

```json
{
  "model": "colibri:glm-5.2-colibri",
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
data: {"type":"metadata","request_id":"req_...","provider_id":"colibri","model_id":"glm-5.2-colibri",...}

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

Both engines serve one generation at a time, which is what they advertise through
`max_concurrency`. `InferenceService` enforces that advertisement with one gate per
provider, so the service cannot pile requests onto an engine whose own queue it does
not control. `MediaService` enforces the same bound in front of every media engine,
using the `max_concurrency` the engine advertises (one for a local engine that keeps
one model or pipeline resident):

- Capacity is the provider's or engine's advertised `max_concurrency`, read when its
  gate is created.
- At most `INFERENCE_ADMISSION_QUEUE_DEPTH` requests wait for a slot, and a waiter
  gives up after `INFERENCE_ADMISSION_WAIT_SECONDS`.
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

- Request bodies above `INFERENCE_MAX_REQUEST_BYTES` (default 1 MiB) are rejected with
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
workflow action is pinned to a commit SHA rather than a movable tag. Running the
service installs `requirements-runtime.txt`; `scripts/engines.py` installs the service
dependencies from that lock and rebuilds its venv with exact torch/transformers/
accelerate pins, but the AirLLM package's own transitive dependencies are still
resolved by pip. To reproduce CI's environment, install `requirements-ci.txt`
instead of the `dev` extra. The OpenAI-compatible adapter is tested against an
`httpx.MockTransport` stub that follows the documented chat API; the suite makes no
live call. The live LM Studio run is recorded under Known limitations. Regenerate and
commit both locks after changing dependencies:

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
- AirLLM adapter against a fake runtime, including the "not installed" path
- the shared HTTP client and Colibri's settings profile against `httpx.MockTransport`
  (models, chat, SSE, error mapping, health states)
- concurrency exclusivity: a generation timeout cannot overlap a second generation, and
  `shutdown()` cannot deadlock behind one
- stream cancellation and bounded shutdown: a timed-out or closed stream leaves no
  non-daemon thread, shutdown returns even while a generation is stuck, and a paused
  client does not hold the engine lock once generation has finished
- the full REST surface under `/v1` including SSE and Prometheus output
- the checked-in `openapi.json` against the live application schema
- the CI dependency lock against `pyproject.toml`'s version ranges, offline
- two-provider integration flows and a Colibri end-to-end flow

## Branch and pull request workflow

`main` is protected by the ruleset **Protect main**. Every change lands through a pull
request:

1. Branch from an up-to-date `main` and push the branch.
2. Open a pull request. Three required checks must pass: `Python tests`,
   `OpenAPI drift` and `C# client` (the last also builds the solution and runs the
   stub-server and contract tests). The same run also executes `Ruff`,
   `Python tests (Windows)` and `Package build`; they are not required checks, but a
   red one is a regression to fix before merging.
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

If the provider speaks an adapter this build already has (`airllm`, or
`openai-compatible`, which Colibri, OpenAI and LM Studio use), add a definition only:

1. Add `integrations/inference/<id>/integration.yaml` with the adapter, endpoint,
   auth and capabilities.
2. Add the README in the shape `scripts/check_integration_docs.py` expects.
3. Set its values with the `INFERENCE_INTEGRATIONS_<ID>__*` block and enable it
   with `__ENABLED=true`.

No Python change is required. At startup the definition registers one provider
whose id is the definition id. `openai-compatible` is the adapter for an
OpenAI-compatible server such as LM Studio. `colibri` is not an adapter id: an
out-of-repo definition that still says `adapter: colibri` stops the load with
`unknown adapter 'colibri'`. Change it to `openai-compatible` and keep its
routes; the shipped Colibri definition shows the shape.

The catalog is the only registration path. A provider that no definition names
is never built. The shipped ids `airllm`, `colibri` and `openai` keep their own
settings group as a compatibility source for enabled, address, display name and
locality, so an existing `INFERENCE_AIRLLM_ENABLED=true` deployment behaves as
before; the `INFERENCE_INTEGRATIONS_<ID>__*` block overrides any of those
values. That group is a four-row data table in `providers/registration.py`, not
a second registration path, and a definition that names a new id does not use
it.

### A value that differs between machines

A definition may point at a deployment value instead of hard-coding it. Two
reference forms exist:

```yaml
endpoint:
  default: https://${REGION}.example.test/v1
config:
  - {name: region}                                             # ${REGION} above
  - {name: timeout, default: "${settings.colibri.request_timeout_seconds}"}
```

`${NAME}` reads an environment variable; `${settings.dotted.path}` reads one
scalar runtime setting. A reference may appear in `endpoint.default`, a
`config[].default` or a non-secret `auth.fields[].default`, and nowhere else.

A reference with no value stops startup and names the definition, the field and
the reference; an empty environment value counts as unset. A reference may not
read a secret setting - keys keep their `INFERENCE_INTEGRATIONS_<ID>__API_KEY`
or legacy settings path.

Only a value a reference supplied is applied over the adapter's settings group,
so a literal default never overrides a setting an operator chose. A list-valued
setting (for example `INFERENCE_COLIBRI_TOOL_CAPABLE_MODELS`) cannot be
referenced yet. The full rules are in
[`docs/design/declarative-integrations.md`](design/declarative-integrations.md)
§13.

### A new adapter

1. Create `providers/<id>/` with `client.py` (the only engine-specific code) and
   `adapter.py` implementing `InferenceProvider`.
2. Advertise capabilities truthfully per model; leave unsupported flags `False`.
3. Add a settings group with an `INFERENCE_<ID>_` prefix for adapter tuning.
4. Add a factory to `src/inference/providers/registration.py` and register it in
   `ADAPTER_FACTORIES`, keyed by the definition's `adapter` id.
5. Add adapter tests with a fake runtime/transport.

No contract, service or API change is required.

## Known limitations

- **A definition-added provider shares its adapter's tuning.** The generic block
  covers enabled, endpoint, key, display name and locality only. Timeouts, model
  patterns, TLS and concurrency come from the adapter group (`INFERENCE_OPENAI_*`
  for `openai-compatible`, `INFERENCE_AIRLLM_*`, `INFERENCE_COLIBRI_*`; defaults
  unless the operator changed them), and a second provider on the same adapter
  shares them. A definition can supply a single scalar of that tuning with a
  `${...}` reference; it cannot supply a list.
- **The OpenAI-compatible adapter is live-tested only against a local LM Studio.**
  A loopback `http` endpoint without a key and with `locality=local`, model
  discovery and one chat completion are verified. OpenAI's own account behaviour - specific model limits and the
  `json_schema` envelope - is checked against the stub transport and the published
  contract only. Non-chat catalogue families are hidden by
  `INFERENCE_OPENAI_EXCLUDED_MODEL_PATTERNS`; an operator can override the list.
- **AirLLM live coverage is one small model on one machine.** The adapter was validated
  with `Qwen/Qwen2.5-1.5B-Instruct` via AirLLM 4.0.1, but it streams layers from disk at
  about 0.15 tokens/s here, so it is integration-only. The 0.5B model fails with a
  tensor-shape error, 3B decodes at about 0.07 tokens/s, and 7B was not downloaded.
  Token counts for AirLLM come from its tokenizer and are labelled
  `usage_source: tokenizer`.
- **AirLLM cancellation is cooperative.** A timed-out generation runs in a daemon worker
  thread that cannot be force-killed. The provider runs the engine on that single-owner
  worker, so a timed-out `generate` keeps the model busy and the next request queues behind
  it (and may itself time out) instead of overlapping it. Streaming does not hold the
  asyncio engine lock while a client consumes, and cancellation/shutdown stop the producer;
  shutdown waits at most one second for an unload rather than blocking on a stuck
  generation. A stuck native call remains on a daemon thread, so it cannot by itself keep
  the process alive; the underlying `generate` still finishes on its own.
- **Colibri live coverage is one model on one backend.** The
  [live validation](#live-engine-validation) covers `inkling-2-mini-colibri` on Vulkan
  only; image input, tool calling, stop sequences, structured output, message names,
  long-context limits and live error mapping remain unverified. The optional features
  are advertised only for models an operator explicitly enables. The adapter's
  automated tests still use a mock HTTP transport that follows the documented API.
  Colibri's `/health` hardware fields can
  contradict the actual backend (see [Live engine validation](#live-engine-validation)).
- Colibri tool calling is opt-in per model (`INFERENCE_COLIBRI_TOOL_CAPABLE_MODELS`);
  streaming tool calls are rejected rather than half-parsed.
- AirLLM weights are not pinned to a Hugging Face commit. AirLLM 4.0.1 exposes no
  revision hook, so both the prefetch and a load from a repository id resolve the
  branch head at that moment. Prefetched snapshots are reused from `HF_HOME`, and
  Hugging Face verifies the per-file checksums it downloaded, but pinning to a
  commit would require loading from a local snapshot path instead of a repository
  id.
- Authentication is opt-in and there is no request-rate limiter. A non-loopback bind
  is refused without authentication and remote clients are refused while it is off, but
  any local process still shares the machine's quota. A limiter is deliberately not
  built: its identity (API key or client address) and limits are a product decision,
  and admission control already caps concurrent generations. Keep the service behind the
  .NET application or a trusted network. The SQLite file contains provider secrets and
  key hashes, so protect it like a credential store.
- Runtime configuration is applied at startup. The admin API persists changes but
  reports `restart_required: true`.
- The .NET client attaches a key only when `StoryForge:Inference:BearerToken` is set;
  a caller using the generated Kiota client directly must add the header itself.
- No batching, persistent queues or multi-tenant scheduling: those belong to the C#
  orchestrator, not to inference infrastructure.
