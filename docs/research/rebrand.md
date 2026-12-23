# Historical StoryForge rebrand research

Status (updated 2026-12-23, issue #988): **StoryForge retained; no rebrand.**
Archived from GitHub issue [#776](https://github.com/schbubba/StoryForge/issues/776)
on 2026-12-20. The owner decision and legacy-identifier policy are in
[brand-decision.md](../design/brand-decision.md). The full research, candidate
checks, compatibility rules and staged migration plan are in
[StoryForge rebrand research and migration plan](../design/rebrand-plan.md);
they are historical planning material and are not active. Do not start a broad
mechanical rename.

## Historical goal (inactive)

The original planning goal was to rename StoryForge to a name that reflects the
platform's evolution beyond its original story and short-drama focus. That goal
is superseded: on 2026-12-23 the owner retained StoryForge, and no rename is
active.

## Current state

- **Owner decision (2026-12-23, #988):** retain StoryForge; clean user-visible
  legacy `storivara` names; keep "A StrangeWave project" in README only (no UI
  About surface exists or was added).
- Preserve data roots, environment keys, localStorage/sessionStorage keys, wire
  contracts, native app/package IDs, pin storage and internal legacy identifiers
  for compatibility. See [brand-decision.md](../design/brand-decision.md).
- TalcForge and ZeroForge were rejected on 2026-12-18. The fresh shortlist
  (Craftweft, Sableweft, Wynvessa, Quillflint, Larkflint and Tessalin) is
  historical research; no candidate is approved.
- **Legal follow-up:** formal trademark, domain and handle clearance for
  StoryForge was not completed or claimed. Counsel should check it before
  external commercial launch or asset transfer.
- **Verification status:** focused local tests cover the decision, preserved
  identifiers, UI package metadata, `STORIVARA_HOST` behavior and installer
  upgrade/rollback data preservation. PR CI and packaged-install smoke on Linux
  and Windows are pending; this file does not claim they passed.

## Owner decisions (resolved 2026-12-23)

1. Retain StoryForge; no replacement name or rebrand.
2. Keep "A StrangeWave project" in README only; no UI About surface exists and
   none was added.
3. Preserve compatibility identifiers and rollback behavior; clean only
   user-visible legacy names.
4. Keep current .NET namespace and project names (already StoryForge).

## Original issue scope

- Evaluate and select the new product or platform name.
- Check for confusingly similar names and relevant trademark use, especially in
  software, workflow automation, AI services, and business productivity.
- Check suitable domains and relevant social/developer namespace availability.
- Define the brand presentation and whether to retain a StrangeWave
  attribution.
- Inventory all repository references to StoryForge, including source code,
  configuration, workflow packages, documentation, tests, scripts, build/package
  metadata, installer assets, and user-facing strings.
- Plan a staged rename that preserves compatibility where needed (for example,
  existing data directories, configuration, API clients, package identifiers,
  and upgrade paths).
- Update repository branding and product-facing references consistently after
  the name is approved.
- Verify builds, tests, packaged installs, upgrades, and documentation after the
  rename.

## Acceptance criteria (historical #776; superseded by #988)

- [x] Decision recorded 2026-12-23 (#988): retain StoryForge; no replacement
  name. Formal trademark clearance remains a legal follow-up.
- [x] Rename impact and compatibility requirements are documented. See
  [rebrand-plan.md](../design/rebrand-plan.md) and
  [brand-decision.md](../design/brand-decision.md).
- [x] Product-facing naming uses StoryForge; legacy compatibility identifiers
  are documented rather than removed.
- [x] Existing installations, data, workflows, and integrations continue to
  work without a data migration; installer upgrade/rollback tests cover local
  data and workflow preservation.
- [ ] PR CI and packaged-install smoke verification pending; local focused tests
  cover the decision and compatibility.

## Notes

The original candidate list (TalcForge and ZeroForge) is superseded by the
decision record in [rebrand-plan.md](../design/rebrand-plan.md). Keep this
archive file and the plan together. If a rebrand is approved, create focused
implementation issues from the plan phases instead of reopening this item.
