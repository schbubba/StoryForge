# LM Studio

Local OpenAI-compatible server, usually at `http://127.0.0.1:1234/v1`.

LM Studio is a desktop app that serves the models you load. It needs no account
and no API key. This definition uses the `openai-compatible` adapter, so it runs
with no provider-specific Python code.

The endpoint defaults to `http://127.0.0.1:1234/v1` and is configurable. The
definition is local, so plain `http` is allowed.

## What it supports

- Chat completions over `POST /chat/completions`.
- Streaming responses as server-sent events.
- Model listing over `GET /models`.
- Tool calls, in non-streaming requests.
- Structured output: `json_object` and `json_schema`.
- Stop sequences, seed, token penalties and token log probabilities, when the
  loaded model honours them.

Capabilities: `chat` (streaming, tools, structured output), `list_models`, `health`.

## What it does not support

- `developer_role`. The shared contract has no developer role; use the system
  role.
- `streaming_tool_calls`. The service refuses a stream that carries tools; tool
  calls work in a non-streaming request.
- `reasoning`. LM Studio can return reasoning text, but this adapter does not
  map it. A request that asks for reasoning is rejected.
- `top_k`. It is not an OpenAI chat parameter; the request is rejected locally.
- `message_names`. Message names are not verified for this contract; the
  request is rejected.
- `model_loading`. LM Studio owns its models; load one in the app. This service
  cannot load or unload it.

A model can reject a feature the adapter advertises. The provider's error is
surfaced with its status and message; it is never silently dropped.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `max_tokens_field` | no | no | Request field for the output token cap: `max_completion_tokens`. |
| `json_schema_supported` | no | no | Verify `json_schema` responses. Default: true. |
| `degraded_on_503` | no | no | Treat a 503 from the health route as degraded. Default: false. |
| `per_model_capabilities` | no | no | Gate optional features by model pattern. Default: false. |
| `excluded_model_patterns` | no | no | `fnmatch` patterns hidden from the model list. |

The definition declares no secret or required settings. It supplies the wire
defaults above. A group-less definition reads `INFERENCE_OPENAI_*` as its
operator channel, so set a value there to replace a definition default. The
admin `openai` section is scoped to the OpenAI definition and does not tune this
one. Enable the provider in the managed configuration:

```json
{"providers": {"lmstudio": true}}
```

Send that to `PUT /v1/admin/config` and restart. The deprecated
`INFERENCE_INTEGRATIONS_LMSTUDIO__ENABLED=true` variable still works for one
release and logs a warning.

The endpoint and locality come from the definition, so no other value is
needed. Set `INFERENCE_INTEGRATIONS_LMSTUDIO__BASE_URL` only if the server
listens elsewhere. A reverse proxy that adds a bearer token can use
`INFERENCE_INTEGRATIONS_LMSTUDIO__API_KEY`; the server itself needs none.

## Capabilities and limits

| Capability | Streaming | Meaning |
| --- | --- | --- |
| `chat` | yes | One chat completion. Tools and structured output are not streamed. |
| `list_models` | no | The models the LM Studio server currently serves. |
| `health` | no | The health probe: the same route as the model list. |

A request stops after 300 s (`INFERENCE_OPENAI_REQUEST_TIMEOUT_SECONDS`). Model
listing and the health probe use shorter timeouts. A value set in
`INFERENCE_OPENAI_*` replaces the definition's tuning. Concurrent requests to this
server are bounded by configuration, not by one engine slot.

## Behaviour and errors

- LM Studio must be running. Health probes the model list. A server that
  answers is healthy even when no model is loaded, but this service advertises
  no chat capability until one appears, so load a model in the app first.
- The model list is whatever LM Studio reports. Set
  `INFERENCE_OPENAI_EXCLUDED_MODEL_PATTERNS` to hide entries that are not chat
  models.
- The provider id is `lmstudio`. The adapter's health and error text says
  "OpenAI" because it speaks the OpenAI chat contract; this is adapter-level
  text, not a different provider.
- This service does not load or unload models. A model is available only after
  it is loaded in LM Studio.
- Unadvertised capabilities are rejected, never ignored. An error inside a
  stream ends the stream with an error.

## Example

```bash
# Inspect the provider descriptor and its health.
curl -s http://127.0.0.1:8080/v1/providers/lmstudio

# List the models the server currently serves.
curl -s http://127.0.0.1:8080/v1/providers/lmstudio/models

# Run one chat completion. The model id comes from the list above.
curl -s http://127.0.0.1:8080/v1/inference \
  -H 'Content-Type: application/json' \
  -d '{"model":"lmstudio:<model_id>","messages":[{"role":"user","content":"Hello"}]}'
```
