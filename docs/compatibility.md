# Compatibility, deprecation and release notes

Status: current engineering policy, effective 2026-12-23. This document defines
how StoryForge versions its contracts, announces deprecations and records
changes. It is not a legal warranty or a contractual service-level agreement.
The repository owner can revise it; every revision follows this document and
the [changelog](../CHANGELOG.md).

The written product history is in the [changelog](../CHANGELOG.md). Design
proposals and target designs are separate; see the [documentation
index](README.md).

## Scope

This policy covers the contracts that integrators, operators and workflow
authors depend on:

- the host application API served under `/api` and the generated UI types;
- the Python inference HTTP wire contract served under `/v1` and the generated
  C# client;
- the workflow step contract between the C# host and the Python runtime;
- declarative workflow packages, data models and runtime requirements;
- declarative integration definitions;
- MCP tool behavior over stdio and the Network-mode `/mcp` endpoint;
- host, operations, runtime and audit storage, migrations and backup formats;
- runtime configuration documents and the audit event contract.

Internal C# classes, Python modules, test fixtures and UI component structure
are not public contracts unless they appear in this table or in a published
contract document.

## Current contract versions

The versions below match the code on 2026-12-23. The compatibility tests check
this table against the source constants.

| Contract | Current version | Boundary and change rule | Source of truth |
|---|---|---|---|
| Host application API | `/api` v1; OpenAPI `info.version` `1.0.0` | Additive routes and response fields keep v1; clients must ignore unknown response fields. A breaking change adds `/api/v2`. | [`openapi.app.json`](../openapi.app.json), [`docs/design/architecture.md`](design/architecture.md#61-principles), generated UI types in `ui/src/api/generated/` |
| Inference wire contract | `1.0.0`; routes under `/v1` | Additive response fields keep the version; unknown request fields are rejected. A breaking schema change (removed or renamed field, narrower type, new required field, or a new value in a closed response enum) bumps `CONTRACT_VERSION` and adds a new route namespace. Deploy the server before a client that sends a new request field. | [`src/inference/contracts/version.py`](../src/inference/contracts/version.py), [`openapi.json`](../openapi.json), `InferenceContract.Version` in `dotnet/src/InferencePlatform.Contracts/InferenceServiceException.cs`, [`docs/inference-service.md`](inference-service.md#wire-contract-for-the-net-client) |
| Workflow step contract | `1.1.0` (host accepts a compatible `1.x` runtime) | Additive fields and new step types keep the contract; a breaking change bumps the minor contract version and updates both sides together. `/v1/health` publishes `details.workflow_step_contract_version`. A missing or mismatched version degrades readiness (`/api/health/ready` and `diagnostics`) and fails a run before it sends a step. Upgrade the host and runtime together. | [`src/inference/workflow/contracts.py`](../src/inference/workflow/contracts.py), `RuntimeHealthProbe.ExpectedStepContractVersion` in `dotnet/src/StoryForge.App/Workflows/RuntimeHealthProbe.cs` |
| Workflow manifest schema | `storyforge.workflow/v1` and `storyforge.workflow/v2` | Schema v2 adds named workflow inputs and typed workflow outputs. New blank and starter builder drafts default to v2; builder copy and import preserve the source package schema. Schema v1 packages stay valid for listing, validation and runs that use step inputs as before. Any other schema string is rejected with a `package.invalid` diagnostic. A future breaking format adds a new schema version and keeps this loader able to read the previous supported versions. | `WorkflowPackageConstants.cs` in `dotnet/src/StoryForge.Core/Workflows/`, `WorkflowPackageValidator.cs` in `dotnet/src/StoryForge.Conductor/Workflows/`, [`docs/design/declarative-workflows.md`](design/declarative-workflows.md) |
| Package runtime requirement | `storyforge.workflow-runtime/v1` | The manifest `runtime.contract` must equal this value. A new compatibility boundary adds a new runtime contract value and loader support. | `WorkflowPackageConstants.RuntimeContract` |
| Data model schema | `storyforge.data-model/v1` | Model files with another schema are rejected. A breaking model format adds a new schema version and a migration path. | `WorkflowPackageConstants.DataModelSchema` |
| Integration definitions | `schemaVersion` `2` | The loader accepts integer schema 2 and rejects other values; a newer value reports that a newer build is needed. Breaking changes add a schema version and keep the previous loader path where possible. | [`src/inference/integrations/definition.py`](../src/inference/integrations/definition.py), [`docs/design/declarative-integrations.md`](design/declarative-integrations.md) |
| Audit event contract | `storyforge.audit/v1`, schema version `1` | Append-only event records; additive optional metadata keeps the contract. A breaking wire change adds a new contract or schema version. | `AuditContract.cs` in `dotnet/src/StoryForge.App/Audit/`, [`docs/design/security-audit.md`](design/security-audit.md) |
| Runtime configuration document | `config_version` `7` | Older documents are migrated on read with safe defaults and a `configuration.migration-warning` occurrence where applicable. A breaking stored shape bumps `config_version` and adds a read migration; provider secrets stay out of the SQLite document. | [`src/inference/configuration/runtime.py`](../src/inference/configuration/runtime.py), [`docs/inference-service.md`](inference-service.md#configuration) |
| Runtime database (`inference.db`) | SQLite `user_version` `3` | Forward-only migrations. Startup refuses a database newer than the service supports (`PRAGMA user_version` check). Back up before an upgrade. | [`src/inference/storage/database.py`](../src/inference/storage/database.py) |
| Operations database (`operations.db`) | Ordered migrations through version `14` | Forward-only, additive migrations recorded in `schema_migrations`; no automatic deletion of operations records. Back up before an upgrade. | `OperationsStore.cs` in `dotnet/src/StoryForge.Operations/` |
| Platform calendar database (`calendar.db`) | Ordered migrations through version `3` | Forward-only, additive migrations recorded in `schema_migrations`; cancelled events, revoked feeds, resolved conflicts, sync mapping tombstones and terminal outbox history purge after the named 30-day retention windows in `CalendarRetention`. One-sided mapping tombstones stay while their binding exists. Back up before an upgrade. | `CalendarStore.cs` in `dotnet/src/StoryForge.Calendar/` |
| Host databases (`runs.db`, `app.db`) | Forward-only migrations applied on host start | Migrations are additive and recorded in the database schema. Back up `<data>` before an upgrade and do not run two host versions on the same data directory. | [`docs/design/architecture.md`](design/architecture.md#94-migrations-and-backup), [`docs/install-and-upgrade.md`](install-and-upgrade.md#data-and-ports) |
| Host backup format | `storyforge-host-backup` version `1` | `manifest.json` records the format and version. Host restore is manual: check the manifest and use a matching host version; there is no restore validator command. | `HostBackupService.cs` in `dotnet/src/StoryForge.App/Web/Settings/` |
| Project backup format | `storyforge-project` version `1` | Project restore refuses an unknown format version. A new backup layout increments the format version and keeps restore support for version 1 where practical. | `ProjectBackup.cs` in `dotnet/src/StoryForge.Conductor/Projects/`, [`dotnet/README.md`](../dotnet/README.md#project-storage-backup-and-restore) |
| MCP gateway | Optional stdio gateway and Network-mode Streamable HTTP `/mcp` | Existing tool names, arguments and result shapes stay compatible within a contract line; new tools and optional fields are additive. Removing or renaming a tool, or adding a required argument, follows the deprecation process below and documents the replacement. Host RBAC, scopes and audit stay authoritative. | [`docs/design/mcp-server.md`](design/mcp-server.md), [`docs/install-and-upgrade.md`](install-and-upgrade.md#optional-mcp-gateway) |

## API v1 freeze decision point

The host `/api` surface is **not frozen** at the date of this policy. It
follows [`docs/design/architecture.md`](design/architecture.md#61-principles):
v1 is not frozen until the first external client.

For this policy, the **first external client** is a client outside the
repository host and UI that calls `/api` against a release, such as an
integration script, a generated client used by another application or a
partner application.

- Until that client exists, a breaking change to `/api` may land in a release,
  but the same change must update `openapi.app.json`, regenerate the UI types,
  update the affected documentation and record the migration action in the
  changelog.
- When the owner accepts the first external client, the owner records the
  freeze date, the client and the supported version in this document and in the
  architecture document.
- From that freeze date, `/api` is frozen at v1. Breaking changes add
  `/api/v2` and keep `/api` v1 available for the deprecation window. Additive
  fields and routes can still land in v1.

## Adding, deprecating and removing contracts

- **Additive changes** do not bump a version: a new optional request field, a
  new response field that clients ignore when unknown, a new route, a new step
  type or capability identifier, or a new additive database column or table.
  Document them in the changelog and, where applicable, in the OpenAPI
  documents.
- **Breaking changes** do bump the affected contract version or add the next
  versioned surface. Examples are removing or renaming a field or route, making
  a request field required, narrowing a type, changing a response enum value in
  a way an existing client cannot parse, or changing an existing package
  manifest rule.
- **Deprecation notice.** A deprecation is recorded in
  [CHANGELOG.md](../CHANGELOG.md) under `Deprecated`, with the replacement and
  the planned removal release. The affected documentation marks the old
  behavior and the replacement. Where the contract has metadata for it (for
  example an OpenAPI operation with `deprecated: true`), set it in the same
  change.
- **Minimum notice.** A non-security deprecation stays usable for at least 90
  days and one subsequent release that contains the replacement, whichever is
  longer. A security fix can shorten the window when keeping the old behavior
  is unsafe; the changelog and documentation record the reason.
- **Support window.** The current release and the immediately previous minor
  release line receive compatibility and security fixes. Older versions must
  upgrade to a supported version first. Contract versions listed above stay
  supported by the current build; a deprecated contract version follows the
  notice rule before removal. There is no promise of indefinite support.

## Package schema migration path

The loader and validator accept `storyforge.workflow/v1` and
`storyforge.workflow/v2`.

- **v1 packages** keep their current manifest shape and step inputs. They load,
  validate and run as before; `workflows/example-story` is the shipped v1
  reference.
- **v2 packages** can declare named run inputs and typed workflow outputs. New
  blank and starter builder drafts default to `storyforge.workflow/v2` and
  publish v2 packages; builder copy and import preserve the source package
  schema, so a copied or imported v1 package needs its schema field changed
  before it can publish as v2. `workflows/statement-of-work`,
  `workflows/freelancer-onboarding-kit`, `workflows/evaluate-retry-example`
  and `workflows/workflow-idea-research` use v2.
- **Migration path.** To upgrade a v1 package to v2, copy or import it in the
  workflow builder, change the draft schema field from `storyforge.workflow/v1`
  to `storyforge.workflow/v2`, add inputs and outputs where needed, validate
  the draft, check the diagnostics and publish a new version. Copy and import
  preserve the source package schema; new blank and starter drafts default to
  schema v2. Package ids and versions are preserved unless the author changes
  them. Existing runs keep their package snapshots and do not change.
- **Unsupported schemas.** The loader and validator report a clear
  `package.invalid` diagnostic for any other schema string (for example
  `storyforge.workflow/v9`); a newer package that needs a newer schema version
  must be opened with a build that supports it. Existing validator tests cover
  this path.
- **Archived packages.** `short-drama-episode` and `short-drama-production` are
  archived under `archive/workflows/` and are not in the default distribution.
  Their identities, versions and schema are preserved. See the
  [story-production scope decision](design/story-production-scope.md).

## Storage, migrations and rollback

- Every database uses forward-only migrations. Back up the data directory
  before an upgrade, as described in
  [Install, upgrade and roll back](install-and-upgrade.md).
- The installer keeps user data under `<root>/data`; switching `current` to a
  new version does not rewrite the data directory. A host start can still
  migrate databases forward, so a later rollback to an older build can fail if
  that build cannot read the migrated schema.
- When a release contains a schema migration, its changelog entry names the
  affected database and the backup or restore step. To roll back across a
  schema change, stop the host, restore the pre-upgrade backup with the older
  version, and then point `current` at the older version.
- Host backups include `runs.db`, `app.db`, `operations.db`,
  `host-settings.json`, projects, organization packages and builder drafts.
  They exclude `inference.db`, the runtime vault and its key, `audit.db` and
  runtime audit token files. Back up the runtime state, vault and audit trail
  separately as described in [Install, upgrade and roll back](install-and-upgrade.md)
  and [Platform security audit service](design/security-audit.md). Encrypted
  full-instance backups also cover `reporting.db`, `calendar.db`,
  `rate-limits.db`, certificates, logs and the vault; restore validates
  calendar organization references against the restored `app.db`. Organization
  removal and `--reset-owner` purge calendar data.
- Project restore refuses an unknown `storyforge-project` format version. Host
  backups write `manifest.json` with format `storyforge-host-backup` version
  `1`; host restore is manual: check the manifest and use a matching host
  version. Neither path silently drops or converts data from a newer version.

## Release notes and changelog process

[CHANGELOG.md](../CHANGELOG.md) is the single release-notes record for the
repository. It uses these sections:

- `Added` for new features, routes, tools or documents;
- `Changed` for behavior or contract changes;
- `Deprecated` for contracts or behaviors scheduled for removal, with
  replacement and planned removal;
- `Removed` for removed behavior;
- `Fixed` for defect fixes;
- `Security` for security fixes and advisories, without exploit details before
  a fix is available.

Process:

1. Every pull request that changes user-visible behavior, a contract version,
   package validation, configuration shape, a database migration, a backup
   format or a deprecation adds an entry under `## Unreleased` in the same pull
   request. Changes with no user-visible effect do not need an entry.
2. A breaking change or migration names the affected contract, the old and new
   versions, and the action a user or integrator must take.
3. At release time, move `Unreleased` entries under a version and date heading
   in the changelog. Leave a new empty `Unreleased` section in place.
4. The release checklist in the [operator guide](operator-guide.md#upgrade-and-rollback)
   and the [maintainer handover package](handover.md#release-ownership-checklist)
   links the changelog step. Do not publish release evidence without the
   matching changelog entry.

The changelog starts with this policy; earlier work stays recorded in the
design records, milestone summaries and research archive listed in
[docs/README.md](README.md).

## Compatibility checklist and tests

Before a pull request lands, check the affected rows for this list:

- [ ] Code constants, `openapi.json` / `openapi.app.json`, generated C# client
  and generated UI types agree. The `OpenAPI drift`, `C# client` and `UI` CI
  jobs fail on drift.
- [ ] Contract values in this document and the affected docs match the code.
  `tests/unit/test_docs_and_compatibility.py` checks the current values.
- [ ] Existing version-mismatch and unsupported-schema tests still pass:
  `tests/unit/test_contracts.py`, `tests/unit/test_integrations.py`,
  `dotnet/tests/StoryForge.Tests/WorkflowPackageLoaderTests.cs` and
  `dotnet/tests/StoryForge.Tests/SystemHealthProbeTests.cs`.
- [ ] A new or changed package schema rule has a validator test for the
  accepted and rejected paths.
- [ ] A database migration has a backup note in the changelog and an upgrade
  path in the operator guide when operator action is needed.
- [ ] A deprecation or breaking change has a `Deprecated` or `Changed` changelog
  entry and updated documentation.
- [ ] Relative documentation links pass `python scripts/check_docs_links.py`
  (run by the Ruff CI job and the Python tests).

## Review

Review this policy when a release changes a contract version, when an external
client triggers the v1 freeze, or when a migration changes the rollback path.
Record the review date and decision in [CHANGELOG.md](../CHANGELOG.md).
