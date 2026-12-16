# Together AI

Hosted Together chat through its OpenAI-compatible endpoint at
`https://api.together.ai/v1`. Image generation has its own definition,
`together-images`.

Manage the key in the managed vault (Settings → Providers or
`PUT /v1/admin/integrations/together/credential`); a managed key wins over the
environment. The environment variable `INFERENCE_INTEGRATIONS_TOGETHER__API_KEY`
is a deprecated fallback; after moving the key, verify it and unset the old
variable. The service never copies environment values into the vault.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | yes | yes | Bearer token for the Together API. |
| `max_tokens_field` | no | no | Request field for the output limit. Default: `max_tokens`. |
| `json_schema_supported` | no | no | Send a JSON schema when a request asks for one. Default: true. |
| `degraded_on_503` | no | no | Mark the provider degraded on a 503. Default: false. |
| `per_model_capabilities` | no | no | Read features from per-model lists. Default: false. |
| `excluded_model_patterns` | no | no | Hide image, audio and embedding models from the picker. |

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
