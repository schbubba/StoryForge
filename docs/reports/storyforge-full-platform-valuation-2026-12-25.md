# StoryForge full-platform valuation assessment — December 2026

**Assessment date:** 25 December 2026 (revision 4; first baseline 21 December 2026)

**Assessment type:** Full-platform valuation update covering all implemented capabilities, including Document and Reporting Services, provider verification hardening and the closed external-dependency backlog

**Repository baseline:** `main` at commit `e8bf555` (25 December 2026). Source and test metrics come from the matching source tree at `6fa9f4f` (PR #1099 and prior reporting merges; `e8bf555` changes documentation only). Test counts come from the successful CI run on `6fa9f4f`.

**Currency:** US dollars (USD), unless stated otherwise.

**Revision note:** Revision 4 updates the December 2026 baseline for the reporting subsystem, provider verification hardening and live acceptance harness, current repository metrics, and the 25 December closure of the external-dependency issues into the [external-dependency backlog](../backlog/README.md). Replacement-cost and asset-value ranges rise modestly because the reporting subsystem and its renderers, jobs, UI and packaging add real engineering scope. Commercial scenario C is unchanged: no customers, revenue, retention or independent validation were added. Earlier snapshots remain [revision 1](storyforge-baseline-valuation-2026-12-revision-1.md), [revision 2](storyforge-baseline-valuation-2026-12-revision-2.md), [revision 3](storyforge-baseline-valuation-2026-12.md) and the [valuation improvement roadmap](storyforge-valuation-improvement-roadmap-2026-12.md).

> **Post-snapshot update (2026-12-26):** This revision 4 report was prepared on
> 25 December 2026. Platform calendar C1–C10 (#1104–#1113) merged on 26 December:
> local calendars, operational overlays, UI, `.ics` export and subscription
> feeds, optional Google Calendar OAuth/sync and managed-vault secret wiring are
> now in `main` (commit `f8c78d8`). Live Google OAuth, live sync and manual
> feed-subscriber checks remain unverified. The repeated connector-gap statements
> were consolidated in §2.3; see the
> [evaluation remediation report](evaluation-remediation-2026-12.md) for the
> current baseline and reconciled maintainability counts.

**Scope and status:** This is a research and documentation report. It does not
change application code, database schemas, configuration or behavior, and it
does not create issues or milestones. It is not a formal appraisal, fairness
opinion or investment recommendation. External market, comparable-multiple and
pricing sources were retrieved on 21–22 December 2026 and are recorded in
[revision 3 §13](storyforge-baseline-valuation-2026-12.md#13-sources-and-repository-evidence);
no new external market research was performed for this revision. All
projections are uncertain.

> **Scope decisions retained from 23 December 2026:** The owner retained
> StoryForge and cleaned user-visible legacy naming; compatibility paths remain.
> `short-drama-episode` and `short-drama-production` are archived under
> `archive/workflows/` and excluded from default distributions. Core 1.0 remains
> the workflow builder, organizations, general workflows, operations and the
> new document reporting capability. The ten external-dependent backlog issues
> were closed as backlog relocation on 25 December 2026; closure is **not** a
> completion claim for live providers, production signing, physical devices,
> clean-environment acceptance, penetration testing or legal review.

**Evidence labels used in this report:**

- **Verified:** The capability exists in the repository and passes automated
  tests or CI gates observed on the matching tree.
- **Partially verified:** The code and tests exist, but at least one important
  production path is not exercised by automated tests or observed in CI.
- **Prototype or incomplete:** A narrow implementation exists, but it is not
  complete for production use.
- **Designed only:** A design document exists, but the capability is not built.
- **Planned:** Future or backlog work with no implementation.

## 1. Executive summary

StoryForge remains a substantial, process-heavy, local-first software platform
and is still not a commercial business. The cost to reproduce the software is
real and has increased with the reporting subsystem; demonstrated market value
is still effectively zero because there are no customers, revenue or validated
pricing.

### 1.1 Four headline numbers

| Measure | Estimate | Basis and confidence |
| --- | --- | --- |
| **Replacement cost** (independent professional team, loaded labor) | Optimistic **$1.3M–$1.8M** (central **$1.6M**); Realistic **$2.4M–$3.1M** (central **$2.7M**); Conservative **$4.4M–$6.4M** (central **$5.5M**) | Bottom-up subsystem estimate, 94 to 204 productive person-months. Excludes hardware, provider usage, legal work, certification audits, signing credentials and sales. **Medium confidence.** |
| **Traditional development timeline** | **17 months** (about 6 FTE), **22 months** (about 7 FTE), or **30 months** (about 8 FTE), with ranges of about 15–18, 20–24 and 26–34 months | Staffed effort with onboarding, coordination and stabilization. **Medium confidence.** |
| **Software asset value** (pre-revenue IP and technology) | **$0.5M–$1.6M**; central estimate about **$0.9M–$1.0M** | Risk-adjusted cost and market evidence. About 18%–58% of realistic replacement cost. Strategic and team-inclusive upside is conditional on a buyer fit. **Low-to-medium confidence.** |
| **Potential commercial enterprise value** | Today as a revenue business: **effectively $0** (no customers or revenue). Scenario A technology sale: **$0.5M–$1.6M** (central $0.9M–$1.0M). Scenario B early product: **$0.6M–$1.8M** (central about $1.0M). Scenario C established platform: **$18M–$55M**, central **$25M–$40M** | Scenario B assumes $0.16M–$0.45M ARR. Scenario C assumes $5M–$10M ARR with strong retention. Scenario C is a speculative projection, not a forecast. **Low confidence for projections.** |

### 1.2 Key findings

- **The platform is broad and now covers document reporting end to end.**
  Handwritten production code is about 227,000 lines across C# (144,943),
  Python (33,018) and TypeScript/TSX (49,355, excluding the generated API
  schema), plus about 153,000 lines of test code, 13,684 lines of generated C#
  client, 27,124 lines of generated UI schema, 43 YAML files for five default
  workflow packages, 21 integration definitions, 87 Markdown files under
  `docs/` (34,628 lines) and 28 design documents.
- **Document and Reporting Services are implemented and have recorded
  acceptance evidence.** Organizations and projects can publish versioned
  report definitions and templates, preview data, run durable generation jobs,
  produce XLSX, DOCX and PDF through deterministic renderers, refresh or
  regenerate versions, download outputs, and keep source lineage and audit
  records. The reporting POC acceptance matrix passes on Windows for project
  and Operations reports with measured performance. Limits remain: no report
  scheduler or delivery, first-slice formats only, manual snapshot cleanup, and
  a 768 MB PDF worker cap approved by the owner.
- **Automated verification remains strong.** The source-bearing baseline
  `6fa9f4f` passed all 18 CI checks: 1,539 Python tests on Ubuntu (8 skipped),
  1,536 on Windows (11 skipped), 1,042 .NET tests, 520 UI tests in 78 files and
  21 browser E2E tests. That is 3,101 primary tests plus 21 browser E2E tests.
  Browser E2E includes 12 automated accessibility tests plus the reporting UI
  journey; package smoke now exercises the packaged PDF self-test.
- **Core capabilities are implemented:** declarative workflow packages and
  validation, 18 step types, durable runs with approvals and recovery, batches,
  artifacts/review/QA, projects and deliverables, organizations and RBAC,
  service identities, organization agents, Network-mode security, encrypted
  vault, provider verification hardening, hash-chained audit, diagnostics, MCP
  gateway, full Milestone 12 business operations, Document and Reporting
  Services, React UI, Capacitor connect shell, packaging/install/upgrade/
  rollback, signing hooks and update-check CLI.
- **External acceptance is still incomplete and was moved to a tracked
  register.** No live provider/media acceptance run, independent penetration
  test, production code-signing certificate/trusted metadata, physical mobile
  device verification, full fresh-environment clean-machine walkthrough,
  second-reviewer handover review or owner/legal licence confirmation exists.
  Those ten issues were closed and recorded in
  [docs/backlog/README.md](../backlog/README.md); they are not completed.
- **Current main-branch push CI needs a caveat.** The source-bearing commit
  `6fa9f4f` and the documentation PR tree `a45f9b4` passed 18 of 18 checks.
  The automatic push run on the documentation merge commit `e8bf555` had one
  failing UI test (`RulesFailuresPage.test.tsx:309`); the Windows upgrade/
  rollback check later completed successfully, leaving 17 of 18 checks green.
  This report does not count `e8bf555` as a clean 18/18 run; see §6.2.
- **The history is not a human-effort baseline.** The repository records 566
  commits from 5 to 25 December 2026, with 32 commits after the revision 3
  baseline `0221eb3`. Earlier commits carry AI-assistant attribution. The
  compressed history shows rapid assisted development, not a traditional team
  timeline.
- **Replacement cost is still not asset value.** A buyer can build a narrower
  alternative, license a competitor or wait. Without customers, recurring
  revenue, cleared brand/legal rights and independent security evidence, the
  asset range stays far below replacement cost.
- **The strongest commercial wedge remains private, auditable, local-first
  workflow and document operations.** Reporting adds a concrete buyer-facing
  output layer: versioned templates, XLSX/DOCX/PDF deliverables, lineage and
  audited generation. Horizontal workflow automation and business reporting
  remain crowded markets.

### 1.3 Confidence at a glance

| Topic | Confidence | Why |
| --- | --- | --- |
| Repository metrics, test counts, CI gates | **High** | Counted from tracked files and observed in CI on `6fa9f4f`; main push run caveat noted in §6.2. |
| Existing capability status | **High to medium** | Checked against code, documentation, POC reports and tests; live provider, physical-device and production-signing paths are not exercised. |
| Replacement cost and timeline | **Medium** | Bottom-up estimate with explicit ranges; productivity and scope assumptions can move results by 25%–40%. |
| Software asset value | **Low to medium** | No revenue and few direct comparable sales; value depends on buyer fit. |
| Commercial scenarios B and C | **Low** | Speculative customer, pricing and retention assumptions. |

## 2. Current platform capability inventory

### 2.1 Repository baseline metrics

Metrics are for the source tree at `6fa9f4f` / `e8bf555` (25 December 2026),
before this report was added. Line counts include blank lines and comments.
JSON and YAML counts include contracts, lock files, schemas and workflow
definitions, not only application logic. Test counts are from the CI run on
`6fa9f4f`.

| Metric | Value | Notes |
| --- | --- | --- |
| Repository history | 566 commits, 5–25 December 2026 | Rapid, AI-assisted build history; 32 commits after revision 3 baseline `0221eb3`. |
| Handwritten C# production code | 144,943 lines in 506 `.cs` files | App 73,968 lines/254 files; Operations 33,973/89; Conductor 15,961/46; Reporting 12,532/53; Core 5,505/49; Client 1,924/7; Contracts 1,080/8. Excludes 13,684 generated client lines in 162 files. |
| C# test code | 87,229 lines in 149 `.cs` files | Five test projects; CI runs four offline suites with 1,042 passing tests (960 StoryForge, 69 client, 6 stub, 7 contract) plus 18 reporting test files (10,113 lines) inside StoryForge.Tests. |
| Python production code | 33,018 lines in 128 `.py` files | FastAPI inference, workflows, providers, media, MCP, storage, security. |
| Python test and helper code | 36,459 lines in `tests/`; 14,410 lines in `scripts/` | Unit, integration and mock tests plus CI/operator scripts (11,012 Python, 1,532 shell, 1,851 PowerShell). |
| UI production code | 49,355 lines in 290 TS/TSX files | Excludes test files and generated schema; includes test helper fixtures. Plus 2,647 CSS lines and 27,124 lines in the generated API schema. |
| UI test code | 29,261 lines in 78 test files; 2,554 lines in 9 browser E2E spec files | Vitest and Testing Library; 520 UI tests; 21 Playwright browser E2E tests in 13 files (3,651 lines including support). |
| Document reporting subsystem | 12,532 C# lines in `StoryForge.Reporting`; 6,421 lines in host reporting endpoints/services; 10,113 test lines; 4,649 UI production lines | Plus reporting UI tests and one reporting browser E2E spec; `reporting.db` schema migration 4; 31 reporting API path keys (39 methods); 3 reporting permissions. |
| Workflow packages and YAML | 5 default packages; 43 YAML files; 2,044 lines. Plus 2 archived story packages: 41 YAML files; 1,886 lines. | Default distribution has five general packages; `short-drama-episode` and `short-drama-production` are archived. |
| Integration definitions | 21 YAML definitions | 11 inference providers and 10 media providers, including deterministic fakes. |
| Application API | 276 `/api/` path entries in `openapi.app.json` (278 total path keys) | Checked-in contract; drift gate in CI. Includes 31 new reporting-service path keys. Total includes `/pair` and `/openapi.app.json`. |
| Runtime API | 28 path keys in `openapi.json` | Python inference/media wire contract with drift gate. |
| MCP tools | 23 tools | 11 workflow/project/run/artifact tools, 9 operations read tools and 3 confirmed operations writes; plus resources and one prompt. |
| Design documents | 28 files under `docs/design/`, 17,926 lines | Includes implemented designs, the reporting design proposal/decisions and unbuilt target designs. |
| Documentation | 87 Markdown files under `docs/`, 34,628 lines | Plus root and component READMEs. Total Markdown in the repo: 117 files, 39,208 lines; 21 report files (7,508 lines). |
| Automated tests passed in CI | **3,101** primary tests plus **21** browser E2E | Python Ubuntu 1,539 passed/8 skipped; Windows 1,536 passed/11 skipped; .NET 1,042; UI 520. CI run on `6fa9f4f` (run 51850582337). |
| CI checks | **18** | Python tests (Ubuntu/Windows), Ruff, dependency audit, OpenAPI drift, C# client, UI, Browser E2E, package build, package smoke (2 OS), full backup acceptance (2 OS), upgrade/rollback (2 OS), release signing smoke (2 OS), SBOM and licence inventory. |

### 2.2 Current architecture and boundaries

The current code is a three-layer, local-first application. It is not a cloud
multi-tenant service. One host owns one data directory. Runs execute one at a
time from a durable SQLite store. The Python runtime has no project state.
Reporting adds a host-owned reporting module, a bounded reporting database and
organization/project document storage, with PDF rendering isolated in a child
process.

```text
Clients
  Desktop browser, Capacitor shell, CLI, API clients
        |  HTTP/HTTPS + SSE; MCP over stdio or /mcp
        v
StoryForge.App (.NET 8 host, composition root)
  Web API (/api) + static UI + auth/TLS + SSE
  StoryForge.Conductor  package discovery, validation, run lifecycle
  StoryForge.Core       workflow, project, artifact contracts
  StoryForge.Operations operations kernel, rules, resources, integrations
  StoryForge.Reporting  report definitions/templates, data providers,
                        snapshots, durable generation jobs, XLSX/DOCX/PDF
                        renderers and audit outbox
  InferencePlatform.Client -> Python runtime (HTTP/HTTPS)
  Security audit service (in-process; loopback or authenticated remote listener)
  Diagnostics, settings, backups, CLI (workflow, project, audit, reporting, web)
        |
        +--> data/runs.db   projects, runs, steps, artifacts, approvals, batches, QA
        +--> data/app.db    users, orgs, roles, agents, tokens, connections, grants
        +--> data/audit.db  append-only hash-chained security audit log
        +--> data/operations.db  operations, work items, rules, resources, integrations
        +--> data/reporting.db   report definitions, templates, jobs, snapshots,
        |                       requests, source references, audit outbox
        +--> data/rate-limits.db persistent login and pairing rate-limit counters
        +--> data/projects/<projectId>/  artifact bytes and package snapshots
        +--> data/organizations/<orgId>/documents/  organization-generated documents
        +--> data/workflows, data/workflow-builder  org packages and drafts
        |
        v  HTTP/HTTPS + bearer token
Python inference service (FastAPI)
  Workflow step runtime, provider adapters, media adapters
  Provider config and verification (inference.db), encrypted vault (data/secrets)
  MCP stdio gateway and loopback adapter bridge
        |
        v  HTTPS
  External model, image, speech and music providers
```

Key boundaries observed in the code and docs:

- **Host owns state and authority.** Organizations, RBAC, scopes, audit,
  projects, runs, artifacts, reporting definitions/templates/jobs/documents and
  settings belong to the host. The Python runtime does not store project state
  and is replaceable.
- **Conductor depends only on Core.** `StoryForge.Core` does not reference the
  conductor, host, operations or reporting. The host composes the modules.
  Operations requests workflow runs through host services; Reporting reads
  through allowlisted data providers and never writes workflow state.
- **One data directory per host.** SQLite files and filesystem artifacts are
  local. There is no shared database over the network, cluster scheduler or
  cloud sync.
- **Reporting is host-owned and provider-bound.** Templates and definitions are
  versioned and published; generation jobs run in the host worker, capture a
  bounded snapshot under the caller's authority, write output through approved
  artifact/document writers, and record audit events through a transactional
  outbox. Renderers do not query databases or fetch arbitrary assets.
- **PDF rendering is isolated.** The packaged Playwright/Chromium headless shell
  runs in a hidden child worker with network access blocked, JavaScript disabled
  and bounded time, output and memory; the package bundles browser binaries,
  licence files and a hash evidence manifest.
- **The UI uses only the host API.** Generated TypeScript types come from
  `openapi.app.json`. The UI never calls Python directly.
- **One runtime endpoint, two key roles.** The host calls one configured
  inference/media/step endpoint and sends separate least-privilege `inference`
  and `admin` runtime keys; an older single-key fallback remains.
- **Local-first security.** Local mode binds loopback and acts as the local
  owner. Network mode adds TLS, login, sessions, CSRF checks, persistent
  login/pairing rate limits, a general `/api` rate limiter, device pairing, and
  an optional authenticated remote audit listener. Public internet exposure is
  out of scope.

### 2.3 Capability inventory by maturity

#### Implemented and verified

These capabilities exist in code and pass automated tests or CI gates. The
source-bearing baseline `6fa9f4f` passed all 18 checks. Verification means the
tested paths work; it does not prove every production path.

| Capability | What exists | Evidence and limits |
| --- | --- | --- |
| Declarative workflow packages | Portable YAML packages with typed models, inputs, outputs, steps, dependencies, conditions and prompts. No executable package code. Package format supports schema v2 and organization-scoped packages/drafts. | Loader, validator and contract tests pass in .NET and Python suites. Five default packages validate; two story packages are archived under `archive/workflows/`. Automated suites use fakes; live provider/media acceptance is deferred in the backlog. |
| Validation before execution | Checks step types, ports, models, connections, capabilities, prompt placeholders, cycles and inputs. Runs store a package content-hash snapshot. | Package validator and run tests pass. |
| Built-in workflow step types | 18 step types: text/plan/review/validate, foreach, template, data select/collect/merge, timeline build/render, SVG sanitize, evaluate, media generate, bundle/export package and human approval. | Step runtime contract tests pass. Media and timeline handlers use fake engines in the automated suites except where real adapters are separately implemented. |
| Workflow builder and versioning | Templates, create/copy/import drafts, edit profile/capabilities/models/inputs/outputs/steps/dependencies/conditions, validate, export, delete, draft test, publish and version listing. Organization-scoped drafts and packages; authoring guide and builder usability fixes. | UI, host API and package tests pass; generated-type drift gate passes; browser E2E covers the builder journey. |
| Durable execution and recovery | Runs, steps, events, artifacts and approvals in `runs.db`; retries, cancel, resume, approval pause/change rounds, leases, restart recovery, batches; deterministic failure injection, SSE reconnect and bounded load acceptance. | 960 host tests, Python runtime tests, reliability report and CI upgrade/rollback acceptance pass. Runs execute one at a time; there is no parallel scheduler. |
| Artifacts, review, revisions and QA | Content-addressed immutable artifacts with lineage, versions, diffs, decisions, ratings, revisions, rollback, QA reports/judgments/calibration/gate and export gate. | Host API and UI tests pass. Report-generated project artifacts are subject to optional artifact review; existing QA/export gates exclude report-generated rows. |
| Projects and deliverables | Organization-owned projects, archive/restore, uploads as artifact references and run inputs, deliverables, project connection grants/defaults, Markdown export with lineage, CLI project backup/restore. | API, UI and CLI tests pass. Archive replaces hard delete; project backup remains scoped and omits operations and reporting data. |
| Organizations, users and RBAC | Default organization, organization create/select/disable/enable/remove, invitations, ownership transfer, local users, built-in organization and project roles, active-organization isolation, resource permission checks, 12 operations permissions and 3 reporting permissions (`reporting.read`, `reporting.manage`, `reporting.generate`). | Organization, RBAC and reporting authorization tests pass. Reporting permissions are separate from project membership; cross-organization and cross-project access returns 404. |
| Service identities and API tokens | Organization-owned service identities with `read`, `run` and `approve` scopes, roles, rotation and revocation. Named API tokens with scopes and expiry. | Tests cover scope narrowing, human-only routes and revocation. Agent and service tokens cannot manage or generate reports; agents with read scope can read reporting data only where their role allows. |
| Organization agents | Agent profile linked one-to-one to a service identity; immutable instruction revisions and hashes; management API and UI; token scopes `read` and `agent`; run/batch/draft-test attribution. | Agent authorization, attribution and management tests pass. No autonomous loop in the host; instructions are stored text and are not executed or added to prompts. Agents cannot approve or directly write project data or artifacts. |
| Authentication and Network mode | Local owner loopback mode; Network mode with TLS, login, sessions, CSRF checks, API tokens, device pairing with certificate pinning, audit logging of auth events, persistent login/pairing limits and general `/api` rate limiting with separate expensive/streaming budgets. | Host API, UI, rate-limit and security tests pass; tests cover Host/Origin, non-loopback refusal, CSRF, pairing expiry/path escape, 429 behaviour and authenticated remote audit. General API buckets are in-memory per host process; no enterprise SSO/SAML/OIDC for the app. |
| Python inference, media and provider verification | FastAPI service, provider-neutral wire contract, 11 inference definitions and 10 media definitions, capability/locality discovery, encrypted vault, streaming, usage/cost, mock harness, timeline render with ffmpeg. Provider verification hardening merged in PR #1099 (`6fa9f4f`): response-body validation, 24-hour pass expiry, startup gating and stale-route handling; opt-in sanitized live acceptance harness. | Python tests and OpenAPI drift pass. Real adapters exist for image (OpenAI, Together), speech (Kokoro, Deepgram Aura 2) and music (ACE-Step). Live acceptance is not recorded; effect and generative video engines are deterministic fakes. |
| Document and Reporting Services | Organization- and project-scoped report definitions and templates with drafts, immutable published versions, archive and version selection; allowlisted project and Operations data providers; preview; durable generation worker with idempotent requests, leases, cancellation, refresh, regenerate, hidden pending artifacts and bounded snapshots in `reporting.db`; XLSX (`ClosedXML`), DOCX (`DocumentFormat.OpenXml`) and PDF (`Playwright`/Chromium) renderers with deterministic canonical/byte normalization; lineage and source references; reporting audit events with transactional outbox; branding; organization document storage; reporting UI workspace and project Reports section; backup/restore and manual snapshot cleanup. | Reporting POC acceptance matrix passes on Windows with real XLSX, DOCX and PDF outputs; measured project DOCX 800 ms, project PDF 1,313 ms, 1,000-row Operations XLSX 1,447 ms and PDF 1,927 ms. 18 reporting test files and reporting UI tests pass in CI; 960 host tests include reporting coverage; 520 UI tests and 21 browser E2E tests pass. Limits: no scheduler/trigger/external delivery, no field-level encryption, PDF worker cap 768 MB (owner-approved), manual snapshot cleanup, XLSX/DOCX canonical equivalence rather than byte identity, cross-platform PDF pixel parity not claimed. |
| Business operations: kernel and workflow linkage | Organization-scoped operations, versioned definitions, typed records, parties, commitments, teams, queues, work items, dependencies, standalone human decisions, timelines, related links, today/overdue views, workflow run outbox/observation/evidence and completion criteria. | Host tests, migration 14, backup/restore, real host API routes and browser E2E operations journey pass. Runs still execute one at a time; industry examples use the fake adapter. |
| Business operations: rules, time and resources | Business events, closed rules and triggers, automation identity, retries, failure visibility and exception work items; organization time zone, calendars, commitment risk/breach views; resource types, resources, availability, reservation holds/confirms/moves/cancels/fulfills/no-shows and conflict detection. | Phase 3–5 host and UI tests pass. Rule actions are closed; production connectors and a general rule editor remain out of scope. |
| Business operations: integrations, UI and reports | Connection grants and vault references; host-owned inbound endpoints with adapter verification, rate limits, replay and dedupe; action outbox and human exceptions for unknown outcomes; full operations UI, saved views, accessible reports, bounded JSON/CSV exports with mandatory audit; 12 operations permissions. | Phase 6–7 tests pass with fake adapter/secret resolver and real host route tests. Operations live vendor connectors, public outbound webhooks and cloud multi-tenancy are out of scope; platform Google Calendar sync is a separate module added after this snapshot. |
| Security audit and diagnostics | Separate append-only hash-chained `audit.db`, loopback `/v1` API, scoped tokens, query/export/verify/purge, backup/restore; host and Python producers; expanded event coverage including reporting events; optional authenticated HTTPS remote audit listener with split inference/admin runtime keys and delegated operator metadata. Structured logs, health/readiness, diagnostics bundles and fingerprinted error occurrences without secrets or home paths. | Audit, diagnostics and security tests pass; trust-boundary, security overview and disclosure policy are documented. Without the optional remote audit URL, runtime audit stays loopback-only; the listener runs in the host process; cross-store consistency and advisory delegation limits are documented. |
| MCP gateway | Optional stdio gateway and Network-mode Streamable HTTP `/mcp` with OAuth 2.1/PKCE, consent, audience-bound MCP tokens, per-request `/api` delegation and loopback bridge. 23 tools, resources and `run_workflow` prompt. | MCP tests and offline MCP package acceptance pass. Host RBAC and token scopes stay authoritative. No upload, export, approval-decision or reporting tools; content size cap applies. |
| Web UI and mobile shell | React 19/Vite SPA with catalog, builder, projects, artifacts, runs, approvals, batches, organizations, business operations pages, reporting workspace, project Reports section, settings, auth pages and login/setup; generated API types; Capacitor connect shell with QR pairing, one-time code, host check and certificate pinning. | 520 UI tests in 78 files, both builds, 21 Playwright browser E2E tests including 12 accessibility tests and the reporting journey; manual accessibility follow-up recorded on 2026-12-24 with remaining local-mode limits. Physical Android and iOS device acceptance is not verified. |
| Packaging, install, upgrade, rollback and signing | Self-contained .NET package, bundled Python runtime, pinned Chromium headless shell plus Playwright driver/licence/checksum evidence, UI build, install scripts, versioned installs, upgrade without replacing data, rollback; ECDSA P-256 detached signing hooks and optional Windows Authenticode hooks; real-package upgrade/rollback acceptance; manual verified update-check CLI. | Package build/smoke (now including packaged PDF self-test), upgrade/rollback (2 OS) and release signing smoke (2 OS) pass in CI. No production signing certificate/trusted publisher/timestamp, no Settings/diagnostics update card, no automatic update. |
| Provider and model management | Provider settings, connection testing, enable/disable, model discovery/load/unload, capability records, integration catalog and schema, runtime admin/inference keys, encrypted vault with environment fallback during migration. | Runtime tests, schema checks and split-key security tests pass; host sends separate least-privilege inference/admin keys with a single-key fallback for older deployments. Live acceptance is deferred in the external-dependency backlog. |

#### Implemented but incompletely verified

| Capability | What exists | Verification gap |
| --- | --- | --- |
| Live model, media and document generation against real providers | Provider adapters, streaming, reasoning/log probabilities, usage and cost handling; real image, speech and music adapters; opt-in live acceptance harness with sanitized evidence format. | Automated suites use mock services and fake media engines. No passing live run with real credentials/local engines exists; acceptance is tracked in the external-dependency backlog. |
| Full media production | Real image, speech and music definitions and adapters; timeline renderer builds an MP4 with ffmpeg; story packages are archived. | No recorded live run against real engines; effect and generative video engines are fake. Full episode production is outside core 1.0. |
| Real-device mobile use | Capacitor connect shell, QR pairing, native TLS pin plugin, component tests. | Physical Android and iOS device verification is not recorded; no device lab or CI device tests. |
| Remote runtime and distributed setup | Host can call an HTTPS runtime endpoint with trusted certificate; split inference/admin runtime keys, TLS and an optional authenticated remote audit listener are tested. | Without the remote audit URL, runtime audit stays loopback-only; the listener runs in the host process. Multiple runtime instances and production remote deployment validation remain follow-up work. |
| Production signing and update UX | Signing hooks (ECDSA P-256 and optional Windows Authenticode), CI release-signing smoke on two OS, and opt-in verified `update check` CLI pass; one configured public key. | No production certificate, trusted publisher, trusted timestamp or update metadata; update check is manual CLI only, with deferred Settings/diagnostics status card and no background/auto-update path. |
| Clean-environment and handover acceptance | Role guides, compatibility policy, changelog, provenance register, security overview, support and handover drafts, deployment acceptance scripts and partial clean-environment record exist. | Full fresh-machine/VM walkthrough with LAN/firewall, trusted-browser HTTPS sign-in and live provider; second-reviewer handover walkthrough; named subsystem/backup owners, alternate admin and owner confirmations are not recorded. |
| Legal and provenance clearance | Provisional proprietary `LICENSE`, `NOTICE`, `CONTRIBUTING.md`, provenance register, supply-chain evidence and package metadata review exist. | Not legal advice or clearance. Owner/legal confirmations, legal name/wording, contributor/contractor IP records, AI provenance, native pinning origin/attribution, trademark clearance and provider/runtime terms review remain open. |
| Independent security validation | Strong automated security tests, dependency audit, SBOM/licence evidence, trust-boundary documentation and disclosure policy. | No independent penetration test or external security assessment has been completed. |
| Manual accessibility acceptance | Automated axe/keyboard/responsive checks pass; manual Edge/NVDA, keyboard and 200% zoom follow-up checks are recorded. | Some local-mode controls and provider/connection error states were not manually exercised; physical device checks remain separate. |
| Reporting cross-platform and scale evidence | PDF verification covers isolated worker, blocked routes, deterministic metadata and CI Linux package smoke/POC Windows evidence; performance measured for 1,000-row Operations report. | POC measurements are from one Windows workstation; Linux local validation was not available in that worktree; cross-platform PDF pixel parity and missing-glyph tests are not claimed; peak PDF memory was measured in R9 spike, not resampled by POC. |
| Current main push run | Source-bearing `6fa9f4f` and PR tree `a45f9b4` passed all 18 checks. | Automatic push run on documentation merge `e8bf555` had one UI test failure in `RulesFailuresPage.test.tsx:309`; the Windows upgrade/rollback check completed successfully, leaving 17 of 18 checks green. |

#### Prototype or incomplete functionality

| Capability | Current state | Why it is incomplete |
| --- | --- | --- |
| Real sound-effect and generative video engines | Definitions use deterministic fake engines for effects and video. | Real effect and generative video engines are not implemented. Timeline render can assemble stills and audio, but not generate real video scenes. |
| Autonomous agent operation | Agents are organization identities with profiles and instructions; an external runtime calls the API or MCP. | The host does not run an autonomous loop, does not execute instructions and does not add them to prompts. Approval decisions are human-only. This is deliberate scope, not an unfinished runtime. |
| Desktop and mobile native applications | Capacitor wraps the host-served web client. | No native desktop app; native shells store one host and do not run the host or runtime. Multiple saved hosts and switching are future work. |
| Reporting automation and delivery | Reporting generates and downloads documents on demand; snapshots expire after 30 days and cleanup is manual. | No report scheduler, workflow-triggered generation, external delivery, field-level encryption or custom role editor; existing project Markdown and Operations exports are separate. |
| General business connectors | Reference operations inbound/outbound adapters, platform calendar feeds and optional Google Calendar sync, and inference/media providers only. | **Consolidated connector gap:** no CRM, ERP, payment, email or generic database connectors; no live vendor connectors or public outbound webhooks. Google Calendar is the only external business connector and live provider acceptance is not recorded. This is the canonical connector-gap statement for this report; §2.4 and §7.3 refer here. |

#### Documented but unimplemented designs

These are design assets, not features. They must not be counted as current
platform capability.

| Design or proposal | Documented scope | Implementation state |
| --- | --- | --- |
| Target architecture gaps | Project hierarchy, context, story bible, characters, canon, review inbox, QA continuity route, per-project database and temporary workspaces, target `host` command group. | Partial phases in `docs/design/architecture.md`; listed gaps are not built. |
| Resource-aware scheduling | Deferred work and resource limits design. | Research/design; not implemented as a general scheduler. |
| Protected workflows and privileged steps | Package trust and privileged step access research. | Design only. |
| Provider specialization, telemetry, dynamic threat intelligence | Domain metadata/evaluation, opt-in telemetry, malicious prompt detection research. | Design/research only or not scheduled. |
| Reporting design expansion | The document reporting design proposal records the first slice and boundary; the Phase 0 decisions record constraints and approved deviances. | First slice is implemented through R14 with POC evidence; scheduling, delivery, richer formats and enterprise extensions remain unbuilt. |
| Formal brand clearance and future rebrand | Owner retained StoryForge and cleaned user-visible naming; compatibility paths remain. | No rebrand planned; legal clearance and owner confirmations remain in the external-dependency backlog. |
| Deployment follow-ups | Separate audit OS process/account, multiple runtimes, forwarded headers, more host management. | Remote audit listener and split runtime keys are implemented; remaining follow-ups are not built. |

#### Planned future functionality

- Remaining target-v1 architecture phases: Phase 1 story-domain routes and
  review inbox; Phase 5 physical mobile end-to-end verification; Phase 6 real
  effect and video engines; Phase 7 full episode production (outside agreed
  core 1.0); Phase 8 production code signing/trusted publisher and update
  status UX (hooks and manual verified update-check CLI exist).
- External-dependent acceptance items recorded in the
  [backlog register](../backlog/README.md): independent penetration test,
  live provider/media acceptance, production signing/update metadata, physical
  Android/iOS device verification, full clean-environment walkthrough, handover
  ownership/review and owner/legal licence confirmations.
- Business operations expansion beyond M12: production connectors beyond
  reference adapters, agent business-data write scope if separately approved,
  and cloud/multi-tenant operations.
- General-purpose platform capabilities beyond the current 1.0 target: cloud
  multi-tenancy, enterprise SSO and provisioning, broad third-party connectors,
  marketplace, billing, compliance certifications and support operations.

### 2.4 Current strengths and weaknesses

**Strengths observed in the repository:**

- Clear process boundaries and dependency direction. The conductor does not
  depend on the host or Python client; the Python runtime has no project state;
  Reporting reads through allowlisted providers and has its own store.
- Document and Reporting Services add a concrete document-layer asset:
  versioned definitions/templates, durable jobs, deterministic XLSX/DOCX/PDF
  renderers, lineage, bounded snapshots, redacted data providers and audited
  generation. This is broader than typical prompt-chain tools and complements
  workflow outputs and operations data.
- Strong security architecture for a local-first product: RBAC, scope narrowing,
  human-only approvals, isolated hash-chained audit, encrypted vault,
  origin/host checks, TLS, device certificate pinning, PDF worker isolation and
  reporting audit outbox.
- Deterministic workflow packages with content-addressed artifacts, lineage,
  review, QA and export gates.
- High test-to-code ratio and broad CI coverage across three languages and two
  operating systems. Lock files pin transitive dependencies; 18 CI gates include
  browser E2E, accessibility automation, coverage baselines, SBOM/licence
  inventory, backup/restore, upgrade/rollback, signing smoke and packaged PDF
  self-test.
- Operational hardening is implemented: general API rate limiting, persistent
  login/pairing limits, expanded audit coverage, authenticated remote audit with
  split runtime keys, encrypted full-instance backup/restore with
  schedule/retention, real-package upgrade/rollback, signing hooks, verified
  update-check CLI and provider verification expiry/startup gating.
- Extensive written design memory and transferability material: 87 docs and 28
  designs, role guides, compatibility policy, changelog, security overview,
  provenance register, support/handover drafts, reporting reports and a brand
  decision. The frozen maintainability snapshot is fully burned down; the
  rolling report records active findings outside that snapshot (see the
  evaluation remediation report for the reconciled current counts).

**Weaknesses and limits observed in the repository:**

- Not a cloud service: no multi-tenancy, cloud sync, horizontal scale or
  multi-runtime execution. Runs execute sequentially per host.
- No enterprise identity integration for the application (SSO/SAML/OIDC,
  SCIM), no compliance certifications, no support SLA and no billing/metering.
- Integration breadth is still narrow. The consolidated connector gap is in
  §2.3: no CRM, ERP, payment, email or generic database connectors, and only
  reference operations adapters plus optional Google Calendar sync.
- Live engine validation is incomplete. Effect and video engines are fake; no
  live provider/media acceptance run is recorded; physical mobile devices are
  not verified; some manual accessibility local-mode controls remain
  unexercised; production signing metadata is absent.
- Independent security validation is not complete: no penetration test or
  external audit; audit runs in the host process and remote delegation metadata
  is advisory.
- Reporting limits are real: no scheduling/delivery, first-slice formats only,
  manual snapshot cleanup, 768 MB PDF worker cap, no cross-platform PDF pixel
  guarantee, and reporting tests rely on POC/local evidence for performance.
- Transferability remains incomplete: clean-environment walkthrough, handover
  ownership, brand clearance and owner/legal licence and provenance
  confirmations are external dependencies.
- Current main push CI caveat: the automatic run on the docs-only merge commit
  `e8bf555` showed a failing UI test (17 of 18 checks green after Windows
  rollback completed) while the PR tree passed 18/18; this is a short-term
  verification signal to clear before treating `main` as fully green.
- The design and documentation volume is large. Some documents describe
  historical or unbuilt behavior, and keeping status accurate is maintenance
  work. The rolling maintainability report count changed after this snapshot;
  see the evaluation remediation report for the reconciled counts.

## 3. Human engineering replacement-cost estimate

### 3.1 Method and labor assumptions

This estimate uses the same bottom-up work breakdown and conventions as
revisions 1–3. Each subsystem is sized from implemented scope, code volume,
test volume, integration boundaries and security requirements. The three
scenarios apply different productivity, quality and rate assumptions. The result
is cross-checked against code size and complexity; it is not derived only from
lines of code.

**Definitions:**

- **Productive person-month (PM):** 160 hours of useful engineering, QA, review
  or documentation work. It excludes leave, internal administration and idle
  time.
- **Staffed person-month:** one calendar month of a paid team member. The
  difference between staffed and productive months covers onboarding, internal
  coordination, leave and normal administrative work.
- **Fully loaded labor cost:** salary or total compensation, employer benefits,
  payroll taxes, tools, facilities/overhead and management. It is not an
  external agency hourly bill rate, which also includes vendor profit.
- **Geography:** baseline assumes a US-based remote team at mainstream
  professional rates. Nearshore or offshore delivery is discussed as a
  sensitivity, not used as the base case.

**Labor benchmark evidence (unchanged from December 2026 baseline):**

| Benchmark | Data point | Use in this report |
| --- | --- | --- |
| BLS OEWS, May 2025 | Software developers median **$135,980**, mean **$148,100**; QA analysts/testers median **$104,300**; information security analysts median **$129,180**; technical writers median **$90,390**; computer and information systems managers median **$175,140**. | Mainstream US wage anchors. Broad occupation groups; BLS does not publish seniority-specific pay. Sources S1–S5 in revision 3 §13. |
| BLS ECEC, December 2025 | Private-industry total compensation **$46.15/hour**; wages **$32.36** (70.1%); benefits **$13.79** (29.9%). | Converts wages to employer cost; facilities and tools are added separately in loaded rates. Source S6. |
| Levels.fyi 2025 report | US software engineer median total compensation **$192.5K**; entry **$155K**, mid **$226K**, senior **$312.6K**. Big-tech skew. | Upper-market cross-check; not the median baseline. Source S7. |
| Robert Half 2026 guide (via LeadDev) | National average starting base salary midpoints: software engineer **$142,000**; DevOps **$145,750**; QA manager **$117,500**; software/applications manager **$156,500**. | Mainstream employer base-salary cross-check. Source S8. |
| Accelerance 2026 and 2025 outsourcing surveys; Keyhole vendor benchmark | Senior bill rates: Latin America **$60–$75/hour**; Asia **$31–$41/hour**; North America vendor benchmark senior **$125–$250+/hour**. | Shows wide external vendor range; not equivalent to internal loaded cost. Sources S9–S10. |

**Scenario loaded rates:**

| Scenario | Loaded cost per staffed PM | Approximate annual loaded cost per FTE | Rationale |
| --- | --- | --- | --- |
| Optimistic | **$15,000** | **$180,000** | Experienced mainstream US team, small and stable, near BLS median wage plus burden and overhead. |
| Realistic | **$18,000** | **$216,000** | Senior-leaning US team with part-time QA, security, docs and release roles; above BLS median but below big-tech total compensation. |
| Conservative | **$22,500** | **$270,000** | Senior and specialist-heavy team and contractors, higher overhead, more review cycles and rework. |

### 3.2 Replacement-cost scenarios

Revision 4 adds the 12th direct subsystem (Document and Reporting Services,
10.0 realistic PM) and 1.0 PM of reporting QA/documentation overhead. The
reporting estimate covers definitions/templates, data providers, snapshots,
durable generation worker, audit outbox, XLSX/DOCX/PDF renderers with isolation,
UI, packaged browser payload and authoring/operator docs. Existing subsystems
and rates are otherwise unchanged.

| Item | Optimistic | Realistic | Conservative |
| --- | --- | --- | --- |
| Conditions | Experienced small team, favorable conditions, limited rework, reuse of mature open-source components. | Competent professional team, normal delivery conditions, normal integration and review cycles. | Senior/specialist team, additional architecture refinement, integration problems, debugging, security rework and longer stabilization. |
| Calendar duration (central) | **17 months** (range 15–18) | **22 months** (range 20–24) | **30 months** (range 26–34) |
| Average staffed team | **6.0 FTE** | **7.0 FTE** | **8.0 FTE** |
| Staffed person-months | **104.4 PM** | **152.2 PM** | **243.1 PM** |
| Productive effort | **94.0 PM** | **137.0 PM** | **204.2 PM** |
| Utilization (productive share of staffed time) | **90%** | **90%** | **84%** |
| Engineering hours (productive) | **15,040** | **21,920** | **32,672** |
| Loaded cost per staffed PM | $15,000 | $18,000 | $22,500 |
| Effective cost per productive PM | about $16,667 | **$20,000** | about $26,800 |
| **Fully loaded labor cost** | **$1,566,000** | **$2,740,000** | **$5,470,000** |
| **Rounded valuation range** | **$1.3M–$1.8M** | **$2.4M–$3.1M** | **$4.4M–$6.4M** |

Optimistic direct engineering is scaled to 77.0 PM (70% of realistic direct
engineering); conservative direct engineering is scaled to 161.7 PM (147% of
realistic direct engineering), reflecting the scenario conditions. The
optimistic shared overhead is 17.0 PM; conservative shared overhead is 42.5 PM.

**Team composition assumptions:**

- **Optimistic (6.0 FTE average):** 1 lead/architect, 1 .NET backend engineer,
  1 Python/runtime engineer, 1 frontend/mobile engineer, 1 operations/reporting
  backend engineer, and shared capacity across QA, release, security review,
  documentation and coordination. The team is senior and stable.
- **Realistic (7.0 FTE average over 22 months):** direct engineering averages
  about 5.0 FTE (lead/architect, about two .NET/operations/reporting engineers,
  one Python engineer, and one frontend/mobile engineer with overlap across
  roles). The remaining staffed capacity covers QA, part-time security/
  architecture review, documentation, release engineering, onboarding and
  coordination.
- **Conservative (8.0 FTE average over 30 months):** direct engineering
  averages about 5.0 FTE, QA about 0.6 FTE, security/architecture about 0.4 FTE,
  documentation/release about 0.6 FTE, and the rest covers integration,
  onboarding, leave and rework. Contract specialists may fill security, mobile,
  media, reporting/PDF and integration gaps.

### 3.3 Cost categories by scenario

The same work breakdown is shown by category. Figures are rounded to the nearest
$1,000; totals may differ by up to $1,000 because of rounding.

| Category | Optimistic PM | Optimistic cost | Realistic PM | Realistic cost | Conservative PM | Conservative cost |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Direct engineering (12 subsystems) | 77.0 | $1,283,000 | 110.0 | $2,200,000 | 161.7 | $4,331,000 |
| Shared assurance and delivery overhead | 17.0 | $283,000 | 27.0 | $540,000 | 42.5 | $1,139,000 |
| **Total productive effort and cost** | **94.0** | **$1,566,000** | **137.0** | **$2,740,000** | **204.2** | **$5,470,000** |

**Realistic shared overhead detail:**

| Shared activity | What it covers | PM | Cost |
| --- | --- | ---: | ---: |
| Independent QA and test automation | Test strategy beyond developer tests, cross-layer/cross-platform regression, mock harness maintenance, package smoke including PDF self-test, accessibility/browser checks, defect triage. | 8.5 | $170,000 |
| Security and architecture review | Threat model, auth/RBAC review including reporting permissions/isolation, secrets/log review, dependency/PDF browser supply-chain review, architecture boundary checks, remediation review, pre-release security testing. | 5.0 | $100,000 |
| Documentation and design assets | Architecture/design records, install/upgrade/operator guides, reporting reports and user guidance, role guides, API reference, compatibility/support/handover material, UI reports, contributor process, release notes. | 5.5 | $110,000 |
| Release engineering and CI gate development | Eighteen CI checks, lock files, dependency audits, OpenAPI/client drift checks, coverage/SBOM evidence, build/package validation, bundled Chromium/browser licence evidence, backup/upgrade/signing smoke, workflow scripts, Windows runner support. | 3.0 | $60,000 |
| Integration, stabilization and coordination | Cross-team integration, milestone stabilization, performance/failure testing, late defect fixes, handover. | 5.0 | $100,000 |
| **Overhead subtotal** | | **27.0** | **$540,000** |

**Exclusions:** these costs exclude GPU or workstation hardware, model and
provider usage, cloud hosting, external penetration testing, SOC 2 or ISO audit
fees, legal and trademark work, code-signing certificates, physical-device
purchase/lab costs, clean-machine hardware, sales and marketing, customer
support, and working capital. At a senior North American bill rate of
$125–$250/hour (S10), direct agency labor is roughly 1.0–2.0 times the realistic
internal effective rate of about $127/hour, before differences in agency
productivity and coordination.

### 3.4 Sensitivity

| Change in assumption | Approximate effect on realistic cost |
| --- | --- |
| Heavy use of AI coding assistants with strong human review | Could reduce productive effort by 15%–30%; increases review and provenance diligence. |
| Nearshore or offshore delivery at $45–$75/hour bill rates | Could reduce cash cost by about 35%–55%; adds coordination, security and key-person risk. |
| Full enterprise requirements (SSO/SAML, SCIM, SOC 2 Type II, multi-tenant cloud) | Adds a separate 20–40 PM program and ongoing compliance cost; not part of this replacement baseline. |
| Scope reduction to a generic workflow engine without story packages or media runtime | Could remove roughly 10–18 productive PM from the direct scope. |
| Scope reduction removing document reporting | Could remove roughly 8–12 productive PM direct plus about 1–1.5 PM shared overhead. |
| Longer stabilization or higher defect rework | Moves the result toward the conservative case; late defects cost substantially more to fix than unit-stage defects. |

## 4. Subsystem-level engineering breakdown

This breakdown is for the **realistic** scenario. Costs use the effective rate of
**$20,000 per productive PM** ($2.74M divided by 137 productive PM). Subsystem
estimates include the developer tests written with each subsystem. Shared
infrastructure is counted once. Independent QA, security/architecture review,
documentation, release engineering and coordination are listed separately in
§3.3 so they are not counted twice in the direct rows.

### 4.1 Direct engineering subsystems

| Subsystem | Existing functionality | Complexity | PM | Cost | Major technical challenges | Dependencies | Confidence |
| --- | --- | --- | ---: | ---: | --- | --- | --- |
| 1. Platform foundations, contracts and shared C# core | Solution structure, shared Core contracts, typed API/client generation, settings, dependency direction, build and test plumbing. | Medium-high | 4.0 | $80,000 | Stable contracts across C#, Python and TypeScript; keeping Core independent; generated-client drift. | None; foundation for all other C# work. | High-medium |
| 2. Declarative workflow packages, validation, builder and versioning | Package schema v2, typed models, inputs/outputs, loader/validator, five default packages plus two archived story packages, builder drafts, templates, import/export, publish and versions, organization scoping. | High | 7.0 | $140,000 | Safe package parsing without executable code; dependency and cycle detection; preserving package identity and snapshots; matching UI edits to YAML. | 1; host API/storage for builder; RBAC for builder writes. | High |
| 3. Durable runs, approvals, batches, artifacts, review, QA and exports | Run store and state machine, step attempts, events, leases, restart recovery, approvals/change rounds, retries, batches, artifact versions/lineage, review, QA gate, export lineage, project backup. | High | 9.0 | $180,000 | Crash-safe run state; leases across processes; approval and change-request semantics; immutable content-addressed artifacts; backup consistency. | 1, 2; Python runtime contract; auth/RBAC; project model. | High-medium |
| 4. Python inference and media runtime | FastAPI service, provider-neutral contracts, 11 inference and 10 media definitions, provider adapters, deterministic fakes, capability/locality discovery, vault, response-validated verification with expiry/startup gating, live acceptance harness, streaming, usage/cost, timeline render. | High | 8.0 | $160,000 | Provider differences and failure modes; encrypted vault and key rotation; streaming and timeouts; real media engine integration; deterministic test fakes; provider verification state. | 1 for contracts; host connection grants and settings; external providers. | Medium |
| 5. Organizations, projects, RBAC, ownership, connections and preferences | Organizations, users, members, invitations, ownership transfer, built-in roles and permissions, project ownership/members/transfer, connection metadata/grants/defaults, preferences, active-organization isolation, three reporting permissions. | High | 6.0 | $120,000 | Consistent permission model across org and project scope; avoid privilege escalation; 404 isolation; connection grants, report visibility and credential references. | 1; storage in `app.db`; audit hooks. | High |
| 6. Authentication, Network mode, TLS, pairing, tokens, service identities and agents | Local owner mode, Network login/sessions/CSRF, TLS generation/import/CA, API tokens, device pairing and certificate pinning, service identity scopes, agent profiles/immutable revisions/attribution/UI. | High | 6.5 | $130,000 | Token and session security; CSRF and Host/Origin checks; native TLS pin bridge; agent scope restrictions; keeping approvals human-only. | 1, 5; UI settings; audit; host and Capacitor shell. | Medium-high |
| 7. Security audit, diagnostics, health and observability | Isolated `audit.db` hash chain, loopback `/v1` API and optional authenticated remote audit listener, scoped tokens, query/export/verify/purge, backup/restore; expanded event coverage including reporting events and transactional outbox; structured logs, readiness, diagnostics bundles, error fingerprints. | Medium-high | 4.0 | $80,000 | Tamper-evident log and retention; secret redaction; producer coverage across host and Python; cross-store write window; host-process listener and advisory remote delegation. | 1, 5, 6; many host routes. | Medium |
| 8. Web UI and Capacitor connect shell | React 19/Vite SPA with catalog, builder, projects, artifacts, runs, approvals, batches, organizations, operations, settings, reporting, auth pages; generated types; mobile connect shell and native pin plugin. | High | 10.5 | $210,000 | Large stateful screens; consistent error/loading/denied states; API type drift; accessible responsive UI; native plugin and certificate pinning; reporting editor/preview/history states. | Host API and OpenAPI contract; auth; all domain routes. | Medium-high |
| 9. MCP gateway | Stdio gateway and Network-mode Streamable HTTP `/mcp`; OAuth 2.1/PKCE, consent, audience-bound tokens, delegation, 23 tools (including 12 operations tools), resources, prompt. | High | 3.0 | $60,000 | OAuth flows and audience binding; no permission bypass; per-request delegation; bounded content; safe HTTP bridge. | Host API and RBAC; auth; Python runtime; audit. | Medium |
| 10. Packaging, installers, upgrade, rollback and package smoke | Self-contained .NET folder package, UI bundle, Python runtime integration, pinned Chromium browser/licence/checksum evidence, versioned installs, upgrade without replacing data, rollback, package smoke including PDF self-test, real-package upgrade/rollback acceptance, ECDSA/Authenticode signing hooks and verified update-check CLI. | Medium | 2.5 | $50,000 | Cross-platform packaging; bundled runtime and browser payload; preserving data and legacy workflows; isolated smoke environment; production signing certificate/trusted publisher and update status UX. | Host, UI, Python runtime, workflows; CI runners. | Medium |
| 11. Business operations layer (M12 Phases 1-7) | `operations.db` migrations 1-14; operations, records, commitments, teams/queues, work items, decisions, links/timeline; run outbox/observation/evidence; business events, rules/triggers, automation identity and retries; calendars/time zone/risk; resources/reservations; integration connections, inbound verification, action outbox/exceptions; saved views, reports, bounded exports/audit; operations UI, 12 permissions and 12 generic MCP operations tools. | High | 39.5 | $790,000 | Cross-store workflow linkage; closed rule/action catalogue; reservation conflict atomicity; signed inbound adapters and unknown-outcome exceptions; safe export redaction and audit; migration/backup/reset proof across 14 migrations. | 1, 3, 5, 7, 8, 9; workflow engine; audit; RBAC; UI. | Medium-high |
| 12. Document and Reporting Services | `reporting.db` schema migration 4; organization/project report definitions and templates with immutable published versions and archive/select; allowlisted project/Operations data providers; preview and durable generation worker with idempotent requests, leases, cancellation, refresh/regenerate, hidden pending artifacts, bounded snapshots and source references; XLSX/DOCX/PDF renderers with deterministic normalization and renderer/version descriptors; isolated PDF Chromium worker with network blocking, JS disable, timeout/output/memory caps; transactional audit outbox; 3 reporting permissions; 31 reporting API path keys; reporting UI workspace/project Reports section; backup/restore and manual snapshot cleanup; bundled browser licence/evidence manifest. | High | 10.0 | $200,000 | Canonical document model across three formats; deterministic OOXML/PDF output; safe HTML/asset validation; cross-store artifact/document lifecycle and hidden pending state; worker lease/idempotency/cancellation/audit durability; sensitive-field exclusion; PDF child-process isolation, packaging and memory/time limits; accessible complex UI. | 1, 3, 5, 7, 8, 11; project/operations data providers; artifact writer; audit; RBAC; packaging/CI. | Medium-high |
| **Direct subtotal** | | | **110.0** | **$2,200,000** | | | |

### 4.2 Subsystem observations

- **Largest effort remains the business operations layer (39.5 PM), the web UI
  (10.5 PM), Document and Reporting Services (10.0 PM), the run engine (9.0 PM),
  the Python runtime (8.0 PM) and workflow package/builder layer (7.0 PM).**
  These carry most user-visible behavior and integration surface.
- **The host is the largest component by code.** `StoryForge.App` has 254
  production files and 73,968 C# lines; `StoryForge.Reporting` adds 53 files and
  12,532 lines; `StoryForge.Operations` has 89 files and 33,973 lines. Splitting
  modules reduced oversized files but increased total file count and import
  boilerplate; this is a maintainability consideration, not a correctness
  failure.
- **Reporting is a real subsystem, not a thin export.** It owns data
  publication, a dedicated SQLite database, durable jobs, snapshots, renderers,
  document lifecycle, authorization, audit events, UI and browser packaging.
  The estimate reflects that scope and its cross-cutting tests.
- **The security and identity subsystem is larger than a typical local app**
  because of organizations, roles, service identities, agents, TLS, pairing,
  OAuth for MCP, report permissions, PDF isolation and hash-chained audit. This
  is a real differentiator and a real cost driver.
- **The Python runtime has a wide provider surface but limited live
  verification.** Provider and media adapter framework, deterministic fakes,
  vault and verification harness are implemented. Real video/effect engines
  remain open work.
- **Confidence is lowest for live provider/media behavior, production signing,
  physical mobile behavior and cross-platform PDF rendering**, because external
  contracts, live engines/devices and platform font/browser differences are
  harder to observe than local tests.

## 5. Development timeline reconstruction

### 5.1 Realistic 22-month timeline (updated baseline)

The critical path runs through stable contracts, run store, Python step
contract, host identity/API integration, then UI/package integration and final
security/release stabilization. UI, Python runtime, audit, operations and
reporting can proceed concurrently after contracts and data providers are
stable. Milestone 12 adds a parallel business operations workstream from about
months 8–19. Document reporting adds a parallel workstream from about months
13–21 after run artifacts and operations providers exist: definitions/templates
and storage, data providers/snapshots/generation worker, renderers (XLSX/DOCX
first, PDF isolation/browser packaging later), UI/E2E and evidence/docs. It
raises realistic duration from 20 to 22 months (range 20–24) at 7 FTE. Optimistic
and conservative timelines are 17 and 30 months as shown in §3.2.

```text
Month:          0    1    2    3    4    5    6    7    8    9   10   11   12   13   14   15   16   17   18   19   20   21
Foundations     |====|====|====|
Workflow model       |==============| (packages, validation, builder, versions)
Run engine                |====================| (store, approvals, batches, artifacts, QA)
Python runtime            |=================| (providers, vault, media, timeline, verification)
Identity/RBAC                  |===============| (orgs, projects, roles, service ids, agents)
Auth/Network/TLS                         |=========| (login, TLS, pairing, tokens, mobile shell)
Audit/diagnostics                  |============| (audit.db, logs, readiness, diagnostics, reporting outbox)
Operations layer                       |==========================| (M12 Phases 1-7)
UI                        |=========================| (shell, pages, builder, mobile connect, reporting/operations)
MCP                                       |=========| (stdio, HTTP OAuth, delegation)
Reporting                                      |==================| (definitions, jobs, XLSX/DOCX/PDF, UI)
Packaging/release                              |=======================| (installers, browser payload, smoke, rollback, signing hooks)
QA/security/docs                                          |=========================| (review, hardening, evidence, docs)
Release/stabilize                                             |=========| (RC, fixes)
Milestones:      M0    M1         M2         M3         M4         M5         M6
```

| Milestone | Target month | Exit criteria | Key dependencies |
| --- | --- | --- | --- |
| **M0: Foundations** | 0–1 | Repository layout, dependency direction, contracts skeleton, CI checks, architecture decisions, mock runtime. | None. |
| **M1: First vertical path** | 3 | A validated text package starts a run through host and Python step contract, records a step result and survives restart. | Contracts, run store, basic Python step runtime. |
| **M2: Authoring and control** | 5 | Builder drafts, validation, publish/versioning and organization scoping; durable approvals and artifact review. | Workflow model, run store, identity. |
| **M3: Operations and media** | 8 | Milestone 12 operations kernel/work items/rules/time/resources begin; real image/speech/music adapters and timeline render; fake effect/video only. | Contracts, run engine, identity/RBAC, UI. |
| **M4: Network and integrations** | 11 | Network TLS/login/pairing, MCP OAuth, audit remote listener/split keys, operations integrations/outbox and UI. | Auth, RBAC, audit, operations, Python runtime. |
| **M5: Reporting and release hardening** | 15–19 | Reporting definitions/jobs/renderers and UI; package/browser payload; real-package upgrade/rollback, backup/restore, signing smoke and evidence. | Run artifacts, operations data providers, UI, packaging, CI. |
| **M6: Stabilization and external acceptance** | 20–22 | Regression fixes, security review, clean-environment walkthrough, external sign-off items where inputs exist. | All subsystems; external credentials/devices/legal/security inputs. |

### 5.2 Parallelization limits and commonly underestimated work

- **Cross-layer contracts and drift gates:** each API or schema change needs
  C#, Python, TypeScript, OpenAPI and generated-client alignment. CI drift gates
  make this safer but add coordination.
- **Reporting renderer and browser packaging work:** deterministic OOXML/PDF
  normalization, PDF child-process isolation, Chromium binary/licence checksums
  and packaged self-tests are easy to underestimate.
- **Worker durability and audit consistency:** leases, row versions,
  idempotency, hidden pending artifacts, replayable outbox events and
  cross-store lifecycle require dedicated failure-path tests.
- **Security boundaries:** RBAC and scopes across host, operations, reporting,
  MCP and Python runtime need review; audit coverage and redaction do not come
  from feature work alone.
- **Verification and transfer material:** 18 CI checks, browser E2E,
  accessibility, load/failure tests, backup/restore, upgrade/rollback, signing
  smoke, docs and reports represent real effort in the estimate.
- **External inputs do not compress into coding time:** penetration test,
  legal review, production signing credentials, provider accounts, physical
  devices and clean-environment walkthrough add calendar lead time outside the
  engineering estimate.

## 6. Engineering quality and process assessment

### 6.1 CI gates and automated verification

The workflow in `.github/workflows/ci.yml` runs on pull requests and on `main`.
`Python tests`, `OpenAPI drift` and `C# client` are the required checks. The
other fifteen checks are treated as regressions when red. On the source-bearing
baseline `6fa9f4f` and the documentation PR tree `a45f9b4`, all eighteen checks
completed successfully.

| # | CI check | What it verifies | Observed evidence on `6fa9f4f` |
| ---: | --- | --- | --- |
| 1 | **Python tests** | Pinned Python environment, `pip check`, full pytest suite with coverage and ffmpeg on Ubuntu. | 1,539 passed, 8 skipped; coverage gate passed. |
| 2 | **Python tests (Windows)** | Same suite on Windows with ffmpeg for OS-specific launcher, path and assembly tests. | 1,536 passed, 11 skipped. |
| 3 | **Ruff** | Lint over `src`, `tests` and `scripts`, plus `scripts/check_docs_links.py`. | Passed. |
| 4 | **Dependency audit** | High/critical advisory scan for .NET, Python lock files and npm packages. | Passed. |
| 5 | **OpenAPI drift** | Re-export the app API schema and fail on a diff. | Passed (includes reporting paths). |
| 6 | **C# client** | Regenerate Kiota client and compare; build solution; run four offline .NET suites with coverage. | 960 StoryForge + 69 client + 6 stub + 7 contract = 1,042 passed; coverage gate passed. |
| 7 | **UI** | Regenerate TypeScript types and compare; run Vitest with coverage; build app and connect shell. | 520 tests in 78 files passed; build and coverage gate passed. |
| 8 | **Browser E2E** | Playwright browser journeys against the real host and deterministic mock runtime, including accessibility and reporting journeys. | 21 tests passed, including 12 automated accessibility tests and the reporting UI journey. |
| 9 | **Package build** | Build sdist and wheel; install into clean environment; `pip check`; import package; load shipped catalog. | Passed. |
| 10 | **Package smoke (ubuntu-latest)** | Build UI, install runtime/MCP set, build/unpack package with bundled browser payload, start host, run offline MCP acceptance and packaged PDF self-test. | Passed. |
| 11 | **Package smoke (windows-latest)** | Same packaged start-up and PDF self-test on Windows. | Passed. |
| 12 | **Full backup acceptance (ubuntu-latest)** | Encrypted full-instance backup, clean-instance restore and retention drill, including reporting data. | Passed. |
| 13 | **Full backup acceptance (windows-latest)** | Same backup/restore drill on Windows. | Passed. |
| 14 | **Upgrade rollback (ubuntu-latest)** | Install/upgrade two real packages, inject failed upgrade, roll back and verify seeded data. | Passed. |
| 15 | **Upgrade rollback (windows-latest)** | Same real-package upgrade/failure/rollback flow on Windows. | Passed. |
| 16 | **Release signing smoke (ubuntu-latest)** | Ephemeral ECDSA signing, detached signature/metadata verification, tamper rejection and unsigned marker. | Passed. |
| 17 | **Release signing smoke (windows-latest)** | Same smoke flow plus Authenticode signer/certificate checks with ephemeral test certificate. | Passed. |
| 18 | **SBOM and licence inventory** | Generate software bill of materials and third-party licence evidence from locked dependencies, including reporting libraries and Playwright package. | Passed. |

Additional process assets exist outside the eighteen pull-request checks:

- **Nightly maintainability review** updates one rolling report issue (#641).
  The 25 December snapshot cited in revision 4 records **5 active findings**
  and **24 baselined findings**; that count came from a rolling snapshot and is
  not reproducible on `e8bf555` (dry run: 2 active, 24 baselined). On `f8c78d8`
  the dry run yields 14 active and 24 baselined findings after the calendar
  merges. Findings do not fail the build, but script or report errors do; see
  the evaluation remediation report for the full reconciliation.
- **Weekly review cycle** opens and checks review tracking issues.
- **Pinned dependency sets:** hashed requirements for runtime, MCP, CI and audit;
  deterministic NuGet lock files; npm lock file and an override for a patched
  transitive package; locked ClosedXML/Open XML reporting dependencies.
- **Independent review rule:** `AGENTS.md` requires an independent
  `freebuff-auditor` review of every diff before commit, push or merge, plus
  branch-from-main, pull request, required checks and squash merge. This is an
  operating rule, not a GitHub gate.
- **Documentation, coverage and supply-chain verification:** OpenAPI drift and
  generated TypeScript/C# client drift checks verify API contracts.
  `scripts/check_integration_docs.py` and `scripts/check_docs_links.py` run in
  Python tests/Ruff, and `scripts/check_shipped_catalog.py` runs in Package
  build. The published coverage baseline recorded on 23 December 2026 is Python
  88.02%, .NET 84.79% and UI 82.86% with a 2.0-point tolerance; the baseline file
  has not been refreshed after the reporting additions, but CI coverage gates
  passed on `6fa9f4f`. CI generates SBOM and third-party licence evidence.
- **Reporting evidence:** separate reports record renderer adapters,
  deterministic normalization, PDF comparison/verification, audit durability
  and the POC acceptance matrix with measurements.
- **Maintainability:** the 2026-12-22 nightly snapshot had 27 active findings;
  all 27 are resolved (#990) with no new baseline entries. Rolling active
  findings remain for weekly triage; current counts are 14 active and 24
  baselined on `f8c78d8` (see evaluation remediation report).

### 6.2 Limits of current verification

- **Main push caveat:** the automatic CI run on the documentation-only merge
  `e8bf555` showed one failing UI test in `RulesFailuresPage.test.tsx:309` (the
  test could not find `v2` after waiting); the Windows upgrade/rollback check
  completed successfully, leaving 17 of 18 checks green. The same source tree
  passed all checks on `6fa9f4f` and the PR tree `a45f9b4`. A passing PR run
  does not erase the need to clear or rerun the main push failure before
  treating `main` as 18/18 green.
- The Python skip count varies by OS (8 skipped Ubuntu, 11 Windows). Mock/fake
  engines mean not all runtime behavior is exercised; live model, image, speech
  and music providers are not in automated suites, and no live acceptance run
  is recorded.
- Browser E2E covers 21 tests including 12 accessibility tests and the
  reporting journey, but it is not exhaustive cross-browser verification. The
  manual accessibility follow-up was recorded on 2026-12-24; some local-mode
  controls and provider/connection error states were not manually exercised.
- Physical Android and iOS device verification is not automated and is not
  recorded.
- Coverage reporting is gated with the 23 December baseline values above; it
  measures line coverage only, not every path or live provider behavior, and the
  baseline file was not refreshed after reporting.
- Some design documents describe target behavior; the presence of a design is
  not verification. Reporting performance evidence comes from one Windows
  workstation; Linux PDF verification and package smoke run in CI, but
  cross-platform pixel parity is not claimed.
- Audit coverage and consistency guarantees are expanded and documented, but
  optional remote audit runs in the host process, delegated metadata is
  advisory, and dependency audit snapshots change when upstream advisories are
  disclosed.
- No independent penetration test, production signing certificate/trusted
  metadata, or full fresh-machine clean-environment/handover walkthrough is
  recorded. Those items are in the external-dependency backlog.

### 6.3 Maintainability and technical debt signals

- **Repository history is compressed and AI-assisted:** 566 commits over 21
  calendar days, including 32 commits after revision 3. This history shows fast
  assisted development, not a human team baseline; it also raises provenance and
  review diligence.
- **Large modules were split:** `StoryForge.App` still has 254 production files
  and 73,968 C# lines; `StoryForge.Operations` has 89 files and 33,973 lines;
  `StoryForge.Reporting` has 53 files and 12,532 lines. Splitting meets nightly
  size thresholds but increases file count and import overhead.
- **The reporting subsystem adds meaningful surface:** 31 API path keys, three
  permissions, migration 4, 18 test files and 4,649 UI production lines. Its
  worker, snapshot, artifact/document and audit-outbox lifecycle is the main
  new maintenance responsibility.
- **Dependency and platform risk:** Playwright/Chromium is a large bundled
  browser payload with licence and checksum obligations; ClosedXML/Open XML add
  document-format dependencies. Lock files and SBOM/licence gates help but do
  not remove upgrade work.
- **Some operational and acceptance functions remain CLI/API-only or manual:**
  verified update check CLI, CLI restore with a read-only backup panel in
  Settings, release-owner signing configuration, and manual reporting snapshot
  cleanup.
- **Document volume is high:** 87 docs and 28 design documents. Keeping design
  status accurate is maintenance work; some documents describe historical
  target names and gaps.
- **Ownership and continuity are concentrated in a single owner.** Bus factor
  is a major risk for maintenance and valuation.
- **External API and model behavior can change outside the repository.** Lock
  files protect packages, not external provider contracts, browser fonts or
  model outputs.

### 6.4 Cost to establish an equivalent engineering process

| Process element | Estimated one-time effort | Ongoing effort | Embodied in repo? | Must be recreated or supplied? |
| --- | --- | --- | --- | --- |
| CI workflows and 18 gates | 2.0–3.0 PM | 15%–20% of one release engineer | Workflow file, scripts and checks are committed. | Repository rulesets, secrets, runner accounts, dependency databases, branch protection. |
| Automated test architecture (independent harness, mocks, smoke) | 5.0–7.0 PM | 20%–30% of engineering capacity | Test suites, mocks, fake engines, browser E2E, load/failure tests, coverage baselines, reporting POC tests and lock files are present. | Live-provider accounts, device lab, external test data, ongoing maintenance. |
| Security and dependency review | 2.5–3.5 PM | Continuous; external audit periodic | Audit service, RBAC/rate-limit tests, remote audit/split-key tests, PDF isolation tests, dependency scripts, security overview and provenance register are present. | External pen test, certifications, security staffing, incident response process. |
| Build, packaging and release gates | 2.0–2.5 PM | 10%–15% of release capacity | Package/install/upgrade/rollback scripts, browser payload evidence, backup/restore and signing smoke tests are present. | Production signing certificates, trusted publisher/timestamp accounts, artifact storage, update service. |
| Documentation and design records | 2.5–3.5 PM | 5%–10% of engineering capacity | 87 docs, 28 designs, role guides, reporting reports, compatibility/support/handover material, README and component guides. | Review cadence, publishing, support knowledge base, user-facing training. |
| Independent review and branch discipline | Included in coordination | 10%–20% of engineering capacity | `AGENTS.md` defines the rule; recent history shows PR and fix discipline. | Reviewers, time, escalation path, management support. |
| **Indicative total** | **~14–20 PM initial ($280K–$405K realistic)** | **~0.8–1.5 FTE for a 6-person team** | Much of the technical machinery is reusable by a buyer. | Governance, external services and people are not in the repository. |

In the replacement estimate, these costs are already included in the 27.0 PM
shared assurance overhead (about $540,000). An organization buying the asset
would not need to rebuild the test suites and CI scripts, but it would still
need to recreate repository settings, external accounts, security operations
and review staffing.

## 7. Software asset valuation

### 7.1 Replacement cost is not asset value

Replacement cost answers: "What would it cost to build this again?" Asset value
answers: "What would a willing buyer pay for it today?" A buyer can choose not
to buy, build a smaller alternative, license a competitor, hire a team or wait.
A pre-revenue codebase also carries execution risk: it has not proved demand,
retention, support cost or a repeatable sales path.

Three standard approaches frame the answer:

- **Cost approach:** replacement or reproduction cost, adjusted for obsolescence
  and remaining usefulness. WIPO describes this as most useful for very early
  assets with limited commercial proof, but weak for predicting future revenue
  (S11). UK guidance warns that cost alone does not measure market value (S14).
- **Market approach:** compare with prices paid for similar assets. Because
  StoryForge has no revenue, SaaS revenue multiples do not apply today. Very
  small pre-revenue software sales exist, but they usually price near cleanup
  and transfer value, often under $25,000 on broker marketplaces (S16), and one
  2026 compilation reports closed pre-revenue sales clustering from about $500
  to $4,500 (S17). These are directional signals of low negotiating power, not
  direct comparables for a 227,000-line multi-stack platform.
- **Income approach:** discounted cash flow or relief-from-royalty. With no
  customers, pricing or validated willingness to pay, any revenue forecast would
  be speculation. WIPO notes the income method is most common for IP valuation
  but requires credible future economic benefit (S15). It is not a reliable
  primary method for this baseline.

### 7.2 Valuation bridge and range

```text
Realistic replacement cost (loaded labor)                 $2.74M
  less buyer alternative-build option / obsolescence     (20%–40%)
  less missing market proof, brand and verification gaps  (20%–50%)
  plus strategic fit of architecture, security and tests  (0%–25%)
                                                        ----------
Asset-only orderly sale range                              $0.50M–$1.60M
Conditional team-inclusive or strategic-buyer upside       up to ~$2.2M+
```

The bridge is illustrative; discount ranges are not a strict formula, and the
ranges overlap because discount factors depend on the buyer. The defensible
base range is **$0.5M–$1.6M**, with a central estimate of about **$0.9M–$1.0M**
(about 33%–36% of realistic replacement cost). The full base range is about
18%–58% of replacement cost. The upper end requires a buyer that values the
workflow/agent/audit/operations/reporting stack and can reuse most of it. A
strategic buyer that also retains the founding engineer or team could justify
**$1.6M–$2.2M or more** if the roadmap fits its product; that is a conditional
negotiation outcome, not a market-supported base value.

**Why not value it near replacement cost?**

1. A buyer can reproduce a narrower product for less than the full baseline by
   dropping archived story packages, media adapters, reporting formats and
   unused enterprise controls.
2. The asset has no customer contracts, recurring revenue, cleared trademark or
   support record; formal clearance and owner/legal confirmations remain in the
   external-dependency backlog.
3. Parts of the system remain unverified in production: live provider/media
   acceptance, physical mobile devices, production code signing/update
   metadata, independent penetration testing and full clean-environment/
   handover walkthrough.
4. Key-person and maintenance concentration increase transfer risk; recent main
   push CI failure is a reminder that maintenance is not free.
5. AI-assisted development lowers the cost of generating code. Code volume
   alone is a weaker moat; process, domain fit, distribution and customers
   matter more.

### 7.3 Asset value drivers and detractors

| Asset area | Strength | Effect on value |
| --- | --- | --- |
| Source code and architecture | Clear boundaries, three-language stack, modular core, strong contracts, isolated reporting module and PDF worker. | Positive for technical diligence; limited by single-host scope and large host project. |
| Declarative workflow system | Portable YAML packages, typed models, 18 step types, snapshots, validation, builder and versioning. | Reusable core asset; more valuable to a workflow/AI product buyer than to a generic acquirer. |
| Document and Reporting Services | Versioned definitions/templates, durable jobs, XLSX/DOCX/PDF renderers, deterministic normalization, lineage, redacted data providers, reporting permissions/audit, organization/project documents, UI and POC evidence. | Adds a concrete output layer and buyer-facing deliverable capability; value limited by no scheduler/delivery, first-slice formats, single-host scope and no customer proof. |
| Business operations layer | Separate `operations.db`, 14 migrations, operations/work items/commitments, rules/triggers, calendars/risk, resources/reservations, integrations/outbox, saved views/reports/exports, full UI and generic MCP tools. | Meaningful expansion for workflow/operations buyers; value limited by reference-only adapters, single-host scope and no customer proof. |
| Organizations, identity, agents and audit | RBAC, scopes, service identities, organization agents, human approvals, hash-chained audit, vault, reporting permissions, MCP OAuth. | Strong differentiator for regulated or privacy-sensitive buyers; partly beyond minimum local product needs. |
| Integration capabilities | 21 inference/media definitions, deterministic fakes, provider catalog/vault and verification gating; operations connections/inbound adapters/outbox; platform calendar feeds and optional Google Calendar sync after the post-snapshot update. | Useful for reference integrations and private workflows; still narrow compared with business platforms. The consolidated connector gap is in §2.3 (no CRM/ERP/payment/email/database connectors). |
| Security and release hardening | Rate limits, expanded audit coverage, optional remote audit with split runtime keys, trust-boundary/security overview, disclosure policy, encrypted full-instance backup/restore, real-package upgrade/rollback, signing hooks/update-check CLI, SBOM/licence and coverage evidence, PDF browser evidence. | Raises buyer confidence and reduces operational gaps; production signing, independent pentest and live acceptances are still missing. |
| Automated testing and CI | 3,101 primary tests plus 21 browser E2E, 18 CI checks, coverage baselines, lock files, drift checks, package smoke with PDF self-test, backup/upgrade/signing acceptance, reporting POC. | Lowers integration risk and cost to maintain; adds transferable value. |
| Documentation and design assets | 87 docs, 28 designs, architecture decisions, role guides, reporting evidence, compatibility policy, support/handover drafts, provenance register. | Valuable transfer material and evidence of process; also a maintenance burden and not a substitute for external acceptance. |

### 7.4 Diligence risks that can reduce value

- **No revenue or customer evidence:** the central value detractor. Reporting and operations breadth do not prove willingness to pay.
- **External acceptance gaps:** no live provider/media run, independent penetration test, production signing/trusted update metadata, physical device matrix, full clean-machine walkthrough, second-reviewer handover or owner/legal clearance. Buyers will discount or require escrow/holdback.
- **Provenance and licence diligence:** AI-assisted history, contributor/contractor IP records, native pinning origin and provider/runtime terms need confirmation; current documents are not legal clearance.
- **Single-owner concentration and key-person risk:** ownership map names one repository owner; bus factor affects maintenance and transfer.
- **Self-hosted single-host architecture:** no cloud multi-tenancy, horizontal scale, enterprise SSO, compliance certifications or support organization; buyers wanting SaaS economics must fund a separate program.
- **Main push CI caveat and maintenance backlog:** recent main push UI failure must be resolved; rolling #641 still records active findings and docs/design volume is high.
- **External dependency drift:** provider APIs, models, browser/font stacks and package advisories change outside repository control.

## 8. Commercial platform valuation

### 8.1 Market context

The external market evidence is unchanged from revision 3 (sources S18–S55,
retrieved 21–22 December 2026). Workflow automation, integration platform as a
service, low-code development and enterprise agentic AI are large markets with
many funded vendors and open-source alternatives. StoryForge does not have a
unique category; it competes for attention against broad automation suites,
integration platforms, work-management tools, AI orchestration frameworks and
self-hosted workflow engines. No market movement between 23 and 25 December
2026 was assessed for this revision.

### 8.2 Competitive landscape

The market includes horizontal workflow and integration suites (Microsoft Power
Automate, ServiceNow, Salesforce, UiPath, Zapier, Make, Workato, n8n, Retool,
Camunda), work-management and operations tools (monday.com, Asana), AI
orchestration frameworks (LangChain/LangGraph and hosted agent platforms), and
CI/CD or self-hosted workflow tools. Reporting adds competition with general BI,
reporting and document-generation suites, which usually have stronger data
connectors, scheduling, sharing and enterprise governance. StoryForge is much
smaller and unproven commercially; its differentiation is architectural, not
market share.

### 8.3 Positioning and differentiation

StoryForge is best positioned as a **private, auditable, local-first workflow
and document operations platform** for teams that need deterministic packages,
human approval gates, traceable artifacts, organization-scoped agents, scoped
authorization, hash-chained audit, self-hosted deployment and reusable,
versioned XLSX/DOCX/PDF generation. The reporting capability strengthens the
wedge: a team can run an approved workflow, retain lineage, generate a branded
versioned document and audit who requested and downloaded it without sending
data or credentials to a cloud service.

That wedge matters most to privacy-sensitive, regulated or IP-sensitive teams
and to consultancies or internal operations groups with repeatable document
workflows. It is weaker for buyers that need broad SaaS connectors, a polished
cloud collaboration experience, a mature marketplace, SSO, compliance
certificates, 24/7 support or high-scale multi-tenant deployment.

### 8.4 Customer segments

| Segment | Fit | Main requirement or barrier |
| --- | --- | --- |
| Privacy-sensitive professional teams (legal, consulting, healthcare-adjacent operations, finance-adjacent operations) | Good conceptual fit for local/private deployment, approvals, audit and report generation. | Needs trust evidence, security review, support and industry-specific acceptance; StoryForge is not certified for regulated regimes. |
| Agencies and consultancies producing repeatable client documents | Good fit for typed packages, review/QA, branding and XLSX/DOCX/PDF deliverables. | Needs reference customers, templates, onboarding and simple packaging/pricing. |
| Internal operations and content teams | Fit for workflows plus operations tracking and reporting. | Competes with spreadsheets, work-management tools and BI suites; switching cost is high. |
| AI engineering teams needing auditable orchestration | Fit for deterministic packages, provider neutrality, vault, approval gates and MCP. | Competes with frameworks and existing platform tooling; needs live provider proof and developer ecosystem. |
| Regulated enterprises | Low near-term fit without SSO, compliance certifications, support organization and incident-response evidence. | Requires a separate enterprise/compliance program and external audit budget. |

### 8.5 Pricing and deployment models

No pricing has been validated. Plausible commercial packaging would be a
self-hosted annual licence plus support, possibly with a per-organization or
per-seat component; there is no billing, metering or licence-enforcement code
in the platform today. The platform is local-first and single-host, so a
self-hosted team licence fits the architecture better than usage-based cloud
billing. Any pricing assumption in the scenarios is illustrative and not a
forecast.

### 8.6 Deployment models and enterprise requirements

| Requirement | Current position | Commercial effect |
| --- | --- | --- |
| Self-hosted private deployment on a trusted LAN | Supported and documented: Local/Network modes, TLS, pairing, deployment guide, preflight, backup/restore, upgrade/rollback. | Strong fit for private deployments; full clean-machine walkthrough still pending. |
| Cloud SaaS multi-tenancy | Not built: one host owns one data directory and local organizations; no cloud sync, horizontal scale or tenant isolation. | Blocks SaaS business model without a separate engineering program. |
| Enterprise identity (SSO/SAML/OIDC/SCIM) | Not built for the application; MCP OAuth and local users/roles exist. | Blocks many enterprise buyers and raises security-review friction. |
| High availability, failover and scale | Single host and one run at a time; no HA/failover; reliability tests cover single-host load and recovery. | Enterprises expect HA, recovery targets/SLA and scale testing. |
| Backup and disaster recovery | Encrypted full-instance backup/restore with schedule/retention, Settings status/diagnostics and CI clean-instance drills on two OS, including reporting data; partial host and project backups remain narrower. | Needs documented RPO/RTO, off-host/offline storage, clean-machine restore validation and support ownership. |
| Compliance certifications | None verified: no SOC 2, ISO 27001, HIPAA or similar report; security overview explicitly disclaims compliance. | Blocks many regulated buyers; requires sustained audit effort and cost. |
| Rate limiting and abuse controls | General `/api` limiter plus persistent login/pairing limits, MCP/inbound limits and upload/report bounds; general buckets are in-memory per host process. | Hosted or internet-facing deployment would still need distributed quotas, WAF/DDoS protection and hardening. |
| Support, SLA and release cadence | Signing hooks, CI signing smoke, manual verified update-check CLI and CI upgrade/rollback exist; production certificate/trusted publisher/timestamp, Settings/diagnostics update card, auto-update and paid support/SLA are absent. | Required for paid team/enterprise contracts; support ownership is still a draft. |
| Billing, metering and licensing | Absent. | Needed for commercial packaging and usage-based pricing. |
| Document reporting and delivery | Definitions/templates, XLSX/DOCX/PDF, durable jobs, lineage, audit and UI exist; no scheduler, workflow trigger or external delivery. | Useful on-demand reporting asset; limited against suites with scheduled distribution and broad connectors. |

### 8.7 Adoption barriers, advantages and commercial conclusion

**Barriers to adoption:** missing connectors and marketplace; installed-base
advantage of large vendors; local-first deployment is less convenient for
buyers expecting a browser SaaS link; production signing/trusted publisher and
update UX gaps; some manual/local-mode accessibility and error-state limits;
handover/ownership and legal confirmations still pending; lack of SSO,
compliance certifications and support organization; small team and vendor-risk
concerns; unproven live provider/media output quality and physical mobile
behavior; reporting lacks scheduling/delivery and broad format coverage;
switching cost from incumbent tools.

**Potential advantages:** deterministic and auditable AI workflows, strong
security isolation and audit, local/private deployment, human approval gates,
org-level agents without an uncontrolled autonomous loop, MCP integration,
strong automated verification including browser E2E and durable backup/recovery,
reusable workflow builder, and now versioned multi-format reporting with
lineage and audit. These advantages matter most to buyers sensitive to data
location, reproducibility or review evidence.

**Current commercial value:** without customers, revenue or a validated pricing
model, enterprise value as an operating business is effectively **$0** in a
market-based sense. The platform has option value if the owner funds a focused
product launch. The largest value creation levers, in order, are: (1) formal
brand clearance and a sharp initial buyer segment, (2) 5–10 reference customers
with repeatable pricing, (3) live provider/media acceptance, production signing
and an independent security assessment, and (4) enterprise controls such as
SSO, support and compliance evidence. Reporting strengthens the product wedge
but does not replace customer proof.

## 9. Commercial scenarios

The three scenarios are deliberately different kinds of value. Scenario A is a
technology asset sale today. Scenario B assumes a small, early commercial
product. Scenario C assumes a mature platform with recurring revenue. Only the
first is close to the current state; B and C are projections.

### 9.1 Scenario summary

| Item | A: Technology asset | B: Early commercial product | C: Established commercial platform |
| --- | --- | --- | --- |
| Valuation range | **$0.5M–$1.6M** (central $0.9M–$1.0M) | **$0.6M–$1.8M** (central about $1.0M) | **$18M–$55M** (central $25M–$40M) |
| Evidence level | Cost/market evidence, buyer-dependent | Mostly speculative operating assumptions with market multiples | Highly speculative; depends on scale, retention and capital |
| Revenue assumption | $0 | **$0.16M–$0.45M ARR** | **$5M–$10M ARR** |
| Customer assumption | None | 20–30 paying customers, ACV $8K–$15K | 100–250+ customers or mixed enterprise base |
| Required maturity | Current repository plus clean diligence, legal/brand clearance and production signing | Production-hardened, production-signed, supported, licensed product with references | Repeatable sales, enterprise readiness, compliance, support and ecosystem |
| Main risks | No market proof, alternative build, key person, IP diligence | Churn, support load, long sales cycles, competition, capital shortage | Incumbents, open-source alternatives, AI disruption, security incident, multiple compression |

### 9.2 Scenario A: Technology asset

**What is sold:** source code, architecture, tests, documentation, workflow
packages, integration catalog, operations and reporting modules and design
assets. The buyer may or may not hire the owner or team. No customer contracts,
revenue or brand goodwill are included.

| Item | Assessment |
| --- | --- |
| Estimated valuation range | **$0.5M–$1.6M**; central **$0.9M–$1.0M** for an asset-only orderly sale. Strategic team-inclusive case could reach **$1.6M–$2.2M+** if a specific buyer values the roadmap and retains key expertise. |
| Basis | Risk-adjusted cost approach and small pre-revenue market evidence. No revenue multiple applies. See §7. |
| Likely buyer profiles | (1) Workflow/AI orchestration vendor adding deterministic local execution, audit and human-approval features; (2) media/AI content tooling vendor adding review, QA and lineage; (3) systems integrator or consultancy wanting a private deployment platform; (4) enterprise IT/private-cloud vendor needing auditable AI workflow and document generation; (5) acqui-hire that values the engineering process and team. |
| Required product maturity | Current codebase after owner/legal licence and provenance confirmations, passing tests, dependency audit/SBOM, production-signed release or clear signing plan, demo scripts, architecture overview, known-limitations list and shortlist of integration gaps. |
| Customer adoption assumptions | None. |
| Revenue assumptions | None. |
| Operating cost considerations | Low maintenance if the owner retains it; buyer absorbs integration and support costs. Maintenance is not free: dependencies, provider APIs, browser/font payloads and security patches continue. |
| Major risks | Buyer can build a narrower alternative; no revenue proof; key-person dependence; code provenance/licence diligence; hidden verification gaps (live provider/media, physical mobile, some manual accessibility states, independent penetration test, production signing/update UX); brand clearance/legal confirmations; technology obsolescence. |
| Milestones to reach the scenario | (1) Complete legal/provenance/owner confirmations and formal brand-clearance review; (2) reproducible build and production-signed demo package (or verified signing credentials); (3) a clear capability and gap memo; (4) target buyer shortlist and outreach; (5) technical due diligence and negotiated asset purchase or team-inclusive deal. |

### 9.3 Scenario B: Early commercial product

**Assumptions (explicit and speculative):** StoryForge launches a supported,
signed self-hosted team/enterprise edition 18–24 months after this baseline. It
sells to a focused niche such as private AI content operations, audit-heavy
workflow teams or document-heavy professional services. Pricing is an annual
licence plus support, not usage-based cloud billing.

| Item | Assumption |
| --- | --- |
| Valuation range | **$0.6M–$1.8M**, central about **$1.0M** |
| Customer assumptions | 20–30 paying customers after 12–18 months of selling; small team and mid-market mix; 3–5 referenceable customers. |
| Pricing and revenue | ACV **$8,000–$15,000**; at 20–30 customers, ARR is **$0.16M–$0.45M**; gross margin about 75%–80% before allocating all engineering. |
| Operating costs | 3–5 FTE for engineering, support and sales/GTM at about **$180K–$220K fully loaded per FTE**: roughly **$0.54M–$1.10M per year** for payroll and overhead, plus modest tools, travel and marketing. Likely cash-negative while building; owner may subsidize or take lower cash compensation. |
| Valuation method | Small private SaaS evidence: EV/revenue for deals under $5M has a median near **2.6x** (pooled multi-year, small sample; quartiles 1.7x–5.8x, S45). FE International describes 2026 private SaaS broadly at 2x–7x ARR and sub-$5M businesses usually priced on SDE/profit, with **2.5x–4x SDE** under $1M ARR (S47). Acquire.com reports a median profit multiple near **3.9x** and typical guidance of 1x–3x revenue for small businesses (S48). |
| Valuation arithmetic | $0.16M–$0.45M revenue × 1.7x–2.6x ≈ **$0.27M–$1.17M**. If the business reaches positive owner earnings of $100K–$200K, a 2.5x–4x SDE range gives **$0.25M–$0.80M**. The planning range **$0.6M–$1.8M** rounds and blends these methods and the larger implemented IP base; the upper half reflects an asset-only base of about $0.5M–$1.6M before customer proof, so it requires validated revenue and retention. Stronger growth could support 3x+ revenue, but that is not the base case. |
| Required product maturity | Production-signed installers and verified update flow; support process; licence and billing; independent penetration test; reliable live provider/media validation; onboarding docs/templates; at least one enterprise control set (SSO or audit export); brand clearance and website. |
| Main risks | Long sales cycle, support burden, churn, competition from incumbents and open-source, capital shortage, key-person loss, security incident, product scope that is too broad for a small team. |
| Milestones to B | Production signing/update UX, external security and live-provider evidence, clean-environment/handover readiness, legal/brand clearance, initial reference customers with repeatable pricing, support process, release cadence and focused GTM. |

### 9.4 Scenario C: Established commercial platform

**Assumptions (highly speculative, not a forecast):** 3–5 years after launch,
StoryForge has a repeatable enterprise/team customer base, 100–250+ customers
or a mixed enterprise base, $5M–$10M ARR with strong retention, a support and
compliance organization, enterprise identity connectors, cloud/private-cloud
options and broad integrations. It may add more workflow, operations and
reporting capabilities, marketplace/partner content and professional services.

| Item | Assessment |
| --- | --- |
| Valuation range | **$18M–$55M**, central **$25M–$40M**; speculative |
| Basis | Revenue multiples and comparable operating metrics from public and private SaaS evidence; depends on scale, growth, retention, margins and market conditions. |
| Main risks | Incumbent competition, price pressure, open-source alternatives, AI platform disruption, security incident, compliance cost, multiple compression, execution and capital risk. |
| Milestones to C | Enterprise readiness, compliance certifications, support/SLA, repeatable sales and marketing, strong retention, ecosystem/connectors, mature security and legal operations. |

The weighted current expected value is far below the headline Scenario C range.
It comes from customers, revenue, retention, brand, sales execution and trust.
A buyer will not pay full replacement cost for a pre-revenue asset, and
Scenario C is impossible without substantial capital, hiring and market
validation.

## 10. Remaining development, 1.0 readiness and external dependencies

### 10.1 Readiness against intended 1.0 areas

This assessment uses the target v1 architecture in `docs/design/architecture.md`
as the reference for intended 1.0 scope. Its phase table records Phases 0, 2, 3
and 4 done, and Phases 1, 5, 6 and 8 partial; target Phase 7 (full episode
production) remains out of scope per the archived story-package decision.
Document reporting is an implemented first slice with acceptance evidence.

| 1.0 area | Current status at revision 4 |
| --- | --- |
| Complete workflow builder | **Strong, external acceptance gaps:** templates, drafts, all sections, validation, test runs, publish, versions, import/export, org scoping, authoring guide, usability fixes, UI tests and browser E2E. Remaining external items: live provider/media acceptance and full clean-environment walkthrough. |
| Organizations | **Mostly complete:** organizations, members, invitations, roles, ownership transfer, active-org isolation, agents UI, service-identity management UI, onboarding/lifecycle/recovery UX. Remaining external: clean-environment walkthrough and handover ownership/confirmations. |
| Declarative workflow execution | **Complete for validated paths:** run durability, leases, approvals, retries, batches, artifacts, review/QA; reliability load/failure/restart tests; expanded audit coverage and remote audit with split keys; general API rate limiting; provider verification hardening. Remaining external: live provider/media acceptance. |
| General-purpose workflows | **Engine is generic; content is broader:** 18 step types, five default packages, authoring guide and examples; archived story packages excluded. Remaining external: live provider/media acceptance. |
| Document and reporting services | **First slice implemented and verified:** definitions/templates, data providers, durable jobs, XLSX/DOCX/PDF, lineage, permissions, audit outbox, UI, packaged PDF self-test, POC acceptance matrix with measurements. Limits: no scheduler/delivery, first-slice formats, manual cleanup, 768 MB PDF cap, cross-platform pixel parity not claimed. |
| Security and authorization | **Strong foundation:** RBAC, scopes, agents, TLS, pairing, audit, vault, rate limits, remote audit/key split, reporting permissions/isolation, trust-boundary docs, security overview, disclosure policy; dependency audits pass. Remaining external: independent penetration test and production signing. |
| Operational reliability | **Stronger core:** restart recovery, leases, package smoke, encrypted full-instance backup/restore with schedule/retention, real-package upgrade/rollback CI, load/failure report, signing hooks and verified update-check CLI, reporting backup/restore. Remaining external: production signing/trusted metadata, physical mobile verification, clean-environment walkthrough. |
| Documentation and UI quality | **Strong volume and evidence:** 87 docs, 28 designs, role guides, compat/changelog/handover/support drafts, brand decision, provenance register, reporting evidence; UI tests, 21 browser E2E including 12 accessibility tests; manual local accessibility follow-up recorded; maintainability snapshot resolved, rolling #641 active 5. Remaining external: clean-environment/handover/legal; a main push UI test caveat is open at observation time. |
| Business operations (M12) | **Complete through Phase 7:** operations kernel, work items, commitments, rules/triggers, calendars/risk, resources/reservations, integrations, saved views/reports/exports, operations UI, 12 permissions, generic MCP tools, browser E2E and hardening proofs. Production connectors, live vendor acceptance, cloud/multi-tenancy and optional post-M12 hardening remain out of core. |

### 10.2 External-dependent backlog: closed issues are relocation, not completion

On 25 December 2026 the ten external-dependent backlog items were closed and
recorded in [docs/backlog/README.md](../backlog/README.md): #971, #975, #979,
#980, #985, #986, #997 and program trackers #961, #962, #963. The closure means
the items are tracked in the register instead of open GitHub issues. It does
not mean the external acceptance is complete. The rolling maintainability issue
#641 remains open in the tracker.

| Item | External input still needed | Internal engineering envelope (PM) |
| --- | --- | ---: |
| #971 Independent penetration test and remediation | Independent tester and testing budget; report, triage, fixes and retest. | 1.5–2.5 (remediation; external fee excluded) |
| #975 Live provider and media acceptance | Real provider credentials, hosted accounts, local model server/media engine installs; pass text, image, speech and music cases. | 0.5–1.5 (operator setup/triage/fixes; verification hardening and harness delivered in PR #1099) |
| #979 Production signed releases and verified update check | Production code-signing certificate/key, trusted publisher/timestamp, release metadata key and hosting; actual signed artifacts/evidence. | 1.0–2.0 (signing setup, verification and deferred update UX/diagnostics/background follow-ups) |
| #980 Physical Android and iOS verification | Physical devices and test hosts; device matrix and fixes. | 0.5–1.0 |
| #985 Role-based guide final acceptance | Fresh physical machine or VM, explicit LAN/firewall, trusted-browser HTTPS sign-in and live provider walkthrough. | 1.5–2.5 |
| #986 Handover and support-readiness package | Owner confirmations, named subsystem/backup owners, alternate admin, external account/key inventory and second reviewer. | 0.5–1.0 |
| #997 Owner/legal licence confirmations and metadata | Owner/legal review, legal name/wording, IP/AI provenance, native-pinning origin/attribution, trademark and provider/runtime terms. | 0.1–0.5 (post-confirmation metadata edits; legal fees excluded) |
| **Remaining internal engineering** | **External inputs and costs are additional** | **5.6–11.0 PM ($0.11M–$0.22M loaded at $20K/PM)** |

Excluded from the internal envelope: independent tester fee, legal/trademark
fees, code-signing certificate/HSM and timestamp account, provider usage,
physical devices/test hosts, clean VM/hardware, certification audits and sales.
The external register also lists the delivered evidence for each item. No
claim of completion should be made until the named evidence exists.

### 10.3 Conditional and future scope

- **Out of core 1.0 by owner decision:** full story episode production, real
effect/video engines, story-domain routes/review inbox unless separately
funded; archived story packages remain available for compatibility only.
- **Enterprise/cloud expansion:** cloud multi-tenancy, SSO/SAML/OIDC/SCIM,
compliance certifications, HA/failover, broad connectors, marketplace, billing
and support organization would add a separate 20–40+ PM program plus ongoing
costs; not included in this replacement baseline.
- **Reporting expansion:** scheduling, workflow-triggered generation, external
 delivery, additional formats, field-level encryption and richer connectors
are future work; the current first slice is implemented and tested.

## 11. Methodology, assumptions, risks and confidence levels

### 11.1 How each estimate was calculated

Replacement cost uses a bottom-up subsystem estimate multiplied by scenario
loaded labor rates, then adds shared assurance and delivery overhead. Subsystem
PM estimates are cross-checked against code size, test size, integration
surface and security/compliance complexity. Asset value uses a risk-adjusted
cost bridge and small pre-revenue market evidence. Commercial scenarios B and C
use revenue-multiple and owner-earnings evidence from revision 3; they are
scenarios, not forecasts.

### 11.2 Financial terms and conventions

- 160-hour productive PM; staffed PM includes leave, admin and coordination.
- Loaded monthly rates: Optimistic $15,000; Realistic $18,000; Conservative
  $22,500 per staffed PM.
- Realistic effective cost per productive PM: about $20,000.
- All figures in USD; rounding may cause small table differences.
- No discount for lack of marketability, key-person discount, tax or deal costs
  is modeled explicitly; these are embedded qualitatively in ranges.
- External fees and purchases are excluded from engineering replacement cost.

### 11.3 Evidence reliability

Repository metrics are high-confidence counts from tracked files and CI logs on
`6fa9f4f`. Capability status is checked against code, docs, tests and reports;
live provider/media, physical mobile, production signing and independent
security evidence are not observed. Reporting performance evidence is from one
Windows workstation; Linux PDF and package smoke run in CI, but cross-platform
pixel parity is not claimed. Current main push CI failure is recorded rather
than hidden. External market and labor evidence is dated 21–22 December 2026
and unchanged from revision 3.

### 11.4 Confidence levels and factors that could change estimates

| Topic | Confidence | Factors that could change the estimate |
| --- | --- | --- |
| Repository metrics and CI | High | Main push CI status; test counts change with new work. |
| Capability status | High to medium | Live provider/media acceptance, physical devices, signing, independent security test, clean-environment walkthrough. |
| Replacement cost | Medium | Reporting scope/complexity, AI-assistant productivity, team seniority/geography, rework, browser/document dependency work. |
| Asset value | Low to medium | Buyer fit, legal/provenance clearance, code-quality diligence, external security evidence, key-person retention. |
| Commercial B/C scenarios | Low | Customer demand, pricing, churn, support cost, competition, capital and market multiples. |

## 12. Baseline comparability and reassessment

### 12.1 Baseline record

| Field | Value |
| --- | --- |
| Assessment date | 25 December 2026 (revision 4) |
| Repository baseline | `main` at `e8bf555`; source/test metrics from `6fa9f4f` |
| Previous baseline | Revision 3 at `0221eb3` (23 December 2026) |
| Product status | Pre-revenue, no customers; local-first host platform with M12 operations, reporting first slice, hardening and external-dependency register; core acceptance gaps are external |
| Backlog status | Ten external-dependent issues (#961–#963, #971, #975, #979, #980, #985, #986, #997) closed as relocation to `docs/backlog/README.md`, not completion; rolling #641 open |
| Code metrics | 144,943 handwritten C# lines; 13,684 generated C# lines; 33,018 Python lines; 49,355 UI TS/TSX lines plus 27,124 generated schema lines; 87,229 C# test lines; 36,459 Python test lines; 29,261 UI test lines; 2,554 browser E2E spec lines; 14,410 script lines |
| Workflow and integration assets | 5 default workflow packages plus 2 archived story packages; 21 integration definitions (11 inference, 10 media); 18 step types; 23 MCP tools; 276 `/api/` paths (278 total OpenAPI path keys) including 31 reporting path keys; 28 runtime API path keys |
| Automated verification | 3,101 primary passing tests (1,539 Python Ubuntu, 1,042 .NET, 520 UI) plus 21 browser E2E; 8 Python skips Ubuntu, 11 Windows; 18 CI checks passed on `6fa9f4f` and `a45f9b4`; main push run caveat on `e8bf555` |
| Documentation | 87 Markdown files under `docs/` (34,628 lines); 28 design documents; 21 report files |
| Replacement cost | Optimistic $1.3M–$1.8M (central $1.6M); Realistic $2.4M–$3.1M (central $2.7M); Conservative $4.4M–$6.4M (central $5.5M) |
| Software asset value | $0.5M–$1.6M; central about $0.9M–$1.0M; conditional team-inclusive/strategic upside $1.6M–$2.2M+ |
| Commercial scenarios | A $0.5M–$1.6M; B $0.6M–$1.8M; C $18M–$55M (speculative projection) |

### 12.2 Delta since revision 3

| Metric | Revision 3 (`0221eb3`, 23 Dec 2026) | Revision 4 (`e8bf555`/`6fa9f4f`, 25 Dec 2026) | Change and explanation |
| --- | --- | --- | --- |
| Handwritten production lines | 199,101 (C# 123,522; Python 32,871; UI 42,708) | 227,316 (C# 144,943; Python 33,018; UI 49,355) | Reporting subsystem, reporting/operations UI and module splits. |
| Tests passed | 2,904 primary + 11 browser E2E | 3,101 primary + 21 browser E2E | Reporting tests, more UI tests and accessibility/control E2E. |
| CI checks | 18 of 18 on `441b816` | 18 of 18 on `6fa9f4f`/`a45f9b4`; main push caveat on `e8bf555` | New reporting test coverage inside existing 18 gates; main push UI failure recorded. |
| Docs and design documents | 76 docs, 26 designs | 87 docs, 28 designs | Reporting reports, reporting design/decisions, backlog register and other docs. |
| Reporting capability | Not implemented | First slice implemented with POC acceptance evidence | Definitions/templates, durable jobs, XLSX/DOCX/PDF, UI, audit permissions and lineage. |
| Provider verification | Basic verification | Hardening + opt-in live harness merged | Response validation, 24h expiry, startup gating, stale-route handling; live acceptance still external. |
| 1.0 readiness | 7 open child issues plus parents/follow-ups | External-dependent items moved to backlog register; internal envelope ~5.6–11.0 PM plus external costs | Closure is relocation, not acceptance completion. |
| Replacement cost | Realistic $2.2M–$2.9M (central $2.5M) | Realistic $2.4M–$3.1M (central $2.7M) | New reporting subsystem and overhead; no market proof added. |
| Software asset value | $0.5M–$1.5M; central $0.8M–$0.9M | $0.5M–$1.6M; central $0.9M–$1.0M | Modest cost-bridge increase; discount for missing market proof remains. |
| Scenario B / C | B $0.6M–$1.7M; C $18M–$55M | B $0.6M–$1.8M; C $18M–$55M | B upper blends larger asset base; C remains speculative. |
| Customers and ARR | None; $0 | None; $0 | No commercial proof added. |

### 12.3 Reassessment triggers and delta template

The next reassessment is due when any of these occur:

- An external acceptance item in [docs/backlog/README.md](../backlog/README.md)
  completes with evidence (penetration test, live providers, production
  signing, physical devices, clean-environment/handover, legal clearance).
- A customer, revenue, pricing or partnership event.
- A major reporting capability expansion (scheduler/delivery, new formats,
  field-level encryption, live connectors) or another major subsystem.
- A material change in main-branch verification health.
- Funding, acquisition, partnership or material market movement.

Future reports should keep the conventions above unless explicitly changed and
explained: 160-hour productive PM, separate staffed/productive PM, loaded
monthly rates by scenario, evidence status labels, the same 12 subsystem list,
and a dated source list. Use the same delta table structure to compare
baselines.

## 13. Sources and repository evidence

### 13.1 External sources

This revision uses the same external labor, market, competitive and valuation
sources as revision 3, recorded in
[revision 3 §13](storyforge-baseline-valuation-2026-12.md#13-sources-and-repository-evidence)
(sources S1–S55, retrieved 21–22 December 2026). No external source was
re-retrieved or added for this revision; market figures are dated and uncertain.

### 13.2 Repository evidence

- Repository snapshot: `main` at `e8bf555` (25 December 2026); source/test CI
  run on `6fa9f4f` (run 51850582337; all 18 checks passed; Python 1,539
  passed/8 skipped Ubuntu and 1,536 passed/11 skipped Windows; .NET 1,042; UI
  520; Browser E2E 21). Automatic push run on `e8bf555` observed with a UI
  failure in `RulesFailuresPage.test.tsx:309`; the Windows upgrade/rollback
  check completed successfully, leaving 17 of 18 checks green.
- Reporting evidence: [Reporting POC and acceptance evidence](reporting-poc-evidence.md),
  [Reporting foundation R7/R8](reporting-foundation-r7-r8.md),
  [Reporting foundation R11](reporting-foundation-r11.md),
  [Reporting audit durability](reporting-audit-durability.md),
  [PDF renderer decision](pdf-renderer-decision-2026-12-24.md) and
  [PDF renderer verification](pdf-renderer-verification.md).
- [External-dependency backlog](../backlog/README.md) and
  [revision 3 baseline valuation](storyforge-baseline-valuation-2026-12.md),
  plus [revision 2](storyforge-baseline-valuation-2026-12-revision-2.md),
  [revision 1](storyforge-baseline-valuation-2026-12-revision-1.md) and
  [valuation improvement roadmap](storyforge-valuation-improvement-roadmap-2026-12.md).
- Verification and operations evidence: [accessibility verification](accessibility-verification.md),
  [full-instance backup](full-instance-backup.md), [vault recovery](vault-recovery.md),
  [signing acceptance](signing-acceptance.md), [reliability and load](reliability-load-2026-12.md),
  [upgrade/rollback acceptance](upgrade-rollback-acceptance.md),
  [maintainability burn-down](maintainability-burndown-2026-12.md),
  [live provider acceptance](live-provider-acceptance.md),
  [quality coverage baseline](../quality/coverage.md),
  [security overview](../security-overview.md) and
  [provider acceptance requirements](../provider-acceptance-requirements.md).
- Architecture and policy: [target architecture](../design/architecture.md),
  [business operations layer](../design/business-operations-layer.md),
  [document reporting services](../design/document-reporting-services.md),
  [document reporting Phase 0 decisions](../design/document-reporting-phase0-decisions.md),
  [compatibility policy](../compatibility.md), [provenance register](../provenance.md),
  [handover](../handover.md), [support](../support.md),
  [getting started](../getting-started.md), [administrator guide](../admin-guide.md)
  and [operator guide](../operator-guide.md).
- [`README.md`](../../README.md): current capabilities, limitations, architecture
  and contributing checks. [`CHANGELOG.md`](../../CHANGELOG.md): release notes and
  unreleased changes. [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml):
  eighteen CI checks and review workflows. [`AGENTS.md`](../../AGENTS.md): review,
  branch, PR, CI and merge process.

This report is an engineering research estimate, not an appraisal, fairness
opinion, legal opinion, investment recommendation or sale-price promise.

