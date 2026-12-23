# Contributing to StoryForge

StoryForge is proprietary software. See [LICENSE](LICENSE), [NOTICE](NOTICE)
and the [provenance and IP register](docs/provenance.md). No open-source licence
is granted for the project.

## Policy status and owner decision

On 2026-12-23 the repository owner approved the policy direction for issue
#981: a proprietary, all-rights-reserved outbound licence; CLA-style
contribution terms; no open-source licence; and written contribution and IP
guidance with a provenance register.

This document records that project policy and draft CLA-style terms. It is not
legal advice. Qualified counsel must review and finalise the terms, the
copyright notice and the contribution agreement before external contributions
are accepted or the project is distributed under these terms. Legal review is
pending; see the sign-off record and open risks in
[docs/provenance.md](docs/provenance.md).

## Before you contribute

- External contributions are not accepted until a written contribution
  agreement is agreed with the repository owner or authorised maintainer.
- Use the repository's private owner or maintainer channel to request the
  agreement and discuss a proposed contribution. Do not assume a pull request
  or issue is acceptance of a contribution.
- Follow [AGENTS.md](AGENTS.md) and the branch and pull-request workflow in
  [the inference service README](docs/inference-service.md#branch-and-pull-request-workflow).
- Do not include secrets, credentials, personal data, private contracts or
  third-party confidential material in issues, pull requests, commits, tests,
  assets or documentation.

## Contribution and IP terms (CLA-style policy)

These terms are the project's draft contribution policy, subject to owner and
legal finalisation in a signed written agreement.

1. **Scope.** "Contribution" means code, documentation, workflow content,
   models, tests, images, icons, brand assets, data or other material you
   submit to this repository. "Project owner" means the copyright holder of
   the StoryForge repository.
2. **Copyright and licence grant.** You retain copyright in your original
   Contribution unless a separate written assignment says otherwise. To the
   extent permitted by law, you grant the Project owner a perpetual,
   worldwide, non-exclusive, royalty-free, irrevocable licence to use,
   reproduce, modify, prepare derivative works of, distribute, sublicense and
   commercially exploit the Contribution in any form, and to license it under
   proprietary terms. The Project owner may also ask you to sign a separate
   copyright assignment or contributor agreement.
3. **Your representations.** You represent that you are the author of the
   Contribution or have sufficient rights to grant these terms; that the
   Contribution does not knowingly infringe third-party rights or breach an
   employment, contractor or confidentiality obligation; and that you will
   disclose any third-party material, licence, attribution or restriction
   before submission.
4. **Employer and contractor rights.** If your employer, client or another
   party may own or claim rights in the Contribution, obtain their written
   permission or an appropriate assignment before submitting it.
5. **AI-assisted content.** If you use an AI assistant, code generator or
   other automated tool, disclose the tool and how it was used in the pull
   request or contribution record. You remain responsible for the Contribution,
   for checking that it is original or properly licensed, and for removing
   third-party, confidential or personal material. AI-assisted output is not
   automatically acceptable and does not transfer third-party rights.
6. **Third-party material.** Do not add third-party code, assets, data,
   models or specifications without prior written approval. Approved
   third-party material must keep its required notices and be recorded in
   [NOTICE](NOTICE), [the provenance register](docs/provenance.md) and the
   [supply-chain licence policy](docs/supply-chain/README.md). Do not add a
   dependency whose licence is not allowed by
   [docs/supply-chain/licence-policy.json](docs/supply-chain/licence-policy.json)
   unless an exact approved exception is recorded.
7. **No obligation to accept.** The Project owner may review, edit, reject or
   remove any Contribution. Acceptance of a pull request does not by itself
   grant rights beyond a signed contribution agreement.
8. **Security and private data.** Do not report vulnerabilities or share
   credentials or personal data in public issues or pull requests. Contact
   the repository owner privately through the repository's private channel.

These terms are a project policy draft, not a completed legal agreement. The
Project owner and legal counsel must finalise the agreement, any copyright
assignment and the copyright holder's legal name before external contributions
are accepted.

## Compatibility, changelog and documentation

Every pull request follows the [compatibility policy](docs/compatibility.md)
and records its effect:

- Add user-visible, contract, package-schema, configuration, migration,
  backup-format or deprecation changes under `## Unreleased` in
  [CHANGELOG.md](CHANGELOG.md). The policy lists the changelog sections and
  [CHANGELOG.md](CHANGELOG.md) has the release-entry template.
- Check the compatibility checklist in
  [docs/compatibility.md](docs/compatibility.md#compatibility-checklist-and-tests)
  before pushing. A contract change updates the code constant, OpenAPI
  documents, generated clients, affected docs and changelog together.
- Run `python scripts/check_docs_links.py` and the Ruff check after adding or
  moving documentation. The Ruff CI job runs the link check and the Python
  tests check the contract document against the code.
- Keep current guides in the [documentation index](docs/README.md) and mark
  historical or design-only material clearly instead of mixing it with current
  operating steps.

## Browser end-to-end tests

Browser tests live in `ui/e2e/` and run against a real loopback .NET host with
the deterministic mock inference runtime. They never call a provider, the
internet or a real user account. Run them after building the UI and host:

```bash
dotnet build dotnet/src/StoryForge.App/StoryForge.App.csproj -c Release
cd ui
npm ci
npx playwright install chromium
npm run build
npm run typecheck:e2e
npm run test:e2e
```

The harness starts fresh temporary data, documents the test-only owner account
and stops every process when the worker finishes. Use `E2E_PYTHON` to select the
Python executable, `E2E_HOST_DLL` to point at a built `StoryForge.App.dll`, and
`E2E_KEEP_TEMP=1` to keep temporary data and logs while debugging. Tests run with
one worker, no retries and Chromium only. Browser traces and screenshots are
disabled so raw tokens and login credentials are not stored in failure artifacts;
tests also redact one-time tokens and avoid raw token assertion operands. Never
commit `ui/test-results/` or real secrets. The suite
covers setup, sign-in/logout, organizations and service identities, workflow
builder authoring, project runs/approvals/artifacts/export and operations,
including failure paths, plus automated WCAG 2.2 AA axe scans and keyboard/focus
checks. It does not prove live provider quality, media rendering, performance
or a manual screen-reader walkthrough. The `Browser E2E` CI job runs the same
suite on Linux and uploads any files under `ui/test-results/` on failure for
seven days. See
[`ui/README.md`](ui/README.md) for harness details.

## Maintainer handover and support

Current ownership roles, the release ownership checklist, incident escalation,
external account and key continuity, and known risks are in
[docs/handover.md](docs/handover.md). Support severity definitions, triage and
internal response targets are in [docs/support.md](docs/support.md). Both are
internal planning documents, not a contractual SLA.

## Pull requests

For authorised contributors, keep changes focused on the linked issue. Run the
relevant tests and checks described in [AGENTS.md](AGENTS.md). Every change
needs an independent review before commit or push, and the PR must wait for the
required CI checks. Preserve existing third-party notices, compatibility
identifiers and provenance records. Update [docs/provenance.md](docs/provenance.md)
when a change adds an asset, dependency, provider/model definition or other
material with licence or provenance relevance.
