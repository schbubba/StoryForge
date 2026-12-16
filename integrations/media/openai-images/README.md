# OpenAI image generation

Hosted image generation over the OpenAI images API. One synchronous POST
returns base64 image data, which the service stores as an artifact.

The endpoint is `https://api.openai.com/v1` and is fixed by the definition:
media has no runtime endpoint override. To use another OpenAI-compatible
image server, copy the definition and change its endpoint. Manage the key with
the runtime admin credential endpoint
`PUT /v1/admin/integrations/openai-images/credential`; media definitions have
no Settings → Providers or host-proxy credential route. A managed key wins over
the environment. `INFERENCE_INTEGRATIONS_OPENAI_IMAGES__API_KEY` is a deprecated
fallback; after moving the key, make a test request or check availability,
then unset the old variable. The service never copies environment values into
the vault.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | yes | yes | Bearer token for the images API. |
| `size` | no | no | Requested image size. Default: `1024x1024`. |
| `quality` | no | no | Requested quality. Default: `high`. |
| `request_timeout_seconds` | no | no | HTTP timeout in seconds. Default: 120. |
| `verify_tls` | no | no | Verify the server certificate. Default: true. |

`api_key` is the only secret. It is never written in this definition or runtime
configuration.

## Capabilities

| Capability | Meaning |
| --- | --- |
| `generate` | One image generation over `POST images/generations`. |

Capabilities: `generate`.

## What it does not support

- Image edits or masks. The definition calls `images/generations` only.
- Streaming. One response carries the image.
- Async jobs. The call returns the image in the same response.

## Example

```bash
# Set the key with PUT /v1/admin/integrations/openai-images/credential first.

curl -s -X POST http://127.0.0.1:8080/v1/media/generate \
  -H 'Content-Type: application/json' \
  -d '{
    "modality": "image",
    "engine": "openai-images",
    "prompt": "A lighthouse at dusk",
    "inputs": [{"artifact_id": "brief", "version": 1,
                "artifact_type": "brief", "content_hash": "…"}]
  }'
```

The result is a PNG artifact with provenance: engine, model, licence, seed and
the parameters that were sent.
