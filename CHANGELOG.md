# Changelog

Notable changes to StoryForge are recorded here. The format follows the
grouping in [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Contract
versions, deprecation rules and the release-notes process are in
[docs/compatibility.md](docs/compatibility.md).

Earlier work is recorded in the design records, milestone summaries and
research archive listed in [docs/README.md](docs/README.md).

## Unreleased

### Added

- Compatibility, deprecation and release-notes policy in
  [docs/compatibility.md](docs/compatibility.md), with contract versions and
  compatibility tests (#984).
- Role-based guides for end users, organization administrators and installation
  operators: [docs/getting-started.md](docs/getting-started.md),
  [docs/admin-guide.md](docs/admin-guide.md) and
  [docs/operator-guide.md](docs/operator-guide.md) (#985).
- Maintainer handover package and support model in
  [docs/handover.md](docs/handover.md) and
  [docs/support.md](docs/support.md) (#986).
- Complete documentation index in [docs/README.md](docs/README.md), separating
  current guides, design records, historical summaries, reports and the
  research archive (#985).
- Documentation link checker in `scripts/check_docs_links.py`, run by the Ruff
  CI job and the Python tests, plus `tests/unit/test_docs_and_compatibility.py`
  for contract-document and docs-index consistency (#984, #985).

### Changed

- The README package count now states five default workflow packages and the
  README documentation index links the new guides and policies (#985).
- Architecture, inference-service, package-format and installation docs link
  to the compatibility policy (#984).
- CONTRIBUTING describes the changelog and compatibility checklist for pull
  requests (#984).

## Notes for authors

- Add entries under `## Unreleased` in the same pull request as the change.
- Use `Added`, `Changed`, `Deprecated`, `Removed`, `Fixed` or `Security`.
- For a breaking change or migration, name the contract, the old and new
  versions, and the action a user must take.
- At release time, move `Unreleased` entries under a version and date heading.

Release entry template:

```markdown
## [version] - YYYY-MM-DD

### Added
- ...

### Changed
- ...

### Deprecated
- Contract or behavior, replacement, and planned removal release.

### Removed
- ...

### Fixed
- ...

### Security
- ...
```
