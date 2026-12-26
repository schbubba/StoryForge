# External-dependency backlog

Status: register updated 2026-12-26.

This folder records backlog items deferred out of the GitHub issue tracker
because their remaining acceptance needs external input: a paid or independent
service, live provider credentials, production signing certificates, physical
devices, a fresh clean environment, named people, or owner/legal review. Moving
an item here is not a completion claim. The repository must not claim live
provider acceptance, a penetration test, signed production releases, physical
device verification, clean-environment acceptance, or legal clearance until the
required evidence exists.

When the external input becomes available, record the evidence in the linked
report, update this register, and restore a GitHub issue if more work remains.
The automated rolling maintainability report (#641) and other issues that can be
done from repository code and tests stay in the issue tracker.

## Register

| Source issue | Subject | External input needed | Evidence already in repository | Remaining acceptance |
| --- | --- | --- | --- | --- |
| #971 | Independent penetration test and remediation | Independent security tester and testing budget | Security controls, automated tests, [security overview](../security-overview.md), disclosure policy and security design | Written scope, independent report, triage and fixes, retest evidence |
| #975 | Live provider and media acceptance | Real provider credentials, hosted accounts, local model server or media engine installs | Verification hardening and harness merged in PR #1099 (`6fa9f4f`); [live provider acceptance report](../reports/live-provider-acceptance.md); [provider acceptance requirements](../provider-acceptance-requirements.md) | Passing text, image, speech and music run with sanitized evidence |
| #979 | Production signed releases and verified update check | Production code-signing certificate/key, trusted publisher/timestamp settings, release metadata key and hosting | Signing hooks, verification scripts, smoke tests and update-check CLI merged in PR #1002 (`5f4dd10`); [signing acceptance report](../reports/signing-acceptance.md) | Actually signed Windows artifact, authenticated Linux signature, configured update metadata and verification evidence |
| #980 | Physical Android and iOS connect-shell verification | Physical Android and iOS devices and test hosts | Connect shell, pairing/certificate-pinning code, native/unit tests and [mobile research](../research/mobile-shell-device-verification.md) | Physical-device matrix, pass/fail results, defect fixes and documented limits |
| #985 | Role-based guide final acceptance | Fresh physical machine or VM, explicit LAN address/firewall, browser trusting the test certificate, live provider | Guides in [getting started](../getting-started.md), [administrator guide](../admin-guide.md) and [operator guide](../operator-guide.md); partial clean-environment record in [deployment guide](../deployment-guide.md) | Full clean-environment walkthrough and final guide sign-off |
| #986 | Handover and support-readiness package | Owner confirmations, named subsystem owners, backup maintainers, an alternate administrator and a second reviewer | Draft [maintainer handover](../handover.md), [support model](../support.md), partial acceptance addendum and walkthrough record | Named roles, owner confirmations, external account/key inventory, second-reviewer walkthrough and closure of related external items |
| #997 | Owner/legal licence confirmations and licence metadata | Owner and legal counsel review; source-origin, IP assignment and trademark confirmations | Provisional proprietary `LICENSE`, `NOTICE`, `CONTRIBUTING.md`, [provenance register](../provenance.md), supply-chain evidence and package metadata review | Final legal wording and holder name, source-origin/IP/trademark confirmations, then remaining package metadata updates |
| C7–C10 live calendar acceptance (former #1110–#1113) | Live Google OAuth/consent, secondary-calendar sync and manual feed-subscriber import | A Google Cloud project/account and approved redirect URI, live test account, and an external calendar subscriber client | C1–C10 code, fake-provider tests, [platform calendar interoperability verification](../reports/platform-calendar-interoperability-verification.md), [evaluation remediation](../reports/evaluation-remediation-2026-12.md) | Real OAuth consent/callback, live outbound and gated two-way sync, manual subscriber import/rotation, sanitized evidence; live two-way remains gated off |
| #961 | Program: Security and trust hardening for 1.0 | Remaining child #971 (independent penetration test) | Child issues #968, #969, #970 and #972 are closed | All program acceptance is deferred with #971 |
| #962 | Program: Production reliability and independent verification | Remaining children #975, #979 and #980 | Child issues #973, #974, #976, #977 and #978 are closed | All program acceptance is deferred with the items above |
| #963 | Program: Commercial and transferability readiness | Remaining children #985, #986 and #997 | Child issues #981, #982, #983, #984, #987, #988, #989 and #990 are closed | All program acceptance is deferred with the items above |

## Security and trust

### Independent penetration test (former #971)

- **External dependency:** an independent security tester and separate testing
  fee. Internal tests and design review do not satisfy this item.
- **Already delivered:** Network-mode security, RBAC, scoped service tokens,
  device pairing and pinning, MCP OAuth, encrypted vault, hash-chained audit,
  diagnostics redaction, disclosure policy in `SECURITY.md`, and the
  [security overview](../security-overview.md).
- **Remaining:** define the written engagement scope, run the independent test,
  handle findings confidentially, fix verified findings, retest and archive the
  sanitized report in `docs/reports/`. Never include secrets or customer data.
- **Current claim:** no external penetration test or security assessment report
  exists.

## Production reliability and independent verification

### Live provider and media acceptance (former #975)

- **External dependency:** real provider credentials, hosted provider accounts,
  a running local model server or optional media engine installs (with model
  weights or GPU where required).
- **Already delivered:** response-body validation for verification, 24-hour pass
  expiry, startup gating, stale-route handling, and the opt-in sanitized harness
  `scripts/live_provider_acceptance.py` with tests and operator procedure. See
  the [live provider acceptance report](../reports/live-provider-acceptance.md).
- **Remaining:** run `scripts/live_provider_acceptance.py --require-all` with
  real credentials for text, image, speech and music; record date, commit,
  provider/model, endpoint/protocol, parameters, pass/fail, latency and usage in
  sanitized evidence. Skipped runs do not satisfy this item.
- **Current claim:** live acceptance has not run. Automated tests use stubs and
  fake engines.

### Production signed releases and update check (former #979)

- **External dependency:** production Windows code-signing certificate and
  password, trusted timestamp/publisher configuration, release signing key
  custody, and hosted signed update metadata. Keys and secrets must stay outside
  the repository.
- **Already delivered:** opt-in archive ECDSA P-256 and Windows Authenticode
  hooks, `scripts/sign_release.py`, `scripts/verify_release.py`, unsigned-build
  markers, release-signing smoke jobs with ephemeral test credentials, and the
  explicit `StoryForge.App update check` CLI. See the
  [signing acceptance report](../reports/signing-acceptance.md).
- **Remaining:** sign real release artifacts, configure trusted
  publisher/timestamp settings, publish signed metadata, run verification on the
  real artifacts, and record the evidence. Deferred follow-ups named in the
  signing acceptance report (Settings UI card, diagnostics bundle entry,
  background check) also remain open with this item; they did not satisfy the
  gating external acceptance.
- **Current claim:** no production signing certificate or trusted update
  metadata is configured; local builds remain marked `unsigned-local-build`.

### Platform calendar live Google and subscriber acceptance (C7–C10)

- **External dependency:** a Google Cloud project/account with an approved
  redirect URI and live test calendar, plus an external calendar subscriber
  client. No live Google credentials were used in the repository tests.
- **Already delivered:** C1–C10 code, deterministic fake-provider coverage,
  managed runtime vault wiring in `f8c78d8`, and the
  [interoperability verification report](../reports/platform-calendar-interoperability-verification.md).
- **Remaining:** run real OAuth consent/callback, create/bind the app-created
  secondary calendar, test one-way and gated two-way sync, import a live feed
  into an external calendar client, and record sanitized evidence. Live two-way
  sync stays disabled until C9 live verification and explicit approval.
- **Current claim:** live Google OAuth, secondary-calendar sync, live vault
  restart and manual subscriber import are not verified. Automated tests use the
  deterministic fake provider and local HTTP checks.

### Physical Android and iOS verification (former #980)

- **External dependency:** physical Android and iOS devices, plus a test host
  with test certificates. Emulators or simulators may supplement but cannot
  replace physical sign-off.
- **Already delivered:** Capacitor connect shell, QR/manual pairing, certificate
  pinning, revocation/rotation behavior, native/unit tests and the
  [mobile shell device verification research](../research/mobile-shell-device-verification.md).
- **Remaining:** run the physical-device matrix for launch/probe, QR
  allow/deny/cancel, manual link, one-time code, pairing success/failure, pinned
  navigation, API/page loads, iOS SSE, certificate mismatch rejection and
  rotation/re-pairing. Fix defects and record device/OS/build/tool versions and
  explicit limits.
- **Current claim:** physical-device verification is not recorded.

## Commercial and transferability readiness

### Role-based guide final acceptance (former #985)

- **External dependency:** a fresh physical machine or VM, an explicit LAN
  address with firewall rule, HTTPS UI sign-in in a browser that trusts the test
  certificate, and a live provider for the provider walkthrough.
- **Already delivered:** getting-started, administrator and operator guides;
  documentation index and link checker; compatibility/changelog policy; partial
  clean-environment walkthrough on a Windows workstation in an isolated
  temporary root, recorded in the
  [deployment guide](../deployment-guide.md#acceptance-record-2026-12-24-partial).
- **Remaining:** complete the full clean-environment checklist and record final
  guide acceptance. The partial walkthrough used loopback and a stub runtime,
  not a fresh VM or live provider.

### Handover and support-readiness package (former #986)

- **External dependency:** owner confirmations and named people: subsystem
  owners, backup maintainers, an alternate repository administrator, and a
  second reviewer. It also needs the external account/key inventory, domain/DNS
  and brand asset confirmations, and closure of the related external items
  above.
- **Already delivered:** draft [maintainer handover](../handover.md),
  [support model](../support.md), ownership roles table, release checklist,
  incident/support escalation, known risks, decision index and the partial
  clean-environment addendum.
- **Remaining:** record the missing names, owner confirmations and inventory;
  complete a second-reviewer handover walkthrough; keep the package marked draft
  until those external inputs are recorded.

### Owner/legal licence confirmations and metadata (former #997)

- **External dependency:** owner and legal counsel review, plus provenance and
  IP confirmations from the owner and contributors.
- **Already delivered:** provisional proprietary policy direction and documents
  (`LICENSE`, `NOTICE`, `CONTRIBUTING.md`, [provenance register](../provenance.md),
  `docs/provenance-assets.json`), supply-chain evidence, and the recorded
  pending review items.
- **Remaining:** confirm the copyright-holder legal name and final wording;
  complete legal review of `LICENSE`, `NOTICE` and the CLA-style agreement;
  confirm contributor/contractor IP assignment and AI-assisted provenance;
  confirm native pinning source origin or retain required attribution; confirm
  authorship/chain of title and trademark clearance; review provider/model and
  runtime bundle terms. After confirmation, update remaining package licence
  metadata and related tests/supply-chain expectations. Do not publish packages
  with conflicting metadata.
- **Current claim:** these documents are not legal advice, clearance or a legal
  opinion.

## Program trackers moved with the external items

The three program umbrella issues remain useful history, but their remaining
acceptance criteria all depend on the external items above, so they are tracked
here with the child items.

- **#961 Program: Security and trust hardening for 1.0** — completed children:
  #968, #969, #970, #972. Deferred child: #971.
- **#962 Program: Production reliability and independent verification** —
  completed children: #973, #974, #976, #977, #978. Deferred children: #975,
  #979, #980.
- **#963 Program: Commercial and transferability readiness** — completed
  children: #981, #982, #983, #984, #987, #988, #989, #990. Deferred children:
  #985, #986, #997.

## Internal remediation and zero-paid backlog (2026-12-26)

The evaluation remediation backlog stays in the GitHub issue tracker because it
needs repository code, tests and documentation only, not external input. See
[evaluation remediation](../reports/evaluation-remediation-2026-12.md) and
[zero-paid-dependency feature opportunities](../reports/no-paid-dependency-feature-opportunities-2026-12.md).

- Maintainability: #1124 (calendar store splits), #1125 (calendar host/sync
  worker splits), #1126 (calendar UI splits), #1127 (small Python helper
  extractions).
- Zero-paid implementation: #1128 (Operations integration secrets to the
  managed vault), #1132 (Google Calendar host configuration), #1135 (calendar
  feed/connection/sync routes in the application OpenAPI contract).
- Design spikes: #1129 (generic webhooks), #1130 (scheduled/triggered report
  generation), #1131 (dated source records for calendar overlays), #1133 (email
  integration foundation), #1134 (read-only database connectivity).

These issues are proposed work awaiting review/approval; they are not part of
this external-dependency register and do not close any listed external item.

## Rules for updating this register

1. Do not mark an item complete without the external evidence named in its
   original acceptance criteria.
2. Put sanitized evidence in the linked report before changing its status here.
3. Update the docs index or related guides when a claim changes.
4. Reopen or create a GitHub issue when external input becomes available and
   repository work is needed to close the remaining acceptance criteria.
