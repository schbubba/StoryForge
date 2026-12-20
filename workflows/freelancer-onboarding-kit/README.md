# Freelancer client onboarding kit

A declarative workflow package that turns a short product brief into a sellable
freelancer onboarding kit: six coordinated client documents, a review and
revision pass, a visual identity, an SVG cover, a README, a human approval and
one downloadable zip archive.

## Product

- `01-welcome-guide.md`
- `02-discovery-questionnaire.md`
- `03-client-information-worksheet.md`
- `04-scope-and-expectations.md`
- `05-communication-and-feedback-guide.md`
- `06-project-kickoff-checklist.md`
- `cover.svg`
- `README.md`
- `manifest.json` (file names, SHA-256 hashes and byte lengths)

## Steps

| Step | Type | Purpose |
|---|---|---|
| `plan` | `plan.generate` | Product definition: title, promise, sections, voice and design direction. |
| `draft` | `plan.generate` | Writes the six documents as one coordinated set. |
| `review` | `plan.generate` | Editorial review for contradictions, gaps, duplication and unclear instructions. |
| `revise` | `foreach.generate` | Revises each document with one model call per document. |
| `collect` | `data.collect` | Assembles the per-document revisions into one document set. |
| `validate` | `text.validate` | Checks every document for 160 to 220 words and no external content. |
| `promo` | `text.generate` | Writes short sales copy, only when `review.plan.score >= 4`. |
| `design` | `plan.generate` | Palette, fonts and layout rules. |
| `cover` | `text.generate` | Self-contained 1200x1600 SVG cover. |
| `sanitize` | `svg.sanitize` | Removes external SVG references and maps web fonts to generic families. |
| `readme` | `text.generate` | Buyer-facing README. |
| `approval` | `human.approval` | Pauses the run for a person to approve the revised documents, sanitized cover and README. A change request runs `revise` again, then `cover`, `sanitize`, `readme` and the approval. |
| `bundle` | `bundle.package` | Zips the documents, sanitized cover, README and manifest. |

The review uses `plan.generate` with a review prompt and the package
`qa-review` model, so later steps read `review.plan`. `text.review@1.1.0` can
also review a `documents` input, but returns a `result` object. The revision
uses `foreach.generate`, so each document gets its own model call and the
output stays inside one context window. `data.collect` turns the `{id, text}`
results into the collected document shape that `text.validate`, `readme` and
`bundle.package` read.

`sanitize` runs after `cover` and before `bundle`. It rewrites an external font
reference instead of failing the run, so the packaged `cover.svg` stays
self-contained. Its `replacements` output lists each rewrite.

`promo` is a side step. Its `when` expression reads the review score. A score
below 4 marks the step `skipped`, writes a `step.skipped` event and does not
block the rest of the run. The package owns every prompt, model and step; the
platform supplies only generic step types.

## Run

```bash
StoryForge.App workflow validate --workflows workflows/freelancer-onboarding-kit
StoryForge.App workflow run --id freelancer-onboarding-kit --version 1.0.0 \
  --workflows workflows/freelancer-onboarding-kit \
  --inputs workflows/freelancer-onboarding-kit/examples/brief.json \
  --project <projectId> --provider lmstudio --model <model-id> --out ./out --data ./data
StoryForge.App workflow approve <run-id> approval --decision approved --data ./data
```

`draft` asks for up to 16384 output tokens and the cover step asks for 16384.
The per-document revision asks for 8192. Use a model with a large output limit.
If your model is smaller, lower `maxTokens` on `draft` and accept shorter
documents, or split the step. A provider with a low token-per-minute limit can
reject the draft request because the prompt and the output budget count
together. Lower `maxTokens` or use a provider with a larger limit.

The run pauses at `approval`. The approval covers the revised documents, the
sanitized cover and the README. It receives the same three values that `bundle`
packages: `collect.result`, `sanitize.svg` and `readme.text`. The run page and
the CLI show the approval prompt and these input names. The bundle cannot
include a file the approval did not name. A change request runs `revise` again;
`cover` depends on `revise`, and `readme` depends on `collect`, which depends on
`revise`, so both run again with `sanitize` before the run pauses at the
approval again. Run the approve command. It records the
decision and resumes the remaining steps. The final `bundle` output is a zip artifact
reference; read `path` from the output and open it under the runtime artifact
root (`<artifact root>/<path>`). The `manifest` output lists every bundled file
and its hash. Its `fileCount` counts the bundled content files only. It does not
count `manifest.json` itself, so the zip has one more entry than `fileCount`.
