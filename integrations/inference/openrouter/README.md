# OpenRouter

Hosted OpenRouter chat through its OpenAI-compatible endpoint at
`https://openrouter.ai/api/v1`.

The key comes from `INFERENCE_INTEGRATIONS_OPENROUTER__API_KEY`.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | yes | yes | Bearer token for the OpenRouter API. |
| `max_tokens_field` | no | no | Request field for the output limit. Default: `max_tokens`. |
| `json_schema_supported` | no | no | Send a JSON schema when a request asks for one. Default: true. |
| `degraded_on_503` | no | no | Mark the provider degraded on a 503. Default: false. |
| `per_model_capabilities` | no | no | Read features from per-model lists. Default: false. |
| `excluded_model_patterns` | no | no | Hide models from the picker. Empty by default. |

## Capabilities

| Capability | Meaning |
| --- | --- |
| `chat` | One chat completion. |
| `list_models` | List the provider's models. |
| `health` | Probe the provider with the model list. |

Capabilities: `chat`, `list_models`, `health`.

## What it does not support

- `developer_role`: use the system role.
- `streaming_tool_calls`: tools work only in a non-streaming request.
- `reasoning`: no reasoning text is mapped.
- `model_loading`: the provider owns its models.
