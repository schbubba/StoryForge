# Accessibility verification report

Date: 2026-12-23; manual acceptance update: 2026-12-24; follow-up manual
checks: 2026-12-24.
Branch context: `feat/974-976-977-978-979-quality-ops` from `45dd830` for the
automated checks; `docs/manual-acceptance-1.0` from `ddc7fc8` for the manual
acceptance update; `docs/974-manual-accessibility` from `a86e11c` for the
follow-up manual checks; `docs/974-manual-accessibility-controls` from
`0d6deb3` for the remaining-control manual checks;
`test/975-automated-accessibility` from `06a87e7` for the automated control
checks; `test/1010-accessibility-split` from `e9b2ecf` for the independent
control-area tests.
Issue: #974 (verify and fix accessibility across the main web UI).

## Scope and method

Automated checks use `@axe-core/playwright` 4.14.1 with Playwright 1.66.1
(Chromium, headless) against the real .NET host and deterministic mock runtime
harness on a Windows (`win32`) host. The checks run in the existing **Browser
E2E** CI job through `ui/e2e/accessibility.spec.ts` and
`ui/e2e/accessibility-controls.spec.ts`.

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

`ui/e2e/accessibility-controls.spec.ts` adds scans and keyboard checks for the
controls covered by the manual pass. Each control area runs as an independent
test, so one failure does not hide later coverage:

- sign-in page, required-password axe-scanned alert and wrong-password alert
  assertion
- settings panel light/dark scans and 200% zoom check, change password, API
  tokens, API token one-time panel and revoke dialog, device access, device
  pairing panel and device revoke dialog
- provider cards, provider key and endpoint validation alerts, pending provider
  key save, provider remove-key dialog, connection cards, connection create and
  credential controls, and the connection remove-credential dialog
- organization service identity create/save/rotate/revoke controls, agent
  create/save/rotate/disable/revoke controls, one-time token panels and
  confirmation dialogs

The controls spec uses a dedicated settings harness with its own runtime built
from the integration catalog (all providers disabled without credentials),
because the main deterministic runtime injects a mock provider and returns no
integration list. Other E2E specs do not start this extra runtime or host. The
new spec checks focus order, keyboard activation of buttons and checkboxes,
validation alert text, dialog focus and Escape focus return, light and dark axe
scans of the populated panels, representative validation alerts, one-time token
panels (including service identity and agent token rotation) and open dialogs,
and no horizontal document overflow or interactive controls outside the
viewport at a 640 px viewport representing 200% zoom on a 1280 px window.

Keyboard and responsive assertions in the original spec cover:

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

All twelve accessibility Playwright tests pass (three in
`accessibility.spec.ts`, nine in `accessibility-controls.spec.ts`):

- key pages and dialogs in light and dark themes: no serious or critical WCAG
  2.2 AA violations; moderate and minor impacts were not gated by the scan
- keyboard focus, dialog focus return, required-field alert, focus outline and
  reduced motion: pass
- narrow, tablet and desktop widths: no horizontal overflow on catalog, builder,
  projects, runs, approvals, operations, organizations or settings
- sign-in, settings password/API token/device controls, provider/connection
  controls and organization service identity/agent controls: no serious or
  critical WCAG 2.2 AA violations in light or dark themes, keyboard flows and
  dialog focus return pass, and no horizontal overflow or controls outside the
  viewport at 200% zoom

`npm test` (72 files, 492 tests) and `npm run build` in `ui/` pass.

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
3. **Provider model and action buttons — label in name (serious, settings
   providers).** Provider buttons showed `Inspect models` or `Reload models`
   (and pending labels such as `Saving…`, `Removing…`, `Verifying…`,
   `Updating…`, `Loading models…`, `Loading…` and `Unloading…`) while their
   accessible names were `Show models for <id>` or the idle action name, so
   the visible text was not part of the accessible name. The accessible names
   now include the visible text and the provider or model id in both idle and
   pending states. The affected unit tests were updated, a pending-label test
   was added, and the new Playwright spec scans the pending provider key save
   state and representative validation alerts; the checks pass.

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

## Remaining-control manual checks (2026-12-24)

Environment: Windows workstation (`win32`), host and UI built from `0d6deb3`
in an isolated worktree and served in Network mode on
`https://127.0.0.1:15192` with a temporary data directory and SQLite
database. The inference service was the real `inference.main:app` runtime on
`http://127.0.0.1:18191` with no injected providers, because the mock runtime's
injected providers made the host return `integrations: null` and prevented
normal provider and connection forms. Microsoft Edge with a fresh temporary
profile and renderer accessibility enabled, portable NVDA 2026.3.3 with Speech
Viewer, and browser zoom at 200% (restored to 100% afterwards). This was an
isolated temporary data set on the existing workstation, not a fresh VM or a
physical device.

Observed in this pass. Unless noted below, the controls were exercised with
keyboard focus and Enter or Space where applicable, while the page structure,
fields, alerts and dialogs were captured in NVDA Speech Viewer:

- **Sign-in (keyboard, NVDA).** Tab reached Owner name, Password and Sign in.
  Enter with an empty password showed the alert `Enter the password.`; a wrong
  password showed `The name or password is wrong.` with a Request ID; the
  correct password signed in. NVDA announced the StoryForge heading, the Host
  and Readiness list, the required and protected fields and both alerts.
- **Change password (keyboard, NVDA).** Enter with an empty current password
  showed `Enter your current password.`; short new and confirm values showed
  `The new password must be at least 12 characters.`; a valid change showed the
  status `Password changed. Other owner sessions and paired devices were signed
  out.` NVDA announced the three protected required fields and the validation
  alert.
- **API tokens (keyboard, NVDA).** The Settings section link moved to
  `#api-tokens-heading`. An empty name showed the alert `API token not created`
  and `Enter a token name.`; expiry `0` with Admin selected by Space showed
  `Token expiry must be between 1 and 3650 days.`; expiry `30` created
  `Accessibility token` with scopes `read, run, approve, admin` and the one-time
  notice `Copy this token now. It is shown once.` and **Dismiss token**.
  **Revoke** opened the **Revoke API token** dialog; Escape closed it and
  returned the focus ring to Revoke; Tab to **Revoke token** and Enter revoked
  the row. NVDA captured the fields, checkbox, both alerts, dialog text and
  buttons, and the revoked token row.
- **Device access (keyboard, NVDA).** Space toggled Run workflows, Approve runs
  and Admin access; selecting Admin also checked and disabled Run workflows and
  Approve runs. Enter on **Pair a device** generated the QR code and showed the
  code, link, fingerprint, scopes and expiry. After pairing a temporary tablet
  through the host API, a reload listed `Accessibility tablet · read, run` with
  **Revoke**. **Revoke** opened the **Revoke device** dialog; Escape closed it
  and returned focus, and Tab then Enter confirmed revocation and marked the
  row revoked. NVDA captured the checkboxes, pairing values and dialog buttons.
- **Providers (keyboard, NVDA).** The real runtime showed all 11 providers as
  disabled. For `anthropic`, an empty key showed `Provider action failed` and
  `Enter an API key for anthropic to save.`; a test key showed `API key saved
  for anthropic. Use Verify to test the connection.` with `API key set` and
  `Source: managed`. An empty endpoint showed `Enter an endpoint URL to save.`;
  `not-a-url` showed `baseUrl must be an absolute http or https URL.` with a
  Request ID. Saving a valid local endpoint while a managed key was present
  returned `Provider action failed` / `The request is invalid`, because the
  runtime requires credential verification before an endpoint move (not an
  accessibility defect). **Remove API key for anthropic** opened the **Remove
  managed API key** dialog; Escape closed it, and Tab then Enter removed the
  key. Saving the valid endpoint then succeeded and showed `Endpoint saved for
  anthropic.` NVDA captured the fields, alerts, dialog text and buttons.
- **Connections (keyboard, NVDA).** The real runtime showed the read-only
  installation defaults and **Add a connection**. Empty submit showed
  `Connection action failed` and `Enter a service kind and label.`;
  `inference:openai` with label `Accessibility connection` created
  `conn-585c7c5afeb94663ad1c6a9d2055e902` with status `Connection Accessibility
  connection created. Set its credential before use.` An empty key showed
  `Connection action failed` and `Enter an API key for
  conn-585c7c5afeb94663ad1c6a9d2055e902 to save.`; a test key saved and showed
  `Credential set`. **Remove API key for
  conn-585c7c5afeb94663ad1c6a9d2055e902** opened the **Remove connection
  credential** dialog; Escape closed it, and confirming removed the key and
  showed `Credential not set`. NVDA captured the form alerts, credential fields
  and dialog.
- **Service identities (keyboard, NVDA).** Empty submit showed the alert
  `A service identity name is required.` Filling the name, description, manager
  role, approve scope and token name `CI token` created the identity with a
  one-time token panel, scopes `read, run, approve`, and an editor with Save,
  Rotate and Revoke. Saving showed `Service identity saved.` **Revoke service
  identity** opened the **Revoke this service identity?** dialog with Cancel
  focused; Escape closed it and returned focus, and reopening with Enter and
  confirming with Tab then Enter showed `Service identity revoked.` with the
  row and token revoked. NVDA captured the form, required edit, validation
  alert, dialog text and buttons.
- **Agents (keyboard, NVDA).** Empty submit showed the alert `An agent name is
  required.` Creating `Triage agent` with instructions, the manager role and a
  token produced the active agent, one-time token panel and details. Clicking
  **Save agent** with the mouse showed `Agent saved.`; after that click, Tab
  moved from **Save agent** to **Rotate token** and then **Disable agent**, and
  Enter activated **Disable agent** (`Agent disabled.`). **Rotate token** was
  also activated with the mouse, not Enter; it issued a new `sf_svc_DNCM` token
  and revoked the previous token.
  **Revoke agent** opened the **Revoke this agent?** dialog with Cancel focused,
  Escape closed it and returned the focus ring, and Enter then Tab then Enter
  confirmed `Agent revoked.` and removed the management actions. NVDA captured
  the form fields, role checkboxes, token panel, dialogs and state changes.
- **200% browser zoom.** Edge confirmed `Zoom: 200%`. Visually checked the
  sign-in page, Settings Host section, Change password form, API tokens form,
  Device access controls (checkboxes, **Pair a device** button and revoked
  device row), Providers cards with key and endpoint controls, Connections
  default cards, and Organizations Service identities, Agents details and
  create-agent form. No horizontal page scrollbar or clipping was visible; long
  version strings and IDs wrap and role checkboxes fit in the row. Zoom was
  restored to 100%. Confirm dialog layout at 200% was checked in the earlier
  pass for the shared `ConfirmDialog` component.

No new defects were found in this pass and no UI code changed.

## Remaining limitations

- **Physical devices.** Android and iOS device verification is out of scope for
  this report and tracked in the
  [external-dependency backlog](../backlog/README.md) for physical device
  verification.

This report does not claim legal compliance certification. It records the
automated and manual evidence obtained on the dates and environment above.

## R12 reporting UI coverage (2026-12-25)

`ui/e2e/reporting.spec.ts` covers the organization reporting workspace and
project Reports section in Chromium against the built host and UI: report
template draft, publication, new version, archive and version selection;
catalog-driven definition draft with binding and field controls, publication
and accessibility scan; project template override, bounded preview, generation
start, authenticated download, source lineage and version comparison. The spec
runs `expectAxePass` on the populated reporting draft editor and on the project
reports preview state.

`ui/e2e/accessibility.spec.ts` adds `/reporting` to the light/dark axe scan
pages and to the 320, 360, 768 and 1280 px horizontal-overflow route matrix.
Targeted runs passed: reporting browser E2E (1 test), accessibility suite
(3 tests, including the expanded route matrix), `npm test` (78 files, 520
tests), `npm run build`, `npm run build:shell`, `npm run typecheck:e2e` and the
OpenAPI generation/drift checks. The organization and project reporting screens
were added to the screenshot baseline in `ui-screenshots.md` on 2026-12-25
(screens `31` to `32c`).

## Platform calendar UI coverage (2026-12-26)

Issue #1109 adds the web calendar at `/calendar` and the independent
`ui/e2e/calendar.spec.ts` Playwright spec. The spec covers Day, Week, Month and
Agenda views, month-grid arrow navigation and Escape to the agenda, operational
overlay filters, native recurring-event create, single-occurrence edit, series
edit and series cancel, simple event cancel confirmation, light and dark axe
scans of the populated agenda with an event, desktop and 200% zoom overflow
checks, reduced-motion transition removal, the 360 px default agenda, the
filter sheet and the reflowed narrow month view. The Playwright spec has not
been run in the local change session; its result is recorded by the CI Browser
E2E job.

Observed local Vitest coverage passes (81 files, 544 tests) for the calendar
date/time-zone helpers, owner action mapping, page views, URL reload and Back
state, filters, partial result warning, private Busy redaction, viewer-hidden
write controls, permission-hidden overlays, server-allowed operational actions
with safe errors, failed-action refresh and focus handling, agenda cursor
paging, deeplink fallback, month-grid keyboard navigation, narrow
default agenda, responsive CSS reflow and coarse-pointer target rules.
`npm run build`, `npm run build:shell` and `npm run typecheck:e2e` also pass.
These checks are
automated component and style tests; they do not replace a screen-reader
manual pass. No manual keyboard or screen-reader acceptance walk was performed
for #1109 in this session, and this report makes no manual pass claim for the
calendar.
