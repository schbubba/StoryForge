# StoryForge rebrand research and migration plan

**Status (updated 2026-12-23, issue #988):** The owner retained **StoryForge**
as the product name. No replacement name or rebrand is approved, and no rename
is active. The candidate research, screening and staged rename plan below are
historical planning material kept for the record. The current decision and
legacy-identifier policy are in [brand-decision.md](brand-decision.md).

**Research date:** 2026-12-18. Web, package-registry and RDAP findings are
point-in-time observations, not legal advice or a trademark-clearance opinion.

## 1. Decision summary

**Owner decision (2026-12-18):** TalcForge and ZeroForge are rejected for rebrand
use. They are no longer candidates. Their findings are kept in Section 2 as the
record of why both were rejected.

- **TalcForge:** no exact indexed use, but adjacent Talc AI, TALC AI and Tale
  Forge use the shared “Talc” element in AI, automation and storytelling. That
  created moderate-to-high confusion risk.
- **ZeroForge:** an active exact-name AgentZero marketplace and CLI, other exact
  and close uses, registered `.com`/`.ai`/`.app`/`.dev` domains, and taken GitHub
  names created high risk for the proposed product category.

**Fresh shortlist:** six coined names were screened with preliminary public-web,
GitHub, npm, PyPI, NuGet and `.com`/`.ai`/`.app`/`.dev` checks and are
documented in Section 2.5: **Craftweft**, **Sableweft**, **Wynvessa**,
**Quillflint**, **Larkflint** and **Tessalin** (with the Tessalin GitHub
namespace exception noted there).

**Historical recommendation (superseded 2026-12-23):** take **Craftweft** and
**Sableweft** forward first for professional trademark clearance, with
**Wynvessa** as the third choice. Quillflint and Larkflint carry crowded
component risks; Tessalin has an exact non-software brand and a taken GitHub
name. No candidate is approved; StoryForge is retained.

**Owner decision (2026-12-23, issue #988):** Retain **StoryForge**; keep
"A StrangeWave project" in README only (the current README/About surface; no
UI About surface exists or was added); clean user-visible legacy names while
preserving compatibility identifiers. No new
brand mark is added. Formal trademark/domain/handle clearance was not completed
or claimed and remains a legal follow-up. See
[brand-decision.md](brand-decision.md). The rebrand candidates above are
historical and are not approved.

**Resolved owner decisions (2026-12-23):**

1. Retain **StoryForge**; no replacement name or rebrand.
2. Keep **"A StrangeWave project"** in README only; no UI About surface exists
   and none was added.
3. Preserve data roots, environment keys, localStorage keys, wire contracts,
   native app/package IDs, pin storage and internal legacy identifiers for
   compatibility; clean only user-visible legacy names.
4. Keep the current .NET names (already StoryForge); no rename.

## 2. Historical candidate evaluation and rejection record

**Historical record:** Section 1 records the owner's decision to reject
TalcForge and ZeroForge and the 2026-12-23 decision to retain StoryForge. The
findings below are retained as the historical evaluation record and are not an
active shortlist.

### 2.1 Method and limits

The evaluation used public web search, package registries, GitHub public profile
lookups and IANA RDAP registration records. It did not use a commercial
trademark database, a lawyer, a paid domain registrar or social-network account
probes. Absence of an indexed exact match is not proof that a name or mark is
available.

The public sweep did not find an exact competitor in general workflow automation
or business-productivity software beyond the AI-agent and content tools listed
below, but it was not an exhaustive category search. Social namespaces were
mostly not verified. Professional clearance must cover exact, phonetic and
component variants in software, workflow automation, AI services and business
productivity in the target markets. Starting points are the USPTO
comprehensive-clearance guidance
(<https://www.uspto.gov/trademarks/search/comprehensive-clearance-search-similar-trademarks>),
the USPTO search system (<https://tmsearch.uspto.gov/>) and the WIPO Global Brand
Database (<https://branddb.wipo.int/>).

### 2.2 TalcForge

| Check | Finding | Risk |
|---|---|---|
| Exact product/company | No exact indexed TalcForge company, product or app found. | Unknown until professional search |
| Adjacent AI use | Talc AI (YC Summer 2023) at <https://talc.ai/> and <https://www.ycombinator.com/companies/talc> describes AI software, earlier LLM developer tooling and current clinical-data extraction. TALC AI at <http://talcai.io/> describes AI media, content, campaigns and automations. | Moderate-to-high |
| Close name | Tale Forge AB at <https://www.tale-forge.app/about> provides AI-powered interactive storytelling. | Moderate |
| Workflow/business productivity | No exact use found in the public sweep; not an exhaustive category search. | Unresolved; require clearance |
| Component mark | A Justia record for **FORGE** reports an active U.S. registration owned by Autodesk in Class 42 for a software platform/PaaS related to developer tools: <https://trademarks.justia.com/889/12/forge-88912078.html>. Verify current status and scope in USPTO. | Component-mark risk to review |
| GitHub public name | `https://api.github.com/users/talcforge` returned 404 on 2026-12-18. `talc-forge` also returned 404. | Possibly available; verify at signup |
| Package registries | Exact `talcforge` returned 404 on npm, PyPI and NuGet on 2026-12-18. | Possibly available; verify before publishing |
| Domains | Verisign/IANA RDAP returned 404 (no record) for `talcforge.com`; IANA RDAP returned 404 for `.ai`, `.app` and `.dev`. `.io` was not resolved through an RDAP server. | Registration status not proven; check at registrar |
| Social handles | No indexed exact TalcForge profile found; individual social namespaces were not probed. The existing Talc/TALC AI uses reduce clear-name space. | Unverified |

**Assessment:** moderate-to-high confusion risk because of the shared “Talc”
element in adjacent AI software, automation and media use. Not recommended
without professional clearance and an explicit risk decision.

### 2.3 ZeroForge

| Check | Finding | Risk |
|---|---|---|
| Exact product/company | **ZeroForge** at <https://zero-forge.org/> and <https://zero-forge.org/about> is an AgentZero skill marketplace, templates and tools, with a CLI for building, validating and publishing skills. | High |
| Exact package/ecosystem | `zforge` on PyPI (<https://pypi.org/project/zforge/>) and <https://github.com/colin-charles/zforge> is the ZeroForge marketplace CLI. | High |
| Other exact/close uses | ZeroForge Labs at <https://zeroforgelab.com/>; Zero Forge LLC at <https://zeroforgellc.com/>; ZeroForg at <https://zeroforg.com/>; research code at <https://github.com/Km3888/ZeroForge>; a ZeroForge MCP security tool on Glama; ZForge at <https://zforge.ai/>; and the MakerWorld handle <https://makerworld.com/en/@ZeroForge>. | High |
| Workflow/business productivity | Exact and close uses span workflow/tooling and business/software names; public sweep did not establish clearance in these categories. | Unresolved; require clearance |
| GitHub public name | `zeroforge` is an existing user and `zero-forge` is an existing organisation (public GitHub API on 2026-12-18). | Taken |
| Package registries | Exact `zeroforge` returned 404 on npm, PyPI and NuGet on 2026-12-18. `zforge` is already used on PyPI. | Mixed |
| Domains | `zeroforge.com` is registered through NameBright/TurnCommerce and was listed for sale by HugeDomains at $7,195 (<https://zeroforge.com/>). IANA RDAP showed `zeroforge.ai` registered through NameCheap, and `zeroforge.app` and `zeroforge.dev` registered through Porkbun. `.io` was not resolved. `zero-forge.org` is in active use. | High cost/conflict |
| Social handles | `@ZeroForge` is used on MakerWorld; other handles were not systematically verified. | Unverified |

**Assessment:** high risk. An existing exact-name AI-agent marketplace and CLI
sit close to the proposed workflow-automation and model-orchestration territory.
Not recommended without professional clearance and a deliberate risk decision.

### 2.4 Comparison

| Criterion | TalcForge | ZeroForge |
|---|---|---|
| Exact-name indexed collision | None found | Active exact-name marketplace and CLI |
| Adjacent AI/automation collision | Talc AI, TALC AI, Tale Forge | ZeroForge/AgentZero, Zero Forge LLC, ZeroForg, ZForge |
| Workflow automation/business productivity | Not exhaustively searched; unresolved | Not exhaustively searched; unresolved |
| Trademark status | Unverified; FORGE component mark to review | Unverified; exact-name use to review |
| `.com` email/website | RDAP 404 at check; verify at registrar | Registered; aftermarket listing |
| Other domains | `.ai`, `.app`, `.dev` no RDAP record found | `.ai`, `.app`, `.dev` registered |
| GitHub namespace | Exact name appeared unused | Exact user and organisation taken |
| npm/PyPI/NuGet exact name | No exact record found at check | No exact record found; `zforge` taken |
| Social handles | Unverified | `@ZeroForge` used on MakerWorld; others unverified |
| Recommended action | Do not adopt without counsel | Do not adopt without counsel |

### 2.5 Fresh shortlist after rejection

**Method (2026-12-18):** screened 129 coined names for an unregistered `.com`
with Verisign RDAP; 15 had no RDAP record, and 13 of those also had a free exact
GitHub user/organisation name and free exact npm, PyPI and NuGet names. Twelve
leading names received public-web exact-name searches covering companies,
products, apps and trademarks. The six below were carried forward. Findings are
point-in-time and not legal clearance. `.io` availability could not be confirmed
because the registry RDAP/WHOIS endpoint did not return reliable results; verify
it at a registrar.

Shared preliminary checks (unless an exception is listed in the row): exact
GitHub user/organisation 404; GitHub repo-name search 0 exact results; exact npm,
PyPI and NuGet 404; RDAP 404 for `.com`, `.ai`, `.app` and `.dev`; `.io`
unverified.

| Rank | Candidate | Fit and public-web finding | Check exceptions | Preliminary risk |
|---|---|---|---|---|
| 1 | **Craftweft** | Craft + weft (woven workflow). No exact indexed public-web or trademark match found. Closest results were non-exact names: CraftWeb, CraftFlow, Craftwell, Craftwork and Craftware. | None. | Moderate: “Craft” is crowded in software and AI, but exact “Craftweft” looks distinct. Leading candidate; requires professional clearance. |
| 2 | **Sableweft** | Sable + weft; studio-oriented sound. No exact indexed public-web or trademark match found. Closest uses are non-exact “Sable” AI products: Sable AI (<https://withsable.com/>), Sable Network (<https://buildsable.com/>), and a Sable enterprise AI operations demo. | None. | Moderate: “Sable” is crowded in AI, but exact “Sableweft” looks distinct. Second candidate; requires professional clearance. |
| 3 | **Wynvessa** | Invented coined name; no exact indexed public-web or trademark match found. Closest indexed names are Wynora AI (<https://wynora.co/>), WynWork (<https://wynwork.pro/>), Wynsee AI and Winvera; none are exact. | None. | Moderate-low for exact collision; the “Wyn” family is busy and the spelling/sound (“Wyn-vessa”) needs a pronunciation check. Third candidate. |
| 4 | **Quillflint** | Quill + flint (writing and spark). No exact indexed public-web or trademark match found. “Quill” is heavily used in AI/writing/software, including Quill AI, QuillFlow, QuillWire and Quill project management. | None. | Moderate-to-high because of the crowded “Quill” element. Keep as an alternate only if counsel accepts the component risk. |
| 5 | **Larkflint** | No exact indexed public-web or trademark match found. “Lark” is a major productivity brand (ByteDance Lark at <https://larksuite.com/>) and an active AI testing company (YC Lark at <https://getlark.ai/>). | None. | High component risk in business productivity/workflows. Alternate only with professional clearance. |
| 6 | **Tessalin** | Invented name with no software or AI exact indexed public-web match found. Exact non-software uses exist in textile wallcoverings (Tapetex/Vescom “Tessalin”) and a Latvian company, SIA “Tessalin”. | Exact GitHub user 200 (taken); no exact GitHub repo name found. | Moderate: exact uses exist outside software and the GitHub namespace is taken. Alternate; requires a GitHub slug suffix and counsel review. |

Names screened but not carried forward:

- **Emberweft:** exact GitHub creative app at
  <https://github.com/froggeric/Emberweft>.
- **Quillweft:** no exact result, but very close to Quillweld AI workflow
  engineering (<https://getquillweld.com/>) and the crowded “Quill” family.
- **Craftflint:** exact Minecraft data pack CraftFlint
  (<https://modrinth.com/datapack/craftflint>); “Flint” is also crowded in AI and
  workflow tools.
- **Ravvessa:** close to Arvessa AI creative studio (<https://arvessaai.com/>)
  and Alvessa.
- **Waveweft:** close to WaveForge AI workflow tooling
  (<https://github.com/DeadWaveWave/waveforge>), Waveflow and Weft AI tooling.
- **Wynvora:** exact home decor store at <https://wynvoraselect.com/> and close
  to Wynora AI.
- **Quilllark, Quillloom:** awkward spelling and crowded “Quill” element.
- **Fenrall:** GitHub namespace taken.

## 3. Brand presentation and attribution

**Current presentation (owner decision 2026-12-23):** StoryForge is the product
name. "A StrangeWave project" appears only in README; no UI About surface
exists. Existing StoryForge SVG marks are retained; no new mark or design project is
added. The reference in the declarative integrations design to the StrangeWave
Conductor application is historical design-pattern provenance, not product
attribution. The repository URL stays `schbubba/StoryForge`.

The following presentation rules were the historical recommendation for a
future rename and are not active:

- **Product name:** the approved display name in Title Case, with a stable
  lowercase CLI/package slug and a short descriptive line such as “AI workflow
  and media studio” or “Workflow automation platform”. The descriptor should
  describe capability, not the old story-only scope.
- **Attribution:** keep StrangeWave as a secondary studio/company attribution
  where ownership matters (README, About/licence/publisher metadata, installer
  or documentation footer), in the form “[Product] is a StrangeWave project” or
  “by StrangeWave”. Do not make StrangeWave the primary UI brand unless the owner
  deliberately chooses a house-of-brands model.
- **Naming rules to approve before implementation:** display name, slug, CLI
  binary prefix, package/archive prefix, domain, social handles, legal entity
  wording and capitalization of the brand in prose.
- **Repository owner:** `schbubba/StoryForge` is an external URL. A GitHub
  repository rename should be a coordinated distribution step with redirects and
  updated clone/package metadata, not a first mechanical edit.

## 4. Historical repository reference inventory

This is the inventory snapshot taken on 2026-12-18 before the plan was added.
Counts come from `git grep -ilE 'storyforge|storivara'` over tracked files then:
**477 files**. The pattern covers both brand spellings and technical contract
strings, including tests, historical docs and compatibility identifiers. The
inventory is historical; the active compatibility rules are in Section 5.

| Area | Files | Main surfaces | Notes |
|---|---:|---|---|
| .NET solution | 272 | 198 under `dotnet/src/`, 72 under `dotnet/tests/`, plus `dotnet/README.md` and `dotnet/InferencePlatform.sln` | Projects `StoryForge.App`, `StoryForge.Conductor`, `StoryForge.Core`, `StoryForge.Tests`; namespaces; CLI help; appsettings section; env/config; TLS CNs; `/api/info` product; audit/backup/diagnostic contracts; OAuth/MCP routes, bridge headers and consent copy; CI test paths |
| UI and mobile shell | 47 | `ui/src` (27), `ui/native` (12), plus config, shells, package files, README and `AGENTS.md` | 40 files match `storyforge`; 7 more contain only legacy `storivara` identifiers. Page headings/errors, product check, localStorage keys, native pin storage, app ID, native package/plugin names, Vite dev env |
| Workflow packages | 87 | `workflows/*` README, workflow and model YAML files | 6 files contain the exact brand in README/examples; 81 contain only `storyforge.*` schema/runtime tokens such as `storyforge.workflow/v2` and `storyforge.data-model/v1` |
| Documentation | 31 before this plan | `docs/design` (16), install/security/inference/provider docs, milestone summaries, reports | 32 including this plan. Current product docs change; historical issue links and compatibility references remain |
| Python runtime | 11 | `src/inference/` modules | Contracts, capability audience, user override paths, vault/keychain identifiers, CLI description, fake model IDs, temp prefixes, MCP gateway environment variables and bridge |
| Python tests | 5 | `tests/unit/test_capability_workflow.py`, `test_catalog_overrides.py`, `test_diagnostics_contract.py`, `test_media.py`, `test_vocabulary.py` | Compatibility assertions and expected identifiers |
| Scripts and installers | 9 | `scripts/install.*`, `package.*`, `smoke-package.*`, MCP smoke, review and measurement scripts | Package/archive names, executable paths, install roots, Python override env, smoke-test paths, review markers, MCP env names and `storyforge://` resource URIs |
| Integration catalog | 5 | `integrations/media/fake-*/integration.yaml` | Fake model IDs `storyforge-fake-*-v1`; no current brand text in integration descriptions |
| Schemas and fixtures | 4 | `schemas/audit-event.schema.json`, `diagnostics.schema.json`, `fixtures/diagnostics/*` | Contract IDs and `https://storyforge.local/...` identifiers; fixture paths such as `/opt/storyforge/...` |
| Top-level metadata and CI | 6 | `README.md`, `.gitignore`, `openapi.app.json`, `openapi.json`, `.github/workflows/ci.yml`, `.github/nightly-review-baseline.json` | README brand and repo links, OpenAPI title/schema metadata, CI and baseline paths |

The canonical compatibility rules live in Section 5. The checked-in allowlist
is [legacy-brand-identifiers.json](legacy-brand-identifiers.json); it lists the
identifiers that intentionally remain so later searches distinguish
compatibility from missed branding.

## 5. Canonical compatibility and rollback rules

The canonical machine-readable list of retained legacy identifiers is
[legacy-brand-identifiers.json](legacy-brand-identifiers.json). The table below
records the compatibility rules and rollback expectations for each surface.

These are the persisted, external or observable surfaces that must stay
compatible with the retained StoryForge brand. The owner retained StoryForge on
2026-12-23 (#988); the current identifiers below stay in place for compatibility.
Clean only user-visible legacy names; technical IDs are unchanged unless a
versioned migration is explicitly approved.

| Surface | Current identifier | Read/write and rollback rule |
|---|---|---|
| Install roots and data | Linux `${XDG_DATA_HOME:-$HOME/.local/share}/storivaraos`; Windows `%LOCALAPPDATA%\StorivaraOS`; data under `<root>/data` (`runs.db`, `app.db`, `audit.db`, `host-settings.json`, `projects/`, logs, certificates, setup token, `auth.log`, Python `inference.db`/vault) | Keep these historical compatibility folders permanently for installed users and never auto-move data. They are not product branding. Rollback to an old package reads the same root and files. |
| Environment and app configuration | `STORYFORGE__INFERENCE__BASEADDRESS`, `STORYFORGE__PYTHON`, `STORYFORGE_CERT_PASSWORD`; appsettings section `StoryForge:Inference`; UI dev `STORIVARA_HOST` | Preserve the StoryForge .NET names and the documented legacy compatibility variable `STORIVARA_HOST`. No rename is active; keep legacy names readable and configured through rollback. |
| UI `localStorage` / `sessionStorage` | `storivara.host`, `storivara.hostFingerprint`, `storivara.lastExport.v1.*` | Preserve these legacy compatibility keys unchanged so existing browsers and rollback keep the saved host, certificate pin and export history. They are not product branding and need no migration. |
| Native paired-host pin | Android SharedPreferences file `storyforge_native`, keys `pinned_origin` and `pinned_fingerprint`; iOS `UserDefaults` keys `storyforge.pinnedOrigin` and `storyforge.pinnedFingerprint` | Keep existing pin keys and formats unchanged for existing mobile installs and rollback. They are not product branding; never clear or re-key the native pin files. |
| Host identity API and pairing | `/api/info` returns `product: "StoryForge"`; UI validates equality; pairing QR carries origin, code and certificate fingerprint | Keep the `StoryForge` product value stable for existing clients. Pairing fingerprints, certificates and existing trust stay unchanged. |
| MCP and OAuth | Env `STORYFORGE_MCP_HOST_URL`, `STORYFORGE_MCP_TOKEN`, `STORYFORGE_MCP_BRIDGE_SECRET`, `STORYFORGE_MCP_CA_BUNDLE`, `STORYFORGE_MCP_MAX_ARTIFACT_BYTES`, `STORYFORGE_MCP_REQUEST_TIMEOUT_SECONDS`, `STORYFORGE_MCP_ARTIFACT_TIMEOUT_SECONDS`; bridge headers `X-StoryForge-Bridge-Secret`, `X-StoryForge-Delegation`; token prefixes `sf_svc_`, `sf_mcp_`, `sf_del_`; client file `data/oauth-clients.json`; MCP resource paths `/mcp`, `/.well-known/oauth-protected-resource`, `/.well-known/oauth-protected-resource/mcp`, `/.well-known/oauth-authorization-server`; resource URI scheme `storyforge://workflows/...` and `storyforge://projects/...`; MCP server name `storyforge`; OAuth metadata `resource_name = "StoryForge MCP"` and consent copy | Keep env names, headers, token prefixes, resource paths, client-file field names, `storyforge://` resource URIs and server/resource names stable. StoryForge is the retained product name; no rename is active. |
| Mobile app and native build identity | Android app ID `dev.storivara.os`; native package `dev.storivara.capacitornative`; plugin module/class names `StoryForgeNative*`, `StoryforgeCapacitorNative`, iOS error domain `StoryForgeNative` | Preserve the legacy app ID and native package namespace for existing mobile upgrades and pin storage compatibility. The StoryForge plugin/class names are current. Never clear or re-key native pin files. |
| Python user integrations | `%APPDATA%\StoryForge\integrations`; `~/.config/storyforge/integrations`; `INFERENCE_INTEGRATIONS_PATH` override | Keep existing paths, env override and fallback behavior unchanged so existing user integrations and rollback keep working. |
| Persistent vault identifiers | `VAULT_FORMAT = "storyforge-secret-vault"`; `KEY_FORMAT = "storyforge-vault-key"`; `KEYCHAIN_SERVICE = "storyforge-secret-vault"` (macOS Keychain and Linux Secret Service lookup); keychain account `vault-` + first 32 hex chars of SHA-256 of resolved vault path; files `data/secrets/vault.json`, `vault.key`, `vault.lock` | Keep these identifiers and paths unchanged for existing and new vaults. They are authenticated format markers, lookup keys and AAD inputs, not branding. A future change requires dual-read/key migration with backup and rollback. The DPAPI description `"StoryForge secret vault key"` is only a label argument and is not used for lookup or unprotect. |
| Wire contracts and formats | `storyforge.workflow/v1`, `/v2`, `storyforge.data-model/v1`, `storyforge.workflow-runtime/v1`, `storyforge.diagnostic/v1`, `storyforge.audit/v1`, `storyforge.vocabulary-report/1`; capability audience `storyforge-runtime`; audit producer `storyforge-host`; service `storyforge-audit`; backup formats `storyforge-host-backup`, `storyforge-project`, `storyforge-project-artifacts`; problem URI `https://storyforge.local/problems/...`; idempotency key `storyforge.run-created`; `storyforge-eval/...` | Keep existing IDs and formats; do not mass-replace them in a brand-only change. Old packages, backups and rollback binaries continue to read/write these identifiers. |
| Integration model IDs and OpenAPI metadata | Fake model IDs `storyforge-fake-*-v1`; OpenAPI title `StoryForge Application API` and generated UI schema | Keep model IDs and the StoryForge OpenAPI title/metadata stable; the generated-schema drift check covers any future title change. No rename is active. |
| CLI, executable and archive names | `StoryForge.App` / `StoryForge.App.exe`; `storyforge-<version>-<rid>.tar.gz` / `.zip`; `dist/storyforge-*` | Keep these StoryForge executable and archive names stable. Installers keep old root/data compatibility; rollback uses the same data root. |
| Certificates | Existing `data/certs/` files; generated CNs `CN=StoryForge` and `CN=StoryForge Local CA`; pinned fingerprints | Never auto-regenerate certificates on upgrade. Existing certs, CA trust and pinned fingerprints remain until a deliberate re-pair/rotation flow. StoryForge CNs are current; explicit regeneration must document that pinned clients need a new fingerprint/re-pair. |
| Internal context keys | `storivara.identity`, `storivara.actor` | Preserve as internal compatibility keys; they are not persisted and are not user-visible, so no rename is needed for #988. |
| Review automation and CI paths | `storyforge-nightly-review`, `storyforge-weekly-review`, `storyforge-review-cycle`, review handoff HTML markers, CI test path and nightly baseline paths | Keep current StoryForge automation names and markers; preserve historical issue links when repository metadata changes. No rename is active. |
| Python distribution | Distribution `python-inference`; module package `inference` | Brand-neutral already; keep names to avoid packaging/install breakage. Description and README wording only. |

## 6. Staged rename plan (historical; not active)

This plan is retained for a future rebrand. It is not active: the owner
retained StoryForge on 2026-12-23 (#988), and Phase 0 was not entered.

### Phase 0 — Name, clearance and decision record (gate)

- TalcForge and ZeroForge are rejected. Choose one or more names from the fresh
  shortlist (or request another shortlist) and obtain a professional
  trademark-clearance search for the chosen candidate covering software,
  workflow automation, AI services and business productivity in target markets.
- Confirm domain registration and pricing, social handles, GitHub namespace,
  npm/PyPI/NuGet names and other developer namespaces at decision time; check
  every target TLD at a registrar. Purchase or publish only after approval.
- Record the approved display name, slug, casing, legal/company wording and
  StrangeWave attribution in this document or an issue decision comment.
- **Exit:** explicit owner approval of the replacement name and migration
  strategy. No rename code before this gate.

### Phase 1 — Compatibility seams (no visible rebrand yet)

Keep the old brand visible while adding read/fallback support so upgrades are
proven before the visible switch:

- Add new env/config names with legacy fallback, precedence and warnings; decide
  which settings serialize new names.
- Add UI storage-key fallback and dual-write; add native pin fallback and
  dual-write; accept old plus new `/api/info` product values; implement the host
  compatibility field for old mobile clients.
- Add legacy integration override path fallback and legacy installer root
  detection; make installer/package helpers accept old and new executable names.
- Leave technical contracts, vault formats, certificates, schemas and backup
  formats unchanged.
- Add upgrade tests: old data root, old env/config names, old UI storage, old
  native pin, old workflow package, old vault credential, old backups, old
  pairing certificate and old mobile app identity.
- **Exit:** old installations continue to work with new code; compatibility
  tests pass on Linux and Windows.

### Phase 2 — Product-facing rename

After the name gate and compatibility seams:

- Update UI title, headings, navigation brand, error/help strings and pairing
  copy; update `ui/index.html`, `ui/connect.html`, login/connect pages and tests.
- Update .NET host user-facing strings, CLI help, `/api/info` display fields and
  new-install TLS certificate CNs; update `openapi.app.json` title and generated
  UI schema if the contract text changes. Do not rotate existing certificates.
- Update current README, installation/upgrade/network/security/inference/workflow
  docs and package READMEs; add a short migration note describing legacy names.
- Rename the UI native package/plugin build names and lockfiles if approved; keep
  the Android app ID and native pin keys compatible.
- Rename the package archive prefix and executable path in packaging/installer
  scripts, smoke tests and CI docs; keep old root/data compatibility.
- Update .NET assembly/project/namespace names only if approved for this phase;
  otherwise split them into a separate mechanical code change after
  product-facing surfaces. If split, keep the old executable/launcher shim until
  users have upgraded.
- **Exit:** user-facing surfaces show the new brand; no unintended old brand
  remains in product UI, installers, package names or current docs; old data,
  pins and clients still work through documented compatibility.

### Phase 3 — Distribution, repository and cleanup

- Coordinate GitHub repository rename/redirect, clone URLs, package metadata,
  badges, CI paths, nightly baseline paths and release artifacts. Keep local
  remotes/branches coordinated.
- Update scripts/review automation markers if renamed, preserving old issue and
  comment compatibility where needed.
- Update internal code names (`StoryForge.*` namespaces/folders, test project
  names) in a focused mechanical change with full build/test coverage if not
  already done.
- Add a legacy-identifier allowlist and a CI check or review checklist so future
  searches distinguish intentional compatibility from missed branding.
- **Exit:** repository and distribution metadata are consistent; redirects and
  upgrade documentation are in place.

### Phase 4 — Verification and deprecation

- Run local full Python tests, Ruff, full .NET solution tests, UI build/tests,
  OpenAPI drift and package smoke tests on Linux and Windows.
- Test upgrade and rollback from a pre-rebrand package: preserve `data/` (projects,
  runs, approvals, audit database, account, vault credentials, certificates),
  keep the native mobile pin and UI storage values, load old workflow packages
  and integrations, verify old backups and restore, and confirm existing
  certificates still validate.
- Search all source, docs, scripts, packages and user-facing strings; review
  every remaining `StoryForge`/`storyforge`/`storivara` occurrence against the
  allowlist.
- Keep compatibility aliases for at least the documented transition window.
  Remove dead legacy env vars, storage keys, pin keys or launcher names only in a
  major release with migration notes.

## 7. Historical acceptance mapping and verification checklist

This table records how the 2026-12-23 retention decision maps to the original
#776/#988 criteria. It documents status; it is not an active rename plan.

| Issue #988/#776 acceptance criterion | How the decision meets it | Status after 2026-12-23 |
|---|---|---|
| Replacement name explicitly approved after clearance research | Owner decision #988 retains StoryForge; formal trademark clearance remains a legal follow-up | **Not applicable: retention chosen** |
| Rename impact and compatibility requirements documented before implementation | Sections 4 and 5 inventory surfaces and compatibility/rollback rules; [brand-decision.md](brand-decision.md) lists preserved identifiers | Complete |
| No unintended legacy StoryForge branding remains in user-facing surfaces | StoryForge is the retained product name; legacy `storivara` user-visible names are cleaned and remaining compatibility identifiers are documented | Complete for #988; retain historical research mentions |
| Existing installations, data, workflows and integrations continue to work or have a documented migration path | Keep data roots, storage keys, native IDs, pin storage, vault and wire IDs unchanged; compatibility tests guard them | Local focused compatibility and installer upgrade/rollback tests added; package smoke pending PR CI |
| CI and packaged-install smoke tests pass on supported platforms | #988 CI runs the required Python/OpenAPI/C# checks, UI, docs tests and package smoke jobs | **Pending:** PR CI and package smoke have not run yet; this plan does not claim they passed |

## 8. Sources and follow-up

- USPTO comprehensive clearance guidance:
  <https://www.uspto.gov/trademarks/search/comprehensive-clearance-search-similar-trademarks>
- USPTO trademark search: <https://tmsearch.uspto.gov/>
- WIPO Global Brand Database: <https://branddb.wipo.int/>
- ICANN Lookup: <https://lookup.icann.org/>
- IANA RDAP bootstrap: <https://data.iana.org/rdap/dns.json>
- Registry and domain checks were run on 2026-12-18 using the public GitHub API,
  PyPI JSON API, npm registry, NuGet registration API, IANA RDAP bootstrap and
  the `rdap.org` proxy for `.ai`. Candidate and adjacent-name links are cited in
  Section 2, including the fresh shortlist in Section 2.5. `.io` was not
  confirmed because the registry endpoint returned unreliable results; verify it
  at a registrar. Re-check all results at decision time and before purchasing or
  publishing anything.
