# Accessibility verification report

Date: 2026-12-23; manual acceptance update: 2026-12-24; follow-up manual
checks: 2026-12-24.
Branch context: `feat/974-976-977-978-979-quality-ops` from `45dd830` for the
automated checks; `docs/manual-acceptance-1.0` from `ddc7fc8` for the manual
acceptance update; `docs/974-manual-accessibility` from `a86e11c` for the
follow-up manual checks.
Issue: #974 (verify and fix accessibility across the main web UI).

## Scope and method

Automated checks use `@axe-core/playwright` 4.14.1 with Playwright 1.66.1
(Chromium, headless) against the real .NET host and deterministic mock runtime
harness on a Windows (`win32`) host. The checks run in the existing **Browser
E2E** CI job through `ui/e2e/accessibility.spec.ts`.

The axe scan uses the WCAG 2.0/2.1/2.2 A and AA tags (`wcag2a`, `wcag2aa`,
`wcag21a`, `wcag21aa`, `wcag22aa`) and fails on `serious` or `critical`
violations. Pages are scanned in both light and dark colour schemes. Scanned
surfaces:

- workflow catalog and workflow detail
- workflow builder and the **Delete draft?** confirmation dialog
- projects list and project detail
- runs list and a run detail paused at a human approval
- approvals inbox with a selected pending approval
- operations today
- organizations page and the organization disable confirmation dialog
- settings page

Keyboard and responsive assertions in the same spec cover:

- the skip link as the first tab stop and focus moving to `#main-content`
- confirmation dialog labelling (`aria-modal`, accessible name), focus inside
  the dialog, and focus returning to the opener after Escape
- required-input validation shown through an accessible alert
- a visible focus outline on keyboard focus
- reduced-motion handling (`transitionDuration` is `0s` with
  `prefers-reduced-motion: reduce`)
- no horizontal document overflow at 320, 360, 768 and 1280 px widths on the
  main routes

## Results

All three accessibility Playwright tests pass:

- key pages and dialogs in light and dark themes: no serious or critical WCAG
  2.2 AA violations; moderate and minor impacts were not gated by the scan
- keyboard focus, dialog focus return, required-field alert, focus outline and
  reduced motion: pass
- narrow, tablet and desktop widths: no horizontal overflow on catalog, builder,
  projects, runs, approvals, operations, organizations or settings

`npm test` (72 files, 490 tests) and `npm run build` in `ui/` pass.

## Fixed findings

1. **Step reorder buttons — label in name (serious, workflow builder).**
   `StepHeader` buttons showed `Move up` / `Move down` while their accessible
   names were `Move step <id> up` / `Move step <id> down`, so the visible text
   was not part of the accessible name. The labels are now `Move up step <id>`
   and `Move down step <id>`, keeping the descriptive step context and including
   the visible text. Unit tests were updated for the new names.
2. **Deliverable and export lineage links — target size (serious, project
   detail).** Links in `.deliverable-versions` and `.export-lineage` rendered at
   21 px high, below the 24 px minimum target size. They now use inline-flex
   alignment with a 24 px minimum height. Both light and dark scans were rerun
   and pass.

## Manual acceptance walk (2026-12-24)

Environment: Windows workstation (`win32`), installed package
`storyforge-1.0.0-manual-win-x64` built from commit `ddc7fc8`, host UI on
`http://127.0.0.1:15180`; Microsoft Edge with an isolated temporary profile and
portable NVDA 2026.3.3 with Speech Viewer. This was an isolated temporary root
on an existing workstation, not a fresh machine or VM.

Observed in this walk:

- **Keyboard only.** Tab, Shift+Tab and Enter selected and opened a workflow
  package and created a project with a visible focus ring. In the workflow
  builder, clearing the workflow name and running **Validate** showed
  `Validation failed` and `package.invalid: workflow name is required.
  [workflow.yaml]`. In the **Delete draft?** dialog, Tab moved focus from
  **Delete draft** to **Cancel**, Escape closed the dialog and returned the focus
  ring to the opener, and the next Tab moved to **All diagnostics (1)**. In the
  **Disable Local organization?** dialog, Tab moved focus to **Cancel**, Escape
  closed it and returned focus to **Disable organization**.
- **NVDA Speech Viewer over Edge.** Captured banner and navigation landmarks and
  nav links; Workflows heading level 1, the 5-package button list and package
  detail heading level 2; Projects heading level 1, form labels and required
  Name edit, Projects table and project detail heading level 1 with the project
  sections navigation landmark and artifact count; Run heading level 1,
  Running state, **Cancel run**, Run sections navigation landmark, region
  headings and tables, and events `step.succeeded draft · attempt 1 · succeeded`
  and `run.succeeded`; workflow builder heading level 1 and the **Delete draft?**
  dialog text with Cancel and Delete buttons; Operations heading level 1 with
  the Operations sections navigation landmark; Approvals heading level 1,
  regions and empty states; Settings heading level 1, Settings sections
  navigation landmark and form controls; Organizations heading level 1,
  regions, required/protected fields and invitation role checkbox group;
  **Disable Local organization?** dialog text; zoom announcements 110, 125, 150,
  175 and 200% and back to 100%; Runs heading level 1, filters form and runs
  table; Projects list and project detail headings, landmarks, tables and one
  artifact version.
- **200% browser zoom.** Visually checked Organizations, Workflows catalog,
  Workflow builder (initial and opened draft), Runs list, Run detail, Approvals,
  Operations, Settings, Projects list and project detail. No horizontal page
  scrollbar or clipping was observed; the top navigation wraps to two rows and
  wide data tables scroll inside their scrollable regions. Zoom was restored to
  100%.
- **Heading representation note.** The Edge UIA tree exposes `h1`/`PageHeader`
  titles as `Text` rows, but NVDA announces them as `heading level 1`. Do not
  record a missing-heading finding from UIA alone.

No UI code changed during this walk. The axe and keyboard Playwright checks
above remain the automated evidence.

## Follow-up manual checks (2026-12-24)

Environment: Windows workstation (`win32`), host and UI built from commit
`a86e11c` and served on `http://127.0.0.1:15190` in local mode with a temporary
data directory, the deterministic mock inference runtime and the test approval
workflow fixture; Microsoft Edge with a fresh temporary profile and renderer
accessibility enabled, portable NVDA 2026.3.3 with Speech Viewer, and browser
zoom at 200% (restored to 100% afterwards). This was an isolated temporary data
set on the existing workstation, not a fresh VM or a Network-mode host.

Observed in this follow-up:

- **Keyboard only.** In the E2E approval workflow catalog form, ArrowDown
  selected the project and Enter on **Start run** with an empty required topic
  showed the `topic is required.` alert. In Operations **Queues**, Tab moved
  from the main content through the **Operations sections** navigation to the
  form; Enter on **Create queue** with an empty Name moved focus to Name and
  showed the native `Please fill out this field.` validation alert. Clearing
  **Workflow name** with the keyboard and running **Validate** showed
  `Validation failed` with diagnostic
  `package.invalid: workflow name is required. [workflow.yaml]`. In Approvals,
  selecting a pending approval moved focus to the review panel; Tab reached the
  **Open run** link and the decision radio group, Space selected **Approve**,
  ArrowDown selected **Reject**, and ArrowUp returned to **Approve** with a
  visible focus ring. In Settings, Tab reached **Create backup** in **Partial
  host backups** and Enter created a backup and showed the success status. In
  the **Delete draft?**, **Cancel this run?**, **Cancel this batch?** and
  **Disable Local organization?** dialogs, focus moved inside the dialog, and
  Escape closed the dialog and returned focus to the opener.
- **NVDA Speech Viewer over Edge.** Captured the **Operations sections**
  navigation landmark and the operations sub-tabs checked: Work items form
  fields, Queues form fields and required Name, **Decision inbox**, **Rules and
  failures**, **Calendars and time zone**, **Resources & reservations**,
  Integrations inbound receipts, **Operations reports** with its description,
  and **Definitions**. Also captured the builder validation alert
  (`Validation failed` / **All diagnostics (1)**), the TLS import alert
  (`Certificate action failed`), the **Partial host backups** region, the
  **Diagnostics** heading, and the **Delete draft?**, **Cancel this run?** and
  **Cancel this batch?** dialogs with their action button names.
- **200% browser zoom.** Visually checked the operations sub-tabs (including
  **Today**), Batches list and detail, Artifacts list and selected version
  detail (preview and review sections), lower Settings sections from Host
  settings through Application API and Data (including provider/connection
  error states, TLS import alert, partial backup list, full-instance backup
  facts and diagnostics filters), the workflow builder validation alert and
  draft delete dialog, the approval review panel, and the Run cancel, Batch
  cancel and organization disable dialogs. No horizontal page scrollbar or
  clipping was observed; wide tables and artifact previews scroll inside their
  own regions.

No new defects were found in this pass and no UI code changed. The axe and
keyboard Playwright checks above remain the automated evidence.

## Not manually exercised

- **Controls outside this pass.** Password change, API tokens, device access,
  provider/connection credential forms, service identities, agent dialogs and
  sign-in were not manually verified for keyboard, NVDA or 200% zoom in this
  pass. Automated accessibility tests cover the main routes and listed dialogs,
  not every one of these flows. Owner: UI maintainer.
- **Provider and connection normal-form validation.** The deterministic mock
  runtime returned a provider payload mismatch in this environment, so only
  the provider/connection error state was checked, not normal-form validation.
  Owner: UI maintainer.
- **Physical devices.** Android and iOS device verification is out of scope for
  this report and tracked separately by #980.

This report does not claim legal compliance certification. It records the
automated and manual evidence obtained on the dates and environment above.
