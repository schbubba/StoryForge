# StoryForge UI Screenshots

*As of 2026-12-16*

These screenshots show the StoryForge local-mode host UI, captured on 2026-12-16 at `http://127.0.0.1:5180`. The views use local sample data: one migrated project, three completed `freelancer-onboarding-kit` runs, and 36 artifact versions. The network-mode login page and the separate mobile connect shell are outside this set.

## 1. Workflows catalog

The default Workflows page lists all four workflow packages. No package is selected.

![Workflows catalog](ui-screenshots/01-workflows.png)

## 2. Workflow detail: inputs and steps

The `freelancer-onboarding-kit` package is selected. The page shows the project selector, the brief input, and the package steps.

![Workflow detail](ui-screenshots/02-workflows-detail.png)

## 3. Projects

The Projects page has the create-project form, the archived filter, and the project list. The workspace has one migrated project, `Unfiled runs`, with three runs.

![Projects](ui-screenshots/03-projects.png)

## 4. Project detail: runs and artifacts

The `Unfiled runs` project page shows its status and archive action, the Review queue, the project runs, and the start of the artifact list. The page continues with the remaining artifact families below this view.

![Project detail](ui-screenshots/04-project-detail.png)

## 5. Artifact detail

The artifact detail view for an approved step output shows its metadata, content hash, JSON preview, and parent and child status.

![Artifact detail](ui-screenshots/05-artifact-detail.png)

## 6. Runs

The Runs page lists recent workflow runs on this host with status, workflow, run ID, and update time.

![Runs](ui-screenshots/06-runs.png)

## 7. Run detail

The run detail page shows the selected run, its status, steps, outputs, and approval decision.

![Run detail](ui-screenshots/07-run-detail.png)

## 8. Settings

The Settings page shows the host origin, access mode, local account, API link, application API details, and data note.

![Settings](ui-screenshots/08-settings.png)

## 9. First setup

The first-setup page is available at `/setup` for creating the owner account from the host setup token.

![First setup](ui-screenshots/09-setup.png)
