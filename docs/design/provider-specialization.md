# Provider specialization research

Status: research and design only. This report adds no metadata, route, schema
field or selection behavior. It answers issue #301.

## 1. Summary

StoryForge describes what a provider can technically do: operations, routes and
wire features such as `streaming` or `tool_calling`. Selection filters on those
features and ranks with caller-supplied measurements. Nothing describes the work
a provider or model is good at, and there is no place for StoryForge's own
measured results.

The recommendation:

1. Keep specialization out of `integration.yaml` schema version 2. A definition
   describes wiring, not quality claims.
2. Keep provider claims in a separate catalog keyed by provider and model, and
   label each entry as unverified.
3. Keep evaluated results in separate, append-only records. Never merge the two.
4. Express a domain need as a preference. Capability, locality, authorization
   and budget checks still run first.
5. Build this only when two or more eligible models serve the same operation and
   the choice has a measured effect.

## 2. Definitions

| Term | Meaning | Today |
|---|---|---|
| **Technical capability** | A wire operation or feature, such as `chat` or `structured_output`. | Implemented. |
| **Provider-declared specialization** | A domain or task a vendor claims to serve well. A claim, not evidence. | Not modelled. |
| **Evaluated specialization** | StoryForge's measurement of a model on a task, with a suite, metric and date. | Not modelled. |
| **Workflow requirement** | A domain or quality need a stage or run expresses. | Not modelled. Workflows declare platform capabilities only. |

A capability answers "can the request be sent?" A claim answers "what does the
vendor say it is good at?" An evaluation answers "what did we measure, on which
task, when?" A requirement answers "what does this step need?"

None of the last three may weaken the first. A model that cannot accept a tool
call is not eligible, however good a vendor claims it is at code.

## 3. What exists today

### 3.1 Definitions describe wiring

`src/inference/integrations/definition.py` defines `IntegrationDefinition` with
`schemaVersion`, `kind`, `id`, `name`, `description`, `version`, `adapter`,
`protocol`, `endpoint`, `auth`, `capabilities`, `config`, `unsupported` and
`media`. `_Strict` sets `extra="forbid"`, so an unknown key is a load error.

`capabilities` holds `Capability` records with an `id` and, where needed, a
`method` and `path`. It names operations, not strengths. `unsupported` records a
feature the integration does not carry. It is a limit, not a domain claim.

`src/inference/integrations/loader.py` validates the tuple with
`_check_capabilities`, hashes each file into `LoadedIntegration.digest` and the
set into a catalog digest with `_catalog_digest`. A new field would change the
digest and `schemas/integration.schema.json`.

`docs/design/declarative-integrations.md` §12.1 says the adapter owns capability
advertisement, so a definition cannot claim what the adapter cannot support. No
adapter can verify a domain claim.

### 3.2 Model metadata is raw

`src/inference/contracts/models.py` gives `ModelInfo` a `metadata: dict[str,
Any]` field for values the adapter does not map. §12.2 says model-level
differences are model data, not definition data. This suits tags an API returns,
not a taxonomy or evidence.

### 3.3 Capabilities are an open set

`src/inference/contracts/capabilities.py` has 13 known identifiers
(`text_generation`, `chat`, `streaming`, `structured_output` and others), and
`CapabilitySet` preserves unknown ones. Good precedent for a taxonomy: validate
the syntax, not the vocabulary.

### 3.4 Selection is filter and rank

`src/inference/services/model_selection.py` excludes a model when a required
capability is missing, when locality, context window or hardware fit fails, or,
under the quality objective, when the model is unscored or below
`min_quality_score`. Every score component is written to
`SelectionCandidate.reasons`.

`src/inference/contracts/requests.py` defines `ModelSelectionCriteria` (required
capabilities, locality, context window, preferred models and providers,
hardware fit, `objective`, `model_scores`, `min_quality_score`). `ModelScore`
carries `quality`, cost and `latency_ms`.

The service never invents a value; the caller supplies measurements.
`/v1/inference` accepts `selection`; the workflow step path does not.

### 3.5 Workflow requirements are platform capabilities

`dotnet/src/StoryForge.Core/Workflows/WorkflowCapabilities.cs` lists nine
platform capabilities: `text-generation`, `validation`, `templating`,
`deterministic-transform`, `media-generation`, `media-render`, `evaluation`,
`approval` and `packaging`. A package declares them under
`requirements.capabilities`. `WorkflowPackageValidator` (near line
419) reports `package.capability-missing` when a step needs one that is not
declared.

`docs/design/architecture.md` §8.3 describes a target in which the host sends
the capability list and an optional policy. The current wire contract does not
carry that: `WorkflowStepRequest` in `src/inference/workflow/contracts.py` has
optional `provider` and `model` pins and no selection, capability list or
policy.

The gap: no place for a vendor claim, a measured result, a stage-level domain
need, or a selection reason that names either of them.

## 4. Where the metadata should live

| Option | Where | Strength | Problem |
|---|---|---|---|
| A. In the definition | New `integration.yaml` fields | One reviewed, hashed file | Wiring is not quality; claims are unverifiable; the hash moves for prose; specialization is per model |
| B. Separate catalog | Files keyed by provider and model | Schema v2 stays stable; reviewable as data | A second catalog to load and ship |
| C. Model metadata only | Provider tags in `ModelInfo.metadata` | No new file | Only what the provider returns; no curation; no evidence |

**Recommendation: option B, split into two stores.** A **claim catalog** holds
provider declarations, versioned and labelled `declared` with a source and a
date. An **evaluation store** holds measured results, append-only, each record
naming a suite, a metric and a run.

A claim and an evaluation may share a subject and a domain id, never a record.

Option A is rejected because version 2 has one meaning: what the adapter sends.
§12.1 already decided that a definition cannot claim what the adapter cannot
support. Option C is rejected as the only store because a provider with no tags
would have no entry, and raw provider text must not be trusted.

## 5. Domain taxonomy

A fixed enum would hard-code industries. Use namespaced, open identifiers:

```text
domain:creative-writing/fiction/short-drama
domain:software/backend/dotnet
domain:healthcare/clinical-documentation
task:summarization/long-document
language:de
```

- Three axes: `domain:`, `task:` and `language:`. Do not mix them in one id.
- A slash-separated path is a scope. `domain:creative-writing/fiction` covers
  its children.
- Validate syntax and maximum depth, not vocabulary. An unknown id is data, not
  a load error.
- Keep a small curated registry of recommended ids. It is documentation, not a
  closed enum. An entry may name several ids; do not count a broad id and its
  child twice.

## 6. Degrees without false precision

Avoid one `0.0-1.0` score; it looks measured when it is not. Use two shapes.

A **declared claim** gets a coarse level: `primary` (the vendor presents this as
a main use), `secondary` (it says it is supported) or `incidental` (it appears
in an example or tag). Each claim also carries `source`, `observed_at` and an
optional `quote`. There is no numeric weight.

An **evaluation** carries a metric and direction, a value and unit, a sample
size, a suite version, a confidence interval or coarse level, the harness commit
and the model version or date. Selection may use the measured value. It must not
turn a declared level into a number. A claim may order two candidates only when
no evaluation exists, and the reason must say `declared`.

## 7. Evaluation evidence

Proposal for one record:

```yaml
evaluation: ev_01J...
subject: {provider: openai, model: gpt-4.1-mini, observed_at: 2026-12-12}
task: task:summarization/long-document
suite: storyforge-eval/summarization@3
metric: judge.score
value: 0.82
sample_size: 60
confidence: {kind: interval, low: 0.76, high: 0.88}
harness_commit: 4824ab9
provenance: evaluations/2026-12-12/summarization.jsonl
```

- Evidence is append-only. A correction adds a record with `supersedes`.
- The subject names the model and the date. A model can change behind a stable
  id, so freshness matters.
- Read evidence only when the task and subject match, the record is not
  superseded, and it is not older than a configured age.
- The selection reason names the evaluation id, so a caller can audit the
  choice. A stale record is not evidence: report it as `stale` and ignore it.

`ModelScore` already carries a caller-supplied `quality` value, and
`min_quality_score` already excludes unscored models. An evaluation store can
feed that value. Keep the wire contract unchanged in slice one: the caller
resolves evidence into `model_scores`.

## 8. Workflow requirements and orchestration

A stage should be able to say "prefer a model that is strong at short-drama
dialogue" without naming a provider.

1. **Host or project policy first.** Put the preference in run options or host
   settings. No package schema change is needed.
2. **Package declaration later.** Add an optional block, for example:

   ```yaml
   requirements:
     specialization:
       prefer: [domain:creative-writing/fiction/short-drama]
       min_evidence: evaluated
   ```

   This is a proposal for a later schema version. It does not exist today.

Rules:

- Capability, locality, authorization and budget checks run first.
- A preference affects rank, not eligibility. Only an explicit
  `required_specialization` could exclude, and it should be rare and loud.
- A package cannot force a provider. The runtime selects and records provenance.
- The step contract needs an optional selection block before the runtime can act
  on a package preference. `WorkflowStepRequest` has none today.

The order is capability filter, then locality and privacy, then authorization and
budget, then domain preference and evidence, then rank with reasons. Provenance
records the provider, model and evidence id.

## 9. Preference, fallback and quality thresholds

- Reuse `preferred_providers`, `preferred_locality`, `preferred_models`,
  `objective` and `min_quality_score`. Specialization is another soft signal and
  no new selector. Do not add a weaker domain floor.
- Fall back only inside the eligible set, under the same hard constraints. The
  run record must name the reason. Do not silently swap a cloud provider for a
  local one, or the reverse, on a sensitive domain.
- A claim may order unmeasured models only when the caller asks. It is never
  enough to cross a quality threshold.

## 10. Safety, privacy and regulatory notes

- Specialization is not certification, accreditation or authorization. A
  healthcare claim does not make a model suitable for clinical use.
- Do not send prompts, project content or evaluation samples to a vendor to get
  metadata. Read public documentation, or use data the owner has.
- A sensitive-domain preference needs an explicit host policy and, for
  production work, a human approval.
- Record the source of a claim and drop a claim with no source at load. A
  licence or residency constraint belongs with the claim; it can exclude a model
  even when the capability matches.
- Evaluation data can contain project content. Store metrics, ids and hashes,
  not raw prompts, unless the owner opts in.

## 11. Dependencies

- Integration catalog and model registry: identity, catalog digest, adapter
  ownership, `ModelInfo.metadata` and freshness.
- Configuration resolution and workflow definitions: overrides, validation and
  `requirements.capabilities`.
- Selection, wire contract and generated client: a new field needs
  `openapi.json`, the C# client and the OpenAPI drift gates.

## 12. Incremental path and criteria

**Phase 1 — read-only claim catalog.** A versioned data file and a validating
loader, loaded at startup. No selection use, route or schema change.

**Phase 2 — selection reasons from claims.** An optional preference on
`ModelSelectionCriteria`, ranked with a small visible bonus. Every reason names
the claim. Tests prove a capability failure still wins.

**Phase 3 — evaluation store.** Append-only records, resolved into `model_scores`
outside the request path. A tool reports coverage and freshness.

**Phase 4 — workflow requirement.** A run option first, then the package schema
when a second package needs it. Add the selection block to `WorkflowStepRequest`
and regenerate `openapi.json` and the C# client.

Start phase 1 only when at least two eligible models serve the same operation,
the choice changes quality, cost or latency in a way users notice, and at least
one measured evaluation exists, or the owner accepts claims alone. If not,
defer: the current capability filter and supplied scores are enough.

## 13. Alternatives and risks

- **Vendor tags only**, **one score per provider** or **a closed enum**: cheap
  but too coarse, unstable or slow to extend.
- **Automatic substitution** can change quality and privacy without consent.
- **Claim inflation**, **stale evidence**, **taxonomy sprawl** and
  **certification creep**: label claims, date records, keep a registry and say
  that a label is not compliance.

## Open questions

1. Repository, data directory, or both for the claim catalog?
2. Claim key: `provider:model`, or provider with model patterns?
3. Export evaluation records between installs, or keep them local?
4. Default freshness window: 30, 90 or 180 days?
5. Package schema, or run options only, for a domain preference?
6. Does `min_evidence: evaluated` exclude a model, or only rank it last?
7. Who approves a sensitive-domain preference: owner, project or host policy?
