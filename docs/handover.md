# Maintainer handover and support-readiness package

Status: draft handover package prepared on 2026-12-23 for issue #986 and updated
on 2026-12-26 for the implemented reporting and platform calendar modules; issue
#986 moved to the [external-dependency backlog](backlog/README.md) on
2026-12-25 because the remaining ownership and external confirmations are not
in the repository. This package is not complete. It records what is in the
repository today and which ownership or external confirmations are still open.
It does not contain credentials, private personal data, account recovery data
or a contractual service-level agreement.

Related documents: [support model](support.md),
[compatibility policy](compatibility.md), [operator guide](operator-guide.md),
[administrator guide](admin-guide.md), [end-user guide](getting-started.md),
[documentation index](README.md), [provenance register](provenance.md) and
[supply-chain policy](supply-chain/README.md).

## Repository and architecture tour

CronusFlow is a declarative workflow host with three layers: a React UI and
native connect shell, a .NET 8 host that owns state and `/api`, and a Python
FastAPI runtime that executes model, media and workflow step calls. The host
stores state in SQLite databases under `<data>/`; a run snapshots the workflow
package it started from.

| Path | What it owns | Start here |
|---|---|---|
| `README.md` | Product overview, current capabilities, repository layout, known limits | [README](../README.md) |
| `AGENTS.md` | Required review and landing process for agents and maintainers | [AGENTS.md](../AGENTS.md) |
| `CONTRIBUTING.md` | Proprietary licence, contribution/IP terms and pull-request process | [CONTRIBUTING.md](../CONTRIBUTING.md) |
| `LICENSE`, `NOTICE` | Outbound licence and third-party notice | [provenance register](provenance.md) |
| `docs/` | Current guides, compatibility policy, design records, reports and history | [docs index](README.md) |
| `dotnet/src/CronusFlow.App` | Host composition root, CLI (`workflow`, `project`, `diagnostics`, `audit`, `backup`, `update`, `web`), web API, auth, backups, audit | [`dotnet/README.md`](../dotnet/README.md) |
| `dotnet/src/CronusFlow.Conductor` | Package discovery, validation, runs, approvals, leases, artifacts | [architecture](design/architecture.md) |
| `dotnet/src/CronusFlow.Core` | Contracts, projects, artifacts, diagnostics, workflow primitives | [architecture](design/architecture.md) |
| `dotnet/src/CronusFlow.Operations` | Separate `operations.db`: rules, resources, integrations, saved views | [business operations](design/business-operations-layer.md) |
| `dotnet/src/CronusFlow.Reporting` | Separate `reporting.db`: definitions, templates, jobs, snapshots, renderers and lineage | [reporting design](design/document-reporting-services.md) |
| `dotnet/src/CronusFlow.Calendar` | Separate `calendar.db`: calendars, events, recurrence, feeds, sync state and retention | [platform calendar](design/platform-calendar.md), [interoperability verification](reports/platform-calendar-interoperability-verification.md) |
| `dotnet/src/InferencePlatform.Contracts` and `.Client` | Provider-neutral contracts and generated HTTP/SSE client | [`dotnet/README.md`](../dotnet/README.md) |
| `src/inference/` | FastAPI runtime, providers, media engines, vault, MCP gateway, workflow steps | [`docs/inference-service.md`](inference-service.md) |
| `ui/` | React web client and Capacitor connect shell | [`ui/README.md`](../ui/README.md) |
| `integrations/` | Declarative inference and media definitions | [declarative integrations](design/declarative-integrations.md) |
| `workflows/`, `archive/workflows/` | Five default workflow packages; two archived short-drama packages | [workflow packages](../workflows/README.md) |
| `schemas/` | JSON schemas for integration definitions | [integration docs](design/declarative-integrations.md) |
| `scripts/`, `tests/`, `.github/workflows/` | Packaging, supply-chain, docs/link checks, CI gates and tests | [CI workflow](../.github/workflows/ci.yml) |
| `docs/design/` | Decision records and target designs; some parts are plans, not shipped behavior | [docs index](README.md) |

Key decisions already recorded in the repository:

- **Product brand:** retain CronusFlow and clean legacy user-visible names;
  keep legacy compatibility identifiers for data roots, environment keys,
  storage keys and wire IDs. See [brand decision](design/brand-decision.md)
  (owner decision, 2026-12-23).
- **Story production scope:** archive `short-drama-episode` and
  `short-drama-production` from the default distribution while preserving
  identities and run snapshots. See
  [story-production scope](design/story-production-scope.md) (owner decision,
  2026-12-23, Option 3).
- **Licence and IP:** proprietary, all rights reserved; CLA-style contribution
  terms; no open-source licence; provenance register and supply-chain
  inventory. See [LICENSE](../LICENSE), [NOTICE](../NOTICE),
  [CONTRIBUTING.md](../CONTRIBUTING.md), [provenance](provenance.md) and
  [supply-chain policy](supply-chain/README.md). Formal legal review and the
  copyright holder's legal name remain external dependencies in the
  [external-dependency backlog](backlog/README.md).
- **Compatibility policy:** contract versions, v1 freeze trigger, deprecation
  window, migrations and changelog process. See
  [compatibility policy](compatibility.md) (effective 2026-12-23).

## Subsystem ownership map

The repository records the repository owner account (`schbubba`) but does not
record named maintainers for each subsystem. The table uses roles only and
keeps private contact details out. The repository owner must name people for
the other roles and record a backup for each before a handover completes.

| Role | Current holder (repository evidence, 2026-12-23) | Responsibility |
|---|---|---|
| Repository owner | GitHub account `schbubba`, admin on `schbubba/CronusFlow` | Final scope/legal/brand decisions, repo administration, release approval, licensing and owner confirmations. |
| Release manager | Repository owner; delegate by written note | Release checklist, version/changelog, evidence, package and rollback plan. |
| Host/.NET maintainer | Not named in repository; repository owner acts | `dotnet/`, host API, auth/RBAC, storage, audit, upgrades, installer scripts. |
| Python runtime maintainer | Not named in repository; repository owner acts | `src/inference/`, providers, vault, media adapters, MCP gateway, runtime upgrades. |
| UI maintainer | Not named in repository; repository owner acts | `ui/`, routes, accessibility, generated types and screenshot reports. |
| Operations maintainer | Not named in repository; repository owner acts | `CronusFlow.Operations`, rules/resources/integrations and operations UI. |
| Reporting maintainer | Not named in repository; repository owner acts | `CronusFlow.Reporting`, reporting store/jobs/renderers, reporting host API and reporting UI. |
| Calendar maintainer | Not named in repository; repository owner acts | `CronusFlow.Calendar`, calendar host API/feeds/sync worker, calendar UI and calendar runtime secrets. |
| Security contact / escalation | Repository owner via [SECURITY.md](../SECURITY.md) and [CONTRIBUTING.md](../CONTRIBUTING.md) | Security reports and coordinated disclosure. GitHub private vulnerability reporting is enabled (verified 2026-12-23); reports use the private advisory form in [SECURITY.md](../SECURITY.md). |
| Support triage | Repository owner; named maintainers when recorded | Issue labels, severity, response targets and escalation per [support model](support.md). |

Continuity gap: there is currently one recorded owner account and no second
recorded maintainer or repository administrator. The owner should add a backup
administrator and name subsystem owners before handover; without that, the
project has key-person risk. Record the names, confirmations and inventory in
the
[handover acceptance evidence template](reports/external-acceptance-handover-2026-12-28.md).

Module ownership notes after the 2026-12-23 maintainability splits (#990) and
the 2026-12-28 new-module maintainability splits (#641):
- Host security and RBAC remain under `dotnet/src/CronusFlow.App/Security/`:
  route policy is in `RbacAuthorization.cs` and `RbacAccess.cs`; auth routes in
  `AuthEndpoints.cs` with `AuthEndpoints.Helpers.cs`; role resolution in
  `RbacService.cs` with `RbacService.Projects.cs`; stores in `SecurityStore.*.cs`.
- Audit transport is split between `Audit/AuditServer.cs` and
  `Audit/AuditServer.Helpers.cs`.
- Operations HTTP handlers live in `Web/Operations/OperationsEndpoints.*.cs`
  (including `OperationsEndpoints.Work.*.cs` for work items, assignment, queues
  and details); workflow run artifacts are in `WorkflowRunApi.Artifacts.cs`
  and evaluation helpers in `WorkflowEvaluationValidator.Leaves.cs`.
- `CronusFlow.Operations` storage splits by cohesive partials; database
  migrations 4–15 are in `OperationsStore.Schema.cs`, with separate partials
  for runs dispatch/reconciliation, work-item lifecycle/state/readiness,
  teams/queues, definitions, operations and records.
- Runtime splits include `contracts/diagnostics_fingerprint.py`, help split
  out of `mcp/bridge.py`, `mcp/tools.py`, `workflow/service.py`,
  `scripts/mcp_smoke.py` and `scripts/measure_diagnostics.py`; UI splits include
  `WorkflowModelEditorField.tsx`/`workflowModelEditorUtils.ts` and
  `organizations/AgentDetails.tsx`/`AgentCreateForm.tsx`.
- Full-instance backup read-only status API/UI live in
  `Web/Settings/FullInstanceBackupEndpoints.cs` and
  `ui/src/components/settings/host/FullInstanceBackupsPanel.tsx`; the CLI remains the owner of
  create/restore operations.
- Reporting host routes live under `Web/Reporting/`, calendar host routes and
  services under `Web/Calendar/`, and their UI under `ui/src/pages/ReportingPage.tsx`
  and `ui/src/pages/CalendarPage.tsx` with `ui/src/components/calendar/` components.
  Calendar storage, host routes, sync worker and UI modules are split into
  cohesive partials and helpers (#1124–#1126). Webhook, email, database,
  reporting and dated-record storage, host routes, providers and services are
  split into cohesive partials; RBAC route support is in
  `Security/RbacAuthorization.Support.cs`, backup restore in
  `Settings/FullInstanceBackupService.Restore.{References,Organizations}.cs`,
  provider settings transport in
  `Settings/ProviderSettingsTransport.{Secrets,Patch}.cs`, and workflow step
  validation in
  `Workflows/WorkflowStepValidator.{Expressions,ModelConnection,ReportDatabase}.cs`.
  The Email, Webhooks, Reporting, Calendar and Project UI modules are split
  into helpers and child components; the Python email secret update route uses
  extracted helpers. Keep new files below the nightly review thresholds.

## Release ownership checklist

The release manager owns this checklist. The command details stay in the
[operator guide](operator-guide.md); do not duplicate them here.

1. **Scope and issue state.** Confirm the release scope, linked issues and
   acceptance evidence. Confirm no unreviewed change lands; follow
   [AGENTS.md](../AGENTS.md) and the pull-request workflow in
   [CONTRIBUTING.md](../CONTRIBUTING.md).
2. **Compatibility and changelog.** Check
   [compatibility policy](compatibility.md): contract versions and docs agree,
   a changelog entry exists for each user-visible or contract change, and
   migrations name the backup/rollback step in
   [CHANGELOG.md](../CHANGELOG.md). Move `Unreleased` entries under the release
   version and date.
3. **CI gates.** Inspect all checks for the exact commit. Required checks are
   `Python tests`, `OpenAPI drift` and `C# client`. Also inspect `Ruff`,
   `Dependency audit`, `SBOM and licence inventory`, `Python tests (Windows)`,
   `UI`, `Package build` and both `Package smoke` jobs. A red non-required job
   is still a regression. The docs link check runs in the Ruff job and Python
   tests.
4. **Dependencies and licence evidence.** Regenerate and review the SBOM and
   licence inventory from the exact commit, and keep the `release-evidence`
   artifact with the package. Update [provenance register](provenance.md) when
   a change adds an asset, dependency, provider/model definition or other
   material with licence or provenance relevance. See
   [supply-chain policy](supply-chain/README.md). This is engineering evidence,
   not legal clearance.
5. **Package build and smoke.** Build the UI and package for Linux and Windows
   per the [operator guide](operator-guide.md#install-the-package), and confirm
   both `Package smoke` and `Full backup acceptance` jobs passed, plus the Linux
   `Upgrade rollback` job; run `scripts/upgrade-rollback.ps1` locally for the
   Windows acceptance flow. CI smoke and acceptance jobs build temporary
   packages and upload no host package; they do not test a physical clean
   machine.
6. **Signing and update check.** The package scripts support opt-in signing
   hooks: `CRONUSFLOW_RELEASE_SIGNING_KEY_FILE` for a detached ECDSA P-256
   archive signature and `CRONUSFLOW_SIGN_CERT_PFX`/`CRONUSFLOW_SIGN_CERT_PASSWORD`
   for Windows Authenticode. No production signing key or certificate is
   configured in the repository; unsigned local builds are marked
   `unsigned-local-build` in `SIGNING.txt`. The release owner must supply and
   custody the production secrets outside the repository and publish the public
   verification key out of band. The verified update check is an explicit CLI
   command (`CronusFlow.App update check`); there is no background check or
   auto-install.
7. **Operator notes for the release.** Add upgrade/rollback notes for any
   migration or deprecated contract, and ensure the [operator guide](operator-guide.md)
   and [compatibility policy](compatibility.md) are current. Remind operators
   to back up host data and audit before an upgrade.
8. **Publish and verify.** The CI `Package build` job uploads
   `release-evidence` for the Python sdist/wheel, `dist/supply-chain/` and a
   `release-evidence.json` manifest for that commit. For the host folder
   package, build locally or on the release machine per the operator guide,
   generate `dist/supply-chain` evidence before packaging, then run after
   packaging:
   `python scripts/generate_supply_chain_evidence.py --artifact <archive> --output-dir dist/supply-chain --source-revision "$(git rev-parse HEAD)"`
   to bind the archive hash and commit id. Keep the archive, its `.sha256`
   file and matching evidence together. CI `Package smoke` artifacts are
   temporary and are not a distributable package. Never mix evidence from
   different commits. Verify the git commit id and artifact hashes.
9. **Rollback plan.** Keep the previous version in `<root>/history` and the
   pre-upgrade backup. Host and runtime contract versions move together. If a
   schema migration prevents an older build from reading the data, restore the
   pre-upgrade backup with the older version. Record the rollback decision.
10. **Post-release.** Announce deprecations and breaking changes as required
    by the compatibility policy and update [CHANGELOG.md](../CHANGELOG.md) and
    documentation links.

## Incident escalation and support model

The day-to-day support model, severity definitions, triage labels and internal
response targets are in [support model](support.md). Summary:

- **Support channel:** GitHub issues on `schbubba/CronusFlow`. Use the existing
  labels (`priority:high`, `priority:medium`, `priority:low`, `system:*`,
  `area:*`, `documentation`, `enhancement`, `accessibility`). There is no
  email, phone or chat support channel recorded.
- **Severity and escalation:** a suspected Critical issue goes to the
  repository owner directly; other issues are triaged by maintainers and
  escalated by subsystem. The [support model](support.md) gives definitions
  and internal targets, which are not a contractual SLA.
- **Operational incident:** preserve logs and diagnostics (`diagnostics`,
  `diagnostics --errors`, `<data>/logs/`, audit trail), check
  `/api/health/ready` and `diagnostics`, stop the host before restoring a
  backup, and keep secrets out of issues. Restore/recovery steps are in the
  [operator guide](operator-guide.md#backups-and-restore).
- **Security incident or vulnerability:** do not post details in a public
  issue. Follow [SECURITY.md](../SECURITY.md): GitHub private vulnerability
  reporting is enabled (verified 2026-12-23), so submit reports through the
  repository's private advisory form. If the form is unavailable, contact the
  repository owner through GitHub account `schbubba` (the only recorded owner
  account) without sending technical details, as required by
  [CONTRIBUTING.md](../CONTRIBUTING.md). Use
  [Security overview](security-overview.md),
  [Network security mode](security-network-mode.md),
  [security audit](design/security-audit.md) and
  [deployment topologies](design/deployment-topologies.md#6-threat-model-and-trust-boundaries)
  for boundaries and residual risk. If reporting settings change, update
  `SECURITY.md` and this section together.
- **Third-party vulnerability reporting:** follow the vendor's coordinated
  disclosure process; do not include provider keys or customer data in a
  report.

## External accounts, keys, certificates and domains

This list records external dependencies that are not in the repository. It
does not contain secret values or account recovery data.

| Dependency | Use | Current state (2026-12-23) | Owner / continuity | Renewal or continuity action |
|---|---|---|---|---|
| GitHub repository `schbubba/CronusFlow` | Source, issues, pull requests, code review, Actions | Public repository; owner account `schbubba` has admin. No second repository admin is recorded. | Repository owner | Before handover, add a successor admin and transfer or share ownership; keep an offline clone of the release evidence. Repository hosts no project-published package registry account. |
| GitHub Actions CI and review workflows | `ci.yml`, `nightly-review.yml`, `weekly-review.yml` | GitHub-hosted runners; actions pinned by commit SHA; workflows use the automatic `GITHUB_TOKEN` only (no repository secrets are referenced in the workflows). Nightly/weekly review comments use `GITHUB_TOKEN`. | Repository owner | Check workflow runs and token permissions after any repository transfer; no custom secret to rotate. |
| PyPI, NuGet, npm registries | Installing locked dependencies in CI and on build machines | Project does not publish packages to these registries; builds use committed lock files (`requirements-*.txt`, NuGet locks, `ui/package-lock.json`). | Repository owner / maintainers | Refreshing locks is a repository change; no project-owned registry account or publishing token exists to renew. Ensure CI and build machines can reach the registries. |
| Code signing key and certificate | Signing host executables and release archives | Hooks exist for ECDSA P-256 archive signatures and Windows Authenticode; CI smoke tests use ephemeral test keys. No production key or certificate is configured, so ordinary local builds are marked `unsigned-local-build` in `SIGNING.txt`. | Repository owner | Supply production secrets from outside the repository with documented owner, restricted access, expiry calendar, published public key and an emergency rotation/revocation step. |
| Host TLS CA and leaf certificate | Network-mode HTTPS and native device pinning | Created per installation (`data/certs/`) with `--create-cert`, or supplied by the operator as a PFX. Not repository-owned. | Installation operator | Certificates are included in encrypted full-instance backups; keep a protected separate copy too. Replace/recreate and re-pair devices on rotation. See [operator guide](operator-guide.md#tls-and-certificate-rotation). |
| Domain and DNS | Public product web address, email or provider callbacks | None recorded in the repository. Product name is CronusFlow with "A StrangeWave project" attribution in README only; no domain is configured in code. | Repository owner | If a domain is added, record registrar, DNS provider, renewal date, 2FA recovery and owner outside the repo. The owner must confirm whether any brand/domain assets exist outside the repository. |
| Inference and media provider accounts (for example OpenAI, Anthropic, Together, Kokoro, Deepgram, ACE-Step, local LM Studio, LocalAI and llama.cpp) | Optional model, speech, image, music and effect calls | No project-owned accounts, keys or billing in the repository. Operators and users configure their own connections; keys are stored in the runtime vault or user connections. | Installation operator / end user | Rotate or revoke keys at the provider; keep credentials out of backups, tickets and the repository. Provider definitions are in `integrations/`; provider terms are the operator's responsibility. |
| Runtime vault and encryption key | Managed provider and connection credentials on a runtime | Created per runtime installation under the runtime `secrets/` directory; excluded from partial host backups, and included inside encrypted full-instance backups. | Installation operator | Back up with encrypted full-instance backups or the passphrase-protected `python -m inference.storage.vault_cli export`; restore on another OS user/machine with `import`, and rotate with `rotate`. Losing all keys means managed credentials must be re-entered. |
| GitHub repository security settings | Secret scanning, push protection, Dependabot updates, private vulnerability reporting | Secret scanning, push protection and Dependabot security updates are disabled; private vulnerability reporting is enabled (verified 2026-12-23). | Repository owner | Keep private vulnerability reporting enabled and monitor advisory notifications; evaluate the remaining controls. Issue #972 published [SECURITY.md](../SECURITY.md) with the private advisory link. |

No credentials, private account recovery data or personal contact details are
recorded in this handover package. Keep them in the owner's private password
manager and share them only through a transfer process.

## Open owner confirmations

The handover package is not complete until the owner confirms or closes these
items:

- Named subsystem owners, backup maintainers and a second repository
  administrator (currently only `schbubba` is recorded).
- Any external domain, DNS, brand assets or accounts outside the repository.
- The internal support targets and release cadence in [support.md](support.md).
- Keep GitHub private vulnerability reporting enabled and monitor advisory
  notifications; if repository settings change, update
  [SECURITY.md](../SECURITY.md). It was enabled and verified on 2026-12-23.
- Final legal/provenance confirmations and production signing-key/certificate
  custody for the existing signing hooks. Both are external dependencies in the
  [external-dependency backlog](backlog/README.md).

## Known risks and limitations

- **Key-person concentration:** one recorded repository owner and no named
  subsystem backup owners. See the ownership table and rolling issue #641 for
  active maintainability work.
- **Single-host architecture:** runs execute one at a time and business
  operations stay on one host with SQLite; there is no parallel scheduler or
  distributed queue. See [architecture](design/architecture.md) and
  [README known limitations](../README.md#known-limitations).
- **Partial host backups are incomplete by design:** the Settings host backup
  excludes `reporting.db`, `calendar.db`, `inference.db`, `audit.db`, the
  runtime vault and key, `data/certs/`, logs and diagnostics. Use encrypted
  full-instance backups (schedule and retention supported via
  `CronusFlow:Backup`) or separate copies. Project backups exclude review, batch,
  operations, reporting and calendar data. Test restores.
- **Upgrade and rollback evidence:** real two-version install/upgrade/rollback
  acceptance runs on Linux in CI with a loopback runtime stub; run
  `scripts/upgrade-rollback.ps1` locally for Windows acceptance. The flow does
  not exercise a real provider or physical clean machine. Forward-only schema
  migrations can still block a rollback without a pre-upgrade backup.
- **Signing and update check:** signing hooks and a manual verified update-check
  CLI exist, but no production signing certificate is configured and there is
  no background update check or auto-install. Unsigned local builds are marked
  in `SIGNING.txt`. Automated accessibility checks run in Browser E2E. A partial
  manual Edge/NVDA keyboard walk and 200% browser zoom check was recorded on
  2026-12-24; full manual coverage remains a follow-up in the
  [accessibility verification report](reports/accessibility-verification.md).
- **Security documentation and disclosure:** [SECURITY.md](../SECURITY.md) and
  the [security overview](security-overview.md) are published; private
  vulnerability reporting is enabled (verified 2026-12-23) and reports use the
  private advisory form. Remote
  runtime audit uses the optional authenticated TLS audit listener, but that
  listener still runs in the host process/OS account. Residual risks are in the
  [deployment](design/deployment-topologies.md#6-threat-model-and-trust-boundaries)
  and [audit](design/security-audit.md#6-threat-model-and-risk-register)
  risk registers.
- **Licence and legal status:** owner approved the proprietary policy
  direction on 2026-12-23, but formal legal review, final copyright-holder
  wording and some package metadata confirmations remain external dependencies
  in the [external-dependency backlog](backlog/README.md). The repository
  documents are not legal advice or clearance opinions.
- **Provider and media limits:** live provider runs are not in the automated
  suites; effects and generative video use deterministic fakes; `timeline.render`
  needs ffmpeg. See [provider acceptance requirements](provider-acceptance-requirements.md).
- **Documentation debt:** design records contain plans and historical notes
  that are not all shipped behavior. The [docs index](README.md) separates
  current guides, design records and history; the
  [external-dependency backlog](backlog/README.md) records the remaining
  clean-environment guide acceptance, and workflow examples and authoring
  guidance are in the workflow docs.
- **CI gate scope:** `main` requires `Python tests`, `OpenAPI drift` and
  `C# client`; other jobs run and are treated as regressions but are not
  required checks. See [README contributing](../README.md#contributing).

## Handover walkthrough record

- **Date:** 2026-12-23
- **Reviewer:** independent `freebuff-auditor` re-review, no files changed.
- **Result:** draft package only; **not a clean pass**. This record does not
  complete handover acceptance; remaining external dependencies are in the
  [external-dependency backlog](backlog/README.md).
- **Checked:** docs were compared with repository source constants and routes.
  Focused checks passed: docs link check, 27 Python tests, Ruff, and the
  focused .NET workflow-builder copy/import schema test. `git diff --check` was
  clean.
- **Open gaps:**
  - No clean-environment host/UI install, run or browser walkthrough at the
    time of this review; the remaining guide acceptance is in the
    [external-dependency backlog](backlog/README.md). Later #977/#976/#979 work added
    real-package upgrade/rollback, full-backup restore and signing smoke checks
    on Linux and Windows CI runners, but not a physical clean-machine drill.
  - At the time of the #986 draft review, security disclosure was incomplete:
    no root `SECURITY.md`, GitHub private vulnerability reporting disabled, and
    only the owner GitHub account `schbubba` recorded. Later #972 work publishes
    `SECURITY.md` and the security overview and enabled GitHub private
    vulnerability reporting (verified 2026-12-23); see the ownership table
    above.
  - No named subsystem owners, backup maintainers or second repository
    administrator; only `schbubba` is recorded.
  - No owner confirmation for external domain/DNS/brand assets/accounts or for
    internal support targets and release cadence.
  - Legal/provenance confirmations remain external dependencies in the
    [external-dependency backlog](backlog/README.md). Later #979 work added
    signing hooks and a manual update-check CLI (production certificate
    custody is still an owner decision), and #976 work added encrypted
    full-instance backup/restore with schedule and retention; see the updated
    sections above.
  - No external account or key inventory verification beyond repository
    evidence.

### Manual acceptance addendum (2026-12-24)

An isolated temporary-root walkthrough was run on a Windows workstation from
commit `ddc7fc8`, package `1.0.0-manual` (unsigned local build). Results and
limits are recorded in the
[accessibility verification report](reports/accessibility-verification.md) and
[deployment guide clean-environment record](deployment-guide.md#acceptance-record-2026-12-24-partial).
This was not a fresh machine or VM and not a second-reviewer handover review.

- **Recorded:** package install, pinned runtime dependency install into the
  bundled Python, local setup and project/workflow/artifact run, all shipped
  packages validated by CLI, Network mode on loopback with a certificate, owner
  login, pairing page, device pairing, immediate revocation, replacement
  certificate import with `restartRequired`, preflight, restart with new
  fingerprint, old-fingerprint pairing rejection and new pairing; encrypted
  full-instance backup, restore into a clean path, audit verification, restored
  host readiness and data checks; deployment acceptance script; and the
  two-version upgrade/rollback script (install A,
  seed and verify data, upgrade to B with legacy workflow preservation,
  failed-install safety, rollback to A, and step-contract mismatch). The
  runtime ran a loopback OpenAI-compatible stub, not a live provider.
- **Still open:** a fresh physical machine or VM; an explicit LAN address and
  firewall check; HTTPS UI sign-in in a browser that trusts the test
  certificate; physical Android/iOS pairing and pinned-TLS behavior;
  second-reviewer handover review; named subsystem owners, backup maintainers
  and an alternate repository administrator; owner confirmations for external
  accounts/DNS/brand assets, support targets and release cadence; external
  account/key inventory; legal and provenance confirmations; and the
  production-signing decision. These are tracked in the
  [external-dependency backlog](backlog/README.md), not marked complete.

## Design-decision index

| Record | Status / decision |
|---|---|
| [Brand decision](design/brand-decision.md) | Owner decision, 2026-12-23: retain CronusFlow; clean legacy user-visible names; keep "A StrangeWave project" in README and About only; preserve compatibility identifiers. |
| [Story-production scope](design/story-production-scope.md) | Owner decision, 2026-12-23: Option 3; archive story packages from default distribution; preserve identities and compatibility notes. |
| [Compatibility policy](compatibility.md) | Current engineering policy, 2026-12-23; v1 not frozen until first external client; contract versions and deprecation/support windows recorded. |
| [Provenance and IP register](provenance.md) | Owner approved proprietary direction on 2026-12-23; legal review and copyright-holder confirmation remain external dependencies in the [external-dependency backlog](backlog/README.md). |
| [Supply-chain policy](supply-chain/README.md) | Current licence policy, SBOM generation and exceptions; engineering evidence, not legal clearance. |
| [Target architecture](design/architecture.md) | Target design with current-state notes and API inventory; §6.1 points to the compatibility policy. |
| [Declarative workflow packages](design/declarative-workflows.md) | Package format and validation; schema v1/v2 rules. |
| [Organization-aware roles and RBAC](design/organization-rbac.md) | Current roles, permissions, lifecycle, invitations, service identities and isolation. |
| [Declarative agents](design/declarative-agents.md) | Current agent profiles, instruction revisions, tokens and attribution; no autonomous host loop. |
| [Business operations layer](design/business-operations-layer.md) | Current operations module and phase decisions; scope limits recorded. |
| [Deployment topologies](design/deployment-topologies.md) | Current state checked 2026-12-20; supported topologies T1–T5, threat model, risk register and follow-ups. |
| [Network security mode](security-network-mode.md) | Current local and network mode controls, setup, pairing, MCP OAuth and trust boundary. |
| [Platform security audit](design/security-audit.md) | Current append-only hash-chained audit service, API/CLI backup and limits. |
| [Platform diagnostics](design/diagnostics.md) | Current diagnostics bundles, occurrence store and redaction. |
| [MCP server](design/mcp-server.md) | Current stdio and Network `/mcp` behavior, OAuth and tool surface limits. |
| [Provider credentials](design/provider-credentials.md) | Current managed vault and deprecated environment fallback. |
| [Workflow organization scoping](design/workflow-organization-scoping.md) | Current installation/organization package visibility and ownership rules. |
| [Workflow builder](workflow-builder.md) | Current authoring, validation, draft test and publish workflow. |
| [Install, upgrade and roll back](install-and-upgrade.md) | Current build, install, upgrade, rollback, runtime, MCP and signing operator reference. |
| [Review cadence](design/review-cadence.md), [weekly review cycle](design/weekly-review-cycle.md), [label taxonomy](design/label-taxonomy.md) | Current maintainer review and label conventions. |
| [External verification research](research/README.md) | Active external-verification notes; closed and unscheduled research is in Git history. |

Other design records are indexed in [docs/README.md](README.md); they are
reference material, not a statement that every described item is shipped.
