# llama.cpp

The llama.cpp server (`llama-server`) over its OpenAI-compatible API, usually at
`http://127.0.0.1:9931/v1`.

llama.cpp serves one GGUF model per server process. In router mode it serves
several cached models and loads one on demand. It needs no account and no API
key. This definition uses the `openai-compatible` adapter, so it runs with no
provider-specific Python code.

The endpoint defaults to `http://127.0.0.1:9931/v1` and is configurable. If your
server listens on another port, pass `--port` and change the endpoint. The
definition is local, so plain `http` is allowed.

## What it supports

- Chat completions over `POST /v1/chat/completions`.
- Streaming responses as server-sent events.
- Model listing over `GET /v1/models`. The list holds the loaded model.
- Tool calls, when the server runs with `--jinja` and the model's chat template
  supports tools.
- Structured output: `json_object` and `json_schema`.
- Stop sequences, seed, token penalties and token log probabilities.

Capabilities: `chat` (streaming, tools, structured output), `list_models`, `health`.

## What it does not support

- `developer_role`. The shared contract has no developer role; use the system
  role.
- `streaming_tool_calls`. The service refuses a stream that carries tools; tool
  calls work in a non-streaming request.
- `reasoning`. llama.cpp can return reasoning text. This definition does not
  advertise it; a request that asks for reasoning is rejected.
- `top_k`. It is not an OpenAI chat parameter; the request is rejected locally.
- `message_names`. Message names are not verified for this contract; the
  request is rejected.
- `model_loading`. llama.cpp owns its model process; start `llama-server` with
  the model you want. This service cannot load or unload it.

A model can reject a feature the adapter advertises, for example tool calls when
its chat template has no tool support. The server's error is surfaced with its
status and message; it is never silently dropped.

## Settings

| Setting | Required | Secret | Meaning |
| --- | --- | --- | --- |
| `api_key` | no | yes | Bearer token, when the server runs with `--api-key`. |
| `max_tokens_field` | no | no | Request field for the output token cap: `max_tokens`. |
| `json_schema_supported` | no | no | Verify `json_schema` responses. Default: true. |
| `degraded_on_503` | no | no | Treat a 503 from the health route as degraded. Default: true. |
| `per_model_capabilities` | no | no | Gate optional features by model pattern. Default: false. |
| `excluded_model_patterns` | no | no | `fnmatch` patterns hidden from the model list. Default: `*embed*`. |

The definition declares no required setting. It supplies the wire defaults
above. A group-less definition takes its tuning from the definition; the
`openai` section is scoped to the OpenAI definition and does not tune this one.
Enable the provider in the managed configuration:

```json
{"providers": {"llamacpp": true}}
```

Test the endpoint first with `POST /v1/admin/integrations/llamacpp/verify`, then
send that to `PUT /v1/admin/config` and restart. A new enable, and a move of an
enabled provider's endpoint, is refused until the test passes. The environment
has no enablement variable; a variable such as
`INFERENCE_INTEGRATIONS_LLAMACPP__ENABLED` stops startup.

The endpoint and locality come from the definition, so no other value is
needed. To use another address, add an override definition. A server started
with `--api-key` needs a key in the managed vault (Settings → Providers or
`PUT /v1/admin/integrations/llamacpp/credential`); the
`INFERENCE_INTEGRATIONS_LLAMACPP__API_KEY` environment fallback is deprecated
and a managed key wins over it. Without that flag it needs no key. The service
never copies environment values into the vault.

## Capabilities and limits

| Capability | Streaming | Meaning |
| --- | --- | --- |
| `chat` | yes | One chat completion. Tools and structured output are not streamed. |
| `list_models` | no | The model the server currently serves. |
| `health` | no | The server's own health route, which answers 503 while the model loads. |

A request stops after 300 s, the adapter default. This definition names no
settings group, so the `openai` section does not change it; an override
definition can set `request_timeout_seconds` in `config`. Model listing and the
health probe use shorter timeouts. Concurrent requests to this server are
bounded by configuration, not by one engine slot.

## Behaviour and errors

- `llama-server` must be running with a model. Health probes `/v1/health`. A
  server that is still loading the model answers 503, and this definition
  reports that as degraded, not unhealthy.
- The model list holds the loaded model, or the cached models in router mode.
  A model id is the model path, or the `--alias` value. Embedding models are
  hidden by `excluded_model_patterns`. The pattern `*embed*` also hides a chat
  model whose path contains "embed"; replace the list with an override
  definition when that matters.
- The provider id is `llamacpp`. Provider health and error text uses the
  definition's display name, `llama.cpp`.
- This service does not load or unload models. In router mode the server may
  load a model on demand; that is the server's behaviour, not this service's.
- Unadvertised capabilities are rejected, never ignored. An error inside a
  stream ends the stream with an error.

## Install and start

llama.cpp ships prebuilt `llama-server` binaries for Windows, Linux and macOS
on its [releases page](https://github.com/ggml-org/llama.cpp/releases), and a
Docker image. Build it from source when no binary fits the machine:

```bash
cmake -B build
cmake --build build --config Release
# The binary is build/bin/llama-server (llama-server.exe on Windows).
```

```bash
# Linux or macOS, with a GGUF file on disk.
llama-server -m models/Meta-Llama-3.1-8B-Instruct-Q4_K_M.gguf --port 9931

# Windows PowerShell.
llama-server.exe -m models\Meta-Llama-3.1-8B-Instruct-Q4_K_M.gguf --port 9931

# Docker. The container must listen on all interfaces.
docker run --rm -p 9931:9931 -v ./models:/models \
  ghcr.io/ggml-org/llama.cpp:server \
  -m /models/Meta-Llama-3.1-8B-Instruct-Q4_K_M.gguf --host 0.0.0.0 --port 9931
```

Use `-ngl` to offload layers to a GPU. `-ngl 0` keeps every layer on the CPU.
The model must fit in system RAM, or in GPU memory for the offloaded layers. A
model larger than the available memory does not work.

## Example

```bash
# Inspect the provider descriptor and its health.
curl -s http://127.0.0.1:8080/v1/providers/llamacpp

# List the model the server currently serves.
curl -s http://127.0.0.1:8080/v1/providers/llamacpp/models

# Run one chat completion. The model id comes from the list above.
curl -s http://127.0.0.1:8080/v1/inference \
  -H 'Content-Type: application/json' \
  -d '{"model":"llamacpp:<model_id>","messages":[{"role":"user","content":"Hello"}]}'
```
