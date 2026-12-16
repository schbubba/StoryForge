# StoryForge UI Screenshots

*As of 2026-12-16*

These screenshots show the StoryForge local-mode host UI, captured on 2026-12-16 at `http://127.0.0.1:5181`. The views use local sample data: one migrated project, three completed `freelancer-onboarding-kit` runs, and 36 artifact versions. The network-mode login page and the separate mobile connect shell are outside this set.

The set covers three browser viewport sizes:

- Desktop: 1280 x 900
- Tablet: 768 x 1024
- Mobile: 390 x 844

These are resized browser viewports, not physical device tests. The desktop images show the full page for short pages and a focused part of longer pages. Most tablet and mobile images show one viewport height; short pages fit in full, and detail views scroll to the selected section.

The local host ran without a runtime admin token, so the Settings view reports runtime readiness as degraded.

## Desktop (1280 x 900)

### 1. Workflows catalog

The default Workflows page lists all five workflow packages. No package is selected.

![Desktop workflows catalog](ui-screenshots/01-workflows.png)

### 2. Workflow detail: metadata and inputs

The `freelancer-onboarding-kit` package is selected. The page shows the package metadata, project selector, required inputs, and final outputs. Models and steps continue below this view.

![Desktop workflow detail](ui-screenshots/02-workflows-detail.png)

### 3. Projects

The Projects page has the create-project form, the archived filter, and the project list. The host has one active migrated project, `Unfiled runs`, with three runs.

![Desktop projects](ui-screenshots/03-projects.png)

### 4. Project detail: overview, runs, and deliverables

The `Unfiled runs` project page shows its editable overview, uploads, runs, approvals, and deliverables. Export, QA review, and the artifact list continue below this view.

![Desktop project detail](ui-screenshots/04-project-detail.png)

### 5. Artifacts and artifact detail

The Artifacts page shows the artifact families and the selected bundle version with its metadata, content hash, JSON preview, lineage, and version comparison. Review controls continue below this view.

![Desktop artifact detail](ui-screenshots/05-artifact-detail.png)

### 6. Runs

The Runs page lists recent workflow runs on this host with project, workflow, and status filters.

![Desktop runs](ui-screenshots/06-runs.png)

### 7. Run detail

The run detail page shows run details, recovery, and deliverables. Steps and attempts continue below this view.

![Desktop run detail](ui-screenshots/07-run-detail.png)

### 8. Settings

The Settings page shows the host identity, origin, access mode, API link, runtime readiness, and host settings.

![Desktop settings](ui-screenshots/08-settings.png)

### 9. First setup

The first-setup page is available at `/setup` for creating the owner account from the host setup token.

![Desktop first setup](ui-screenshots/09-setup.png)

## Tablet (768 x 1024)

### 1. Workflows catalog

The package list stacks in one column above the detail placeholder.

![Tablet workflows catalog](ui-screenshots/tablet-01-workflows.png)

### 2. Workflow detail: metadata and inputs

The detail view shows the selected package metadata, project selector, and the start of the required inputs.

![Tablet workflow detail](ui-screenshots/tablet-02-workflows-detail.png)

### 3. Projects

The create-project form and project list stack in one column.

![Tablet projects](ui-screenshots/tablet-03-projects.png)

### 4. Project detail: overview

The project header, overview, and start of uploads fit the first view. Runs and later sections continue below.

![Tablet project detail](ui-screenshots/tablet-04-project-detail.png)

### 5. Artifact detail

The selected artifact version shows its metadata, content hash, JSON preview, lineage, and version comparison. The review section begins below.

![Tablet artifact detail](ui-screenshots/tablet-05-artifact-detail.png)

### 6. Runs

The Runs page shows its filters and run table. The table scrolls horizontally in narrow views.

![Tablet runs](ui-screenshots/tablet-06-runs.png)

### 7. Run detail

The run detail page shows run details, recovery, and deliverables. Steps and attempts continue below.

![Tablet run detail](ui-screenshots/tablet-07-run-detail.png)

### 8. Settings

The Settings page shows the host card and host settings. Providers and later sections continue below.

![Tablet settings](ui-screenshots/tablet-08-settings.png)

### 9. First setup

The first-setup form fits in one view.

![Tablet first setup](ui-screenshots/tablet-09-setup.png)

## Mobile (390 x 844)

### 1. Workflows catalog

The navigation wraps to two rows, and the package list fills the page width.

![Mobile workflows catalog](ui-screenshots/mobile-01-workflows.png)

### 2. Workflow detail: metadata and inputs

The selected package detail fills the page width with its metadata, project selector, and the start of the required inputs.

![Mobile workflow detail](ui-screenshots/mobile-02-workflows-detail.png)

### 3. Projects

The create-project form and project list fit in one mobile view.

![Mobile projects](ui-screenshots/mobile-03-projects.png)

### 4. Project detail: overview

The project header and overview fit the first mobile view. The later sections continue below.

![Mobile project detail](ui-screenshots/mobile-04-project-detail.png)

### 5. Artifact detail

The selected artifact version stacks its metadata, content hash, and the start of the JSON preview. Lineage and review controls continue below.

![Mobile artifact detail](ui-screenshots/mobile-05-artifact-detail.png)

### 6. Runs

The Runs filters stack above the table. The table scrolls horizontally.

![Mobile runs](ui-screenshots/mobile-06-runs.png)

### 7. Run detail

The run detail page shows the run header and Run details card. Recovery, deliverables, and steps continue below.

![Mobile run detail](ui-screenshots/mobile-07-run-detail.png)

### 8. Settings

The Settings page shows the host card in the first mobile view. Host settings continue below.

![Mobile settings](ui-screenshots/mobile-08-settings.png)

### 9. First setup

The first-setup form fits in one mobile view.

![Mobile first setup](ui-screenshots/mobile-09-setup.png)
