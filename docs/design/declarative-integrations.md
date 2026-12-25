# Declarative integration catalog

Status: schema version 2 is implemented. The catalog has three network adapters
(`openai-compatible`, `anthropic`, `rest`) plus `built-in-media` for in-process
engines, with 11 inference definitions and 10 media definitions.
`openai-images` is the first `rest` definition. Startup loading and
definition-driven provider registration are unchanged. §12 records two cases
from shipped code and three decisions; §14 records the version 2 change.

Source of the pattern: the StrangeWave Conductor application
(`schbubba/strangewave-conductor`). That application already runs device
integrations from YAML definitions. This document records what it does, then
adapts it to StoryForge.

History: when this design was written it added no adapter, no loader, no plugin
system and no migrated provider. The implementation followed in §11.

## 1. What StrangeWave proves

StrangeWave describes a device with one YAML file per protocol and runs each
file with a generic service:

| YAML file | Protocol | Service that runs it |
| --- | --- | --- |
| `samsung.smarttv.dialreceiver.rest.yaml` | REST over HTTPS | `RestService` |
| `samsung.smarttv.dialreceiver.websocket.yaml` | WebSocket over WSS | `WebSocketService` |
| `samsung.smarttv.mediarenderer.soap.yaml` | SOAP over HTTP | `SoapService` |
| `samsung.smarttv.dialreceiver.cloud.yaml` | Cloud REST with OAuth2 | Auth base service (path cannot instantiate; see below) |

`AuthBaseService` is the shared base class. The three concrete services above
extend it; there is no fourth protocol service. `ServiceFactory` routes
`protocol: cloud` to the abstract `AuthBaseService`, so that path raises
`TypeError` and the cloud file never runs. The design treats that as the
reason for its rule in §4: an unknown or unusable adapter must fail loudly, and
a path that has never run is not evidence.

The pieces are small and separate:

- `DeviceManager._load_configurations` reads every `*.yaml` in a directory with
  `yaml.safe_load`, then maps it into `Deviceconfig.load_config`.
- `Deviceconfig` is a plain data class: match rules, interface, capabilities,
  authentication steps, applications and key mappings.
- `ServiceFactory.create_service` picks the service from `interface.protocol`
  and fails with `Unsupported protocol` for anything else.
- `RestService.execute_capability` fills `{param}` placeholders into
  `command_template`, joins the result to `interface.url`, sends the request,
  and returns JSON or text.
- `WebSocketService` fills the same placeholders, then sends a JSON document or
  a raw string on the socket.
- `SoapService` turns `command_template` into a SOAP action, builds elements
  from the declared params, and reads the named return fields.
- `DeviceManager` sorts interfaces by `priority` and runs the first one that has
  the requested capability.

Two behaviours matter for this design:

1. The YAML holds names, templates, field lists and match rules. It holds no
   code. The services hold the logic.
2. Where the YAML would need a step list, StrangeWave pays for it. The
   WebSocket token capture is `connect`, `wait`, `listen`, then extract a field
   from an event. That is close to a small program, and §9 treats it as a limit
   rather than a feature to copy.

The four files also show duplication. The cloud REST file and the local REST
file overlap on the same 17-entry `applications` list (the local file adds two
more), and the cloud file repeats `device_id` in every capability. The design
keeps the shape and removes that repetition.

## 2. Proposed StoryForge shape

```
integrations/
  inference/
    openai/
      integration.yaml
      README.md
  media/            # one definition per media engine
    openai-images/
      integration.yaml
      README.md
schemas/
  integration.schema.json
```

Rules:

- One `integration.yaml` per integration. Its README sits beside it.
- Folders group by kind (`inference`, `media`), then by integration id.
- File names are stable. Use `integration.yaml`, not the provider name.
- The catalog holds definitions only. No credentials, no generated media, no
  code, no executable expressions.

Install layout:

- Shipped definitions are authored in the repository `integrations/` directory
  and ship inside the wheel as `inference/integrations/catalog`.
  `inference.integrations.shipped_catalog()` returns the installed directory; in
  a source checkout it resolves to the repository directory.
- A user override directory (`%APPDATA%\StoryForge\integrations` on Windows,
  `~/.config/storyforge/integrations` elsewhere) is read after the shipped
  directory. An override replaces a definition with the same `kind`, `id` and
  `version`. A different `version` is a conflict: loading stops until one of the
  two definitions is removed. `INFERENCE_INTEGRATIONS_PATH` names another
  directory; unset uses the location above and an empty value reads none. The
  path is startup topology: it is not stored in SQLite or shown by the admin
  API.
- The loader never writes to either directory.

## 3. One schema: YAML and Markdown

### YAML

The YAML file is the machine-readable record. The schema declares these fields
and no others. Unknown fields are errors.

Top level:

| Field | Required | Meaning |
| --- | --- | --- |
| `schemaVersion` | yes | Format version. This design defines `2`. |
| `kind` | yes | `inference` or `media`. |
| `id` | yes | Stable, path-safe, unique within `kind`. |
| `name` | yes | Human name. |
| `description` | yes | One sentence. |
| `version` | yes | Integration version, quoted string. |
| `adapter` | yes | Registered adapter id. The loader fails on an unknown id. |
| `legacySettings` | no | Settings group kept for compatibility. Its enablement flag and adapter tuning apply; its address and display name apply only when the operator set them, so the definition stays the default. Locality follows the effective endpoint. Only a shipped `kind: inference` definition may name one; an unknown name is a loader error naming the definition and the field. |
| `protocol` | yes | `rest`, `sse` or `none`. |
| `endpoint` | unless `protocol: none` | `default` (string), `configurable` (bool), optional `local` (bool). An in-process engine declares none. `configurable` is refused on `rest`: media has no runtime endpoint override. |
| `auth` | yes | `schemes` (closed list), `fields`, and optional `header` for `api-key-header`. |
| `capabilities` | yes | List of capability objects. |
| `config` | no | Extra configuration fields. |
| `publicConfig` | no | Non-secret connection metadata fields accepted from user connections. Each field declares a `name` and either a scalar `type` (`string`, `integer`, `number` or `boolean`) or a non-empty `allowed` list of strings. Names must be unique and must not collide with auth or config fields, secret-like names or endpoint fields. The host validates connection `publicConfig` against these declarations in addition to its existing secret and endpoint refusals. |
| `unsupported` | no | List of `{feature, reason}` objects. |

Capability object:

| Field | Required | Meaning |
| --- | --- | --- |
| `id` | yes | Stable name used by callers. |
| `method` | for `rest` | HTTP method the adapter sends. It appears with `path`. |
| `path` | for `rest` | Wire path, relative to `endpoint.default`. A leading `/`, a scheme and `..` are refused. A `rest` path may name `{model}` or a declared config field. |
| `request` | for `rest` | Closed body builder: `openai-image`, `openai-speech` or `prompt-json`. Refused on the other adapters. A speech definition uses `openai-speech`. |
| `response` | for `rest` | `kind` (`image`, `audio`, `video`, `bytes`), `result` (one dot path with `[n]` or `[*]`), `encoding` (`base64`, `url`, `bytes`) and `media_type`. `url` needs a public HTTPS host, so a local endpoint cannot use it. Every encoding, including `bytes`, must fit the modality's media-type family. |

Auth field: `name`, `secret` (bool), `required` (bool), and optional `default`.
`auth.header` names the header an `api-key-header` key goes in; it is required
with that scheme and refused without it. A single value form is
`{name: api_key, secret: true, required: true}`.

`config` field: `name`, `required` (bool), and optional `default`. No `secret`
key; a secret belongs under `auth.fields`. A default is a scalar or a list of
literal strings, such as the model patterns a provider hides. A list holds no
reference and no `{placeholder}`. A value an operator sets in the named
settings group wins; otherwise the definition's value replaces the group
default, so the definition is the one owner of the shipped tuning. A definition
that the service registers must supply `max_tokens_field`,
`json_schema_supported`, `degraded_on_503`, `per_model_capabilities` and
`excluded_model_patterns` when its adapter reads them.

`publicConfig` field: `name`, optional `type`, and optional `allowed`. At
least one of `type` or `allowed` is required. `allowed` holds unique non-empty
literal strings and requires `type` to be absent or `string`. A field with
type other than `string` cannot name allowed values. The loader refuses
duplicate names, names already declared under `auth` or `config`, and
secret-like or endpoint-like names. Shipped OpenAI definitions declare the
supported non-secret fields (for example `organization`, `project` and
`service_tier` with allowed values); connection validation uses the current
definition declarations and keeps the existing secret and endpoint denylist.

`required` means the same in both lists: the definition needs the field to start.
Registration refuses an enabled definition whose required field has no value, with
the definition, the field and the way to supply it named; a disabled definition is
never asked. A field counts as supplied when the definition resolves it or the
override block sets it, even when the adapter then holds an empty value; a
definition that can start without a setting marks it optional and reports the
gap at work instead.

Two exemptions keep a supported deployment legal. A loopback endpoint supplies a
required `api_key`, because the adapter sends no key to a server on this machine.
A `base_url` or `api_key` the definition's named settings group holds also
counts as supplied.

`required` is refused where nothing could enforce it. The loader rejects
`required: true` on `display_name` and `locality`: the definition always supplies
one (the definition's `name` or the group's `display_name` fills the first, and
the endpoint or the named settings group fills the second), so the flag could never
fail. It also rejects the flag on any name the adapter's settings model owns, such
as `verify_tls` or `request_timeout_seconds`: the model always holds a value, so
the flag could never fail there either. `base_url` and `api_key` keep the flag,
because a definition whose named settings group supplies neither can still lack
one: such an id is refused at startup with the variable to set, and a remote
endpoint with no key stops its definition. A group that always supplies one
makes the flag inert. The loader rejects `required: true` on a `kind: media` definition that names
`built-in-media`, because that adapter checks no required value. A `rest` definition may carry the flag. A missing `api_key` leaves its engine out of the
catalog, with an unavailable row that names the variable. Any other required value needs a default;
the path placeholder reads that default, so it is not a second source. The
loader stops when no default exists. A built-in media file that already
carries the flag must set it to false, because the loader stops on the first bad
definition and with it the whole start.

An HTTP adapter sends three routes: `chat` (`POST`), `list_models` (`GET`) and
`health` (`GET`). The loader refuses a definition that names such an adapter and
omits one of the three, or gives it another method, because the adapter would
send a request that cannot work. The adapter reads every path from the
definition, so a definition that names `api/chat` is called there and nowhere
else. No client holds a default path.

The loader refuses a leading `/`, a scheme and `..` in a path. A definition that
names an HTTP adapter cannot put a `{placeholder}` in one of those three routes:
the adapter sends the path as written and cannot fill it. An override written
before this rule needs a method and a path on its `chat`, `list_models` and
`health` capabilities; without them the loader names the missing route and
stops startup.

Terms, used only this way:

- **Configuration field**: a value the user sets at runtime. It is declared, and
  it has a name.
- **Secret value**: the value of an `auth.fields` entry whose `secret` is true.
  It is never stored in the definition or runtime configuration. Registration
  resolves it from the managed runtime vault first, then the deprecated
  environment fallback `INFERENCE_INTEGRATIONS_<ID>__API_KEY`, or from the
  `api_key` of the settings group the definition names, which is itself supplied
  only by its environment variable.

Substitution rules:

- `{field}` inserts a declared configuration or auth field value.
- `{field}` with an undeclared name is a validation error.
- There are no other substitutions. No expressions, no loops, no defaults
  computed at run time.

### Markdown

The README is the human record. It must cover:

- what the integration supports, and what it does not;
- required settings and which ones are secret;
- the capabilities it exposes;
- known provider quirks and error behaviour;
- one worked example.

The README and the YAML must agree. CI reads both and compares capability ids,
setting names, secret flags and unsupported features. A README that names a
capability the YAML does not declare fails. `scripts/check_integration_docs.py`
is the check. It runs in the `Python tests` job.

The check reads a fixed shape. A README that skips it fails with a named reason.

- A settings table whose header starts with `Setting` and has a `Secret`
  column.
- A capability table whose header starts with `Capability`, and a
  `Capabilities:` line with the same ids.
- A section headed "What it does not support" that names every declared
  feature.

Each table row names one id in backticks. A declared capability must appear in
both the table and the line. Every declared unsupported feature must appear in
that section. The section may name other things, such as the response mode the
integration does not use. Only declared features are compared.

## 4. Definitions, adapters and provider code

Three layers, one job each: the **definition** names the adapter, endpoint,
auth, capabilities and mappings; the **generic adapter** implements a protocol
against one contract; **provider code** handles what the contract cannot
express.

A new provider on a supported contract needs a definition, a README and no
code. A new protocol needs one adapter. A provider with a real quirk handles it
in the adapter; a definition cannot name a quirk, and the loader refuses the
field. The adapter does not fork into a whole second adapter for one difference,
which would duplicate it. There is no "best effort" fallback, because a silent
fallback hides lost data.

One adapter can serve several providers when the difference is data. OpenAI,
LM Studio and llama.cpp all speak the chat contract, so they share
`openai-compatible`; the definition names the adapter and the paths, and the
settings hold the wire facts that differ - the output-token field, whether a
JSON schema is verified, the meaning of a 503 on the health route, and the
per-model capability patterns. No adapter branches on a provider id. A new
compatibility group is a row in the settings table, not a second adapter.

StrangeWave draws the same boundary. Its `translate_capability` table in
`DeviceManager` is provider-specific code that stayed in code. It did not go
into YAML.

## 5. Contracts by kind

StoryForge does not have one kind of integration. Keep the contracts separate.

### Inference

The common contract is the chat shape the C# client already uses: messages,
model, tools, stream, usage. Provider selection and capability decisions stay
in the Python inference service, as `IInferenceServiceClient` states today.

Fields the contract must keep, or the integration must declare as unsupported:

- tool and function calls;
- system and developer roles;
- structured output;
- streaming events, including partial tool calls;
- usage and token counts;
- reasoning metadata.

The Python service ships two HTTP adapters: `openai-compatible`, used by
`openai`, `lmstudio` and `llamacpp` (and other OpenAI-compatible definitions),
and `anthropic` for the Messages API. Step 4 of §11 added the first; a later issue
added the second. Provider engine facts stay in settings, as §4 describes. The
catalog loader still accepts in-process (endpoint-less) definitions; no shipped
definition uses one.

### Media

Media generation has its own contract: one `MediaRequest` and one
`MediaResponse`, with `status: succeeded | failed` and the assets plus
provenance in the response. It is synchronous today. This design does not
change that.

A provider with a queued job API is adapter work: the adapter polls and returns
one response. Do not add a job model to the contract until two providers need
it.

The service ships one hosted media adapter, `rest`. It owns the HTTP call and a
closed set of request builders (`openai-image`, `openai-speech`, `prompt-json`)
and result kinds (`image`, `audio`, `video`, `bytes`). The definition names one
builder and one result path; the adapter holds no provider id. `openai-images`
is the first shipped definition.

Do not shape media as chat. A provider that makes images and audio gets one
media definition, not two inference definitions. The media contract has one
operation, `generate`.

### Tools

Tool definitions may reuse the catalog later. This design does not cover them.

## 6. Validation, versioning and loading

A definition goes through four checks, in order:

1. **Parse.** YAML parses and maps to the schema.
2. **Validate.** Schema check, unknown fields rejected, cross-field rules
   checked: adapter known, protocol allowed for the adapter, kind matches the
   adapter, the endpoint is present exactly when `protocol` is not `none`, every
   `{field}` has a declared field. The reverse is not required:
   an adapter may consume a field directly without a template.
3. **Resolve.** A separate resolver joins the definition with runtime
   configuration: an endpoint override, or one `${...}` reference (§13). It
   does not read secret values. The loader itself never resolves anything, so
   loading a definition needs no settings.
4. **Register.** The catalog exposes the definition under `kind` and `id`, with
   its content hash.

Load time: at start of the owning process, not per request.

Who loads what. One owner avoids two validators that drift:

- The Python inference service is the single validator. It loads the directory
  at startup, applies the schema and cross-field rules, publishes the catalog hash
  in its health payload, and selects providers. Selection stays there, per
  `IInferenceServiceClient`. The full catalog list is not published yet.
- The C# app does not re-validate. The generated client parses the published
  hash; no screen displays it yet. A catalog list endpoint is not built yet. If
  the service is not reachable, it shows that the catalog is unavailable instead
  of reading the files itself.

The hash is an addition to an existing health response, not a new endpoint.
The generated C# client parses it; no screen displays it yet.

### Provider registration

Each enabled `kind: inference` definition registers one provider at startup:

- the definition's `id` is the provider id;
- its `adapter` selects the registry entry, which holds the loader metadata and
  the factory. A new definition that names a registered adapter needs no Python
  change;
- its `endpoint.default` and `name` supply the default address and display
  name. Locality follows the effective endpoint; an in-process definition with
  no endpoint defaults to `local`;
- the runtime resolves the credential from the managed vault first, then the
  deprecated environment fallback `INFERENCE_INTEGRATIONS_<ID>__API_KEY`, where
  the id is upper-cased and its hyphens become underscores. Two underscores
  separate the id from the field, so the ids `a` and `a-b` cannot share a prefix.
  Endpoint, display name, enablement and tuning come from the definition or the
  runtime configuration; locality follows the endpoint. An unknown id, or any
  other field under the prefix, is a startup error.

A shipped definition that names a legacy settings group (`legacySettings:
openai`) keeps that group, so existing deployments and adapter tuning behave as
before. The group supplies its enablement flag and tuning in the runtime
document; its address and display name apply only when the operator set them,
because the definition is the default owner of those facts. Locality follows
the effective endpoint. An
override definition may not name one, and an unknown name is a startup error
naming the definition and the field.
An in-process definition rejects `__API_KEY`, because it has no key. Enablement
is managed: the runtime document's `providers` map (definition id to bool) is
edited through `/v1/admin/config` and wins over everything. The environment has
no enablement variable; the named settings group is the fallback, then the
definition default (off).

The runtime document also holds `integration_endpoints`: definition id to an
operator's `base_url`. It wins over the named settings group's `base_url` and
the definition's `endpoint.default`, so a local server can move to another port
without an override file.

A new `providers` entry must pass endpoint verification first. The admin API
`POST /v1/admin/integrations/{id}/verify` sends the definition's `health` route
with the adapter's credential and records a pass only for HTTP 200 with a
compatible response body, tied to that endpoint, method, route and credential
use. A pass expires after 24 hours. `PUT /v1/admin/config` refuses an enable
through either channel — a `providers` entry or a legacy group's `enabled`
flag — while no fresh matching record exists, and an endpoint or health-route
change makes the record stop matching; the next successful `PUT` clears it.
Startup never calls a provider to decide whether to start, but it checks the
stored pass: an enabled HTTP provider without a fresh, matching,
credential-bearing pass is not registered and a warning names the reason. The
service still starts so the operator can verify the connection again and
restart. A definition whose health route changed takes effect at restart and
is skipped until it passes verification again.

The catalog is the only registration path: a provider that no definition names
is never built. The shipped `openai` definition names its settings group as a
compatibility source for enablement and adapter tuning in `/v1/admin/config`.
Its address and display name apply only when the operator set them; otherwise
the definition supplies them. Locality follows the effective
endpoint. Which values a group
supplies is a small table keyed by group name, not by definition id, so no Python
module switches on an id. Removing the table is a deployment migration, not a
cleanup.

An override that replaces a shipped definition replaces its `legacySettings`
too, so it no longer reads that settings group. Set a credential with
`INFERENCE_INTEGRATIONS_<ID>__API_KEY` instead; the loader refuses a group name
in an override.

An unknown adapter fails the loader. The adapter registry binds each adapter's
loader metadata to its factory, so a known adapter with no factory cannot
exist; a build whose two sides differ fails at import. At startup a definition
whose adapter has no registered factory stops with an error that names both. A
factory that raises is logged and skipped, so one bad provider cannot stop the
service. Media definitions do not register inference providers in this step.

Registration enforces `required` as §3 states: for auth and config fields alike,
with the loopback `api_key` and a `base_url` or `api_key` the group holds as the
two exemptions. A field the adapter's settings model owns is never asked, because
the loader refuses `required` on it, for example `verify_tls` on the
OpenAI-compatible adapter. A `rest` media definition enforces a required value in one of two ways. A
missing `api_key` leaves its engine out, with an unavailable row that names the
variable. Any other required field needs a default; the loader
stops when it has none. A path placeholder reads that default. A field with a default satisfies `required`: the
value is always present, so the flag never fails.

Versioning:

- `schemaVersion` covers the file format. The loader reads supported versions
  only, and names the file that needs a newer schema.
- `schemaVersion` stayed `1` when `limits` was removed. The field was accepted
  but never applied, so no working definition relied on it. A definition that
  still carries `limits` now fails at load with the file and field named; delete
  the section. Timeouts are adapter tuning in the runtime configuration, such as
  `openai.request_timeout_seconds`.
- `schemaVersion` also stayed `1` when the capability flags `streaming`, `tools`
  and `structured_output`, and the `quirks` list, were removed. No runtime code
  read them, so no working definition relied on them. An override that still
  carries one fails at load with the file and field named; delete the field.
- `schemaVersion` is `2` after `request` and `response` replaced `returns` and
  the `rest` adapter was added. A version 1 file fails with `must be the
  integer 2`; §14 lists the migration.
- An enabled definition for the `openai-compatible` adapter must now carry the
  five tuning values in `config`: `max_tokens_field`, `json_schema_supported`,
  `degraded_on_503`, `per_model_capabilities` and `excluded_model_patterns`.
  The adapter reads them as values. An existing definition without them fails
  at startup with the definition and the missing names; add the fields under
  `config`. The shipped `openai`, `lmstudio` and `llamacpp` files are examples.
- `version` covers the integration.
- The content hash covers the file bytes. Results that depend on a provider
  record the hash, as music and sfx results record their sheet and plan hashes.
- One rule for duplicates, used by §2 too: a definition from the user override
  directory replaces the shipped definition with the same `kind`, `id` and
  `version`. Any other duplicate is an error: two shipped entries are a build
  failure, and a user entry with the same `kind` and `id` but a different
  `version` is a conflict until one is removed.

Errors name the file, the field and the rule. For example:
`integrations/inference/openai-compatible/integration.yaml: capabilities[1].streaming: unknown field`.

## 7. Security

- Definitions describe auth needs. They never hold credentials.
- A secret field value is never stored in a definition or runtime configuration.
  Registration resolves it from the managed runtime vault first, then the
  deprecated environment fallback `INFERENCE_INTEGRATIONS_<ID>__API_KEY`, or
  from the `api_key` of the settings group the definition names; the group's key
  comes only from its environment variable.
- The app shows the field name and whether it is set. It never prints the value.
- Logs, error messages and the catalog listing redact secret values. A test
  feeds a known value through each path and asserts it does not appear.
- `auth.schemes` is a closed list: `none`, `bearer`, `api-key-header`, `oauth2`.
  A definition cannot invent a scheme.
- The loader rejects a non-HTTPS endpoint unless the definition sets
  `endpoint.local: true` and the host is literal loopback.
- A definition cannot name a file path, a command or a module to load.

## 8. Worked examples

Both examples use only fields declared in §3, in the block style every shipped
file uses.

### Inference: OpenAI-compatible

```yaml
schemaVersion: 2
kind: inference
id: openai-compatible
name: OpenAI-compatible API
description: One chat contract for providers that implement the OpenAI API.
version: "1.0"

adapter: openai-compatible
protocol: sse

endpoint:
  default: https://api.openai.com/v1
  configurable: true

auth:
  schemes: [bearer]
  fields:
    - name: api_key
      secret: true
      required: true
    - name: base_url
      secret: false
      default: https://api.openai.com/v1

config:
  - name: max_tokens_field
    default: max_completion_tokens
  - name: json_schema_supported
    default: true
  - name: degraded_on_503
    default: false
  - name: per_model_capabilities
    default: false
  - name: excluded_model_patterns
    default: []

capabilities:
  - id: chat
    method: POST
    path: chat/completions
  - id: list_models
    method: GET
    path: models
  - id: health
    method: GET
    path: models

unsupported:
  - feature: video_generation
    reason: The chat contract has no video request.
```

The C# client does not change. The `openai-compatible` adapter implements this
definition. The shipped `openai` definition uses the same adapter with its own
id and unsupported list.

### Media: image generation over REST

```yaml
schemaVersion: 2
kind: media
id: openai-images
name: OpenAI image generation
description: Image generation over the OpenAI images API.
version: "1.0"

adapter: rest
protocol: rest

endpoint:
  default: https://api.openai.com/v1

auth:
  schemes: [bearer]
  fields:
    - name: api_key
      secret: true
      required: true

config:
  - name: size
    default: 1024x1024
  - name: quality
    default: high

capabilities:
  - id: generate
    method: POST
    path: images/generations
    request: openai-image
    response:
      kind: image
      result: "data[*].b64_json"
      encoding: base64
      media_type: image/png

media:
  modality: image
  model: gpt-image-1
  licence: Proprietary, OpenAI terms
  execution: hosted
  capabilities: [image, hosted, network]
```

This is the case the acceptance criteria ask for: a non-inference integration
that fits the same catalog. `request` names one closed body builder. `response`
names the result path and how to read it. `kind` picks the result builder in the
media adapter's factory. The media service stays one service for every
modality.

`media.model` is the only model fact. It fills the request body and the
provenance record. The loader refuses a second model under `config`.

Media has no runtime endpoint override, so the loader refuses
`endpoint.configurable: true` on a `rest` definition. Copy the definition to
change the endpoint.

Provenance records the request, including `seed`, width and height. A builder
sends only the fields its provider accepts, so a record can name a field the
wire body omits.

The built-in engines use the `built-in-media` adapter. Their pipeline stays in
`inference.media`; the definition supplies everything the capability report and
the provenance record state:

```yaml
schemaVersion: 2
kind: media
id: kokoro
name: Kokoro speech
description: Kokoro-82M rendered locally, then normalized and returned as WAV.
version: "1.0.0"

adapter: built-in-media
protocol: none

auth:
  schemes: [none]

capabilities:
  - id: generate

media:
  modality: speech
  model: kokoro-82m
  licence: Apache-2.0
  attribution: Kokoro-82M (hexgrad), Apache License 2.0
  execution: local
  capabilities: [speech, offline, cpu]
```

An engine class owns its pipeline and its id. The name, model, licence,
attribution, execution, modality and extra capabilities come from the
definition, using the merged catalog the service loaded, so an override is used.
An engine whose id has no definition is reported as unavailable with that id
named, and an optional engine with no definition cannot join the catalog. A
malformed shipped file stops startup when the catalog loads, before any engine
exists. A definition may describe an engine this build does not ship; nothing
registers it, and it does not appear in the capability report.

### Evidence outside inference: the Samsung SmartTV files

The SmartTV files are not catalog entries. They are evidence that the shape
holds for devices, and they show what StoryForge should keep and reject:

| SmartTV field | StoryForge decision |
| --- | --- |
| `match` (manufacturers, device types) | Not in v1. It serves discovery, which StoryForge does not do. |
| `priority` | Keep the idea for adapter precedence; the field is not in v1. |
| `key_mappings` | Keep as data if media control arrives. A table beats a switch. |
| `is_capability_param` | Keep: it separates user values from fixed defaults. |
| `authentication.steps` (connect, wait, listen) | Reject. Move to an adapter. |

Each file is data plus a generic service, which is the whole point: REST
`launch_app` on `applications/{app_id}`, WebSocket `send_key` with a JSON
template and key map, SOAP `SetVolume` with `DesiredVolume` returning
`CurrentVolume`.

## 9. Where definitions are not enough

Declarative definitions stop at these points. Each one needs code:

- **Multi-step handshakes.** OAuth2 and WebSocket token capture use ordered
  steps with waits and event matching. Keep that in adapters.
- **Streaming text formats.** SSE event shapes differ. A definition can name the
  adapter; it must not describe a parser grammar.
- **Binary media handling.** Uploads, polling jobs and asset downloads are code.
- **Provider quirks.** Tool-call dialects, error bodies and empty-content rules
  need code. Handle them in the adapter; a definition cannot name a quirk, and
  the loader refuses the field. Do not grow the YAML, and do not add a second
  adapter for one difference: a wire fact that a setting can express (a field
  name, a status meaning, a per-model pattern) is a setting, not an adapter.
- **Discovery.** SSDP, mDNS, device matching and fuzzy app-name lookup are code.
- **Cost, rate and timeout rules.** Keep them in code until a second provider
  shows the same shape twice. Adapter tuning such as
  `openai.request_timeout_seconds` stays in the runtime configuration, not in
  the definition.

The rule: if a field would need an expression, a loop or a branch, it is code,
not YAML.

## 10. Acceptance mapping

| #263 criterion | Where |
| --- | --- |
| 1. Directory structure | §2 |
| 2. YAML and Markdown duties | §3 |
| 3. Definitions, adapters, provider code | §4 |
| 4. Protocol adapters and separate contracts | §5 |
| 5. Validation, versioning, loading | §6 |
| 6. Authentication and secrets | §7 |
| 7. One inference and one non-inference example | §8 |
| 8. Limits of declarative definitions | §9 |

## 11. First implementation step (follow-up issue)

1. Add `schemas/integration.schema.json` and one loader with tests. No adapters.
2. Convert the current inference engine list into definitions that describe what
   the code already does. Change no behaviour.
3. Add the README/YAML agreement check to CI.
4. Add one adapter for one hosted provider, and only then decide about a second.

This keeps the first change small and proves the schema against real providers.

## 12. Questions the first providers settled

§3 left five questions open. Two have a real case in the shipped adapters:
models are discovered, not listed in a definition (§12.2), and failures are
mapped and surfaced (§12.3). Three are decisions that the schema and the
current code force now, before a second case exists. Each entry names the case
and the decision, plus an assumption or a reopen condition where one exists. A
later provider can reopen any decision with a case that breaks it.

### 12.1 Capability advertisement

Observation. The definition used to declare `streaming`, `tools` and
`structured_output` for a capability. Nothing read those flags: the adapter
advertises what its own contract can send, gated by settings and by model data.
The flags were removed; a definition names a capability id and, where the
adapter needs one, its route.

Decision. The adapter is the only owner of capability advertisement. A
definition cannot claim a feature the adapter does not support, because it
cannot name the flag at all. Model-level differences are model data, not
definition data; §12.2 covers them.

Assumption. A model that rejects a declared feature returns its own error, and
the caller sees it. The service does not retry with the feature removed.

Reopen when. One model's support changes at run time for the same provider and
model id, for example by plan or region, so the adapter's static claim cannot
describe it.

### 12.2 Models and model metadata

Case. `openai` discovers models from `GET /models`. The definition does not
list a model. The OpenAI list contains non-chat entries. The shipped definition
hides them with `excluded_model_patterns`, a `config` default; an operator who
sets the group value replaces that list.

Decision. A definition never enumerates models. It names the discovery
capability (`list_models`), and the adapter turns the provider list into
`ModelInfo`. A `config` default is adapter input and not a catalog entry. Each adapter maps only the fields it
understands: the OpenAI-compatible adapter maps id, family, display name, context
window and max output tokens when present; Anthropic maps id and display name
from its model list. All keep unread fields in `ModelInfo.metadata.raw`. The non-chat denylist is a `config` default in the
shipped definition; an operator who sets the group value replaces it.

Consequence. The catalog and its hash do not change when a provider adds or
removes a model. The registry serves cached models until its TTL ends, and a
failed refresh keeps the previous set. A stale model list is normal operation,
not a catalog error.

Reopen when. A second provider exposes the same richer metadata (price,
modality, limits) and a caller must choose a model before a list request.

### 12.3 Failure behaviour

Case. `openai-compatible` maps 401 and 403 to an authentication error, 429 to
a resource error, 400 `context_length_exceeded` to a context error, other 4xx
to an invalid request, 503 and 504 to unavailable and timeout, and the rest to
an execution error. An in-stream `error` frame, a refusal and a malformed SSE
frame each raise. A generation is never retried.

Decision.

- The service retries no generation. A retry can repeat cost and side effects,
  and the caller can decide. Discovery and health probes may be repeated
  because they have no side effect; no retry exists today.
- A provider error keeps its class and bounded message. The adapter does not
  downgrade it to an empty success.
- Closing the consumer must close the provider stream. The service releases
  the admission slot in `finally`, and a test covers that release. No test yet
  proves that a hosted HTTP stream closes, so treat that half as a rule, not as
  verified behaviour.
- A stream that ends without a finish reason ends with `finish_reason: null` in
  the `done` event. The caller must treat that as incomplete, not as `stop`.
- A refusal is a real answer and is surfaced as an error, because the shared
  contract has no refusal field.

### 12.4 Response validation against `response`

Case. `response` appears only in `rest` media definitions. The shipped
`openai-images` definition names `data[*].b64_json`. The inference adapters
validate the fields they read (`choices`, `message`, tool calls, usage) and fail
on a shape they cannot map.

Decision. `response` names the result path and how to read it. It is a closed
mapping, not a JSON Schema, and it does not make the adapter validate every
field the provider sends. The loader checks the path grammar, the kind, the
encoding and the media type. The adapter validates the value it reads and fails
on a shape it cannot map. An unreadable required value is an error; an extra
field is not.

Reopen when. A provider returns the same asset in an envelope the one path
cannot reach, so the mapping needs a second path or a new result kind.

### 12.5 One provider, more than one protocol or API version

Case. OpenAI serves both `chat/completions` and a newer responses API. We carry
only the chat contract, in one definition with `protocol: sse`. No provider yet
forces two protocols in one entry, so this is a decision, not a tested case.

Decision. One definition is one adapter, one protocol and one integration
version. A second API from the same vendor is a second definition with its own
`id` (for example `openai-responses`), its own capabilities and its own
version. The user override directory can replace one without the other. The
catalog does not gain a `protocols` list or a `protocol` union.

Reopen when. The app must show one provider row that spans two APIs, or an
operator must configure credentials once for both.

## 13. Runtime configuration references

A definition describes an integration, not a machine. A value that differs
between deployments - a host, a timeout, a device - may be a reference instead
of a literal, so one shipped definition works on every machine without an
environment-specific copy.

### 13.1 Syntax

Two forms exist and no third:

| Reference | Reads |
|---|---|
| `${NAME}` | the environment variable `NAME`, when it is a credential |
| `${settings.dotted.path}` | one scalar runtime setting |

A reference may be the whole value or part of it:

```yaml
endpoint:
  default: "${settings.openai.base_url}"
config:
  - {name: request_timeout_seconds, default: "${settings.openai.request_timeout_seconds}"}
```

A `$` that does not start `${` is literal text. There is no default, no
escaping, no arithmetic and no nesting; `$${NAME}` is not a reference to a
literal. That is deliberate: a definition is data, and the first expression
language turns it into a program.

A `${NAME}` reference must name an API key or token; any other environment
reference is refused at load. The scheme stays literal, or the whole address is
one reference: `${SCHEME}://${HOST}/v1` is refused at load, because a referenced
scheme cannot be checked before it has a value and an address must not quietly
become plain `http`.

### 13.2 Where a reference may appear

- `endpoint.default`;
- a `config[].default`;
- a non-secret `auth.fields[].default`.

A capability `path` may not hold one. Its `{name}` placeholders are filled per
request from request fields, and a deployment value there would be a different
mechanism with a different lifetime.

A secret auth field may not carry any default, reference or literal; the
loader already refuses one. A reference may not name a secret setting either,
so `settings.openai.api_key` is refused: a resolved value is never a secret.
Secrets resolve from the runtime managed vault first, then the deprecated
`INFERENCE_INTEGRATIONS_<ID>__API_KEY` environment fallback or the definition's
named settings group.

### 13.3 Precedence

For one declared value on a registered inference definition, the sources are:

1. an explicit operator value in the named settings group in `/v1/admin/config`;
2. the field's declared `default`, with every reference in it resolved;
3. the settings model's own default.

For `endpoint.default`, the named settings group's `base_url` overrides the
definition as §6 says. A stored null counts as unset, so the definition applies.

A literal default and a reference are not mixed: a field has one default, and
that default either names its source or is the value. Both a literal and a
referenced value are applied over the adapter's settings group, unless the
operator set that field explicitly; a stored null counts as unset. An operator's
setting therefore always wins over a definition's own opinion. A group-less
definition takes its tuning from the definition and its adapter's settings
model; the `openai` section does not tune it. A group that a definition names
(`openai`) is the source for adapter tuning, and a reference fills a name only
where the definition already declares it.

### 13.4 Failure

A declared reference that has no value stops startup. The error names the
definition, the field and the reference, and never repeats a value:

```
Integration 'engine' cannot resolve '${settings.openai.base_url}' in endpoint.default:
setting 'openai.base_url' is not set
```

The same applies to a setting path that does not exist, a setting that is unset
or is not a single value, and a resolved endpoint that is not a usable absolute
`https` address (or `http` on a literal loopback with `endpoint.local: true`).

A value that resolves but that the adapter rejects is also a startup error, not
a skipped provider: `{name: verify_tls, default: "${TLS_API_KEY}"}` with
`TLS_API_KEY=maybe` stops startup and names `verify_tls`, instead of failing
inside the provider factory where the failure would only be logged.

### 13.5 Boundaries of this first slice

- A reference yields one value. A list-valued setting, such as
  `openai.tool_capable_models`, cannot be referenced; it takes a literal list
  default instead. A reference to one is refused at startup, not ignored.
- Every reference must have an effect. A name the adapter has no scalar setting
  for - a list, or a misspelling - is a startup error, because a value that
  resolves and changes nothing is the hardest mistake to notice.
- Resolution happens at startup, with the settings the process already loaded
  from the stored runtime document. A later `PUT /v1/admin/config` needs a
  restart, which the admin response already reports.
- Nothing writes a resolved value anywhere: not the definition file, not the
  settings store, not a health payload. The definition on disk keeps its
  references, and its content hash is unaffected by what they resolved to.

## 14. Schema version 2

Version 2 changes the capability and auth shape. The loader reads version 2
only; a version 1 file fails with `must be the integer 2`.

- `returns` is removed. A `rest` capability declares `request` and `response`.
- `response.result` is one dot path, with an optional `[n]` or `[*]`. There is
  no other grammar.
- `auth.header` names the header for `api-key-header`.
- `rest` is a media adapter. It serves one `generate` capability, and its
  engine is built from the definition. `openai-images` is the shipped example.
- `required: true` is allowed on a `rest` media definition. A missing
  `api_key` keeps the engine out of the catalog and appears as an unavailable
  row. Any other required value needs a default; the loader stops when it has
  none.
- All shipped definitions use block style: one field per line, blank lines
  between sections, quoted `version`, and long prose folded.
- The chat adapters gain no field. Their definitions change only in version and
  style.
- Definitions may declare `publicConfig` fields for non-secret connection
  metadata. This is additive and does not change the version 2 wire schema.

Why `result` and not `from`: `from` is a Python keyword, and the schema exporter
publishes `model_json_schema()` without aliases, so the editor schema would show
`from_` instead of the field an author writes.
