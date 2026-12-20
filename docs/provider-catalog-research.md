# Provider catalog research

Research report for issue #340. It proposes a first catalog of preconfigured
inference and media providers for StoryForge.

**Research date:** 11 December 2026. Provider pages change often. Each free-tier
cell links to the vendor page used; a data-use or licence claim links to the
terms or model card in the same cell. Re-check it before shipping a definition
or writing marketing copy.

This report is research only. It does not add definitions, adapters, UI or
credentials. Shipped definitions stay disabled, hold no secrets and name no
user-specific endpoint.

## 1. Summary

- **Text:** the existing `openai-compatible` adapter covers most hosted and local
  providers, so new text providers are mostly definitions, not code.
- **Media:** local engines still need a Python engine class under
  `src/inference/media` (`built-in-media`). A hosted synchronous provider can use
  the `rest` adapter through a definition with one closed request builder and
  one result mapping; queued or polling providers still need code.
- **Free media:** the reliable free options are local engines (ComfyUI for
  images and video, Kokoro for speech, ACE-Step for music), plus Piper as a
  proposed local speech server and Cloudflare Workers AI for a limited daily
  image quota. No hosted video API with a confirmed free quota was found;
  Replicate offers limited free runs on selected models.
- **Free text:** Google Gemini (in supported regions), Groq and OpenRouter have
  usable free tiers. Local engines (Ollama, LM Studio, llama.cpp, LocalAI) are
  free to run.
- **Licensing is not the same as price.** Several free audio tiers forbid
  commercial use (ElevenLabs Free, Cartesia Free, Suno, Udio). A free API can
  still be unusable for a published story.

## 2. What the repository supports today

| Layer | Current state | Consequence for the catalog |
| --- | --- | --- |
| Inference adapters | `openai-compatible`, `anthropic` | A chat provider that speaks either API needs a definition only. |
| Media adapter | `built-in-media`, `rest` | In-process engines need Python code under `src/inference/media`; synchronous hosted REST media can use the `rest` adapter through a definition. Queued providers still need code. |
| Media contract | One synchronous `MediaRequest` → `MediaResponse` | A queued provider needs polling inside the adapter; no job model is added. |
| Media definitions | `kokoro`, `deepgram-aura-2`, `ace-step`, `openai-images`, `together-images`, five `fake-*` (10 total) | Real coverage is local speech, hosted speech, local music and hosted image. There is no real video or sound-effect engine. |
| Inference definitions | `openai`, `anthropic`, `deepseek`, `gemini`, `groq`, `llamacpp`, `lmstudio`, `localai`, `ollama`, `openrouter`, `together` (11 total) | Local and hosted chat are covered by shipped definitions; a provider that speaks an existing adapter needs a definition only. |
| Definition fields | `adapter`, `protocol`, `endpoint`, `auth`, `capabilities`, `config`, `publicConfig`, `media`, `unsupported` | The cloud account id can be a configuration field; a secret stays under `auth.fields`. |
| Media `required` | Refused for `built-in-media`; allowed for `rest` media definitions | A `rest` media definition can require an API key or configuration value; a missing key leaves the engine unavailable. |
| Endpoint verification | Tied to an HTTP health route; `POST /v1/admin/integrations/{id}/verify` accepts inference definitions only | A hosted media definition needs a cheap health route, and media verification is not built yet. |
| Media enablement | Media engines join by availability, not an enable flag | A hosted media provider needs a new disabled-by-default, test-then-enable path. |

The relevant code is `src/inference/integrations/adapters.py`,
`src/inference/providers/registration.py`, `src/inference/media/`, and
`docs/design/declarative-integrations.md` sections 3–5.

## 3. Candidate catalog

Twenty candidates. "Definition only" means the existing adapter can run it.
"New adapter" means code is required before a definition can work.

`openai-compatible`, `anthropic` and `built-in-media` exist today.
`openai-images`, `media-rest` and `comfyui` are proposed adapters in this report.

> The design that landed in #389 replaces `openai-images` and `media-rest` with
> one `rest` adapter. Read the adapter split below with that change.

Each free-access cell links to the vendor page read on 11 December 2026.

### 3.1 Text and chat

| # | Provider | Access | API shape | Adapter fit | Free access (Dec 2026) |
| --- | --- | --- | --- | --- | --- |
| 1 | **OpenAI** | Hosted | OpenAI Chat Completions, `/models` | Existing `openai-compatible`; shipped | No general free API tier. Some ChatGPT plans include monthly API credits ([API credits](https://developers.openai.com/api/docs/guides/chatgpt-api-credits)). |
| 2 | **Anthropic** | Hosted | Messages API; OpenAI-compatible layer is test-oriented | Existing `anthropic`; shipped | No free API tier. Minimum credit purchase ([pricing](https://platform.claude.com/docs/en/about-claude/pricing)). |
| 3 | **Google Gemini** | Hosted | Native Gemini; OpenAI-compatible host at `/v1beta/openai` | Existing `openai-compatible`; definition only | Free tier on selected models. Free-tier input and output can be used to improve Google products. Quotas are per project in AI Studio. The free tier may not serve API clients in the EEA, Switzerland or the UK ([rate limits](https://ai.google.dev/gemini-api/docs/rate-limits), [terms](https://ai.google.dev/gemini-api/terms)). |
| 4 | **Groq** | Hosted | OpenAI-compatible at `/openai/v1` | Existing `openai-compatible`; definition only | Free plan with per-model RPM/RPD caps, for example 30 RPM and 1,000 RPD on larger models ([rate limits](https://console.groq.com/docs/rate-limits)). |
| 5 | **OpenRouter** | Hosted | OpenAI-compatible at `/api/v1` | Existing `openai-compatible`; definition only | `:free` model variants; 20 RPM; 50 RPD below 10 purchased credits, 1,000 RPD above ([limits](https://openrouter.ai/docs/api_reference/limits)). |
| 6 | **Together AI** | Hosted | OpenAI-compatible chat; OpenAI-shaped images | Existing chat adapter; `rest` media adapter for images | No free trial. Prepaid, minimum credit purchase ([credits](https://docs.together.ai/docs/billing)). |
| 7 | **DeepSeek** | Hosted | OpenAI-compatible | Existing `openai-compatible`; definition only | No published free tier. Low paid rates, with off-peak pricing ([pricing](https://api-docs.deepseek.com/quick_start/pricing)). |
| 8 | **Ollama** | Local | OpenAI-compatible at `:11434/v1`, native `/api` | Existing `openai-compatible`; definition only | Free, MIT ([repo](https://github.com/ollama/ollama)). |
| 9 | **LM Studio** | Local | OpenAI-compatible at `:1234/v1` | Existing `openai-compatible`; shipped | Free for internal use; proprietary licence; no redistribution as a service ([free for work](https://lmstudio.ai/blog/free-for-work), [terms](https://lmstudio.ai/terms)). |
| 10 | **llama.cpp server** | Local | OpenAI-compatible at `:9931/v1` | Existing `openai-compatible`; shipped | Free, MIT ([repo](https://github.com/ggml-org/llama.cpp)). |
| 11 | **LocalAI** | Local | OpenAI-compatible chat; OpenAI-shaped images and speech | Existing chat adapter; `rest` adapter for images; audio adapter work | Free, MIT ([repo](https://github.com/mudler/LocalAI)). |

### 3.2 Image and video

| # | Provider | Modalities | Access | API flow | Adapter fit | Free access (Dec 2026) |
| --- | --- | --- | --- | --- | --- | --- |
| 12 | **Cloudflare Workers AI** | Image (FLUX family) | Hosted | Synchronous; account id in the path; base64 image | `rest` media adapter | 10,000 Neurons/day free; text-to-image limit 720 requests/min. Over the quota needs Workers Paid ([pricing](https://developers.cloudflare.com/workers-ai/platform/pricing/), [limits](https://developers.cloudflare.com/workers-ai/platform/limits/)). |
| 13 | **OpenAI Images** | Image | Hosted | Synchronous, OpenAI-shaped `/images/generations`; base64 | `rest` media adapter | No free API tier. Billed per image token ([pricing](https://developers.openai.com/api/docs/pricing)). |
| 14 | **ComfyUI** | Image, video, some audio through workflows | Local | Workflow JSON + WebSocket/history; not prompt-shaped | New `comfyui` adapter | Free, GPL-3.0. Models carry their own licences ([licence](https://github.com/Comfy-Org/ComfyUI)). |
| 15 | **fal.ai** | Image, video, audio | Hosted | Queue: submit, poll, fetch result; model id in the path | `rest` adapter with async polling | No standing free tier. Promotional credits expire; no published signup amount ([pricing](https://fal.ai/docs/documentation/model-apis/pricing)). |

### 3.3 Speech, music and sound

| # | Provider | Modalities | Access | API flow | Adapter fit | Free access (Dec 2026) |
| --- | --- | --- | --- | --- | --- | --- |
| 16 | **Kokoro** | Speech | Local | In-process pipeline, 24 kHz WAV | Existing `built-in-media`; shipped | Free, Apache-2.0. CPU-viable ([model card](https://huggingface.co/hexgrad/Kokoro-82M)). |
| 17 | **Deepgram Aura-2** | Speech | Hosted | Synchronous REST; WAV/MP3 and other formats | Existing `built-in-media` engine; shipped | $200 free credit, no card, no expiry ([pricing](https://deepgram.com/pricing)). |
| 18 | **ACE-Step** | Music | Local | In-process pipeline | Existing `built-in-media`; shipped | Free. v1.5 code is MIT and the model card permits commercial output ([repo](https://github.com/ace-step/ACE-Step-1.5), [model card](https://huggingface.co/ACE-Step/Ace-Step1.5)). |
| 19 | **ElevenLabs** | Speech, music, sound effects | Hosted | Synchronous REST and streaming; `xi-api-key` header | New hosted media engine or `rest` adapter | 10,000 credits/month free. The Free plan has **no commercial licence** and needs attribution ([pricing](https://elevenlabs.io/pricing), [licence](https://elevenlabs.io/docs/help-center/legal/can-i-publish-the-content-i-generate-on-the-platform)). |
| 20 | **Piper** | Speech | Local | HTTP `/synthesize`, WAV; or CLI | New local REST adapter, separate process | Free, GPL-3.0 engine. Each voice has its own licence; use the project's commercial-use list ([licensing](https://github.com/OHF-Voice/piper1-gpl/blob/main/docs/LICENSING.md)). |

### 3.4 Connection facts

The Operations column names the capabilities. Text rows use `chat`,
`list_models` and `health`; media rows use `generate_image` or `generate`.
"None" means the local server accepts unauthenticated loopback calls.

| # | Provider | Base URL | Auth | Operations | Discovery or model ids | Required configuration |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | OpenAI | `https://api.openai.com/v1` | `Authorization: Bearer` | `chat`, `list_models`, `health` | `GET /models` | API key |
| 2 | Anthropic | `https://api.anthropic.com/v1` | `x-api-key` + `anthropic-version` | `chat`, `list_models`, `health` | `GET /models` | API key |
| 3 | Gemini | `https://generativelanguage.googleapis.com/v1beta/openai` | `Authorization: Bearer` | `chat`, `list_models`, `health` | `GET /models` | API key |
| 4 | Groq | `https://api.groq.com/openai/v1` | `Authorization: Bearer` | `chat`, `list_models`, `health` | `GET /models` | API key |
| 5 | OpenRouter | `https://openrouter.ai/api/v1` | `Authorization: Bearer` | `chat`, `list_models`, `health` | `GET /models` | API key |
| 6 | Together | `https://api.together.ai/v1` | `Authorization: Bearer` | `chat`, `list_models`, `health` | `GET /models` | API key |
| 7 | DeepSeek | `https://api.deepseek.com` | `Authorization: Bearer` | `chat`, `list_models`, `health` | `GET /models` | API key |
| 8 | Ollama | `http://127.0.0.1:11434/v1` | None | `chat`, `list_models`, `health` | `GET /models` | Server running; model pulled |
| 9 | LM Studio | `http://127.0.0.1:1234/v1` | None by default | `chat`, `list_models`, `health` | `GET /models` | Server running; model loaded |
| 10 | llama.cpp | `http://127.0.0.1:9931/v1` | None by default | `chat`, `list_models`, `health` | `GET /models` | Model file; router for several models |
| 11 | LocalAI | `http://127.0.0.1:8080/v1` | None by default | `chat`, `list_models`, `health` | `GET /models` | Model installed |
| 12 | Cloudflare | `https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/run` | `Authorization: Bearer` | `generate_image` | `@cf/black-forest-labs/flux-1-schnell` | Account id; API token |
| 13 | OpenAI Images | `https://api.openai.com/v1` | `Authorization: Bearer` | `generate_image` | `gpt-image-2` | API key; model id |
| 14 | ComfyUI | `http://127.0.0.1:8188` | None by default | `generate_image`, `generate_video` | Workflow; checkpoint, e.g. `sd_xl_base_1.0.safetensors` | Workflow JSON; checkpoint installed |
| 15 | fal.ai | `https://queue.fal.run` | `Authorization: Key` | `generate_image`, `generate_video` | `fal-ai/flux/schnell`, `fal-ai/kling-video/v3/pro/text-to-video` | API key; endpoint id |
| 16 | Kokoro | In-process | None | `generate` (speech) | `kokoro-82m` | Optional `kokoro` and `soundfile` packages |
| 17 | Deepgram | `https://api.deepgram.com/v1/speak` | `Authorization: Token` | `generate` (speech) | `aura-2`; voice `aura-2-thalia-en` | `INFERENCE_INTEGRATIONS_DEEPGRAM_AURA_2__API_KEY`; voice id |
| 18 | ACE-Step | In-process | None | `generate` (music) | `ACE-Step/ACE-Step-v1-5` | `diffusers` with `AceStepPipeline` |
| 19 | ElevenLabs | `https://api.elevenlabs.io/v1` | `xi-api-key` | `generate` (speech, music, SFX) | `eleven_v3`, `eleven_v4` | API key; voice id |
| 20 | Piper | `http://127.0.0.1:5000` | None | `generate` (speech) | `en_US-lessac-medium` | Piper server; voice id |

### 3.5 Considered but not recommended now

| Provider | Why not now |
| --- | --- |
| **Stability AI** | 25 one-off free credits; custom multipart API. Useful later for image and Stable Audio ([pricing](https://docs.stability.ai/pricing)). |
| **Black Forest Labs (FLUX)** | Strong image models, but asynchronous custom API and no documented signup grant. |
| **Pollinations.ai** | Split surface. The classic `image.pollinations.ai` endpoint still serves free, keyless, rate-limited images, but it is legacy; marking and current terms are unconfirmed. The current `gen.pollinations.ai` API lists many models and requires a key, and its free allowance is unclear ([API docs](https://github.com/pollinations/pollinations/blob/main/APIDOCS.md)). Do not repeat a blanket keyless claim. |
| **Replicate** | Uniform prediction API, image and video. Select "Try for free" models run without purchased credit, then billing is required; no quota is published. It overlaps fal.ai; keep as the second aggregator ([pricing](https://replicate.com/pricing)). |
| **Runway, Luma, Kling, LTX** | Hosted video, no confirmed free API; prepaid credits or enterprise gates ([Runway](https://docs.dev.runwayml.com/guides/pricing), [Luma](https://docs.agents.lumalabs.ai/guides/pricing), [Kling](https://kling.ai/dev/pricing), [LTX](https://docs.ltx.video/pricing)). LTX open weights are reachable through ComfyUI. |
| **Suno, Udio** | No public API (Suno partner-only, Udio none); free output is non-commercial ([Suno terms](https://suno.com/legal/terms), [Udio terms](https://www.udio.com/terms-of-service)). |
| **Google Cloud TTS** | 4M Standard/WaveNet and 1M Neural2/Chirp 3 HD/Studio characters per month free; Gemini-TTS is not free. OAuth and a separate cloud setup ([pricing](https://cloud.google.com/text-to-speech/pricing)). Later enterprise option. |
| **Azure Speech** | 0.5M neural characters per month free; subscription key or bearer, SSML ([pricing](https://azure.microsoft.com/en-us/pricing/details/cognitive-services/speech-services/)). Later enterprise option. |
| **Ideogram, Recraft** | No free API usage found ([Ideogram docs](https://docs.ideogram.ai), [Recraft docs](https://www.recraft.ai/docs)). |
| **vLLM** | Fits the OpenAI adapter, but it is a server deployment rather than a desktop choice. Later ([repo](https://github.com/vllm-project/vllm)). |
| **Mistral, xAI** | Fit the adapter, but free API access is absent or unclear ([Mistral limits](https://docs.mistral.ai/admin/billing-usage/usage-limits), [xAI pricing](https://docs.x.ai/developers/pricing)). Later. |
| **Cohere** | Fits the adapter; free trial keys give 1,000 calls/month and 20 requests/min ([rate limits](https://docs.cohere.com/docs/rate-limits)). Later. |

### 3.6 Overlap analysis

| Overlap | Providers | Recommendation |
| --- | --- | --- |
| Text aggregators | OpenRouter, Together, DeepSeek | Keep OpenRouter for free model access. Together and DeepSeek are direct providers with their own billing and image coverage. |
| Hosted images | OpenAI Images, Together Images, Cloudflare, fal | OpenAI and Together share the `rest` adapter. Cloudflare is the free option. fal adds models and video. Start with Cloudflare and OpenAI Images. |
| Local chat | Ollama, LM Studio, llama.cpp, LocalAI | LM Studio and llama.cpp already ship. Ollama is the easiest extra install; LocalAI adds local media. Do not add all four at once. |
| Speech | Kokoro, Piper, Deepgram, ElevenLabs | Kokoro is the free local default. Piper is a second free local voice. Deepgram uses a free credit. ElevenLabs is paid quality with a non-commercial free tier. |
| Music | ACE-Step, ElevenLabs, Stable Audio | ACE-Step is the free local path. The hosted options are later. |
| Video | ComfyUI, fal | ComfyUI is the free local path. fal is the hosted path for models that do not run locally. |

## 4. Protocol and configuration comparison

| Concern | Finding |
| --- | --- |
| Chat protocol | OpenAI-compatible is the common surface. Gemini, Groq, OpenRouter, Together, DeepSeek, Ollama, LM Studio, llama.cpp and LocalAI all expose it. |
| Model discovery | `/v1/models` is common. Anthropic's compatibility layer does not document model listing; use the native API. llama.cpp lists one model unless run as a router. |
| Authentication | Bearer is common. Exceptions: Anthropic `x-api-key` plus `anthropic-version`, Gemini `x-goog-api-key` (native), fal `Authorization: Key`, Cloudflare account-scoped bearer. |
| Image responses | URL or base64. Cloudflare returns base64; OpenAI returns base64; Together defaults to URL; fal and Replicate return URLs. |
| Video flow | Mostly asynchronous. Submit, poll, download; LTX also offers a short synchronous path. Result links expire: LTX about 1 hour, BFL about 10 minutes, fal at least 7 days. |
| Output retention | Never rely on the provider URL. Download into StoryForge storage at generation time. |
| Media verification | No universal health route. A cheap metadata or model-list call is needed per adapter before a media enable gate can verify a media provider. |
| Free-tier shape | Monthly characters, daily Neurons, daily credits, one-off credits, or free model variants. There is no single quota model to encode. |

## 5. Adapter work

### Reuse `openai-compatible` (definition only)

Gemini, Groq, OpenRouter, Together (chat), DeepSeek, Ollama, LocalAI (chat).
Each needs a definition and a README; no Python change.

Watch-outs:

- Gemini's base URL must include `/v1beta/openai`.
- OpenRouter's free model ids end in `:free`; do not pin one model as the only
  choice.
- LocalAI, llama.cpp and Ollama defaults collide with other software; keep the
  endpoint configurable.
- Model ids change. Prefer `/models` discovery over a shipped list.

> Superseded by #389. One `rest` adapter serves the shapes in this section. It
> uses three closed request builders and four result kinds, not the mapping
> block described below.

### New `openai-images` adapter

OpenAI Images, Together Images, LocalAI images, and possibly Pollinations.
One adapter maps the media contract to `/images/generations` and
`/images/edits`, handles URL or base64 output, and stores the bytes. This is the
cheapest way to add hosted image generation.

### New `media-rest` adapter

Cloudflare Workers AI, fal.ai, ElevenLabs and similar providers. The adapter
needs declarative request and response mapping:

- method and path, with `{account_id}` and `{model}` placeholders;
- auth header and scheme;
- body mapping from `prompt`, `text`, `width`, `height`, `duration_seconds`,
  `voice_id`, `seed` and `parameters`;
- result selector for URL, base64 or raw bytes;
- optional job submission, status path, success and failure states, poll
  interval and timeout.

The current `Capability` model has only `id`, `method`, `path` and `returns`
(`src/inference/integrations/definition.py`). The proposal therefore needs a
definition schema version 2 with a `mediaMapping` block: request body, result
selector, and job submit/status/success/failure/poll/timeout. The name avoids
the existing `media` block that holds engine facts. The loader must validate it,
and the media `required` rule must be lifted for an adapter that enforces the
flag. Without those changes, `media-rest` is not declarative.

Do not put provider ids in branches. If the mapping cannot express a provider,
that provider needs an adapter, not a special case in a generic one.

### New local adapters

- **ComfyUI:** workflow JSON and history polling. This is the most practical
  free path found to local image and video (SDXL, FLUX, LTX, Wan and others).
- **Piper:** a separate local HTTP server around `/synthesize`. Do not import
  its GPL-3.0 code into this codebase; keep the process boundary.
- **LocalAI:** its OpenAI-shaped image and speech routes may be covered by the
  `openai-images` and speech adapters, or by a local engine.

### Existing media engines

Kokoro, Deepgram Aura-2 and ACE-Step already work. They need no catalog work
unless their model ids or licences change.

## 6. Recommended initial set

Free-first, and split by work required.

### Wave 1 — definitions only (no Python change)

Add Gemini, Groq and OpenRouter. With the five existing inference definitions,
this gives users hosted free options and the main desktop local engines.

### Wave 2 — free media

- **Cloudflare Workers AI** image generation, through `rest`. It is the
  best free hosted image option found: a recurring daily quota and a simple
  synchronous API.
- **ComfyUI**, through a local adapter. It is the most practical free path found
  for local video and the most flexible free image path.
- **Piper**, as a second local speech server. It is small, CPU-friendly and
  free; run it as a separate process to keep its GPL-3.0 code out of this
  codebase. Check each voice licence.
- Keep **Kokoro**, **ACE-Step** and **Deepgram Aura-2** as they are.

### Wave 3 — coverage and quality

- **Together, DeepSeek, Ollama and LocalAI** as definitions. Together adds
  image coverage once `openai-images` exists; the others add cheaper text and
  more local choices.
- **OpenAI Images** through `openai-images`.
- **fal.ai** for hosted image and video, including models not available
  locally.
- **ElevenLabs** for hosted speech quality, with a clear warning that the Free
  plan output is non-commercial.

### Initial count

12 providers: 7 already shipped (OpenAI, Anthropic, LM Studio, llama.cpp,
Kokoro, Deepgram Aura-2, ACE-Step) plus 5 new (Gemini, Groq, OpenRouter,
Cloudflare, ComfyUI). Piper makes 13 if the adapter work fits in the same wave.
Wave 3 brings the full catalog to 20 without Piper, or 21 with it. The 20
candidate rows contain 7 shipped providers and 13 new ones, so the initial set
is a subset of the candidate list. Section 3.4 covers all 20 rows.

Rationale: this set covers text, image, speech and music; gives a usable free
path on each modality; and limits new adapter work to Cloudflare, ComfyUI and
Piper.

## 7. Proposed definition and configuration approach

> Superseded by #389: schema version 2, block style, and one `rest` adapter for
> media. The examples below show the earlier proposal.

### Text example: Gemini

```yaml
schemaVersion: 1
kind: inference
id: gemini
name: Google Gemini
description: Gemini chat through the OpenAI-compatible endpoint.
version: "1.0"
adapter: openai-compatible
protocol: sse
endpoint:
  default: https://generativelanguage.googleapis.com/v1beta/openai
  configurable: true
auth:
  schemes: [bearer]
  fields:
    - {name: api_key, secret: true, required: true}
config:
  - {name: max_tokens_field, default: max_tokens}
  - {name: json_schema_supported, default: true}
  - {name: degraded_on_503, default: false}
  - {name: per_model_capabilities, default: false}
  - {name: excluded_model_patterns, default: []}
capabilities:
  - {id: chat, method: POST, path: chat/completions}
  - {id: list_models, method: GET, path: models}
  - {id: health, method: GET, path: models}
```

The same shape serves Groq, OpenRouter, Together, DeepSeek, Ollama and LocalAI,
with their own endpoint, auth and paths. The tuning values are examples: verify
`max_tokens_field`, `json_schema_supported` and `degraded_on_503` for each
provider before shipping its definition.

### Media example: Cloudflare Workers AI

**Target state.** This definition is not loadable until the loader change
described below. It is not a current definition.

```yaml
schemaVersion: 2
kind: media
id: cloudflare-images
name: Cloudflare Workers AI images
description: FLUX image generation through Cloudflare Workers AI.
version: "1.0"
adapter: media-rest
protocol: rest
endpoint:
  default: https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/run
  configurable: true
auth:
  schemes: [bearer]
  fields:
    - {name: api_key, secret: true, required: true}
config:
  - {name: account_id, required: true}
  - {name: model, required: true, default: "@cf/black-forest-labs/flux-1-schnell"}
capabilities:
  - id: generate_image
    method: POST
    path: "{model}"
media:
  modality: image
  model: "@cf/black-forest-labs/flux-1-schnell"
  licence: Cloudflare Workers AI terms (hosted)
  execution: hosted
  capabilities: [image, hosted]
mediaMapping:
  request:
    prompt: prompt
    width: width
    height: height
    seed: seed
  response:
    asset: result.image
    encoding: base64
  job:
    submit: false
```

This definition is illustrative. The `media-rest` adapter does not exist yet.
The loader exists, but it refuses `required: true` on a `kind: media` definition
because the current adapter checks no required value. The new adapter must
enforce the flag and the loader must lift that rule for it. The adapter must map
`result.image` (a base64 data URI) into a media artifact and store the bytes.
The `path: "{model}"` form lets the configuration choose the model. `media.model`
is the default fact; the adapter must record the configured model in provenance
when `config.model` differs. An asynchronous provider replaces
`job.submit: false` with status, success, failure, poll and timeout fields.

Python owns execution: every adapter and media engine runs in this service, and
C# stays orchestration. Provider availability is separate from user activation
and credentials: a shipped definition exists while disabled, the operator
supplies values, tests the endpoint, then enables it.

### Rules

- **No secrets in definitions.** The key resolves from the managed vault or
  the deprecated environment fallback `INFERENCE_INTEGRATIONS_<ID>__API_KEY`
  (or the named settings group). Deepgram uses the same definition credential;
  the old `DEEPGRAM_API_KEY` fallback was removed in #706.
- **No user-specific endpoint or account id.** They are configuration values.
- **Disabled by default.** The user tests the endpoint, then enables it.
- **No free-tier claims in YAML.** Free tiers change; keep them in docs with a
  checked date, or read them from a versioned catalog file.
- **No provider-specific code branches.** Extend the mapping or add an adapter.
- **Verification before enablement.** Add a cheap health route for every media
  adapter. If a provider has no free metadata route, use a minimal request and
  document the cost.

### UI presentation

The admin API already reports inference definitions, endpoints, verification and
enablement. Media engines are different: `GET /v1/capabilities` reports them
with availability and a missing-package or missing-key reason, not with
configuration fields, verification or an enable flag. A media provider screen
needs a catalog response that adds media definitions, their fields, a test
result and an enable state. The current enablement gate is inference-only, so
hosted media enablement and verification are new work, not a presentation
change.

A future provider screen can then show:

- name, description, modality and local/hosted execution;
- required fields and whether each is secret;
- a link to the provider's key page;
- a "Test connection" action;
- an Enable control that stays disabled until the test passes;
- a note that free tiers and model ids can change.

No UI work is part of this issue.

## 8. Risks and uncertainties

1. **Free tiers are volatile.** Examples from this research: the current
   Pollinations API now requires a key, while the legacy Classic endpoints
   (image and text) remain keyless; Hugging Face removed the free monthly
   inference credit ([pricing](https://huggingface.co/docs/inference-providers/pricing));
   Sora's API and hosted Imagen were retired
   ([Sora](https://help.openai.com/en/articles/20001152-what-to-know-about-the-sora-discontinuation),
   [Imagen](https://ai.google.dev/gemini-api/docs/imagen)). Any "free" label
   needs a checked date and a quick removal path.
2. **Free does not mean commercial.** ElevenLabs Free and Cartesia Free forbid
   commercial use; Suno and Udio free output is non-commercial. Check the terms
   before a story is published.
3. **Output ownership is not copyright.** Most providers assign their rights in
   the output, but do not promise the output is original or non-infringing. The
   user still carries IP and likeness risk.
4. **Model ids churn.** Use `/models` where it exists. For media, make the model
   a configuration field with a current default, not a hard-coded assumption.
5. **Async video is a real adapter feature.** Polling, timeouts, idempotency,
   cancellation and expired result URLs all need code and tests.
6. **Data handling differs by tier.** Gemini's free tier and consumer chat
   products can train on input. Developer APIs generally do not. Say which tier
   the user is on.
7. **Licences of local engines differ.** ComfyUI is GPL-3.0, ComfyUI-based
   workflows can pull models with their own licences, and Piper is GPL-3.0 with
   per-voice terms; run Piper as a separate process. LM Studio is proprietary
   but free for internal use.
8. **Verification and `required` need adapter support.** Media definitions
   cannot mark fields required today, and there is no universal media health
   route. Both are prerequisites for a safe hosted media catalog.
9. **Safety and transparency.** Content policies differ. EU AI Act Article 50
   marking duties apply to generated media shown to end users; a vendor term
   does not discharge them.
10. **Rate limits and admission.** The service uses an engine's advertised
    concurrency. A hosted provider's real quota is unknown; set a conservative
    cap and surface `429` with `Retry-After`.

## 9. Suggested follow-up issues

1. Add media definitions on the `rest` adapter: OpenAI Images, Together,
   Cloudflare, fal.ai and ElevenLabs. Use closed request builders and result
   paths; async jobs stay a later change.
2. Add the ComfyUI local adapter for image and video workflows.
3. Add text definitions for Gemini, Groq, OpenRouter, Together, DeepSeek,
   Ollama and LocalAI.
4. Add a Piper local server adapter (separate process).
5. Add provider-catalog UI: configuration, test, enable, free-tier note.
6. Define a free-tier metadata policy and a review date.
7. Add media output download and retention so provider URLs are not the record.
10. Re-check the hosted video market before adding a paid video provider.

## 10. Sources

The linked pages were used in December 2026; re-check them before shipping.
Dates are the research date unless the vendor page states its own version.

### Text and chat

- OpenAI API and models: https://developers.openai.com/api/reference/overview ·
  https://developers.openai.com/api/reference/resources/models/methods/list
- OpenAI pricing: https://platform.openai.com/docs/pricing
- Anthropic API: https://platform.claude.com/docs/en/api/overview ·
  https://platform.claude.com/docs/en/api/openai-sdk
- Anthropic pricing: https://platform.claude.com/docs/en/about-claude/pricing
- Gemini OpenAI compatibility: https://ai.google.dev/gemini-api/docs/openai
- Gemini rate limits: https://ai.google.dev/gemini-api/docs/rate-limits
- Gemini pricing: https://aistudio.google.com/docs/pricing
- Groq OpenAI compatibility: https://console.groq.com/docs/openai
- Groq rate limits: https://console.groq.com/docs/rate-limits
- OpenRouter API: https://openrouter.ai/docs/api_reference/overview
- OpenRouter limits: https://openrouter.ai/docs/api_reference/limits
- Together compatibility: https://docs.together.ai/docs/inference/openai-compatibility
- DeepSeek API: https://api-docs.deepseek.com/api/chat-completions
- Ollama API: https://docs.ollama.com/api/introduction ·
  https://docs.ollama.com/openai
- LM Studio compatibility: https://lmstudio.ai/docs/developer/openai-compat
- llama.cpp server: https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md
- LocalAI: https://localai.io/docs/start/overview

### Image and video

- OpenAI Images: https://developers.openai.com/api/reference/resources/images/methods/generate
- Cloudflare Workers AI pricing: https://developers.cloudflare.com/workers-ai/platform/pricing/
- Cloudflare Workers AI data use: https://developers.cloudflare.com/workers-ai/platform/data-usage/
- ComfyUI server: https://docs.comfy.org/development/comfyui-server/comms_overview
- ComfyUI licence: https://github.com/Comfy-Org/ComfyUI
- fal queue: https://fal.ai/docs/documentation/model-apis/inference/queue
- fal pricing: https://fal.ai/docs/documentation/model-apis/pricing
- Stability API: https://docs.stability.ai/api-reference
- Stability pricing: https://docs.stability.ai/pricing
- Black Forest Labs API: https://docs.bfl.ai
- Pollinations API: https://github.com/pollinations/pollinations/blob/main/APIDOCS.md
- Runway API: https://docs.dev.runwayml.com/guides/pricing
- Luma API: https://docs.agents.lumalabs.ai/guides/quickstart/
- Kling API: https://kling.ai/document-api/guides/get-started/quick-start
- LTX API: https://docs.ltx.video/async-jobs
- Replicate API: https://replicate.com/docs/reference/api

### Audio

- ElevenLabs auth: https://elevenlabs.io/docs/api-reference/authentication
- ElevenLabs pricing: https://elevenlabs.io/pricing
- ElevenLabs licence: https://elevenlabs.io/docs/help-center/legal/can-i-publish-the-content-i-generate-on-the-platform
- Deepgram TTS: https://developers.deepgram.com/reference/text-to-speech/speak-request
- Deepgram pricing: https://deepgram.com/pricing
- Kokoro model card: https://huggingface.co/hexgrad/Kokoro-82M
- Kokoro-FastAPI: https://github.com/remsky/Kokoro-FastAPI
- ACE-Step API: https://ace-step.github.io/ACE-Step-1.5/en/API
- ACE-Step licence: https://github.com/ace-step/ACE-Step-1.5
- Piper HTTP API: https://github.com/OHF-Voice/piper1-gpl/blob/main/docs/API_HTTP.md
- Piper licensing: https://github.com/OHF-Voice/piper1-gpl/blob/main/docs/LICENSING.md
- Piper commercial use: https://github.com/OHF-Voice/piper1-gpl/blob/main/docs/COMMERCIAL_USE.md
- Google Cloud TTS pricing: https://cloud.google.com/text-to-speech/pricing
- Azure Speech pricing: https://azure.microsoft.com/en-us/pricing/details/cognitive-services/speech-services/
- Suno terms: https://suno.com/legal/terms
- Udio terms: https://www.udio.com/terms-of-service

### Terms and data handling

- Google Gemini API terms: https://ai.google.dev/gemini-api/terms
- OpenAI terms: https://openai.com/terms
- Anthropic consumer terms: https://www.anthropic.com/legal/consumer-terms
- Stability terms: https://platform.stability.ai/legal/terms-of-service
- fal terms: https://fal.ai/legal/terms-of-service
- Replicate terms: https://replicate.com/terms
- Cloudflare developer terms: https://www.cloudflare.com/service-specific-terms-developer-platform/
- Hugging Face content policy: https://huggingface.co/content-policy
