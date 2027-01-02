# Documentation index

This page lists the current guides, policies, design records and reports for
CronusFlow. Start with the current guides for a task. Use design records for
engineering detail and check each record's status before you rely on planned
behavior. Removed historical records remain in Git history.

Status: index checked against the documentation tree on 2027-01-02. See
`scripts/check_docs_links.py` for the relative-link and anchor check.

## Current guides and policies

| Document | Use |
|---|---|
| [Getting started: end-user guide](getting-started.md) | First setup, projects, running workflows, approvals, artifacts, QA and export. |
| [Administrator guide](admin-guide.md) | Organizations, onboarding and lifecycle, members, invitations, roles, agents, service identities, projects and operations. |
| [Operator guide](operator-guide.md) | Install, run, Network mode, remote runtime, providers, backups, upgrades, rollback, diagnostics, TLS, signing and hardening. |
| [Webhook operations](webhooks.md) | Outbound webhook subscriptions, signing secrets and rotation, receiver verification, delivery history, retry and exception resolution, retention and limits. |
| [Self-hosted deployment guide](deployment-guide.md) | Supported topologies, preflight checks, systemd/Windows supervision, firewall, HTTPS reverse proxy, remote runtime, backup/upgrade hooks, certificate rotation and acceptance. |
| [Security overview](security-overview.md) | Assets, actors, trust boundaries, implemented controls, residual risks, independent testing status and operator hardening checklist. |
| [Security policy and disclosure](../SECURITY.md) | Private vulnerability reporting path, supported versions, response expectations, safe-harbor intent and out-of-scope conditions. |
| [Compatibility, deprecation and release notes](compatibility.md) | Contract versions, API v1 freeze trigger, deprecation window, package migration path, legacy brand identifiers and changelog process. |
| [CronusFlow migration, release and rollback guide](cronusflow-migration.md) | Rebrand breaking changes, alias precedence, preserved identifiers, upgrade/rollback steps, repository rename and owner actions. |
| [Maintainer handover](handover.md) | Ownership map, release checklist, incident escalation, external accounts, known risks and decision index. |
| [Support model](support.md) | Support channel, severity definitions, internal response targets, triage and escalation. |
| [External-dependency backlog](backlog/README.md) | Backlog items deferred for external services, credentials, devices, clean environments or legal review; not completion claims. |
| [Install, upgrade and roll back](install-and-upgrade.md) | Packaging, installation, runtime setup, MCP gateway, upgrade, rollback, signing and test limits. |
| [Network security mode](security-network-mode.md) | Local and Network access modes, first setup, pairing, users, MCP OAuth, rate limits and trust boundary. |
| [Email workflow](email-workflow.md) | Project-scoped drafts, mandatory human approval, audited sending, local SMTP/IMAP connections, optional Gmail and Microsoft Graph providers, and inbound polling/quarantine/workflow triggers. |
| [Workflow builder](workflow-builder.md) | Creating, editing, validating, testing and publishing workflow packages in the app. |
| [Workflow authoring guide](workflow-authoring.md) | Package layout, schema rules, step and model authoring, examples, validation and acceptance runs. |
| [Python inference service](inference-service.md) | Runtime configuration, providers, wire contract, API, authentication and branch workflow. |
| [Provider credentials](design/provider-credentials.md) | Managed credential vault and deprecated environment fallback. |
| [Provider acceptance requirements](provider-acceptance-requirements.md) | What a provider or media engine must pass before it counts as supported. |
| [Live provider and media acceptance](reports/live-provider-acceptance.md) | Opt-in live acceptance harness, safe operator procedure and current blocked status. |
| [Integration responsibility model](integration-responsibility-model.md) | Who owns integration, provider and customer responsibilities. |
| [Provenance and IP register](provenance.md) | Asset provenance, licence decisions, open legal confirmations and maintenance steps. |
| [Supply-chain evidence and licence policy](supply-chain/README.md) | SBOM and licence inventory generation, policy and known limits. |
| [Coverage baseline and reporting](quality/coverage.md) | Coverage gates, tolerance and reporting. |
| [UI screenshots](reports/ui-screenshots.md) | Current screenshot report and baseline. |
| [UI icon system](reports/ui-icons.md) | Icon assets and brand icon report. |
| [SaaS control-plane operator runbook](saas-control-plane-runbook.md) | Bootstrap, administration and `P0-ACCT-1` ownership transfer for hosted control-plane work. |
| [Workflow packages](../workflows/README.md) | Package index, evaluate step and archived package notes. |
| [.NET application and CLI](../dotnet/README.md) | Host commands, API, configuration, storage and backup/restore details. |
| [UI](../ui/README.md) | Web client, organization/builder UI notes, browser E2E suite and Capacitor shell development notes. |
| [Changelog](../CHANGELOG.md) | Release notes and unreleased changes. |
| [Licence](../LICENSE), [Notice](../NOTICE), [Third-party notices](third-party-notices.md), [Contributing](../CONTRIBUTING.md) | Outbound licence, third-party notice and contribution/IP terms. |
| [OpenAPI inference contract](../openapi.json), [application API contract](../openapi.app.json) | Checked-in machine contracts. |
| [CI workflow](../.github/workflows/ci.yml) | Required and additional checks. |

## Design records

These documents contain current design detail, target designs or decision
records. Several have their own status header; check before relying on planned
behavior, because a proposal or future item in a design record is not shipped
behavior. Current operating steps live in the guides above.

- [Target architecture](design/architecture.md)
- [Brand decision (historical retention decision)](design/brand-decision.md)
- [CronusFlow rebrand plan](design/cronusflow-rebrand-plan.md)
- [CronusFlow rebrand reference inventory](design/cronusflow-rebrand-inventory.md)
- [Business operations layer](design/business-operations-layer.md)
- [Declarative agents](design/declarative-agents.md)
- [Declarative integration catalog](design/declarative-integrations.md)
- [Dated source records for milestones, approval deadlines and scheduled deliverables](design/dated-source-records.md)
- [Declarative workflow packages](design/declarative-workflows.md)
- [Deployment topologies](design/deployment-topologies.md)
- [Diagnostics](design/diagnostics.md)
- [Document and reporting services](design/document-reporting-services.md)
- [Email integration foundation](design/email-integration.md)
- [Label taxonomy](design/label-taxonomy.md)
- [MCP server](design/mcp-server.md)
- [Organization, workforce and governance architecture](design/organization-workforce-governance.md)
- [Organization-aware roles and RBAC](design/organization-rbac.md)
- [Organization hierarchy](design/organization-hierarchy.md)
- [Organization SQL Server EF provider path](design/organization-sqlserver-provider.md)
- [Organization SQL Server key widths and string bounds](design/organization-sqlserver-key-widths.md)
- [Organization SQL Server collation and case-rule audit](design/organization-sqlserver-collation-audit.md)
- [Platform webhooks](design/platform-webhooks.md)
- [SaaS Phase 2 hosted identity evidence](reports/saas-phase2-identity-evidence-2027-01-01.md)
- [SaaS Phase 2 hosted auth hardening and acceptance evidence](reports/saas-phase2-acceptance-evidence-2027-01-02.md)
- [Phase 3 SQL Server module conversion re-plan checkpoint](reports/phase3-sqlserver-replan-2027-01-02.md)
- [SaaS Phase 3 data-plane acceptance evidence](reports/saas-phase3-acceptance-evidence-2027-01-02.md) maps roadmap §5 criteria to tests, live SQL Server CI evidence and recorded gaps.
- [Module SQL Server provider foundation](design/module-sqlserver-provider.md)
- [Hosted tenant scope and secrets](design/hosted-tenant-scope-and-secrets.md)
- [Hosted object storage and tenant export](design/hosted-object-storage-and-export.md)
- [Hosted shared state](design/hosted-shared-state.md)
- [Hosted leased queue and usage snapshots](design/hosted-queue-and-usage.md)
- [Raw-store SQL Server provider foundation](design/raw-store-sqlserver-provider.md)
- [Raw-store SQL Server Phase 1 lifecycle evidence](reports/raw-store-sqlserver-phase1-lifecycle-evidence-2027-01-01.md)
- [Raw-store SQL Server key widths and the 47-table catalogue](design/raw-store-sqlserver-key-widths.md)
- [Raw-store SQL Server collation and case audit](design/raw-store-sqlserver-collation-audit.md)
- [Read-only database connectivity](design/read-only-databases.md)
- [Review cadence](design/review-cadence.md)
- [SaaS architecture](design/saas-architecture.md) (planning record for issue #1290)
- [SaaS commercial model](design/saas-commercial-model.md)
- [SaaS domain model](design/saas-domain-model.md)
- [SaaS implementation roadmap](design/saas-implementation-roadmap.md)
- [SaaS platform module lifecycle and object-storage contracts](design/saas-platform-module-lifecycle-contracts.md) (module hooks and consumer notes for #1355–#1358)
- [Phase 1 raw-store SQL Server port plan](design/saas-phase1-raw-store-sqlserver-port-plan.md) (planning record and created issue breakdown)
- [Phase 1 and Phase 2 SaaS issue map](design/saas-phase1-phase2-issue-map.md) (created GitHub issues for roadmap phases 1 and 2)
- [Phase 4 SaaS issue map](design/saas-phase4-issue-map.md) (created GitHub issues for roadmap Phase 4)
- [SaaS Phase 0 decision log](design/saas-phase0-decision-log.md) (outcomes, owners and due dates)
- [SaaS raw-store isolation decision](design/saas-raw-store-isolation.md)
- [SaaS security model](design/saas-security-model.md)
- [Scheduled and triggered report generation](design/report-generation-triggers.md)
- [Security audit](design/security-audit.md)
- [CronusFlow.Data and Entity Framework Core adoption](design/cronusflow-data-ef-core.md)
- [CronusFlow.Data shared database boundaries and Operations slices](design/cronusflow-data-shared-databases.md)
- [Story-production scope decision](design/story-production-scope.md)
- [Unified platform calendar](design/platform-calendar.md)
- [UI component and SCSS architecture](design/ui-component-architecture.md)
- [User ownership layer](design/user-ownership-layer.md)
- [Weekly review cycle](design/weekly-review-cycle.md)
- [Workflow organization scoping](design/workflow-organization-scoping.md)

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
- [Signing and update-check acceptance](reports/signing-acceptance.md) records
  signing hooks, verification tooling, test-key smoke results and production
  signing limits.
- [Platform calendar interoperability verification](reports/platform-calendar-interoperability-verification.md)
  records C7–C10 feed, Google connection and sync test evidence, named owners
  and the limits of live verification.
- External acceptance evidence templates (28 December 2026):
  [handover names](reports/external-acceptance-handover-2026-12-28.md),
  [clean environment](reports/external-acceptance-clean-environment-2026-12-28.md),
  [live email](reports/external-acceptance-live-email-2026-12-28.md),
  [live calendar](reports/external-acceptance-live-calendar-2026-12-28.md) and
  [live webhooks](reports/external-acceptance-live-webhooks-2026-12-28.md) are
  dated placeholders to fill during real runs; they record no acceptance yet.
- [SQL Server EF module viability proof](reports/sql-server-ef-module-viability-2026-12-31.md)
  records the #1299 local Organization module proof and remaining managed-target
  work; it is not pooled enablement evidence.
- [SQL Server RLS stress proof](reports/sql-server-rls-stress-proof-2027-01-01.md)
  records the #1325 local Organization slice stress, pool-ceiling, lock-wait
  and concurrent-initialization evidence; it is not managed RDS evidence.
- [SQL Server pooled raw-store slice proof](reports/sql-server-raw-store-pooled-proof-2027-01-01.md)
  records the #1298 local raw-store slice proof, port list and no-go for pooled
  hosted enablement; it is not managed RDS evidence.
- [Raw-store SQL Server evidence](reports/raw-store-sqlserver-evidence-2027-01-01.md)
  records the raw-store SQL Server provider checks and local proof.
- [Backup, recovery, export and deletion validation](reports/backup-recovery-export-deletion-validation-2027-01-01.md)
  records the #1305 validation, local backup evidence and hosted gaps; the
  decision log records the approved `P0-RAW-4` baseline.
- [Identity, billing and residency evaluation](reports/identity-billing-vendor-evaluation-2027-01-01.md)
  records the #1300/#1329 vendor evaluation, WorkOS/Paddle selection direction,
  single-region customer data residency and follow-ups; no contract or account
  exists yet.
- [Hosted cost model](reports/hosted-cost-model-2027-01-01.md)
  records the #1303 planning assumptions, AWS list-price baseline, AI/support
  scenarios and break-even density; it is not approved pricing.
- [Phase 0 security, legal and support review](reports/phase0-security-legal-support-review-2027-01-01.md)
  records the #1302 threat-model additions T17–T22, pooled no-go criteria,
  legal/licence review scope and hosted support/SLA planning assumptions; it
  is not legal clearance or an SLA.
- [SaaS Phase 1 control-plane acceptance evidence](reports/saas-phase1-control-plane-evidence-2027-01-01.md)
  records the Phase 1 control-plane foundation evidence.
- [Managed RDS SQL Server proof status](reports/managed-rds-sql-server-proof-status-2027-01-01.md)
  records the #1323 external cloud-account blocker and next steps; no managed
  RDS proof has run yet. Remaining AWS/Azure-gated acceptance from closed
  #1359 and #1360 is in roadmap Phase 9.
- [CronusFlow full-platform valuation (2027-01-01)](reports/cronusflow-full-platform-valuation-2027-01-01.md)
  records the revision 8 post-rebrand and SaaS valuation update, including
  replacement cost, asset value and commercial scenarios; it is a research
  estimate, not an appraisal or sale-price promise.
- [CronusFlow rebrand verification (2027-01-01)](reports/cronusflow-rebrand-verification-2027-01-01.md)
  records the local rebrand checks, packaging/upgrade/rollback evidence and
  remaining owner items for repository rename and visual-mark approval.

## External verification research

This folder holds active research for items in the
[external-dependency backlog](backlog/README.md). Closed and unscheduled
research is in Git history.

- [External verification research](research/README.md)
- [Mobile shell device verification](research/mobile-shell-device-verification.md)
