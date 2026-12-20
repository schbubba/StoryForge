# M6: Model and Provider Management — Capability and Coverage Summary

**Status:** Historical snapshot. M6 completed; the implementation merged as PR
[#130](https://github.com/schbubba/StoryForge/pull/130). This summary records
the delivered code and local test coverage; flags removed later are noted
below. Current commands are in the
[.NET application README](../dotnet/README.md).

## What M6 delivered

M6 made the inference layer operable as a small model platform rather than a
single-model sidecar:

- **Engine management and one model root (#55, #56).** Engine-specific setup
  helpers were later removed. Local servers now use the generic
  `openai-compatible` definition path.
- **Explicit model lifecycle over REST (#57).** `POST
  /v1/providers/{provider}/models/{model}/load` returns refreshed model metadata and
  `POST .../unload` releases a model. Providers that own their process return a clear
  `capability_not_supported` error. The OpenAPI document and generated C# client
  include both operations, and the C# client exposes `LoadModelAsync` and
  `UnloadModelAsync`.
- **Verified optional capabilities (#58).** Capability verification probes tool
  calling, stop sequences, structured output, message names, log probabilities
  and reasoning against a live engine, writing per-model evidence with the engine
  version. Checks that fail or cannot run are recorded as failures; a capability
  is still advertised only by operator configuration. The dedicated engine
  verification script was later removed; capability claims remain operator-controlled
  through the generic adapter settings.
- **Reasoning and log probabilities (#59).** `include_reasoning`, `include_logprobs`
  and `top_logprobs` are opt-in request parameters, gated by `reasoning` and
  `logprobs` model capabilities. Reasoning is returned separately from user-visible
  prose, log probabilities are bounded to 64 tokens and 8 alternatives, and the
  existing response is unchanged when neither option is requested.
- **Token usage and estimated cost (#60).** The service accepts an operator price
  book (`pricing.models` in `/v1/admin/config`) and adds `estimated_cost_usd` and
  `pricing_model` to usage. A model without a price stays `null`, never zero.
  StoryForge stores cost beside drafts, aggregates retry attempts, and a completed
  job reports tokens, cost and pricing source across its stages.
- **Task-aware selection (#61).** Selection criteria carry a `balanced`, `quality`,
  `cost` or `latency` objective and caller-supplied measurements. A quality
  objective with `min_quality_score` excludes unscored and below-threshold models
  instead of silently falling back to a cheaper model. At M6, CLI commands also
  accepted `--policy balanced|quality|cost|latency`; that flag is no longer
  present in the current console host. The selection API remains available to
  direct `/v1/inference` callers.
- **Provider locality (#68, #69).** `Locality` (`local`, `cloud`, `unknown`) is an
  explicit provider field and selection supports required and preferred locality.
  At M6, the C# CLI also mapped `--local-only`, `--prefer-local`, `--cloud-only`
  and `--prefer-cloud`; those flags are no longer present in the current console
  host. A model pin combined with a required locality is a usage error, selection
  reasons record the locality decision, and stage provenance records locality
  and the selection policy.

## Verification

- Python unit suite: 212 passed, 1 skipped.
- StoryForge tests: 969 passed.
- Client tests: 30 passed; contract tests: 6 passed; stub-server tests: 4 passed.
- Local OpenAPI export and Kiota 1.39 generation succeed; the generated client is
  committed with the contract.

Live capability claims remain operator-controlled. The automated checks use mock
transports; no live engine was available in this environment, so their evidence is
not a substitute for a run against the deployed engine.

## Limitations

- Cost is an estimate from configured per-million-token prices, not billing data.
- Quality, cost and latency objectives rank only the measurements the caller supplies;
  the service does not invent model benchmarks.
- Locality is configuration, never inferred from a URL; an operator must set it
  correctly for a remote provider.
