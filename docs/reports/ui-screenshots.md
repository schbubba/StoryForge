# StoryForge UI baseline: screenshots and responsive review

*Baseline date: 2026-12-19. Build: `6b30308` (main after PR #805).*

This is the current visual baseline for issue #801. It covers the running StoryForge host UI on desktop, tablet, and mobile browser viewports, in light and dark color schemes, plus Network mode sign-in, owner admin settings, and viewer read-only states. It records what the running app shows now and the responsive issues found during capture. No product code changed in this baseline.

The previous 2026-12-16 screenshot set was replaced by this one. It remains in git history at commit `6b30308` (and earlier).

> The brand marks added in #807 postdate this #801 baseline. See
> [UI icon system](ui-icons.md) for representative views of the updated header,
> sign-in, setup, and connect screens.

> **Reporting addendum: 2026-12-25, build `dd668df` (main after PR #1096).**
> Screens `31` to `32c` add the organization reporting workspace and the project
> Reports section at all three viewports in light and dark themes. Only these new
> screens were captured; the 2026-12-19 screens `01` to `30` were not
> regenerated. See [Reporting screens (2026-12-25)](#reporting-screens-2026-12-25)
> below for its setup, demo data and limits.

## Capture setup

| Item | Value |
| --- | --- |
| Host | StoryForge.App `1.0.0+6b30308`, built UI from `ui/dist` |
| Local mode | `http://127.0.0.1:5180` (screen matrix) |
| Network mode | `https://127.0.0.1:5180` with a local self-signed certificate (sign-in, owner settings, viewer states) |
| Browser | Google Chrome 159.0.8154.108, headless, device pixel ratio 1 |
| Viewports | Desktop 1280 x 900, tablet 768 x 1024, mobile 390 x 844 |
| Themes | Light and dark through `prefers-color-scheme` media emulation |
| Inference service | Local mock runtime with the runtime database enabled, `http://127.0.0.1:8102` |
| Data and workflows | Temporary copies outside the repository, seeded through the host API with demo data |

The screenshots are browser viewports resized by automation, not physical device tests. The main matrix does not emulate touch. A separate coarse-pointer check at 390 x 844 opened the navigation menu and checked interactive target sizes. Desktop images that start at the top of a long page show the first viewport; section captures (`06`, `06b`, `16b`, `16c`, `26`, `27`, `30`) scroll to a named section so that section is visible. No screenshot was edited or retouched.

The Network mode host used a local self-signed certificate. The capture browser used `--ignore-certificate-errors` only for this local host. This does not verify device certificate pinning.

The local mock runtime did not return provider and connection payloads that this host build could parse. The Settings Providers and Connections panels show error notices in this environment (finding F4). All other seeded states worked. The sample data includes two failed-run records for failure and recovery state coverage.

No new claim is made for actions that change state. The journey table below lists what was exercised and what was not.

No production data is in the set. Demo passwords, setup tokens, full API tokens, and full credentials are not in the screenshots or this report. The API token screenshot shows only the non-secret prefix that the UI keeps visible after creation.

## Reporting screens (2026-12-25)

*Capture date: 2026-12-25. Build: `dd668df` (main after PR #1096).*

Screens `31` to `32c` cover the organization reporting workspace at `/reporting`
and the project Reports section on `/projects/{id}`. Only these new screens were
captured; screens `01` to `30` keep the 2026-12-19 capture build. No product code
changed in this update.

| Item | Value |
| --- | --- |
| Host | StoryForge.App Release build from `dd668df`, built UI from `ui/dist` |
| Mode | Network mode `https://127.0.0.1:<port>` with a local self-signed certificate; the capture browser ignored certificate errors for that local host |
| Browser | Playwright 1.66.1 bundled Chromium 161.0.8219.4, headless, device pixel ratio 1 |
| Viewports | Desktop 1280 x 900, tablet 768 x 1024, mobile 390 x 844 |
| Themes | Light and dark through `prefers-color-scheme` media emulation |
| Inference service | E2E mock runtime (`ui/e2e/support/mock_runtime.py`) |
| Data | Temporary data directory outside the repository, seeded through the host API |

The screenshots are viewport captures at all three viewports in light and dark.
`31` shows the top of `/reporting`; `31b`, `32`, `32b` and `32c` scroll to the
named section or heading. No screenshot was edited or retouched.

### Reporting screens and states

| Screen / state | Route | Purpose | Screens captured |
| --- | --- | --- | --- |
| Organization reporting | `/reporting` | Draft and publish versioned report definitions and templates, set branding, and view organization generation history | `31` (workspace and definition editor), `31b` (report templates section) |
| Project Reports | `/projects/{id}` Reports section | Record a project template override, preview bounded allowed data, start generation, and track jobs, downloads, lineage and version comparison | `32` (Reports section top), `32b` (allowed data preview), `32c` (generation history and details) |

### Reporting demo data

- Organization: active `Local organization`; signed in as the Network-mode owner (`owner`).
- Operations sample: imported `professional-services` v1 sample, party `Harbor & Pine Advisory`, engagement operation `Q4 Client Advisory Engagement`.
- Project: `Aurora Billing Launch` (active).
- Report template: `client-status` v1 `Client status template` (published; header `StoryForge client status`, footer `Confidential — prepared for client review`; all catalog-supported blocks allowed).
- Report definition: `project-status` v1 `Project status report` (project scope, XLSX, pinned to `client-status` v1; one `operations.summary` binding; heading block plus `Engagement summary` table block with the `key` field).
- Project template override: `client-status` v1.
- Generation: one completed XLSX generation (`project-status` v1, `client-status` v1); generation details and source lineage are open in `32c`.

The preview in `32b` shows the `operations.summary` dataset: 15 total rows, 15
shown, preview limit 25, internal `key` field. No truncation warning was shown in
this capture. No production data, credentials, setup tokens or API tokens are in
the reporting screenshots.

### Reporting responsive observations

- At 1280 px the top navigation wraps to two rows because the current build adds `Operations` and `Reports`; all links stay visible (finding F9).
- `31` and `31b`: the organization workspace is one stacked column of cards at all three widths. Section links fit one row on desktop and tablet and wrap on mobile; version tables scroll inside their `.table-wrap` region on mobile.
- `32`, `32b` and `32c`: the project Reports card is below the project page sections; captures scroll to the Reports card and section headings. Form controls stay one column at all widths. The preview table scrolls inside its region on mobile, and the generation history table scrolls inside its region while details, lineage and actions stack below.
- The organization generation history section is not shown in `31` or `31b` (no organization-scoped generation was created for this capture).

### Reporting gaps

- Only published template and definition versions are shown; draft, new-version creation and archiving states are not captured.
- Only one completed project-scoped XLSX generation is shown; queued, running, failed, cancelled, DOCX and comparison states are not captured.
- Organization generation history states and the truncation warning are not captured.
- Viewer and manager role states for reporting are not captured.

## Coverage summary

### Screens and states

| Screen / state | Route | Purpose | Screens captured |
| --- | --- | --- | --- |
| Workflows catalog | `/` | Find workflow packages and open their details | `01` |
| Workflow package detail | `/` with a package selected | Read package metadata, choose a project, fill inputs, or copy the package to the builder | `02` |
| Workflow builder | `/workflow-builder` | Create and edit drafts, validate and publish versions, and start test runs | `03`, `28` (viewer read-only) |
| Projects | `/projects` | Find, filter, and create projects | `04` |
| Project detail | `/projects/{id}` | Manage overview, uploads, runs, approvals, deliverables, export, QA, and artifact versions | `05`, `06`, `06b` |
| Artifacts | `/artifacts` | Find artifact families and review version detail, preview, lineage, and comparison | `07`, `08` |
| Runs | `/runs` | Filter and find workflow runs | `09` |
| Run detail | `/runs/{runId}` | Inspect facts, steps, diagnostics, approvals, events, and recovery actions | `10` (waiting for approval), `11` (failed run) |
| Approvals | `/approvals` | Review pending approvals and decide to approve or reject | `12` |
| Batches | `/batches` | Find batches and inspect their child runs | `13`, `14` |
| Organizations | `/organizations` | View and create organizations, and manage membership and roles | `15` (local owner), `29` (viewer) |
| Reporting | `/reporting` | Draft, publish and archive report definitions and templates, branding, and organization generation history | `31`, `31b` (2026-12-25 addendum) |
| Project Reports | `/projects/{id}` Reports section | Choose a project template override, preview allowed data, start generation, and track jobs, downloads, lineage and comparisons | `32`, `32b`, `32c` (2026-12-25 addendum) |
| Settings | `/settings` | Host status, providers, connections, preferences, TLS, backups, diagnostics, tokens, devices, password, and API | `16`, `16b`, `16c`, `26`, `27`, `30` |
| First-run setup | `/setup` | Create the first local owner account with the setup token | `17` |
| Not found | unmatched route | Return to the workflows page after a missing route | `18` |
| Network sign-in | `/` without a session | Sign in to a Network-mode host | `25` |
| Navigation open | menu toggle on tablet/mobile | Reach top-level sections when inline navigation is hidden | `19` |

`28-workflow-builder-readonly.png` is the viewer workflow builder state; the catalog itself is `01`. The mobile Capacitor connect screen is a separate build and is not in this set. Screens `31` to `32c` were captured on the 2026-12-25 reporting addendum build, not on the 2026-12-19 build.

### Demo data used

- Projects: `Aurora Billing Launch` (active, runs, upload, artifact versions 1 to 5, approved version 5, QA gate ready), `Field Guide App` (active), and `Legacy Website Refresh` (archived).
- Workflows: shipped packages (`evaluate-retry-example`, `example-story`, `freelancer-onboarding-kit`, `short-drama-episode`, `short-drama-production`, `workflow-idea-research`), plus published `text-workflow` (versions 1.0.0 and 2.0.0) and `launch-brief-approval` (1.0.0). Drafts: `text-workflow` (v2.0.0 draft), `campaign-copy-review` (unpublished, valid), and `launch-brief-approval`.
- Runs: succeeded, waiting for approval, failed with step diagnostics, and a succeeded 2.0.0 run. A succeeded batch has three child runs.
- Organizations: `Local organization` (active; owner, manager, viewer members) and `Northwind Studio` (manager member). The screenshots keep `Local organization` active.
- Settings data: preferences (locale `en-US`, timezone `America/Chicago`, theme `system`, default mock provider/model, reviewer), one API token named `Release automation`, a host backup, a diagnostics bundle, and two error entries from the seeded failed runs.
- Reporting addendum data: separate temporary host data; see the reporting demo data list above.

### Roles and organizations

| Session | Role / mode | Captured |
| --- | --- | --- |
| Local owner | Local mode owner | All primary screens `01` to `18` plus tablet/mobile `19` at three viewports and two themes; extra sections `06b`, `16b`, `16c` |
| Network owner | Network mode owner | Sign-in `25` without a session; API tokens `26` and device access `27` at three viewports and two themes |
| Network viewer | `viewer` role | Read-only workflow builder `28`, organizations `29`, Settings password and permission-required state `30` at three viewports and two themes |
| Network owner (reporting addendum) | Network mode owner | Organization reporting `31`, `31b` and project Reports `32`, `32b`, `32c` at three viewports and two themes on the 2026-12-25 build |

The manager users and `Northwind Studio` exist in the data but were not signed in for screenshots. Service identities, paired devices, and member-management forms were not exercised in this pass. The viewer has `organization.create`, so the Organizations page still offers the create form; the viewer does not have `workflow.write` or `auth.manage`, so the builder and admin Settings controls are restricted.

### Themes

All 18 primary screens, the three extra local sections, and the six Network states were captured in light and dark color schemes at all three viewports. `19-navigation-open` exists for tablet and mobile only because the menu toggle is hidden on desktop. The five reporting addendum states were also captured in light and dark at all three viewports.

Dark mode was selected with `prefers-color-scheme: dark` emulation, not by changing the app preference. Scroll heights and table widths in the captured desktop pages match between light and dark. Contrast was spot-checked visually on desktop and mobile in both themes; no contrast violation was found in this visual check.

## Navigation and major user journeys

The header contains the StoryForge brand link, the organization selector, and these top-level links: Workflows, Projects, Artifacts, Runs, Approvals, Batches, Organizations, Settings.

- **Desktop (1280 px):** all navigation links sit in one row in a 94 px header.
- **Tablet (768 px) and mobile (390 px):** navigation collapses to a Menu button that also names the current section (`Menu Runs`, `Menu Settings`, and so on). The organization selector stays visible. The open menu pushes page content down instead of overlaying it. The menu toggle is 131 x 44 px; the eight menu links are full width and 44 px tall (`19-navigation-open.png`). Tablet header height is 91 px; mobile header height ranges from 123 to 175 px across the captured states.
- The route content has one `h1` per page. No captured page had horizontal page overflow; wide tables scroll inside their `.table-wrap` region.

| Journey | What the screenshots show | Not exercised in this baseline |
| --- | --- | --- |
| First-run setup and Network sign-in | `/setup` form (`17`); Network sign-in page with host summary (`25`) | Setup token submission was done through the API before capture; sign-in was submitted by automation for capture |
| Find a workflow package | Catalog list (`01`), selected package metadata, project selector, inputs, and copy-to-builder link (`02`) | Starting a run from the catalog form |
| Author and publish a workflow | Builder with draft, published versions 1.0.0 and 2.0.0, sidebar cards, and editor (`03`); viewer read-only notice and disabled write controls (`28`) | Validate, draft test run, publish, import, export zip, and save actions |
| Project overview and deliverables | Projects list (`04`); project overview, uploads, runs (`05`); deliverables (`06`); export gate and QA review (`06b`) | Upload, edit, archive/restore, export generation/download, QA report actions |
| Review artifacts | Artifact family list (`07`); selected version metadata, hash, JSON preview, lineage, comparison (`08`) | Approve, reject, rate, revise, compare, and download actions |
| Runs and recovery | Runs filters and table (`09`); waiting run detail (`10`); failed run with diagnostics and request IDs (`11`) | Start, cancel, retry step, retry run, resume, and live stream updates |
| Approvals | Inbox and focused review panel with prompt, content, decision choices, and note field (`12`) | Submitting Approve or Reject and conflict/refresh handling |
| Batches | Batch list (`13`); succeeded batch with three child runs (`14`) | Cancel confirmation and active batch states |
| Organizations | Owner view with organization list, create form, invitations, and membership (`15`); viewer membership view (`29`) | Invite, role edit, member removal, organization switch, and Northwind active state |
| Settings and host administration | Host card and sections (`16`); provider/connection error state (`16b`); backups, diagnostics, errors (`16c`); Network owner API tokens (`26`) and device access (`27`); viewer password change and permission notice (`30`) | Provider/connection save and verify, TLS generate/import/download, backup/diagnostic creation, token reveal/revoke, pairing, password change, sign-out |
| Missing route | Not found page (`18`) | None |

## Responsive behavior

### Layout summary

| Area | Desktop 1280 x 900 | Tablet 768 x 1024 | Mobile 390 x 844 |
| --- | --- | --- | --- |
| Header | Inline links, 94 px tall | Menu button, 91 px tall | Menu button and stacked organization row, 123 to 175 px tall |
| Catalog | Two panes; package list left, detail right | Single column; detail below list | Single column; detail below list |
| Workflow builder | 320 px sidebar + 724 px main editor; selected draft starts at y = 236 | Single column; 1004 px sidebar card stack; selected draft starts at y = 1286 | Single column; 1064 px sidebar stack; selected draft starts at y = 1393 |
| Artifacts | List and detail side by side; two columns | Single column; 742 px family list; detail starts at y = 1238 | Single column; 1066 px family list; detail starts at y = 1689 |
| Wide tables | Runs table scrolls even at desktop (1418 px content in 1058 px region) | Runs, project artifact, batch, and diagnostics tables scroll inside their region | Most tables scroll inside their region (304 to 356 px visible width); page itself does not scroll horizontally |
| Long pages | Builder 8165 px, Settings 4779 px, Project detail 4102 px | Builder 9216 px, Catalog detail 5360 px, Settings 5207 px | Builder 12349 px, Catalog detail 7291 px, Settings 7185 px, Project detail 5508 px |

### Per-screen responsive notes

| Screen | Desktop | Tablet | Mobile | Notes |
| --- | --- | --- | --- | --- |
| 01 Workflows catalog | Two-column layout; no package selected shows placeholder | Single column; placeholder below list | Single column; list fills width | Fits width; page 1868 / 1693 / 2042 px tall |
| 02 Workflow detail | Metadata, project selector, and inputs beside package list | Detail below package list; page 5360 px tall | Detail below package list; page 7291 px tall | Long forms and schema details make the page long on narrow screens; inputs stack cleanly; no page overflow |
| 03 Workflow builder | Sidebar and editor side by side | Sidebar cards stack above editor | Sidebar cards stack above editor | Selected draft editor is below the first screen at both narrow widths (finding F2); page grows to 9216 / 12349 px |
| 04 Projects | Form and project table fit | Table fits | Project table scrolls horizontally (576 px content in 341 px) | Form controls stack; no page overflow |
| 05 / 06 / 06b Project detail | Cards, tables, and section links fit | Runs table fits; artifact versions table scrolls (821 px in 674 px) | Both tables scroll (666 and 821 px in 304 px); section links wrap to four rows | Overview, uploads, runs, approvals, deliverables, export, QA, and artifact sections stack; page 4102 / 4531 / 5508 px |
| 07 / 08 Artifacts | List and detail side by side | Detail below long family list | Detail below long family list | Deep-linked version detail starts below the list (finding F3); 2130 / 2968 / 3921 px tall |
| 09 Runs | Table scrolls horizontally; Updated column off-screen | Filters stack; table scrolls in 711 px region | Filters stack; table scrolls in 341 px region | Raw project IDs cause wide Project cells; status badges wrap (finding F1); 1284 / 1331 / 1573 px tall |
| 10 / 11 Run detail and failed run | Tables and cards fit; failed diagnostics visible | Tables fit | Run tables scroll horizontally (590 to 600 px in 304 px) | Steps, attempts, and event stream continue below the first view; failure error and request IDs are readable |
| 12 Approvals | Inbox card and review panel fit in first view | Review panel below inbox | Review panel stacks below inbox | Prompt and decision controls fit; subject from run inputs shows the "not shown here" message (finding F6) |
| 13 / 14 Batches | Tables fit | Batch list table scrolls (914 px in 726 px) | Batch list table scrolls (914 px in 356 px); detail table scrolls (576 px in 304 px) | Child runs and cancel explanation stack below facts |
| 15 / 29 Organizations | Organization cards and forms fit | Cards stack | Cards and forms stack | Viewer view hides member-management controls; create form stays available because viewer has `organization.create` |
| 16 / 16b / 16c Settings | Section links wrap across two rows; diagnostic table fits | Diagnostic table scrolls (944 px in 674 px); section links wrap | Section links wrap to four rows; diagnostic table scrolls (944 px in 304 px) | Long stacked settings page (4779 / 5207 / 7185 px); Providers/Connections errors appear at all widths (finding F4) |
| 17 Setup | Centered form fits | Fits | Fits and fills width | No overflow; 1008 / 1147 / 878 px tall |
| 18 Not found | Fits | Fits | Fits | Short page with return link |
| 25 Network sign-in | Centered card fits | Fits | Fits with side margins | Host version wraps to a second line in the card at all three widths; no overflow |
| 26 / 27 Network owner Settings | API token and device cards fit | Cards fit; token metadata wraps | Token metadata wraps; controls reflow in order | Devices list is empty; pairing code was not generated for capture |
| 28 Workflow builder (viewer) | Read-only notice spans editor width; write buttons disabled | Notice and disabled editor controls fit; sidebar still stacks above editor | Same stacking and read-only state | 95 of 111 form controls disabled; disabled inputs still look close to editable fields (finding F5) |
| 30 Settings (viewer) | Password change and permission notice fit | Fits | Cards stack without overflow | Shows the `auth.manage` permission message clearly; password change stays available |
| 31 / 31b Reporting | Stacked cards; section links fit one row; definition and template editors visible | Cards stack; section links fit one row; template editor below versions | Cards stack; section links wrap; versions table scrolls inside its region | 2026-12-25 addendum; header navigation wraps to two rows on desktop (finding F9); no page overflow |
| 32 / 32b / 32c Project Reports | Reports card below project sections; form controls, preview table and history fit | Controls stay one column; preview table and history fit | Controls stay one column; preview table and history table scroll inside their regions; details stack | 2026-12-25 addendum; captures scroll to the Reports card or section heading; one completed XLSX generation with details and source lineage open |

## Findings for triage

These are observations from the running app. None were fixed in this documentation change.

### F1. Runs table needs horizontal scroll even on desktop

- **Screen / viewport:** Runs (`09-runs`), all three viewports; desktop is the main concern.
- **Reproduce:** Open `/runs` at 1280 x 900 with the seeded runs.
- **Actual:** The table wrapper is 1058 px wide and the table content is 1418 px wide. The Updated header starts at x = 1414 and is off-screen until the table is scrolled. The Project column shows the full raw project ID (`project_...`), which stretches the column. Status badges wrap: `Waiting for approval` wraps onto three lines, with the Active tag below it. At 768 and 390 px the same table scrolls inside a 711 px and 341 px region.
- **Expected:** The common desktop view fits without horizontal scrolling, or uses project names or short IDs. The Updated column stays visible. Status badges stay readable on one line.
- **Evidence:** [desktop light 09](ui-screenshots/desktop/light/09-runs.png), [tablet light 09](ui-screenshots/tablet/light/09-runs.png), [mobile light 09](ui-screenshots/mobile/light/09-runs.png).

### F2. Workflow builder puts the selected draft below the sidebar on narrow screens

- **Screen / viewport:** Workflow builder (`03-workflow-builder`), tablet and mobile.
- **Reproduce:** Open `/workflow-builder?draft=draft-e5efa29c783041de` at 768 x 1024 or 390 x 844.
- **Actual:** The sidebar stacks first: 1004 px tall at 768 px and 1064 px tall at 390 px. The selected draft title begins at y = 1286 (tablet) and y = 1393 (mobile), below the first viewport. The builder switches from two columns to one column at 950 px; at desktop the editor starts beside the sidebar.
- **Expected:** On narrow screens the selected draft editor is immediately visible, or the sidebar collapses so the user does not scroll past creation and import cards to reach the draft.
- **Evidence:** [desktop light 03](ui-screenshots/desktop/light/03-workflow-builder.png), [tablet light 03](ui-screenshots/tablet/light/03-workflow-builder.png) (first view shows sidebar), [mobile light 03](ui-screenshots/mobile/light/03-workflow-builder.png), [mobile read-only 28](ui-screenshots/mobile/light/28-workflow-builder-readonly.png).

### F3. Artifacts detail sits below the family list on narrow screens

- **Screen / viewport:** Artifacts (`08-artifact-detail`), tablet and mobile.
- **Reproduce:** Open `/artifacts?project=...&artifact=...&version=5` (the seeded text-workflow family) at 768 x 1024 or 390 x 844.
- **Actual:** The family list fills 742 px at tablet and 1066 px at mobile. The selected version detail begins at y = 1238 (tablet) and y = 1689 (mobile), so a deep link to a version opens on the list, not the selected version.
- **Expected:** A selected or deep-linked version brings its detail into view, for example by placing detail first, collapsing the family list, or moving focus/scroll to the detail.
- **Evidence:** [tablet light 08](ui-screenshots/tablet/light/08-artifact-detail.png), [mobile light 08](ui-screenshots/mobile/light/08-artifact-detail.png), [desktop light 08](ui-screenshots/desktop/light/08-artifact-detail.png).

### F4. Providers and Connections show errors against the local mock runtime while readiness says Ready

- **Screen / viewport:** Settings (`16b-settings-providers`), all viewports and themes.
- **Reproduce:** Open `/settings` with the seeded local mock runtime and scroll to Providers and Connections.
- **Actual:** Providers shows `The inference service returned a provider payload this host does not understand.` and Connections shows `The inference service returned a connection payload this host does not understand.` Both have a Request ID and Try again. The Host card at the top of Settings still reports readiness `Ready`.
- **Expected:** Verify these panels and their actions against a supported inference runtime. If the runtime returns an incompatible payload, readiness should explain the degraded state instead of showing `Ready` beside failing provider and connection panels.
- **Impact:** Provider and connection administration was not verified visually beyond these error cards. This may be a test-runtime mismatch, not a UI defect.
- **Evidence:** [desktop light 16b](ui-screenshots/desktop/light/16b-settings-providers.png), [tablet light 16b](ui-screenshots/tablet/light/16b-settings-providers.png), [mobile light 16b](ui-screenshots/mobile/light/16b-settings-providers.png).

### F5. Disabled inputs in the viewer workflow builder look editable

- **Screen / viewport:** Viewer workflow builder (`28-workflow-builder-readonly`), all viewports.
- **Reproduce:** Sign in as a viewer in Network mode and open the builder draft.
- **Actual:** The Read-only session notice is clear and Save draft and Publish version are disabled. DOM inspection counted 95 disabled controls out of 111. Disabled text inputs and selects still keep normal text and border contrast; only buttons get an opacity change in the stylesheet.
- **Expected:** Read-only fields should have an unmistakable visual state, or use a read-only presentation, so a viewer can tell fields cannot be edited even after scrolling past the notice.
- **Evidence:** [desktop light 28](ui-screenshots/desktop/light/28-workflow-builder-readonly.png), [tablet light 28](ui-screenshots/tablet/light/28-workflow-builder-readonly.png), [mobile light 28](ui-screenshots/mobile/light/28-workflow-builder-readonly.png).

### F6. Approval review panel does not show a subject that comes from run inputs

- **Screen / viewport:** Approvals (`12-approvals`), all viewports.
- **Reproduce:** Open `/approvals` for the waiting `launch-brief-approval@1.0.0` run and view the focused review panel.
- **Actual:** The prompt is visible, but under Approval content > Subject the panel shows `This input comes from the run inputs, which are not shown here.` The seeded workflow takes the subject from a run input. `ui/README.md` states that step-output content is previewed; this run has no step-output subject to preview.
- **Expected / question:** Confirm whether hiding run-input subjects is intended privacy behavior. If reviewers need the subject to decide, show the safe subject content or link to where the run input is visible. If it is intentional, document it in the review guidance.
- **Evidence:** [desktop light 12](ui-screenshots/desktop/light/12-approvals.png), [tablet light 12](ui-screenshots/tablet/light/12-approvals.png), [mobile light 12](ui-screenshots/mobile/light/12-approvals.png).

### F7. Mobile header takes a large share of the viewport and the open menu pushes content down

- **Screen / viewport:** All mobile screens; menu open `19-navigation-open`.
- **Reproduce:** Open any page at 390 x 844 and open the Menu button.
- **Actual:** The header is 123 to 175 px tall across captured states because the brand, organization label and selector, and Menu button stack. The open menu adds about 375 px of navigation above page content; it is 44 px per link.
- **Expected:** Review whether the organization row can be more compact on mobile and whether the open menu should overlay or stay fixed. The current state is usable but takes roughly 21% of a 844 px viewport before content starts when closed.
- **Evidence:** [mobile light 19](ui-screenshots/mobile/light/19-navigation-open.png), [mobile dark 19](ui-screenshots/mobile/dark/19-navigation-open.png), [mobile light 09](ui-screenshots/mobile/light/09-runs.png).

### F8. Very long stacked pages on narrow viewports

- **Screen / viewport:** Builder, catalog detail, Settings, and Project detail at tablet and mobile.
- **Actual:** At 390 px the page heights are 12,349 px (builder), 7,291 px (selected catalog package), 7,185 px (Settings), and 5,508 px (project detail). Settings and Project detail have in-page section links; the builder and catalog detail do not have a persistent section shortcut.
- **Reproduce:** Open `/workflow-builder`, `/` with a package selected, `/settings`, and `/projects/{id}` at 390 x 844, and compare with 768 x 1024.
- **Expected:** Review whether narrow layouts need collapsed advanced sections, a section menu, or a back-to-top control. This is a usability observation, not a broken state; all sections remain reachable by normal scrolling. At 768 px the same pages are 9,216 px (builder), 5,360 px (catalog detail), 5,207 px (Settings), and 4,531 px (project detail).
- **Evidence:** [mobile light 03](ui-screenshots/mobile/light/03-workflow-builder.png), [mobile light 02](ui-screenshots/mobile/light/02-workflows-detail.png), [mobile light 16](ui-screenshots/mobile/light/16-settings.png), [mobile light 05](ui-screenshots/mobile/light/05-project-detail.png).

### F9. Desktop header navigation wraps to two rows

- **Screen / viewport:** Reporting (`31`, `31b`) on the 2026-12-25 build at desktop 1280 px.
- **Reproduce:** Open `/reporting` at 1280 x 900 on build `dd668df` and look at the header.
- **Actual:** The primary navigation links occupy two rows: `Workflows`, `Projects`, `Artifacts`, `Runs`, `Approvals`, `Operations`, `Reports`, `Batches` and `Organizations` on the first row, with `Settings` on the second row. The row wraps instead of overflowing.
- **Expected:** Review whether all ten links should fit on one desktop row or whether the navigation needs grouping or a different layout. All links remain visible and usable.
- **Evidence:** [desktop light 31](ui-screenshots/desktop/light/31-reporting.png), [desktop dark 31](ui-screenshots/desktop/dark/31-reporting.png).

## Unverified areas and gaps

- Mobile Capacitor connect shell (`npm run build:shell`, `dist-connect`) is a separate build and was not captured. Native Android and iOS pairing, QR scanning, certificate pinning, and resume behavior were not tested.
- No physical phone or tablet was used. The main matrix is resized desktop browser viewports with no touch emulation. A coarse-pointer check at 390 px covered the menu button (131 x 44 px) and open menu links (44 px tall); it was not a full touch or accessibility audit.
- The 2026-12-19 set used Chrome 159 and the reporting addendum used Playwright Chromium 161.0.8219.4, both headless on Windows. Firefox, Safari, Edge, 200% zoom, forced colors, high contrast, and screen reader passes were not done.
- Network mode used a local self-signed certificate. The capture browser ignored certificate errors for this local host. Paired-device and one-time-code pairing screens were not captured; the Devices section shows its empty state.
- Provider and connection panels, credential actions, and runtime-dependent settings could not be verified because of the mock runtime payload errors (F4). They need a pass against a real inference runtime.
- Actions that change state were not re-exercised through the UI in this visual baseline: start a run from the catalog, validate/test/publish/import/export a workflow draft, upload or export project files, run QA reports, approve/reject/review artifacts, submit an approval decision, cancel a batch or run, retry/resume a run, edit organizations or members, create or revoke API tokens, pair a device, generate or import TLS certificates, download a CA, create a backup or diagnostics bundle, change a password, or sign out. Existing component and API tests cover many of these; this report makes no new claim about their visuals.
- Loading, empty, offline, conflict, session-expired, and dialog states were captured only where seeded data reached them: setup, sign-in, pending approval, failed runs, settings errors, empty device list, not found, and read-only viewer states. Copy-link, cancel-confirmation, and other dialogs are not in the screenshot set.
- Role coverage is limited to local owner, Network owner, and Network viewer. Manager and other role combinations, service identities, archived project actions, and the `Northwind Studio` active state were not exercised in screenshots.
- Reporting addendum gaps are listed in the reporting addendum above.

## Screenshot index

All images are under [`ui-screenshots/`](ui-screenshots/). Each viewport has `light/` and `dark/` directories. File names match the screen IDs in the tables above. The tables list every committed PNG; `19-navigation-open` exists only for tablet and mobile, and `31` to `32c` are the 2026-12-25 reporting addendum.

Selected previews:

| Desktop light: Builder | Mobile light: Runs |
| --- | --- |
| ![Desktop workflow builder](ui-screenshots/desktop/light/03-workflow-builder.png) | ![Mobile runs](ui-screenshots/mobile/light/09-runs.png) |
| **Desktop light: Approvals review** | **Mobile light: Navigation open** |
| ![Desktop approvals](ui-screenshots/desktop/light/12-approvals.png) | ![Mobile navigation open](ui-screenshots/mobile/light/19-navigation-open.png) |
| **Network sign-in** | **Viewer read-only builder** |
| ![Network sign-in](ui-screenshots/desktop/light/25-network-sign-in.png) | ![Viewer read-only builder](ui-screenshots/desktop/light/28-workflow-builder-readonly.png) |
| **Desktop light: Reporting workspace** | **Mobile light: Project Reports preview** |
| ![Desktop reporting workspace](ui-screenshots/desktop/light/31-reporting.png) | ![Mobile project reports preview](ui-screenshots/mobile/light/32b-project-reports-preview.png) |

### Desktop (1280 x 900)

| Screen | Light | Dark |
| --- | --- | --- |
| 01 Workflows catalog | [PNG](ui-screenshots/desktop/light/01-workflows-catalog.png) | [PNG](ui-screenshots/desktop/dark/01-workflows-catalog.png) |
| 02 Workflow detail (freelancer-onboarding-kit) | [PNG](ui-screenshots/desktop/light/02-workflows-detail.png) | [PNG](ui-screenshots/desktop/dark/02-workflows-detail.png) |
| 03 Workflow builder (text-workflow draft, published versions) | [PNG](ui-screenshots/desktop/light/03-workflow-builder.png) | [PNG](ui-screenshots/desktop/dark/03-workflow-builder.png) |
| 04 Projects list | [PNG](ui-screenshots/desktop/light/04-projects.png) | [PNG](ui-screenshots/desktop/dark/04-projects.png) |
| 05 Project detail — overview and uploads | [PNG](ui-screenshots/desktop/light/05-project-detail.png) | [PNG](ui-screenshots/desktop/dark/05-project-detail.png) |
| 06 Project detail — deliverables | [PNG](ui-screenshots/desktop/light/06-project-detail-deliverables.png) | [PNG](ui-screenshots/desktop/dark/06-project-detail-deliverables.png) |
| 06b Project detail — export gate and QA review | [PNG](ui-screenshots/desktop/light/06b-project-detail-export-qa.png) | [PNG](ui-screenshots/desktop/dark/06b-project-detail-export-qa.png) |
| 07 Artifacts list | [PNG](ui-screenshots/desktop/light/07-artifacts.png) | [PNG](ui-screenshots/desktop/dark/07-artifacts.png) |
| 08 Artifact detail — text-workflow:generate@5 | [PNG](ui-screenshots/desktop/light/08-artifact-detail.png) | [PNG](ui-screenshots/desktop/dark/08-artifact-detail.png) |
| 09 Runs list | [PNG](ui-screenshots/desktop/light/09-runs.png) | [PNG](ui-screenshots/desktop/dark/09-runs.png) |
| 10 Run detail — waiting for approval | [PNG](ui-screenshots/desktop/light/10-run-detail.png) | [PNG](ui-screenshots/desktop/dark/10-run-detail.png) |
| 11 Run detail — failed run with diagnostics | [PNG](ui-screenshots/desktop/light/11-run-failed.png) | [PNG](ui-screenshots/desktop/dark/11-run-failed.png) |
| 12 Approvals inbox and focused review panel | [PNG](ui-screenshots/desktop/light/12-approvals.png) | [PNG](ui-screenshots/desktop/dark/12-approvals.png) |
| 13 Batches list | [PNG](ui-screenshots/desktop/light/13-batches.png) | [PNG](ui-screenshots/desktop/dark/13-batches.png) |
| 14 Batch detail — succeeded batch | [PNG](ui-screenshots/desktop/light/14-batch-detail.png) | [PNG](ui-screenshots/desktop/dark/14-batch-detail.png) |
| 15 Organizations — local owner | [PNG](ui-screenshots/desktop/light/15-organizations.png) | [PNG](ui-screenshots/desktop/dark/15-organizations.png) |
| 16 Settings — host and host settings | [PNG](ui-screenshots/desktop/light/16-settings.png) | [PNG](ui-screenshots/desktop/dark/16-settings.png) |
| 16b Settings — Providers and Connections error state | [PNG](ui-screenshots/desktop/light/16b-settings-providers.png) | [PNG](ui-screenshots/desktop/dark/16b-settings-providers.png) |
| 16c Settings — backups, diagnostics, and errors | [PNG](ui-screenshots/desktop/light/16c-settings-backups.png) | [PNG](ui-screenshots/desktop/dark/16c-settings-backups.png) |
| 17 First-run setup | [PNG](ui-screenshots/desktop/light/17-setup.png) | [PNG](ui-screenshots/desktop/dark/17-setup.png) |
| 18 Not found | [PNG](ui-screenshots/desktop/light/18-not-found.png) | [PNG](ui-screenshots/desktop/dark/18-not-found.png) |
| 25 Network sign-in | [PNG](ui-screenshots/desktop/light/25-network-sign-in.png) | [PNG](ui-screenshots/desktop/dark/25-network-sign-in.png) |
| 26 Network owner — API tokens | [PNG](ui-screenshots/desktop/light/26-settings-network-admin-tokens.png) | [PNG](ui-screenshots/desktop/dark/26-settings-network-admin-tokens.png) |
| 27 Network owner — device access | [PNG](ui-screenshots/desktop/light/27-settings-network-device-access.png) | [PNG](ui-screenshots/desktop/dark/27-settings-network-device-access.png) |
| 28 Viewer — read-only workflow builder | [PNG](ui-screenshots/desktop/light/28-workflow-builder-readonly.png) | [PNG](ui-screenshots/desktop/dark/28-workflow-builder-readonly.png) |
| 29 Viewer — organizations | [PNG](ui-screenshots/desktop/light/29-organizations-readonly.png) | [PNG](ui-screenshots/desktop/dark/29-organizations-readonly.png) |
| 30 Viewer — password and permission state | [PNG](ui-screenshots/desktop/light/30-settings-readonly.png) | [PNG](ui-screenshots/desktop/dark/30-settings-readonly.png) |
| 31 Reporting — organization workspace and definition editor | [PNG](ui-screenshots/desktop/light/31-reporting.png) | [PNG](ui-screenshots/desktop/dark/31-reporting.png) |
| 31b Reporting — report templates section | [PNG](ui-screenshots/desktop/light/31b-reporting-templates.png) | [PNG](ui-screenshots/desktop/dark/31b-reporting-templates.png) |
| 32 Project Reports — template override and generation form | [PNG](ui-screenshots/desktop/light/32-project-reports.png) | [PNG](ui-screenshots/desktop/dark/32-project-reports.png) |
| 32b Project Reports — allowed data preview | [PNG](ui-screenshots/desktop/light/32b-project-reports-preview.png) | [PNG](ui-screenshots/desktop/dark/32b-project-reports-preview.png) |
| 32c Project Reports — generation history and details | [PNG](ui-screenshots/desktop/light/32c-project-reports-history.png) | [PNG](ui-screenshots/desktop/dark/32c-project-reports-history.png) |

### Tablet (768 x 1024)

| Screen | Light | Dark |
| --- | --- | --- |
| 01 Workflows catalog | [PNG](ui-screenshots/tablet/light/01-workflows-catalog.png) | [PNG](ui-screenshots/tablet/dark/01-workflows-catalog.png) |
| 02 Workflow detail (freelancer-onboarding-kit) | [PNG](ui-screenshots/tablet/light/02-workflows-detail.png) | [PNG](ui-screenshots/tablet/dark/02-workflows-detail.png) |
| 03 Workflow builder (text-workflow draft, published versions) | [PNG](ui-screenshots/tablet/light/03-workflow-builder.png) | [PNG](ui-screenshots/tablet/dark/03-workflow-builder.png) |
| 04 Projects list | [PNG](ui-screenshots/tablet/light/04-projects.png) | [PNG](ui-screenshots/tablet/dark/04-projects.png) |
| 05 Project detail — overview and uploads | [PNG](ui-screenshots/tablet/light/05-project-detail.png) | [PNG](ui-screenshots/tablet/dark/05-project-detail.png) |
| 06 Project detail — deliverables | [PNG](ui-screenshots/tablet/light/06-project-detail-deliverables.png) | [PNG](ui-screenshots/tablet/dark/06-project-detail-deliverables.png) |
| 06b Project detail — export gate and QA review | [PNG](ui-screenshots/tablet/light/06b-project-detail-export-qa.png) | [PNG](ui-screenshots/tablet/dark/06b-project-detail-export-qa.png) |
| 07 Artifacts list | [PNG](ui-screenshots/tablet/light/07-artifacts.png) | [PNG](ui-screenshots/tablet/dark/07-artifacts.png) |
| 08 Artifact detail — text-workflow:generate@5 | [PNG](ui-screenshots/tablet/light/08-artifact-detail.png) | [PNG](ui-screenshots/tablet/dark/08-artifact-detail.png) |
| 09 Runs list | [PNG](ui-screenshots/tablet/light/09-runs.png) | [PNG](ui-screenshots/tablet/dark/09-runs.png) |
| 10 Run detail — waiting for approval | [PNG](ui-screenshots/tablet/light/10-run-detail.png) | [PNG](ui-screenshots/tablet/dark/10-run-detail.png) |
| 11 Run detail — failed run with diagnostics | [PNG](ui-screenshots/tablet/light/11-run-failed.png) | [PNG](ui-screenshots/tablet/dark/11-run-failed.png) |
| 12 Approvals inbox and focused review panel | [PNG](ui-screenshots/tablet/light/12-approvals.png) | [PNG](ui-screenshots/tablet/dark/12-approvals.png) |
| 13 Batches list | [PNG](ui-screenshots/tablet/light/13-batches.png) | [PNG](ui-screenshots/tablet/dark/13-batches.png) |
| 14 Batch detail — succeeded batch | [PNG](ui-screenshots/tablet/light/14-batch-detail.png) | [PNG](ui-screenshots/tablet/dark/14-batch-detail.png) |
| 15 Organizations — local owner | [PNG](ui-screenshots/tablet/light/15-organizations.png) | [PNG](ui-screenshots/tablet/dark/15-organizations.png) |
| 16 Settings — host and host settings | [PNG](ui-screenshots/tablet/light/16-settings.png) | [PNG](ui-screenshots/tablet/dark/16-settings.png) |
| 16b Settings — Providers and Connections error state | [PNG](ui-screenshots/tablet/light/16b-settings-providers.png) | [PNG](ui-screenshots/tablet/dark/16b-settings-providers.png) |
| 16c Settings — backups, diagnostics, and errors | [PNG](ui-screenshots/tablet/light/16c-settings-backups.png) | [PNG](ui-screenshots/tablet/dark/16c-settings-backups.png) |
| 17 First-run setup | [PNG](ui-screenshots/tablet/light/17-setup.png) | [PNG](ui-screenshots/tablet/dark/17-setup.png) |
| 18 Not found | [PNG](ui-screenshots/tablet/light/18-not-found.png) | [PNG](ui-screenshots/tablet/dark/18-not-found.png) |
| 19 Navigation open (tablet/mobile) | [PNG](ui-screenshots/tablet/light/19-navigation-open.png) | [PNG](ui-screenshots/tablet/dark/19-navigation-open.png) |
| 25 Network sign-in | [PNG](ui-screenshots/tablet/light/25-network-sign-in.png) | [PNG](ui-screenshots/tablet/dark/25-network-sign-in.png) |
| 26 Network owner — API tokens | [PNG](ui-screenshots/tablet/light/26-settings-network-admin-tokens.png) | [PNG](ui-screenshots/tablet/dark/26-settings-network-admin-tokens.png) |
| 27 Network owner — device access | [PNG](ui-screenshots/tablet/light/27-settings-network-device-access.png) | [PNG](ui-screenshots/tablet/dark/27-settings-network-device-access.png) |
| 28 Viewer — read-only workflow builder | [PNG](ui-screenshots/tablet/light/28-workflow-builder-readonly.png) | [PNG](ui-screenshots/tablet/dark/28-workflow-builder-readonly.png) |
| 29 Viewer — organizations | [PNG](ui-screenshots/tablet/light/29-organizations-readonly.png) | [PNG](ui-screenshots/tablet/dark/29-organizations-readonly.png) |
| 30 Viewer — password and permission state | [PNG](ui-screenshots/tablet/light/30-settings-readonly.png) | [PNG](ui-screenshots/tablet/dark/30-settings-readonly.png) |
| 31 Reporting — organization workspace and definition editor | [PNG](ui-screenshots/tablet/light/31-reporting.png) | [PNG](ui-screenshots/tablet/dark/31-reporting.png) |
| 31b Reporting — report templates section | [PNG](ui-screenshots/tablet/light/31b-reporting-templates.png) | [PNG](ui-screenshots/tablet/dark/31b-reporting-templates.png) |
| 32 Project Reports — template override and generation form | [PNG](ui-screenshots/tablet/light/32-project-reports.png) | [PNG](ui-screenshots/tablet/dark/32-project-reports.png) |
| 32b Project Reports — allowed data preview | [PNG](ui-screenshots/tablet/light/32b-project-reports-preview.png) | [PNG](ui-screenshots/tablet/dark/32b-project-reports-preview.png) |
| 32c Project Reports — generation history and details | [PNG](ui-screenshots/tablet/light/32c-project-reports-history.png) | [PNG](ui-screenshots/tablet/dark/32c-project-reports-history.png) |

### Mobile (390 x 844)

| Screen | Light | Dark |
| --- | --- | --- |
| 01 Workflows catalog | [PNG](ui-screenshots/mobile/light/01-workflows-catalog.png) | [PNG](ui-screenshots/mobile/dark/01-workflows-catalog.png) |
| 02 Workflow detail (freelancer-onboarding-kit) | [PNG](ui-screenshots/mobile/light/02-workflows-detail.png) | [PNG](ui-screenshots/mobile/dark/02-workflows-detail.png) |
| 03 Workflow builder (text-workflow draft, published versions) | [PNG](ui-screenshots/mobile/light/03-workflow-builder.png) | [PNG](ui-screenshots/mobile/dark/03-workflow-builder.png) |
| 04 Projects list | [PNG](ui-screenshots/mobile/light/04-projects.png) | [PNG](ui-screenshots/mobile/dark/04-projects.png) |
| 05 Project detail — overview and uploads | [PNG](ui-screenshots/mobile/light/05-project-detail.png) | [PNG](ui-screenshots/mobile/dark/05-project-detail.png) |
| 06 Project detail — deliverables | [PNG](ui-screenshots/mobile/light/06-project-detail-deliverables.png) | [PNG](ui-screenshots/mobile/dark/06-project-detail-deliverables.png) |
| 06b Project detail — export gate and QA review | [PNG](ui-screenshots/mobile/light/06b-project-detail-export-qa.png) | [PNG](ui-screenshots/mobile/dark/06b-project-detail-export-qa.png) |
| 07 Artifacts list | [PNG](ui-screenshots/mobile/light/07-artifacts.png) | [PNG](ui-screenshots/mobile/dark/07-artifacts.png) |
| 08 Artifact detail — text-workflow:generate@5 | [PNG](ui-screenshots/mobile/light/08-artifact-detail.png) | [PNG](ui-screenshots/mobile/dark/08-artifact-detail.png) |
| 09 Runs list | [PNG](ui-screenshots/mobile/light/09-runs.png) | [PNG](ui-screenshots/mobile/dark/09-runs.png) |
| 10 Run detail — waiting for approval | [PNG](ui-screenshots/mobile/light/10-run-detail.png) | [PNG](ui-screenshots/mobile/dark/10-run-detail.png) |
| 11 Run detail — failed run with diagnostics | [PNG](ui-screenshots/mobile/light/11-run-failed.png) | [PNG](ui-screenshots/mobile/dark/11-run-failed.png) |
| 12 Approvals inbox and focused review panel | [PNG](ui-screenshots/mobile/light/12-approvals.png) | [PNG](ui-screenshots/mobile/dark/12-approvals.png) |
| 13 Batches list | [PNG](ui-screenshots/mobile/light/13-batches.png) | [PNG](ui-screenshots/mobile/dark/13-batches.png) |
| 14 Batch detail — succeeded batch | [PNG](ui-screenshots/mobile/light/14-batch-detail.png) | [PNG](ui-screenshots/mobile/dark/14-batch-detail.png) |
| 15 Organizations — local owner | [PNG](ui-screenshots/mobile/light/15-organizations.png) | [PNG](ui-screenshots/mobile/dark/15-organizations.png) |
| 16 Settings — host and host settings | [PNG](ui-screenshots/mobile/light/16-settings.png) | [PNG](ui-screenshots/mobile/dark/16-settings.png) |
| 16b Settings — Providers and Connections error state | [PNG](ui-screenshots/mobile/light/16b-settings-providers.png) | [PNG](ui-screenshots/mobile/dark/16b-settings-providers.png) |
| 16c Settings — backups, diagnostics, and errors | [PNG](ui-screenshots/mobile/light/16c-settings-backups.png) | [PNG](ui-screenshots/mobile/dark/16c-settings-backups.png) |
| 17 First-run setup | [PNG](ui-screenshots/mobile/light/17-setup.png) | [PNG](ui-screenshots/mobile/dark/17-setup.png) |
| 18 Not found | [PNG](ui-screenshots/mobile/light/18-not-found.png) | [PNG](ui-screenshots/mobile/dark/18-not-found.png) |
| 19 Navigation open (tablet/mobile) | [PNG](ui-screenshots/mobile/light/19-navigation-open.png) | [PNG](ui-screenshots/mobile/dark/19-navigation-open.png) |
| 25 Network sign-in | [PNG](ui-screenshots/mobile/light/25-network-sign-in.png) | [PNG](ui-screenshots/mobile/dark/25-network-sign-in.png) |
| 26 Network owner — API tokens | [PNG](ui-screenshots/mobile/light/26-settings-network-admin-tokens.png) | [PNG](ui-screenshots/mobile/dark/26-settings-network-admin-tokens.png) |
| 27 Network owner — device access | [PNG](ui-screenshots/mobile/light/27-settings-network-device-access.png) | [PNG](ui-screenshots/mobile/dark/27-settings-network-device-access.png) |
| 28 Viewer — read-only workflow builder | [PNG](ui-screenshots/mobile/light/28-workflow-builder-readonly.png) | [PNG](ui-screenshots/mobile/dark/28-workflow-builder-readonly.png) |
| 29 Viewer — organizations | [PNG](ui-screenshots/mobile/light/29-organizations-readonly.png) | [PNG](ui-screenshots/mobile/dark/29-organizations-readonly.png) |
| 30 Viewer — password and permission state | [PNG](ui-screenshots/mobile/light/30-settings-readonly.png) | [PNG](ui-screenshots/mobile/dark/30-settings-readonly.png) |
| 31 Reporting — organization workspace and definition editor | [PNG](ui-screenshots/mobile/light/31-reporting.png) | [PNG](ui-screenshots/mobile/dark/31-reporting.png) |
| 31b Reporting — report templates section | [PNG](ui-screenshots/mobile/light/31b-reporting-templates.png) | [PNG](ui-screenshots/mobile/dark/31b-reporting-templates.png) |
| 32 Project Reports — template override and generation form | [PNG](ui-screenshots/mobile/light/32-project-reports.png) | [PNG](ui-screenshots/mobile/dark/32-project-reports.png) |
| 32b Project Reports — allowed data preview | [PNG](ui-screenshots/mobile/light/32b-project-reports-preview.png) | [PNG](ui-screenshots/mobile/dark/32b-project-reports-preview.png) |
| 32c Project Reports — generation history and details | [PNG](ui-screenshots/mobile/light/32c-project-reports-history.png) | [PNG](ui-screenshots/mobile/dark/32c-project-reports-history.png) |
