# Support model and severity definitions

Status: internal planning assumptions recorded on 2026-12-23 for issue #986.
These targets guide maintainers and are **not** a contractual service-level
agreement (SLA), warranty or guaranteed response time. The repository owner
must confirm or revise them before any external commitment. The support model
uses GitHub issues only and is best-effort with the current maintainer team.

Related documents: [maintainer handover](handover.md),
[compatibility policy](compatibility.md), [operator guide](operator-guide.md),
[administrator guide](admin-guide.md), [end-user guide](getting-started.md) and
[CONTRIBUTING.md](../CONTRIBUTING.md).

## Scope and channel

- **In scope:** questions, defect reports and feature requests for the
  StoryForge repository, documentation, host, Python runtime, UI and workflow
  packages as shipped in this repository.
- **Out of scope:** public internet exposure of a host, cloud/SaaS hosting,
  third-party provider outages or terms, customer-specific workflow content and
  bespoke consulting. These can be declined or turned into a separately agreed
  engagement.
- **Channel:** GitHub issues on `schbubba/StoryForge`. There is no monitored
  email address, phone line or chat channel recorded. Do not use public issues
  for security vulnerability details or for credentials and personal data.
- **Security reports:** follow the private disclosure path in
  [SECURITY.md](../SECURITY.md) and the private contact rule in
  [CONTRIBUTING.md](../CONTRIBUTING.md). The only recorded private contact is
  the repository owner's GitHub account `schbubba`; do not post vulnerability
  details in a public issue. GitHub private vulnerability reporting is enabled
  on the repository (verified 2026-12-23); use the private advisory form linked
  from `SECURITY.md`. If the form is unavailable, contact the repository owner
  through GitHub account `schbubba` without technical details. If reporting
  settings change, update `SECURITY.md` and this document together.

## Severity definitions and internal response targets

Severity is set during triage by maintainers. The targets are internal
planning targets measured in maintainer business days, excluding public
holidays and periods the repository owner announces. Days are not a promise
and can change with maintainer availability.

| Severity | Definition | Examples | Internal first-response target | Fix target (planning only) |
|---|---|---|---|---|
| **Critical** | Data loss or corruption, security compromise, or a supported deployment that cannot run at all with no workaround. | Cross-organization data exposure; audit chain broken without tampering; host data destroyed; all workflow runs fail after upgrade. | 1 business day | Mitigation or workaround as soon as practical; no fixed fix date. Security fixes may be released before disclosure. |
| **High** | A primary function is broken or a security control fails, with no practical workaround, or data is at risk. | Network-mode login broken; package validation rejects a valid shipped package; backup restore fails; approval gate bypassed. | 3 business days | Target next suitable release after the fix is verified; no guaranteed date. |
| **Normal** | A function is impaired but a workaround exists, or a non-critical defect affects an integration. | Provider verification fails for one provider with a manual workaround; UI display error; export gate message unclear; one adapter error. | 10 business days | Grouped into a planned release; can wait for related work. |
| **Low** | Cosmetic, documentation or enhancement request with no immediate operational impact. | Typo in a guide; theme polish; new workflow example; nice-to-have UI change. | Best effort, not guaranteed | Backlog; may remain open without a fix date. |

A security report is treated as Critical or High until triage says otherwise.
Targets apply to an initial maintainer response (triage, question or
acknowledgement), not to a complete fix.

## Triage process

1. **Acknowledge and protect.** Check for security or personal data. If the
   report contains secrets, exploit details or personal data in public, ask the
   maintainer to hide/remove it, preserve a private record and follow the
   security escalation path.
2. **Reproduce and classify.** Capture the affected version, operating system,
   workflow package, commands or UI route and logs with secrets removed. Set
   the affected `system:*` and `area:*` labels and one priority label
   (`priority:high`, `priority:medium` or `priority:low`). Use existing
   repository labels only; do not create new labels ad hoc.
3. **Check duplicates and scope.** Link related issues and design records.
   Separate "not built" expectations from defects; link the relevant design
   or limit in the [documentation index](README.md). Do not promise an
   uncommitted feature date.
4. **Set severity and target.** Record the severity in the issue or triage
   note. Assign an owner role (repository owner or named subsystem maintainer)
   and a next action. If there is no named subsystem maintainer, the repository
   owner holds the escalation.
5. **Escalate if needed.** Escalate Critical items, security reports and items
   blocked by ownership gaps directly to the repository owner. Escalate
   cross-subsystem issues with links to the affected docs and evidence.
6. **Close and follow up.** Close when fixed with verification evidence (CI
   link, test name or doc link) or when explicitly declined/duplicated with a
   reason. Reopen if new evidence shows the issue remains.

## Release cadence and deprecations

- **Cadence:** the project has no fixed release calendar. Releases are prepared
  when there are reviewed changes worth shipping or a security/operational fix
  is needed. Builds and CI artifacts do not imply a release. The repository
  owner can announce an ad hoc cadence; if so, record it here with a date.
- **Release readiness:** the [release ownership checklist](handover.md#release-ownership-checklist)
  applies. Required CI checks must pass and the exact-commit evidence ships
  with the package.
- **Deprecations and support windows:** follow the
  [compatibility policy](compatibility.md#adding-deprecating-and-removing-contracts).
  A non-security deprecation gets a `Deprecated` changelog entry and at least 90
  days and one release with the replacement before removal, whichever is
  longer. Security fixes can shorten the window and record the reason.
- **Supported versions:** the current release and the immediately previous
  minor release line receive compatibility and security fixes. Older versions
  must upgrade first. There is no indefinite support promise.

## Escalation path

1. **Triage maintainer or repository owner** for initial classification and
   routing.
2. **Subsystem maintainer** for host, runtime, UI, operations or release
   ownership when named in [the ownership map](handover.md#subsystem-ownership-map).
   Until a role is named, the repository owner acts for it.
3. **Repository owner** for blocking decisions, owner/legal confirmations,
   release approval, repository administration and any Critical or security
   incident.
4. **Security disclosure** follows [SECURITY.md](../SECURITY.md) and
   [CONTRIBUTING.md](../CONTRIBUTING.md) through the repository owner's GitHub
   account `schbubba`. Do not create a public issue with exploit details.

## Known support constraints

- One recorded repository owner and no named backup maintainers or repository
  administrators. Key-person risk is a known limitation; see
  [handover known risks](handover.md#known-risks-and-limitations).
- No contractual SLA, no 24/7 coverage and no external email/phone support
  channel. The targets above are internal planning assumptions only.
- Supported deployments are local desktop and trusted LAN/private-network
  topologies. Public internet exposure, cloud hosting and distributed runtime
  fleets are out of scope. See [deployment topologies](design/deployment-topologies.md).
- Release artifacts are marked unsigned unless the release owner supplies
  external signing secrets; the verified update check is manual CLI only.
  Encrypted full-instance backups support schedule and retention, and real-package
  upgrade/rollback acceptance runs in CI with a runtime stub. Clean-environment
  host install and a physical clean-machine drill are external dependencies in
  the [external-dependency backlog](backlog/README.md); deployment/preflight
  portability is in the [deployment guide](deployment-guide.md); manual
  screen-reader verification remains a known limit.
- Project ownership transfer and some project membership actions remain
  API-only. Organization onboarding, lifecycle, leave and service-identity
  management are available in the Organizations page. Point users to the
  [administrator guide](admin-guide.md) for current UI and API routes.
- Support targets may change when maintainer capacity or project scope changes.
  Record changes in [CHANGELOG.md](../CHANGELOG.md) and this document with a
  date.
