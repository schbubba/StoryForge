# Accessibility verification report

Date: 2026-12-23
Branch context: `feat/974-976-977-978-979-quality-ops` from `45dd830`.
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

## Remaining manual checks and limits

These checks were not performed in this environment and must not be treated as
recorded evidence:

- **Screen-reader walkthrough.** No screen-reader session (NVDA, JAWS or
  Windows Narrator on Windows; VoiceOver on macOS/iOS; TalkBack on Android) was
  run. Automated roles, names and axe rules are not a substitute for a recorded
  screen-reader walkthrough. Owner: UI maintainer. Follow-up: record the
  tool/browser/OS and results before relying on a full WCAG conformance claim.
- **Full manual keyboard-only walkthrough.** Automated assertions cover the skip
  link, dialog focus return, a required-field alert and focus visibility, but a
  person did not step through every builder, operations, approvals and settings
  control with the keyboard only. Owner: UI maintainer.
- **Text zoom.** Browser text zoom at 200% was not checked independently;
  responsive widths and relative units are covered by the automated overflow
  test. Owner: UI maintainer.
- **Physical devices.** Android and iOS device verification is out of scope for
  this report and tracked separately by #980.

This report does not claim legal compliance certification. It records the
automated evidence obtained on the date and environment above.
