# AirLLM

In-process Hugging Face inference that streams layer weights from disk.

## What it supports

- Text generation and chat.
- Streaming responses.
- Listing the configured models.
- Loading and unloading one model at a time.

Capabilities: `chat` (streaming), `list_models`, `load_model`, `unload_model`.

## What it does not support

AirLLM has no native support for `tool_calling`, `structured_output`,
`reasoning`, `logprobs`, `stop_sequences`, `penalties` or `message_names`. The
service rejects a request that asks for any of these. It does not drop them
silently.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `models` | no | no | The model catalogue. AirLLM has no registry to query. Empty by design: the service starts and reports degraded until an operator adds one. |
| `device` | no | no | Torch device string. Unset lets AirLLM choose. |
| `compression` | no | no | `4bit`, `8bit` or unset. |
| `layer_shards_path` | no | no | Directory for layer shards. |
| `hf_token` | no | yes | Hugging Face token for gated checkpoints. |

`hf_token` is the only secret. It comes from the secret store. It is never
written in this definition.

## Capabilities and limits

| Capability | Streaming | Meaning |
| --- | --- | --- |
| `chat` | yes | One chat completion. |
| `list_models` | no | The configured catalogue. |
| `load_model` | no | Load one model. The engine holds one at a time. |
| `unload_model` | no | Free the resident model. |

Generation stops after 600 s. Loading and unloading stop after 900 s.
`timeoutSeconds` is 900, the longest of the three. Generation is serialised:
one request runs at a time.

## Behaviour and errors

- The engine is in-process, so this integration has no endpoint. It declares
  `protocol: none` and no endpoint.
- `chat` is declared for the integration. A model configured with
  `supports_chat: false` is listed without it, and a chat request for that
  model is rejected.
- Chat uses the tokenizer's chat template when the checkpoint ships one.
  Otherwise the prompt is a plain role transcript.
- `top_p` and `top_k` apply only when `temperature` is positive. The service
  rejects them otherwise instead of ignoring them.
- A request for a capability this engine does not advertise fails with a
  capability error and the reason. A model that is not loaded fails with a load
  error, and a model that is not in the catalogue fails with a not-found error.

## Example

```bash
# List the configured models for this engine.
curl -s http://127.0.0.1:8080/providers/airllm/models

# Load one model, then list it again: its state is now loaded.
curl -s -X POST http://127.0.0.1:8080/providers/airllm/models/<model_id>/load
```
