# Anthropic

The hosted [Anthropic Messages API](https://docs.anthropic.com/en/api/messages), through its own adapter. It is not the OpenAI chat contract, so it does not share the OpenAI-compatible adapter: the system prompt is one top-level field, and tool traffic is content blocks.

The provider is off by default. Enable it in `/v1/admin/config` after a successful connection test (`POST /v1/admin/integrations/anthropic/verify`):

```json
{"providers": {"anthropic": true}}
```

The endpoint defaults to `https://api.anthropic.com` and can be replaced through `integration_endpoints.anthropic`. The definition is `integrations/inference/anthropic/integration.yaml`.

## Credential

Manage the key in the managed vault (Settings → Providers or
`PUT /v1/admin/integrations/anthropic/credential`); a managed key wins over the
environment. The environment variable is a deprecated fallback and is the only
value the environment supplies for this integration:

```text
INFERENCE_INTEGRATIONS_ANTHROPIC__API_KEY=sk-ant-...
```

After moving the key to the vault, verify it and unset the old variable. The
service never copies environment values into the vault.

The adapter sends it in the `x-api-key` header and adds the `anthropic-version` header. An endpoint test uses the same headers.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | yes | yes | The Anthropic API key. |

## Capabilities

| Capability | Method | Path | Meaning |
| --- | --- | --- | --- |
| `chat` | POST | `v1/messages` | One Messages API request, streamed or not. |
| `list_models` | GET | `v1/models` | The models this account can use, across every page. |
| `health` | GET | `v1/models` | The probe the connection test sends. |

Capabilities: `chat`, `list_models`, `health`

## Request mapping

- System messages become the top-level `system` field, joined in order.
- User and assistant text stays in `messages`.
- An assistant tool call becomes a `tool_use` block, and a tool message becomes a `tool_result` block in a user turn. A tool result with no text is sent as an empty string, unchanged; this adapter does not invent output.
- Tool definitions become `tools` with `input_schema`; `tool_choice` is `auto` or `any`.
- `max_tokens` is always sent: the request value, or the adapter default of 4096.
- `top_k` must be at least 1, and at most four stop sequences are allowed; a larger value is rejected locally.
- At least one non-system message is required; a system-only request is rejected locally.
- Streaming sends `stream: true` and maps `text_delta`, `message_delta` and `message_stop` into the service's stream.

## What it does not support

- `developer_role`: use the system role; the request is rejected.
- `streaming_tool_calls`: the service refuses stream and tools together.
- `structured_output`: no response-format field; the request is rejected.
- `seed`: no seed parameter; the request is rejected.
- `penalties`: no token penalties; the request is rejected.
- `logprobs`: no token log probabilities; the request is rejected.
- `reasoning`: thinking blocks are not mapped; the request is rejected.
- `message_names`: no message name field; the request is rejected.
- `model_loading`: the provider owns its models.
