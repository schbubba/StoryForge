# Declarative integration catalog

Status: design proposal for issue #263. Nothing is implemented.

Source of the pattern: the StrangeWave Conductor application
(`schbubba/strangewave-conductor`). That application already runs device
integrations from YAML definitions. This document records what it does, then
adapts it to StoryForge.

Scope of this issue: this document only. It adds no adapter, no loader, no
plugin system and no migrated provider. A follow-up issue implements the first
step in §11.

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
    openai-compatible/
      integration.yaml
      README.md
  media/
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
  and ship inside the wheel as `inference/integrations/catalog`. The code reads
  them through `inference.integrations.shipped_catalog()`; in a source checkout
  that function resolves to the repository directory.
- A user override directory (`%APPDATA%\StoryForge\integrations` on Windows,
  `~/.config/storyforge/integrations` elsewhere) is read after the shipped
  directory. An override replaces a definition with the same `kind`, `id` and
  `version`. A different `version` is a separate entry and is reported as a
  conflict until one is removed.
- The loader never writes to either directory.

## 3. One schema: YAML and Markdown

### YAML

The YAML file is the machine-readable record. The schema declares these fields
and no others. Unknown fields are errors.

Top level:

| Field | Required | Meaning |
| --- | --- | --- |
| `schemaVersion` | yes | Format version. This design defines `1`. |
| `kind` | yes | `inference` or `media`. |
| `id` | yes | Stable, path-safe, unique within `kind`. |
| `name` | yes | Human name. |
| `description` | yes | One sentence. |
| `version` | yes | Integration version, quoted string. |
| `adapter` | yes | Registered adapter id. The loader fails on an unknown id. |
| `quirks` | no | List of registered quirk ids layered on the adapter. |
| `protocol` | yes | `rest`, `sse` or `none`. |
| `endpoint` | unless `protocol: none` | `default` (string), `configurable` (bool), optional `local` (bool). An in-process engine declares none. |
| `auth` | yes | `schemes` (closed list) and `fields`. |
| `capabilities` | yes | List of capability objects. |
| `config` | no | Extra configuration fields. |
| `limits` | no | Object: optional `timeoutSeconds`, `maxPayloadBytes`, `requestsPerMinute`. |
| `unsupported` | no | List of `{feature, reason}` objects. |

Capability object:

| Field | Required | Meaning |
| --- | --- | --- |
| `id` | yes | Stable name used by callers. |
| `streaming` | no | The capability can stream. |
| `tools` | no | The capability accepts tool definitions. |
| `structured_output` | no | The capability accepts a response schema. |
| `method` | no | HTTP method, for protocol adapters that send a request. |
| `path` | no | Path under the endpoint, same case as `method`. |
| `returns` | no | Provider fields the adapter maps into the contract. |

Auth field: `name`, `secret` (bool), `required` (bool), and optional `default`.
A single value form is `{name: api_key, secret: true, required: true}`.

`config` field: `name`, `required` (bool), and optional `default`. No `secret`
key; a secret belongs under `auth.fields`.

Terms, used only this way:

- **Configuration field**: a value the user sets at runtime. It is declared, and
  it has a name.
- **Secret reference**: the value of an `auth.fields` entry whose `secret` is
  true. It is never stored in the definition. It is either `env:NAME` or a key
  name in the runtime configuration store.

Substitution rules:

- `{field}` inserts a declared configuration or auth field value.
- `{field}` with an undeclared name is a validation error.
- There are no other substitutions. No expressions, no loops, no defaults
  computed at run time.

### Markdown

The README is the human record. It must cover:

- what the integration supports, and what it does not;
- required settings and which ones are secret;
- the capabilities it exposes and their limits;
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
code. A new protocol needs one adapter. A provider with a real quirk names a
registered quirk next to the adapter, for example `adapter: openai-compatible`
with `quirks: [anthropic-tool-blocks]`; the quirk handler is code, and the
loader fails on an unknown quirk id. It does not accept a whole second adapter
for one difference, which would duplicate the adapter. There is no "best
effort" fallback, because a silent fallback hides lost data.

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

The Python service has two local engine adapters (`airllm`, `colibri`). It has
no hosted inference adapter. The first adapter in §11 would add one.

### Media

Media generation has its own contract: one `MediaRequest` and one
`MediaResponse`, with `status: succeeded | failed` and the assets plus
provenance in the response. It is synchronous today. This design does not
change that.

A provider with a queued job API is adapter work: the adapter polls and returns
one response. Do not add a job model to the contract until two providers need
it.

Do not shape media as chat. A provider that makes images and audio gets one
media definition with two capabilities, not two inference definitions.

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
3. **Resolve.** The loader joins the definition with runtime configuration
   (endpoint overrides, secret references). It does not read secret values.
4. **Register.** The catalog exposes the definition under `kind` and `id`, with
   its content hash.

Load time: at start of the owning process, not per request.

Who loads what. One owner avoids two validators that drift:

- The Python inference service is the single validator. It reads the directory,
  applies the schema and cross-field rules, publishes the resulting catalog and
  the catalog hash in its health payload, and selects providers. Selection stays
  there, per `IInferenceServiceClient`.
- The C# app does not re-validate. It reads the published catalog list and the
  hash for display. If the service is not reachable, it shows that the catalog
  is unavailable instead of reading the files itself.

The hash report is an addition to an existing health response, not a new
endpoint. The C# client ignores it until it wants it.

Versioning:

- `schemaVersion` covers the file format. The loader reads supported versions
  only, and names the file that needs a newer schema.
- `version` covers the integration.
- The content hash covers the file bytes. Results that depend on a provider
  record the hash, as music and sfx results record their sheet and plan hashes.
- One rule for duplicates, used by §2 too: a definition from the user override
  directory replaces the shipped definition with the same `kind`, `id` and
  `version`. Any other duplicate is an error: two shipped entries are a build
  failure, and a user entry with the same `kind` and `id` but a different
  `version` is a conflict until one is removed.

Errors name the file, the field and the rule. For example:
`integrations/inference/openai-compatible/integration.yaml: capabilities[1].tool_calls: unknown field (did you mean 'tools'?)`.

## 7. Security

- Definitions describe auth needs. They never hold credentials.
- A secret field value is a secret reference: `env:NAME` or a key name in the
  runtime configuration store. The loader resolves it only at call time.
- The app shows the field name and whether it is set. It never prints the value.
- Logs, error messages and the catalog listing redact secret values. A test
  feeds a known value through each path and asserts it does not appear.
- `auth.schemes` is a closed list: `none`, `bearer`, `api-key-header`, `oauth2`.
  A definition cannot invent a scheme.
- The loader rejects a non-HTTPS endpoint unless the definition sets
  `endpoint.local: true`.
- A definition cannot name a file path, a command or a module to load.

## 8. Worked examples

Both examples use only fields declared in §3.

### Inference: OpenAI-compatible

```yaml
schemaVersion: 1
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
    - {name: api_key, secret: true, required: true}
    - {name: base_url, secret: false, required: false, default: https://api.openai.com/v1}
capabilities:
  - {id: chat, streaming: true, tools: true, structured_output: true}
  - {id: list_models}
limits:
  timeoutSeconds: 120
unsupported:
  - feature: video_generation
    reason: The chat contract has no video request.
```

The C# client does not change. The Python side needs one new adapter for this
definition; §11 places it after the schema and the catalog exist.

### Media: image generation over REST

```yaml
schemaVersion: 1
kind: media
id: openai-images
name: OpenAI image generation
description: Image generation over the images API.
version: "1.0"
adapter: media-rest
protocol: rest
endpoint:
  default: https://api.openai.com/v1
  configurable: true
auth:
  schemes: [bearer]
  fields:
    - {name: api_key, secret: true, required: true}
config:
  - {name: model, required: false, default: gpt-image-1}
capabilities:
  - id: generate_image
    method: POST
    path: images/generations
    returns: [data]
limits:
  timeoutSeconds: 300
```

This is the case the acceptance criteria ask for: a non-inference integration
that fits the same catalog. `returns: [data]` names the provider field; the
adapter maps it into the media contract's assets. The `media-rest` adapter
would be new code; the definition alone is not enough, and the design says so.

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
  need code. Name a registered quirk next to the adapter, as §4 says. Do not
  grow the YAML, and do not add a second adapter for one difference.
- **Discovery.** SSDP, mDNS, device matching and fuzzy app-name lookup are code.
- **Cost and rate rules.** Keep them in code until a second provider shows the
  same shape twice.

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
