# Plan and execute the StoryForge rebrand

Status: planning and research complete; blocked on owner decisions. Archived
from GitHub issue [#776](https://github.com/schbubba/StoryForge/issues/776) on
2026-12-20. The source of truth for the full research, candidate checks, compatibility
rules and staged migration plan is
[StoryForge rebrand research and migration plan](../design/rebrand-plan.md).
This archive file and that plan are the tracking place for the open decisions
after issue #776 closes. Update both together when a decision is made. Do not
start a broad mechanical rename until the name and migration strategy are
approved.

## Goal

Rename StoryForge to a name that reflects the platform's evolution beyond its
original story and short-drama focus.

## Current state

- TalcForge and ZeroForge were rejected on 2026-12-18.
- The fresh shortlist is Craftweft, Sableweft, Wynvessa, Quillflint, Larkflint
  and Tessalin. Craftweft, Sableweft and Wynvessa are the recommended first
  choices for professional trademark clearance. No candidate is approved.
- The planning document inventories 477 tracked files and records the
  compatibility and rollback rules for data roots, configuration, UI storage,
  native pin keys, vault identifiers, wire contracts, certificates, mobile app
  ID and package names.

## Open owner decisions

1. Choose one or more names from the shortlist for professional clearance, ask
   for another shortlist, or pause the rebrand.
2. Decide whether StrangeWave stays as a visible attribution, for example
   "A StrangeWave project" or "by StrangeWave".
3. Confirm the permanent compatibility policy for data roots, vault identifiers,
   wire contracts, mobile app ID and legacy aliases.
4. Confirm whether internal .NET namespaces and project names rename in this
   rebrand or in a separate mechanical change after product-facing surfaces.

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

## Acceptance criteria

- [ ] A replacement name is explicitly approved after clearance research.
- [x] Rename impact and compatibility requirements are documented before
  implementation. See [rebrand-plan.md](../design/rebrand-plan.md).
- [ ] No unintended legacy StoryForge branding remains in user-facing product
  surfaces.
- [ ] Existing installations, data, workflows, and integrations continue to
  work or have a documented migration path.
- [ ] CI and packaged-install smoke tests pass on supported platforms.

## Notes

The original candidate list (TalcForge and ZeroForge) is superseded by the
decision record in [rebrand-plan.md](../design/rebrand-plan.md). Keep this
archive file and the plan together. If a rebrand is approved, create focused
implementation issues from the plan phases instead of reopening this item.
