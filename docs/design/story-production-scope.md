# Story-production scope decision

- **Date:** 2026-12-23
- **Owner:** Repository owner
- **Issue:** #989
- **Status:** Decided and implemented
- **Approval evidence:** Owner decision recorded for #989 on 2026-12-23: select
  Option 3, archive or remove story packages from the default distribution while
  preserving compatibility notes.

## Context and buyer evidence

Revision 2 of the valuation report marked story production as conditional scope.
The repository contains no signed buyer commitment, paid pilot or customer
pipeline that requires story production in the core product. The existing
short-drama packages are validated workflow examples built from general
platform step types. They are not a story domain in the host.

The `short-drama-production` package needs image, speech, music and effect
engines plus ffmpeg for a full run. That full media run is not verified. The
automated suites use fake media engines, and fake engines do not produce real
generative video or effects. Core 1.0 scope remains the workflow builder,
organizations and general workflows.

## Options considered

1. Keep the story packages as optional examples, with no core 1.0 claim and the
   fake-engine limits documented.
2. Fund a separate optional story-production milestone with story routes and UI
   plus real effect and video engines, defined exit criteria and a separate
   estimate.
3. Archive or remove the story packages from the default distribution while
   preserving compatibility notes.

## Chosen option

The owner selected **Option 3** on 2026-12-23.

The two short-drama packages moved from `workflows/` to `archive/workflows/`:

- `short-drama-episode@1.0.0`
- `short-drama-production@1.0.0`

Their package identities, versions, models, steps and files are unchanged. The
default `workflows/` directory now ships five general packages: `example-story`,
`statement-of-work`, `freelancer-onboarding-kit`, `evaluate-retry-example` and
`workflow-idea-research`.

The package scripts copy only `workflows/`, so new default distributions do not
include the archived story packages. Background research in Revision 2 §10.1
and the missing engine work support this decision; no claim is made that the
archived packages have zero future value. If story production is funded later,
create separate scoped issues or a milestone with estimates and acceptance
evidence before implementing story-domain routes or real effect/video engines.

## Scope boundary

- Core 1.0 covers the workflow builder, organizations and general workflows.
- Story production is separate and out of scope for core 1.0. No story-domain
  routes or story-domain concepts are added to the host by this decision.
- General platform step types such as `media.generate`, `timeline.build`,
  `timeline.render` and `human.approval` remain available to packages.
- The archived production package is not evidence of real generative video or
  effect capability. Fake test media engines must not be described as real
  video or effects production.

## Compatibility and migration

- The archived package identities and versions stay the same. Existing package
  references, stored run snapshots and data need no migration.
- Existing installations that already have either short-drama package under
  `workflows/` keep it during upgrade: the installer preserves directories from
  the previous version's `workflows/` that are absent from the new version's
  `workflows/`. New installations do not receive the archived packages.
- To use an archived package in the console host from the source tree, pass
  `--workflows archive/workflows` to `workflow list`, `workflow validate` or
  `workflow run`. An operator can also copy an archived package directory into
  an installation's `workflows/` directory or an organization package directory.
- The default workflow discovery, API catalog and package validation report only
  the five default packages. Loader and validation tests cover both the default
  set and the archived packages when loaded from `archive/workflows`.

## Consequences

- README, package documentation, architecture, workflow design notes, install
  and upgrade documentation, roadmap and valuation context reflect the archived
  status and the core 1.0 boundary.
- No new story-production milestone, real effect or video engine, story route or
  full episode run is added here.
- The historical package READMEs state that the packages are archived and that
  their media steps depend on engines and fake test doubles.
