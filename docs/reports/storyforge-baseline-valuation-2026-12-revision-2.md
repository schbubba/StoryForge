# StoryForge baseline engineering and commercial valuation assessment

> **Archived revision 2 (23 December 2026).** This is the report after milestone 12 business operations were complete and before the 23 December 2026 backlog closure. It is kept for comparison only. See [revision 4](storyforge-full-platform-valuation-2026-12-25.md) for the current baseline; [revision 3](storyforge-baseline-valuation-2026-12.md) is the prior snapshot.

> **Update (2026-12-23, #988):** The owner retained StoryForge and cleaned user-visible legacy naming. Compatibility paths and identifiers remain unchanged. Formal brand clearance is a legal follow-up. See [brand decision](../design/brand-decision.md). Brand observations below describe the earlier baseline.

**Assessment date:** 23 December 2026 (revision 2; first baseline 21 December 2026)

**Assessment type:** Updated formal baseline evaluation after milestone 12 completion

**Repository baseline:** `main` at commit `a31cafb` (23 December 2026), including milestone 12 operations completion in `9b7c242`. Test counts come from the matching CI run on the PR #957 tree (`3e3cf30`, 23 December 2026 UTC).

**Currency:** US dollars (USD), unless stated otherwise.

**Revision note:** Revision 2 replaces the earlier design-only assumption for the business operations layer (milestone 12, Phases 0–7) with implemented and verified evidence at commit `9b7c242`. It restates repository metrics, adds subsystem 11, and updates replacement-cost, asset-value and scenario-A and scenario-B ranges while keeping the same method and labor rates as revision 1. Scenario B increases because the implemented IP base is larger, not because customer or revenue assumptions changed. The original report is archived separately as [revision 1](storyforge-baseline-valuation-2026-12-revision-1.md).

**Scope and status:** This is a research and documentation report. It does not
change application code, database schemas, configuration or behavior, and it
does not create issues or milestones. It is not a formal appraisal, fairness
opinion or investment recommendation. Market data, comparable multiples and
pricing are third-party estimates that change over time. All projections are
uncertain.

> **Update 2026-12-23 (#989):** The owner selected Option 3 for story-production
> scope: the `short-drama-episode` and `short-drama-production` packages are
> archived under `archive/workflows/` and excluded from default distributions,
> with identities and compatibility notes preserved. Core 1.0 remains the
> workflow builder, organizations and general workflows. No story routes or
> real effect/video engines were added, and no valuation reset is implied. See
> [the story-production scope decision](../design/story-production-scope.md).
> The baseline figures in this report remain the Revision 2 snapshot.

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

- **The implemented platform is broad and real.** It has about 190,000 lines
  of handwritten production code across C# (118,025 lines), Python (32,105) and
  TypeScript/TSX (40,169), plus about 125,000 lines of test code across C#,
  Python and UI, 13,684 lines of generated client code, 23,709 lines in the
  generated UI API schema, 84 YAML files for seven workflow packages, 21
  integration definitions, 51 Markdown files under `docs/` (22,761 lines) and
  24 design documents.
- **Automated verification is strong for a project of this age and size.**
  The matching CI run passed 1,363 Python tests (22 skipped), 872 .NET tests
  and 453 UI tests: 2,688 passing tests across 10 CI checks. The checks include
  dependency audits, OpenAPI and generated-client drift checks, UI builds and
  package smoke tests on Linux and Windows.
- **Core capabilities are implemented:** declarative workflow validation and
  execution, durable runs with approvals and recovery, workflow builder and
  versioning, projects, organizations and RBAC, service identities,
  organization agents, audit history, diagnostics, MCP gateway, a React web
  UI with a Capacitor connect shell, and the full milestone 12 business
  operations layer (operations, work items, commitments, rules/triggers,
  time/calendars, resources/reservations, integrations, saved views, exports
  and reports).
- **Several production paths are not fully verified.** Live model and media
  provider runs are outside the automated suites. Effect and generative video
  engines are fake implementations. Real Android and iOS device verification is
  pending. Remote-runtime audit coverage has a documented gap.
- **Design is ahead of implementation in several remaining areas.** Milestone 12
  business operations are complete through Phase 7, but the target architecture
  still lists partial phases: story-domain project routes, real media engines,
  mobile end-to-end verification, browser E2E tests, code signing and automatic
  updates.
- **The history is not a human-effort baseline.** The repository records 521
  commits between 5 and 22 December 2026, and earlier commits carry an AI
  assistant attribution. This compressed history shows rapid assisted
  development; it is not evidence that a traditional team could reproduce the
  platform in 18 days.
- **Replacement cost is not asset value.** A buyer will compare the asset with
  building or buying an alternative. Current weaknesses include no customers, no
  recurring revenue, a crowded market, limited connector breadth, no cloud
  multi-tenancy or enterprise single sign-on, no compliance certifications, no
  support organization and an unresolved brand.
- **The strongest commercial wedge is private, auditable, local-first workflow
  and AI content operations.** Horizontal workflow automation is large but
  crowded. StoryForge's best near-term differentiation is deterministic
  packages, human approvals, traceable artifacts, organization-level agents,
  scoped authorization, strong audit and self-hosted deployment for teams that
  cannot send data or credentials to a cloud service.
- **Milestone 12 business operations are implemented, not a future investment.**
  Phases 0–7 are complete at commit `9b7c242` in a distinct
  `StoryForge.Operations` module and `operations.db` (migration 14), with 12
  operations permissions, operations UI, 12 generic operations MCP tools and
  real host API, migration and backup proofs. The work adds about 50,000 C#
  production lines, about 8,500 handwritten UI lines and 20,500 C# test lines. It
  increases replacement scope, but it does not by itself create customers,
  revenue or market proof.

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

Metrics are for `main` at `a31cafb`. Line counts include blank lines and
comments. JSON and YAML counts include contracts, lock files, schemas and
workflow definitions, not only application logic.

| Metric | Value | Notes |
| --- | --- | --- |
| Repository history | 521 commits, 5–22 December 2026 | Very rapid, AI-assisted build history; 24 commits after baseline `f51147b`. |
| Handwritten C# production code | 118,025 lines in 326 `.cs` files | Core, conductor, host, client, contracts and the new Operations module (33,281 lines in 36 files). App operations routes add 15,844 lines in 35 files. Excludes 13,684 lines in 162 generated client files. |
| C# test code | 68,765 lines in 115 `.cs` files | Five test projects. Operations tests add 20,548 lines in 18 files. CI runs four offline suites. |
| Python production code | 32,105 lines in 122 `.py` files | FastAPI inference, workflows, providers, media, MCP, storage, security. |
| Python test and helper code | 30,737 lines in `tests/`; 4,894 lines in `scripts/` across Python, shell and PowerShell | Unit, integration and mock tests plus CI and operator scripts. |
| UI production code | 40,169 lines in 220 TypeScript/TSX files | React 19, operations pages and Capacitor connect shell. Plus 2,640 CSS lines and 23,709 lines in the generated API schema. |
| UI test code | 25,213 lines in 68 test files | Vitest and Testing Library. |
| Workflow packages and YAML | 7 packages; 84 YAML files; 3,930 lines | Seven installation packages, including story, onboarding, research, evaluate and `statement-of-work` examples. |
| Integration definitions | 21 YAML definitions | 11 inference providers and 10 media providers, including deterministic fakes. |
| Application API | 242 `/api/` path entries in `openapi.app.json` | Checked-in contract; drift gate in CI. |
| MCP tools | 23 tools | 11 workflow/project/run/artifact tools, 9 operations read tools and 3 confirmed operations writes; plus resources and one prompt. |
| Design documents | 24 files under `docs/design/` | Includes implemented and unbuilt designs. |
| Documentation | 51 Markdown files under `docs/`, 22,761 lines | Plus the root README and component READMEs. Total Markdown in the repo: 77 files, 26,532 lines. |
| Automated tests passed in CI | **2,688** (1,363 Python, 872 .NET, 453 UI) | 22 Python tests skipped. CI check run on PR #957 tree `3e3cf30`. |
| CI checks | **10** | Python tests, Ruff, dependency audit, Windows tests, OpenAPI drift, C# client, UI, package build, two package smoke jobs. |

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
  Security audit service (in-process, loopback /v1 API)
  Diagnostics, settings, backups, CLI (workflow, project, audit, web)
        |
        +--> data/runs.db   projects, runs, steps, artifacts, approvals, batches, QA
        +--> data/app.db    users, orgs, roles, agents, tokens, connections, grants
        +--> data/audit.db  append-only hash-chained security audit log
        +--> data/operations.db  operations, work items, rules, resources, integrations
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
- **One runtime endpoint.** The host calls one configured inference/media/step
  endpoint. Multiple runtime instances and separate role endpoints are
  follow-up work.
- **Local-first security.** Local mode binds loopback and acts as the local
  owner. Network mode adds TLS, login, sessions, CSRF checks, a login rate
  limit and device pairing. Public internet exposure is out of scope.

### 2.3 Capability inventory by maturity

#### Implemented and verified

These capabilities exist in code and pass automated tests or CI gates. The CI
run on the matching tree passed all 10 checks. Verification means the tested
paths work; it does not prove every production path.

| Capability | What exists | Evidence and limits |
| --- | --- | --- |
| Declarative workflow packages | Portable YAML packages with typed models, inputs, outputs, steps, dependencies, conditions and prompts. No executable package code. Package format supports schema v2. | Loader, validator and contract tests run in .NET and Python suites. Seven installation packages validate. A full real-model run of `short-drama-episode` is described in the README; automated suites use fakes. |
| Validation before execution | Checks step types, ports, models, connections, capabilities, prompt placeholders, cycles and inputs. Runs store a package content-hash snapshot. | Package validator tests and run tests pass. |
| Built-in workflow step types | 18 step types: text/plan/review/validate, foreach, template, data select/collect/merge, timeline build/render, SVG sanitize, evaluate, media generate, bundle/export package and human approval. | Step runtime contract tests pass. Media and timeline handlers use fake engines in the automated suites except where real adapters are separately implemented. |
| Workflow builder and versioning | Templates, create/copy/import drafts, edit profile/capabilities/models/inputs/outputs/steps/dependencies/conditions, validate, export, delete, draft test, publish and version listing. Organization-scoped drafts and packages. | UI, host API and package tests pass; generated types drift gate passes. No Playwright browser end-to-end path exists yet. |
| Durable execution and recovery | Runs, steps, events, artifacts and approvals in `runs.db`; retries, cancel, resume, approval pause/change rounds, leases, restart recovery, batches. | 790 host tests and Python runtime tests pass. Runs execute one at a time; there is no parallel scheduler. |
| Artifacts, review, revisions and QA | Content-addressed immutable artifacts with lineage, versions, diffs, decisions, ratings, revisions, rollback, QA reports/judgments/calibration/gate and export gate. | Host API and UI tests pass. Browser media playback depends on codec support. |
| Projects and deliverables | Organization-owned projects, archive/restore, uploads as artifact references and run inputs, deliverables, project connection grants/defaults, Markdown export with lineage, CLI project backup/restore. | API, UI and CLI tests pass. Archive replaces hard delete. Project backup omits several record families; host backup excludes vault, audit and runtime state. |
| Organizations, users and RBAC | Default organization, organization create/select/disable/enable/remove, invitations, ownership transfer, local users, built-in organization and project roles, active-organization isolation, resource permission checks and 12 operations permissions. | Organization and RBAC tests pass. Service-identity management is API-only; UI covers members, invitations, ownership and agents. |
| Service identities and API tokens | Organization-owned service identities with `read`, `run` and `approve` scopes, roles, rotation and revocation. Named API tokens with scopes and expiry. | Tests cover scope narrowing, human-only routes and revocation. Operations automation uses human-only admin routes and rule actions; agent business-data writes remain blocked. |
| Organization agents | Agent profile linked one-to-one to a service identity; immutable instruction revisions and hashes; management API and UI; token scopes `read` and `agent`; run/batch/draft-test attribution. | Agent authorization, attribution and management tests pass. No autonomous loop in the host; instructions are stored text and are not executed or added to prompts. Agents cannot approve or directly write project data or artifacts. |
| Authentication and Network mode | Local owner loopback mode; Network mode with TLS, login, sessions, CSRF checks, login rate limit, API tokens, device pairing with certificate pinning, audit logging of auth events. | Host API and UI tests pass; security tests cover Host/Origin, non-loopback refusal, CSRF, pairing expiry and path escape. No general rate limit beyond login/pairing; no enterprise SSO/SAML/OIDC for the app. |
| Python inference and media runtime | FastAPI service, provider-neutral wire contract, 11 inference definitions and 10 media definitions, capability/locality discovery, connection verification, encrypted vault, streaming, usage/cost, mock harness, timeline render with ffmpeg. | Python tests and OpenAPI drift pass. Real adapters exist for image (OpenAI, Together), speech (Kokoro, Deepgram Aura 2) and music (ACE-Step). Live provider runs are not part of automated suites; effect and generative video engines are deterministic fakes. |
| Security audit and diagnostics | Separate append-only hash-chained `audit.db`, loopback `/v1` API, scoped tokens, query/export/verify/purge, backup/restore; host and Python producers. Structured logs, health/readiness, diagnostics bundles and fingerprinted error occurrences without secrets or home paths. | Audit and diagnostics tests pass. Documented deferred coverage: batch lifecycle, project uploads, artifact revisions and QA decisions; some Python lifecycle events; cross-store consistency window. Audit listener is loopback-only, so a remote runtime cannot reach it. |
| MCP gateway | Optional stdio gateway and Network-mode Streamable HTTP `/mcp` with OAuth 2.1/PKCE, consent, audience-bound MCP tokens, per-request `/api` delegation and loopback bridge. 23 tools, resources and `run_workflow` prompt. | MCP tests and offline MCP package acceptance pass. Host RBAC and token scopes stay authoritative. No upload tool, export tool or approval-decision tool; content size cap applies. |
| Business operations: kernel and workflow linkage | Organization-scoped operations, versioned definitions, typed records, parties, commitments, teams, queues, work items, dependencies, standalone human decisions, timelines, related links, today/overdue views, workflow run outbox/observation/evidence and completion criteria. | 790 host tests pass, including migration 14, backup/restore, real host API routes and Phase 7 exit proof. Runs still execute one at a time; industry examples use the fake adapter. |
| Business operations: rules, time and resources | Business events, closed rules and triggers, automation identity, retries, failure visibility and exception work items; organization time zone, calendars, commitment risk/breach views; resource types, resources, availability, reservation holds/confirms/moves/cancels/fulfills/no-shows and conflict detection. | Phase 3-5 host and UI tests pass. Rule actions are closed; production connectors and a general rule editor remain out of scope. |
| Business operations: integrations, UI and reports | Connection grants and vault references; host-owned inbound endpoints with adapter verification, rate limits, replay and dedupe; action outbox and human exceptions for unknown outcomes; full operations UI, saved views, accessible reports, bounded JSON/CSV exports with mandatory audit; 12 operations permissions. | Phase 6-7 tests pass with fake adapter/secret resolver and real host route tests. Live vendor connectors, public webhooks and cloud multi-tenancy are out of scope. |
| Web UI and mobile shell | React 19/Vite single-page app with catalog, builder, projects, artifacts, runs, approvals (workflow and standalone operation decisions), batches, organizations, business operations pages, settings and login/setup; generated API types; Capacitor connect shell with QR pairing, one-time code, host check and certificate pinning. | 453 UI tests and builds pass. Real Android and iOS device acceptance is not verified; no Playwright browser E2E path exists. |
| Packaging, install, upgrade and rollback | Self-contained .NET package script, bundled Python runtime supplied at build time, UI build, install scripts, versioned installs, upgrade without replacing data, rollback. | Package build and smoke checks pass on Linux and Windows; archives build and install into clean environments. No code signing, notarization or automatic update check. |
| Provider and model management | Provider settings, connection testing, enable/disable, model discovery/load/unload, capability records, integration catalog and schema, runtime admin keys, encrypted vault with environment fallback during migration. | Runtime tests and schema checks pass. Host sends one configured runtime bearer token today, so a current deployment needs an `admin` runtime key; separate `admin` and `inference` keys are target design. |

#### Implemented but incompletely verified

| Capability | What exists | Verification gap |
| --- | --- | --- |
| Full media production | `short-drama-production` package validates; real image, speech and music definitions and adapters exist; timeline renderer builds an MP4 with ffmpeg. | No automated live run against real engines; fake engines cover the step contracts. Full episode production (architecture Phase 7) is out of scope unless separately funded; the package was archived under #989 (2026-12-23). |
| Live model and provider behavior | Provider adapters, streaming, reasoning/log probabilities, usage and cost handling. | Automated suites use mock services and fake media engines. Provider-specific acceptance is manual/documented, not a CI gate. |
| Real-device mobile use | Capacitor connect shell, QR pairing, native TLS pin plugin, component tests. | End-to-end Android and iOS device verification is open backlog work; no device lab or CI device tests. |
| Remote runtime and distributed setup | Host can call an HTTPS runtime endpoint with token and trusted certificate; runtime can require auth and TLS. | Remote runtime cannot reach the loopback audit listener; admin changes may be unaudited in that topology. Separate runtime key roles and multiple runtimes are future work. |
| Installer upgrade and rollback paths | Scripts implement versioned installs, upgrade and rollback; package smoke starts the unpacked host. | Full installer upgrade/rollback scenarios are not a dedicated CI gate; Windows installer behavior has less automated coverage than package start-up. |
| Audit completeness | Core security actions produce hash-chained audit events; integrity, backup, restore and purge are tested. | Some events are explicitly deferred; cross-store writes have a documented consistency window. |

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
| Rebrand plan | Candidate names, screening and migration strategy. | No name approved; no rename performed. Package and install paths still use historical `storivara` names in places. |
| Deployment follow-ups | Separate audit process, multiple runtimes, forwarded headers, more host management. | Listed as follow-ups in deployment design; not built. |

#### Planned future functionality

- Remaining target-v1 architecture phases: Phase 1 story-domain routes and
  review inbox; Phase 5 mobile end-to-end verification; Phase 6 real effect and
  video engines; Phase 7 full episode production; Phase 8 code signing and
  update check.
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
  operating systems. Lock files pin transitive dependencies.
- Extensive written design memory. The repository records decisions,
  alternatives, limits and follow-ups.

**Weaknesses and limits observed in the repository:**

- Not a cloud service: no multi-tenancy, cloud sync, horizontal scale or
  multi-runtime execution. Runs execute sequentially per host.
- No enterprise identity integration for the application (SSO/SAML/OIDC,
  SCIM), no compliance certifications, no support SLA and no billing/metering.
- Integration breadth is still narrow: reference inbound/outbound adapters and
  inference/media providers only. There are no CRM, ERP, payment, email,
  calendar or database connectors.
- Live engine validation is incomplete. The production media package has fake
  effect and video engines; real-device tests and live provider tests are not
  automated.
- Operational tooling is partial: manual backups, loopback-only audit service,
  no scheduled backup, no code signing or automatic updates, no general rate
  limit.
- Brand and packaging names are inconsistent: the plan is unresolved, while
  historical `storivara` paths and package identifiers remain.
- The design volume is large. Some documents describe unbuilt target behavior,
  so readers must check implementation status carefully.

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
direct rows.

### 4.1 Direct engineering subsystems

| Subsystem | Existing functionality | Complexity | PM | Cost | Major technical challenges | Dependencies | Confidence |
| --- | --- | --- | ---: | ---: | --- | --- | --- |
| 1. Platform foundations, contracts and shared C# core | Solution structure, shared Core contracts, typed API/client generation, settings, dependency direction, build and test plumbing. | Medium-high | 4.0 | $80,000 | Stable contracts across C#, Python and TypeScript; keeping Core independent; generated-client drift. | None; foundation for all other C# work. | High-medium |
| 2. Declarative workflow packages, validation, builder and versioning | Package schema v2, typed models, inputs/outputs, loader/validator, seven packages, builder drafts, templates, import/export, publish and versions, organization scoping. | High | 7.0 | $140,000 | Safe package parsing without executable code; dependency and cycle detection; preserving package identity and snapshots; matching UI edits to YAML. | 1; host API/storage for builder; RBAC for builder writes. | High |
| 3. Durable runs, approvals, batches, artifacts, review, QA and exports | Run store and state machine, step attempts, events, leases, restart recovery, approvals/change rounds, retries, batches, artifact versions/lineage, review, QA gate, export lineage, project backup. | High | 9.0 | $180,000 | Crash-safe run state; leases across processes; approval and change-request semantics; immutable content-addressed artifacts; backup consistency. | 1, 2; Python runtime contract; auth/RBAC; project model. | High-medium |
| 4. Python inference and media runtime | FastAPI service, provider-neutral contracts, 11 inference and 10 media definitions, provider adapters, deterministic fakes, capability/locality discovery, vault, verification, streaming, usage/cost, timeline render. | High | 8.0 | $160,000 | Provider differences and failure modes; encrypted vault and key rotation; streaming and timeouts; real media engine integration; deterministic test fakes. | 1 for contracts; host connection grants and settings; external providers. | Medium |
| 5. Organizations, projects, RBAC, ownership, connections and preferences | Organizations, users, members, invitations, ownership transfer, built-in roles and permissions, project ownership/members/transfer, connection metadata/grants/defaults, preferences, active-organization isolation. | High | 6.0 | $120,000 | Consistent permission model across org and project scope; avoid privilege escalation; 404 isolation; connection grants and credential references. | 1; storage in `app.db`; audit hooks. | High |
| 6. Authentication, Network mode, TLS, pairing, tokens, service identities and agents | Local owner mode, Network login/sessions/CSRF, TLS generation/import/CA, API tokens, device pairing and certificate pinning, service identity scopes, agent profiles/immutable revisions/attribution/UI. | High | 6.5 | $130,000 | Token and session security; CSRF and Host/Origin checks; native TLS pin bridge; agent scope restrictions; keeping approvals human-only. | 1, 5; UI settings; audit; host and Capacitor shell. | Medium-high |
| 7. Security audit, diagnostics, health and observability | Isolated `audit.db` hash chain, loopback `/v1` API, scoped tokens, query/export/verify/purge, backup/restore; structured logs, readiness, diagnostics bundles, error fingerprints. | Medium-high | 4.0 | $80,000 | Tamper-evident log and retention; secret redaction; producer coverage across host and Python; cross-store write window; remote topology limits. | 1, 5, 6; many host routes. | Medium |
| 8. Web UI and Capacitor connect shell | React 19/Vite SPA with catalog, builder, projects, artifacts, runs, approvals, batches, organizations, settings, auth pages; generated types; mobile connect shell and native pin plugin. | High | 10.5 | $210,000 | Large stateful screens; consistent error/loading/denied states; API type drift; accessible responsive UI; native plugin and certificate pinning. | Host API and OpenAPI contract; auth; all domain routes. | Medium-high |
| 9. MCP gateway | Stdio gateway and Network-mode Streamable HTTP `/mcp`; OAuth 2.1/PKCE, consent, audience-bound tokens, delegation, 23 tools (including 12 operations tools), resources, prompt. | High | 3.0 | $60,000 | OAuth flows and audience binding; no permission bypass; per-request delegation; bounded content; safe HTTP bridge. | Host API and RBAC; auth; Python runtime; audit. | Medium |
| 10. Packaging, installers, upgrade, rollback and package smoke | Self-contained .NET folder package, UI bundle, Python runtime integration, versioned installs, upgrade without replacing data, rollback, package smoke checks. | Medium | 2.5 | $50,000 | Cross-platform packaging; bundled runtime; preserving data and legacy workflows; isolated smoke environment; no code signing yet. | Host, UI, Python runtime, workflows; CI runners. | Medium |
| 11. Business operations layer (M12 Phases 1-7) | `operations.db` migrations 1-14; operations, records, commitments, teams/queues, work items, decisions, links/timeline; run outbox/observation/evidence; business events, rules/triggers, automation identity and retries; calendars/time zone/risk; resources/reservations; integration connections, inbound verification, action outbox/exceptions; saved views, reports, bounded exports/audit; operations UI, 12 permissions and 12 generic MCP operations tools. | High | 39.5 | $790,000 | Cross-store workflow linkage; closed rule/action catalogue; reservation conflict atomicity; signed inbound adapters and unknown-outcome exceptions; safe export redaction and audit; migration/backup/reset proof across 14 migrations. | 1, 3, 5, 7, 8, 9; workflow engine; audit; RBAC; UI. | Medium-high |
| **Direct subtotal** | | | **100.0** | **$2,000,000** | | | |

### 4.2 Shared assurance and delivery overhead

| Shared activity | What it covers | PM | Cost | Why it is separate |
| --- | --- | ---: | ---: | --- |
| Independent QA and test automation | Test strategy beyond developer tests, cross-layer and cross-platform regression, mock harness maintenance, package smoke scenarios, accessibility and browser checks, defect triage. | 8.0 | $160,000 | Developer tests in subsystem estimates prove local behavior; independent verification checks integration and failure paths. |
| Security and architecture review | Threat model, auth/RBAC review, secrets/log review, dependency and supply-chain review, architecture boundary checks, remediation review, pre-release security testing. | 5.0 | $100,000 | Security effort varies by assurance level; this covers internal review, not external certification or pen-test fees [S13]. |
| Documentation and design assets | Architecture and design records, install/upgrade guide, API reference, user guide, UI reports, contributor process, release notes. | 5.0 | $100,000 | The repository has 22,761 lines of docs; recreating equivalent design memory takes sustained effort. |
| Release engineering and CI gate development | Ten CI checks, lock files, dependency audits, OpenAPI/client drift checks, build and package validation, workflow scripts, Windows runner support. | 3.0 | $60,000 | The process is part of the deliverable, not a by-product of feature code. |
| Integration, stabilization and coordination | Cross-team integration, milestone stabilization, performance and failure testing, late defect fixes, handover. | 5.0 | $100,000 | Work does not divide by subsystem cleanly; this covers coordination and rework. |
| **Overhead subtotal** | | **26.0** | **$520,000** | |
| **Realistic total** | | **126.0** | **$2,520,000** | |

### 4.3 Subsystem observations

- **Largest effort is the business operations layer (39.5 PM), the web UI
  (10.5 PM), the run engine (9.0 PM), the Python runtime (8.0 PM) and the
  workflow package/builder layer (7.0 PM).** These areas carry most of the
  user-visible behavior and most integration surface.
- **The host is the largest component by code.** `StoryForge.App` alone has
  186 production files and 61,474 C# lines across API endpoints, auth, builders,
  operations routes, storage, audit and diagnostics. `StoryForge.Operations`
  adds 36 files and 33,281 lines. This is a maintainability consideration, not
  a correctness failure.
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
realistic total to 20 months (range 18–22) at 7 FTE.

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
- **Documentation and design memory:** the repository has 51 documentation files
  and 24 design documents. Writing accurate operating, security, API and user
  documentation is a parallel workstream, not a final-day task.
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
other seven checks are still treated as regressions when red. On the matching
tree (`3e3cf30`), all ten completed successfully.

| # | CI check | What it verifies | Observed evidence |
| ---: | --- | --- | --- |
| 1 | **Python tests** | Pinned Python environment, `pip check`, full pytest suite on Ubuntu. | 1,363 passed, 22 skipped. |
| 2 | **Python tests (Windows)** | Same suite on Windows with ffmpeg for OS-specific launcher, path and assembly tests. | Passed. |
| 3 | **Ruff** | Lint over `src`, `tests` and `scripts`. | Passed. |
| 4 | **Dependency audit** | High/critical advisory scan for .NET, Python lock files and npm packages. | Passed after PR #895 updated YamlDotNet to 18.1.2 for GHSA-r5w3-c3gf-w53h. |
| 5 | **OpenAPI drift** | Re-export the app API schema and fail on a diff. | Passed. |
| 6 | **C# client** | Regenerate Kiota client and compare; build solution; run four offline .NET suites. | 790 host tests + 69 client + 6 stub + 7 contract = 872 passed. |
| 7 | **UI** | Regenerate TypeScript types and compare; run Vitest; build app and connect shell. | 453 tests in 68 files passed; both builds succeeded. |
| 8 | **Package build** | Build sdist and wheel; install into clean environment; `pip check`; import package; load shipped catalog. | Passed. |
| 9 | **Package smoke (ubuntu-latest)** | Build UI, install runtime/MCP set, build and unpack package, start host, run offline MCP acceptance. | Passed. |
| 10 | **Package smoke (windows-latest)** | Same packaged start-up check on Windows. | Passed. |

Additional process assets exist outside the ten pull-request checks:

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
- **Documentation verification:** OpenAPI drift and generated TypeScript/C#
  client drift checks verify the API contracts. `scripts/check_integration_docs.py`
  compares each integration README with its YAML (run inside the Python tests
  gate), and `scripts/check_shipped_catalog.py` verifies that the installed wheel
  ships the same catalog (run in Package build). Prose docs and design docs have
  no full link or lint CI gate; their accuracy is checked by review.

### 6.2 Limits of current verification

- The 22 skipped Python tests and the mock/fake engines mean not all runtime
  behavior is exercised. Live model, image, speech and music providers are not
  in automated suites.
- There is no browser-level end-to-end test (Playwright is listed as planned in
  the architecture test layers). UI tests are component tests; builds and
  package smoke cover wiring but not full browser journeys.
- Android and iOS device verification is not automated and remains open
  verification work.
- Code coverage percentage is not published as a CI metric. Test counts and
  path coverage are strong, but percentage coverage cannot be claimed from this
  baseline.
- Some design documents describe target behavior; the presence of a design is
  not verification. This report separates them in §2.
- Audit coverage has explicit deferred event families and a cross-store
  consistency window. Dependency audit snapshots change when upstream
  advisories are disclosed; a passing run is not a permanent guarantee.

### 6.3 Maintainability and technical debt signals

**Positive signals:**

- Small, focused layers with a clear dependency direction and enforced
  architecture ownership tests.
- Locked dependency graphs and generated API clients checked for drift. Release
  builds treat warnings as errors.
- High test volume across host, runtime, UI and package boundaries. Security
  tests cover origin checks, CSRF, scopes, pairing expiry and path escape.
- Clear design records with alternatives and explicit limitations. Recent
  dependency fixes (#893 plist override, #895 YamlDotNet bump) show the audit
  gates finding and closing real issues.
- Package smoke runs the real start-up path on two operating systems and
  includes an offline MCP acceptance scenario.

**Debt and concentration risks:**

- `StoryForge.App` is large: 186 production C# files and 61,474 lines in one
  project. It mixes API endpoints, auth, storage, workflow builder, operations
  routes, audit, settings and diagnostics. Future features increase the cost of
  changes there. `StoryForge.Operations` adds 36 files and 33,281 lines.
- The UI is also large (220 handwritten production files, 40,169 lines, plus a
  23,709-line generated API schema) and has many page components with detailed
  state handling. Component tests are extensive, but browser-level flows are
  not covered.
- Several capabilities are implemented only as API routes without first-class
  UI management (for example service-identity management), which raises support
  and usability cost.
- Document volume is high (24 design documents). Keeping design status accurate
  is itself maintenance work; some documents still describe historical target
  names and gaps.
- Ownership and operational continuity appear concentrated in a single owner.
  Bus factor is a major risk for both maintenance and valuation.
- Provider/media behavior can change outside the repository. Lock files protect
  packages, not external API contracts or model outputs.

### 6.4 Cost to establish an equivalent engineering process

| Process element | Estimated one-time effort | Ongoing effort | Embodied in repo? | Must be recreated or supplied? |
| --- | --- | --- | --- | --- |
| CI workflows and ten gates | 2.0–3.0 PM | 15%–20% of one release engineer | Workflow file, scripts and checks are committed. | Repository rulesets, secrets, runner accounts, dependency databases, branch protection. |
| Automated test architecture (independent harness, mocks, smoke) | 5.0–7.0 PM | 20%–30% of engineering capacity | Test suites, mocks, fake engines, lock files are present. | Live-provider accounts, device lab, external test data, ongoing maintenance. |
| Security and dependency review | 2.5–3.5 PM | Continuous; external audit periodic | Audit service, RBAC tests, dependency scripts are present. | External pen test, certifications, security staffing, incident response process. |
| Build, packaging and release gates | 2.0–2.5 PM | 10%–15% of release capacity | Package/install/upgrade/rollback scripts, smoke tests are present. | Code-signing certificates, notarization accounts, artifact storage, update service. |
| Documentation and design records | 2.5–3.5 PM | 5%–10% of engineering capacity | 51 docs, 24 designs, README and component guides. | Review cadence, publishing, support knowledge base, user-facing training. |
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
  power, not direct comparables for a 190,000-line multi-stack codebase.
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
   because it can drop story-specific packages, media adapters and unused
   enterprise controls.
2. The asset has no customer contracts, recurring revenue, trademarks cleared
   for a final brand, or support record.
3. Parts of the system are unverified in production: live media/providers, real
   mobile devices, remote-runtime audit and code signing/updates.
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
| Automated testing and CI | 2,688 passing tests, 10 CI checks, lock files, drift checks, package smoke. | Lowers buyer integration risk and cost to maintain; adds real transferable value. |
| Documentation and design assets | 51 docs, 24 designs, architecture decisions, deployment and security docs. | Helpful onboarding asset; some designs are unbuilt, so buyer must separate roadmap from product. |
| Technical maturity and extensibility | Strong local security, process discipline, clear release path. | Positive, but cloud multi-tenancy, SSO/SCIM, billing, HA and connectors are absent. |
| Market position and brand | No approved brand; historical `storivara` names remain; package/product naming inconsistency. | Negative until resolved; adds rebrand cost and legal clearance work. |
| Commercial proof | No customers, revenue, retention or reference cases. | Main reason value is far below replacement cost. |
| Verification gaps | Fake effect/video engines, no live provider CI, no mobile device acceptance, no browser E2E. | Adds buyer diligence and remediation cost. |

### 7.4 Diligence risks that can reduce value

- **Code provenance and licensing:** third-party dependency licences, AI-assisted
  code attribution, copied assets and brand marks need legal review. The
  repository pins dependencies and has audit scripts, but that is not a full
  licence or IP provenance opinion.
- **Key person:** knowledge concentration in one owner creates delivery and
  support risk. A buyer may require a transition period or team retention.
- **Architecture fit:** a cloud-first buyer would need substantial work to add
  multi-tenancy, object storage, horizontal workers, billing and enterprise
  identity. A local-first or private-cloud buyer would need less.
- **Security claims:** strong design and tests exist, but there is no external
  penetration test, SOC 2 report or ISO certification. Enterprise buyers will
  discount unverified claims.
- **Data and backup limitations:** host backups exclude the vault, runtime state
  and audit trail; those have separate backup paths. Project backup omits some
  record families. Buyers must understand these limits.
- **Dependency and external API risk:** provider APIs and model behavior change
  outside the repository. Locked packages do not lock remote services.

**Asset valuation conclusion:** the software is a credible technical asset with
an estimated pre-revenue asset value of **$0.5M–$1.5M**, most likely near
**$0.8M–$0.9M** in an orderly asset sale. The current value as a going concern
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
  apps), no marketplace and only seven shipped workflow packages.
- No cloud multi-tenancy, horizontal scaling, multi-runtime execution or
  high-availability design; runs are sequential per host.
- No enterprise SSO/SAML/OIDC or SCIM for the application, no compliance
  certifications, no support organization and no SLA.
- No billing, usage metering, license enforcement or customer portal.
- No approved brand and historical naming debt.
- Live media and real-device paths are not fully validated.
- No customer case studies, pricing validation or sales channel.

The completed business operations layer moves StoryForge toward broader business
process orchestration. That is a larger market with different competitors; the
layer strengthens the horizontal workflow story but still needs customer
validation, production connectors and enterprise readiness.

### 8.4 Customer segments

| Segment | Fit today | Needs before a paid deal | Main barriers |
| --- | --- | --- | --- |
| Media, content and creative teams | **High for workflow structure and review**, medium for full production. | Real effect/video engines, tested live image/speech/music pipeline, installer/signing, templates, support. | Small budgets, variable production needs, competition from Adobe/creative tools and point AI tools. |
| Privacy-sensitive teams (legal, healthcare admin, finance, internal AI operations) | **Medium-high for local deployment, RBAC and audit.** | SSO, compliance evidence, penetration test, retention policy, managed backup, support/SLA. | Procurement and certification requirements; long sales cycles. |
| Mid-market IT and automation teams | **Medium.** | Connectors, cloud or managed deployment, SSO/SCIM, HA, observability, vendor support. | Incumbents (Microsoft, ServiceNow, n8n, Camunda, Make, Zapier) and integration breadth. |
| Vertical software vendors and system integrators | **Medium-high for embedding the engine and builder.** | Embedding SDK/licensing terms, multi-tenant or per-tenant packaging, stable API/version policy, white-label brand, support. | Current product is a host application, not a packaged engine SDK; partner motion is unproven. |
| General business operations buyers | **Low-medium today.** | The implemented operations layer, workflow templates, reference integrations and reporting. | Early product with no customers; competitors are established; production connectors and enterprise controls are incomplete. |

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
| Self-managed server | **Partially verified.** Network mode can run headless; backups, supervision, firewall and certificate renewal are operator tasks. | Fits private-cloud and regulated buyers; needs signed builds, update process and support. |
| Host + remote Python runtime | **Partially verified.** HTTPS endpoint with bearer token and TLS rules; remote runtime cannot reach the loopback audit listener. | Useful for GPU or separate runtime hosts; audit gap and key-role split are open work. |
| Cloud multi-tenant SaaS | **Not implemented.** Single host owns one data directory; no cloud tenancy, billing or horizontal workers. | Required for low-friction self-serve growth; significant new architecture and operating cost. |
| Air-gapped / highly restricted network | **Partial.** Local-first and bundled runtime help, but installers are unsigned and provider access may be unavailable. | Attractive niche; requires code signing, offline licensing/updates and support processes. |

| Enterprise requirement | StoryForge status | Gap to typical enterprise purchase |
| --- | --- | --- |
| Role-based access control | **Implemented:** organization and project roles, scopes, service identities, agents. | Mature, but no custom role builder or external policy engine. |
| SSO/SAML/OIDC and SCIM for users | **Absent** for the application; MCP has OAuth 2.1/PKCE. Local users and password login exist. | Required for most mid-size and enterprise buyers; also needs group-to-role mapping and provisioning. |
| Audit, logging and export | **Strong:** hash-chained audit, scoped audit tokens, export, diagnostics. | Needs SIEM/log streaming, external retention and broader event coverage. |
| Data residency and isolation | **Strong fit:** self-hosted data and local storage. | Cloud option would need region tenancy and data processing terms. |
| Encryption and secrets | **Implemented:** encrypted runtime vault, TLS, token hashing, secret redaction. | Needs external key management/rotation documentation and independent security validation. |
| High availability and scale | **Absent:** one host, one data directory, sequential runs. | Enterprises expect HA, backup automation, recovery targets and scale testing. |
| Backup and disaster recovery | **Partial/manual:** host, project and audit backups have different scopes; vault/runtime state separate. | Needs automated policy, restore drills, documented RPO/RTO and unified support. |
| Compliance certifications | **None verified:** no SOC 2, ISO 27001, HIPAA or similar report. | Blocks many regulated buyers; requires sustained audit effort and cost. |
| Rate limiting and abuse controls | **Partial:** login and pairing limited; no general API/render middleware. | Required for any hosted or internet-facing deployment. |
| Support, SLA and release cadence | **Absent:** no support team, SLA, code signing, notarization or automatic update check. | Required for paid team/enterprise contracts. |
| Billing, metering and licensing | **Absent.** | Needed for commercial packaging and usage-based pricing. |

### 8.7 Adoption barriers, advantages and commercial conclusion

**Barriers to adoption:** missing connectors and marketplace; installed-base
advantage of Microsoft/ServiceNow/Zapier/n8n; privacy-first local deployment is
also harder for buyers who expect a browser SaaS link; installer/signing and
update gaps; unresolved brand; lack of SSO/compliance/support; small team and
vendor-risk concerns; need to prove real media output quality; switching cost
from incumbent work-management tools.

**Potential advantages:** deterministic and auditable AI workflows, strong
security isolation and audit, local/private deployment, human approval gates,
org-level agents without an uncontrolled autonomous loop, MCP integration,
strong automated test discipline and a reusable workflow builder. These
advantages matter most to buyers with sensitivity to data location,
reproducibility or review evidence.

**Current commercial value:** without customers, revenue or a validated pricing
model, enterprise value as an operating business is effectively **$0** in a
market-based sense. The platform has option value if the owner funds a focused
product launch. The largest value creation levers, in order, are: (1) an
approved brand and a sharp initial buyer segment, (2) 5–10 reference customers
with repeatable pricing, (3) real production validation of media/provider
paths, and (4) enterprise controls such as SSO, signed builds, support and a
security assessment.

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
| Required maturity | Current repository plus clean diligence and optional rebrand | Production-hardened, signed, supported, licensed product with references | Repeatable sales, enterprise readiness, compliance, support and ecosystem |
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
| Required product maturity | Current codebase with a clean IP and licence review, passing tests, dependency audit, demo scripts, architecture overview, known-limitations list and a shortlist of integration gaps. An approved brand is helpful but not required if the buyer rebrands. |
| Customer adoption assumptions | None. |
| Revenue assumptions | None. |
| Operating cost considerations | Low maintenance if the owner retains it; buyer absorbs integration and support costs. Maintenance is not free: dependencies, provider APIs and security patches continue. |
| Major risks | Buyer can build a narrower alternative; no revenue proof; key-person dependence; code provenance/licence diligence; hidden verification gaps (live media, mobile, remote audit); brand ambiguity; technology obsolescence. |
| Milestones to reach the scenario | (1) Clean licence and provenance review; (2) reproducible build and signed demo package; (3) a clear capability and gap memo; (4) target buyer shortlist and outreach; (5) technical due diligence and negotiated asset purchase or team-inclusive deal. |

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
| Required product maturity | Signed installers and updates; support process; license and billing; security review or penetration test; reliable real media/provider validation; onboarding docs and templates; at least one enterprise control set (SSO or audit export); clear brand and website. |
| Major risks | Low willingness to pay; churn above 3% monthly; long sales cycles; support burden on a small team; incumbent competition and free tiers; single-founder/key-person risk; running out of cash before repeatable sales; scope creep toward the much larger operations platform. |
| Milestones | (1) Approved brand and target segment; (2) production-hardened GA with signed package; (3) first 5 paying customers; (4) $100K ARR; (5) $250K–$400K ARR with measured retention and gross margin; (6) repeatable sales motion and support model. |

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
production) is planned, separate from the completed milestone 12 operations
Phase 7. The checklist below maps the user-facing 1.0 categories to observed
status.

| 1.0 area | Current status | Remaining work | Estimated effort (PM) |
| --- | --- | --- | ---: |
| Complete workflow builder | **Mostly complete:** templates, drafts, all sections, validation, test runs, publish, versions, import/export, org scoping, UI tests. | Browser end-to-end test, accessibility and usability polish, release documentation for edge cases. | 1.5–2.5 |
| Organizations | **Mostly complete:** organizations, members, invitations, roles, ownership transfer, active-org isolation, agents UI, API service identities. | Service-identity management UI and admin polish, clearer onboarding and error recovery. | 1.5–2.5 |
| Declarative workflow execution | **Complete for validated paths:** run durability, leases, approvals, retries, batches, artifacts, review and QA. | Broaden real provider/media acceptance tests; close deferred audit event families; verify failure paths under load. | 1.0–2.0 |
| General-purpose workflows | **Engine is generic; content is narrow:** 18 step types and seven packages, mostly story/media plus onboarding, research, evaluate and `statement-of-work` examples. | Generic workflow templates, authoring guide, example packages for other domains, validation refinements. | 2.0–3.0 |
| Security and authorization | **Strong foundation:** RBAC, scopes, agents, TLS, pairing, audit, vault; dependency audits pass. | Independent security/penetration test and fixes; general rate limit; remote-runtime audit approach; broader audit coverage; document trust boundaries. | 3.0–4.0 |
| Operational reliability | **Good core durability; partial operations:** restart recovery, leases, package smoke; manual backups; no signing/update. | Code signing and notarization, automatic update check, scheduled or guided backup, upgrade/rollback end-to-end checks, real-device mobile verification, error-budget and load testing. | 4.0–6.0 |
| Documentation and UI quality | **Strong volume and design memory:** 51 docs, 24 designs; 453 UI tests; screenshot reports. | Browser E2E tests, accessibility pass, user onboarding and admin guides, resolve rebrand decision, align stale/historical docs. | 3.0–4.0 |
| Business operations (M12) | **Complete through Phase 7:** operations kernel, work items, commitments, rules/triggers, calendars/risk, resources/reservations, integrations, saved views/reports/exports, operations UI, 12 permissions, generic MCP tools and hardening proofs. | Production connectors beyond reference adapters, live vendor acceptance, browser E2E for operations pages, cloud/multi-tenancy. Optional post-M12 hardening. | 0 for M12; 4–8 optional |
| **Core 1.0 readiness subtotal** | | | **16.0–24.0** |

> Decision update (2026-12-23, #989): the owner selected Option 3. The
> conditional items below stay outside core 1.0 and are not funded unless a
> separate future decision reverses this. Effort ranges and totals remain the
> Revision 2 baseline.

**Conditional target-v1 items (only if the story-production scope stays in 1.0):**

| Conditional scope | Status | Effort (PM) |
| --- | --- | ---: |
| Phase 1 remaining story-domain routes and UI: project hierarchy, context, story bible, characters, canon, review inbox, QA continuity route. | Not built. Routes are named in the target design; data model and UI need design and tests. | 6.0–10.0 |
| Phase 6/7 real effect and generative video engines, plus a full episode run against real engines. | Fake engines only; real image, speech and music adapters exist. Full episode production is planned. | 6.0–10.0 |
| **Conditional subtotal** | | **12.0–20.0** |

**Total remaining 1.0 investment:**

| Scope choice | Productive PM | Loaded cost at $20,000/PM | Indicative calendar with 3–4 FTE |
| --- | ---: | ---: | --- |
| Core 1.0 readiness only | **16–24 PM** | **$0.32M–$0.48M** | 5–8 months |
| Full target v1 including story-domain and media items | **28–44 PM** | **$0.56M–$0.88M** | 8–12 months |

Confidence is **medium-low** because several items depend on product decisions
(for example, whether the story-domain features are still in scope), external
media engines and security test results. This estimate excludes enterprise
features needed for a commercial launch (SSO/SCIM, billing, compliance audit,
managed cloud, support organization); those belong to a commercial readiness
program.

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
| 7. Operations UI, MCP and hardening | Home attention counts, expanded approvals, related links, saved views (migration 14), accessible reports, bounded JSON/CSV exports with audit, generic MCP tools, migration/backup/restore proofs. | UI 453 tests and host 790 tests pass; browser E2E and a full host inference-runtime industry run are not included. |

**Residual work after M12:** production connectors beyond reference adapters,
live vendor acceptance, browser E2E for operations pages, cloud multi-tenancy
or SaaS hosting, SOC 2/ISO audits, native mobile apps, autonomous agent runtime,
agent business-data write scope, industry-specific modules, global support and
sales remain out of scope. Those are separate programs.

## 11. Methodology, assumptions, risks and confidence levels

### 11.1 How each estimate was calculated

| Estimate | Method | Evidence | Key uncertainty |
| --- | --- | --- | --- |
| Replacement cost | Bottom-up subsystem sizing in productive PM; three scenarios apply productivity, staffed/productive gap and loaded monthly rates. | Tracked code and test volume, architecture boundaries, CI and docs, plus BLS/Levels/Robert Half/Accelerance labor benchmarks. | Productivity, rework, how much target scope is included, geography and AI-assistance level. |
| Traditional timeline | Critical path plus parallel workstreams; team size limited by coordination; staffing includes onboarding and stabilization. | Milestone dependencies from subsystem table and architecture phase dependencies. | Parallelization limits, external provider timing, integration surprises. |
| Process cost | Process element breakdown and share of engineering capacity. | Ten CI checks, 2,688 passing tests, nightly/weekly review workflows, lock files, `AGENTS.md`. | External accounts, security operations and staffing are not in the repo. |
| Software asset value | Cost approach cross-checked with income and market reasoning; risk discounts for no revenue, verification gaps, brand and key person. | WIPO/UK cost-method guidance, pre-revenue marketplace evidence, small private SaaS multiples for context. | Buyer fit, team retention, IP/licence diligence, hidden remediation cost. |
| Commercial platform value | External market estimates, competitor evidence, pricing and valuation multiples; explicit speculative customer and revenue assumptions. | Analyst estimates, SEC filings, company announcements, private M&A multiple reports. | Market definition, willingness to pay, churn, growth, capital, competition and multiple compression. |
| 1.0 remaining work | Itemized gap list against target v1 phases and observed repository state. | `docs/design/architecture.md` phase table and current limits in README and code. | Product scope decisions, external engines, security findings. |
| Business operations layer | Bottom-up subsystem 11 sized from the implemented scope and code/test volume; adds 39.5 PM realistic direct effort and 6.5 PM extra assurance overhead. | `docs/design/business-operations-layer.md`, decision record, migration 14 and Phase 7 proof tests. | Real connectors and enterprise operations scope were excluded; maintenance and future extensions remain uncertain. |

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
| Replacement cost | **Medium** | 126 PM realistic estimate; 190k handwritten production lines; multi-language, multi-platform scope. | AI productivity, team seniority, scope cuts, compliance additions, geography. |
| Subsystem costs | **Medium** (low for media/MCP) | Feature scope, boundaries and test surface. | Live provider complexity, security findings, UI rewrites. |
| Timeline | **Medium** | Critical path and staffing model. | Hiring speed, parallelization, review speed, integration failures. |
| Process equivalent cost | **Medium** | Ten CI checks, test suites, docs, review rules. | External infrastructure, compliance requirements, team size. |
| Software asset value | **Low-medium** | Replacement cost, pre-revenue evidence and buyer-fit analysis. | A specific strategic buyer, team transfer, IP clarity, rebrand, pilot deals. |
| Market size data | **Medium** for reporting estimates; **low** for StoryForge addressable share | Analyst sources and definitions. | Definition changes, forecast vintage, market shifts. |
| Scenario B early product | **Low** | Small SaaS multiple evidence plus speculative customer assumptions. | First 5–10 customers, retention, willingness to pay, support cost. |
| Scenario C established platform | **Low** | Mature SaaS multiples and scale assumptions. | Capital, competition, NRR, growth, margin, public/private market regime. |
| 1.0 remaining work | **Medium-low** | Explicit architecture phase gaps and limits. | Owner scope decision on story-domain and media items. |
| Business operations layer | **Medium-high** | Implemented module, migration 14, 12 permissions, UI, MCP tools, host/UI/store tests and backup/restore proof. | Production connector work, enterprise cloud hardening, live vendor behavior. |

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
  live media validation and compliance are real product gaps.
- **Concentration risk:** key-person dependence affects delivery, maintenance,
  sale value and buyer willingness.
- **Evidence limits:** this is a repository and market-document review. No
  customer interviews, code execution beyond test/CI records, penetration test
  or legal review were performed.

## 12. Future baseline comparability

### 12.1 Baseline record

Future assessments should compare against these stored facts and method
settings, not against memory or informal estimates.

| Baseline field | December 2026 baseline value |
| --- | --- |
| Assessment date | 23 December 2026 (revision 2; first baseline 21 December 2026) |
| Repository baseline | `main` commit `a31cafb`; milestone 12 at `9b7c242`; PR #957 tree `3e3cf30` for CI counts |
| Evidence labels | Verified, Partially verified, Prototype/incomplete, Designed only, Planned |
| Product status | Pre-revenue, no customers, local-first host application with milestone 12 operations; 1.0 not complete |
| Code metrics | 118,025 handwritten C# lines; 13,684 generated C# lines; 32,105 Python lines; 40,169 handwritten UI TypeScript/TSX lines plus 23,709 generated schema lines; 68,765 C# test lines; 30,737 Python test lines; 25,213 UI test lines |
| Workflow and integration assets | 7 workflow packages; 21 integration definitions (11 inference, 10 media); 18 step types; 23 MCP tools; 242 application API paths |
| Automated verification | 2,688 passing tests (1,363 Python, 872 .NET, 453 UI); 22 Python skips; 10 CI checks green |
| Documentation | 51 Markdown files under `docs/` (22,761 lines); 24 design documents |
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

- A declared 1.0 release or major version milestone.
- Completion of a post-M12 business operations milestone, such as production
  connectors, cloud operations or agent business-data writes.
- First paying customer, first $100K ARR, or a meaningful revenue/retention
  dataset becoming available.
- Major architecture change: cloud multi-tenancy, enterprise SSO/SCIM, plugin
  SDK, multi-runtime scheduler, or major data-layer rewrite.
- Code-signing/notarization and automatic update release, or an external
  penetration test/SOC 2 audit.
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
| Repository commit and date | `a31cafb`, 23 Dec 2026 | | | |
| Handwritten production lines | 190,299 (C# 118,025; Python 32,105; UI 40,169; excludes generated schema) | | | |
| Tests passed and skipped | 2,688 passed; 22 skipped | | | |
| CI checks green | 10 of 10 | | | |
| Docs and design documents | 51 docs; 24 designs | | | |
| 1.0 readiness | Not complete; core remaining 16–24 PM | | | |
| Customers and ARR | None; $0 | | | |
| New functionality delivered since baseline | None (baseline; milestone 12 is included) | | | List major capabilities delivered; mark verified or partial |
| Technical maturity and verification gaps | Baseline gaps listed in §2.3 | | | Live engines, mobile devices, browser E2E, security findings |
| Commercial readiness | Pre-revenue; no customers, SSO, support or billing | | | Product, GTM, support and compliance progress |
| Realistic replacement cost | $2.2M–$2.9M | | | |
| Software asset value | $0.5M–$1.5M | | | |
| Scenario B / C values | B $0.6M–$1.7M; C $18M–$55M | | | |
| Market multiple and valuation conditions | Private median ~4x–4.5x; small deals ~3.3x; late-2026 public comps 1.3x–6.2x | | | Dated market benchmark changes |
| Labor rates and team composition | US remote loaded rates $15K/$18K/$22.5K per PM; 6/7/8 FTE | | | Rate benchmark, geography or team-mix changes |

Between revision 1 (21 December 2026) and revision 2 (23 December 2026),
milestone 12 business operations were delivered in commit `9b7c242`. The
revision 2 baseline includes that milestone; this matches the delivery recorded
in PR #956 and the revised README in PR #957.

To keep comparisons valid, future reports should keep these conventions unless
explicitly changed and explained: 160-hour productive PM, separate staffed and
productive PM, loaded monthly rates by scenario, evidence status labels, the
same subsystem list, and a dated source list. Method changes should be recorded
with the reason and restated for the baseline.

## 13. Sources and repository evidence

All external sources were retrieved on 21–22 December 2026; repository metrics were refreshed on 23 December 2026. Third-party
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

- Repository snapshot: `main` commit `a31cafb`; milestone 12 commit `9b7c242`; PR #957 tree `3e3cf30` CI check run (all 10 checks passed; Python 1,363 passed/22 skipped; .NET 872; UI 453).
- [`README.md`](../../README.md): current capabilities, limitations,
  architecture, contributing and checks.
- [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml): ten CI checks;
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

