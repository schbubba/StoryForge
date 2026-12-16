# Colibri

The external Colibri (`coli serve`) inference engine, over the shared
OpenAI-compatible HTTP adapter. Colibri has no adapter of its own; its engine
facts live in the `colibri` section of `/v1/admin/config`.

An older out-of-repo definition that says `adapter: colibri` now stops the load
with `unknown adapter 'colibri'`; change it to `adapter: openai-compatible` and
keep its routes.

The endpoint defaults to `http://127.0.0.1:8000` and is configurable. It is the
server root: the routes below carry `v1` themselves, so an endpoint that ends in
`/v1` is refused at startup with the definition named. Because the default is
local, this definition allows `http`; a remote deployment must override it with
an `https` URL.

## Enable

Test the endpoint, then enable the provider. A new enable, and a move of an
enabled provider's endpoint, is refused until a test of the endpoint that would
take effect passes:

```bash
curl -s -X POST http://127.0.0.1:8080/v1/admin/integrations/colibri/verify
```

```json
{"providers": {"colibri": true}}
```

Send that to `PUT /v1/admin/config` and restart. The `colibri.enabled` flag in
that document is gated the same way.

## What it supports

- Chat completions over `POST /v1/chat/completions`.
- Streaming responses as server-sent events.
- Model listing over `GET /v1/models`.
- Optional, per model: `tool_calling`, `structured_output`, `stop_sequences`,
  `message_names`, `reasoning` and `logprobs`.

Capabilities: `chat` (streaming; tools and JSON object output depend on the model), `list_models`, `health`.

## What it does not support

- `model_loading`. Colibri owns its model process; start `coli serve` with the
  model you want. The service cannot load or unload it.
- `json_schema`. Only `json_object` is verified; a schema request is rejected.
- `seed`, `top_k` and `penalties`. Colibri does not honour them, so the service
  rejects them locally instead of dropping them.

The shared adapter supports tool calls and structured output. A given model has
one only when it is enabled by configuration; a request for a feature the model
does not advertise is rejected.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | no | yes | Bearer token, when the server requires one. |
| `verify_tls` | no | no | Verify the server certificate. Default: true. |
| `tool_capable_models` | no | no | Model patterns that may use tool calling. |
| `structured_output_capable_models` | no | no | Model patterns that may use `json_object` output. |
| `stop_sequence_capable_models` | no | no | Model patterns that apply stop sequences. |
| `message_name_capable_models` | no | no | Model patterns that accept named messages. |
| `reasoning_capable_models` | no | no | Model patterns that return reasoning content. |
| `logprob_capable_models` | no | no | Model patterns that return token log probabilities. |
| `max_tokens_field` | no | no | Request field for the output token cap: `max_tokens`. |
| `json_schema_supported` | no | no | Verify `json_schema` responses. Default: false. |
| `degraded_on_503` | no | no | Treat a 503 from the health route as degraded. Default: true. |
| `per_model_capabilities` | no | no | Gate optional features by model pattern. Default: true. |
| `excluded_model_patterns` | no | no | `fnmatch` patterns hidden from the model list. Default: none. |

`api_key` is the only secret. Manage it in the managed vault (Settings →
Providers or `PUT /v1/admin/integrations/colibri/credential`); a managed key
wins over the environment. `INFERENCE_COLIBRI_API_KEY` is a deprecated
environment fallback; after moving the key, verify it and unset the old
variable. The service never copies environment values into the vault and never
stores a key in runtime configuration or this definition. `/v1/admin/config`
never returns a key; integration status reports `api_key_set` and
`api_key_source`, and a legacy configured key field is shown as a placeholder.

## Capabilities and limits

| Capability | Streaming | Meaning |
| --- | --- | --- |
| `chat` | yes | One chat completion. Tools and structured output depend on the model. |
| `list_models` | no | The models the Colibri server currently serves. |
| `health` | no | The engine's own health route, where a restart reports 503. |

A request stops after 300 s (`colibri.request_timeout_seconds` in
`/v1/admin/config`).
Health checks stop after 2 s and
model discovery after 5 s, so neither inherits the inference timeout.

## Behaviour and errors

- The server is external. The definition names the documented paths; the
  adapter owns the wire format.
- Unadvertised capabilities are rejected, never ignored.
- An error inside a stream ends the stream with an error. The service does not
  report a truncated stream as success.
- A saturated admission queue (429) and an engine that is restarting (503)
  each keep their own error.

## Example

```bash
# Inspect the provider descriptor and its health.
curl -s http://127.0.0.1:8080/v1/providers/colibri

# List the models this Colibri server serves.
curl -s http://127.0.0.1:8080/v1/providers/colibri/models
```
