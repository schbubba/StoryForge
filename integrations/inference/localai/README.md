# LocalAI

Local LocalAI server through its OpenAI-compatible endpoint at
`http://127.0.0.1:8080/v1`. The server takes no key by default.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `max_tokens_field` | no | no | Request field for the output limit. Default: `max_tokens`. |
| `json_schema_supported` | no | no | Send a JSON schema when a request asks for one. Default: true. |
| `degraded_on_503` | no | no | Mark the provider degraded on a 503. Default: false. |
| `per_model_capabilities` | no | no | Read features from per-model lists. Default: false. |
| `excluded_model_patterns` | no | no | Hide embedding, speech and image models from the picker. |

## Capabilities

| Capability | Meaning |
| --- | --- |
| `chat` | One chat completion. |
| `list_models` | List the installed models. |
| `health` | Probe the server with the model list. |

Capabilities: `chat`, `list_models`, `health`.

## What it does not support

- `developer_role`: use the system role.
- `streaming_tool_calls`: tools work only in a non-streaming request.
- `reasoning`: no reasoning text is mapped.
- `model_loading`: LocalAI owns its models; the service cannot load one.
