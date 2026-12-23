# Changelog

Notable changes to StoryForge are recorded here. The format follows the
grouping in [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Contract
versions, deprecation rules and the release-notes process are in
[docs/compatibility.md](docs/compatibility.md).

Earlier work is recorded in the design records, milestone summaries and
research archive listed in [docs/README.md](docs/README.md).

## Unreleased

### Added

- Encrypted full-instance backup and restore (`backup create|list|status|restore`, AES-256-GCM with PBKDF2-SHA256), consistent snapshots of all host/runtime/audit/vault stores, manifest hashes, audit-chain verification, scheduled backups with retention and sanitized status/diagnostics, plus passphrase-protected runtime vault export/import and master-key rotation with previous-key recovery (#976).
- Real two-version upgrade and rollback acceptance coverage on Linux and Windows (`scripts/upgrade-rollback.sh`/`.ps1`) with seeded data, legacy workflow preservation, failed-upgrade recovery and runtime contract-mismatch readiness checks (#977).
- Deterministic failure-injection/recovery tests, a repeatable reliability benchmark (`scripts/reliability_benchmark.py`) and a recorded single-host load/recovery report (#978).
- Opt-in release signing hooks (`STORYFORGE_RELEASE_SIGNING_KEY_FILE` detached ECDSA P-256 archive signatures, Windows Authenticode via environment PFX/password), verification tooling, unsigned-build markers, and an explicit signed-metadata update check (`StoryForge.App update check`) with tamper/offline handling and no telemetry or auto-install (#979).
- Automated WCAG 2.2 AA accessibility scans and keyboard/focus checks in Browser E2E (`ui/e2e/accessibility.spec.ts`), plus fixed step-reorder names and lineage link target sizes (#974).
- General host `/api` rate limiter with separate expensive/streaming budgets,
  principal or accepted-socket keying, RFC 9457 429 Problem Details, stable
  `rate_limited` code, `Retry-After`, safe optional `rate_limit.exceeded` audit
  and configurable `StoryForge:RateLimiting` defaults (#968).
- Restart-persistent, process-shared login and pairing limiter state in
  `data/rate-limits.db` with hashed keys and owner-reset clearing (#968).
- Completed audit event coverage for previously deferred host endpoint
  families, agent actor attribution, Python/runtime service lifecycle events,
  and documented mandatory/optional/deferred guarantees (#969).
- Optional authenticated HTTPS audit listener for remote runtimes
  (`StoryForge:Audit:RemoteUrl` / `STORYFORGE__AUDIT__REMOTEURL`) with host TLS,
  Host allowlist, Origin rejection and runtime producer token (#970).
- Separate runtime inference/step and admin keys via
  `StoryForge:Inference:BearerToken` and
  `StoryForge:Inference:AdminBearerToken` (admin falls back to the bearer token),
  Python CA-file verification, advisory delegated operator subject in runtime
  audit events, and a repeatable remote-runtime acceptance test (#970).
- Self-hosted deployment guide with systemd and Windows supervision examples
  (including an ACL and environment-file launcher for the Windows task),
  HTTPS nginx reverse-proxy example, `scripts/preflight.py` checks,
  `scripts/deployment_acceptance.py`, certificate rotation/re-pairing procedure,
  startup warning for Network mode binding `0.0.0.0`/`::`, and redirect refusal
  on runtime clients (#987).
- Root `SECURITY.md` vulnerability disclosure policy with GitHub private
  vulnerability reporting enabled, and
  [security overview and hardening checklist](docs/security-overview.md) covering
  trust boundaries, assets, residual risks and independent testing status
  (#972).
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

- Partial Settings host backups are clearly separated from encrypted full-instance backups; operator, install and handover docs document recovery, vault portability, signing, update checks and single-host limits (#974, #976, #977, #978, #979).
- Rate limiting, audit coverage, remote-runtime TLS/audit and split-key
  behavior, deployment portability and security documentation now match the
  current code and configuration names (#968, #969, #970, #972, #987).
- Network mode logs a warning for all-interface binds; runtime admin clients,
  diagnostics clients and the workflow step client refuse automatic redirects
  (#987, #970).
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
