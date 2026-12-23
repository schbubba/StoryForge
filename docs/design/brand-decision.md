# Product brand decision: retain StoryForge

**Decision date:** 2026-12-23
**Issue:** #988
**Owner:** Repository owner
**Status:** Decided and implemented in the #988 change.

## Decision

The owner selected **retain StoryForge** as the product name on 2026-12-23.
There is no replacement name, no rebrand and no new brand mark. The existing
StoryForge SVG marks stay in use.

The decision also sets the naming scope:

- Clean legacy `storivara` names where they are user-visible. The UI package
  metadata changes from `storivara-ui` to `storyforge-ui`; other user-visible
  UI, installer, package and documentation surfaces already use StoryForge.
- Keep the attribution **"A StrangeWave project"** in README only. No UI
  About surface exists, none was added, and no Settings UI or screenshot
  baseline changed.
- Preserve data paths, environment keys, localStorage/sessionStorage keys, wire
  contracts, native app/package IDs, pin storage and internal legacy identifiers
  for compatibility. Do not silently migrate user data or break rollback.
- Do not claim trademark clearance, registration or legal approval. See
  [Legal and clearance status](#legal-and-clearance-status).

The historical candidate research and staged rename plan remain in
[rebrand-plan.md](rebrand-plan.md) and [rebrand research](../research/rebrand.md)
for the record, but they are not active.

## Legal and clearance status

This is an owner product and brand retention decision, not a legal opinion and
not a trademark-clearance result.

- The public-web, package-registry and RDAP checks recorded in
  [rebrand-plan.md](rebrand-plan.md) were point-in-time preliminary research.
  They were not a professional trademark search and do not establish
  availability, ownership or registrability.
- No trademark registration, domain registration, social handle reservation or
  clearance claim is made for StoryForge.
- **Legal follow-up:** before external commercial launch or asset transfer,
  legal counsel should confirm that StoryForge can be used and registered in
  the target markets and should check conflicting marks, domains and handles.
  The licence and IP provenance record is tracked separately under #981.

**Owner approval scope (2026-12-23):** retain StoryForge; clean user-visible
legacy names; keep "A StrangeWave project" in README only (the current
README/About surface; no About surface exists); preserve compatibility
identifiers and rollback behavior. Legal signoff remains a separate follow-up.

## Attribution policy

- `README.md` shows "A StrangeWave project" near the title. It is the only
  product surface with that attribution.
- The UI has no About page or section and none was added. Adding one later
  would be a separate UI change with its own screenshot baseline update.
- The reference to the StrangeWave Conductor application in
  [declarative-integrations.md](declarative-integrations.md) is historical design
  provenance, not product branding.
- `schbubba/StoryForge` remains the repository name and URL.

## User-visible cleanup and evidence

| Surface | Evidence and action |
| --- | --- |
| UI title, headings, navigation, login and connect screens | Already use StoryForge (`ui/index.html`, `ui/connect.html`, login/connect/layout components). No legacy `storivara` user-visible string found and no UI surface changed. |
| UI package metadata | `ui/package.json` name changed from `storivara-ui` to `storyforge-ui`; `ui/package-lock.json` top-level and root package names updated to match. |
| Installers and install guide | Installer messages and help use StoryForge. Default root folders `storivaraos` and `StorivaraOS` are historical compatibility paths: kept unchanged and labeled as historical in [install-and-upgrade.md](../install-and-upgrade.md). |
| UI and architecture docs | Product name is StoryForge. Legacy dev variable and storage keys are labeled as historical compatibility identifiers in [ui/README.md](../../ui/README.md), [ui/AGENTS.md](../../ui/AGENTS.md), [architecture.md](architecture.md) and [deployment-topologies.md](deployment-topologies.md). |
| Screenshots and icons | Existing screenshots show the StoryForge header (for example [the workflows catalog screenshot](../reports/ui-screenshots/desktop/light/01-workflows-catalog.png)); [the icon report](../reports/ui-icons.md) and `ui/public/brand/storyforge-*.svg` use StoryForge names and titles. No legacy brand mark was found, no new mark was needed, and no UI change makes the existing screenshot baseline stale. |
| Package / archive names | `storyforge-<version>-<runtime>` archives and `StoryForge.App` executable names already use StoryForge; kept unchanged. |

## Preserved legacy compatibility identifiers

These identifiers are intentionally not renamed. They are technical contracts,
storage keys, paths or native build identities, not product branding. The
canonical machine-readable list is
[legacy-brand-identifiers.json](legacy-brand-identifiers.json); the table below
summarizes it.

| Kind | Preserved identifier | Location |
| --- | --- | --- |
| Install root / data path | Linux `${XDG_DATA_HOME:-$HOME/.local/share}/storivaraos`; Windows `%LOCALAPPDATA%\StorivaraOS` | `scripts/install.sh`, `scripts/install.ps1`, [install-and-upgrade.md](../install-and-upgrade.md) |
| UI dev proxy environment variable | `STORIVARA_HOST` | `ui/src/lib/devHost.ts`, [ui/README.md](../../ui/README.md) |
| UI localStorage host keys | `storivara.host`, `storivara.hostFingerprint` | `ui/src/lib/host.ts` |
| UI sessionStorage export key prefix | `storivara.lastExport.v1.<projectId>` | `ui/src/lib/exportStorage.ts` |
| Mobile app ID | `dev.storivara.os` | `ui/capacitor.config.ts` |
| Android native package / namespace | `dev.storivara.capacitornative` | `ui/native/capacitor-native/android/` |
| Native paired-host pin storage | Android `storyforge_native` preferences and iOS `storyforge.pinnedOrigin` / `storyforge.pinnedFingerprint` keys | native plugin sources; kept unchanged |
| Internal host context keys | `storivara.identity`, `storivara.actor` | `dotnet/src/StoryForge.App/` |
| Existing data, run snapshots, workflows and credentials | No paths, formats or identifiers changed | Installer, host and runtime data directories |

The `storivara` strings in `docs/design/rebrand-plan.md`, [rebrand research](../research/rebrand.md)
and the dated valuation reports are historical research or baseline records.
They are not current user-visible product naming.

## Migration and rollback

- No user data is moved or rewritten. Existing installations keep the same data
  root, databases, projects, runs, approvals, audit data, certificates,
  credentials, workflow packages and backups.
- The UI storage keys and native app/package IDs are unchanged, so existing
  browsers and mobile installs keep their saved host, certificate pin and export
  history. The installers keep the previous version's `workflows/` directories
  during an upgrade.
- The package metadata rename has no runtime effect on user data or storage.
  Rollback to an earlier package uses the same data root and compatibility
  identifiers.
- Focused tests in [test_brand_decision.py](../../tests/unit/test_brand_decision.py)
  guard the decision record, the canonical legacy allowlist, every remaining
  `storivara` occurrence, package metadata, visible product naming, attribution
  scope and documentation links.
- UI tests in `ui/src/lib/devHost.test.ts` exercise `STORIVARA_HOST` for the dev
  proxy target and default fallback, including a direct load of `vite.config.ts`.
  The installer tests exercise upgrade and
  rollback while checking that `<root>/data` is unchanged, legacy workflows are
  preserved and the previous version stays available. Existing UI storage tests
  remain in place.
- **Verification status:** these focused local tests are the evidence added in
  this change. Full Linux/Windows packaged-install smoke and PR CI checks are
  pending and are not claimed as passed here.

## Owner signoff

Recorded for issue #988 on 2026-12-23: owner approval of the retention,
cleanup and compatibility scope above. This record does not replace legal
clearance or the separate licence/IP provenance work in #981.
