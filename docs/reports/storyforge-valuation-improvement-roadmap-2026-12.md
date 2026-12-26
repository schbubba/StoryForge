# StoryForge valuation improvement roadmap — December 2026

| Field | Value |
| --- | --- |
| Assessment date | 23 December 2026 |
| Baseline report | [Revision 2 baseline valuation](storyforge-baseline-valuation-2026-12-revision-2.md) (23 Dec 2026) |
| Current baseline | [Revision 4 full-platform valuation](storyforge-full-platform-valuation-2026-12-25.md) (25 Dec 2026) |
| Repository baseline | `main` at `73950d6` (Revision 2 report baseline `a31cafb`) |
| Scope | Assessment and backlog creation only. No application code, configuration, schema, milestone, or product behavior was changed. |
| Independent review | The proposed backlog was reviewed independently before issue creation; findings were corrected before the issues were created. |

> **Update (2026-12-23, revision 3):** The post-backlog baseline is [Revision 3 baseline valuation](storyforge-baseline-valuation-2026-12.md). Of the 27 original child issues, 20 are closed (including #989) and 7 remain open; #960 is closed, parents #961–#963 remain open, follow-ups #997 and #998 are open, and #641 remains the rolling maintainability report. The backlog and effort ranges below remain the dated Revision 2 assessment record.
>
> **Update 2026-12-23 (#989):** The owner selected Option 3 for story-production
> scope. The `short-drama-episode` and `short-drama-production` packages moved
> from `workflows/` to `archive/workflows/` and are excluded from default
> distributions; their identities, versions and compatibility notes are
> preserved. The default distribution now has five general packages. Core 1.0
> remains the workflow builder, organizations and general workflows. No story
> routes, real effect/video engines or full episode run were added, and no
> valuation reset is implied. The repository snapshot bullets below describe
> the pre-decision state and are kept as historical assessment evidence. See
> [the story-production scope decision](../design/story-production-scope.md).
>
> **Update (2026-12-23, #988):** The owner retained StoryForge and cleaned
> user-visible legacy naming; compatibility identifiers remain. Formal brand
> clearance is a legal follow-up. See [brand decision](../design/brand-decision.md).
> The backlog table below is the dated baseline.
>
> **Update (2026-12-26, platform calendar design):** Follow-up issues for the
> [unified platform calendar design](../design/platform-calendar.md) were created
> as C1–C10: [#1104](https://github.com/schbubba/StoryForge/issues/1104) through
> [#1113](https://github.com/schbubba/StoryForge/issues/1113). They are proposed,
> unscheduled work (`priority:later`); no implementation has started and no
> milestone or valuation changed. See
> [Platform calendar follow-up roadmap](#14-platform-calendar-follow-up-roadmap-proposed)
> below.
>
> **Correction (2026-12-26, later merge):** C1–C10 are now implemented on
> `main` and issues #1104–#1113 are closed. The local-first slice, UI, feeds,
> Google OAuth and one-way/two-way sync code are present; live Google OAuth,
> live sync and manual subscriber checks are still unverified. See the
> [interoperability verification](../reports/platform-calendar-interoperability-verification.md)
> and [evaluation remediation report](evaluation-remediation-2026-12.md). The
> text immediately above and the dated roadmap table below record the earlier
> proposal state and are kept for history.

## 1. Executive summary

The current baseline is [Revision 4 full-platform valuation](storyforge-full-platform-valuation-2026-12-25.md). At the time of this roadmap, Revision 3 was the authoritative baseline and its replacement-cost, asset-value and commercial-scenario ranges were unchanged from Revision 2. Its central conclusions have not been overturned by later repository work: at Revision 3 the realistic engineering replacement cost was **$2.2M–$2.9M** (central **$2.5M**), the pre-revenue software asset value was **$0.5M–$1.5M** (central **$0.8M–$0.9M**), and value as a revenue business today is effectively **$0**. The Scenario B and Scenario C enterprise values are projections that require customers, revenue, retention, support, and market proof; they are not current asset values. This roadmap keeps replacement cost, software asset value, and speculative commercial enterprise value separate. The findings and backlog figures below remain the dated Revision 2 assessment record.

At the time of this roadmap (Revision 2, before the 23 December backlog closure), reassessment of the repository and GitHub state found:

- **33 Revision 2 gaps or requirements reassessed:** **1 completed/verified met**, **12 partially implemented**, **16 still open**, **1 conditional product-scope decision**, **2 deferred expansion areas**, and **1 deliberate non-goal**.
- **No implementation, verification, security, or commercial-readiness work was completed after Revision 2.** The current `main` adds only the revision 2 report update (`9d42387`) and the archival of revision 1 (`73950d6`). The current tree has **no application code, test, workflow, schema, or CI changes** after the report baseline. All 10 CI checks on `73950d6` are green.
- **One requirement is already met:** the 5–10 distinct declarative workflow requirement was satisfied at baseline by **seven** packages under `workflows/`. After #989, **five** general packages remain under `workflows/` and the two short-drama packages are archived under `archive/workflows/`; the default count is still within 5–10.
- **Backlog created:** **4 parent program issues** and **27 independently actionable child issues** (31 new issues). Priority is **9 P1** and **18 P2**; there are no P0 release-blocking findings. No existing open issue was reused; open issue **#641** remains the rolling maintainability report and is referenced. Archived issues **#674** and **#776** are replaced for active scheduling by the new physical-device and brand issues.
- **Remaining productive effort:** **36.0–58.5 PM** (midpoint about **47.25 PM**), split as **28.0–44.5 PM** core 1.0 quality/hardening (19 issues), **7.5–13.0 PM** commercial readiness (7 issues), and **0.5–1.0 PM** optional story-scope decision (1 issue). At the Revision 2 realistic effective rate of **$20,000 per productive PM**, that is about **$0.72M–$1.17M** of loaded engineering effort, excluding external legal, penetration-test, code-signing, device, provider, and certification costs.

This roadmap does not claim that completing the backlog raises the sale price. The backlog makes quality, security, and transfer claims testable and reduces identified diligence risk. The largest missing value drivers—customers, recurring revenue, retention, and market proof—remain outside an engineering backlog. Even after all 31 issues complete, a new valuation is still a buyer- and evidence-dependent exercise.

**Highest-impact improvements for buyer confidence and asset value:**

1. Resolve licence, contribution terms, and IP provenance (**#981**) and generate an SBOM/licence inventory (**#982**).
2. Complete security evidence: rate limiting (**#968**), audit coverage (**#969**), audited remote-runtime key roles (**#970**), trust-boundary documentation/disclosure (**#972**), then an independent penetration test and remediation (**#971**).
3. Make backup/restore complete and rehearsed, including scheduled retention, vault master-key rotation/recovery, and audit backup encryption (**#976**).
4. Convert product claims into repeatable evidence: browser E2E (**#973**), accessibility/usability (**#974**, **#966**), live provider/media acceptance (**#975**), real-package upgrade/rollback (**#977**), load/failure/recovery (**#978**), signed artifacts/update check (**#979**), and physical-device mobile verification (**#980**).
5. Improve transferability: service-identity UI (**#964**), organization onboarding/recovery (**#965**), workflow authoring examples/guide (**#967**), role-based guides (**#985**), compatibility policy (**#984**), maintainer handover/support (**#986**), deployment portability (**#987**), brand decision/migration (**#988**), coverage reporting (**#983**), and maintainability burn-down (**#990**).

**Remaining core 1.0 blockers (P1 core-quality issues):** seven issues — service-identity UI (#964), general host API rate limiting (#968), complete audit coverage (#969), auditable remote runtime/key roles (#970), browser E2E (#973), provider verification/live acceptance (#975), and full-instance backup/restore/key lifecycle (#976). Twelve additional P2 core-quality issues complete 1.0 hardening. Commercial readiness has seven issues (#971, #979, #981, #982, #984, #986, #988); SSO/SAML/OIDC and SCIM, cloud SaaS, compliance certifications, billing, support organization/SLA, native apps, production connectors/vendor acceptance, and autonomous agent runtime are explicitly deferred or out of scope, not 1.0 blockers.

## 2. Revision 2 baseline valuation

The baseline values below are reproduced from Revision 2 and must not be blended or treated as interchangeable.

| Measure | Revision 2 estimate | Basis and confidence |
| --- | --- | --- |
| Replacement cost (independent professional team, loaded labor) | Optimistic **$1.2M–$1.6M** (central **$1.4M**); Realistic **$2.2M–$2.9M** (central **$2.5M**); Conservative **$4.0M–$5.9M** (central **$5.0M**) | Bottom-up subsystem estimate, 86–188 productive person-months. Excludes hardware, provider usage, legal work, certification audits, and sales. **Medium confidence.** |
| Traditional development timeline | **16 months** (~6 FTE), **20 months** (~7 FTE), **28 months** (~8 FTE); ranges about 14–17, 18–22, 24–32 months | Staffed effort with onboarding, coordination, and stabilization. **Medium confidence.** |
| Software asset value (pre-revenue IP and technology) | **$0.5M–$1.5M**; central about **$0.8M–$0.9M** | Risk-adjusted cost and market evidence; about 20%–60% of realistic replacement cost. **Low-to-medium confidence.** |
| Potential commercial enterprise value today | **Effectively $0** as a revenue business | No customers or revenue. Scenario A technology sale **$0.5M–$1.5M**; Scenario B early product **$0.6M–$1.7M**; Scenario C **$18M–$55M** (central **$25M–$40M**), speculative. |

Key baseline metrics at Revision 2 (`a31cafb`): 118,025 handwritten C# lines, 32,105 Python production lines, 40,169 UI TypeScript/TSX lines, seven workflow packages, 21 integration definitions, 242 application API paths, 23 MCP tools, **2,688 passing tests** (1,363 Python, 872 .NET, 453 UI), 22 Python skips, 10 CI checks, 51 docs under `docs/`, and 24 design documents. The report's valuation bridge applies buyer alternative-build, missing-market-proof/brand/verification, and strategic-fit adjustments to realistic replacement cost; it is not a promise of sale price. Revision 2's main risks are code provenance/licensing, key-person concentration, architecture fit, unverified security claims, backup limitations, and external provider/API drift.

## 3. Current repository reassessment

### 3.1 Repository and GitHub state checked

- **Current `main`:** `73950d6`. Between the report baseline `a31cafb` and `73950d6`, only `#958` (revision 2 report update, `9d42387`) and `#959` (archive revision 1, `73950d6`) changed files; both are documentation-only commits. No application code, tests, CI workflows, schemas, or configuration changed.
- **CI:** the 10 checks on `73950d6` completed successfully: C# client, OpenAPI drift, Python tests, Package build, Python tests (Windows), UI, Package smoke on Windows and Ubuntu, Dependency audit, and Ruff. Test counts were not re-run for this report because no application or test files changed; the Revision 2 test counts remain the latest recorded CI evidence.
- **Workflow packages:** at the pre-decision snapshot, seven directories existed under `workflows/` — `evaluate-retry-example`, `example-story`, `freelancer-onboarding-kit`, `short-drama-episode`, `short-drama-production`, `statement-of-work`, and `workflow-idea-research`. After #989, the default set is the five general packages (`evaluate-retry-example`, `example-story`, `freelancer-onboarding-kit`, `statement-of-work`, `workflow-idea-research`); the two short-drama packages are archived under `archive/workflows/`. README now documents the five default packages.
- **Existing issues:** before this backlog, the only open issue was **#641**, the nightly rolling maintainability report. Its 22 Dec 2026 snapshot at `0247731` records **27 active findings**, **25 baselined findings**, and **0 expired suppressions**. No open pull requests existed. Archived #674 (mobile device verification) and #776 (rebrand) remain historical references.
- **Code/doc discrepancies verified:** `docs/design/architecture.md` says service-identity management stays on the API, there is no general rate limit, Playwright is not built, and signing/automatic updates are missing. `docs/design/security-audit.md` line 314 still says "No agent capability exists yet" although `AgentService.cs` emits agent lifecycle events. `docs/install-and-upgrade.md` confirms unsigned artifacts, separate partial backups, and no automatic update check. `docs/integration-responsibility-model.md` §8 records provider verification discrepancies; the verification/acceptance issues cover those limits.

### 3.2 Assessment method and limits

This assessment inspected Revision 2 in full, current `main`, the diff from the report baseline, workflows, deployment/backup/security docs, CI configuration, package manifests, and the live GitHub issue/PR/label state. Findings are marked complete only where repository evidence supports them, not because a design document describes them. No application or test code was changed, and no new test run or penetration test was performed. Estimates are planning ranges, not commitments or observed results.

### 3.3 Additional gaps found beyond the Revision 2 gap list

These are concrete gaps verified in the current tree that turn Revision 2 concerns into independently reviewable work:

| Area | Additional finding and evidence | Issue(s) |
| --- | --- | --- |
| Product completeness | Service identities are API-only; organization onboarding/lifecycle recovery is thin; builder lacks task-level usability and edge-case review; general workflow examples lack a general-purpose authoring guide | #964, #965, #966, #967 |
| Documentation consistency | `README.md` has a stale package count; no role-based operator/administrator/end-user guides; audit coverage text and agent events disagree | #985, #967, #969, #972 |
| Security and trust | No general host API rate limit; remote-runtime admin changes are not auditable; runtime administrative and inference keys are not split; restart-persistence for login/pairing limits is not specified; vault has no master-key rotation/recovery; audit backups have no encryption/retention policy; no trust-boundary overview or disclosure policy | #968–#972, #976 |
| Provider verification | Verification is not consistently tied to declared health response, startup gating, stale-check expiry, or changed health routes; no recorded live provider/media acceptance run | #975 |
| Data recovery | Host backups exclude runtime database, vault, audit trail, logs, and diagnostics; project backups omit record families; vault/audit backups are separate manual paths; no scheduled retention or clean-instance Linux/Windows restore drill | #976 |
| Release and operations | No signed artifact requirement exists in release checks; upgrade/rollback has no real-package end-to-end acceptance; load/failure/recovery claims lack a repeatable suite; deployment setup lacks bind warnings, redirect refusal, and host TLS rotation/re-pairing guidance | #977–#979, #987 |
| Mobile verification | Capacitor shell exists, but historical device verification is archived (#674); physical Android/iOS devices are not required by a current evidence gate | #980 |
| Architecture quality | Coverage percentage is not collected/published; 27 active maintainability findings include oversized host/security/operations/UI/Python modules; no bundled compatibility policy/changelog for API, packages, inference/step contracts, MCP, and storage | #983, #990, #984 |
| Commercial transferability | No root product licence, contribution terms, or provenance register; no SBOM/third-party licence inventory; no maintainer handover/support package; partial deployment portability; unresolved brand and short-drama scope | #981, #982, #986, #987, #988, #989 |

## 4. Findings already completed since Revision 2

**No implementation, verification, security, operational, or commercial-readiness gap was closed after Revision 2.** The two post-baseline commits are report maintenance: `9d42387` updates the baseline to revision 2 and `73950d6` archives revision 1. The current `main` adds no product capability, no new tests, no CI check, no signing, no restore enhancement, and no licence or documentation correction. No existing issue was closed or changed for this exercise.

One requirement in the assessment was verified as already met rather than newly delivered:

| Requirement | Current status | Evidence | Handling |
| --- | --- | --- | --- |
| 5–10 distinct declarative workflows | **Completed at baseline** | At the Revision 2 baseline seven packages existed under `workflows/`: `evaluate-retry-example`, `example-story`, `freelancer-onboarding-kit`, `short-drama-episode`, `short-drama-production`, `statement-of-work`, `workflow-idea-research`. After #989, five general packages remain under `workflows/` and the two short-drama packages are archived under `archive/workflows/`. | No new count issue. Documentation accuracy and general-purpose examples are handled by #967 and #985; README package count is now five default packages. |

`short-drama-production` validates and runs using fake effect/video engines; it does not close the conditional story-production scope. The former story domain and real effect/video engines remain conditional (12–20 PM in Revision 2). Issue #989 decided Option 3 on 2026-12-23: the story packages are archived and out of scope unless separately funded.

## 5. Remaining gaps and evidence

### 5.1 Revision 2 gap register (33 items)

Status definitions: **Completed** = requirement verified met; **Partial** = implementation or documentation exists but verification/coverage is incomplete; **Open** = not implemented or not evidenced; **Conditional** = only in scope if the separate story-production decision is made; **Deferred expansion** = intentionally outside core 1.0 and this backlog; **Deliberate non-goal** = explicitly out of scope.

| # | Gap | Status | Current repository evidence | Backlog item(s) |
| ---: | --- | --- | --- | --- |
| 1 | Browser end-to-end coverage for primary journeys | Open | UI suite is Vitest component tests (453 tests); `ui/package.json` has no Playwright and architecture §10.1 says browser E2E is not built; CI has no browser job. | #973 |
| 2 | Accessibility and usability verification | Partial | 453 component tests and responsive screenshot review exist (F1–F3 findings); no formal accessibility audit or browser-level checks. | #974, #966 |
| 3 | Workflow-builder authoring docs and edge-case coverage | Partial | Builder features and design docs exist; edge-case/release guidance and browser authoring journey are incomplete; authoring guide is absent. | #966, #967, #973 |
| 4 | Service-identity management UI | Partial | Host API/RBAC supports service identities; architecture says management stays on the API; Organizations page has no surface. | #964 |
| 5 | Organization onboarding and lifecycle recovery UX | Partial | Organization create/switch, members, invitations, roles, ownership transfer, lifecycle and agents UI exist; onboarding/error-recovery flow is thin. | #965 |
| 6 | General-purpose workflow examples and templates | Partial | Five default packages exist under `workflows/`, plus two archived story examples under `archive/workflows/`; no general-purpose authoring guide and uneven package docs. | #967 |
| 7 | 5–10 distinct declarative workflows | Completed | Five general packages exist under `workflows/`; README documents five default packages. Two archived story packages preserve compatibility. | None |
| 8 | Story-production scope (story routes/UI, real effect/video engines) | Decided (out of scope) | Story-domain routes/UI are not built; effect/video engines are fake; Revision 2 estimates 12–20 PM conditional scope. #989 selected Option 3: story packages archived under `archive/workflows/`, not shipped by default, no valuation reset. | #989 (decision recorded 2026-12-23) |
| 9 | Independent penetration test and remediation | Open | No external penetration test, SOC 2, or ISO report; internal tests and design security exist. Revision 2 §7.4/§8.6 flag unverified claims. | #971 |
| 10 | Security trust-boundary overview and disclosure policy | Open | No root disclosure policy or consolidated trust-boundary document; security-audit design has deferred rows and stale agent text. | #972, #969 |
| 11 | General host API rate limiting and abuse controls | Open | `docs/design/architecture.md` says there is no general rate limit; login/pairing, MCP and operations inbound limits exist only. | #968 |
| 12 | Remote-runtime administration audit and runtime key-role split | Open | `docs/install-and-upgrade.md` says remote runtime cannot reach loopback audit listener; separate admin/inference keys are not built (architecture §10.1; install docs). | #970 |
| 13 | Audit coverage and cross-store consistency | Partial | Mandatory core events and hash chain exist; deferred event families (artifact upload/export/download, project upload, batch download, QA access, provider model calls, batch lifecycle, revisions/QA decisions, package validation, host connection/grant changes, model lifecycle, startup/shutdown, backup/diagnostics/owner-reset) remain; `AgentService.cs` emits lifecycle events while `security-audit.md` line 314 says no agent capability exists. | #969 |
| 14 | Secret handling and key lifecycle / rotation | Partial | Encrypted runtime vault, token hashing, TLS and redaction exist; no master-key rotation/recovery, external KMS guidance, or audit backup encryption/retention. | #976, #972 |
| 15 | Live provider and media-engine acceptance | Open | Runtime tests use mocks/fakes; no automated live provider/media acceptance; `docs/integration-responsibility-model.md` §8 records verification discrepancies (HTTP 200 only, startup not gated, changed health route handling). | #975 |
| 16 | Full-instance backup, restore, and scheduling | Partial | `HostBackupService.cs` excludes vault/runtime/audit/logs/diagnostics; `ProjectBackup.cs` omits record families and operations data; audit/vault have separate manual paths; no schedule or unified clean-instance drill. | #976 |
| 17 | Upgrade and rollback end-to-end with real packages | Partial | `install.sh`/`install.ps1` support upgrade/rollback and unit tests cover helpers; package smoke starts fresh packages only, with no real-package upgrade/rollback evidence. | #977 |
| 18 | Load, concurrency, failure, and recovery testing | Open | Core durability/restart recovery tests exist; no repeatable load/failure-injection suite, measurements, or supported-limit documentation. | #978 |
| 19 | Code signing, notarization, and update mechanism | Open | No signing key; `docs/install-and-upgrade.md` says artifacts are unsigned; packaging scripts do not sign; no automatic update check. | #979 |
| 20 | Real Android and iOS device acceptance | Open | Capacitor connect shell exists; historical device gap is archived as #674; no current physical-device matrix or evidence gate. | #980 |
| 21 | Production connectors and live vendor acceptance | Deferred expansion | Milestone 12 operations has reference adapters, fake resolvers, and local inbound/action outbox; production connectors, public webhooks, and live vendor acceptance remain out of scope per Revision 2 §10.2. | Separate program, not this backlog |
| 22 | Cloud/SaaS/enterprise expansion | Deferred expansion | One host owns one data directory; no cloud multi-tenancy, SSO/SAML/OIDC + SCIM, HA/scale, compliance certifications, billing/metering, support organization/SLA, or native mobile apps (Revision 2 §8.6, §10.2). | Separate program, not this backlog |
| 23 | Maintainability and module concentration | Partial | Open #641 tracks **27 active findings** (22 Dec 2026 snapshot `0247731`, 25 baselined, 0 expired); large modules include `OperationsEndpoints.Work.cs` (1,919 lines), `RbacAuthorization.cs` (1,148), `SecurityStore.cs` (966), `WorkflowRunApi.cs` (882), `AuthEndpoints.cs` (957), UI components. | #990 |
| 24 | Test-coverage reporting | Open | CI runs tests but no coverage collection/publishing; `coverlet.collector` appears only in test assets; no pytest-cov/vitest coverage configuration or report artifact. | #983 |
| 25 | Product licence, contribution terms, and IP provenance | Open | No root `LICENSE`, `NOTICE`, or `CONTRIBUTING.md`; legacy `storivara` identifiers and brand marks remain; AI-assistant attribution exists; no provenance register. | #981 |
| 26 | SBOM and third-party licence inventory | Open | NuGet/Python/npm lock files and vulnerability audits exist; no SBOM generator, licence scan/inventory, or licence policy output in scripts/CI. | #982 |
| 27 | API, package, and data-schema compatibility policy | Open | Architecture says `/api` is v1 but not frozen until first external client; inference/step/package versions exist; no compatibility/deprecation/changelog policy. | #984 |
| 28 | Docs for operators, administrators, and end users; stale doc alignment | Partial | 51 docs and 24 designs are design-heavy; no role-based guides; README package count is stale; docs index/consistency is incomplete. | #985, #967, #969 |
| 29 | Maintainer handover, support, and key-person risk | Open | Knowledge/ownership is concentrated in one owner; no handover package, subsystem ownership map, release ownership checklist, incident/support escalation, or known-risk index. | #986 |
| 30 | Deployment portability and remote-runtime setup | Partial | Local/Network mode, TLS, headless server notes, install/upgrade docs exist; remote runtime is only partially verified; bind warning, redirect refusal, host TLS rotation/re-pairing guidance are missing. | #987 |
| 31 | Brand decision and legacy naming migration | Open | No approved name, trademark clearance, domain/social decision, or rename PR; legacy `storivara`/`dev.storivara` and package identifiers remain; archived #776 is historical context. | #988 |
| 32 | Autonomous agent runtime and agent business-data writes | Deliberate non-goal | Organization agents have identities, scopes, attribution, and audit; no autonomous loop/runtime or business-data write scope. Revision 2 §10.2 keeps these out of scope. | None (explicit non-goal) |
| 33 | External provider/API/model drift risk | Open | Lock files pin packages, not remote services; provider verification is incomplete and live acceptance is not recorded; external APIs and model behavior can change outside the repository. | #975, #987 |

**Count check:** 33 items = **1 completed** (#7) + **12 partial** (#2, #3, #4, #5, #6, #13, #14, #16, #17, #23, #28, #30) + **16 open** (#1, #9, #10, #11, #12, #15, #18, #19, #20, #24, #25, #26, #27, #29, #31, #33) + **1 conditional** (#8) + **2 deferred expansion** (#21, #22) + **1 deliberate non-goal** (#32).

[Full issue list](#6-prioritized-issue-backlog-with-github-links) — see below.

## 6. Prioritized issue backlog with GitHub links

All 31 issues were newly created against `schbubba/StoryForge`. Existing repository labels are used: P1 maps to `priority:high` and P2 maps to `priority:medium`; no milestones were assigned and no existing milestone was changed. Every issue includes problem, repository evidence, scope, acceptance criteria, verification, documentation, dependencies, priority, product-scope classification, qualitative asset-value contribution, and security/compatibility considerations. No existing open issue was reused; #641 is referenced as the rolling maintainability report. Archived #674 and #776 are replaced for active scheduling by #980 and #988.

### W1 — Core 1.0 product surface and authoring experience

Parent: [#960](https://github.com/schbubba/StoryForge/issues/960) — *Program: Complete the core 1.0 product surface and authoring experience* (P1). **3.5–6.0 PM.**

| Issue | Title | Priority | Scope | PM |
| --- | --- | --- | --- | ---: |
| [#964](https://github.com/schbubba/StoryForge/issues/964) | Add service-identity management to the Organizations UI | P1 | Core 1.0 quality or hardening | 1.0–1.5 |
| [#965](https://github.com/schbubba/StoryForge/issues/965) | Improve organization onboarding, lifecycle, and recovery UX | P2 | Core 1.0 quality or hardening | 0.5–1.0 |
| [#966](https://github.com/schbubba/StoryForge/issues/966) | Review workflow-builder authoring usability and document edge cases | P2 | Core 1.0 quality or hardening | 0.5–1.0 |
| [#967](https://github.com/schbubba/StoryForge/issues/967) | Publish acceptance-tested general-purpose workflow examples and an authoring guide | P2 | Core 1.0 quality or hardening | 1.5–2.5 |

### W2 — Security and trust hardening

Parent: [#961](https://github.com/schbubba/StoryForge/issues/961) — *Program: Security and trust hardening for 1.0* (P1). **7.5–12.0 PM.**

| Issue | Title | Priority | Scope | PM |
| --- | --- | --- | --- | ---: |
| [#968](https://github.com/schbubba/StoryForge/issues/968) | Add general host API rate limiting and abuse controls | P1 | Core 1.0 quality or hardening | 1.0–1.5 |
| [#969](https://github.com/schbubba/StoryForge/issues/969) | Complete security audit coverage and document consistency guarantees | P1 | Core 1.0 quality or hardening | 2.0–3.0 |
| [#970](https://github.com/schbubba/StoryForge/issues/970) | Make remote runtime administration auditable and split runtime key roles | P1 | Core 1.0 quality or hardening | 2.5–4.0 |
| [#971](https://github.com/schbubba/StoryForge/issues/971) | Run an independent penetration test and close verified findings | P1 | Commercial readiness | 1.5–2.5 |
| [#972](https://github.com/schbubba/StoryForge/issues/972) | Publish security trust-boundary documentation and a vulnerability disclosure policy | P2 | Core 1.0 quality or hardening | 0.5–1.0 |

### W3 — Production reliability and independent verification

Parent: [#962](https://github.com/schbubba/StoryForge/issues/962) — *Program: Production reliability and independent verification* (P1). **12.0–19.0 PM.**

| Issue | Title | Priority | Scope | PM |
| --- | --- | --- | --- | ---: |
| [#973](https://github.com/schbubba/StoryForge/issues/973) | Add browser end-to-end tests for the primary user journeys | P1 | Core 1.0 quality or hardening | 1.5–2.5 |
| [#974](https://github.com/schbubba/StoryForge/issues/974) | Verify and fix accessibility across the main web UI | P2 | Core 1.0 quality or hardening | 1.0–1.5 |
| [#975](https://github.com/schbubba/StoryForge/issues/975) | Harden provider verification and add opt-in live provider and media acceptance tests | P1 | Core 1.0 quality or hardening | 2.0–3.0 |
| [#976](https://github.com/schbubba/StoryForge/issues/976) | Deliver and test full-instance backup, restore, and scheduled retention | P1 | Core 1.0 quality or hardening | 3.0–4.5 |
| [#977](https://github.com/schbubba/StoryForge/issues/977) | Add real-package upgrade and rollback acceptance coverage | P2 | Core 1.0 quality or hardening | 1.0–1.5 |
| [#978](https://github.com/schbubba/StoryForge/issues/978) | Add load, failure-injection, and recovery acceptance tests | P2 | Core 1.0 quality or hardening | 1.5–2.5 |
| [#979](https://github.com/schbubba/StoryForge/issues/979) | Add signed release artifacts and a verified update-check flow | P2 | Commercial readiness | 1.5–2.5 |
| [#980](https://github.com/schbubba/StoryForge/issues/980) | Verify the Android and iOS connect shell on physical devices | P2 | Core 1.0 quality or hardening | 0.5–1.0 |

### W4 — Commercial and transferability readiness

Parent: [#963](https://github.com/schbubba/StoryForge/issues/963) — *Program: Commercial and transferability readiness* (P2). **13.0–21.5 PM.**

| Issue | Title | Priority | Scope | PM |
| --- | --- | --- | --- | ---: |
| [#981](https://github.com/schbubba/StoryForge/issues/981) | Resolve the product licence, contribution terms, and IP provenance record | P1 | Commercial readiness | 1.0–2.0 |
| [#982](https://github.com/schbubba/StoryForge/issues/982) | Generate a software bill of materials and third-party licence inventory | P2 | Commercial readiness | 0.5–1.0 |
| [#983](https://github.com/schbubba/StoryForge/issues/983) | Publish cross-stack test-coverage reporting in CI | P2 | Core 1.0 quality or hardening | 0.5–1.0 |
| [#984](https://github.com/schbubba/StoryForge/issues/984) | Define API, workflow-package, and data-schema compatibility policy | P2 | Commercial readiness | 0.5–1.0 |
| [#985](https://github.com/schbubba/StoryForge/issues/985) | Publish role-based operator, administrator, and end-user guides | P2 | Core 1.0 quality or hardening | 1.5–2.5 |
| [#986](https://github.com/schbubba/StoryForge/issues/986) | Create a maintainer handover and support-readiness package | P2 | Commercial readiness | 1.0–1.5 |
| [#987](https://github.com/schbubba/StoryForge/issues/987) | Verify and document self-hosted deployment portability and remote-runtime setup | P2 | Core 1.0 quality or hardening | 2.0–3.0 |
| [#988](https://github.com/schbubba/StoryForge/issues/988) | Resolve the product brand and execute the migration plan | P2 | Commercial readiness | 1.5–2.5 |
| [#989](https://github.com/schbubba/StoryForge/issues/989) | Decide the long-term scope of short-drama production outside core 1.0 | P2 | Optional future enhancement | 0.5–1.0 |
| [#990](https://github.com/schbubba/StoryForge/issues/990) | Burn down active maintainability findings and split oversized modules | P2 | Core 1.0 quality or hardening | 4.0–6.0 |

**Existing issue accounting:** 31 new issues created (4 parents + 27 children); 0 existing open issues reused; #641 referenced; archived #674/#776 referenced as replaced rather than reopened.

## 7. Workstream dependencies

| Issue / workstream | Depends on or must coordinate with | Why |
| --- | --- | --- |
| #964, #965, #966 (product UI/usability) | **Depends on #973** (browser E2E); #974 for accessibility | Final browser journeys and edge-case checks need the E2E suite; UI changes must pass accessibility checks. |
| #967 (workflow examples/authoring guide) | Coordinate with #985; package-count/doc index with #985; live examples with #975 | Package docs and root README consistency must have one owner; live examples need provider acceptance. |
| #974 (accessibility) | **Depends on #973** | Automated accessibility checks run inside the browser suite. |
| #985 (role-based guides) | **Final acceptance waits for #964, #965, #976, #977, #979, #987, #988** | Guides must describe built, tested behavior, not target behavior. |
| #987 (deployment portability) | **Depends on #970** for audited remote-runtime acceptance; coordinate #976, #977, #979 | Remote-runtime deployment cannot claim audited administration until #970 lands; host TLS rotation must not be confused with runtime TLS/mobile pinning. |
| #990 (maintainability burn-down) | **Sequence after or rebase against #969, #970, #976**; related #983 | Large security/audit/backup modules will be edited by those issues; splits must not collide or weaken behavior. |
| #971 (penetration test) | Best scheduled after #968–#970, #972 are in place; related #976 | Testing hardened controls gives more useful findings; any verified findings become remediation work with its own evidence. |
| #975 (live provider/media acceptance) | External provider credentials/test accounts; coordinate #967, #989 | Completion requires recorded live runs; missing credentials leave it blocked, not complete. |
| #979 (signing/update) | Code-signing certificate and key custody; coordinate #982, #977, #987 | A dry-run cannot satisfy the signed-artifact definition of done; SBOM and release evidence should match the signed build. |
| #980 (physical devices) | Physical Android/iOS devices; coordinate #987 | Emulators may supplement but not replace physical-device signoff; certificate re-pairing guidance belongs with deployment portability. |
| #981 (licence/provenance) | Owner/legal decision; feeds #982, #988, #986 | Licence terms and legal clearance must exist before SBOM policy, brand migration, or handover claims. |
| #988 (brand) | Owner/legal/trademark decision; coordinate #981, #985 | Brand migration cannot complete before legal clearance; final guides wait for the migration decision. |
| #989 (story scope) | Owner/product decision; no core 1.0 dependency | Any funded story program must be separately scoped and estimated; it does not block general workflow 1.0 work. |
| #972 (security docs/disclosure) | Coordinate #969, #970, #971, #986 | One security disclosure policy; handover references it rather than duplicating it. |
| #982 (SBOM/licence inventory) | Coordinate #981, #979, #986 | Licence policy needs owner decisions; release evidence should attach the SBOM to signed artifacts. |

No dependency in this backlog silently changes an existing milestone, closes #641, or brings short-drama production into core 1.0.

## 8. Suggested implementation sequence

The sequence uses parallel tracks and external lead-time items. Calendar duration depends on staffing and on legal, certificate, device, and credential availability; PM ranges are in §9.

| Stage | Focus | Issues | Exit evidence |
| --- | --- | --- | --- |
| **0. Start decisions and unblockers immediately** | Legal/product decisions and measurement foundations that have long lead times | #981 (licence/provenance), #989 (story scope), #988 (brand decision/clearance), #971 scheduling, #983 (coverage baseline), #982 (SBOM start) | Owner decisions recorded; legal/procurement lead times started; coverage baseline and SBOM draft visible. |
| **1. Core verification and security foundations** | Repeatable evidence and core controls | #973 (browser E2E), #968 (rate limit), #969 (audit coverage), #976 (backup/restore/key lifecycle), #967 (workflow examples/guide), #972 (security docs/disclosure) | E2E/accessibility scaffold running; rate limits and audit tests pass; clean-instance Linux/Windows restore evidence; docs/coverage updated. |
| **2. Core 1.0 product and remaining P1 controls** | Close core product surface and provider/remote boundaries | #964 (service-identity UI, after #973), #965, #966, #974, #970 (remote runtime audit/key roles), #975 (live provider/media), with #977/#978 in parallel | Service identities manageable in UI; org/builder journeys pass browser E2E; remote runtime auditable; live provider/media matrix recorded; upgrade/load evidence recorded. |
| **3. Commercial release and transferability** | Release trust, support, and buyer diligence | #979 (signed artifacts/update), #987 (deployment portability, after #970), #984 (compatibility policy), #985 (role guides, after dependencies), #986 (handover), #988 migration execution | Signed artifact and verified update metadata; deployment guide exercises clean host with TLS rotation; compatibility/changelog published; role guides and handover walkthrough complete. |
| **4. Independent validation and debt close-out** | External validation and maintainability | #971 penetration test and remediation, #980 physical devices, #990 maintainability burn-down after #969/#970/#976; revisit #989 only if separately funded | Reported penetration findings closed or explicitly accepted; physical-device matrix signed off; active #641 findings reduced by the required measurable threshold; reassessment (§13). |

**Critical path:** #973 → #964/#965/#966 → #985; #970 → #987 → #985; #988 → #985; #969/#970/#976 → #990; #968/#969/#970/#972 → #971. Quick, independent improvements (#981, #982, #983, #968, #973) can start immediately without waiting for the full program.

## 9. Estimated productive person-months by workstream

Estimates use the Revision 2 definition of one productive PM = 160 useful engineering, QA, review, or documentation hours. They exclude external legal fees, penetration-test contract fees, code-signing certificate/notarization costs, physical-device purchase or device-lab costs, provider usage, certification audits, and sales/marketing.

| Workstream | Issues | Productive PM |
| --- | ---: | ---: |
| W1 — Core product surface and authoring | 4 | **3.5–6.0** |
| W2 — Security and trust | 5 | **7.5–12.0** |
| W3 — Production reliability and verification | 8 | **12.0–19.0** |
| W4 — Commercial and transferability | 10 | **13.0–21.5** |
| **Total backlog** | **27** | **36.0–58.5** (midpoint **47.25**) |

| Product-scope classification | Issues | Productive PM |
| --- | ---: | ---: |
| Core 1.0 quality or hardening | 19 | **28.0–44.5** |
| Commercial readiness | 7 | **7.5–13.0** |
| Optional future enhancement (story-scope decision only) | 1 | **0.5–1.0** |
| **Total** | **27** | **36.0–58.5** |

**Cost illustration, not a valuation:** at the Revision 2 realistic effective rate of **$20,000 per productive PM**, 36.0–58.5 PM is about **$0.72M–$1.17M** of loaded labor. At the optimistic/conservative effective rates ($16,750/$26,800 per PM) the ranges would be roughly $0.60M–$0.98M and $0.96M–$1.57M before external costs. These are effort-cost ranges, not a revised asset value.

**Why this differs from the Revision 2 core 1.0 subtotal of 16–24 PM:** Revision 2 grouped broad 1.0 areas and excluded commercial readiness; this bottom-up backlog adds explicit verification, security hardening, backup/signing/accessibility/device evidence, licence/provenance, SBOM, role-based guides, compatibility, handover, brand, coverage, maintainability burn-down, and deployment portability. The scopes are not identical and must not be added together or double-counted. If #989 selects an optional story-production program, Revision 2 estimates **12–20 PM** separately; enterprise/SaaS expansion (for example SSO/SAML/OIDC, SCIM, cloud multi-tenancy, compliance, billing) remains separate and was estimated at 20–40+ PM in Revision 2 sensitivity analysis, not in this total.

## 10. Core 1.0 versus commercial-readiness scope

**Core 1.0 requirement:** StoryForge 1.0 requires a **workflow builder and organizations**, with **5–10 distinct declarative workflows**. Both pillars exist but are not fully complete as a product surface, and the workflow-count requirement is met by five default general packages after #989 archived the two story packages. The former short-drama production scope is **not** restored to core 1.0.

| Classification | Count | Items |
| --- | ---: | --- |
| Core 1.0 quality or hardening | 19 | W1: #964, #965, #966, #967. W2: #968, #969, #970, #972. W3: #973, #974, #975, #976, #977, #978, #980. W4: #983, #985, #987, #990. |
| Commercial readiness | 7 | #971 (independent penetration test), #979 (signed releases/update check), #981 (licence/provenance), #982 (SBOM/licence inventory), #984 (compatibility policy), #986 (handover/support), #988 (brand). |
| Optional future enhancement | 1 | #989 decided Option 3 on 2026-12-23: story packages archived under `archive/workflows/`, out of default distribution. |
| Enterprise/SaaS expansion — deferred | — | SSO/SAML/OIDC + SCIM, cloud multi-tenancy/SaaS, horizontal scale/HA, SOC 2/ISO certifications, billing/metering, support organization/SLA, production connectors and live vendor acceptance, native mobile apps, autonomous agent runtime/agent business-data writes. |

**Remaining core 1.0 blockers (P1):** #964 (service-identity UI), #968 (general API rate limiting), #969 (audit coverage), #970 (remote-runtime audit/key roles), #973 (browser E2E), #975 (provider verification/live acceptance), #976 (full backup/restore/key lifecycle). The remaining 12 core issues are P2 hardening required to finish 1.0 quality, not release-blocking P0 items.

**Commercial-readiness gaps:** the seven commercial issues above plus deferred enterprise/SaaS capabilities. Commercial features such as SSO/SCIM, billing, compliance certifications, a support organization/SLA, and cloud SaaS are **not** classified as 1.0 blockers. They are expansion choices that should be justified by actual buyer requirements and funded separately. Existing milestones M10/M11/M12 were not changed or assigned.

**Story-production scope:** #989 recorded an owner decision on 2026-12-23. The owner selected Option 3: archive the two story packages under `archive/workflows/` with compatibility notes, exclude them from default distributions, and keep story production out of core 1.0. No story-domain routes, real effect/video engines, or full episode run are created by this backlog.

## 11. Valuation drivers and buyer-confidence improvements

This table separates what the backlog can realistically change. **Replacement cost** is the cost to reproduce the software. **Software asset value** is what a buyer will pay today for the pre-revenue asset. **Commercial enterprise value** is a revenue-business value, which today is effectively $0 and is not created by engineering cleanup.

| Workstream | Current limitation | Why a buyer cares | What changes when complete | Objective completion evidence | Valuation lever and limits |
| --- | --- | --- | --- | --- | --- |
| **W1 — Product surface** (#960) | Service identities API-only; thin org recovery; builder lacks browser/usability evidence; examples under-documented | Buyer or new team must operate the builder and organizations without founder help | Service identities manageable in UI; tested onboarding/recovery; authoring/usability edge cases documented; general workflows and guide published | Browser E2E for service-identity/org/builder journeys; component/API tests; seven package docs and authoring guide; acceptance run | Improves product completeness and transferability; supports the two core 1.0 pillars. Does not create market demand or justify a specific price increase. |
| **W2 — Security and trust** (#961) | No general API rate limit; deferred audit families and doc mismatch; unaudited remote runtime admin and shared key role; no independent penetration test; no trust overview/disclosure policy | Security and privacy claims are a core differentiator; buyers discount unverified claims and may require a penetration test | Documented rate limits; audited, consistent security events; remote runtime audit and split admin/inference keys; independent test and remediation; trust boundaries and disclosure policy | Unit/integration/RBAC/audit tests; remote-runtime acceptance; independent penetration-test report with buyer-facing summary, stored/linked as required by #971, and closed/accepted findings; SECURITY.md/trust-boundary doc | Reduces technical risk and security diligence discount; validates existing design. External test fees and possible findings are outside PM; completion does not guarantee a security certification or sale price. |
| **W3 — Reliability and verification** (#962) | No browser E2E; accessibility unverified; live provider/media outside automation; partial manual backups; upgrade/load/signing/device gaps | Buyer will test whether the product works in a real browser, recovers data, upgrades safely, and has trustworthy releases | E2E/accessibility evidence; recorded live provider/media runs; clean-instance restore and scheduled retention; real-package upgrade/rollback; load/failure measurements; signed artifact and verified update check; physical-device matrix | CI browser/accessibility jobs; restore drill on Linux and Windows; recorded provider/device matrices with date/commit; upgrade job; signed artifact verification; load report | Converts reliability claims into repeatable evidence; lowers production and release risk. Credentials, hardware, signing certificates, and provider accounts can block completion; evidence is a point-in-time result, not ongoing service quality. |
| **W4 — Commercial/transferability** (#963) | No product licence/contribution terms or provenance record; no SBOM/licence inventory; no compatibility policy; incomplete role guides/handover; partial deployment portability; unresolved brand and story scope; 27 maintainability findings; no coverage metric | A buyer cannot conveniently acquire, integrate, operate, or maintain the asset without legal and key-person uncertainty | Clean licence/provenance record; SBOM and policy; compatibility/changelog; role guides; handover/support package; portability guide; brand migration; explicit story decision; coverage reporting; measurable maintainability reduction | Owner/legal signoff; CI SBOM/licence artifacts; link/command checks; deployment/upgrade evidence; handover walkthrough; coverage/maintainability trend; dated scope/brand decisions | Reduces legal, key-person, support, and integration risk; improves transferability and defensibility of the existing asset. Legal fees and brand clearance are external; documentation does not create revenue or guarantee a higher sale price. |

**Highest-impact buyer-confidence improvements (in order):**

1. **Clean diligence:** #981 licence/provenance and #982 SBOM/licence inventory remove a gating legal uncertainty and make third-party obligations inspectable.
2. **Validated security:** #971 independent penetration test plus #968–#970 and #972 turn the strongest differentiator into independently checked evidence.
3. **Recoverable data:** #976 full-instance backup/restore, retention, audit backup encryption, and vault key rotation address a concrete data-loss and continuity concern.
4. **Verified product paths:** #973 browser E2E, #974/#966 usability/accessibility, #975 live provider/media acceptance, #977 upgrade/rollback, #978 load/failure, and #980 physical devices replace assumptions with evidence.
5. **Trustworthy releases:** #979 signed artifacts and update check reduce supply-chain and procurement friction.
6. **Transferable operations:** #984 compatibility policy, #985 role guides, #986 handover, #987 deployment portability, and #988 brand resolution reduce key-person dependency and integration risk.

**Revision 2 risks addressed:** code provenance/licensing (#981/#982), key-person concentration (#985/#986/#990), security claims (#968–#972), data/backup limits (#976), deployment/signing gaps (#977/#979/#987), and verification/brand gaps (#973–#980/#988). **Not addressed:** customer demand, revenue, retention, reference customers, market position, and enterprise/SaaS expansion. Those require commercial execution beyond this backlog.

## 12. Remaining risks after the proposed backlog

Even if all 31 issues complete with evidence, the following risks remain and limit any valuation conclusion:

- **No commercial proof.** StoryForge still has no customers, revenue, retention, reference cases, pricing validation, or sales channel. Software asset value remains pre-revenue and Scenario B/C values remain speculative until commercial evidence exists.
- **Enterprise/SaaS gaps.** SSO/SAML/OIDC + SCIM, cloud multi-tenancy/SaaS, horizontal scaling and HA, SOC 2/ISO certification, billing/metering, support organization/SLA, production connectors and live vendor acceptance, native mobile apps, and an autonomous agent runtime are deferred. A buyer needing those capabilities must fund a separate program.
- **Story-production scope is decided and out of scope.** #989 selected Option 3 on 2026-12-23: the story packages are archived under `archive/workflows/`, the default distribution ships five general packages, and no valuation reset is implied. If an owner later funds a story program, Revision 2 estimates another 12–20 PM (story-domain routes/UI plus real effect/video engines); until then, effect/video engines remain fake and full episode runs are unsupported.
- **Key-person concentration is reduced, not eliminated.** Role guides, handover materials, and maintainability work reduce transfer risk, but a buyer may still require founder transition support, team retention, or a longer handover period.
- **External API and model drift.** Live provider/media acceptance captures a point-in-time result. Provider contracts, model outputs, pricing, and availability can change outside the repository; ongoing monitoring and maintenance are still required.
- **Credential, hardware, and external lead-time dependencies.** #975 needs real provider/media credentials; #979 needs signing keys/certificates; #980 needs physical Android/iOS devices; #971 needs an external tester; #981/#988 need owner/legal/trademark decisions. Missing inputs leave the relevant issue open and blocked, not complete.
- **Security findings may expand scope.** A penetration test can reveal issues not covered by the 7.5–12 PM security estimate, and no finite test proves absence of vulnerabilities. Dependency advisories also change after the baseline.
- **Scale and performance limits remain.** Load/failure tests (#978) document single-host behavior; they do not add horizontal workers, multi-runtime scheduling, high availability, or cloud scale.
- **Maintainability can regress.** #990 measures a reduction from the 27-finding snapshot; new code can create new findings. Coverage reporting (#983) is an indicator, not proof of test quality.
- **Documentation and brand can drift.** Guides and compatibility statements must be maintained as code changes; brand migration (#988) and legal clearance can take longer than engineering work and may change identifiers or packaging.
- **Valuation is not automatic.** Completing this backlog mainly improves evidence, reduces risk discounts, and protects the existing replacement-cost base. It does not by itself create a sale, a customer, or a particular price; buyer fit and negotiated diligence still determine any transaction.

## 13. Recommended reassessment milestones

Reassess against the current baseline (Revision 4) using the same definitions and delta-report structure in [the full-platform valuation](storyforge-full-platform-valuation-2026-12-25.md) §12. Do not count issue closure as completion unless the named evidence exists. The annual baseline refresh remains due around **December 2027**, with earlier triggers below.

| Milestone | Trigger / completion evidence | Reassessment focus |
| --- | --- | --- |
| **R1 — Clean diligence and scope clarity** | #981 licence/provenance signoff, #982 SBOM/licence artifacts, #983 coverage baseline, #988 brand decision/clearance, #989 story-scope decision | Legal/IP risk, third-party licence posture, brand/scope clarity, quality baseline. This is a diligence evidence gate, not a revaluation by itself. |
| **R2 — Core 1.0 evidence gate** | P1 core issues #964, #968, #969, #970, #973, #975, #976 complete; plus core verification #965–#967, #974, #977, #978 as scheduled | Update core 1.0 readiness (builder + organizations + 7 workflows), security controls, browser/provider/media/restore evidence. Trigger a delta report at a declared 1.0 release. |
| **R3 — Independent security and release-trust gate** | #971 penetration test and remediation closed/accepted, #972 security docs/disclosure, #979 signed artifact/update check, #980 physical-device matrix | Confidence in security claims and production/release readiness; check whether Scenario A technology-sale diligence items are clean. |
| **R4 — Transferability gate** | #984 compatibility policy, #985 role guides, #986 handover, #987 deployment portability, #988 migration, #990 maintainability target met; successful handover walkthrough | Key-person/support risk, operator readiness, maintainability trend, buyer onboarding cost. |
| **R5 — Commercial-proof trigger** | First paying customer, first $100K ARR, retention dataset, or a funded enterprise expansion decision | Only here can Scenario B/C commercial values be revisited credibly. The engineering backlog does not substitute for revenue evidence. |
| **Event-driven reassessment** | Declared 1.0/major release, pentest/signing release, security incident, critical advisory, major architecture change, funding/acquisition/partnership, or market multiple movement >25% (Revision 2 §12.2) | Produce a delta report against the stored baseline; restate the changed method or assumption explicitly. |

After #989 selected Option 3 (2026-12-23), story production is outside core 1.0 and the story packages are archived under `archive/workflows/`, not shipped by default. If story production is funded later, create a separate scoped milestone and estimate (Revision 2 conditional 12–20 PM) rather than attaching it to this backlog. If enterprise/SaaS features are requested by validated buyers, create a separate program with its own business case; do not restore them to core 1.0 by default.

## 14. Platform calendar follow-up roadmap (proposed)

Date: 2026-12-26. Source design: [Unified platform calendar](../design/platform-calendar.md) (issue #1102, merged in PR #1103 at `2735d66`). The ten follow-up issues below were created from the design for tracking. At the time of this dated roadmap section no implementation had started and all carried `priority:later`; **later on 2026-12-26 C1–C10 were implemented and closed**, so the table is a historical plan. These issues are not part of the original 27-issue valuation backlog or its PM totals. C11–C13 remain unopened proposals in the design (C11–C12 feasibility; C13 deferred extras).

### Local-first release (C1–C7)

| Phase | Issue | Scope outcome | Depends on |
| --- | --- | --- | --- |
| C1 | [#1104](https://github.com/schbubba/StoryForge/issues/1104) | Pure calendar domain, validation, recurrence subset, all-day/DST semantics and iCalendar rendering primitives; no host or routes. | Design #1102/#1103 |
| C2 | [#1105](https://github.com/schbubba/StoryForge/issues/1105) | Separate `calendar.db` store, migrations, backup/restore, purge, retention and lease/lifecycle hooks. | C1 |
| C3 | [#1106](https://github.com/schbubba/StoryForge/issues/1106) | Calendar permissions, human-only default-deny route policy and `calendar` audit category with safe metadata. | C2 |
| C4 | [#1107](https://github.com/schbubba/StoryForge/issues/1107) | Native calendar/event API, single-occurrence edits, privacy projection and one-event `.ics` export; no overlays or feeds. | C2, C3 |
| C5 | [#1108](https://github.com/schbubba/StoryForge/issues/1108) | Unified bounded query and read-only operational overlay providers with permission filtering, action vocabulary and deep links. | C4, Operations read APIs |
| C6 | [#1109](https://github.com/schbubba/StoryForge/issues/1109) | Calendar UI core: day/week/month/agenda views, overlays, native event editor, read-only detail actions, responsive and accessibility tests. | C5 |
| C7 | [#1110](https://github.com/schbubba/StoryForge/issues/1110) | Local-first `.ics` export and capability-URL feeds, rotation/revocation, privacy/security tests and feed UI; completes local-first release without external providers. | C3, C4, C6 |

### Google provider path (C8–C10)

| Phase | Issue | Scope outcome | Depends on |
| --- | --- | --- | --- |
| C8 | [#1111](https://github.com/schbubba/StoryForge/issues/1111) | Google OAuth PKCE/state, vault reference storage, connection lifecycle/audit and app-created secondary calendar binding; no event sync. | C3, C7, approved Google scope/verification plan |
| C9 | [#1112](https://github.com/schbubba/StoryForge/issues/1112) | Google one-way outbound sync for single/all-day events with durable outbox, mappings, retries/unknown reconciliation, status UI and fault tests. | C8, C4 |
| C10 | [#1113](https://github.com/schbubba/StoryForge/issues/1113) | Google two-way single/all-day sync with incremental tokens, field-aware conflict UI, loop suppression, permission loss and live verification plan. | C9 |

Dependency summary: C1 → C2 → C3 → C4 → C5 → C6 → C7; local-first release = C1–C7. Google = C8 → C9 → C10. C11 (native device calendar feasibility), C12 (Apple iCloud CalDAV feasibility) and C13 (deferred extras) remain unopened proposals in the design and require separate approval.
