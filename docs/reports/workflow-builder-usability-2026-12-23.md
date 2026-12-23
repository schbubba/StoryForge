# Workflow builder usability walkthrough (2026-12-23)

This report records the #966 authoring walkthrough. The walkthrough traced the
real UI and controller paths, ran the focused component/controller tests and
the UI build, and checked the API error paths in source. Browser-level authoring
verification belongs to #973 and was not run in this walkthrough; the lead
records that evidence separately.

## Method

- Traced each task through `WorkflowBuilderPage`, the builder hooks and
  components, `workflowBuilderApi`, and the host builder endpoints.
- Ran `npm test -- --run src/pages/WorkflowBuilderPage.test.tsx
  src/pages/workflow-builder src/components/WorkflowBuilderStepEditor.test.tsx`
  and `npm run build` in `ui/`.
- Recorded findings only after reading the behavior in source or reproducing it
  in a focused test. No browser clicks or screen-reader session were performed
  here.

## Verification results

- Focused builder tests: 5 files, 42 tests passed.
- `npm run build` in `ui/`: passed (only the existing large-chunk warning).
- `python scripts/check_docs_links.py`: passed.
- `git diff --check`: clean.

## Tasks checked

1. Create a draft from a starter template.
2. Copy a visible published package into the active organization.
3. Import a package zip archive, including a failed import and retry.
4. Edit profile, models, workflow inputs, final outputs and steps.
5. Validate and inspect top-level and anchored diagnostics.
6. Start a draft test run with typed inputs, including validation and start
   failures.
7. Publish a version, including reserved-id and duplicate-version conflicts.
8. Inspect, refresh and export published versions.
9. Export a draft as a canonical package zip.
10. Delete a draft with confirmation, cancellation and failure recovery.
11. Use the builder in a read-only session.
12. Check keyboard/focus behavior of the builder dialogs and action controls.

## Findings and resolutions

### High: unsaved edits were discarded without warning when switching drafts

`openDraft`, `createDraft` and `importDraft` replaced the current draft without
checking for local edits. A user could lose work by clicking another draft,
creating a draft or importing an archive.

**Resolution:** the workspace now tracks the saved content baseline and reports
`hasUnsavedChanges`. The page guards draft replacement with a focus-managed
confirmation dialog, keeps edits when the user cancels, and warns on browser
refresh/close. The overview shows an **Unsaved changes** notice.
Files: `useBuilderWorkspace.ts`, `useBuilderDraftActions.ts`,
`useWorkflowBuilderController.ts`, `BuilderOverview.tsx`,
`WorkflowBuilderPage.tsx`. Tests cover cancel and discard in
`WorkflowBuilderPage.test.tsx`.

### Medium: stale version data could appear after switching drafts or changing the id

Version loads had no request generation guard, so a slower response from a
previous workflow id could replace the newer list. Editing the workflow id also
left the version list without saying which id it belonged to.

**Resolution:** version loads ignore stale responses, clear old data when the id
changes, and report the loaded id. The published versions panel now warns when
the draft id differs from the id of the displayed list and asks for **Refresh
versions**. Files: `useBuilderVersions.ts`, `BuilderPublishedVersions.tsx`,
`WorkflowBuilderPage.tsx`. Tests: `workflowBuilderController.test.tsx` and
`BuilderSections.test.tsx`.

### Medium: duplicate Save, Validate and Publish controls with different labels

The overview and the publish lifecycle section both rendered save, validate and
publish buttons, with different labels such as **Validate** and **Validate
draft**. This duplicated actions and made button names ambiguous.

**Resolution:** the publish lifecycle section is now guidance only and points
to the single set of actions at the top of the draft. It also explains the
read-only restriction. Files: `BuilderPublishLifecycle.tsx`,
`WorkflowBuilderPage.tsx`, `BuilderSections.test.tsx`.

### Medium: schema v1 could contain workflow inputs or final outputs without an immediate warning

The schema selector changed `draft.schema` directly; the conflict only appeared
after validation. **Resolution:** the profile card shows an immediate warning
when v1 still contains workflow inputs or final outputs and tells the author
how to fix it. Models and steps remain valid in v1; a test copies the shipped
v1 `example-story` package and confirms no v1 warning appears. File:
`BuilderProfileCard.tsx`; tests in `BuilderSections.test.tsx` and
`ui/e2e/workflow-builder.spec.ts`.

### Medium: draft test button was disabled with no project explanation

When projects existed but no project was selected, the start button was disabled
without explaining why. **Resolution:** the draft test section now displays
"Select an active project to start a draft test run." and the controller keeps
its defensive missing-project error. File: `BuilderDraftTestSection.tsx`; test
in `BuilderSections.test.tsx`.

### Low: import help omitted JSON and archive details

The import help said only YAML, Markdown and text files. **Resolution:** it now
lists YAML, Markdown, JSON and text files inside the archive and keeps the
existing zip guidance. File: `BuilderSidebar.tsx`; test in
`BuilderSections.test.tsx`.

### Edge-case coverage added for already-correct recovery paths

Focused tests now lock these existing behaviors:

- failed save keeps the edited draft and request id, then allows retry;
- failed import keeps the selected archive and allows **Try again** without
  replacing the current draft;
- draft-test start failure displays the error and refreshes validation
  diagnostics;
- delete confirmation can be cancelled, a failed delete keeps the draft, and a
  successful delete clears it while leaving published versions unchanged.

## Remaining limitations and recommendations

- **Concurrent draft writes:** resolved with strong draft ETags, `If-Match` on
  draft saves and a `412 Precondition Failed` response. The builder keeps local
  edits after a conflict and offers **Try again** to reload the latest saved
  draft; it does not merge edits. Covered by `WorkflowBuilderTests` and
  `WorkflowBuilderPage.test.tsx` and documented in `docs/workflow-builder.md`.
- **Browser authoring journey:** verified by the browser E2E job in #973 and the
  `ui/e2e/workflow-builder.spec.ts` journey.

## Files changed by this workstream

- `ui/src/pages/WorkflowBuilderPage.tsx`
- `ui/src/pages/WorkflowBuilderPage.test.tsx`
- `ui/src/pages/workflow-builder/BuilderDraftTestSection.tsx`
- `ui/src/pages/workflow-builder/BuilderOverview.tsx`
- `ui/src/pages/workflow-builder/BuilderProfileCard.tsx`
- `ui/src/pages/workflow-builder/BuilderPublishLifecycle.tsx`
- `ui/src/pages/workflow-builder/BuilderPublishedVersions.tsx`
- `ui/src/pages/workflow-builder/BuilderSections.test.tsx`
- `ui/src/pages/workflow-builder/BuilderSidebar.tsx`
- `ui/src/pages/workflow-builder/useBuilderDraftActions.ts`
- `ui/src/pages/workflow-builder/useBuilderVersions.ts`
- `ui/src/pages/workflow-builder/useBuilderWorkspace.ts`
- `ui/src/pages/workflow-builder/useWorkflowBuilderController.ts`
- `ui/src/pages/workflow-builder/workflowBuilderController.test.tsx`
- `docs/workflow-builder.md`
- `docs/reports/workflow-builder-usability-2026-12-23.md`
