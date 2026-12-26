# Documentation index

This page separates current guides and policies from design records and
historical material. For a task, start with the current guides; use design
records for engineering detail and treat historical summaries and valuation
snapshots as records, not current instructions.

Status: index checked against the documentation tree on 2026-12-26. See
`scripts/check_docs_links.py` for the relative-link and anchor check.

## Current guides and policies

| Document | Use |
|---|---|
| [Getting started: end-user guide](getting-started.md) | First setup, projects, running workflows, approvals, artifacts, QA and export. |
| [Administrator guide](admin-guide.md) | Organizations, onboarding and lifecycle, members, invitations, roles, agents, service identities, projects and operations. |
| [Operator guide](operator-guide.md) | Install, run, Network mode, remote runtime, providers, backups, upgrades, rollback, diagnostics, TLS, signing and hardening. |
| [Self-hosted deployment guide](deployment-guide.md) | Supported topologies, preflight checks, systemd/Windows supervision, firewall, HTTPS reverse proxy, remote runtime, backup/upgrade hooks, certificate rotation and acceptance. |
| [Security overview](security-overview.md) | Assets, actors, trust boundaries, implemented controls, residual risks, independent testing status and operator hardening checklist. |
| [Security policy and disclosure](../SECURITY.md) | Private vulnerability reporting path, supported versions, response expectations, safe-harbor intent and out-of-scope conditions. |
| [Compatibility, deprecation and release notes](compatibility.md) | Contract versions, API v1 freeze trigger, deprecation window, package migration path and changelog process. |
| [Maintainer handover](handover.md) | Ownership map, release checklist, incident escalation, external accounts, known risks and decision index. |
| [Support model](support.md) | Support channel, severity definitions, internal response targets, triage and escalation. |
| [External-dependency backlog](backlog/README.md) | Backlog items deferred for external services, credentials, devices, clean environments or legal review; not completion claims. |
| [Install, upgrade and roll back](install-and-upgrade.md) | Packaging, installation, runtime setup, MCP gateway, upgrade, rollback, signing and test limits. |
| [Network security mode](security-network-mode.md) | Local and Network access modes, first setup, pairing, users, MCP OAuth, rate limits and trust boundary. |
| [Workflow builder](workflow-builder.md) | Creating, editing, validating, testing and publishing workflow packages in the app. |
| [Workflow authoring guide](workflow-authoring.md) | Package layout, schema rules, step and model authoring, examples, validation and acceptance runs. |
| [Python inference service](inference-service.md) | Runtime configuration, providers, wire contract, API, authentication and branch workflow. |
| [Provider credentials](design/provider-credentials.md) | Managed credential vault and deprecated environment fallback. |
| [Provider acceptance requirements](provider-acceptance-requirements.md) | What a provider or media engine must pass before it counts as supported. |
| [Live provider and media acceptance](reports/live-provider-acceptance.md) | Opt-in live acceptance harness, safe operator procedure and current blocked status. |
| [Provider catalog research](provider-catalog-research.md) | Provider and adapter research notes; background reference. |
| [Integration responsibility model](integration-responsibility-model.md) | Who owns integration, provider and customer responsibilities. |
| [Provenance and IP register](provenance.md) | Asset provenance, licence decisions, open legal confirmations and maintenance steps. |
| [Supply-chain evidence and licence policy](supply-chain/README.md) | SBOM and licence inventory generation, policy and known limits. |
| [Coverage baseline and reporting](quality/coverage.md) | Coverage gates, tolerance and reporting. |
| [UI screenshots](reports/ui-screenshots.md) | Current screenshot report and baseline. |
| [UI icon system](reports/ui-icons.md) | Icon assets and brand icon report. |
| [Workflow packages](../workflows/README.md) | Package index, evaluate step and archived package notes. |
| [.NET application and CLI](../dotnet/README.md) | Host commands, API, configuration, storage and backup/restore details. |
| [UI](../ui/README.md) | Web client, organization/builder UI notes, browser E2E suite and Capacitor shell development notes. |
| [Changelog](../CHANGELOG.md) | Release notes and unreleased changes. |
| [Licence](../LICENSE), [Notice](../NOTICE), [Contributing](../CONTRIBUTING.md) | Outbound licence, third-party notice and contribution/IP terms. |
| [OpenAPI inference contract](../openapi.json), [application API contract](../openapi.app.json) | Checked-in machine contracts. |
| [CI workflow](../.github/workflows/ci.yml) | Required and additional checks. |

## Design records

These documents contain current design detail, target designs or decision
records. Several have their own status header; check before relying on planned
behavior, because a proposal or future item in a design record is not shipped
behavior. Current operating steps live in the guides above.

- [Target architecture](design/architecture.md)
- [Brand decision](design/brand-decision.md)
- [Business operations layer](design/business-operations-layer.md)
- [Business operations Phase 0 decisions](design/business-operations-phase0-decisions.md)
- [Declarative agents](design/declarative-agents.md)
- [Declarative integration catalog](design/declarative-integrations.md)
- [Declarative workflow packages](design/declarative-workflows.md)
- [Deployment topologies](design/deployment-topologies.md)
- [Diagnostics](design/diagnostics.md)
- [Diagnostics evaluation](design/diagnostics-evaluation.md)
- [Document and reporting services](design/document-reporting-services.md)
- [Document reporting Phase 0 decisions](design/document-reporting-phase0-decisions.md)
- [Label taxonomy](design/label-taxonomy.md)
- [MCP server](design/mcp-server.md)
- [Organization-aware roles and RBAC](design/organization-rbac.md)
- [Protected workflows](design/protected-workflows.md)
- [Provider specialization](design/provider-specialization.md)
- [Rebrand plan](design/rebrand-plan.md) (historical planning; current brand is in the brand decision)
- [Resource-aware scheduling](design/resource-aware-scheduling.md)
- [Review cadence](design/review-cadence.md)
- [Security audit](design/security-audit.md)
- [Story-production scope decision](design/story-production-scope.md)
- [Unified platform calendar](design/platform-calendar.md)
- [User ownership layer](design/user-ownership-layer.md)
- [Vocabulary frequency](design/vocabulary-frequency.md)
- [Weekly review cycle](design/weekly-review-cycle.md)
- [Workflow organization scoping](design/workflow-organization-scoping.md)
- [Workflow stages plan](design/workflow-stages-plan.md)

## Historical milestone summaries

These are historical records of completed milestones. They are not current
operating guides; use the current guides for today's behavior.

- [M3 QA and review summary](m3-qa-and-review-summary.md)
- [M4 versions and revisions summary](m4-versions-and-revisions-summary.md)
- [M5 jobs and batches summary](m5-jobs-and-batches-summary.md)
- [M6 model and provider management summary](m6-model-and-provider-management-summary.md)
- [M7 packaging and interface summary](m7-packaging-and-interface-summary.md)
- [M8 security and runtime configuration summary](m8-security-and-runtime-configuration-summary.md)
- [M8 tools and distribution summary](m8-tools-and-distribution-summary.md)
- [M9 media production summary](m9-media-production-summary.md)

## Reports and snapshots

- [UI screenshots](reports/ui-screenshots.md) and [UI icon system](reports/ui-icons.md)
  are current UI reports.
- [Accessibility verification](reports/accessibility-verification.md) records
  automated axe/keyboard coverage, fixes and the remaining manual
  screen-reader and zoom checks.
- [Full-instance backup and recovery](reports/full-instance-backup.md) and
  [vault recovery](reports/vault-recovery.md) record encrypted backup/restore,
  schedule/retention, vault export/import/rotation and remaining limits.
- [Upgrade and rollback acceptance](reports/upgrade-rollback-acceptance.md)
  records real-package two-version install, failed-upgrade and rollback
  coverage.
- [Reliability and load](reports/reliability-load-2026-12.md) records measured
  single-host load, failure injection, SSE/DB contention and restart recovery.
- [Signing and update-check acceptance](reports/signing-acceptance.md) records
  signing hooks, verification tooling, test-key smoke results and production
  signing limits.
- [Maintainability burn-down report](reports/maintainability-burndown-2026-12.md)
  records the #990 snapshot resolution and remaining rolling findings.
- [Evaluation remediation report](reports/evaluation-remediation-2026-12.md)
  records the 2026-12-26 baseline, documentation audit, maintainability review,
  resolved baseline cleanup and remaining gaps.
- [Workflow builder usability report](reports/workflow-builder-usability-2026-12-23.md)
  records the authoring walkthrough, fixes and remaining limits.
- [Platform calendar interoperability verification](reports/platform-calendar-interoperability-verification.md)
  records C7–C10 feed, Google connection and sync test evidence, named owners
  and the limits of live verification.
- [Reporting foundation R7/R8](reports/reporting-foundation-r7-r8.md)
- [Reporting foundation R11](reports/reporting-foundation-r11.md)
  records the XLSX and DOCX renderer adapters, determinism normalization,
  golden test coverage and dependency licence evidence.
- [Reporting audit durability](reports/reporting-audit-durability.md)
  records the transactional audit outbox and replay tests for the R11 follow-up.
- [PDF renderer decision](reports/pdf-renderer-decision-2026-12-24.md)
  records the R9 WeasyPrint and Playwright/Chromium comparison, measured
  Windows results, Linux packaging review, licence findings and R10 limits.
- [PDF renderer verification](reports/pdf-renderer-verification.md)
  records the R10 Playwright/Chromium adapter implementation, isolation and
  limits, Windows self-test evidence, bundled browser licences/checksums and
  Linux CI verification.
- [Reporting POC and acceptance evidence](reports/reporting-poc-evidence.md)
  records the R13 project and Operations POC results, Section 9 acceptance
  matrix, performance measurements and backup/restore acceptance.
- [Full-platform valuation, revision 4 (25 December 2026 snapshot)](reports/storyforge-full-platform-valuation-2026-12-25.md)
  updates the December 2026 valuation for the reporting subsystem, current
  metrics, verification evidence and the external-dependency backlog; it is a
  research estimate, not an appraisal or sale-price promise. Revision 4 predates
  the 26 December platform calendar C1–C10 merges; use the
  [evaluation remediation report](reports/evaluation-remediation-2026-12.md) for
  the reconciled baseline and note.
- [No-paid-dependency feature opportunities](reports/no-paid-dependency-feature-opportunities-2026-12.md)
  evaluates candidate features, reuse, cost classification and the ranked
  zero-paid backlog with new issues #1124–#1135.
- [Baseline valuation, revision 1](reports/storyforge-baseline-valuation-2026-12-revision-1.md),
  [revision 2](reports/storyforge-baseline-valuation-2026-12-revision-2.md),
  [revision 3](reports/storyforge-baseline-valuation-2026-12.md) and
  [valuation improvement roadmap](reports/storyforge-valuation-improvement-roadmap-2026-12.md)
  are earlier snapshots from December 2026. Counts and findings in them can
  be superseded by later issues; they are not current guarantees or a sale-price
  promise.

## Research and closure archive

These files record closed research and unscheduled backlog topics. They are
not a task tracker; scheduled work uses GitHub issues.

- [Research and open backlog archive](research/README.md)
- [Dynamic threat intelligence](research/dynamic-threat-intelligence.md)
- [Mobile shell device verification](research/mobile-shell-device-verification.md)
- [Opt-in platform telemetry](research/opt-in-platform-telemetry.md)
- [Platform diagnostics](research/platform-diagnostics.md)
- [Rebrand research](research/rebrand.md)
- [RTX 2080 SUPER baseline](research/rtx-2080-super-baseline.md)
- [RTX 2080 SUPER nvdriver evaluation](research/rtx-2080-super-nvdriver-evaluation.md)
- [Workflow organization scoping research](research/workflow-organization-scoping.md)
