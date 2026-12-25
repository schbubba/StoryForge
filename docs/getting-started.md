# Getting started: end-user guide

This guide is for people who use StoryForge to create projects, run workflows,
review results and export deliverables. Installation and host settings are in
the [operator guide](operator-guide.md); organization setup is in the
[administrator guide](admin-guide.md).

Status: current flows checked against the source tree and UI routes on
2026-12-23. Screens, commands and limits come from the current build; planned
work is marked as not yet available instead of described as complete.

## Before you start

You need a running StoryForge host and an account:

- **Local mode (default):** the host runs on `http://127.0.0.1:5180` on your
  machine and acts as the local owner. Open the URL in a browser on the same
  machine.
- **Network mode:** open the HTTPS host URL you were given, such as
  `https://192.168.1.20:5180`, and sign in. Your administrator or operator gives
  you the URL and credentials.
- **Mobile shell:** pair the StoryForge app with a host from its connect screen
  or by scanning the pairing QR code from **Settings > Device access**. See
  [Network security mode](security-network-mode.md#pair-a-device).

The first start in local mode prints a one-time `setup token:`. Open
`/setup`, enter the token and choose the owner name and a password of at least
12 characters. The token expires after 15 minutes. This step is for the
installation owner; see [Network security mode](security-network-mode.md#first-setup).

## Main navigation

The top navigation opens these pages:

- **Workflows** - the workflow catalog of installation and organization
  packages, with a link to the workflow builder.
- **Projects** - projects, their files, runs, deliverables, QA and export.
- **Artifacts** - the artifact browser, versions, diffs, ratings and revisions.
- **Runs** - durable run records and run detail.
- **Approvals** - workflow approvals and standalone operations decisions.
- **Operations** - business operations: today view, operations, work items,
  queues, rules and failures, calendars, resources, reservations,
  integrations, reports and saved views.
- **Batches** - queued multi-run batches and their reports.
- **Organizations** - organization switching and membership settings.
- **Settings** - host, provider, connection, preference and, for the
  installation owner, TLS, backups, diagnostics, API tokens and device access.

The **Organization** selector in the header switches the active organization.
Projects, runs, artifacts and operations belong to the active organization. If
something is in another organization it is not shown.

## First project

1. Select **Projects** in the navigation.
2. In **New project**, enter a name and optional description, then select
   **Create project**. Duplicate names are allowed; the host uses the project id
   internally.
3. Open the new project. The project page shows its overview, files, runs,
   approval queue, deliverables, artifacts and export section.

A project belongs to one organization. You can archive and restore a project,
but there is no hard-delete action in this release.

## Run a workflow

1. Open **Workflows** and choose a package to inspect its version, inputs,
   outputs, models and steps. Installation packages are shared with every
   active organization; organization packages are visible only to their owner.
2. On the package detail, choose the project and fill in the required typed
   inputs, then select **Start run**. The project page **Runs** section links
   back to this catalog form. A run snapshots the package it started from, so
   a later package change does not change an existing run.
3. Follow the run on **Runs** or on the project page. A run can pause for an
   approval, resume after a host restart, cancel, retry a failed step or retry
   before its first step.
4. When a run needs a human decision, open **Approvals** or the run detail.
   Approval decisions are human-only. You can approve, reject or request
   changes; a change request re-opens the earlier approval in the same set for
   a new round.
5. If a step fails, read the error on the run detail. A timeout or unreachable
   runtime fails the step and run; retry the step or run when the runtime is
   available. The resume sweep only resumes queued or interrupted runs.

Runs execute one at a time on the host. There is no parallel scheduler.
Agent-started runs show the agent id, display-name snapshot, instruction
revision and instruction SHA-256 on run detail.

## Batches and operations

- **Batches** queue several runs for one project. They run one at a time, stop
  at each approval, and keep going after a failed child run. Open a batch to
  see its items and report; queued items can be cancelled.
- **Operations** holds organization-scoped business records: work items,
  queues, commitments, decisions, rules and failures, calendars, resources and
  reservations, integrations, reports and saved views. Operations are a separate
  area from workflow runs and can request runs through linked work items.
- The **Operations** home shows today and attention counts. Standalone
  operations decisions appear in the **Approvals** page under their own section.

## Review artifacts and quality

1. Successful step results become content-addressed artifacts with lineage.
2. Open **Artifacts** to search artifact families and versions, preview text,
   JSON, image, audio and video content, compare versions with a deterministic
   diff and review provenance.
3. Use artifact controls to approve or reject a version with a note, add a
   human rating (1 to 5), request a revision, and accept, reject or roll back a
   revision. Artifact review is separate from the run approval gate.
4. On a project, use the QA section to read stored QA reports and the latest
   review, check the export gate and its blockers, and run a QA report action
   when the flow needs one.

## Deliverables and export

- Open a project's deliverables section to see declared workflow outputs and
  the artifact versions produced by runs.
- Project export renders one Markdown file. The export gate must allow it;
  when blocked, the page names the open gate and its blockers. The export keeps
  source artifact, run and step lineage.
- Download the result from the project export section.

## Document reports

Document reports are generated from published definitions and templates. They
sit beside the existing project Markdown export and Operations exports; those
existing exports keep their current behavior.

- **Organization reports:** open **Reports** (`/reporting`) to see definitions,
templates, branding and generation history. You need `reporting.read` to view
reports. With `reporting.generate`, preview and generate an organization report
in XLSX, DOCX or PDF, then download the completed version from generation
history. **Operations > Reports** has an **Open document reports** link when
you can read reports.
- **Project reports:** open a project and go to its **Reports** section
  (`#project-reports`) to preview and generate reports from published project
definitions, choose an allowed published template, view generation history,
lineage and downloads. The project deliverables section has an **Open project
reports** link. The project scope requires `reporting.read` and
`reporting.generate` on the project.
- **Versions and lineage:** generation history shows the definition and
template versions, format, renderer version, state, output version and source
references. Downloading an older generation keeps that version unchanged.
**Refresh** reads current source data and creates a new output version linked
to the previous one; **Regenerate** uses the stored snapshot and reuses a
matching output version. Generated project reports also link to their source
artifact version in the artifact lineage view.
- **Truncation and privacy:** report tables show an explicit truncation note
when the row cap filters data. Operations reports exclude personal, contact,
assignee and raw event payload fields. PDF output is normalized for repeatable
hashes.

## Settings you can use as a user

Open **Settings** for your own preferences and connections:

- **Preferences:** locale, timezone, theme and default provider, model and
  reviewer. Preferences are scoped to your user.
- **Connections:** add inference or media connections with non-secret metadata
  and a write-only credential in the runtime vault, verify them, and grant
  allowed operations to projects. Installation defaults stay read-only.
- **Providers** shows installation provider and model controls; provider
  credentials are managed by the installation owner or by your own connection
  entry.
- In Network mode, **Change password** updates your own password. The
  installation owner manages API tokens, device pairing and TLS settings.

## Known limitations

- Core 1.0 covers the workflow builder, organizations and general workflows.
  The short-drama packages are archived and are not part of the default
  distribution; see the [story-production scope decision](design/story-production-scope.md).
- The production media path needs an image, speech, music and effect engine and
  ffmpeg for `timeline.render`. Automated suites use fake media engines. Real
  effect and generative video engines are not implemented.
- Approvals are human-only. Agents cannot approve or export, and the host does
  not run an autonomous agent loop.
- There is no real-time shared editing, cloud access or marketplace.
- Project export is one Markdown file; projects have archive and restore, not
  hard delete.
- Document reports have no schedule, workflow trigger or automatic delivery.
  Snapshots expire after 30 days and are cleaned up by an operator command, not
  a background job. PDF uses the bundled Chromium headless shell; only the
  first-slice XLSX, DOCX and PDF formats are supported. See the
  [operator guide](operator-guide.md#document-reporting-backup-restore-and-cleanup)
  for backup, restore and snapshot cleanup.
- Business operations stay on one host with SQLite. Outbound public webhooks,
  custom roles, field-level permissions and agent business-data writes are out
  of scope in this release.
- There is no production signing certificate and no automatic update service;
  local builds are marked as unsigned and the update check is a manual CLI
  command. Ask your operator for the release evidence and verify the package
  source. See [Signing and update checks](install-and-upgrade.md#signing-and-update-checks).

For setup, backups, upgrades and recovery, see the
[operator guide](operator-guide.md). For members, invitations and roles, see
the [administrator guide](admin-guide.md).
