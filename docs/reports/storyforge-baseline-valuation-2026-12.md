# StoryForge baseline engineering and commercial valuation assessment

> **Archived revision 3 (23 December 2026).** This is the prior baseline before
> the reporting subsystem and the external-dependency backlog register. See
> [revision 4 full-platform valuation](storyforge-full-platform-valuation-2026-12-25.md)
> for the current baseline.

**Assessment date:** 23 December 2026 (revision 3; first baseline 21 December 2026)

**Assessment type:** Updated formal baseline evaluation after the 23 December 2026 backlog closure

**Repository baseline:** `main` at commit `0221eb3` (23 December 2026). Test counts come from the matching CI run on the PR #1003 tree (`441b816`, 23 December 2026 UTC).

**Currency:** US dollars (USD), unless stated otherwise.

**Revision note:** Revision 3 updates the baseline after the 23 December 2026 backlog closure in PR #1003. It restates repository metrics, adds verified browser E2E, accessibility, backup/restore, upgrade/rollback, reliability, rate-limit, audit and signing-hook evidence, records remaining open issues, and restates 1.0 readiness. Replacement-cost, asset-value and commercial-scenario ranges are kept unchanged from revision 2: the delivered work is mostly hardening, verification and transferability evidence within the existing estimate uncertainty, and no customers, revenue or independent validation were added. Revision 2 is archived separately as [revision 2](storyforge-baseline-valuation-2026-12-revision-2.md); revision 1 remains [revision 1](storyforge-baseline-valuation-2026-12-revision-1.md).

**Scope and status:** This is a research and documentation report. It does not
change application code, database schemas, configuration or behavior, and it
does not create issues or milestones. It is not a formal appraisal, fairness
opinion or investment recommendation. Market data, comparable multiples and
pricing are third-party estimates that change over time. All projections are
uncertain.

> **Scope decisions (2026-12-23):** The owner retained StoryForge and cleaned
> user-visible legacy naming; compatibility paths and identifiers remain
> unchanged (#988). For story production, the owner selected Option 3 (#989):
> the `short-drama-episode` and `short-drama-production` packages are archived
> under `archive/workflows/` and excluded from default distributions, with
> identities and compatibility notes preserved. Core 1.0 remains the workflow
> builder, organizations and general workflows. See [brand decision](../design/brand-decision.md)
> and [story-production scope decision](../design/story-production-scope.md).
> Formal brand clearance is a legal follow-up.

**Evidence labels used in this report:**

- **Verified:** The capability exists in the repository and passes automated
  tests or CI gates that were observed on the baseline commit.
- **Partially verified:** The code and tests exist, but at least one important
  production path is not exercised by automated tests or observed in CI.
- **Prototype or incomplete:** A narrow implementation exists, but it is not
  complete for production use.
- **Designed only:** A design document exists, but the capability is not built.
- **Planned:** Work is described as future or backlog work, with no
  implementation.

## 1. Executive summary

StoryForge is a substantial, unusually process-heavy software codebase. It is
not yet a commercial business. The most important conclusion is the gap between
those two facts: the cost to reproduce the software is real, but the software
has no demonstrated market value today.

### 1.1 Four headline numbers

| Measure | Estimate | Basis and confidence |
| --- | --- | --- |
| **Replacement cost** (independent professional team, loaded labor) | Optimistic **$1.2M–$1.6M** (central **$1.4M**); Realistic **$2.2M–$2.9M** (central **$2.5M**); Conservative **$4.0M–$5.9M** (central **$5.0M**) | Bottom-up subsystem estimate, 86 to 188 productive person-months. Excludes hardware, provider usage, legal work, certification audits and sales. **Medium confidence.** |
| **Traditional development timeline** | **16 months** (about 6 FTE), **20 months** (about 7 FTE), or **28 months** (about 8 FTE), with ranges of roughly 14–17, 18–22 and 24–32 months | Staffed effort with onboarding, coordination and stabilization. **Medium confidence.** |
| **Software asset value** (pre-revenue IP and technology) | **$0.5M–$1.5M**; central estimate about **$0.8M–$0.9M** | Risk-adjusted cost and market evidence. About 20%–60% of realistic replacement cost. Strategic and team-inclusive upside is possible but unproven. **Low-to-medium confidence.** |
| **Potential commercial enterprise value** | Today as a revenue business: **effectively $0** (no customers or revenue). Scenario A technology sale: **$0.5M–$1.5M**. Scenario B early product: **$0.6M–$1.7M**. Scenario C established platform: **$18M–$55M**, central **$25M–$40M** | Scenario B assumes $0.16M–$0.45M ARR. Scenario C assumes $5M–$10M ARR with strong retention. Scenario C is a speculative projection, not a forecast. **Low confidence for projections.** |

### 1.2 Key findings

- **The implemented platform is broad and real.** It has about 199,000 lines
  of handwritten production code across C# (123,522 lines), Python (32,871) and
  TypeScript/TSX (42,708), plus about 137,000 lines of test code across C#,
  Python and UI (and 2,363 lines of browser E2E tests), 13,684 lines of
  generated client code, 23,867 lines in the generated UI API schema, 43 YAML
  files for five default workflow packages (plus 41 YAML files for two archived
  story packages), 21 integration definitions, 76 Markdown files under `docs/`
  (29,909 lines) and 26 design documents.
- **Automated verification is strong for a project of this age and size.**
  The matching CI run passed 1,479 Python tests on Ubuntu (8 skipped; 1,476
  passed and 11 skipped on Windows), 934 .NET tests, 491 UI tests and 11 browser
  E2E tests: 2,904 primary tests plus 11 browser E2E across 18 CI checks, all
  succeeded. The checks include dependency and SBOM/licence audits, OpenAPI and
  generated-client drift checks, coverage gates, package smoke, full-instance
  backup/restore, real-package upgrade/rollback and release-signing smoke jobs.
- **Core capabilities are implemented:** declarative workflow validation and
  execution, durable runs with approvals and recovery, workflow builder and
  versioning, projects, organizations and RBAC, service identities and their
  management UI, organization agents, audit history and diagnostics, general
  API rate limiting, MCP gateway, a React web UI with a Capacitor connect shell
  and 11 browser E2E journeys, and the full milestone 12 business operations
  layer (operations, work items, commitments, rules/triggers, time/calendars,
  resources/reservations, integrations, saved views, exports and reports).
- **Post-M12 backlog closure added hardening and evidence, not market proof.**
  Across the 23 December closure (merge commit `0221eb3`, PR #1003), #960 and 20
  child issues closed: service-identity and organization
  UX, builder usability and authoring guides, browser E2E and automated
  accessibility checks, rate limiting, expanded audit coverage, remote audit
  with split runtime keys, full-instance encrypted backup/restore with
  schedule/retention, real-package upgrade/rollback acceptance, reliability
  load/failure/recovery tests, signing hooks and update-check CLI,
  licence/provenance/SBOM/coverage/compatibility/brand/handover/support
  documentation, story-package scope, and maintainability burn-down.
- **Several production paths are not fully verified.** Live model and media
  provider runs are outside the automated suites; provider verification
  hardening and opt-in live acceptance remain open (#975). Effect and
  generative video engines are fake implementations. Physical Android and iOS
  device verification is pending (#980), as are the manual screen-reader, full
  keyboard-only and 200% text-zoom accessibility walks (#974). No production
  signing certificate or trusted timestamp is configured (#979), and no
  independent penetration test has been run (#971).
- **Design is ahead of implementation in several remaining areas.** Milestone 12
  business operations are complete through Phase 7, and browser E2E,
  accessibility automation, backup/restore, upgrade/rollback and signing hooks
  are now implemented. The target architecture still lists partial phases:
  story-domain project routes, real effect/video engines, physical mobile
  end-to-end verification, and production code signing and update UX.
- **The history is not a human-effort baseline.** The repository records 534
  commits between 5 and 23 December 2026, and earlier commits carry an AI
  assistant attribution. This compressed history shows rapid assisted
  development; it is not evidence that a traditional team could reproduce the
  platform in 19 calendar days.
- **Replacement cost is not asset value.** A buyer will compare the asset with
  building or buying an alternative. Current weaknesses include no customers, no
  recurring revenue, a crowded market, limited connector breadth, no cloud
  multi-tenancy or enterprise single sign-on, no compliance certifications, no
  support organization and brand clearance/legal confirmations still pending.
- **The strongest commercial wedge is private, auditable, local-first workflow
  and AI content operations.** Horizontal workflow automation is large but
  crowded. StoryForge's best near-term differentiation is deterministic
  packages, human approvals, traceable artifacts, organization-level agents,
  scoped authorization, strong audit and self-hosted deployment for teams that
  cannot send data or credentials to a cloud service.
- **Milestone 12 business operations remain implemented and included.** Phases
  0–7 are complete at commit `9b7c242` in a distinct `StoryForge.Operations`
  module and `operations.db` (migration 14), with 12 operations permissions,
  operations UI, 12 generic operations MCP tools and real host API, migration
  and backup proofs. The post-M12 backlog added about 5,500 C# production lines,
  800 Python lines, 2,500 UI lines, 12,600 test lines and 7,700 script lines.
  It increases replacement scope modestly, but does not by itself create
  customers, revenue or market proof.

### 1.3 Confidence at a glance

| Topic | Confidence | Why |
| --- | --- | --- |
| Repository metrics, test counts, CI gates | **High** | Counted from tracked files and observed in the CI run on the same tree. |
| Existing capability status | **High to medium** | Checked against code, documentation and tests; live provider and device paths are not exercised. |
| Replacement cost and timeline | **Medium** | Bottom-up estimate with explicit ranges; productivity and scope assumptions can move results by 25%–40%. |
| Software asset value | **Low to medium** | No revenue and few direct comparable sales; value depends on buyer fit. |
| Commercial scenarios B and C | **Low** | Speculative customer, pricing and retention assumptions. |

## 2. Current platform capability inventory

### 2.1 Repository baseline metrics

Metrics are for `main` at `0221eb3`. Line counts include blank lines and
comments. JSON and YAML counts include contracts, lock files, schemas and
workflow definitions, not only application logic.

| Metric | Value | Notes |
| --- | --- | --- |
| Repository history | 534 commits, 5–23 December 2026 | Very rapid, AI-assisted build history; 13 commits after the revision 2 baseline `a31cafb`. |
| Handwritten C# production code | 123,522 lines in 365 `.cs` files | Core, conductor, host, client, contracts and Operations (33,353 lines in 46 files); App has 66,857 lines in 213 files. Excludes 13,684 lines in 162 generated client files. |
| C# test code | 74,525 lines in 126 `.cs` files | Five test projects; CI runs four offline suites (934 passing tests). |
| Python production code | 32,871 lines in 124 `.py` files | FastAPI inference, workflows, providers, media, MCP, storage, security. |
| Python test and helper code | 34,812 lines in `tests/`; 12,573 lines in `scripts/` across Python, shell and PowerShell | Unit, integration and mock tests plus CI and operator scripts. |
| UI production code | 42,708 lines in 235 TypeScript/TSX files | React 19, operations pages and Capacitor connect shell. Plus 2,647 CSS lines and 23,867 lines in the generated API schema. |
| UI test code | 27,964 lines in 72 test files; 2,363 lines in 10 browser E2E files | Vitest and Testing Library, plus 11 Playwright browser E2E tests. |
| Workflow packages and YAML | 5 default packages; 43 YAML files; 2,044 lines. Plus 2 archived story packages: 41 YAML files; 1,886 lines. | Default distribution has five general packages; `short-drama-episode` and `short-drama-production` are archived (#989). |
| Integration definitions | 21 YAML definitions | 11 inference providers and 10 media providers, including deterministic fakes. |
| Application API | 242 `/api/` path entries in `openapi.app.json` (244 total path keys) | Checked-in contract; drift gate in CI. Total includes `/pair` and `/openapi.app.json`. |
| MCP tools | 23 tools | 11 workflow/project/run/artifact tools, 9 operations read tools and 3 confirmed operations writes; plus resources and one prompt. |
| Design documents | 26 files under `docs/design/` | Includes implemented and unbuilt designs. |
| Documentation | 76 Markdown files under `docs/`, 29,909 lines | Plus the root README and component READMEs. Total Markdown in the repo: 106 files, 34,434 lines. |
| Automated tests passed in CI | **2,904** primary tests (1,479 Python Ubuntu, 934 .NET, 491 UI) plus **11** browser E2E | Python: 8 skipped on Ubuntu (1,479 passed); Windows 1,476 passed, 11 skipped. CI check run on PR #1003 tree `441b816`. |
| CI checks | **18** | Python tests (Ubuntu/Windows), Ruff, dependency audit, OpenAPI drift, C# client, UI, Browser E2E, package build, package smoke (2 OS), full backup acceptance (2 OS), upgrade rollback (2 OS), release signing smoke (2 OS), SBOM and licence inventory. |

### 2.2 Current architecture and boundaries

The current code is a three-layer local-first application. It is not a cloud
multi-tenant service. One host owns one data directory. Runs execute one at a
time from a durable SQLite store. The Python runtime has no project state.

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
  InferencePlatform.Client -> Python runtime (HTTP/HTTPS)
  Security audit service (in-process; loopback or authenticated remote listener)
  Diagnostics, settings, backups, CLI (workflow, project, audit, web)
        |
        +--> data/runs.db   projects, runs, steps, artifacts, approvals, batches, QA
        +--> data/app.db    users, orgs, roles, agents, tokens, connections, grants
        +--> data/audit.db  append-only hash-chained security audit log
        +--> data/operations.db  operations, work items, rules, resources, integrations
        +--> data/rate-limits.db  persistent login and pairing rate-limit counters
        +--> data/projects/<projectId>/  artifact files and package snapshots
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
  projects, runs, artifacts and settings belong to the host. The Python runtime
  does not store project state and is replaceable.
- **Conductor depends only on Core.** `StoryForge.Core` does not reference the
  conductor or host. This keeps workflow contracts reusable. The host depends
  on `StoryForge.Operations`, which depends on Core; the conductor does not
  reference operations. Operations requests workflow runs through host services
  and does not run steps or store artifact bytes.
- **One data directory per host.** SQLite files and filesystem artifacts are
  local. There is no shared database over the network, cluster scheduler or
  cloud sync.
- **The UI uses only the host API.** Generated TypeScript types come from
  `openapi.app.json`. The UI never calls Python directly.
- **One runtime endpoint, two key roles.** The host calls one configured
  inference/media/step endpoint and sends separate least-privilege `inference`
  and `admin` runtime keys; an older single-key fallback remains. Multiple
  runtime instances are follow-up work.
- **Local-first security.** Local mode binds loopback and acts as the local
  owner. Network mode adds TLS, login, sessions, CSRF checks, persistent
  login/pairing rate limits, a general `/api` rate limiter, device pairing, and
  an optional authenticated remote audit listener. Public internet exposure is
  out of scope.

### 2.3 Capability inventory by maturity

#### Implemented and verified

These capabilities exist in code and pass automated tests or CI gates. The CI
run on the matching tree passed all 18 checks. Verification means the tested
paths work; it does not prove every production path.

| Capability | What exists | Evidence and limits |
| --- | --- | --- |
| Declarative workflow packages | Portable YAML packages with typed models, inputs, outputs, steps, dependencies, conditions and prompts. No executable package code. Package format supports schema v2. | Loader, validator and contract tests run in .NET and Python suites. Five default packages validate; two story packages are archived under `archive/workflows/` and excluded from default distributions (#989). Automated suites use fakes; recorded live provider/media runs remain open (#975). |
| Validation before execution | Checks step types, ports, models, connections, capabilities, prompt placeholders, cycles and inputs. Runs store a package content-hash snapshot. | Package validator tests and run tests pass. |
| Built-in workflow step types | 18 step types: text/plan/review/validate, foreach, template, data select/collect/merge, timeline build/render, SVG sanitize, evaluate, media generate, bundle/export package and human approval. | Step runtime contract tests pass. Media and timeline handlers use fake engines in the automated suites except where real adapters are separately implemented. |
| Workflow builder and versioning | Templates, create/copy/import drafts, edit profile/capabilities/models/inputs/outputs/steps/dependencies/conditions, validate, export, delete, draft test, publish and version listing. Organization-scoped drafts and packages; authoring guide and builder usability/edge-case fixes. | UI, host API and package tests pass; generated types drift gate passes; browser E2E covers the builder journey and authoring guide documents limits. Live provider runs remain untested. |
| Durable execution and recovery | Runs, steps, events, artifacts and approvals in `runs.db`; retries, cancel, resume, approval pause/change rounds, leases, restart recovery, batches; deterministic failure injection, SSE reconnect and bounded load acceptance. | 852 host tests, Python runtime tests, reliability load/failure/recovery report and CI upgrade/rollback acceptance pass. Runs execute one at a time; there is no parallel scheduler. |
| Artifacts, review, revisions and QA | Content-addressed immutable artifacts with lineage, versions, diffs, decisions, ratings, revisions, rollback, QA reports/judgments/calibration/gate and export gate. | Host API and UI tests pass. Browser media playback depends on codec support. |
| Projects and deliverables | Organization-owned projects, archive/restore, uploads as artifact references and run inputs, deliverables, project connection grants/defaults, Markdown export with lineage, CLI project backup/restore. | API, UI and CLI tests pass. Archive replaces hard delete; project backup remains scoped and omits operations and other instance data. |
| Organizations, users and RBAC | Default organization, organization create/select/disable/enable/remove, invitations, ownership transfer, local users, built-in organization and project roles, active-organization isolation, resource permission checks and 12 operations permissions. | Organization and RBAC tests pass; service-identity management UI and clearer onboarding/lifecycle/recovery UX are implemented and covered by browser E2E. |
| Service identities and API tokens | Organization-owned service identities with `read`, `run` and `approve` scopes, roles, rotation and revocation. Named API tokens with scopes and expiry. | Tests cover scope narrowing, human-only routes and revocation. Operations automation uses human-only admin routes and rule actions; agent business-data writes remain blocked. |
| Organization agents | Agent profile linked one-to-one to a service identity; immutable instruction revisions and hashes; management API and UI; token scopes `read` and `agent`; run/batch/draft-test attribution. | Agent authorization, attribution and management tests pass. No autonomous loop in the host; instructions are stored text and are not executed or added to prompts. Agents cannot approve or directly write project data or artifacts. |
| Authentication and Network mode | Local owner loopback mode; Network mode with TLS, login, sessions, CSRF checks, API tokens, device pairing with certificate pinning, audit logging of auth events, persistent login/pairing limits and general `/api` rate limiting with separate expensive/streaming budgets. | Host API, UI, rate-limit and security tests pass; tests cover Host/Origin, non-loopback refusal, CSRF, pairing expiry/path escape, 429 behaviour and authenticated remote audit. General API buckets are in-memory per host process; no enterprise SSO/SAML/OIDC for the app. |
| Python inference and media runtime | FastAPI service, provider-neutral wire contract, 11 inference definitions and 10 media definitions, capability/locality discovery, connection verification, encrypted vault, streaming, usage/cost, mock harness, timeline render with ffmpeg. | Python tests and OpenAPI drift pass. Real adapters exist for image (OpenAI, Together), speech (Kokoro, Deepgram Aura 2) and music (ACE-Step). Provider verification hardening and opt-in live provider/media acceptance remain open (#975); effect and generative video engines are deterministic fakes. |
| Security audit and diagnostics | Separate append-only hash-chained `audit.db`, loopback `/v1` API, scoped tokens, query/export/verify/purge, backup/restore; host and Python producers; expanded event coverage; optional authenticated HTTPS remote audit listener with split inference/admin runtime keys and delegated operator metadata. Structured logs, health/readiness, diagnostics bundles and fingerprinted error occurrences without secrets or home paths. | Audit, diagnostics and security tests pass; trust-boundary, security overview and disclosure policy are documented. Without the optional remote audit URL, runtime audit stays loopback-only; the listener still runs in the host process; cross-store consistency and advisory delegation limits are documented. |
| MCP gateway | Optional stdio gateway and Network-mode Streamable HTTP `/mcp` with OAuth 2.1/PKCE, consent, audience-bound MCP tokens, per-request `/api` delegation and loopback bridge. 23 tools, resources and `run_workflow` prompt. | MCP tests and offline MCP package acceptance pass. Host RBAC and token scopes stay authoritative. No upload tool, export tool or approval-decision tool; content size cap applies. |
| Business operations: kernel and workflow linkage | Organization-scoped operations, versioned definitions, typed records, parties, commitments, teams, queues, work items, dependencies, standalone human decisions, timelines, related links, today/overdue views, workflow run outbox/observation/evidence and completion criteria. | 852 host tests pass, including migration 14, backup/restore, real host API routes, Phase 7 exit proof and browser E2E operations journey. Runs still execute one at a time; industry examples use the fake adapter. |
| Business operations: rules, time and resources | Business events, closed rules and triggers, automation identity, retries, failure visibility and exception work items; organization time zone, calendars, commitment risk/breach views; resource types, resources, availability, reservation holds/confirms/moves/cancels/fulfills/no-shows and conflict detection. | Phase 3-5 host and UI tests pass. Rule actions are closed; production connectors and a general rule editor remain out of scope. |
| Business operations: integrations, UI and reports | Connection grants and vault references; host-owned inbound endpoints with adapter verification, rate limits, replay and dedupe; action outbox and human exceptions for unknown outcomes; full operations UI, saved views, accessible reports, bounded JSON/CSV exports with mandatory audit; 12 operations permissions. | Phase 6-7 tests pass with fake adapter/secret resolver and real host route tests. Live vendor connectors, public webhooks and cloud multi-tenancy are out of scope. |
| Web UI and mobile shell | React 19/Vite single-page app with catalog, builder, projects, artifacts, runs, approvals (workflow and standalone operation decisions), batches, organizations, business operations pages, settings and login/setup; generated API types; Capacitor connect shell with QR pairing, one-time code, host check and certificate pinning. | 491 UI tests in 72 files, both builds, and 11 Playwright browser E2E tests (including 3 automated accessibility tests) pass. Manual screen-reader, full keyboard-only and 200% zoom checks remain open (#974); real Android and iOS device acceptance is not verified (#980). |
| Packaging, install, upgrade and rollback | Self-contained .NET package script, bundled Python runtime supplied at build time, UI build, install scripts, versioned installs, upgrade without replacing data, rollback; ECDSA P-256 detached signing hooks and optional Windows Authenticode hooks; real-package upgrade/rollback acceptance; manual verified update-check CLI. | Package build/smoke, upgrade/rollback (2 OS) and release signing smoke (2 OS) pass in CI. No production signing certificate/trusted publisher/timestamp, no Settings/diagnostics update card, no automatic update (#979). |
| Provider and model management | Provider settings, connection testing, enable/disable, model discovery/load/unload, capability records, integration catalog and schema, runtime admin/inference keys, encrypted vault with environment fallback during migration. | Runtime tests, schema checks and split-key security tests pass; host sends separate least-privilege inference/admin keys with a single-key fallback for older deployments. Provider verification hardening and live acceptance remain open (#975). |

#### Implemented but incompletely verified

| Capability | What exists | Verification gap |
| --- | --- | --- |
| Full media production | Real image, speech and music definitions and adapters exist; timeline renderer builds an MP4 with ffmpeg; `short-drama-production` and `short-drama-episode` are archived under `archive/workflows/` (#989). | No recorded live run against real engines; fake engines cover step contracts and provider verification/live acceptance remains open (#975). Full episode production (architecture Phase 7) is outside core 1.0. |
| Live model and provider behavior | Provider adapters, streaming, reasoning/log probabilities, usage and cost handling. | Automated suites use mock services and fake media engines. Provider verification hardening and opt-in live provider/media acceptance tests remain open (#975). |
| Real-device mobile use | Capacitor connect shell, QR pairing, native TLS pin plugin, component tests. | Physical Android and iOS device verification remains open (#980); no device lab or CI device tests. |
| Remote runtime and distributed setup | Host can call an HTTPS runtime endpoint with trusted certificate; split inference/admin runtime keys, TLS and an optional authenticated remote audit listener are implemented and tested. | Without the remote audit URL, runtime audit stays loopback-only; the listener runs in the host process. Multiple runtime instances and production remote deployment validation remain follow-up work. |
| Installer upgrade and rollback paths | Real-package install, upgrade, failed-upgrade preservation and rollback acceptance runs in CI on Linux and Windows; package smoke starts the unpacked host. | Production signing certificate/trusted publisher and a physical clean-machine walkthrough remain open (#979/#985). |
| Audit completeness | Expanded mandatory/best-effort event coverage, hash-chained audit, remote listener, split runtime keys and documented consistency guarantees are implemented and tested. | Optional remote audit runs in the host process; delegated operator metadata is advisory; cross-store consistency and privileged-operator limits are documented. |
| Manual accessibility acceptance | Automated axe, keyboard, focus, reduced-motion and responsive checks pass in 3 Playwright tests; two serious findings were fixed. | Screen-reader walkthrough, full manual keyboard-only walkthrough and 200% text zoom are not recorded (#974). |
| Production signing and update UX | Signing hooks (ECDSA P-256 and optional Windows Authenticode), CI release-signing smoke on two OS, and opt-in verified `update check` CLI pass; one configured public key. | No production certificate/trusted publisher/trusted timestamp; update check is manual CLI only, with no Settings/diagnostics status card or background/auto-update path (#979). |
| Documentation and handover acceptance | Role guides, compatibility policy, changelog, provenance register, security overview, support and handover drafts exist; docs link checker runs in tests. | Clean-environment host/UI walkthrough (#985), second-reviewer handover walkthrough, named backup maintainers/alternate admin and owner account confirmations (#986) remain; owner/legal licence and provenance confirmations remain (#997). |

#### Prototype or incomplete functionality

| Capability | Current state | Why it is incomplete |
| --- | --- | --- |
| Real sound-effect and generative video engines | Definitions use deterministic fake engines for effects and video. | Real effect and generative video engines are not implemented. Timeline render can assemble stills and audio, but not generate real video scenes. |
| Autonomous agent operation | Agents are organization identities with profiles and instructions; an external runtime calls the API or MCP. | The host does not run an autonomous loop, does not execute instructions and does not add them to prompts. Approval decisions are human-only. This is deliberate scope, not an unfinished runtime. |
| Desktop and mobile native applications | Capacitor wraps the host-served web client. | No native desktop app; native shells store one host and do not run the host or runtime. Multiple saved hosts and switching are future work. |

#### Documented but unimplemented designs

These are design assets, not features. They must not be counted as current
platform capability.

| Design or proposal | Documented scope | Implementation state |
| --- | --- | --- |
| Target architecture gaps | Project hierarchy, context, story bible, characters, canon, review inbox, QA continuity route, per-project database and temporary workspaces, target `host` command group. | Partial phases in `docs/design/architecture.md`; listed gaps are not built. |
| Resource-aware scheduling | Deferred work and resource limits design. | Research/design; not implemented as a general scheduler. |
| Protected workflows and privileged steps | Package trust and privileged step access research. | Design only. |
| Provider specialization, telemetry, dynamic threat intelligence | Domain metadata/evaluation, opt-in telemetry, malicious prompt detection research. | Design/research only or not scheduled. |
| Formal brand clearance and any future rebrand | Owner retained StoryForge and cleaned user-visible naming; compatibility paths and identifiers remain; formal clearance is a legal follow-up. | No rebrand planned; legal clearance and owner confirmations remain open (#997). |
| Deployment follow-ups | Separate audit OS process/account, multiple runtimes, forwarded headers, more host management; remote audit listener and split runtime keys are now implemented. | Remaining follow-ups are listed in deployment design; not built. |

#### Planned future functionality

- Remaining target-v1 architecture phases: Phase 1 story-domain routes and
  review inbox; Phase 5 physical mobile end-to-end verification; Phase 6 real
  effect and video engines; Phase 7 full episode production (outside agreed
  core 1.0 per #989); Phase 8 production code signing/trusted publisher and
  update status UX (signing hooks and manual verified update-check CLI exist).
- Future business operations expansion beyond M12: production connectors beyond reference adapters, agent business-data write scope if separately approved, and cloud/multi-tenant operations.
- General-purpose business platform capabilities that need additional work
  beyond the current 1.0 target: cloud multi-tenancy, enterprise SSO and
  provisioning, broad third-party business connectors, marketplace, billing,
  compliance certifications and support operations.

### 2.4 Current strengths and weaknesses

**Strengths observed in the repository:**

- Clear process boundaries and dependency direction. The conductor does not
  depend on the host or Python client; the Python runtime has no project state.
- The operations layer adds organization-scoped work management, rules, time,
  resources, reservations, integrations, reports and exports on a separate
  `operations.db` with its own migration, backup and isolation proofs.
- Strong security architecture for a local-first product: RBAC, scope
  narrowing, human-only approvals, isolated hash-chained audit, encrypted
  vault, origin/host checks, TLS and device certificate pinning.
- Deterministic workflow packages with content-addressed artifacts, lineage,
  review, QA and export gates. This is more traceable than typical prompt-chain
  tools.
- High test-to-code ratio and broad CI coverage across three languages and two
  operating systems. Lock files pin transitive dependencies; 18 CI gates
  include browser E2E, accessibility automation, coverage baselines, SBOM and
  licence inventory, backup/restore, upgrade/rollback and signing smoke.
- Operational hardening is implemented, not only designed: general API rate
  limiting, persistent login/pairing limits, expanded audit coverage,
  authenticated remote audit with split runtime keys, encrypted full-instance
  backup/restore with schedule/retention, real-package upgrade/rollback,
  signing hooks and verified update-check CLI.
- Extensive written design memory and transferability material: 76 docs and 26
  designs, role guides, compatibility policy, changelog, security overview,
  provenance register, support/handover drafts and a brand decision. The
  frozen maintainability snapshot is fully burned down (27/27).

**Weaknesses and limits observed in the repository:**

- Not a cloud service: no multi-tenancy, cloud sync, horizontal scale or
  multi-runtime execution. Runs execute sequentially per host.
- No enterprise identity integration for the application (SSO/SAML/OIDC,
  SCIM), no compliance certifications, no support SLA and no billing/metering.
- Integration breadth is still narrow: reference inbound/outbound adapters and
  inference/media providers only. There are no CRM, ERP, payment, email,
  calendar or database connectors.
- Live engine validation is incomplete. Effect and video engines are fake;
  live provider/media acceptance is not recorded (#975), physical mobile
  devices are not verified (#980), and manual accessibility walks remain open
  (#974).
- Production operations remain partially complete: backups and upgrade/rollback
  have CI exercises but production signing certificate/trusted publisher,
  trusted timestamp and update status UX are not delivered (#979); independent
  penetration testing is not done (#971); restore and some operator actions
  remain CLI-only.
- Brand is retained (StoryForge) and user-visible legacy naming is cleaned;
  formal trademark clearance and owner/legal licence and provenance
  confirmations remain as follow-ups (#997). Historical compatibility
  identifiers remain deliberately.
- The design volume is large. Some documents describe unbuilt target behavior,
  so readers must check implementation status carefully; the rolling
  maintainability report still records 34 active findings outside the frozen
  snapshot (#641).

## 3. Human engineering replacement-cost estimate

### 3.1 Method and labor assumptions

This estimate uses a bottom-up work breakdown. Each subsystem is sized from
the implemented scope, code volume, test volume, integration boundaries and
security requirements. The three scenarios then apply different productivity,
quality and rate assumptions. The result is cross-checked against code size and
complexity; it is not derived only from lines of code.

**Definitions:**

- **Productive person-month (PM):** 160 hours of useful engineering, QA, review
  or documentation work. It excludes leave, internal administration and idle
  time.
- **Staffed person-month:** one calendar month of a paid team member. The
  difference between staffed and productive months covers onboarding, internal
  coordination, leave and normal administrative work.
- **Fully loaded labor cost:** salary or total compensation, employer benefits,
  payroll taxes, tools, facilities/overhead and management. It is not the same
  as an external agency hourly bill rate, which also includes vendor profit.
- **Geography:** baseline assumes a US-based remote team hired at mainstream
  professional rates. A nearshore or offshore team can reduce cash cost, but
  adds coordination, time-zone and security risk; it is discussed as a
  sensitivity, not used as the base case.

**Labor benchmark evidence:**

| Benchmark | Data point | Use in this report |
| --- | --- | --- |
| BLS OEWS, May 2025 | Software developers: median **$135,980**, mean **$148,100**. QA analysts/testers: median **$104,300**. Information security analysts: median **$129,180**. Technical writers: median **$90,390**. Computer and information systems managers: median **$175,140**. | Mainstream US wage anchors. Broad occupation groups; BLS does not publish seniority-specific pay. [S1]–[S5] |
| BLS ECEC, December 2025 | Private-industry total compensation **$46.15/hour**; wages **$32.36** (70.1%); benefits **$13.79** (29.9%). Benefits are about 30% of total compensation; employer benefits/payroll excluding paid leave add roughly **26%–32%** to base wages. | Converts wages to employer cost; facilities and tools are added separately in loaded rates. [S6] |
| Levels.fyi 2025 report | US software engineer median total compensation **$192.5K**; entry **$155K**, mid **$226K**, senior **$312.6K**. Big-tech skew. | Upper-market cross-check; not used as the median baseline. [S7] |
| Robert Half 2026 guide (via LeadDev) | National average starting base salary midpoints: software engineer **$142,000**; DevOps **$145,750**; QA manager **$117,500**; software/applications manager **$156,500**. | Mainstream employer base-salary cross-check for a senior-leaning team. [S8] |
| Accelerance 2026 and 2025 outsourcing surveys; Keyhole vendor benchmark | Senior bill rates: Latin America **$60–$75/hour**; Asia **$31–$41/hour** [S9]. North America vendor benchmark (Keyhole): senior **$125–$250+/hour** [S10]. | Shows the wide range for external vendors and offshore teams; not equivalent to internal loaded cost. |

**Scenario loaded rates:**

| Scenario | Loaded cost per staffed PM | Approximate annual loaded cost per FTE | Rationale |
| --- | --- | --- | --- |
| Optimistic | **$15,000** | **$180,000** | Experienced mainstream US team, small and stable, near BLS median wage plus burden and overhead. |
| Realistic | **$18,000** | **$216,000** | Senior-leaning US team with part-time QA, security, docs and release roles; above BLS median but below big-tech total compensation. |
| Conservative | **$22,500** | **$270,000** | Senior and specialist-heavy team and contractors, higher overhead, more review cycles and rework. |

### 3.2 Replacement-cost scenarios

| Item | Optimistic | Realistic | Conservative |
| --- | --- | --- | --- |
| Conditions | Experienced small team, favorable conditions, limited rework, reuse of mature open-source components. | Competent professional team, normal delivery conditions, normal integration and review cycles. | Senior/specialist team, additional architecture refinement, integration problems, debugging, security rework and longer stabilization. |
| Calendar duration (central) | **16 months** (range 14–17) | **20 months** (range 18–22) | **28 months** (range 24–32) |
| Average staffed team | **6.0 FTE** | **7.0 FTE** | **8.0 FTE** |
| Staffed person-months | **96 PM** | **140 PM** | **224 PM** |
| Productive effort | **86 PM** | **126 PM** | **188 PM** |
| Utilization (productive share of staffed time) | **90%** | **90%** | **84%** |
| Engineering hours (productive) | **13,760** | **20,160** | **30,080** |
| Loaded cost per staffed PM | $15,000 | $18,000 | $22,500 |
| Effective cost per productive PM | about $16,750 | **$20,000** | about $26,800 |
| **Fully loaded labor cost** | **$1,440,000** | **$2,520,000** | **$5,040,000** |
| **Rounded valuation range** | **$1.2M–$1.6M** | **$2.2M–$2.9M** | **$4.0M–$5.9M** |

Optimistic direct engineering is scaled to 70.0 PM (about 30% below the
realistic direct estimate); conservative direct engineering is scaled to 147.0
PM (about 47% above), reflecting the scenario conditions in the table.

**Team composition assumptions:**

- **Optimistic (6.0 FTE average):** 1 lead/architect, 1 .NET backend
  engineer, 1 Python/runtime engineer, 1 frontend/mobile engineer, 1 operations
  backend engineer, and 1 shared capacity across QA, release, security review,
  documentation and coordination. The team is senior and stays stable for the
  project.
- **Realistic (7.0 FTE average over 20 months):** direct engineering averages
  about 5.0 FTE (lead/architect, about two .NET/operations engineers, one
  Python engineer, and one frontend/mobile engineer with overlap across roles).
  The remaining staffed capacity covers QA, part-time security/architecture
  review, documentation, release engineering, onboarding and coordination.
  Specialists join during review points rather than full time.
- **Conservative (8.0 FTE average over 28 months):** direct engineering
  averages about 5.0 FTE, QA about 0.6 FTE, security/architecture about 0.4 FTE,
  documentation/release about 0.6 FTE, and the rest covers integration,
  onboarding, leave and rework. Contract specialists may fill security, mobile,
  media and integration gaps.

### 3.3 Cost categories by scenario

The same work breakdown is shown by category. Figures are rounded to the nearest
$1,000; totals may differ by up to $1,000 because of rounding.

| Category | Optimistic PM | Optimistic cost | Realistic PM | Realistic cost | Conservative PM | Conservative cost |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Direct engineering (11 subsystems) | 70.0 | $1,172,000 | 100.0 | $2,000,000 | 147.0 | $3,941,000 |
| Testing and quality assurance (independent verification) | 4.0 | $67,000 | 8.0 | $160,000 | 12.0 | $322,000 |
| Security and architecture review | 2.0 | $33,000 | 5.0 | $100,000 | 8.5 | $228,000 |
| Documentation and design assets | 2.5 | $42,000 | 5.0 | $100,000 | 8.0 | $214,000 |
| Release engineering and CI gate development | 2.0 | $33,000 | 3.0 | $60,000 | 5.0 | $134,000 |
| Integration, stabilization and coordination | 5.5 | $92,000 | 5.0 | $100,000 | 7.5 | $201,000 |
| **Total productive effort and cost** | **86.0** | **$1,439,000** | **126.0** | **$2,520,000** | **188.0** | **$5,040,000** |

The QA and security percentages are consistent with general evidence that
quality and security work is a material share of software cost: NIST reported
that defect identification and correction historically exceeded half of
development cost, and a 2024 study of 1,140 maintenance projects found that
security practices added 19%–102% effort depending on assurance level [S12],
[S13]. Exact percentages vary widely by project, so these estimates use
project-specific bottom-up sizing rather than a fixed percentage.

**Exclusions:** these costs exclude GPU or workstation hardware, model and
provider usage, cloud hosting, external penetration testing, SOC 2 or ISO audit
fees, legal and trademark work, code-signing certificates, sales and marketing,
customer support, and working capital. External agency bill rates are not the
same as internal loaded cost. At a senior North American bill rate of
$125–$250/hour [S10], direct agency labor is roughly 1.0–2.0 times the realistic
internal effective rate of about $127/hour, before differences in agency
productivity and coordination. An all-agency build could therefore exceed the
internal-load estimate even though its hourly rate looks comparable.

### 3.4 Sensitivity

| Change in assumption | Approximate effect on realistic cost |
| --- | --- |
| Heavy use of AI coding assistants with strong human review | Could reduce productive effort by 15%–30%; increases review and provenance diligence. |
| Nearshore or offshore delivery at $45–$75/hour bill rates | Could reduce cash cost by about 35%–55%; adds coordination, security and key-person risk. |
| Full enterprise requirements (SSO/SAML, SCIM, SOC 2 Type II, multi-tenant cloud) | Adds a separate 20–40 PM program and ongoing compliance cost; not part of this replacement baseline. |
| Scope reduction to a generic workflow engine without story packages or media runtime | Could remove roughly 10–18 productive PM from the direct scope. |
| Longer stabilization or higher defect rework | Moves the result toward the conservative case; late defects cost substantially more to fix than unit-stage defects [S12]. |

## 4. Subsystem-level engineering breakdown

This breakdown is for the **realistic** scenario. Costs use the effective rate of
**$20,000 per productive PM** ($2.52M divided by 126 productive PM).
Subsystem estimates include the developer tests written with each subsystem.
Shared infrastructure is counted once. Independent QA, security/architecture
review, documentation, release engineering and coordination are listed
separately below the direct subsystems so they are not counted twice in the
direct rows. Revision 3 left this breakdown unchanged: the post-M12 hardening
and verification work fits within these subsystem and shared-overhead ranges
rather than adding a new subsystem.

### 4.1 Direct engineering subsystems

| Subsystem | Existing functionality | Complexity | PM | Cost | Major technical challenges | Dependencies | Confidence |
| --- | --- | --- | ---: | ---: | --- | --- | --- |
| 1. Platform foundations, contracts and shared C# core | Solution structure, shared Core contracts, typed API/client generation, settings, dependency direction, build and test plumbing. | Medium-high | 4.0 | $80,000 | Stable contracts across C#, Python and TypeScript; keeping Core independent; generated-client drift. | None; foundation for all other C# work. | High-medium |
| 2. Declarative workflow packages, validation, builder and versioning | Package schema v2, typed models, inputs/outputs, loader/validator, five default packages plus two archived story packages, builder drafts, templates, import/export, publish and versions, organization scoping. | High | 7.0 | $140,000 | Safe package parsing without executable code; dependency and cycle detection; preserving package identity and snapshots; matching UI edits to YAML. | 1; host API/storage for builder; RBAC for builder writes. | High |
| 3. Durable runs, approvals, batches, artifacts, review, QA and exports | Run store and state machine, step attempts, events, leases, restart recovery, approvals/change rounds, retries, batches, artifact versions/lineage, review, QA gate, export lineage, project backup. | High | 9.0 | $180,000 | Crash-safe run state; leases across processes; approval and change-request semantics; immutable content-addressed artifacts; backup consistency. | 1, 2; Python runtime contract; auth/RBAC; project model. | High-medium |
| 4. Python inference and media runtime | FastAPI service, provider-neutral contracts, 11 inference and 10 media definitions, provider adapters, deterministic fakes, capability/locality discovery, vault, verification, streaming, usage/cost, timeline render. | High | 8.0 | $160,000 | Provider differences and failure modes; encrypted vault and key rotation; streaming and timeouts; real media engine integration; deterministic test fakes. | 1 for contracts; host connection grants and settings; external providers. | Medium |
| 5. Organizations, projects, RBAC, ownership, connections and preferences | Organizations, users, members, invitations, ownership transfer, built-in roles and permissions, project ownership/members/transfer, connection metadata/grants/defaults, preferences, active-organization isolation. | High | 6.0 | $120,000 | Consistent permission model across org and project scope; avoid privilege escalation; 404 isolation; connection grants and credential references. | 1; storage in `app.db`; audit hooks. | High |
| 6. Authentication, Network mode, TLS, pairing, tokens, service identities and agents | Local owner mode, Network login/sessions/CSRF, TLS generation/import/CA, API tokens, device pairing and certificate pinning, service identity scopes, agent profiles/immutable revisions/attribution/UI. | High | 6.5 | $130,000 | Token and session security; CSRF and Host/Origin checks; native TLS pin bridge; agent scope restrictions; keeping approvals human-only. | 1, 5; UI settings; audit; host and Capacitor shell. | Medium-high |
| 7. Security audit, diagnostics, health and observability | Isolated `audit.db` hash chain, loopback `/v1` API and optional authenticated remote audit listener, scoped tokens, query/export/verify/purge, backup/restore; expanded event coverage; structured logs, readiness, diagnostics bundles, error fingerprints. | Medium-high | 4.0 | $80,000 | Tamper-evident log and retention; secret redaction; producer coverage across host and Python; cross-store write window; host-process listener and advisory remote delegation. | 1, 5, 6; many host routes. | Medium |
| 8. Web UI and Capacitor connect shell | React 19/Vite SPA with catalog, builder, projects, artifacts, runs, approvals, batches, organizations, settings, auth pages; generated types; mobile connect shell and native pin plugin. | High | 10.5 | $210,000 | Large stateful screens; consistent error/loading/denied states; API type drift; accessible responsive UI; native plugin and certificate pinning. | Host API and OpenAPI contract; auth; all domain routes. | Medium-high |
| 9. MCP gateway | Stdio gateway and Network-mode Streamable HTTP `/mcp`; OAuth 2.1/PKCE, consent, audience-bound tokens, delegation, 23 tools (including 12 operations tools), resources, prompt. | High | 3.0 | $60,000 | OAuth flows and audience binding; no permission bypass; per-request delegation; bounded content; safe HTTP bridge. | Host API and RBAC; auth; Python runtime; audit. | Medium |
| 10. Packaging, installers, upgrade, rollback and package smoke | Self-contained .NET folder package, UI bundle, Python runtime integration, versioned installs, upgrade without replacing data, rollback, package smoke, real-package upgrade/rollback acceptance, ECDSA/Authenticode signing hooks and verified update-check CLI. | Medium | 2.5 | $50,000 | Cross-platform packaging; bundled runtime; preserving data and legacy workflows; isolated smoke environment; production signing certificate/trusted publisher and update status UX. | Host, UI, Python runtime, workflows; CI runners. | Medium |
| 11. Business operations layer (M12 Phases 1-7) | `operations.db` migrations 1-14; operations, records, commitments, teams/queues, work items, decisions, links/timeline; run outbox/observation/evidence; business events, rules/triggers, automation identity and retries; calendars/time zone/risk; resources/reservations; integration connections, inbound verification, action outbox/exceptions; saved views, reports, bounded exports/audit; operations UI, 12 permissions and 12 generic MCP operations tools. | High | 39.5 | $790,000 | Cross-store workflow linkage; closed rule/action catalogue; reservation conflict atomicity; signed inbound adapters and unknown-outcome exceptions; safe export redaction and audit; migration/backup/reset proof across 14 migrations. | 1, 3, 5, 7, 8, 9; workflow engine; audit; RBAC; UI. | Medium-high |
| **Direct subtotal** | | | **100.0** | **$2,000,000** | | | |

### 4.2 Shared assurance and delivery overhead

| Shared activity | What it covers | PM | Cost | Why it is separate |
| --- | --- | ---: | ---: | --- |
| Independent QA and test automation | Test strategy beyond developer tests, cross-layer and cross-platform regression, mock harness maintenance, package smoke scenarios, accessibility and browser checks, defect triage. | 8.0 | $160,000 | Developer tests in subsystem estimates prove local behavior; independent verification checks integration and failure paths. |
| Security and architecture review | Threat model, auth/RBAC review, secrets/log review, dependency and supply-chain review, architecture boundary checks, remediation review, pre-release security testing. | 5.0 | $100,000 | Security effort varies by assurance level; this covers internal review, not external certification or pen-test fees [S13]. |
| Documentation and design assets | Architecture and design records, install/upgrade guide, role guides, API reference, compatibility/support/handover material, UI reports, contributor process, release notes. | 5.0 | $100,000 | The repository has 29,909 lines of docs; recreating equivalent design memory takes sustained effort. |
| Release engineering and CI gate development | Eighteen CI checks, lock files, dependency audits, OpenAPI/client drift checks, coverage/SBOM evidence, build/package validation, backup/upgrade/signing smoke, workflow scripts, Windows runner support. | 3.0 | $60,000 | The process is part of the deliverable, not a by-product of feature code. |
| Integration, stabilization and coordination | Cross-team integration, milestone stabilization, performance and failure testing, late defect fixes, handover. | 5.0 | $100,000 | Work does not divide by subsystem cleanly; this covers coordination and rework. |
| **Overhead subtotal** | | **26.0** | **$520,000** | |
| **Realistic total** | | **126.0** | **$2,520,000** | |

### 4.3 Subsystem observations

- **Largest effort is the business operations layer (39.5 PM), the web UI
  (10.5 PM), the run engine (9.0 PM), the Python runtime (8.0 PM) and the
  workflow package/builder layer (7.0 PM).** These areas carry most of the
  user-visible behavior and most integration surface.
- **The host is the largest component by code.** `StoryForge.App` alone has
  213 production files and 66,857 C# lines across API endpoints, auth, builders,
  operations routes, storage, audit and diagnostics. `StoryForge.Operations`
  has 46 files and 33,353 lines (see §2.1 for canonical metrics). This is a
  maintainability consideration, not a correctness failure.
- **The security and identity subsystem is larger than a typical local app**
  because of organizations, roles, service identities, agents, TLS, pairing,
  OAuth for MCP and hash-chained audit. This is a real differentiator and a
  real cost driver.
- **The Python runtime has a wide provider surface but limited live
  verification.** The provider and media adapter framework, deterministic fakes
  and vault are implemented. Real video/effect engines remain open work.
- **Shared infrastructure appears once.** Contracts, generated clients, build
  plumbing and lock files are in subsystem 1 and release engineering. They are
  not repeated under each consumer.
- **Confidence is lowest for provider/media behavior and MCP OAuth**, because
  external contracts, live engines and security edge cases are harder to
  observe than local CRUD or UI paths.

## 5. Development timeline reconstruction

### 5.1 Realistic 20-month timeline (updated baseline)

The critical path runs through stable contracts, the run store, the Python step
contract, host identity/API integration, then UI and package integration and
finally security and release stabilization. UI, Python runtime, audit,
documentation and parts of the domain model can proceed concurrently after the
contracts are stable. The diagram and M0–M6 milestone table below show the
pre-M12 platform sequence from revision 1 (15 months). Milestone 12 adds a
parallel business operations workstream: operations kernel and workflow linkage
(months 8–13), rules/time/resources (months 12–16), integrations/UI/reports and
hardening (months 15–19), then verification in months 19–20. This raises the
realistic total to 20 months (range 18–22) at 7 FTE. Revision 3 backlog work
adds assurance and bounded operations scope within the existing stabilization
and shared-overhead allowances; the calendar ranges and team sizes are
unchanged.

```text
Month:          0    1    2    3    4    5    6    7    8    9   10   11   12   13   14   15
Foundations     |====|====|====|
Workflow model       |==============| (packages, validation, builder, versions)
Run engine                |====================| (store, approvals, batches, artifacts, QA)
Python runtime            |=================| (providers, vault, media, timeline)
Identity/RBAC                  |===============| (orgs, projects, roles, service ids, agents)
Auth/Network/TLS                         |=========| (login, TLS, pairing, tokens, mobile shell)
Audit/diagnostics                  |============| (audit.db, logs, readiness, diagnostics)
UI                        |=========================| (shell, pages, builder, mobile connect)
MCP                                       |=========| (stdio, HTTP OAuth, delegation)
Packaging/release                              |================| (installers, smoke, rollback)
QA/security/docs                                          |=====================| (review, hardening)
Release/stabilize                                                       |=========| (RC, fixes)
Milestones:      M0    M1         M2         M3         M4         M5         M6
```

| Milestone | Target month | Exit criteria | Key dependencies |
| --- | --- | --- | --- |
| **M0: Foundations** | 0–1 | Repository layout, dependency direction, contracts skeleton, CI checks, architecture decisions, mock runtime. | None. |
| **M1: First vertical path** | 3 | A validated text package starts a run through the host and Python step contract, records a step result and survives a restart. | Contracts, run store, basic Python step runtime. |
| **M2: Authoring and control** | 6 | Package validation, workflow builder draft/publish/versioning, approval pause/change rounds, retries and batches, basic organizations/projects/RBAC, provider catalog and vault. | M1; UI shell; storage schemas. |
| **M3: Work objects and identity** | 8–9 | Artifacts, review, revisions and QA; projects/uploads/exports; full org/RBAC, service identities and agents; Network login/TLS/pairing; audit service and diagnostics; MCP stdio and HTTP skeleton. | M2; auth model; contracts frozen enough for UI/API clients. |
| **M4: Integrated product** | 10–11 | Full UI pages, MCP OAuth/PKCE, media adapters and timeline render, package/installer pipelines; cross-boundary end-to-end tests pass on Linux and Windows. | M3; stable OpenAPI contracts; provider adapters. |
| **M5: Release candidate** | 12–13 | Security and architecture review remediation, cross-platform package smoke, OpenAPI and generated-client drift checks, backup/restore, docs complete, performance/failure testing. | M4; review findings closed. |
| **M6: Stabilization and handover** | 14–15 | Installer upgrade/rollback exercised, late defects fixed, runbooks and handover complete, release notes approved. | M5; user acceptance. |

Milestone 12 operations work runs in parallel with the M2–M6 sequence:

| Operations workstream | Target months | Main scope |
| --- | --- | --- |
| Operations kernel and workflow linkage | 8–13 | `operations.db`, work items, commitments, teams/queues, decisions, links, run outbox/observation/evidence and approvals bridge. |
| Rules, time and resources | 12–16 | Business events, rule/action catalogue, triggers, automation identity, calendars/time zone/risk, resources and reservations. |
| Integrations, UI and reporting | 15–19 | Connections, inbound verification, action outbox/exceptions, operations UI, saved views, reports and bounded exports. |
| Hardening and verification | 19–20 | Migration/backup/restore proofs, permissions/audit, performance indexes, cross-layer tests and release stabilization. |

Scenario durations differ by team productivity and rework, not by adding people
without limit. Rough limits:

| Scenario | Calendar | Average FTE | Why the calendar differs |
| --- | --- | --- | --- |
| Optimistic | 14–17 months | 6.0 | Senior stable team, limited rework, reuse of mature components, fewer integration surprises. |
| Realistic | 18–22 months | 7.0 | Normal onboarding, parallel work with review waits, integration fixes and one stabilization cycle. |
| Conservative | 24–32 months | 8.0 | Architecture refinement, difficult native/media/provider integration, more security rework and longer acceptance. |

### 5.2 Parallelization limits and commonly underestimated work

- **Coordination limit:** adding engineers after 6–8 people increases
  communication and merge cost faster than output on tightly coupled API and
  contract work. The realistic team stays near seven people.
- **Contract serialization:** Python step contracts, the host OpenAPI document,
  generated TypeScript types and the generated C# client create checkpoints.
  Changing them late forces rework in UI, host and runtime tests.
- **Environment and test harness work:** deterministic mock inference, fake
  media engines, temporary data directories, loopback TLS, Windows shell and
  package smoke setup consume real time. They are essential and often missed.
- **Cross-platform packaging:** self-contained .NET runtime, bundled Python,
  UI assets, install paths, upgrades and rollback on Linux and Windows are not
  simple build scripts. Code signing and notarization would add more.
- **Security and audit:** RBAC, scope narrowing, secret redaction, hash-chained
  audit, TLS, pairing and MCP OAuth need design, tests and review cycles. They
  are easy to underestimate in feature-driven plans.
- **Documentation and design memory:** the repository has 76 documentation
  files and 26 design documents. Writing accurate operating, security, API and
  user documentation is a parallel workstream, not a final-day task.
- **Stabilization:** realistic plans need 2–3 months for defect fixes,
  compatibility checks, package validation and handover. Optimistic plans often
  omit this and slip.
- **External engine acceptance:** live model and media behavior depends on
  providers, keys, hardware and rate limits. Real video/effect engines would be
  a separate integration project.

## 6. Engineering quality and process assessment

### 6.1 CI gates and automated verification

The workflow in `.github/workflows/ci.yml` runs on pull requests and on `main`.
`Python tests`, `OpenAPI drift` and `C# client` are the required checks. The
other fifteen checks are still treated as regressions when red. On the matching
tree (`441b816`), all eighteen completed successfully.

| # | CI check | What it verifies | Observed evidence |
| ---: | --- | --- | --- |
| 1 | **Python tests** | Pinned Python environment, `pip check`, full pytest suite with coverage on Ubuntu. | 1,479 passed, 8 skipped; coverage gate passed. |
| 2 | **Python tests (Windows)** | Same suite on Windows with ffmpeg for OS-specific launcher, path and assembly tests. | 1,476 passed, 11 skipped. |
| 3 | **Ruff** | Lint over `src`, `tests` and `scripts`. | Passed. |
| 4 | **Dependency audit** | High/critical advisory scan for .NET, Python lock files and npm packages. | Passed. |
| 5 | **OpenAPI drift** | Re-export the app API schema and fail on a diff. | Passed. |
| 6 | **C# client** | Regenerate Kiota client and compare; build solution; run four offline .NET suites with coverage. | 852 host + 69 client + 6 stub + 7 contract = 934 passed; coverage gate passed. |
| 7 | **UI** | Regenerate TypeScript types and compare; run Vitest with coverage; build app and connect shell. | 491 tests in 72 files passed; build and coverage gate passed. |
| 8 | **Browser E2E** | Playwright browser journeys against the real host and deterministic mock runtime, including accessibility checks. | 11 tests passed, including 3 automated accessibility tests. |
| 9 | **Package build** | Build sdist and wheel; install into clean environment; `pip check`; import package; load shipped catalog. | Passed. |
| 10 | **Package smoke (ubuntu-latest)** | Build UI, install runtime/MCP set, build and unpack package, start host, run offline MCP acceptance. | Passed. |
| 11 | **Package smoke (windows-latest)** | Same packaged start-up check on Windows. | Passed. |
| 12 | **Full backup acceptance (ubuntu-latest)** | Encrypted full-instance backup, clean-instance restore and retention drill. | Passed. |
| 13 | **Full backup acceptance (windows-latest)** | Same backup/restore drill on Windows. | Passed. |
| 14 | **Upgrade rollback (ubuntu-latest)** | Install/upgrade two real packages, inject failed upgrade, roll back and verify seeded data. | Passed. |
| 15 | **Upgrade rollback (windows-latest)** | Same real-package upgrade/failure/rollback flow on Windows. | Passed. |
| 16 | **Release signing smoke (ubuntu-latest)** | Ephemeral ECDSA signing, detached signature/metadata verification, tamper rejection and unsigned marker. | Passed. |
| 17 | **Release signing smoke (windows-latest)** | Same smoke flow plus Authenticode signer/certificate checks with ephemeral test certificate. | Passed. |
| 18 | **SBOM and licence inventory** | Generate software bill of materials and third-party licence evidence from locked dependencies. | Passed. |

Additional process assets exist outside the eighteen pull-request checks:

- **Nightly maintainability review** updates one rolling report issue; findings
  do not fail the build, but script or report errors do.
- **Weekly review cycle** opens and checks review tracking issues. These two
  workflows show an operating review cadence, not only one-time setup.
- **Pinned dependency sets:** hashed requirements for runtime, MCP, CI and audit;
  deterministic NuGet lock files; npm lock file and an override for a patched
  transitive package.
- **Independent review rule:** `AGENTS.md` requires an independent
  `freebuff-auditor` review of every diff before commit, push or merge, plus
  branch-from-main, pull request, required checks and squash merge. This is an
  operating rule, not a GitHub gate; the ruleset does not require an approving
  review.
- **Documentation, coverage and supply-chain verification:** OpenAPI drift and
  generated TypeScript/C# client drift checks verify API contracts.
  `scripts/check_integration_docs.py` and `scripts/check_docs_links.py` run in
  Python tests, and `scripts/check_shipped_catalog.py` runs in Package build.
  Coverage baselines (recorded Python 88.02%, .NET 84.79%, UI 82.86%) gate each
  measured stack with a 2.0-point tolerance. CI generates SBOM and third-party
  licence evidence; a provenance register and licence terms exist in the repo.
  Prose accuracy beyond links and integration docs still relies on review.
- **Maintainability:** the 2026-12-22 nightly snapshot had 27 active findings;
  all 27 are resolved (#990) with no new baseline entries. The rolling report
  records 34 active findings outside that snapshot in #641 for weekly triage.

### 6.2 Limits of current verification

- The Python skip count varies by OS (8 skipped on Ubuntu, 11 on Windows), and
  the mock/fake engines mean not all runtime behavior is exercised. Live model,
  image, speech and music providers are not in automated suites; provider
  verification hardening and opt-in live acceptance remain open (#975).
- Browser E2E now covers 11 Playwright tests across primary journeys and 3
  automated accessibility tests, but it is not an exhaustive cross-browser or
  full manual accessibility verification. Screen-reader, full keyboard-only and
  200% zoom walks remain open (#974).
- Physical Android and iOS device verification is not automated and remains
  open verification work (#980).
- Coverage reporting is now published and gated (recorded line coverage: Python
  88.02%, .NET 84.79%, UI 82.86%; 2.0-point tolerance), with documented
  exclusions. It measures line coverage only, not every path or live provider
  behavior.
- Some design documents describe target behavior; the presence of a design is
  not verification. This report separates them in §2.
- Audit coverage and consistency guarantees are expanded and documented, but
  optional remote audit runs in the host process, delegated metadata is
  advisory, and dependency audit snapshots change when upstream advisories are
  disclosed; a passing run is not a permanent guarantee.
- No independent penetration test (#971), production signing certificate/trusted
  publisher/trusted timestamp (#979), or physical clean-machine walkthrough
  (#985/#986) is recorded.

### 6.3 Maintainability and technical debt signals

**Positive signals:**

- Small, focused layers with a clear dependency direction and enforced
  architecture ownership tests. The frozen maintainability snapshot is fully
  burned down (27/27), with no new baseline entries.
- Locked dependency graphs and generated API clients checked for drift. Release
  builds treat warnings as errors; CI also gates coverage baselines, SBOM and
  licence evidence, docs/integration links and generated clients.
- High test volume across host, runtime, UI and package boundaries, with 491 UI
  tests and 11 browser E2E tests (including 3 automated accessibility tests).
  Security tests cover origin checks, CSRF, scopes, rate limits, pairing expiry,
  remote audit and path escape.
- Clear design records with alternatives and explicit limitations; the rolling
  nightly report tracks 34 active findings outside the frozen snapshot in #641.
- CI exercises the real start-up path, offline MCP acceptance, full-instance
  backup/restore, real-package upgrade/rollback and release-signing smoke on two
  operating systems.

**Debt and concentration risks:**

- `StoryForge.App` remains large: 213 production C# files and 66,857 lines in
  one project. It mixes API endpoints, auth, storage, workflow builder,
  operations routes, audit, settings and diagnostics. `StoryForge.Operations`
  has 46 files and 33,353 lines. The 27 frozen snapshot findings are resolved,
  but the rolling report still records 34 active findings outside that
  snapshot (#641).
- The UI is also large (235 handwritten production files, 42,708 lines, plus a
  23,867-line generated API schema) and has many page components with detailed
  state handling. Component tests and 11 browser E2E journeys are extensive,
  but not exhaustive; manual accessibility walks remain open.
- Some operational and acceptance functions remain CLI/API-only or manual (for
  example verified update check CLI, CLI-only restore with a read-only backup
  panel in Settings, and release-owner signing configuration), which raises
  support and usability cost.
- Document volume is high (76 docs, 26 design documents). Keeping design status
  accurate is itself maintenance work; some documents still describe historical
  target names and gaps.
- Ownership and operational continuity appear concentrated in a single owner.
  Bus factor is a major risk for both maintenance and valuation.
- Provider/media behavior can change outside the repository. Lock files protect
  packages, not external API contracts or model outputs.

### 6.4 Cost to establish an equivalent engineering process

| Process element | Estimated one-time effort | Ongoing effort | Embodied in repo? | Must be recreated or supplied? |
| --- | --- | --- | --- | --- |
| CI workflows and 18 gates | 2.0–3.0 PM | 15%–20% of one release engineer | Workflow file, scripts and checks are committed. | Repository rulesets, secrets, runner accounts, dependency databases, branch protection. |
| Automated test architecture (independent harness, mocks, smoke) | 5.0–7.0 PM | 20%–30% of engineering capacity | Test suites, mocks, fake engines, browser E2E, load/failure tests, coverage baselines and lock files are present. | Live-provider accounts, device lab, external test data, ongoing maintenance. |
| Security and dependency review | 2.5–3.5 PM | Continuous; external audit periodic | Audit service, RBAC/rate-limit tests, remote audit/split-key tests, dependency scripts, security overview and provenance register are present. | External pen test, certifications, security staffing, incident response process. |
| Build, packaging and release gates | 2.0–2.5 PM | 10%–15% of release capacity | Package/install/upgrade/rollback scripts, backup/restore and signing smoke tests are present. | Production signing certificates, trusted publisher/timestamp accounts, artifact storage, update service. |
| Documentation and design records | 2.5–3.5 PM | 5%–10% of engineering capacity | 76 docs, 26 designs, role guides, compatibility/support/handover material, README and component guides. | Review cadence, publishing, support knowledge base, user-facing training. |
| Independent review and branch discipline | Included in coordination | 10%–20% of engineering capacity | `AGENTS.md` defines the rule; recent history shows PR and fix discipline. | Reviewers, time, escalation path, management support. |
| **Indicative total** | **~14–20 PM initial ($280K–$405K realistic)** | **~0.8–1.5 FTE for a 6-person team** | Much of the technical machinery is reusable by a buyer. | Governance, external services and people are not in the repository. |

In the replacement estimate, these costs are already included in the 26.0 PM
  shared assurance overhead (about $520,000). An organization buying the asset
would not need to rebuild the test suites and CI scripts, but it would still
need to recreate the surrounding repository settings, external accounts,
security operations and review staffing.

## 7. Software asset valuation

### 7.1 Replacement cost is not asset value

Replacement cost answers: "What would it cost to build this again?" Asset value
answers: "What would a willing buyer pay for it today?" The two numbers differ
because a buyer can choose not to buy. The buyer can build a smaller alternative,
license a competitor, hire a team, or wait. A pre-revenue codebase also carries
execution risk: it has not proved demand, retention, support cost or a repeatable
sales path.

Three standard approaches help frame the answer:

- **Cost approach:** replacement or reproduction cost, adjusted for obsolescence
  and remaining usefulness. WIPO describes this as most useful for very early
  assets with limited commercial proof, but a baseline with weak predictive
  power for future revenue [S11]. UK guidance warns that cost alone does not
  measure market value [S14].
- **Market approach:** compare with prices paid for similar assets. Because
  StoryForge has no revenue, SaaS revenue multiples do not apply today. Very
  small pre-revenue software sales exist, but they are a different scale and
  usually price near the value of code cleanup and transfer, often under
  $25,000 on broker marketplaces [S16]. Small-sample marketplace data is even
  lower; one 2026 compilation reports closed pre-revenue sales clustering from
  about $500 to $4,500 [S17]. These are directional signals of low negotiating
  power, not direct comparables for a 199,000-line multi-stack codebase.
- **Income approach:** discounted cash flow or relief-from-royalty. With no
  customers, pricing or validated willingness to pay, any revenue forecast would
  be speculation. WIPO notes the income method is most common for IP valuation
  but requires credible future economic benefit [S15]. It is not a reliable
  primary method for this baseline.

### 7.2 Valuation bridge and range

```text
Realistic replacement cost (loaded labor)                 $2.52M
  less buyer alternative-build option / obsolescence     (20%–40%)
  less missing market proof, brand and verification gaps  (20%–50%)
  plus strategic fit of architecture, security and tests  (0%–25%)
                                                        ----------
Asset-only orderly sale range                              $0.50M–$1.50M
Conditional team-inclusive or strategic-buyer upside       up to ~$2.0M+
```

The bridge is illustrative; the discount ranges are not a strict formula. The
ranges overlap because discount factors depend on the buyer. The
**defensible base range is $0.5M–$1.5M**, with a central estimate of about
**$0.8M–$0.9M** (about 32%–36% of realistic replacement cost). The full base
range of $0.5M–$1.5M is about 20%–60% of that replacement cost.
The upper end requires a buyer that values the workflow/agent/audit and
operations stack and can reuse most of it. A strategic buyer that also retains
the founding engineer or team could justify **$1.5M–$2.0M or more** if the
roadmap fits its product; that is a conditional negotiation outcome, not a
market-supported base value.

**Why not value it near replacement cost?**

1. A buyer can reproduce a narrower product for less than the full baseline,
   because it can drop story-specific packages (now archived), media adapters
   and unused enterprise controls.
2. The asset has no customer contracts, recurring revenue, cleared trademark or
   support record; the brand decision retains StoryForge, but formal clearance
   and owner/legal confirmations remain open.
3. Parts of the system are still unverified in production: recorded live
   provider/media acceptance, physical mobile devices, manual accessibility
   walks, independent penetration testing, production code-signing
   certificate/trusted publisher and update status UX.
4. Key-person and maintenance concentration increase transfer risk.
5. AI-assisted development is lowering the cost of generating code. Code volume
   alone is becoming a weaker moat; process, domain fit and customers matter
   more.

### 7.3 Asset value drivers and detractors

| Asset area | Strength | Effect on value |
| --- | --- | --- |
| Source code and architecture | Clear boundaries, three-language stack, modular core, strong contracts. | Positive for technical diligence; value limited by single-host scope and large host project. |
| Declarative workflow system | Portable YAML packages, typed models, 18 step types, snapshots, validation, builder and versioning. | Reusable core asset; more valuable to a workflow/AI product buyer than to a generic acquirer. |
| Business operations layer | Separate `operations.db`, 14 migrations, operations/work items/commitments, rules/triggers, calendars/risk, resources/reservations, integrations/outbox, saved views/reports/exports, full UI and generic MCP tools. | Meaningful expansion for workflow and operations buyers; value limited by reference-only adapters, single-host scope and no customer proof. |
| Organizations, identity, agents and audit | RBAC, scopes, service identities, organization agents, human approvals, hash-chained audit, vault, MCP OAuth. | Strong differentiator for regulated or privacy-sensitive buyers; partly beyond minimum local product needs. |
| Integration capabilities | 21 inference/media definitions, deterministic fakes, provider catalog and vault; operations connections, inbound adapters and action outbox. | Useful for reference integrations and private workflows; still narrow compared with business platforms (no CRM/ERP/payment/calendar connectors). |
| Security and release hardening | Rate limits, expanded audit coverage, optional remote audit with split runtime keys, trust-boundary/security overview, disclosure policy, encrypted full-instance backup/restore, real-package upgrade/rollback, signing hooks and update-check CLI, SBOM/licence and coverage evidence. | Raises buyer confidence and reduces operational gaps; production signing certificate/trusted publisher, independent pentest and live acceptances are still missing. |
| Automated testing and CI | 2,904 primary tests plus 11 browser E2E tests, 18 CI checks, coverage baselines, lock files, drift checks, package smoke, backup/upgrade/signing acceptance. | Lowers buyer integration risk and cost to maintain; adds real transferable value. |
| Documentation and design assets | 76 docs, 26 designs, architecture decisions, role guides, compatibility policy, security overview, provenance register, support/handover drafts. | Helpful onboarding asset; some designs are unbuilt and owner/legal confirmations remain open. |
| Technical maturity and extensibility | Strong local security, process discipline, browser E2E/automation, backup/recovery and release hardening. | Positive, but cloud multi-tenancy, SSO/SCIM, billing, HA, production signing and connectors are absent or incomplete. |
| Market position and brand | Brand retained StoryForge; user-visible legacy naming cleaned; historical compatibility identifiers remain; formal clearance is a legal follow-up. | Removes immediate naming ambiguity; legal clearance, market proof and customer validation remain. |
| Commercial proof | No customers, revenue, retention or reference cases. | Main reason value is far below replacement cost. |
| Verification gaps | Fake effect/video engines, no recorded live provider/media acceptance, no physical mobile device acceptance, no manual accessibility walks, no independent pentest, no production signing cert/trusted publisher, manual CLI update check only. | Adds buyer diligence and remediation cost; browser E2E, backup/restore, upgrade/rollback and signing hooks are now verified. |

### 7.4 Diligence risks that can reduce value

- **Code provenance and licensing:** the repository now has a proprietary
  licence, contribution/IP terms, provenance register and SBOM/licence
  inventory. Owner/legal licence confirmations, the copyright holder's legal
  name, native pinning source origin and final package metadata remain open
  (#997); this is not a legal opinion.
- **Key person:** knowledge concentration in one owner creates delivery and
  support risk. A buyer may require a transition period or team retention.
- **Architecture fit:** a cloud-first buyer would need substantial work to add
  multi-tenancy, object storage, horizontal workers, billing and enterprise
  identity. A local-first or private-cloud buyer would need less.
- **Security claims:** rate limits, remote audit, trust-boundary docs and
  expanded tests improve the evidence, but there is no external penetration
  test (#971), production signing certificate/trusted publisher (#979), manual
  accessibility sign-off (#974), SOC 2 report or ISO certification. Enterprise
  buyers will discount unverified claims.
- **Data and backup limitations:** encrypted full-instance backup/restore now
  covers the databases, projects, certificates, vault and audit with schedule,
  retention, read-only status and CI restore drills. Partial Settings host
  backup remains unencrypted and narrower, project backup remains scoped,
  restore is manual/CLI-only, and moving a vault to another OS user/machine
  requires the vault export/import CLI.
- **Dependency and external API risk:** provider APIs and model behavior change
  outside the repository. Locked packages do not lock remote services.

**Asset valuation conclusion:** the software is   a credible technical asset with
an estimated pre-revenue asset value of **$0.5M–$1.5M**, most likely near
**$0.8M–$0.9M** in an orderly asset sale. The range is unchanged from revision
2: added hardening reduces specific diligence risk, but market proof, formal
brand clearance, independent penetration testing and production signing/live
acceptance remain absent. The current value as a going concern
without customers or revenue is effectively nominal. Upside depends on finding
a strategic buyer with matching roadmap and retaining key expertise.

## 8. Commercial platform valuation

### 8.1 Market context

Third-party analysts describe large, growing but differently defined markets.
Their numbers are not additive and should not be treated as an obtainable
market for StoryForge. No market-capture percentage is assumed in this report.

| Market category | Third-party estimate | Definition and caution | Relevance to StoryForge |
| --- | --- | --- | --- |
| Workflow automation | **$23.77B (2025)**, **$26.01B (2026)**, **$40.77B (2031)**, 9.41% CAGR 2026–31 [S18] | Software and services to design, run, monitor and improve workflows; excludes pure outsourcing and hardware. Page vintage is not clearly dated; treat as directional. | Direct category, but broad horizontal competitors and connector depth dominate. |
| Integration platform as a service (iPaaS) | **$12.9B (2025)**, **$15.9B (2026)**, **$55.5B (2033)**, 19.6% CAGR 2026–33 [S19] | Vendor-managed integration and data-flow platform. Page dated June 2026. | Adjacent. StoryForge has no broad business connector catalog today. |
| Low-code application development | **$34.7B (2024)**, **$91.8B (2034)**, 11.6% CAGR 2025–34 [S20] | Visual application development, broader than workflow. Page dated June 2025. | Partial. The workflow builder is low-code, but it does not build arbitrary data applications. |
| Enterprise agentic AI | **$2.6B (2024)**, **$5.3B (2026)**, **$24.5B (2030)**, 46.2% CAGR 2025–30 [S21] | Enterprise agent software, not all workflow tools with AI features. Page dated April 2025. | Adjacent and fast-growing. StoryForge has agent identities and MCP but no autonomous agent runtime. |

### 8.2 Competitive landscape

Public-company revenue figures below are company-wide, not automation-product
revenue. Private valuations are dated marks, not audited current values.

| Company | Category and evidence | Relevance and comparison |
| --- | --- | --- |
| ServiceNow | Enterprise workflow/ITSM; FY2025 revenue **$13.278B**, up 21% [S22]. | Enterprise scale, deep ITSM/HR/security workflows, large partner and integration ecosystem. Hard to displace in large enterprises. |
| Salesforce | CRM and enterprise application platform; FY2026 revenue **$41.525B** [S23]. | Owns customer data and workflow inside CRM; extensive AppExchange. Not a direct local-first substitute but sets enterprise expectations. |
| Microsoft Power Automate | Workflow/RPA inside Power Platform; published Premium **$15/user/month** and Process **$150/bot/month** (annual billing) [S36]. | Bundled with Microsoft 365 and Azure; strong distribution and enterprise identity. Pricing reference for seat and bot models. |
| n8n | Workflow and AI orchestration; **$180M Series C at $2.5B** in October 2025 [S30]; SAP strategic investment at a **$5.2B** valuation in May 2026 (reported as a secondary share sale) [S31]. | Closest workflow-centric competitor; n8n is source-available under a fair-code license rather than a traditional open-source license. Pricing by workflow executions with unlimited users [S32]; enterprise SSO/RBAC features [S33]. Strong developer community and integrations. Private revenue is not disclosed. |
| Zapier | Horizontal app/workflow automation; company cites **$5B** valuation from 2021 [S27]; published Pro pricing is **$19.99/month billed annually for 750 tasks** [S28]; Sacra estimated about **$310M ARR** at end-2023 [S29]. | Massive integration catalog and low-friction SaaS adoption. StoryForge cannot match connector breadth near term. |
| Make (Celonis) | Visual iPaaS owned by Celonis; pricing in credits and enterprise SSO/audit features [S37], [S38]. | Strong visual builder and enterprise integrations; owned by a larger process-mining vendor. |
| Camunda | Process orchestration/BPM; ARR **nearing $200M** in August 2026 and NRR above 120% (company-reported) [S34]; self-managed and cloud options [S35]. | Strong developer-oriented process engine, BPM standards and enterprise deployments. Competes for technical workflow credibility. |
| UiPath | RPA and agentic automation; FY2026 revenue **$1.611B**, up 13% [S24]. | Dominates attended/unattended desktop and enterprise automation; broad governance and certification story. |
| monday.com | Work management and automation; FY2025 revenue **$1.232B**, up 27% [S25]; seat plans with automation action limits [S40]. | Strong user experience, work management and no-code adoption; less focused on deterministic AI content pipelines and audit-heavy local deployment. |
| Asana | Work management; FY2026 revenue **$790.8M**, up 9% [S26]; seat tiers starting at **$10.99/user/month** annual [S39]. | Adjacent work-management competitor; shows per-seat pricing pressure and the importance of integrations. |
| Retool | Internal app and workflow builder; cloud platform with user and workflow pricing [S42]. | Competes for “build internal tools/workflows quickly” buyers; stronger app-building and database access. |
| LangChain | Agent/LLM application framework; **$300M Series C at $3B** in November 2026 [S43]. | Shows investor appetite for agent infrastructure. It is a developer framework, not a direct local-first workflow operations product, but it shapes buyer expectations around agents. |

### 8.3 Positioning and differentiation

StoryForge should not enter as a broad horizontal iPaaS or enterprise workflow
suite. It lacks the connector catalog, cloud scale, enterprise identity,
certifications and sales capacity for that fight. A narrower position fits the
implemented product better:

> **Private, auditable, deterministic AI workflow and content operations for
> teams that need traceability, human control and local data ownership.**

The strongest technical differentiators are:

- **Deterministic declarative packages** with validated step contracts, content
  snapshots and no executable code inside packages.
- **Traceable outputs:** content-addressed artifacts, lineage, review,
  revisions, QA gates and export lineage.
- **Human approval as a first-class workflow step,** including change-request
  rounds; agents cannot approve.
- **Organization-level agents with narrow scopes and attribution,** plus RBAC,
  service identities and human-only gates.
- **Independent audit and private deployment:** hash-chained `audit.db`, local
  data directory, encrypted vault, TLS, device pinning and self-hosting.
- **MCP and OAuth integration** without bypassing host authorization.
- **Engineering discipline:** strong automated tests, CI drift checks,
  dependency gates and design documentation.

Weaknesses relative to competitors include:

- No broad connector ecosystem (CRM, ERP, email, calendars, databases, SaaS
  apps), no marketplace and only five default workflow packages (plus two
  archived story packages).
- No cloud multi-tenancy, horizontal scaling, multi-runtime execution or
  high-availability design; runs are sequential per host.
- No enterprise SSO/SAML/OIDC or SCIM for the application, no compliance
  certifications, no support organization and no SLA.
- No billing, usage metering, license enforcement or customer portal.
- Brand is retained (StoryForge) with user-visible naming cleaned and
  compatibility identifiers preserved; formal trademark clearance is a legal
  follow-up.
- Live media, physical mobile, manual accessibility, production signing/update
  UX and independent security validation are not fully completed.
- No customer case studies, pricing validation or sales channel.

The completed business operations layer moves StoryForge toward broader business
process orchestration. That is a larger market with different competitors; the
layer strengthens the horizontal workflow story, and revision 3 hardening
improves operational diligence, but it still needs customer validation,
production connectors and enterprise readiness.

### 8.4 Customer segments

| Segment | Fit today | Needs before a paid deal | Main barriers |
| --- | --- | --- | --- |
| Media, content and creative teams | **High for workflow structure and review**, medium for full production; story packages are archived out of the default distribution. | Real effect/video engines, recorded live image/speech/music acceptance, production signing/trusted publisher, templates, support. | Small budgets, variable production needs, competition from Adobe/creative tools and point AI tools. |
| Privacy-sensitive teams (legal, healthcare admin, finance, internal AI operations) | **Medium-high for local deployment, RBAC, audit and encrypted backup/recovery.** | SSO, compliance evidence, independent penetration test, retention policy and backup ownership, support/SLA. | Procurement and certification requirements; long sales cycles. |
| Mid-market IT and automation teams | **Medium.** | Connectors, cloud or managed deployment, SSO/SCIM, production signing/update UX, HA, observability, vendor support. | Incumbents (Microsoft, ServiceNow, n8n, Camunda, Make, Zapier) and integration breadth. |
| Vertical software vendors and system integrators | **Medium-high for embedding the engine and builder.** | Embedding SDK/licensing terms, multi-tenant or per-tenant packaging, stable API/version policy, white-label brand, support. | Current product is a host application, not a packaged engine SDK; partner motion is unproven. |
| General business operations buyers | **Low-medium today; operations layer and general workflows are implemented, but market proof is absent.** | Workflow templates, reference integrations, reporting, production connectors, production signing/update UX and enterprise controls. | Early product with no customers; competitors are established; production connectors and enterprise controls are incomplete. |

### 8.5 Pricing and deployment models

| Model | Market examples | Fit for StoryForge |
| --- | --- | --- |
| Task/execution usage | Zapier tasks from $19.99/month annual for 750 tasks [S28]; n8n charges by monthly workflow executions with unlimited users [S32]; Make uses credits [S37]. | Later for a hosted service. Hard to enforce on self-hosted local installs without metering and telemetry. |
| Per user or seat | Power Automate Premium $15/user/month annual [S36]; Asana Starter $10.99/user/month annual [S39]; monday.com seat plans [S40]. | Simple for self-hosted team licenses. May undervalue heavy agent/automation use and overcharge occasional reviewers. |
| Per bot/process | Power Automate Process $150/bot/month annual [S36]. | Possible for managed automation workers, not aligned with current single-host packaging. |
| Enterprise subscription or self-managed license | Camunda offers self-managed deployments [S35]; UiPath lists enterprise plans by sales quote [S55]; Workato offers private-cloud deployment [S41]. | Most realistic initial model: annual team/enterprise license plus paid support and upgrade services. |

**Recommended initial commercial model (hypothesis, not validated):** annual
self-hosted team license with a base tier plus paid support, and an enterprise
tier for SSO, audit/export, priority fixes and deployment help. Usage-based
cloud pricing can follow only after a managed multi-tenant service, billing and
metering exist. The Scenario B assumptions in §9 use **$8,000–$15,000 ACV** as an
explicit planning assumption, not as an observed market price.

### 8.6 Deployment models and enterprise requirements

| Deployment model | Current state | Commercial implication |
| --- | --- | --- |
| Local desktop / LAN host | **Implemented and verified.** Default local owner or Network mode with TLS, browser and Capacitor clients. | Strong privacy story; limited to one host and local network. |
| Self-managed server | **Partially verified.** Network mode can run headless; encrypted full-instance backup/restore, scheduling and CI upgrade/rollback exist; supervision, firewall and certificate renewal are operator tasks. | Fits private-cloud and regulated buyers; needs production signing/trusted publisher, update UX, clean-machine validation and support. |
| Host + remote Python runtime | **Partially verified.** HTTPS runtime with split inference/admin keys, trusted certificate and optional authenticated remote audit listener; production remote deployment validation remains. | Useful for GPU or separate runtime hosts; multiple runtimes and deployment-specific acceptance remain. |
| Cloud multi-tenant SaaS | **Not implemented.** Single host owns one data directory; no cloud tenancy, billing or horizontal workers. | Required for low-friction self-serve growth; significant new architecture and operating cost. |
| Air-gapped / highly restricted network | **Partial.** Local-first, bundled runtime, encrypted backup/restore and upgrade/rollback drills help; builds are unsigned unless the release owner supplies credentials, and provider access may be unavailable. | Attractive niche; requires production signing/trusted publisher, offline licensing/updates and support processes. |

| Enterprise requirement | StoryForge status | Gap to typical enterprise purchase |
| --- | --- | --- |
| Role-based access control | **Implemented:** organization and project roles, scopes, service identities, agents. | Mature, but no custom role builder or external policy engine. |
| SSO/SAML/OIDC and SCIM for users | **Absent** for the application; MCP has OAuth 2.1/PKCE. Local users and password login exist. | Required for most mid-size and enterprise buyers; also needs group-to-role mapping and provisioning. |
| Audit, logging and export | **Strong:** hash-chained audit, scoped audit tokens, export, diagnostics, expanded coverage and optional authenticated remote audit listener. | Needs SIEM/log streaming, external retention and review of documented limits (host-process listener, advisory delegation). |
| Data residency and isolation | **Strong fit:** self-hosted data and local storage. | Cloud option would need region tenancy and data processing terms. |
| Encryption and secrets | **Implemented:** encrypted runtime vault, TLS, token hashing, secret redaction, split runtime keys, passphrase-encrypted full-instance backup. | Needs external key management/rotation documentation and independent security validation. |
| High availability and scale | **Absent:** one host, one data directory, sequential runs. Scheduled backups and CI restore drills exist, but not HA/failover. | Enterprises expect HA, recovery targets/SLA and scale testing. |
| Backup and disaster recovery | **Improved:** encrypted full-instance backup/restore with schedule/retention, read-only Settings status, diagnostics and CI clean-instance drills on two OS; partial host and project backups remain narrower. | Needs documented RPO/RTO, off-host/offline storage, clean-machine restore validation and support ownership. |
| Compliance certifications | **None verified:** no SOC 2, ISO 27001, HIPAA or similar report. | Blocks many regulated buyers; requires sustained audit effort and cost. |
| Rate limiting and abuse controls | **Implemented:** general `/api` limiter plus persistent login/pairing limits, MCP and inbound limits; general buckets are in-memory per host process. | Hosted or internet-facing deployment would still need distributed quotas, WAF/DDoS protection and hardening. |
| Support, SLA and release cadence | **Partial:** signing hooks, CI signing smoke, manual verified update-check CLI and CI upgrade/rollback exist; no support team/SLA, production certificate/trusted publisher/timestamp, Settings/diagnostics update card or automatic update. | Required for paid team/enterprise contracts; production signing, update UX and support ownership remain (#979). |
| Billing, metering and licensing | **Absent.** | Needed for commercial packaging and usage-based pricing. |

### 8.7 Adoption barriers, advantages and commercial conclusion

**Barriers to adoption:** missing connectors and marketplace; installed-base
advantage of Microsoft/ServiceNow/Zapier/n8n; privacy-first local deployment is
also harder for buyers who expect a browser SaaS link; production
signing/trusted publisher and update UX gaps; manual accessibility, handover
and legal confirmations still open; lack of SSO/compliance/support; small team
and vendor-risk concerns; need to prove live provider/media output quality and
physical mobile behaviour; switching cost from incumbent work-management tools.

**Potential advantages:** deterministic and auditable AI workflows, strong
security isolation and audit, local/private deployment, human approval gates,
org-level agents without an uncontrolled autonomous loop, MCP integration,
strong automated verification including browser E2E and durable backup/recovery,
and a reusable workflow builder. These advantages matter most to buyers with
sensitivity to data location, reproducibility or review evidence.

**Current commercial value:** without customers, revenue or a validated pricing
model, enterprise value as an operating business is effectively **$0** in a
market-based sense. The platform has option value if the owner funds a focused
product launch. The largest value creation levers, in order, are: (1) formal
brand clearance and a sharp initial buyer segment, (2) 5–10 reference customers
with repeatable pricing, (3) live provider/media acceptance, production signing
and an independent security assessment, and (4) enterprise controls such as SSO,
support and compliance evidence.

## 9. Commercial scenarios

The three scenarios are deliberately different kinds of value. Scenario A is a
technology asset sale today. Scenario B assumes a small, early commercial
product. Scenario C assumes a mature platform with recurring revenue. Only the
first is close to the current state; B and C are projections.

### 9.1 Scenario summary

| Item | A: Technology asset | B: Early commercial product | C: Established commercial platform |
| --- | --- | --- | --- |
| Valuation range | **$0.5M–$1.5M** (central $0.8M–$0.9M) | **$0.6M–$1.7M** (central about $1.0M) | **$18M–$55M** (central $25M–$40M) |
| Evidence level | Cost/market evidence, buyer-dependent | Mostly speculative operating assumptions with market multiples | Highly speculative; depends on scale, retention and capital |
| Revenue assumption | $0 | **$0.16M–$0.45M ARR** | **$5M–$10M ARR** |
| Customer assumption | None | 20–30 paying customers, ACV $8K–$15K | 100–250+ customers or mixed enterprise base |
| Required maturity | Current repository plus clean diligence, legal/brand clearance and production signing | Production-hardened, production-signed, supported, licensed product with references | Repeatable sales, enterprise readiness, compliance, support and ecosystem |
| Main risks | No market proof, alternative build, key person, IP diligence | Churn, support load, long sales cycles, competition, capital shortage | Incumbents, open-source alternatives, AI disruption, security incident, multiple compression |

### 9.2 Scenario A: Technology asset

**What is sold:** source code, architecture, tests, documentation, workflow
packages, integration catalog and design assets. The buyer may or may not hire
the owner or team. No customer contracts, revenue or brand goodwill are
included.

| Item | Assessment |
| --- | --- |
| Estimated valuation range | **$0.5M–$1.5M**; central **$0.8M–$0.9M** for an asset-only orderly sale. Strategic team-inclusive case could reach **$1.5M–$2.0M+** if a specific buyer values the roadmap and retains key expertise. |
| Basis | Risk-adjusted cost approach and small pre-revenue market evidence. No revenue multiple applies. See §7. |
| Likely buyer profiles | (1) Workflow/AI orchestration vendor adding deterministic local execution, audit and human-approval features; (2) media/AI content tooling vendor adding review, QA and lineage; (3) systems integrator or consultancy wanting a private deployment platform; (4) enterprise IT/private-cloud vendor needing an auditable AI workflow engine; (5) acqui-hire that values the engineering process and team. |
| Required product maturity | Current codebase after owner/legal licence and provenance confirmations (#997), passing tests, dependency audit/SBOM, production-signed release or clear signing plan (#979), demo scripts, architecture overview, known-limitations list and a shortlist of integration gaps. StoryForge is retained; formal clearance is a follow-up. |
| Customer adoption assumptions | None. |
| Revenue assumptions | None. |
| Operating cost considerations | Low maintenance if the owner retains it; buyer absorbs integration and support costs. Maintenance is not free: dependencies, provider APIs and security patches continue. |
| Major risks | Buyer can build a narrower alternative; no revenue proof; key-person dependence; code provenance/licence diligence; hidden verification gaps (live provider/media, physical mobile, manual accessibility, independent penetration test, production signing/update UX); brand clearance/legal confirmations; technology obsolescence. |
| Milestones to reach the scenario | (1) Complete licence/provenance/owner confirmations (#997) and formal brand-clearance review; (2) reproducible build and production-signed demo package (or verified signing credentials); (3) a clear capability and gap memo; (4) target buyer shortlist and outreach; (5) technical due diligence and negotiated asset purchase or team-inclusive deal. |

### 9.3 Scenario B: Early commercial product

**Assumptions (explicit and speculative):** StoryForge launches a supported,
signed self-hosted team/enterprise edition 18–24 months after this baseline.
It sells to a focused niche such as private AI content operations or audit-heavy
workflow teams. Pricing is an annual license plus support, not usage-based
cloud billing.

| Item | Assumption |
| --- | --- |
| Valuation range | **$0.6M–$1.7M**, central about **$1.0M** |
| Customer assumptions | 20–30 paying customers after 12–18 months of selling; small team and mid-market mix; 3–5 referenceable customers. |
| Pricing and revenue | ACV **$8,000–$15,000**; at 20–30 customers, ARR is **$0.16M–$0.45M**; gross margin about 75%–80% before allocating all engineering. |
| Operating costs | 3–5 FTE for engineering, support and sales/GTM at about **$180K–$220K fully loaded per FTE** (a lean small-company blend within the report's loaded range): roughly **$0.54M–$1.10M per year** for payroll and overhead, plus modest tools, travel and marketing. Likely cash-negative while building the product; the owner may subsidize it or take lower cash compensation. |
| Valuation method | Small private SaaS evidence: EV/revenue for deals under $5M has a median near **2.6x** (pooled multi-year, small sample; quartiles 1.7x–5.8x) [S45]. FE International describes 2026 private SaaS broadly at 2x–7x ARR and sub-$5M businesses as usually priced on SDE/profit, with **2.5x–4x SDE** under $1M ARR [S47]. Acquire.com reports a median profit multiple near **3.9x** and typical guidance of 1x–3x revenue for small businesses [S48]. |
| Valuation arithmetic | $0.16M–$0.45M revenue × 1.7x–2.6x ≈ **$0.27M–$1.17M**. If the business reaches positive owner earnings of $100K–$200K, a 2.5x–4x SDE range gives **$0.25M–$0.80M**. The planning range **$0.6M–$1.7M** rounds and blends these methods and the larger implemented IP base; the upper half reflects an asset-only base of about $0.5M–$1.5M before customer proof, so it requires validated revenue and retention and approaches the revenue-multiple high case. Stronger growth could support 3x+ revenue, but that is not the base case. |
| Required product maturity | Production-signed installers and verified update flow; support process; license and billing; independent penetration test (#971); reliable live provider/media validation (#975); onboarding docs and templates; at least one enterprise control set (SSO or audit export); brand clearance and website. |
| Major risks | Low willingness to pay; churn above 3% monthly; long sales cycles; support burden on a small team; incumbent competition and free tiers; single-founder/key-person risk; running out of cash before repeatable sales; scope creep toward the much larger operations platform. |
| Milestones | (1) Brand clearance/website and target segment; (2) production-hardened GA with production-signed package and verified update flow; (3) first 5 paying customers; (4) $100K ARR; (5) $250K–$400K ARR with measured retention and gross margin; (6) repeatable sales motion and support model. |

**Evidence vs projection:** the market multiples are third-party evidence.
Customer count, ACV, retention and operating costs are planning assumptions,
not observed results. If the product cannot reach 5–10 paying customers with
clear renewal intent, the realistic outcome is closer to Scenario A than B.

### 9.4 Scenario C: Established commercial platform

**Assumptions (highly speculative):** after 3–5+ years, StoryForge has a
defensible position in private/auditable AI workflow or a related operational
niche. It has a repeatable sales motion, enterprise features, compliance
readiness and a support organization. This scenario assumes substantial
additional capital and hiring that do not exist today.

| Item | Assumption |
| --- | --- |
| Valuation range | **$18M–$55M**, central **$25M–$40M** |
| Customer and retention assumptions | 100–250+ customers with mixed self-hosted enterprise and managed cloud; net revenue retention **105%–115%**; gross retention above 90%. Benchmark medians for context: private SaaS NRR 101%, GRR 91% [S50]; 2026 survey medians NRR 102%, GRR 84%, gross margin 80%, Rule of 40 25% [S49]. StoryForge must beat these medians to earn a premium. |
| Revenue and margins | **$5M–$10M ARR**, gross margin about 78%–82%, Rule of 40 roughly 20%–40%, diversified customer base with no dominant customer. |
| Operating costs | Team of roughly **20–30 FTE** at a blended loaded cost of about **$160K–$210K per FTE**: approximately **$3.2M–$6.3M per year**, plus other operating costs (sales programs, cloud/tools, legal/audit) of about **$0.7M–$1.5M**. Total operating cost is about **$3.9M–$7.8M**, consistent with 78%–82% gross margin at $5M–$10M ARR and roughly break-even to mid-teens EBITDA margin in a balanced case; growth investment can produce negative margins. Requires multi-million-dollar working capital; exact capital need depends on growth rate. |
| Valuation methods | (1) ARR multiple: FE International reports **3.5x–5.5x ARR** for $5M–$10M ARR and 5x–7x for $20M+ ARR in 2026 [S47]. Aventis reports median **4.5x EV/revenue** across 274 private SaaS deals, a middle half of **2.6x–7.2x**, and **3.3x** median for deals under $50M [S45]. SEG reports 2Q26 median **4.0x** and average **6.2x**, with 75% of disclosed outcomes below 5.0x [S44]. Kroll reports a strategic median **6.0x revenue** and public SaaS EV/NTM revenue median **3.3x** in mid-2026 [S46]. (2) EBITDA cross-check: Aventis median **16.7x EV/EBITDA** (middle half 10x–26.2x) for profitable SaaS [S45]; only meaningful with real positive EBITDA; at a 5%–10% EBITDA margin on $5M–$10M ARR ($0.25M–$1.0M EBITDA), the 16.7x median implies roughly $4M–$17M, so near break-even the ARR multiple is primary. (3) Public comparables in late December 2026 were volatile: ServiceNow about 5.4–6.2x EV/sales, monday.com about 1.3x, Asana about 2.0x and UiPath about 2.0x [S51]–[S54]. |
| Valuation arithmetic | $5M ARR × 3.5x–5.5x = **$17.5M–$27.5M**. $10M ARR × 3.5x–5.5x = **$35M–$55M**. At $7.5M ARR and 4x–5x = **$30M–$37.5M**. Central range **$25M–$40M** is an assumption-weighted midpoint, not a forecast. |
| Required product maturity | Enterprise SSO/SAML/OIDC and SCIM; managed cloud or validated enterprise self-hosted offering; SOC 2 Type II or equivalent security evidence; signed builds and updates; HA/backup/DR; monitoring and support SLA; partner/integration ecosystem; repeatable sales playbook; strong customer references; approved brand and legal structure. |
| Major risks | Incumbents bundle automation with existing enterprise agreements; n8n and other source-available or open-source self-hosted options pressure price; AI model providers move into workflow features; a security or data-loss incident could damage trust; churn in a crowded market; high cost of enterprise sales and compliance; dependence on key people; market multiple compression (public SaaS valuations fell sharply in 2026); the market may not reward another horizontal workflow platform. |
| Milestones to reach the scenario | (1) Product-market fit in one segment with measured retention; (2) $1M ARR; (3) enterprise feature set and compliance audit; (4) $5M ARR with repeatable sales; (5) international/support capability; (6) $10M ARR with strong NRR, gross margin and Rule of 40; (7) strategic or financial exit discussion. |

**Reality check:** Scenario C value does not come from the current codebase
alone. It comes from customers, revenue, retention, brand, sales execution and
trust. A buyer will not pay full replacement cost for a pre-revenue asset, and
Scenario C is impossible without substantial capital, hiring and market
validation. The weighted current expected value is far below the headline
Scenario C range.

## 10. Remaining development and 1.0 readiness

### 10.1 Readiness against intended 1.0 areas

This assessment uses the target v1 architecture in `docs/design/architecture.md`
as the reference for intended 1.0 scope. Its phase table records Phases 0, 2, 3
and 4 done, and Phases 1, 5, 6 and 8 partial; target-architecture Phase 7 (full episode
production) remains planned and is outside agreed core 1.0 per #989, separate
from the completed milestone 12 operations Phase 7. The first table summarizes
verified status by 1.0 area; the second allocates each open issue once so shared
work is not double-counted.

| 1.0 area | Current status at revision 3 |
| --- | --- |
| Complete workflow builder | **Strong, minor acceptance gaps:** templates, drafts, all sections, validation, test runs, publish, versions, import/export, org scoping, authoring guide, usability fixes, 491 UI tests and 11 browser E2E tests (including 3 accessibility tests). Open acceptance: #974, #975, #985. |
| Organizations | **Mostly complete:** organizations, members, invitations, roles, ownership transfer, active-org isolation, agents UI, service-identity management UI, onboarding/lifecycle/recovery UX. Open acceptance: #985, #986. |
| Declarative workflow execution | **Complete for validated paths:** run durability, leases, approvals, retries, batches, artifacts, review/QA; reliability load/failure/restart tests; expanded audit coverage and remote audit with split keys; general API rate limiting. Open: #975. |
| General-purpose workflows | **Engine is generic; content is broader:** 18 step types, five default packages, authoring guide and onboarding/research/evaluate/`statement-of-work` examples; two story packages archived. Open: #975 (live acceptance). |
| Security and authorization | **Strong foundation:** RBAC, scopes, agents, TLS, pairing, audit, vault, rate limits, remote audit/key split, trust-boundary docs, security overview, disclosure policy; dependency audits pass. Open: #971, #979. |
| Operational reliability | **Stronger core:** restart recovery, leases, package smoke; encrypted full-instance backup/restore with schedule/retention; real-package upgrade/rollback CI; load/failure report; signing hooks and verified update-check CLI. Open: #979, #980, #985. |
| Documentation and UI quality | **Strong volume and evidence:** 76 docs, 26 designs, role guides, compat/changelog/handover/support drafts, brand decision, provenance register; 491 UI tests and 11 browser E2E tests (including 3 accessibility tests); maintainability 27/27 snapshot resolved. Open: #974, #985, #986; external/legal #997; optional #998. |
| Business operations (M12) | **Complete through Phase 7:** operations kernel, work items, commitments, rules/triggers, calendars/risk, resources/reservations, integrations, saved views/reports/exports, operations UI, 12 permissions, generic MCP tools, browser E2E and hardening proofs. Production connectors, live vendor acceptance, cloud/multi-tenancy and optional post-M12 hardening (4–8 PM) remain out of core. |

**Open-issue allocation for core 1.0 readiness (each issue counted once):**

| Open issue | 1.0 area | Remaining outcome required | Effort (PM) |
| --- | --- | --- | ---: |
| #971 | Security | Independent penetration test and remediation of verified findings; external tester fee excluded. | 1.5–2.5 |
| #974 | Documentation and UI | Manual screen-reader, full keyboard-only and 200% zoom walks; fix findings. | 1.0–1.5 |
| #975 | Declarative execution | Provider verification hardening and recorded opt-in live provider/media acceptance. | 2.0–3.0 |
| #979 | Operational reliability | Production signing certificate/trusted publisher/trusted timestamp, update status UI/diagnostics/background decision and verified update-flow closure. | 1.5–2.5 |
| #980 | Operational reliability (mobile) | Physical Android and iOS verification and fixes. | 0.5–1.0 |
| #985 | Documentation and UI | Clean-environment guide walkthrough and final docs acceptance. | 1.5–2.5 |
| #986 | Documentation and UI (handover) | Second-reviewer clean walkthrough, named backup maintainers/alternate admin and owner account confirmations. | 1.0–1.5 |
| **Core 1.0 readiness subtotal** | | | **9.0–14.5** |

The ranges retain the roadmap's open-issue planning envelopes: delivered
portions of #974, #979, #985 and #986 are inside those issues, but the range
stays until each issue closes because verification or acceptance can still
surface follow-up work. #997 (owner/legal licence and provenance confirmations
plus remaining metadata edits) is external/legal work with small
post-confirmation engineering updates and is excluded from core engineering PM.
#998 (optional About attribution surface, about 0.1–0.3 PM) is optional and
excluded from the core subtotal.

> Decision update (2026-12-23, #989): the owner selected Option 3. The
> conditional items below stay outside core 1.0 and are not funded unless a
> separate future decision reverses this. Conditional effort ranges remain the
> Revision 2 estimates; core 1.0 remaining effort above reflects open issues at
> revision 3.

**Conditional target-v1 items (only if the story-production scope stays in 1.0):**

| Conditional scope | Status | Effort (PM) |
| --- | --- | ---: |
| Phase 1 remaining story-domain routes and UI: project hierarchy, context, story bible, characters, canon, review inbox, QA continuity route. | Not built. Routes are named in the target design; data model and UI need design and tests. | 6.0–10.0 |
| Phase 6/7 real effect and generative video engines, plus a full episode run against real engines. | Fake engines only; real image, speech and music adapters exist. Full episode production is planned. | 6.0–10.0 |
| **Conditional subtotal** | | **12.0–20.0** |

**Total remaining 1.0 investment:**

| Scope choice | Productive PM | Loaded cost at $20,000/PM | Indicative calendar with 3–4 FTE |
| --- | ---: | ---: | --- |
| Core 1.0 readiness only | **9.0–14.5 PM** | **$0.18M–$0.29M** | 3–5 months |
| Full target v1 including story-domain and media items | **21.0–34.5 PM** | **$0.42M–$0.69M** | 6–10 months |

Confidence is **medium-low** because several items depend on external
access and test results. This estimate includes product/release engineering and
penetration-test remediation effort but excludes the external footprint and
fees (independent tester, production certificate/trusted publisher, physical
devices, provider credentials and live runs, legal/trademark work) and
enterprise features needed for a commercial launch (SSO/SCIM, billing,
compliance audit, managed cloud, support organization); those belong to a
commercial readiness program.

### 10.2 Business operations milestone 12 status

Milestone 12 business operations are **implemented**, not a future expansion.
Phases 0–7 are complete at commit `9b7c242`; the design and gate decisions are
in `docs/design/business-operations-layer.md` and
`docs/design/business-operations-phase0-decisions.md`.

| Phase | Delivered scope | Evidence and remaining limits |
| --- | --- | --- |
| 0. Decisions and thin proof | Gate decisions for visibility, UI, saved views, exports, MCP and hardening. | Recorded in the decision record; no separate proof code. |
| 1. Operations and work items | `operations.db` migrations 1–4; operations, records, commitments, teams, queues, work items, decisions, links, timeline, today/overdue views and Phase 1 permissions/audit. | Host, store and UI tests pass; definitions UI is read-only with explicit sample import. |
| 2. Workflow linkage and approval bridge | Durable run request outbox, observation/inbox, reconciliation, completion criteria, evidence links and linked-run visibility. | Tests pass with fake adapter; approval authority stays in existing workflow approvals. |
| 3. Events, rules and time triggers | Business events, closed rule catalogue, triggers, automation identity, retries, failure visibility and exception work items. | Tests pass; rule editor is not general-purpose and production event sources are limited. |
| 4. Calendars and commitment risk | Organization time zone, calendars, DST handling, commitment risk/breach policies and attention views with `asOf`. | Tests cover DST, calendars and risk; holiday data is manual. |
| 5. Resources and reservations | Resource types/resources, availability, reservation sets, holds/confirm/move/cancel/fulfill/no-show and conflict detection. | Tests cover atomic sets and conflicts; external supplier booking and calendar sync are out of scope. |
| 6. Inbound and action integrations | Connection grants/vault references, host-owned inbound verification, dedupe/rate/replay limits, action outbox, unknown-outcome exceptions and notification delivery. | Fake adapter/secret resolver and real host route tests pass; live vendor connectors and public webhooks are out of scope. |
| 7. Operations UI, MCP and hardening | Home attention counts, expanded approvals, related links, saved views (migration 14), accessible reports, bounded JSON/CSV exports with audit, generic MCP tools, migration/backup/restore proofs, browser E2E and reliability checks. | UI 491 tests, 852 host tests and 11 browser E2E tests pass; a full host inference-runtime industry run and live vendor acceptance are not included. |

**Residual work after M12:** production connectors beyond reference adapters,
live vendor acceptance, cloud multi-tenancy or SaaS hosting, SOC 2/ISO audits,
native mobile apps and physical-device acceptance (#980), autonomous agent
runtime, agent business-data write scope, industry-specific modules, global
support and sales remain out of scope. Those are separate programs.

## 11. Methodology, assumptions, risks and confidence levels

### 11.1 How each estimate was calculated

| Estimate | Method | Evidence | Key uncertainty |
| --- | --- | --- | --- |
| Replacement cost | Bottom-up subsystem sizing in productive PM; three scenarios apply productivity, staffed/productive gap and loaded monthly rates. | Tracked code and test volume, architecture boundaries, CI and docs, plus BLS/Levels/Robert Half/Accelerance labor benchmarks. | Productivity, rework, how much target scope is included, geography and AI-assistance level. |
| Traditional timeline | Critical path plus parallel workstreams; team size limited by coordination; staffing includes onboarding and stabilization. | Milestone dependencies from subsystem table and architecture phase dependencies. | Parallelization limits, external provider timing, integration surprises. |
| Process cost | Process element breakdown and share of engineering capacity. | 18 CI checks, 2,904 primary tests plus 11 browser E2E tests, nightly/weekly review workflows, lock files, coverage/SBOM evidence, `AGENTS.md`. | External accounts, security operations and staffing are not in the repo. |
| Software asset value | Cost approach cross-checked with income and market reasoning; risk discounts for no revenue, verification gaps, brand and key person. | WIPO/UK cost-method guidance, pre-revenue marketplace evidence, small private SaaS multiples for context. | Buyer fit, team retention, IP/licence diligence, hidden remediation cost. |
| Commercial platform value | External market estimates, competitor evidence, pricing and valuation multiples; explicit speculative customer and revenue assumptions. | Analyst estimates, SEC filings, company announcements, private M&A multiple reports. | Market definition, willingness to pay, churn, growth, capital, competition and multiple compression. |
| 1.0 remaining work | Itemized open-issue list against target v1 phases and observed repository state. | Open issues #971/#974/#975/#979/#980/#985/#986/#997, `docs/design/architecture.md` phase table and current limits in README and code. | External test/device/certificate dependencies, security findings, owner/legal timing. |
| Business operations layer | Bottom-up subsystem 11 sized from the implemented scope and code/test volume; adds 39.5 PM realistic direct effort and 6.5 PM extra assurance overhead. | `docs/design/business-operations-layer.md`, decision record, migration 14, Phase 7 proof tests, browser E2E and reliability reports. | Real connectors and enterprise operations scope were excluded; maintenance and future extensions remain uncertain. |

### 11.2 Financial terms and conventions

- **ARR:** annual recurring revenue. **ACV:** annual contract value.
- **EV:** enterprise value. **SDE:** seller's discretionary earnings, used for
  small owner-operated businesses. **EBITDA:** earnings before interest, taxes,
  depreciation and amortization.
- **NRR / GRR:** net and gross revenue retention. **Rule of 40:** revenue growth
  rate plus profit margin; a common software health heuristic.
- **EV/revenue multiple:** enterprise value divided by trailing or run-rate
  revenue. Multiples are not comparable across definitions; ARR, TTM revenue
  and forward revenue differ.
- **Replacement cost vs replacement price:** loaded internal labor cost is not
  the same as a contractor or agency bill rate. Vendor bill rates include
  utilization, margin and risk. Scenario ranges are labor cost estimates, not
  quotes.
- **No double counting:** direct subsystem costs include developer tests;
  independent QA, security review, documentation, release engineering and
  coordination are separate shared lines. Provider usage and hardware are
  excluded.

### 11.3 Evidence reliability

| Evidence type | Reliability | How used |
| --- | --- | --- |
| Repository code, tests, CI and tracked docs | **High** for what is present and tested. | Baseline inventory and metrics. |
| Company SEC filings | **High** for reported company revenue. | Comparable scale only; not product-level automation revenue. |
| Company press releases and pricing pages | **Medium**; self-reported or list prices. | Funding/valuation marks, list pricing, feature presence. |
| Analyst market estimates | **Low-to-medium**; definitions differ and forecasts are not audited. | Directional market context only. |
| Private SaaS M&A and broker reports | **Medium** for ranges; samples are selective and definitions differ. | Valuation multiple ranges with size adjustments. |
| BLS and public compensation surveys | **High-to-medium**; occupation groups are broad, tech surveys skew high. | Wage and burden ranges. |
| Small pre-revenue marketplaces | **Low**; small samples, asking prices and platform bias. | Evidence that tiny pre-revenue code sells far below rebuild cost; not a direct comparable. |
| Scenarios B and C projections | **Low**; assumptions not observed. | Illustrative planning ranges only. |

### 11.4 Confidence levels and factors that could change estimates

| Estimate | Confidence | Evidence supporting it | What could change it materially |
| --- | --- | --- | --- |
| Code and test baseline | **High** | File counts, `git` history, CI check logs. | Measurement scope (generated code, tests, docs) if definitions change. |
| Existing capability status | **High-medium** | Code, tests, CI and design gaps. | Hidden defects or production failures not covered by tests. |
| Replacement cost | **Medium** | 126 PM realistic estimate; 199k handwritten production lines; multi-language, multi-platform scope; post-M12 hardening kept within existing ranges. | AI productivity, team seniority, scope cuts, compliance additions, geography. |
| Subsystem costs | **Medium** (low for media/MCP) | Feature scope, boundaries and test surface. | Live provider complexity, security findings, UI rewrites. |
| Timeline | **Medium** | Critical path and staffing model. | Hiring speed, parallelization, review speed, integration failures. |
| Process equivalent cost | **Medium** | 18 CI checks, 2,904 primary tests plus 11 browser E2E tests, docs, review rules. | External infrastructure, compliance requirements, team size. |
| Software asset value | **Low-medium** | Replacement cost, pre-revenue evidence and buyer-fit analysis. | A specific strategic buyer, team transfer, IP clarity/legal confirmations, production signing, independent validation, pilot deals. |
| Market size data | **Medium** for reporting estimates; **low** for StoryForge addressable share | Analyst sources and definitions. | Definition changes, forecast vintage, market shifts. |
| Scenario B early product | **Low** | Small SaaS multiple evidence plus speculative customer assumptions. | First 5–10 customers, retention, willingness to pay, support cost. |
| Scenario C established platform | **Low** | Mature SaaS multiples and scale assumptions. | Capital, competition, NRR, growth, margin, public/private market regime. |
| 1.0 remaining work | **Medium-low** | Explicit open issues and architecture phase limits. | External tester, provider/device access, production certificate/trusted publisher, owner confirmations. |
| Business operations layer | **Medium-high** | Implemented module, migration 14, 12 permissions, UI, MCP tools, host/UI/store tests, browser E2E, reliability and backup/restore proofs. | Production connector work, enterprise cloud hardening, live vendor behavior. |

**Material risks to this assessment:**

- **Estimate risk:** bottom-up PM estimates are inherently judgmental; ranges
  are wide enough to reflect that, but an unusual security finding or large
  provider/media change could exceed them.
- **Commercial risk:** no customer discovery, pricing test or retention data
  exists. Scenario B and C are scenarios, not forecasts.
- **Valuation risk:** no buyer is identified; multiples and funding marks change
  quickly. Private comparable data is thin, and public SaaS valuations fell in
  late 2026.
- **Technical risk:** missing enterprise SSO/SCIM, cloud tenancy, connectors,
  live provider/media validation, physical mobile verification, manual
  accessibility sign-off, production signing/trusted publisher and compliance
  are real product gaps.
- **Concentration risk:** key-person dependence affects delivery, maintenance,
  sale value and buyer willingness.
- **Evidence limits:** this is a repository, CI-log and market-document review.
  No customer interviews, independent code execution beyond inspected CI
  records/acceptance reports, penetration test or legal review were performed.

## 12. Future baseline comparability

### 12.1 Baseline record

Future assessments should compare against these stored facts and method
settings, not against memory or informal estimates.

| Baseline field | December 2026 baseline value |
| --- | --- |
| Assessment date | 23 December 2026 (revision 3; first baseline 21 December 2026) |
| Repository baseline | `main` commit `0221eb3`; backlog closure PR #1003 tree `441b816` for CI counts |
| Evidence labels | Verified, Partially verified, Prototype/incomplete, Designed only, Planned |
| Product status | Pre-revenue, no customers, local-first host application with milestone 12 operations and post-M12 hardening; 1.0 acceptance gaps remain (open #971, #974, #975, #979, #980, #985, #986, #997; optional #998) |
| Backlog status | 20 of 27 original child issues closed plus parent #960; 7 child issues open (#971, #974, #975, #979, #980, #985, #986), parents #961–#963 open, follow-ups #997/#998 open, rolling #641 open |
| Code metrics | 123,522 handwritten C# lines; 13,684 generated C# lines; 32,871 Python lines; 42,708 handwritten UI TypeScript/TSX lines plus 23,867 generated schema lines; 74,525 C# test lines; 34,812 Python test lines; 27,964 UI test lines; 2,363 browser E2E lines; 12,573 script lines |
| Workflow and integration assets | 5 default workflow packages plus 2 archived story packages; 21 integration definitions (11 inference, 10 media); 18 step types; 23 MCP tools; 242 `/api/` paths (244 total OpenAPI path keys) |
| Automated verification | 2,904 primary passing tests (1,479 Python Ubuntu, 934 .NET, 491 UI) plus 11 browser E2E; 8 Python skips on Ubuntu, 11 on Windows; 18 CI checks green |
| Documentation | 76 Markdown files under `docs/` (29,909 lines); 26 design documents |
| Replacement cost | Optimistic $1.2M–$1.6M; Realistic $2.2M–$2.9M; Conservative $4.0M–$5.9M (loaded labor) |
| Replacement timeline | 16 / 20 / 28 months at 6 / 7 / 8 average FTE |
| Software asset value | $0.5M–$1.5M (central $0.8M–$0.9M), pre-revenue |
| Commercial scenarios | A $0.5M–$1.5M; B $0.6M–$1.7M; C $18M–$55M central $25M–$40M (speculative) |
| Labor model | 1 PM = 160 productive hours; $15K / $18K / $22.5K loaded monthly rate; 6 / 7 / 8 FTE |
| Valuation benchmark snapshot | Private SaaS median around 4x–4.5x revenue; small deals under $50M around 3.3x; $5M–$10M ARR band 3.5x–5.5x ARR; late-2026 public comps 1.3x–6.2x EV/sales |

### 12.2 Reassessment interval and triggers

**Recommended interval:** annual baseline refresh, next due around **December
2027**, using the same definitions and source categories. A delta report should
show changes from this baseline, not replace it.

**Earlier reassessment triggers:**

- A declared 1.0 release or major version milestone, or closure of the
  remaining acceptance issues (#974, #975, #979, #980, #985, #986, #997).
- Completion of a post-M12 business operations milestone, such as production
  connectors, cloud operations or agent business-data writes.
- First paying customer, first $100K ARR, or a meaningful revenue/retention
  dataset becoming available.
- Major architecture change: cloud multi-tenancy, enterprise SSO/SCIM, plugin
  SDK, multi-runtime scheduler, or major data-layer rewrite.
- Production signing certificate/trusted publisher/update UX release, or an
  independent penetration test/SOC 2 audit.
- Significant new platform capability (for example real media/video engines,
  broad connector framework or an autonomous agent runtime).
- Security incident, critical dependency advisory, or major rework caused by
  provider/API change.
- Funding, acquisition, partnership or other material commercial event.
- Significant market movement (for example software multiples move by more
  than 25%) or a labor-rate benchmark update.

### 12.3 Delta report template

| Metric | December 2026 baseline | New assessment | Change | Explanation |
| --- | --- | --- | --- | --- |
| Repository commit and date | `0221eb3`, 23 Dec 2026 | | | |
| Handwritten production lines | 199,101 (C# 123,522; Python 32,871; UI 42,708; excludes generated schema) | | | |
| Tests passed and skipped | 2,904 primary + 11 browser E2E; 8 Python skips Ubuntu / 11 Windows | | | |
| CI checks green | 18 of 18 | | | |
| Docs and design documents | 76 docs; 26 designs | | | |
| 1.0 readiness | Not complete; core remaining 9.0–14.5 PM plus external dependencies | | | |
| Customers and ARR | None; $0 | | | |
| New functionality delivered since baseline | None (baseline; includes post-M12 hardening through PR #1003) | | | List major capabilities delivered; mark verified or partial |
| Technical maturity and verification gaps | Remaining gaps in §2.3: live providers/media (#975), physical mobile (#980), manual accessibility (#974), pentest (#971), production signing/update UX (#979), clean walkthrough/handover/legal confirmations (#985/#986/#997) | | | Live engines, mobile devices, manual accessibility, production signing, security findings |
| Commercial readiness | Pre-revenue; no customers, SSO, support org, billing or compliance; brand retained, clearance pending; production signing cert and pentest open | | | Product, GTM, support and compliance progress |
| Realistic replacement cost | $2.2M–$2.9M | | | |
| Software asset value | $0.5M–$1.5M | | | |
| Scenario B / C values | B $0.6M–$1.7M; C $18M–$55M | | | |
| Market multiple and valuation conditions | Private median ~4x–4.5x; small deals ~3.3x; late-2026 public comps 1.3x–6.2x | | | Dated market benchmark changes |
| Labor rates and team composition | US remote loaded rates $15K/$18K/$22.5K per PM; 6/7/8 FTE | | | Rate benchmark, geography or team-mix changes |

Between revision 1 (21 December 2026) and revision 2 (23 December 2026),
milestone 12 business operations were delivered in commit `9b7c242`. Between revision 2 (`a31cafb`) and revision 3 (`0221eb3`), the backlog closure
merged in PR #1003 closed #960 and 20 child issues and delivered the hardening,
verification and transferability work recorded in §2, §6 and §10. No new subsystem or method change was needed,
so the estimate ranges are unchanged. Open follow-ups #971, #974, #975, #979,
#980, #985, #986, #997, #998 and rolling #641 remain.

To keep comparisons valid, future reports should keep these conventions unless
explicitly changed and explained: 160-hour productive PM, separate staffed and
productive PM, loaded monthly rates by scenario, evidence status labels, the
same subsystem list, and a dated source list. Method changes should be recorded
with the reason and restated for the baseline.

## 13. Sources and repository evidence

All external sources were retrieved on 21–22 December 2026; repository metrics were refreshed on 23 December 2026 (revision 3). Third-party
estimates, company statements and marketplace data are not audited. URLs are
recorded so a future assessment can repeat the lookup and check for updates.

### 13.1 Labor, cost and quality benchmarks

- **[S1]** U.S. Bureau of Labor Statistics, OEWS May 2025, Software developers (15-1252): <https://data.bls.gov/oesprofile?areas=INDUSTRY,STATE,MSA&major_group=150000&measure=01&occupation=151252&year=2025>
- **[S2]** BLS OEWS May 2025, Software QA analysts and testers (15-1253): <https://data.bls.gov/oesprofile/?year=2025&major_group=150000&occupation=151253&measure=03&areas=STATE,MSA>
- **[S3]** BLS OEWS May 2025, Information security analysts (15-1212): <https://data.bls.gov/oesprofile?areas=INDUSTRY,STATE,MSA&major_group=150000&measure=01&occupation=151212&year=2025>
- **[S4]** BLS OEWS May 2025, Technical writers (27-3042): <https://data.bls.gov/oesprofile/?year=2025&major_group=270000&occupation=273042&measure=01&areas=INDUSTRY,STATE,MSA>
- **[S5]** BLS OEWS May 2025, Computer and information systems managers (11-3021): <https://data.bls.gov/oesprofile/?areas=STATE&major_group=110000&measure=01&occupation=113021&year=2025&_area=40000&_areatype=S>
- **[S6]** BLS Employer Costs for Employee Compensation, December 2025 release: <https://www.bls.gov/news.release/archives/ecec_03202026.htm>
- **[S7]** Levels.fyi 2025 End of Year Pay Report: <https://levels.fyi/2025/report.md>
- **[S8]** LeadDev summary of Robert Half 2026 salary guide: <https://leaddev.com/hiring/what-us-engineering-managers-can-expect-earn>
- **[S9]** Accelerance 2026 outsourcing rate trends and 2025 rates guide: <https://www.accelerance.com/blog/2026-outsourcing-rate-trends-asia-europe-latam> and <https://www.accelerance.com/hubfs/2025-accelerance-rates-guide.pdf>
- **[S10]** Keyhole Software, cost of custom software development benchmark (January 2026): <https://keyholesoftware.com/cost-custom-software-development>
- **[S11]** WIPO, IP Valuation Basics for Technology Transfer Professionals, cost method: <https://www.wipo.int/web-publications/intellectual-property-valuation-basics-for-technology-transfer-professionals/en/4-the-cost-method.html>
- **[S12]** NIST Planning Report 02-3, The Economic Impacts of Inadequate Infrastructure for Software Testing (2002): <https://www.nist.gov/system/files/documents/director/planning/report02-3.pdf>
- **[S13]** Venson, Clark and Boehm, Journal of Systems and Software, security effort in 1,140 maintenance projects (2024): <https://www.sciencedirect.com/science/article/pii/S0164121223002698>
- **[S14]** GOV.UK, Valuing your intellectual property: <https://www.gov.uk/guidance/valuing-your-intellectual-property>
- **[S15]** WIPO, IP valuation and the income method paper: <https://www.wipo.int/edocs/mdocs/mdocs/en/wipo_hl_ip_ge_23/wipo_hl_ip_ge_23_paper1.pdf>

### 13.2 Pre-revenue and IP market evidence

- **[S16]** Acquire.com, guidance for pre-revenue businesses (often listed under $25,000): <https://help.acquire.com/what-pre-revenue-businesses-are-allowed>
- **[S17]** ExitBid, pre-revenue market pulse (small-sample closed sales; December 2026): <https://exitbid.io/blog/pre-revenue-market-pulse-december-2026>

### 13.3 Market estimates and competitive evidence

- **[S18]** Mordor Intelligence, Workflow Automation Market: <https://www.mordorintelligence.com/industry-reports/workflow-automation-market>
- **[S19]** Grand View Research, Integration Platform as a Service market (page dated June 2026): <https://www.grandviewresearch.com/industry-analysis/integration-platform-as-a-service-ipaas-market>
- **[S20]** Global Market Insights, Low-Code Development Platform market (page dated June 2025): <https://www.gminsights.com/industry-analysis/low-code-development-platform-market>
- **[S21]** Grand View Research, Enterprise Agentic AI market (page dated April 2025): <https://www.grandviewresearch.com/industry-analysis/enterprise-agentic-ai-market-report>
- **[S22]** ServiceNow FY2025 Form 10-K, revenue $13.278B: <https://www.sec.gov/Archives/edgar/data/1373715/000137371526000007/now-20251231.htm>
- **[S23]** Salesforce FY2026 results exhibit, revenue $41.525B: <https://www.sec.gov/Archives/edgar/data/1108524/000110852626000056/crm-q4fy26xexhibit991.htm>
- **[S24]** UiPath FY2026 Form 10-K, revenue $1.611B: <https://ir.uipath.com/financials/sec-filings/content/0001734722-26-000012/path-20260131.htm>
- **[S25]** monday.com FY2025 results exhibit, revenue $1.232B: <https://www.sec.gov/Archives/edgar/data/1845338/000117891326000346/exhibit_99-1.htm>
- **[S26]** Asana FY2026 Form 10-K, revenue $790.8M: <https://www.sec.gov/Archives/edgar/data/1477720/000147772026000021/asan-20260131.htm>
- **[S27]** Zapier, About page (company-cited $5B 2021 valuation): <https://zapier.com/about>

- **[S28]** Zapier pricing: <https://zapier.com/pricing>
- **[S29]** Sacra estimate of Zapier ARR (third-party estimate, end-2023): <https://sacra.com/c/zapier/>
- **[S30]** n8n Series C announcement ($180M at $2.5B, October 2025): <https://blog.n8n.io/series-c/>
- **[S31]** n8n SAP investment announcement (May 2026) and tech.eu report on secondary sale: <https://blog.n8n.io/n8n-sap/> and <https://tech.eu/2026/05/12/n8n-s-valuation-doubles-to-5-2bn-following-sap-strategic-investment>
- **[S32]** n8n pricing (workflow executions, unlimited users): <https://n8n.io/pricing/>
- **[S33]** n8n enterprise features and security checklist: <https://docs.n8n.io/enterprise-hub> and <https://docs.n8n.io/deploy/host-n8n/configure-n8n/security/security-checklist/>
- **[S34]** Camunda press release, ARR nearing $200M and NRR above 120% (August 2026): <https://camunda.com/press-releases/camunda-closing-in-on-200m-in-arr-doubling-revenue-in-record-time/>
- **[S35]** Camunda self-managed deployment documentation: <https://docs.camunda.io/docs/self-managed/about-self-managed/>
- **[S36]** Microsoft Power Automate pricing: <https://www.microsoft.com/en-us/power-platform/products/power-automate/pricing>
- **[S37]** Make credits/pricing help: <https://help.make.com/credits>
- **[S38]** Make enterprise and security pages: <https://www.make.com/en/enterprise> and <https://www.make.com/security>
- **[S39]** Asana pricing: <https://asana.com/pricing>
- **[S40]** monday.com work management pricing: <https://www.monday.com/work-management/pricing>
- **[S41]** Workato deployment options: <https://www.workato.com/platform/deployment-options>
- **[S42]** Retool pricing: <https://retool.com/pricing>
- **[S43]** LangChain Series C announcement (November 2026): <https://www.langchain.com/blog/series-c>
- **[S55]** UiPath pricing (enterprise plans by sales quote): <https://www.uipath.com/pricing>

### 13.4 Private and public valuation evidence

- **[S44]** Software Equity Group, 2Q26 SaaS M&A and public market report (July 2026): <https://sandhill.com/wp-content/uploads/2026/08/SEG-Research-2Q26-SaaS-MA-and-Public-Market-Report.pdf> and annual SaaS report: <https://softwareequity.com/research/annual-saas-report>
- **[S45]** Aventis Advisors, SaaS Valuation Multiples 2015–2025 (updated December 2026): <https://aventis-advisors.com/saas-valuation-multiples> and PDF: <https://aventis-advisors.com/wp-content/uploads/2026/12/SaaS-Valuation-Multiples-2015-2025.pdf>
- **[S46]** Kroll, Global Software Sector Update, Summer 2026: <https://www.kroll.com/en/reports/m-and-a/global-software-sector-update-summer-2026>
- **[S47]** FE International, SaaS valuation multiples (August 2026) and selling methodology: <https://www.feinternational.com/blog/saas-valuation-multiples> and <https://www.feinternational.com/blog/how-to-sell-a-saas-business>
- **[S48]** Acquire.com, SaaS valuation multiples and biannual acquisition multiples report: <https://blog.acquire.com/saas-valuation-multiples> and <https://blog.acquire.com/acquire-com-biannual-acquisition-multiples-report-jan-2026>
- **[S49]** Benchmarkit, 2026 SaaS and AI-Native Metrics: <https://www.benchmarkit.ai/2026-saas-ai-native-metrics>
- **[S50]** SaaS Capital, 2025 B2B SaaS Retention Benchmarks: <https://www.saas-capital.com/wp-content/uploads/2025/09/RB32WS1-2025-B2B-SaaS-Retention-Benchmarks.pdf>
- **[S51]** Stock Analysis, ServiceNow statistics (retrieved 21–22 December 2026): <https://stockanalysis.com/stocks/now/statistics>
- **[S52]** Stock Analysis, monday.com statistics (retrieved 21–22 December 2026): <https://stockanalysis.com/stocks/mndy/statistics>
- **[S53]** Stock Analysis, Asana ratios/statistics (retrieved 21–22 December 2026): <https://stockanalysis.com/stocks/asan/financials/ratios/>
- **[S54]** Stock Analysis, UiPath statistics (retrieved 21–22 December 2026): <https://stockanalysis.com/stocks/path/statistics/>

### 13.5 Repository evidence

- Repository snapshot: `main` commit `0221eb3`; PR #1003 tree `441b816` CI check run (all 18 checks passed; Python 1,479 passed/8 skipped Ubuntu and 1,476 passed/11 skipped Windows; .NET 934; UI 491; Browser E2E 11).
- Revision 3 evidence reports: [accessibility verification](accessibility-verification.md), [full-instance backup](full-instance-backup.md), [signing acceptance](signing-acceptance.md), [reliability and load acceptance](reliability-load-2026-12.md), [upgrade/rollback acceptance](upgrade-rollback-acceptance.md) and [maintainability burn-down](maintainability-burndown-2026-12.md).
- Current policy and transfer material: [security overview](../security-overview.md), [compatibility policy](../compatibility.md), [coverage baseline](../quality/coverage.md), [brand decision](../design/brand-decision.md), [story-production scope](../design/story-production-scope.md), [provenance register](../provenance.md), [support](../support.md), [handover](../handover.md), [CHANGELOG](../../CHANGELOG.md) and [CONTRIBUTING](../../CONTRIBUTING.md).
- [`README.md`](../../README.md): current capabilities, limitations,
  architecture, contributing and checks.
- [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml): eighteen CI checks;
  nightly and weekly review workflows are in the same folder.
- [`docs/design/architecture.md`](../design/architecture.md): target v1
  architecture and phase status.
- [`docs/design/business-operations-layer.md`](../design/business-operations-layer.md):
  implemented milestone 12 design and phase status.
- [`docs/design/business-operations-phase0-decisions.md`](../design/business-operations-phase0-decisions.md):
  Phase 0 gate decisions for the operations layer.
- [`docs/design/security-audit.md`](../design/security-audit.md),
  [`docs/design/deployment-topologies.md`](../design/deployment-topologies.md),
  [`docs/design/organization-rbac.md`](../design/organization-rbac.md),
  [`docs/design/declarative-agents.md`](../design/declarative-agents.md),
  [`docs/design/declarative-workflows.md`](../design/declarative-workflows.md),
  [`docs/design/mcp-server.md`](../design/mcp-server.md): boundary, security,
  deployment and workflow designs.
- [`docs/install-and-upgrade.md`](../install-and-upgrade.md),
  [`docs/workflow-builder.md`](../workflow-builder.md),
  [`docs/security-network-mode.md`](../security-network-mode.md),
  [`docs/inference-service.md`](../inference-service.md): operating and component
  documentation.
- [`docs/research/README.md`](../research/README.md): archive of open research
  and verification backlog.
- [`AGENTS.md`](../../AGENTS.md): review, branch, pull request, CI and merge
  process.
- [`ui/README.md`](../../ui/README.md): UI pages, toolchain and generated types.

