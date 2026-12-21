# Declarative agent configurations

Status: research and design only. This document adds no code, schema field or
runtime behavior.

## 1. Summary

Text steps in a workflow package hold their prompts inline. Each text step
holds an optional `system` prompt and a required `template` in `config`.
Several steps in the repository use the same role with a copied or slightly
changed system prompt.
The prompts are prose, so they sit inside YAML block strings.

The proposal is a named **agent profile** inside a package: one Markdown file
with YAML front matter, for example `agents/script-reviewer.md`. The front
matter holds a few strict identity fields. The Markdown body is the system
prompt. A step uses it with `agent: agents/script-reviewer.md` instead of an
inline `system` string.

The recommendation:

1. Keep agent profiles inside the package, as package content with relative
   paths. Do not create a global or runtime-side agent registry.
2. Use Markdown and YAML front matter. The package rules already allow `.md`
   files, and prompts are mostly prose.
3. Resolve the profile in the C# conductor. The Python runtime, the step wire
   contract and `openapi.json` do not change.
4. Keep model, provider, tool and sampling settings out of agent profiles. They
   stay outside the package or on the step contract.
5. Limit v1 to the system prompt. The step keeps its `template`, ports, models
   and `format`.

## 2. Definitions

| Term | Meaning |
|---|---|
| **Agent profile** | A named role plus its system prompt, stored as a Markdown file with YAML front matter inside a package. |
| **System prompt** | Text the runtime sends as the system message before the user prompt. Today it is `config.system`. |
| **User template** | The step's `config.template`. It binds step inputs and configuration values through `{{name}}` placeholders. |
| **Package** | One portable workflow directory with `workflow.yaml`, model files and, with this design, optional agent files. |

An agent profile is not an autonomous agent. It has no loop, memory, tools or
goal. The workflow package defines the step plan: dependencies, optional `when`
conditions and bounded `evaluate` retry routing. The profile names the role and
the instructions for one or more steps. It does not decide when a step runs or
which provider serves it.

## 3. What exists today

### 3.1 Prompts live in the manifest

The text step types declare an optional `system` configuration value:
`text.generate@1.0.0`, `plan.generate@1.0.0`, `text.review@1.0.0`,
`text.review@1.1.0` and `foreach.generate@1.1.0`. `text.validate@1.0.0` has no
system prompt and no user template. Each of the five listed types declares
`template`. Four of them declare `format`; `foreach.generate@1.1.0` returns
one text result per item and has no `format` field.

`workflows/short-drama-episode/workflow.yaml` shows the current shape. The
outline, draft and review steps each hold their own `system` text. `metadata`
on a step may hold `role: planning`, `role: generation` or `role: evaluation`,
but metadata is descriptive. The workflow design says metadata never changes
execution.

### 3.2 Markdown is already allowed in packages

`WorkflowPackageRules` allows `.yaml`, `.yml`, `.md`, `.markdown`, `.json` and
`.txt` files inside a package. It rejects other extensions. The loader reads
only `workflow.yaml` and the model files listed under `models:`. Other `.md`
files, such as a package `README.md`, are allowed but ignored.

`WorkflowPackageLoader` reads YAML with duplicate key checking. Unknown YAML
fields are rejected. `WorkflowStepValidator` rejects a configuration key the
step type does not declare. It checks `{{name}}` placeholders in `template`
only. Configuration values are strings today.

### 3.3 The run path passes system text through unchanged

`WorkflowRunSession` copies each step's configuration, fills contract defaults
such as `maxTokens`, and builds one `WorkflowStepRequest`. The configuration
dictionary goes to Python as-is.

Python `_text_step` in `src/inference/workflow/text_handlers.py` reads
`request.configuration.get("system", "")`. It adds that text as the system
message without rendering placeholders or reading a file. Only `template` goes
through `render_template` from `step_support.py`. `text.generate`,
`plan.generate`, `text.review` and the `foreach.generate` items all use this
same `_text_step` path. The runtime has no package files and no agent concept.

### 3.4 Snapshots and hashes already cover every file

`ProjectStorage` copies the whole package directory for a run snapshot.
`PackageContentHash` hashes every file below the package root in path order.
An edit to an agent file would change the package hash and appear in the
snapshot with no extra code.

### 3.5 The app API exposes step configuration

`WorkflowStepDto` includes `Configuration`, so package detail shows the inline
`system` string today. There is no agent field on package detail, step detail
or run records.

## 4. Proposed format

### 4.1 Agent file

An agent file lives in the package and uses YAML front matter. The front matter
starts on line 1 with `---` and closes with `---`. The body after the closing
line is the system prompt.

```markdown
---
schema: storyforge.agent/v1
id: script-reviewer
name: Script reviewer
description: Reviews an episode draft for continuity and pacing.
metadata:
  role: evaluation
---
You review a short-drama episode. Return JSON only.
Use the story context to check continuity and keep the brief in mind.
```

| Field | Required | Meaning |
|---|---|---|
| `schema` | Yes | Must be `storyforge.agent/v1`. |
| `id` | Yes | Lowercase slug, unique in the package. |
| `name` | Yes | Short display name. |
| `description` | Yes | One sentence on the role of the agent. |
| `metadata` | No | Same rules as workflow and step metadata: field-name keys, non-empty string values of at most 200 characters, at most 32 entries. |

The body is required and must not be blank. It is UTF-8 Markdown and becomes
the system prompt as written. The body is literal. Placeholders in the body are
not rendered, because the runtime renders only the user `template`.

### 4.2 Package manifest

The manifest lists agent files beside model files:

```yaml
agents:
  - path: agents/script-reviewer.md
```

A step uses the agent by package-relative path:

```yaml
steps:
  - id: review
    uses: text.review@1.0.0
    description: Review the draft against a short-drama rubric.
    agent: agents/script-reviewer.md
    config:
      rubric: Check clarity, character voice, continuity and pacing.
      format: json
      template: |
        {{rubric}}

        Draft:
        {{text}}
```

### 4.3 Rules

- A step sets `agent` or `config.system`, not both. Both at once is a
  validation error.
- `agent` is allowed only on step types that declare an optional `system`
  configuration value.
- The path is package-relative. It must be contained in the package and must
  end in `.md` or `.markdown`. Absolute paths and `..` segments are rejected.
- A listed agent file must exist, and the step reference must name a listed
  agent. A typo cannot reach a run.
- The agent file does not set `format`, `rubric`, `instruction`, `template`,
  `maxTokens`, a model or a provider. The step contract and the host own those.
- Unlisted `.md` files stay allowed. A package README is not an agent.
- The agent body is not rendered. Text such as `{{...}}` in the body stays
  literal and is not substituted.

## 5. Where it fits in the architecture

### 5.1 Package loader and validator

The conductor owns loading and validation. The change stays in
`StoryForge.Conductor` for the first phase:

- Add `WorkflowAgentDefinition` with `Path`, `Schema`, `Id`, `Name`,
  `Description`, `Body` and `Metadata` to `WorkflowPackage`.
- Add optional `AgentPath` to `WorkflowStepDefinition`, beside `When`.
- Add an agent loader that splits the front matter, parses it with the existing
  YamlDotNet settings and duplicate key check, and checks fields and the agreed
  size limit.
- Validate agents in `WorkflowPackageValidator` or a new
  `WorkflowAgentValidator`. Check path containment with
  `WorkflowPackageRules`, unique `id`, required fields, the `agent`/`system`
  conflict and the step-type `system` support. Reuse
  `WorkflowValidatorSupport.ValidateMetadata`.
- Add diagnostic codes, for example `agent.missing`, `agent.front-matter`,
  `agent.schema`, `agent.field`, `agent.empty` and `agent.conflict`.

The loader adds no execution and no file access outside the package. The
existing file allowlist already permits `.md`.

### 5.2 Run path

`WorkflowRunSession` resolves the agent body and puts it in
`configuration["system"]` before it builds `WorkflowStepRequest`. This is the
same place that fills contract defaults today.

- The Python runtime receives the same request shape. `text_handlers.py` and
  the generated C# client do not change.
- `openapi.json` does not change.
- The package snapshot already copies `agents/`.
- `PackageContentHash` already covers the agent file, so an edit makes a new
  snapshot and a new hash.
- The step record can carry the agent path and the SHA-256 of the agent file,
  so a run names the prompt that produced its output. The package hash already
  records the file indirectly. This detail is open.

### 5.3 Host API and UI

The host reads packages only through `WorkflowPackageLoader`, so the API adds
fields without new YAML parsing:

- `WorkflowPackageDetailDto` gains an optional `Agents` list with `Id`, `Name`,
  `Description`, `Path` and `Body` (or a separate read-only route).
- `WorkflowStepDto` gains an optional `Agent` path.
- `openapi.app.json` is updated with the new fields. This is an additive change
  to the app contract, not the inference contract.
- Package detail and the step editor can show the agent name and its prompt in
  place of the inline system text. The CLI `workflow validate` reports the new
  diagnostics without extra work.

Phase one can leave the API unchanged and resolve agents only in the
conductor. The UI fields follow when the package format is accepted.

### 5.4 What stays out

- No tool calls, function calls, memory, loops or autonomous decisions.
- No model, provider, temperature, token budget or credentials in an agent
  file. Provider choice stays outside package identity.
- No agent that calls another agent. Dependencies, conditions and retries stay
  in `workflow.yaml`.
- No shared agent catalog across packages. Packages stay portable and
  self-contained. Copying an agent file copies the role.
- No runtime-side agent registry. That would split prompt ownership between
  the host and Python and weaken the package snapshot.

## 6. Why Markdown with YAML front matter

| Option | Where | Strength | Problem |
|---|---|---|---|
| A. Inline `system` in the step | `workflow.yaml` | No schema change; one file per step | No reuse; long prose sits in YAML block strings; prompts are mixed with wiring |
| B. Separate agent YAML file | `agents/*.yaml` | Strict schema; same style as models | Prose must be a block scalar; long prompts are harder to read and diff |
| C. Markdown with YAML front matter | `agents/*.md` | Prose is the main content; small strict header; `.md` is already allowed; readable in Git and the UI | Needs a front-matter parser and clear delimiter rules |
| D. Global or runtime agent catalog | Inference service or data directory | Reuse across packages | Breaks package portability and snapshots; splits prompt ownership; Python must learn a new concept |

**Recommendation: option C.** Option A stays valid for a one-off system
prompt. Option B adds no value over C for prose. Option D conflicts with the
package boundary in `docs/design/declarative-workflows.md`.

## 7. Versioning and compatibility

- `storyforge.agent/v1` is a new schema id. It shares the same style as the
  workflow and model schema ids.
- This document recommends adding `agents` at the top level and `agent` on a
  step as optional fields in `storyforge.workflow/v2` (open decision 6).
  Packages that do not use them stay valid, and their hash and behavior do not
  change.
- A package that uses agents needs a conductor version that knows the fields.
  An older conductor already rejects unknown manifest fields, so the failure is
  loud, not silent.
- A changed agent body changes the package hash, the snapshot and the prompt
  for new runs. Runs already in progress use their snapshot.
- The format can add optional fields later without a new schema id. A new
  required field or a changed meaning needs `storyforge.agent/v2`.

## 8. Open decisions

1. **Declaration or discovery.** List agents under `agents:` like models, or
   let steps reference files and discover them? This document recommends the
   manifest list for consistency with `models:`.
2. **Reference key.** Use the package-relative path or the agent `id`? A path
   is consistent with models and step connections. An `id` hides the file name.
3. **Directory convention.** Require `agents/` or allow any package-relative
   `.md` path? A convention helps tooling; a free path is simpler.
4. **Role field.** Is `metadata.role` enough, or does the front matter need a
   top-level `role`? Metadata keeps one rule set.
5. **Literal body.** Confirm that v1 does not render placeholders in the
   system prompt. Rendering would need a Python runtime change.
6. **Schema version.** Keep the optional fields in `storyforge.workflow/v2` or
   bump the manifest schema to v3? This document recommends keeping v2.
7. **Size limit.** Set one limit for the file or separate limits for the
   front matter and body. The limit must include the front matter and prevent
   a huge prompt from bloating snapshots and requests.
8. **Provenance.** Store the agent path and file hash on each step attempt in
   v1, or rely on the package hash and snapshot? A step record field makes
   tracing direct.
9. **API shape.** Return the full agent body in package detail, return it
   through a separate read-only route, or return only the path and metadata
   until a UI needs the body?
10. **Step types.** Allow `agent` on any step type that declares `system`
    (recommended), or limit it to one-shot text steps and exclude
    `foreach.generate`?
11. **Default template.** Keep `template` on the step only (recommended), or
    let an agent file carry a default user template? Templates bind step ports
    and models, so the step is the natural owner.
12. **Shared agents.** Add a way to share agents across packages later, or
    keep copy-per-package for portability?

## 9. Incremental path and criteria

**Phase 1 — conductor only.** Add the front-matter loader, the package and step
fields, validation diagnostics and run-session resolution. Add focused loader
and run tests. Convert one package's `system` strings to agent files without
changing output. No Python, wire contract or OpenAPI change.

**Phase 2 — host API and UI.** Expose agents and the step `agent` field on
package detail. Update `openapi.app.json`, the generated UI types and the
package view.

**Phase 3 — later format extensions.** Default templates, shared agents or
other fields only when two packages need them. Tools or model hints need a
runtime and security design of their own.

Start phase 1 when at least one package repeats a role prompt across steps or
when inline system prompts are hard to review. If every prompt is short and
used once, inline `system` is enough.

## 10. Risks

- **Two places for prompts.** Inline `system` and agent files can drift.
  Allow both forms, but use an agent file for a shared or long role prompt and
  inline `system` for a one-off line.
- **Front-matter edge cases.** A missing closing line, a byte-order mark or
  leading blank lines can change parsing. The loader must fail with a named
  diagnostic and never guess.
- **Name overpromise.** "Agent" suggests autonomy and tools. The document uses
  "agent profile" and states the limits in the package documentation.
- **Prompt size.** A large Markdown file becomes part of every package
  snapshot and every request for a step that uses it. Set a size limit and
  test it.
- **Unlisted Markdown files.** Packages already allow README files. Only listed
  agents are parsed; other `.md` files stay documentation.

## 11. Related documents

- [Declarative workflow packages](declarative-workflows.md)
- [StoryForge target architecture](architecture.md)
- [Provider specialization research](provider-specialization.md)
