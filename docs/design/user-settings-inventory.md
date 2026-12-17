# User-specific settings inventory and storage recommendation

Status: historical research and design record for issue #701. Later issues
implemented its recommendations: managed vault (#703), write-only credential
API (#705), user record and safe preferences API (#716), preferences UI (#718),
and user connections, grants and defaults (#708, #719). See the current READMEs
and design docs for implemented behavior; this document keeps the original
inventory and proposal as its source record. It proposed a change to the
decision in [`provider-credentials.md`](provider-credentials.md) (#428).

Related research:

- [`provider-credentials.md`](provider-credentials.md): provider credentials use
  a managed runtime vault with a deprecated environment fallback.
- [`user-ownership-layer.md`](user-ownership-layer.md): user, connection and
  project ownership research (#632).
- [`declarative-integrations.md`](declarative-integrations.md): integration
  definitions and their auth fields.
- [`../integration-responsibility-model.md`](../integration-responsibility-model.md):
  the user supplies credentials; StoryForge stores and applies them.
- [`../inference-service.md`](../inference-service.md): runtime configuration,
  auth and admin routes.
- [`../security-network-mode.md`](../security-network-mode.md): host security
  secrets and owner credentials.
- [`../install-and-upgrade.md`](../install-and-upgrade.md): package layout,
  data directory and upgrade behavior.

## 1. Summary

StoryForge has already moved most **non-secret** provider settings out of the
environment. Provider enablement, endpoints, adapter tuning, pricing and
service limits live in `data/inference.db` and are managed through
`/v1/admin/config`. Host mode, bind address, port and limits live in
`data/host-settings.json` and are managed through `/api/settings`. Owner
accounts, sessions, devices, tokens and TLS certificates are also managed
through the host API/UI, not the environment.

The main **user-specific values still in `.env` or process environment
variables** are secrets:

- Provider and media API keys.
- The host-to-runtime bearer token (`StoryForge:Inference:BearerToken`).
- The supplied TLS certificate password (`STORYFORGE_CERT_PASSWORD`).
- The one-time inference bootstrap token.

There is also a smaller group of deployment settings, such as runtime paths,
bind address, logging and the host's inference connection timeouts, that need
to stay in process startup configuration rather than become user settings.

### Recommendation

1. **Keep the runtime and host split.** The Python inference service remains
   the only component that stores and resolves provider credentials. The host
   and UI never store or return a provider key.
2. **Add a runtime-owned encrypted secret vault outside SQLite, project data
   and backups for provider and media credentials.** Protect the vault key with
   the OS credential store where available (Windows DPAPI, macOS Keychain,
   Linux Secret Service/libsecret), with an owner-only key file as the explicit
   cross-platform fallback. The vault holds only provider/media secrets, not
   general configuration and not host TLS or host-to-runtime service secrets.
3. **Add a write-only credential API and Settings UI path.** An admin request
   can set or remove one provider's key and receive only `api_key_set` and
   source/restart status. No endpoint ever returns the key. The host forwards
   the write in memory and does not persist or log it.
4. **Keep environment variables as an explicit fallback for headless and
   existing deployments, deprecated after migration.** A managed vault entry
   wins over the environment; an environment key is used only when the vault has
   no entry. Environment resolution logs one non-secret deprecation warning per
   definition and will be removed in a future release. Do not copy keys from
   the environment into the vault silently; migration is manual re-entry in
   Settings → Providers (inference providers) or the runtime credential
   endpoint (any definition), followed by verify and unsetting the old variable.
5. **Apply managed credential changes live.** The runtime resolves credentials
   per request, so setting, rotating or removing a managed key applies on the
   next provider or media request without a restart (#705). A vault revision
   written by another process still reports `restart_required` until restart;
   environment-only key changes still need a restart.
6. **Keep infrastructure, bootstrap, host connection, TLS and CLI settings in
   the environment/config/CLI.** They are installation-level values. They do not
   belong in the provider vault or user preferences.
7. **Normalize the Deepgram media key into the same credential model.** It used
   `DEEPGRAM_API_KEY` directly and its definition declared no auth field.
   Issue #704 moved it under the same storage, status and verification path;
   issue #706 removed the old `DEEPGRAM_API_KEY` fallback (see section 7.4).
8. **Do not implement multi-user connections in this step.** The vault should
   expose a secret reference shape that later aligns with the user service
   connections in [`user-ownership-layer.md`](user-ownership-layer.md).

This document records the accepted decision change:
provider keys may live in a **runtime-owned encrypted vault** instead of only
the process environment. The existing #428 restrictions that keep keys out of
SQLite, logs, run records, artifacts, diagnostics, project backups, exported
configuration and API responses remain in force. The host and UI may forward a
write-only secret update but never store or read it back. The environment
fallback is deprecated after migration; vault export/restore remains a future
follow-up only.

## 2. Terms and ownership boundaries

StoryForge is a single-owner local tool today. "User-specific" in this document
means the local owner's or operator's choices and external accounts. It does not
mean a multi-user account model. The later user layer (#632) may turn
installation defaults into named user connections.

| Scope | Meaning | Examples | Owner |
| --- | --- | --- | --- |
| Installation infrastructure | Process startup values and paths that must exist before or while stores open | Runtime bind address, database path, log level, artifact root, TLS certificate paths, integration override path, host data directory, host CLI flags | Local operator / deployment |
| Installation security material | Secrets and credentials that protect this installation, not a third-party account | Host TLS private key and PFX password, host-to-runtime bearer token, inference bootstrap token, owner password hash, session/token hashes | Local operator / host or runtime security layer |
| Installation host settings | Safe values managed through the host Settings API | Security mode, bind host, port, body/upload limits, TLS certificate selection | Local operator, through host API/UI |
| Installation runtime settings | Non-secret inference runtime configuration managed through `/v1/admin/config` | Provider enablement, provider endpoints, adapter tuning, pricing, CORS, admission/request/artifact limits | Local operator, through runtime admin API |
| Provider connection metadata | Non-secret description of an external account or endpoint | Provider/definition id, endpoint, auth scheme, verification state | Installation today; user connection later (#632) |
| Provider secret | API key or token for a third-party provider or media service | OpenAI, Anthropic, Gemini, Together, OpenRouter, Deepgram, image/audio provider keys | Installation default today; user connection later (#632) |
| User preference | Safe personal choice that is not a credential or installation setting | Locale, timezone, UI theme, default provider/model hint, default reviewer label | User (`app.db` `user_preferences` per #716) |
| Project setting | Safe setting attached to one project | Default provider/model hint, approval requirement, reviewer label, retention policy | Project |

Rules:

- A credential is never a project setting or workflow package setting.
- A user preference never contains a credential, endpoint, certificate or host
  setting.
- A service endpoint remains installation runtime configuration for its service
  kind; a connection record does not carry an arbitrary endpoint override.
- The Python runtime resolves provider secrets. The host never owns a provider
  secret; the UI never receives one back.

## 3. Current stores and boundaries

| Store | Contents | Managed by | Backup behavior |
| --- | --- | --- | --- |
| `.env` / process environment | Python runtime infrastructure, bootstrap token, provider/media API keys; host overrides under `STORYFORGE__*` and `STORYFORGE_CERT_PASSWORD` | Operator at process start | Not included in project or host backups; a copied `.env` or process environment copy carries secrets |
| `data/inference.db` | Non-secret runtime config document (`runtime_config`), hashed inference API keys (`api_keys`), integration verification records | Python runtime admin API | Not copied by current host backup; treated as private application data |
| `data/secrets/` | Runtime-owned encrypted provider/media vault (`vault.json`), protected vault key (`vault.key`), lock file (`vault.lock`) | Python runtime secret store (§6.2) | Explicitly excluded from host/project backups, exports, diagnostics and run artifacts |
| `data/host-settings.json` | Security mode, bind host, port, body/upload limits | Host Settings API | Copied by host backup |
| `data/app.db` | Owner password hash, owner sessions, host API token hashes, pairing codes, device sessions | Host auth API/UI | Copied by host backup |
| `data/runs.db` | Projects, project settings, runs, steps, events, approvals, artifacts metadata, revisions, QA, batches | Host API/workflow engine | Copied by host backup |
| `data/certs/` | Host PFX certificate, generated PFX password file, exported certificate and local CA | Host TLS settings / CLI `--create-cert` | Not copied by current host backup; private installation material |
| `dotnet/src/StoryForge.App/appsettings.json` + host environment | Host inference connection (`StoryForge:Inference:*`) and logging | Deployment build / environment overrides | Shipped with host app; environment is outside backups |
| CLI arguments | Host data/workflow/UI paths, startup mode/host/port, certificate options, reset/setup operations | Operator at start | Not stored by default; some safe host values are saved in `host-settings.json` |

Current host backup (`HostBackupService.cs`) copies `runs.db`, `app.db`,
`host-settings.json`, and `projects/`. It does not copy `inference.db`, `.env`,
`data/certs/`, `data/secrets/`, or environment variables. Project backups,
exports and diagnostics also exclude the runtime vault; an explicit encrypted
export needs a separate accepted design.

Runtime document version 6 (`src/inference/configuration/runtime.py`) removes
stored provider credentials from `inference.db` on load. The inference service
checks its environment policy before opening SQLite: non-bootstrap,
non-credential `INFERENCE_*` variables are refused at startup rather than
silently ignored.

## 4. Complete settings inventory

### 4.1 Python runtime infrastructure and bootstrap

These values come from `.env` or the Python process environment. They are
excluded from the persisted runtime document and from `/v1/admin/config`.
`INFERENCE_AUTH_BOOTSTRAP_TOKEN` is secret; the others are not secret, although
certificate key file contents are secret material.

**Owner for every row in 4.1:** the local operator/deployment. The bootstrap
token is installation security material.

| Variable | Default | Secret | Consumer | Restart behavior | Proposed target |
| --- | --- | --- | --- | --- | --- |
| `INFERENCE_DATABASE_PATH` | `data/inference.db` | No | Database open; runtime config, API-key hashes and verification store | Startup only; empty value disables the runtime store | Stay environment/process bootstrap |
| `INFERENCE_HOST` / `INFERENCE_PORT` | `127.0.0.1` / `8080` | No | Bind address; network-mode validation | Startup only | Stay environment/process bootstrap |
| `INFERENCE_LOG_LEVEL` / `INFERENCE_LOG_JSON` | `INFO` / `false` | No | Logging setup | Startup only | Stay environment/process bootstrap |
| `INFERENCE_ARTIFACT_ROOT` | `data/artifacts` | No | Workflow artifact file store | Startup only; must be non-empty | Stay environment/process bootstrap |
| `INFERENCE_TLS_CERTFILE` / `INFERENCE_TLS_KEYFILE` | unset | Paths are not secret; key file contents are secret | HTTPS listener when non-loopback bind is used | Startup only; both or neither | Stay environment/process bootstrap |
| `INFERENCE_TRUST_PROXY_TLS` | `false` | No | Confirms a TLS proxy fronts a non-loopback bind | Startup only | Stay environment/process bootstrap |
| `INFERENCE_INTEGRATIONS_PATH` | OS per-user override directory (`%APPDATA%\StoryForge\integrations` on Windows, `~/.config/storyforge/integrations` elsewhere) | No | Extra integration definition directory loaded at startup | Startup only; empty reads no overrides | Stay environment/process bootstrap |
| `INFERENCE_AUTH_ENABLED` | `false` | No | Enables Bearer authentication for the inference API | Startup only | Stay environment/process bootstrap |
| `INFERENCE_AUTH_BOOTSTRAP_TOKEN` | unset | Yes | Seeds the first admin key when `api_keys` is empty; ignored after any key exists | Startup only; operator unsets it after bootstrap | Stay environment-only one-time bootstrap secret |

`check_environment` accepts only these infrastructure variables, provider
credential forms and the integration override prefix. It refuses other
`INFERENCE_*` variables and points the operator to `/v1/admin/config`.

### 4.2 Runtime settings in `data/inference.db`

These values are managed by `GET`/`PUT /v1/admin/config`. A `PUT` accepts a
partial set of fields, keeps stored values for omitted fields, merges the
update into a complete validated document, stores it, and returns
`restart_required` when the stored document differs from the running settings.
The service constructs providers, admission limits and the artifact store at
startup, so a restart applies a change.

**Owner for every row in 4.2 (both tables):** the local operator/installation,
through the runtime admin API. Inference API keys are installation service
credentials guarded by the runtime security layer.

| Group | Fields | Secret | Consumer | Restart behavior | Proposed target |
| --- | --- | --- | --- | --- | --- |
| Service identity | `service_name` | No | Health response | Restart to apply runtime change | Keep in runtime SQLite config |
| Caches and behavior | `model_cache_ttl_seconds`, `provider_health_cache_seconds`, `auto_load_models`, `expose_metrics` | No | Model cache, provider health cache, model loading opt-in, metrics route | Restart to apply | Keep in runtime SQLite config |
| CORS | `cors_allowed_origins` | No | Runtime CORS middleware | Restart to apply | Keep in runtime SQLite config |
| Admission and limits | `admission_queue_depth`, `admission_wait_seconds`, `admission_retry_after_seconds`, `max_request_bytes` | No | Request admission and body-size checks | Restart to apply | Keep in runtime SQLite config |
| Artifact limits | `artifact_max_bytes`, `artifact_store_max_bytes` | No | Artifact store built at startup | Restart to apply | Keep in runtime SQLite config |
| Pricing | `pricing.models` (per-model/wildcard input and output price), `pricing.currency` | No | Cost reporting/pricing | Restart to apply | Keep in runtime SQLite config |
| Provider enablement | `providers` (`definition id -> bool`) | No | Provider registration and selection | Restart to apply | Keep in runtime SQLite config |
| Provider endpoints | `integration_endpoints` (`definition id -> base_url`) | No | Effective endpoint resolution and endpoint verification gate | Restart to apply; an enabled provider must pass verification before moving | Keep in runtime SQLite config |
| Legacy Colibri group | `colibri.*`: `enabled`, `locality`, `base_url`, `api_key`, `display_name`, `request_timeout_seconds`, `discovery_timeout_seconds`, `connect_timeout_seconds`, `health_timeout_seconds`, `verify_tls`, `max_concurrency`, `per_model_capabilities`, `tool_capable_models`, `stop_sequence_capable_models`, `structured_output_capable_models`, `reasoning_capable_models`, `logprob_capable_models`, `message_name_capable_models`, `max_tokens_field`, `json_schema_supported`, `degraded_on_503`, `excluded_model_patterns`; `api_key` is not stored | `colibri.api_key` is secret | Colibri adapter compatibility and tuning | Restart to apply | Keep non-secret fields in runtime SQLite config; move `api_key` to vault per this recommendation |
| Legacy OpenAI group | `openai.*`: the same 22 fields as `colibri.*` (`enabled`, `locality`, `base_url`, `api_key`, `display_name`, `request_timeout_seconds`, `discovery_timeout_seconds`, `connect_timeout_seconds`, `health_timeout_seconds`, `verify_tls`, `max_concurrency`, `per_model_capabilities`, `tool_capable_models`, `stop_sequence_capable_models`, `structured_output_capable_models`, `reasoning_capable_models`, `logprob_capable_models`, `message_name_capable_models`, `max_tokens_field`, `json_schema_supported`, `degraded_on_503`, `excluded_model_patterns`) with hosted defaults; `api_key` is not stored | `openai.api_key` is secret | OpenAI-compatible adapter tuning and hosted endpoint | Restart to apply | Keep non-secret fields in runtime SQLite config; move `api_key` to vault per this recommendation |

Additional runtime-owned credential/document tables:

| Item | Current storage | Secret | Consumer | Management | Restart behavior | Proposed target |
| --- | --- | --- | --- | --- | --- | --- |
| Inference API keys | `api_keys` table in `data/inference.db`, hashed with key id, scopes (`read`, `inference`, `admin`), name, timestamps and revocation state | Only hashes are stored; raw token shown once | Runtime auth middleware and admin API | `POST /v1/admin/keys`, `GET /v1/admin/keys`, `DELETE /v1/admin/keys/{key_id}`; bootstrap seeds the first admin key | Live; create/revoke applies on the next request | Keep; these are installation service credentials, not provider keys |
| Integration verification records | `integration_verification` table in `data/inference.db` | No (records endpoint, route, status, whether a credential was sent) | Provider endpoint verification gate and admin API | `POST /v1/admin/integrations/{id}/verify` | Live through the verify API; an endpoint change clears the record; the record itself needs no restart (the config change still does) | Keep; extend verification/status for managed credentials |
| Legacy stored provider keys | None in a current version 6 document; old documents are sanitized on load | Yes | Startup migration and runtime config store | Migration removes stored fields; a plaintext key in `PUT /v1/admin/config` is refused | Startup load; never applied live | Keep removed; never reintroduce provider keys into `runtime_config` |

`AnthropicSettings` exists as an adapter settings model but is not a persisted
admin section; its tuning comes from the definition and its key from the
integration credential path. It does not add another environment setting.

### 4.3 Provider and media credentials

Provider/media keys resolve from the managed vault first, then from the
deprecated environment fallback. Managed key changes apply live; environment
changes need a runtime restart. None may be stored in `runtime_config`;
`/v1/admin/config` never returns a key and reports `api_key_set` and
`api_key_source` per integration.

**Owner for every row in 4.3:** the installation default today, managed by the
local operator through the runtime. #632 may assign a specific user connection
as the owner later, but the runtime stays the secret store owner.

| Credential form | Current source | Applies to | Secret | Consumer | Proposed target |
| --- | --- | --- | --- | --- | --- |
| `INFERENCE_COLIBRI_API_KEY` | `.env` / process env | Legacy Colibri settings group (`colibri.api_key`); optional token for a Colibri engine that requires auth | Yes | Colibri adapter / provider | Runtime vault entry keyed to the `colibri` integration; env fallback remains, deprecated after migration |
| `INFERENCE_OPENAI_API_KEY` | `.env` / process env | Legacy OpenAI settings group (`openai.api_key`); required for a remote hosted OpenAI-compatible endpoint | Yes | OpenAI-compatible adapter / `openai` provider | Runtime vault entry keyed to the `openai` integration; env fallback remains, deprecated after migration |
| `INFERENCE_INTEGRATIONS_<ID>__API_KEY` and `INFERENCE_INTEGRATIONS_<ID>__TOKEN` | `.env` / process env | Catalog definition credential. `<ID>` is the definition id uppercased with `-` replaced by `_`; `__TOKEN` is accepted as an alias at runtime and mapped to `api_key` | Yes | Registered inference providers and REST media engines | Runtime vault entry keyed to the definition id; env fallback remains, deprecated after migration |
| `INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY` | `.env` / process env | `deepgram-aura-2` hosted speech engine; its definition declares a secret `api_key` field. The old `DEEPGRAM_API_KEY` fallback was removed in #706 and is ignored | Yes | `DeepgramSpeechEngine` | Runtime vault entry keyed to the `deepgram-aura-2` integration; env fallback remains, deprecated after migration |

Catalog inference definitions and their declared auth:

- Hosted/keyed definitions: `anthropic`, `deepseek`, `gemini`, `groq`, `openai`,
  `openrouter`, `together` declare a required secret `api_key`.
- Local/optional definitions: `colibri` and `llamacpp` declare an optional
  secret `api_key`; their credential form can be used when the local server
  requires auth. `lmstudio`, `localai` and `ollama` declare no auth field.
- REST media definitions: `openai-images` and `together-images` declare a
  required secret `api_key` and use
  `INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY` and
  `INFERENCE_INTEGRATIONS_TOGETHER_IMAGES__API_KEY`.
- `deepgram-aura-2` declares a secret `api_key` field and uses
  `INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY` (and its `__TOKEN` alias);
  the old `DEEPGRAM_API_KEY` variable was removed in #706 and is ignored.
- Fake/local media engines (`fake-*`, `kokoro`, `ace-step`) need no provider key.

Startup validation refuses unknown ids under `INFERENCE_INTEGRATIONS_` and
refuses any field other than a credential under a definition's prefix. Group
`*_TOKEN` variables are refused with the `*_API_KEY` name named, because a
settings group has one key field.

### 4.4 Host configuration, host settings and security material

#### 4.4.1 Host configuration from `appsettings.json`, environment and host CLI

`StoryForge.App` reads configuration from its own directory (not the working
directory) so a project bundle cannot redirect the inference endpoint.
`appsettings.json` supplies defaults; environment variables override them with
`STORYFORGE__INFERENCE__*` keys.

**Owner for every row in 4.4.1:** the local operator/installation/deployment.

| Setting | Default | Secret | Consumer | Restart behavior | Proposed target |
| --- | --- | --- | --- | --- | --- |
| `StoryForge:Inference:BaseAddress` | `http://127.0.0.1:8080` | No | Host inference clients, provider settings proxy, diagnostics | Startup; changes need host restart | Stay installation config (`appsettings.json`/env); not a user/provider setting |
| `StoryForge:Inference:RequestTimeout` | `00:10:00` | No | Server-side inference request bound; also used as step QA/revision timeout | Startup | Stay installation config |
| `StoryForge:Inference:StreamIdleTimeout` | `00:05:00` | No | SSE idle timeout | Startup | Stay installation config |
| `StoryForge:Inference:MaxResponseBodyBytes` | 64 MiB | No | Bounded client response read | Startup | Stay installation config |
| `StoryForge:Inference:BearerToken` | unset | Yes | Host sends Bearer auth to the Python runtime's admin/inference APIs | Startup | Keep as installation runtime service credential in config/secret source; not in provider vault; future host-generated service credential is a separate decision |
| `Logging:LogLevel:Default` | `Information` | No | .NET host logging | Startup | Keep deployment config |
| `STORYFORGE__PYTHON` | unset | No | Diagnostics command locates the Python runtime | Per command run | Keep environment/tooling path |
| `STORYFORGE_CERT_PASSWORD` | unset | Yes | Password for a PFX supplied with `--cert` | Startup | Keep as installation TLS secret; prefer `--cert-password-file` |

#### 4.4.2 Host startup flags and managed host settings

**Owner for every row in 4.4.2:** the local operator/installation through CLI,
host config, host Settings/TLS APIs, or the host security store. Host account
security data belongs to the host installation, not to a project or provider.

| Setting | Current source/store | Secret | Consumer | Restart behavior | Proposed target |
| --- | --- | --- | --- | --- | --- |
| `--data` | CLI | No | Root for `runs.db`, `app.db`, `host-settings.json`, projects, certs, logs, backups, diagnostics | Startup | Stay CLI/installation path |
| `--workflows` | CLI | No | Workflow package discovery root | Startup | Stay CLI/installation path |
| `--ui` | CLI | No | Built UI file root | Startup | Stay CLI/installation path |
| `--mode` | CLI; saved value in `host-settings.json` when CLI omits it | No | Local loopback mode or Network mode with auth/TLS | Startup; Network mode needs owner and certificate | Stay installation setting; already manageable via host settings file/API |
| `--host` / `--port` | CLI; saved values in `host-settings.json` when CLI omits them | No | Bind address/port | Startup; port 0 can bind an ephemeral port | Stay installation setting; explicit CLI wins over saved value |
| `--cert` / `--create-cert` | CLI | PFX path is not secret; file is secret | Host TLS certificate | Startup | Stay CLI/installation path |
| `--cert-password-file` | CLI path to an owner-only file | File contents are secret | PFX password; preferred over `STORYFORGE_CERT_PASSWORD` | Startup | Stay CLI/installation path |
| `--reset-owner` | CLI action | No | Removes owner, sessions, tokens and pairings; keeps runs/artifacts | One command | Stay CLI/operator action |
| `data/host-settings.json`: `version`, `securityMode`, `host`, `port`, `maxJsonBodyBytes`, `maxUploadBytes` | Host `GET`/`PATCH /api/settings`; only `securityMode`, `host`, `port` are accepted on `PATCH`; limits are reported read-only | No | Startup precedence, Kestrel bind/limits, request guard | A saved mode/host/port change requires restart; response reports `restartRequired` | Keep; already managed outside env |
| Host feature flags (`projects`, `runs`, `artifacts`, `settings`) | Constants returned by `GET /api/settings` | No | Runtime feature reporting | Build-time/startup | Keep fixed until a feature-flag design exists |
| TLS certificate material: `data/certs/host.pfx`, `host.pfx.password`, `host.crt`, `ca.crt` | Generated (`host.pfx`, `host.pfx.password`, `ca.crt`) or imported (also writes `host.crt`) through Settings TLS actions, or supplied with `--cert` and `--create-cert` | Private key and password are secret | HTTPS listener, pairing fingerprint, CA download | Certificate replacement in Network mode requires restart | Keep installation security material; private key and password files are owner-only |
| Owner login, owner sessions, host API token hashes, pairing codes, device sessions | `data/app.db` | Passwords/tokens are hashed or shown once; raw session/token values not stored in clear text | Host auth middleware and UI/API | Live API sessions; no env involvement | Keep; already managed outside env |

### 4.5 Project and future user settings

| Setting | Owner | Current source/store | Secret | Consumer | Restart behavior | Proposed target |
| --- | --- | --- | --- | --- | --- | --- |
| Project settings: `version`, `defaultProvider`, `defaultModel`, `requireApproval`, `reviewer`, `retentionPolicy` | The project, managed by the local owner through the project API/UI | `projects.settings` JSON in `data/runs.db`; project API/UI | No; credential-like and unknown keys are refused | Project workflow behavior and hints | Live in the project store; existing runs keep the values they recorded; no process restart | Keep in project store; no credentials or endpoints there |
| User preferences (locale, timezone, UI theme, default provider/model hint, default reviewer label) | The user | `app.db` `user_preferences` safe versioned JSON through `/api/user/preferences` (#716) | No; credential-like and unknown keys are refused | User layer; Settings Preferences UI (#718) | Live; no process restart | Keep safe allowlist; no secrets or host settings |
| Workflow package configuration and input defaults | The workflow package/package author | Workflow package files | No credentials; protocol/package rules apply | Package loader and run engine | Read when the package is loaded or a run starts; no process restart | Keep package-defined, not user settings |

## 5. Findings and gaps

1. **Most non-secret user choices are already out of the environment.** The
   remaining gap is mainly credential entry/rotation from the UI and a smaller
   set of installation connection settings.
2. **There was no managed credential source for providers (resolved by
   #703–#707).** The Settings Providers panel now supports write-only key
   set/remove and shows set/source/restart/warning without returning a key.
   Provider keys resolve from the managed vault, then the deprecated environment
   fallback; migration is manual re-entry in the UI or credential endpoint.
3. **#428 is a deliberate security decision, not an oversight.**
   `data/inference.db` once stored `openai.api_key` in clear text. #428 moved
   keys to the environment because plain SQLite copies and backups carry keys
   and an OS key store adds a platform dependency. This design keeps the
   no-plaintext-database rule and proposes a separate encrypted runtime store.
4. **#632 defers a runtime vault.** `user-ownership-layer.md` phase 1 keeps the
   environment secret source and rejects host-held vaults, database storage and
   project copies. A vault decision was explicitly left for later; this is that
   later decision.
5. **Deepgram was outside the unified credential model (resolved by #704 and
   #706).** It read `DEEPGRAM_API_KEY` directly, its definition declared
   `auth.schemes: [none]`, and it was not covered by the definition credential
   prefix or normal auth metadata. Issue #704 moved it onto the definition
   credential path; #706 removed the old `DEEPGRAM_API_KEY` fallback. The hosted
   adapter keeps the `Authorization: Token <key>` format.
6. **Host secrets and provider secrets are different classes.** The host TLS
   password and host-to-runtime bearer token protect the installation itself.
   They should not be placed in a user/provider credential vault simply because
   they also start in the environment.
7. **Documentation drift (resolved for provider credentials; host token open).**
   `user-ownership-layer.md` said the UI had no provider settings screen, but
   the UI now has a Providers panel with write-only credential controls.
   `architecture.md` §5.8/§5.9 previously described environment-only provider
   keys and no host/UI credential path; #705–#706 updated those sections and
   `provider-credentials.md`. The host-token storage drift
   (`StoryForge:Inference:BearerToken` from configuration versus raw tokens in
   `app.db`) remains separate and out of scope.

## 6. Storage options

### 6.1 Options compared

| Option | At-rest exposure | Cross-platform fit | Host isolation | UI/rotation | Backup/export behavior | Main risk | Verdict |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Keep environment variables only (previous) | Plain text in `.env`/process environment; owner-only file permissions are the only local control | Works everywhere | Runtime resolves; host can be unaware of provider keys | Edit file and restart; no UI key entry | `.env` is outside project/host backups, but a copied `.env` exposes keys | Poor UX, easy to leak or misconfigure, no managed status beyond `api_key_set` | Superseded by the vault; keep only as deprecated headless fallback |
| Store keys in `inference.db`, `app.db`, `runs.db` or JSON config (rejected by #428) | Clear text in SQLite/JSON and copies/WAL/backups | Works everywhere | Host may see keys if host DB | Easy UI | Backups and copies carry keys; SQLite residue is hard to erase | Contradicts #428; repeated exposure risk | Reject |
| Runtime-owned OS key store only (DPAPI, Keychain, Secret Service/libsecret) | Protected by OS user credential store; no app database row | Good on desktop sessions; Linux headless/containers may lack Secret Service | Runtime resolves; host can be unaware | UI can write through runtime | Backup portability depends on OS store; machine/user changes can lose keys | Platform dependency and unavailable/headless backends; #428 rejected it as the only answer | Use as optional wrapping/protection, not as the only backend |
| Runtime-owned encrypted vault file with OS-protected key, owner-only key file fallback | Authenticated encrypted file outside SQLite/project dirs; key wrapped by OS store or separate owner-only file | Works on Windows, Linux and macOS, including headless | Runtime resolves and stores; host only forwards write-only updates | UI can set/remove key and show set/source/restart status | Vault excluded from host/project backups, exports and diagnostics; a copied vault without its key is useless | Fallback key file is readable by the same local user/process; local malware can still access runtime memory | Recommend baseline |
| Host-held vault or host injects keys per call | Kernel of truth in host process/config or host DB | Works everywhere the host runs | Host learns and may persist keys; contradicts #428/#632 | Easy host UI | Host backups and host compromise expose keys | Violates single runtime secret owner and host boundary | Reject |
| External secret manager (Vault, cloud secret service, KeePass) | Managed by external system | Requires an extra service and network/credentials | Runtime fetches at start | External administration | Depends on external backup | Too much operational cost for a local single-owner tool; optional future adapter at most | Not in the baseline; keep out of this slice |

### 6.2 Recommended vault design

The runtime owns a small secret-store interface with operations to read a
secret for an integration id, set/rotate one, delete one, report whether a secret
is set and its source, and report a revision for restart detection. Callers in
the host and UI never receive the stored value.

Storage rules for the recommended option:

- **Location:** a runtime-owned directory outside SQLite, `app.db`, `runs.db`,
  project directories and project backups. The implementation must anchor it
  to the runtime data location, not the current working directory. Recommended
  anchor: the directory of `INFERENCE_DATABASE_PATH` (for example
  `<database directory>/secrets/`), so moving the database setting keeps the
  vault with the runtime data. If `INFERENCE_DATABASE_PATH` is empty (runtime
  store disabled), managed vault storage is unavailable. The exact filename and
  directory layout are decided in the storage issue.
- **Format:** a versioned, authenticated encrypted file (for example AES-256-GCM
  with a random nonce per write) containing only secret entries keyed by
  integration/definition id and non-secret revision/timestamp metadata. Do not
  store the vault in the existing `runtime_config` document.
- **Master key:** generate a random 256-bit key. Prefer wrapping/protecting it
  with the OS credential store for the current user: Windows DPAPI, macOS
  Keychain, Linux Secret Service/libsecret when available. If no supported OS
  store is available (for example a headless Linux service), use a separate
  owner-only key file with restricted permissions and report the fallback
  through local status/logging without revealing the key. Never put the master
  key in SQLite, `appsettings.json`, logs, API responses or project data.
- **File permissions:** owner-only directory and files (`0700`/`0600` on POSIX;
  explicit owner-only DACL on Windows), written atomically through a temporary
  file and replace. Fail closed on unreadable, corrupt or wrong-key data and
  name the store in the error; do not silently fall back to the environment
  when the vault exists but cannot be opened.
- **Backups and exports:** exclude the vault and its key material from host
  backups, project backups, exports, diagnostics and run artifacts. If an
  operator wants a portable backup later, it needs a separate explicit
  encrypted export design; a plain copy must not be documented as a restore
  path.
- **Threat model:** the local owner and processes running as that user are
  inside the boundary. Encryption protects a copied vault file or backup that
  lacks the key, and OS key-store wrapping protects against other local accounts
  and casual disk inspection while the OS store is locked. It does not protect
  against malware running as the same user or a process that can read runtime
  memory. State this limit in operator documentation.

#### 6.2.1 Implemented foundation (issue #703)

The runtime foundation implements the decisions above without adding the admin
API, host proxy, UI, environment import or live reload (those remain separate
issues).

- **Anchor and layout:** the vault is anchored to the directory of
  `INFERENCE_DATABASE_PATH`: `<database directory>/secrets/vault.json`,
  `<database directory>/secrets/vault.lock`, and (when key material is wrapped
  in a local key file) `<database directory>/secrets/vault.key`. The `secrets/`
  directory is owner-only (`0700` on POSIX; owner-only DACL on Windows). An empty
  `INFERENCE_DATABASE_PATH` disables the managed vault and keeps environment-only
  behavior with no files created.
- **File format:** `vault.json` is a JSON envelope with only `format`
  (`storyforge-secret-vault`), `version` (`1`), integer `revision`, `updated_at`,
  `nonce`, `ciphertext` and `tag`. The encrypted plaintext is
  `{"entries": {<definition id>: <secret>}}`. The payload is AES-256-GCM
  (`cryptography`) with a fresh 96-bit nonce per write. The header fields
  (`format`, `version`, `revision`, `updated_at`) are bound as AAD, so header
  tampering fails authentication. The revision starts at 1 on the first mutation
  and increments on every mutation. `SecretVault.revision` is the latest
  revision known to that store, including its own writes; `startup_revision` is
  the snapshot loaded when the store opened; `stored_revision()` reads the
  persisted revision and `restart_required` is true when it differs from
  `startup_revision`, so an in-process key change also requires a restart.
  `SecretStatus.restart_required` and the `SecretStore` protocol's
  `startup_revision`/`stored_revision()`/`restart_required` members expose the
  same restart state to callers without downcasting.
- **Key protection:** a random 256-bit key is generated on first write. The
  preferred backends are Windows DPAPI (`CryptProtectData` via `ctypes`), macOS
  Keychain (`security` CLI) and Linux Secret Service (`secret-tool` when
  available). DPAPI wraps the key in `vault.key` with
  `protection: "dpapi"`; Keychain and Secret Service keep the key in the OS
  credential store and create no key file. If no OS backend is available or it
  fails, the key is stored in `vault.key` with
  `protection: "file_fallback"` and `0600`/owner-only DACL permissions; one
  warning names the key-file path and fallback without the key. `vault.key` is
  never included in the vault envelope. `SecretVault.key_protection` and
  `SecretStatus` report `os` or `file_fallback`, or `None` for an empty store
  with no key material yet. OS command arguments never contain the key:
  Keychain uses `security -i` with the command on stdin and Secret Service uses
  `secret-tool` stdin; both read back the key after storing it before trusting
  the OS store.
- **Writes and locking:** mutations take a cross-process lock on `vault.lock`
  (plus an in-process lock), write a same-directory temporary file with
  owner-only permissions, flush and `os.replace` it, and fsync the directory on
  POSIX. Concurrent writers re-read the current revision under the lock.
  Existing directory, vault, key and lock permissions/DACLs are tightened on
  open, including orphan `vault.key` material when `vault.json` is absent; an
  orphan key is validated so a corrupt key fails at startup and a valid key is
  reused. Symbolic links and non-file vault/key paths fail closed. Drafts that
  would exceed the vault file read limit are rejected before replacing the
  current vault and before creating a new vault's key or lock files; deleting
  from a missing vault creates no directory or lock file.
- **Fail-closed behavior:** an existing vault that is unreadable, corrupt,
  wrong-key, header-tampered or missing its key raises `SecretVaultError` naming
  the vault path; secret values never appear in error text. Startup validates
  and opens the vault before initializing the runtime database, so a corrupt
  vault stops startup without writing runtime state and never falls back to
  environment keys.
- **Credential resolution:** `CredentialResolver` resolves managed > environment
  > unset for provider and media definition ids. A managed entry wins and logs
  one warning per definition id when an environment value is ignored; deleting
  the managed entry exposes an environment fallback live, with a warning.
  Environment values are never copied into the vault automatically, resolution
  from the environment logs one non-secret deprecation warning per definition,
  and the fallback is deprecated after migration. Legacy Deepgram
  `DEEPGRAM_API_KEY` was removed in #706; only
  `INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY` (and its `__TOKEN` alias)
  is read.
- **Exclusions:** host backups, project backups, project exports and diagnostics
  bundles do not read `data/secrets/`; tests place marker files there and verify
  the artifacts omit both the files and their contents. Vault data is also
  outside project/run artifact roots. There is no automatic vault backup or
  restore; a future explicit encrypted vault export/restore is a design
  follow-up only and is not implemented.
- **Threat model:** the local owner and processes running as that user are
  inside the boundary. Encryption protects a copied vault file or backup without
  the key, and OS key-store wrapping protects against other local accounts and
  casual disk inspection while the OS store is locked. It does not protect
  against malware running as the same user or a process that can read runtime
  memory.
- **Evidence:** `src/inference/storage/vault.py`,
  `src/inference/storage/key_protection.py`,
  `src/inference/storage/credentials.py`,
  `src/inference/storage/permissions.py`, `tests/unit/test_secret_vault.py`,
  and the `data/secrets/` marker assertions in the C# backup, export and
  diagnostics tests.

### 6.2.2 Connection secret references (issue #708)

User service connections use the same runtime vault with vault-only resolution.
A user connection carries a non-secret `secretRef` derived from its connection
id (`connection-<connectionId>`) in `app.db`; the secret value lives only in
the encrypted runtime vault. The runtime exposes `GET` for non-secret status
and write-only `PUT` at `/v1/admin/connections/{connectionId}/credential`, and
the host proxies the write-only update at
`PUT /api/connections/{connectionId}/credential`. User connections have no
environment fallback, and the environment policy refuses an
`INFERENCE_CONNECTIONS_*` variable. Connection `publicConfig` fields must be
declared by the service kind's integration definition, and
`POST /api/connections/{connectionId}/verify` asks the runtime to verify the
declared health route without returning or logging the secret; the host stores
only a non-secret summary and keeps `verifiedAt` on a failed check.

Installation defaults are additive `owner_user_id = NULL` connection rows whose
`secretRef` is the existing integration or media definition id. They keep the
managed-then-deprecated-environment provider credential path and are managed
through provider settings; no secret is copied. Project access is stored in
`project_connection_grants` as connection id, service kind and validated
operation ids. Missing vault entries refuse use, revoked or disabled grants
refuse use, an unavailable vault fails closed, and no response, grant, metadata
row, log or host backup carries a secret. Host backup copies remove connection,
grant and project-default rows from the archived `app.db` copy.

Installation defaults are implicitly usable by the local owner's projects with
no grant; user connections require an active project grant. The host guard
refuses unknown operations, disabled connections, missing grants or secrets,
and an unavailable vault. Issue #708 implements the minimal connection and grant
tables, routes and guard/resolver contracts for this model. Issue #717
implements connection verification and definition-declared `publicConfig`
validation. Issue #715 adds run-start connection resolution, per-attempt
capability tokens and runtime secret enforcement. Issue #719 adds project
connection defaults and default grant selection. Issue #718 implements the
Settings UI for connections, preferences and project grants. User membership
and automatic background verification remain future #632 phases. Issue #716
implements the user record, credential links and safe preferences API.

### 6.3 Why not just use the OS key store only?

An OS-only store is attractive but makes the Python runtime depend on a
platform credential backend that may be absent in a headless Linux service or
container. It also complicates predictable startup and tests. The encrypted
vault gives one portable baseline and lets the OS store protect the vault key
when available. This respects #428's portability concern while using OS
protection where it exists.

## 7. Recommended target model

### 7.1 Ownership and API shape

1. **Python runtime owns the vault.** Only the runtime reads the vault and
   builds provider/media adapters with keys in memory. The host never reads a
   key from the vault.
2. **Write-only credential update API.** Add a runtime admin endpoint, for
   example:

   - `PUT /v1/admin/integrations/{id}/credential` with a JSON body containing
     `api_key` (string to set/replace) or `null` to remove. Reject unknown
     fields, blank values and plaintext `api_key` sent through the general
     `/v1/admin/config` route. The response contains only non-secret status:
     `api_key_set`, `source` (`managed`, `environment`, `unset`),
     `restart_required` and maybe a non-secret revision. It never returns the
     key.
   - Extend `GET /v1/admin/config` integration views with
     `api_key_set`, `api_key_source` and `restart_required` (no key value);
     keep existing placeholder behavior for legacy fields.
   - The endpoint requires the runtime `admin` scope, is audited with the
     existing actor fields and never logs the request body or credential value.
3. **Host proxy.** Add a host route under `/api/settings/providers/{providerId}`
   (for example `PUT .../credential`) requiring host `admin` scope (and CSRF in
   Network mode). The host forwards only the allowed credential field to the
   runtime admin API using `StoryForge:Inference:BearerToken`, in memory. It
   must not write the key to `app.db`, logs, diagnostics or `host-settings.json`,
   and must not echo it in a response. Regenerate the OpenAPI document and C#
   client when the contract is implemented.
4. **Settings UI.** On each provider card, show set/not-set and whether the
   source is managed or environment. Provide a password input with Save and
   Remove actions; never prefill or return the current value. Clear the input
   after Save. Show non-secret status including any restart-required notice;
   the Verify action uses the live managed credential and needs no restart after
   a managed update. State clearly that removing a managed key exposes an
   environment fallback if one is present.
5. **Media credentials use the same store.** REST media definitions use the
   same definition-id key entry. Deepgram is normalized into the same path by
   issue #704. Keys are never sent through workflow packages, project settings
   or artifact responses.

### 7.2 Precedence

For each integration/definition id, resolve credentials in this order:

1. **Managed vault entry** for that id, if present.
2. **Environment credential** for that id:
   - legacy group names `INFERENCE_COLIBRI_API_KEY` and
     `INFERENCE_OPENAI_API_KEY` map to `colibri` and `openai`;
   - definition name `INFERENCE_INTEGRATIONS_<ID>__API_KEY` (with `__TOKEN`
     accepted as the existing alias) maps to `<ID>`;
   - the existing legacy/env precedence inside that layer stays unchanged.
3. **Unset.** Remote providers that require a key report missing configuration
   as they do today; loopback providers that need no key continue to work.

Additional rules:

- When both a managed entry and an environment key are present, the managed
  entry wins. The admin/integration view reports `source: managed` and a
  non-secret warning that the environment value is ignored. Logs name only the
  integration id, never the value. Do not fail startup merely because both
  exist, so an operator can rotate from environment to managed safely.
- If a vault entry is removed and an environment key is still set, the
  environment key becomes the source on the next request with a warning. The UI
  must warn before removal; the status response reports the resulting source.
  Environment fallback is deprecated after migration. This is an explicit
  fallback, not a silent fallback inside a selected connection (the #632
  connection model later forbids fallback between selected connections).
- Do not auto-copy environment values into the vault during normal startup.
  Environment values may have been previously copied or exposed; writing them
  to disk must be deliberate. Migration is manual re-entry in Settings →
  Providers or the credential endpoint only; there is no import CLI/API action.
  Set the managed key (it applies live), verify it, then unset the old variable
  and restart when convenient. Headless deployments can keep using environment
  variables without a vault, with a deprecation warning, until the fallback is
  removed in a future release.
- Do not silently use the environment if a vault exists but is corrupt,
  unreadable or cannot be unlocked. Fail clearly on the affected store, with no
  secret in the error message.

### 7.3 Restart and rotation

- Managed credential changes apply live. The runtime resolves credentials per
  request, so setting, rotating or removing a managed key takes effect on the
  next provider or media request and reports `restart_required: false`. The
  vault records a non-secret revision; a revision written by another process
  reports `restart_required: true` until the runtime restarts.
- Verification uses the live managed credential immediately, with no separate
  candidate-key probe. A runtime configuration change (endpoint, enablement or
  other non-secret settings) still needs a restart because providers and media
  engines are built at startup.
- Rotation procedure: set a new managed key, verify it, then unset the old
  environment variable if one exists and restart when convenient so the process
  no longer receives it. Environment-only key changes still need an environment
  change and a runtime restart, and environment keys are deprecated. Revocation
  or deletion follows the same live rule as a managed update.

### 7.4 Deepgram credential normalization

Issue #704 moved `deepgram-aura-2` onto the integration credential model. The
definition previously declared `auth.schemes: [none]` and the hosted engine read
`DEEPGRAM_API_KEY` directly, bypassing normal definition credential naming,
`api_key_set` reporting and verification. The implementation follows the
resolved decisions:

- the definition declares a secret `api_key` field and reads
  `INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY`;
- `DEEPGRAM_API_KEY` was a temporary compatibility fallback and was removed in
  issue #706; only `INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY` (and its
  `__TOKEN` alias) is read;
- the dedicated hosted adapter preserves the Deepgram
  `Authorization: Token <key>` format, without changing the closed auth-scheme
  list or weakening `declarative-integrations.md`;
- `/v1/admin/config` reports keyed media credential status in its
  `media_integrations` list (`api_key_set` and `api_key_source`, never the key);
  Deepgram has no network verification probe, and uses the runtime vault and
  deprecated environment fallback through the same resolver.

### 7.5 Accepted update to the #428 decision

Issues #703–#706 updated [`provider-credentials.md`](provider-credentials.md)
and the runtime security/secrets sections of [`architecture.md`](architecture.md)
(§5.8 and §5.9) with these changes:

- Provider and media keys may live in a runtime-owned encrypted vault outside
  `inference.db`, `app.db`, `runs.db`, project files, logs, artifacts,
  diagnostics and backups.
- The process environment remains a fallback for deployments without a managed
  vault and for migration, with precedence managed > environment. It is
  deprecated after managed migration: using an environment key logs one
  non-secret warning per definition, and the fallback will be removed in a
  future release. No startup copy occurs; migration is manual re-entry only.
- The host and UI may transmit a write-only credential update to the runtime
  admin API, but they never store, log or return the secret. The runtime remains
  the sole resolver and owner. A managed credential update applies live without
  a restart; a vault revision changed by another process reports
  `restart_required: true`.
- `architecture.md` §5.8/§5.9 now describe the managed vault and the write-only
  host/UI path. The host-to-runtime bearer token storage described in §5.8 is
  separate and remains out of scope for these changes.
- The no-plaintext-SQLite and no-secret-in-logs/responses/backups rules remain.
- Vault files and key material stay excluded from backups, exports and
  diagnostics. A future explicit encrypted vault export/restore is a documented
  follow-up only; it is not implemented.
- The removed Deepgram `DEEPGRAM_API_KEY` fallback is documented; only the
  canonical definition credential remains.
- Existing stored provider keys are still removed from `inference.db` and
  treated as exposed; this design does not re-enable SQLite key storage.

### 7.6 What stays in the environment or CLI permanently

| Category | Values | Why they stay |
| --- | --- | --- |
| Runtime bootstrap/topology | `INFERENCE_DATABASE_PATH`, `INFERENCE_HOST`, `INFERENCE_PORT`, `INFERENCE_LOG_LEVEL`, `INFERENCE_LOG_JSON`, `INFERENCE_ARTIFACT_ROOT`, `INFERENCE_TLS_CERTFILE`, `INFERENCE_TLS_KEYFILE`, `INFERENCE_TRUST_PROXY_TLS`, `INFERENCE_INTEGRATIONS_PATH`, `INFERENCE_AUTH_ENABLED` | Needed before SQLite opens or to define process/network topology; not user preferences |
| One-time inference bootstrap secret | `INFERENCE_AUTH_BOOTSTRAP_TOKEN` | Seeds the first admin key hash then is ignored; not a stored provider credential |
| Host process/startup values | `--data`, `--workflows`, `--ui`, `--mode`, `--host`, `--port`, `--cert`, `--cert-password-file`, `--create-cert`, `--reset-owner`, `STORYFORGE__PYTHON` | Deployment paths, bind topology and operator recovery actions |
| Host inference connection | `StoryForge:Inference:BaseAddress`, `RequestTimeout`, `StreamIdleTimeout`, `MaxResponseBodyBytes`, `Logging:LogLevel:Default` | Installation connection/tooling values; not provider account secrets |
| Host-to-runtime bearer token | `StoryForge:Inference:BearerToken` | Installation service credential; keep in host config/secret source for now, with a separate future decision if the host should generate and store it in an owner-only host secret |
| Host TLS password | `STORYFORGE_CERT_PASSWORD` or `--cert-password-file` | Installation TLS security material; generated certificates keep their owner-only password file |
| Provider key fallback | Existing `INFERENCE_*_API_KEY` / definition credential variables | Deprecated fallback for headless/automation and migration; primary UI-managed path is the vault; the service never copies values and will remove the fallback in a future release |

## 8. Security invariants and validation expectations

Future implementation issues must prove these properties:

- No provider or media key value appears in `inference.db`, `app.db`, `runs.db`,
  `host-settings.json`, `appsettings.json`, logs, error messages, API responses,
  OpenAPI examples, run records, artifacts, diagnostics bundles, exports or
  host/project backups.
- Creating, replacing and removing a key is write-only. A read route returns
  only `api_key_set`, source and restart state; the raw input is not echoed.
- The host proxy and UI never persist the key; request logging and error
  handling redact the body and value; the key is not stored in browser storage
  or URL state.
- Vault writes are atomic and owner-only; tests cover wrong-key/corrupt-file
  failure without secret disclosure, POSIX permissions, Windows DACL behavior,
  concurrent/partial writes and restart detection.
- Managed > environment precedence is tested, including the ignored-environment
  warning, removal exposing environment fallback and failed/corrupt vault not
  falling back silently.
- Existing provider verification, endpoint-move and enablement gates continue to
  use the effective credential with the same origin and credential-sent rules.
- Headless deployments with environment keys keep working with no vault, with a
  deprecation warning.
- Environment credential resolution logs one non-secret deprecation warning per
  definition and never exposes the value.
- Deepgram compatibility tests cover the canonical variable and alias, status
  reporting and header format, and prove the removed `DEEPGRAM_API_KEY` name is
  ignored.

## 9. Proposed implementation issues and dependencies

Do not create these issues until the recommendation is accepted. They are
separately scoped so each can ship and be reviewed without mixing storage,
transport, UI and migration.

| Proposed issue | Scope | Depends on | Notes |
| --- | --- | --- | --- |
| A. Normalize Deepgram credential metadata and variable | Move `deepgram-aura-2` onto the integration credential model and reporting; temporary compatibility fallback later removed in #706 | Acceptance of the credential-plan direction | Can run in parallel with vault work; no vault required for the normalization itself |
| B. Runtime-owned encrypted secret vault | Vault file format/encryption, vault location anchor and filename, OS key wrapping with owner-only fallback, permissions, atomic writes, startup failure behavior, backup/diagnostic exclusion, read/write/delete/source/revision interface, tests | Acceptance of the recommendation | Security foundation; Settings UI supports provider and connection credentials (#718); anchor to `INFERENCE_DATABASE_PATH` data directory |
| C. Write-only runtime credential API and host proxy | Admin credential routes, validation and redaction, OpenAPI/client regeneration, host proxy routes with admin scope and CSRF, status/restart fields, audit logs | B | Keep provider keys out of the general `/v1/admin/config` document |
| D. Settings UI credential editing | Provider card password input, Save/Remove, set/source/restart display, warning on removal with environment fallback, no readback or browser persistence, accessible keyboard flow | C | Verify action guidance uses the live managed credential |
| E. Environment migration and compatibility docs | Manual re-entry migration flow, precedence warning, deprecation notes for environment and legacy keys, environment fallback docs, update `provider-credentials.md`, `architecture.md` §5.8/§5.9 and provider guides | B, C (docs can start earlier) | No silent copy from environment; no automatic key rotation |
| F. Align vault references with #632 user connections | Map connection `secretRef` to vault entries for installation defaults and future user connections/grants | B and #632 phase 1/2 | Implemented in #708 with vault-only user connection secrets, additive installation defaults and minimal connection/grant persistence; no secret in connection metadata |
| G. Host runtime service credential management (optional) | Decide whether the host generates/stores its own runtime bearer tokens outside config/env | Separate installation-security decision | Not required for provider vault delivery |

Suggested order: accept this document and the #428 update → B → C → D, with A
in parallel and E completed before external migration advice is published. F
follows the #632 phases.

## 10. Decisions and open items

1. **Accept the #428 change (resolved #703–#706):** allow provider/media keys in
   a runtime-owned encrypted vault, with deprecated environment fallback and
   write-only host/UI updates.
2. **Vault protection details (resolved #703):** OS-wrapped key plus owner-only
   key file fallback for headless hosts.
3. **Environment fallback lifetime (resolved #706):** deprecated after managed
   migration; logs one non-secret warning per definition and will be removed in
   a future release. The earlier recommendation to keep it indefinitely is
   superseded.
4. **Explicit import (resolved #706):** manual re-entry only in Settings →
   Providers or the credential endpoint; no import CLI/API action and never a
   silent copy.
5. **Restart policy (resolved #705):** managed credential changes apply live;
   a vault revision changed by another process reports `restart_required`.
6. **Deepgram (resolved #704, #706):** canonical definition credential only;
   the old `DEEPGRAM_API_KEY` fallback was removed in #706; the hosted adapter
   keeps `Authorization: Token`.
7. **Vault backup (resolved #706):** vault and key material stay excluded from
   host/project backups, exports and diagnostics; a future explicit encrypted
   export/restore is a follow-up only and is not implemented.
8. **Host-to-runtime bearer token (open):** remains installation security
   material outside the provider vault and out of scope for #706. The current
   architecture §5.8 token-storage text also needs alignment with current host
   config.
9. **User connections (resolved #708):** the managed vault is the secret source
   behind #632 connection `secretRef`s, with no environment fallback for user
   connections and no secret stored in connection rows or project grants.
   Installation defaults map additively to existing provider vault entries and
   keep the deprecated environment fallback until migrated; minimal connection
   and grant persistence was included in #708.

## 11. Evidence index

| Claim | Evidence |
| --- | --- |
| Runtime environment policy accepts only bootstrap values and credentials; empty DB uses defaults; provider keys are never seeded into SQLite | `src/inference/configuration/settings.py`; `src/inference/configuration/runtime.py`; `.env.example` |
| Runtime document version 6 removes stored provider credentials; `/v1/admin/config` redacts keys and rejects plaintext key updates | `src/inference/configuration/runtime.py`; `src/inference/storage/config.py`; `src/inference/api/routes.py`; `docs/design/provider-credentials.md` |
| Runtime configuration fields and grouped settings are defined in the service settings model | `src/inference/configuration/settings.py`; `docs/inference-service.md` |
| Inference runtime API-key hashes, scopes and one-time token creation live in SQLite admin routes | `src/inference/storage/keys.py`; `src/inference/security/__init__.py`; `src/inference/api/routes.py` |
| Provider/media credential names and catalog definitions | `src/inference/configuration/settings.py`; `src/inference/media/rest.py`; `src/inference/media/hosted.py`; `integrations/inference/*/integration.yaml`; `integrations/media/*/integration.yaml` |
| Deepgram uses `INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY` (and its `__TOKEN` alias) only, ignores the removed `DEEPGRAM_API_KEY` name, and declares secret `api_key` metadata | `src/inference/media/hosted.py`; `src/inference/media/credentials.py`; `integrations/media/deepgram-aura-2/integration.yaml` |
| Host reads inference connection settings from `appsettings.json`/environment and validates them | `dotnet/src/StoryForge.App/appsettings.json`; `dotnet/src/StoryForge.App/AppSetup.cs`; `dotnet/src/StoryForge.App/Application.cs`; `dotnet/src/InferencePlatform.Contracts/InferenceServiceOptions.cs` |
| Host startup precedence and CLI options, TLS password sources and host settings storage | `dotnet/src/StoryForge.App/Web/WebCommand.cs`; `dotnet/src/StoryForge.App/Web/Settings/HostSettingsService.cs`; `dotnet/src/StoryForge.App/Web/Settings/HostSettingsModels.cs`; `docs/install-and-upgrade.md`; `docs/security-network-mode.md` |
| Host TLS private key and password files are owner-only and managed through TLS status/generate/import | `dotnet/src/StoryForge.App/Web/Settings/TlsSettingsService.cs`; `dotnet/src/StoryForge.App/Web/Settings/TlsSettingsModels.cs`; `dotnet/src/StoryForge.App/Security/TlsCertificate.cs` |
| Host provider settings proxy forwards write-only credential updates in memory and never stores or logs keys | `dotnet/src/StoryForge.App/Web/Settings/ProviderSettingsService.cs`; `dotnet/src/StoryForge.App/Web/Settings/ProviderSettingsTransport.cs` |
| Settings UI Providers panel supports write-only credential set/remove with non-secret status and no readback | `ui/src/components/ProviderSettingsPanel.tsx`; `ui/src/pages/SettingsPage.tsx` |
| Host backup copies runs/app databases, host settings and projects only | `dotnet/src/StoryForge.App/Web/Settings/HostBackupService.cs` |
| Project settings safe keys and user-layer plans | `dotnet/src/StoryForge.Core/Projects/ProjectSettings.cs`; `docs/design/user-ownership-layer.md`; `docs/design/project-model.md` |
| #428 decision, architecture credential rules and host-token drift, and #632 deferred runtime vault | `docs/design/provider-credentials.md`; `docs/design/architecture.md` §5.8/§5.9; `docs/design/user-ownership-layer.md` |
