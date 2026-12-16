# Together image generation

Hosted image generation over the Together images API. One synchronous POST
returns image URLs, which the service downloads and stores as artifacts. The
API returns JPEG by default.

The endpoint is `https://api.together.ai/v1` and is fixed by the definition.
Manage the key with the runtime admin credential endpoint
`PUT /v1/admin/integrations/together-images/credential`; media definitions have
no Settings → Providers or host-proxy credential route. A managed key wins over
the environment. `INFERENCE_INTEGRATIONS_TOGETHER_IMAGES__API_KEY` is a
deprecated fallback; after moving the key, make a test request or check
availability, then unset the old variable. The service never copies environment
values into the vault.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | yes | yes | Bearer token for the images API. |

`api_key` is the only secret. It is never written in this definition or runtime
configuration.

## Capabilities

| Capability | Meaning |
| --- | --- |
| `generate` | One image generation over `POST images/generations`. |

Capabilities: `generate`.

## What it does not support

- Image edits or masks. The definition calls `images/generations` only.
- Streaming. One response carries the image URLs.
- Async jobs. The call returns the URLs in the same response.
