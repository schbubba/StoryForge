# OpenAI

Hosted adapter for the OpenAI chat-completions API.

The endpoint defaults to `https://api.openai.com/v1` and is configurable. This
is a remote, metered provider, so the adapter is off until an operator enables
it and sets a key. The key is never written in this definition or runtime
configuration. Manage it in the managed vault (Settings → Providers or
`PUT /v1/admin/integrations/openai/credential`), which wins over the
environment. `INFERENCE_OPENAI_API_KEY` is a deprecated environment fallback;
after moving the key, verify it and unset the old variable. The service never
copies environment values into the vault.

## Enable

Test the endpoint, then enable the provider. A new enable, and a move of an
enabled provider's endpoint, is refused until a test of the endpoint that would
take effect passes:

```bash
curl -s -X POST http://127.0.0.1:8080/v1/admin/integrations/openai/verify
```

```json
{"providers": {"openai": true}}
```

Send that to `PUT /v1/admin/config` and restart. The `openai.enabled` flag in
that document is gated the same way.

## What it supports

- Chat completions over `POST /chat/completions`.
- Streaming responses as server-sent events.
- Model listing over `GET /models`.
- Tool calls, in non-streaming requests.
- Structured output: `json_object` and `json_schema`. The shared contract
  carries the schema object; the adapter supplies the name OpenAI requires.
- Stop sequences, seed, token penalties and token log probabilities.

Capabilities: `chat` (streaming, tools, structured output), `list_models`, `health`.

## What it does not support

- `developer_role`. The shared contract has no developer role; use the system
  role.
- `streaming_tool_calls`. The service refuses a stream that carries tools; tool
  calls work in a non-streaming request.
- `reasoning`. The chat API returns no reasoning text, so a request that asks
  for it is rejected.
- `top_k`. It is not an OpenAI parameter; the request is rejected locally.
- `message_names`. Message names are not verified for this contract; the
  request is rejected.
- `model_loading`. The hosted provider owns its models; this service cannot
  load or unload one.

A model can reject a feature the adapter advertises, for example a token limit
or a temperature on a reasoning model. The provider's error is surfaced with
its status and message. It is never silently dropped.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | yes | yes | Bearer token for the hosted API. |
| `max_tokens_field` | no | no | Request field for the output token cap: `max_completion_tokens`. |
| `json_schema_supported` | no | no | Verify `json_schema` responses. Default: true. |
| `degraded_on_503` | no | no | Treat a 503 from the health route as degraded. Default: false. |
| `per_model_capabilities` | no | no | Gate optional features by model pattern. Default: false. |
| `excluded_model_patterns` | no | no | `fnmatch` patterns hidden from the model list. |

`api_key` is the only secret. Manage it in the managed vault; the
`INFERENCE_OPENAI_API_KEY` environment fallback is deprecated. The key is never
stored in runtime configuration or this definition. `/v1/admin/config` never
returns a key; integration status reports `api_key_set` and `api_key_source`,
and a legacy configured key field is shown as a placeholder.

## Capabilities and limits

| Capability | Streaming | Meaning |
| --- | --- | --- |
| `chat` | yes | One chat completion. Tools and structured output are not streamed. |
| `list_models` | no | The models the hosted account can use. |
| `health` | no | The health probe: the same route as the model list. |

The token limit is sent as `max_completion_tokens`, the current OpenAI chat
field. A request stops after 300 s (`openai.request_timeout_seconds` in
`/v1/admin/config`).
Model listing and the health probe use a shorter timeout, so neither inherits
the inference timeout.
Non-chat entries in the account's model list are hidden by default, so the
service does not offer an entry its exclusion patterns match as a chat model.

## Behaviour and errors

- The server is remote. This service does not load or unload its models.
- Concurrent requests are bounded by configuration, not by one engine slot.
- A model refusal is surfaced as an error, not as an empty completion.
- Unadvertised capabilities are rejected, never ignored.
- An error inside a stream ends the stream with an error. The service does not
  report a truncated stream as success.
- Model listing is the health probe: a rejected key and a rate limit each keep
  their own health state.
- Streaming tool calls are not supported by this service yet, so a stream that
  carries tools is rejected before it starts.

## Example

```bash
# List the models this account can use.
curl -s http://127.0.0.1:8080/v1/providers/openai/models

# Inspect the provider descriptor and its health.
curl -s http://127.0.0.1:8080/v1/providers/openai
```
