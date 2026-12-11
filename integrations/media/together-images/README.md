# Together image generation

Hosted image generation over the Together images API. One synchronous POST
returns image URLs, which the service downloads and stores as artifacts. The
API returns JPEG by default.

The endpoint is `https://api.together.ai/v1` and is fixed by the definition.
The key comes from `INFERENCE_INTEGRATIONS_TOGETHER_IMAGES__API_KEY`.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | yes | yes | Bearer token for the images API. |

`api_key` is the only secret. It is never written in this definition.

## Capabilities

| Capability | Meaning |
| --- | --- |
| `generate` | One image generation over `POST images/generations`. |

Capabilities: `generate`.

## What it does not support

- Image edits or masks. The definition calls `images/generations` only.
- Streaming. One response carries the image URLs.
- Async jobs. The call returns the URLs in the same response.
