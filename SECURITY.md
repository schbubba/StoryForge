# Security policy

StoryForge is a self-hosted application for a trusted local machine, LAN or
private network or VPN. Public internet exposure and cloud/SaaS hosting are not
supported security boundaries. The controls and residual risks are summarized
in [docs/security-overview.md](docs/security-overview.md) and detailed in
[docs/design/deployment-topologies.md](docs/design/deployment-topologies.md)
and [docs/design/security-audit.md](docs/design/security-audit.md).

## Supported versions

Security fixes target the current `main` branch and packages built from it.
There are no release tags or long-term-support branches in this repository yet
(checked 2026-12-23). Older snapshots and installations are supported on a
best-effort basis; update to current `main` before reporting if possible.

## Reporting a vulnerability

Do **not** open a public issue, discussion or pull request with vulnerability
details, credentials, personal data or exploit steps.

GitHub private vulnerability reporting is enabled on
`schbubba/StoryForge` (verified 2026-12-23). Submit reports through the
repository's private advisory form:

- <https://github.com/schbubba/StoryForge/security/advisories/new>

If the form is unavailable, contact the repository owner through GitHub
account [`@schbubba`](https://github.com/schbubba) and ask for a private
channel. Do not include vulnerability details in a public message, issue,
discussion or pull request.

Include:

- affected commit or package version and operating system;
- deployment topology (local, Network, remote runtime, MCP or package);
- clear reproduction steps or a proof of concept;
- observed and expected impact;
- safe logs or evidence with tokens, passwords, keys, prompts and personal
  data removed.

Do not send provider API keys, runtime keys, the owner password, the audit
producer token, `audit-runtime-token.json`, `audit.db`, vault files or customer
data. If you believe a credential was exposed, say which credential type and
when, and rotate or revoke it through the operator path without sharing the
value.

If private vulnerability reporting is disabled later, update this file and
[docs/support.md](docs/support.md) together.

## What to expect

Security reports are handled on a best-effort basis by the repository owner.
The severity definitions and internal planning targets are in
[docs/support.md](docs/support.md); they are not a contractual SLA or a
guaranteed response or fix time. We aim to acknowledge a report within the
internal High/Critical first-response target, ask for safe clarification,
confirm scope, and agree a coordinated disclosure date. A fix may be released
before public disclosure. We do not pay a bug bounty and do not guarantee that
every report is accepted or fixed.

## Safe-harbor intent

We welcome good-faith research on your own installation or a deployment you are
authorized to test. We intend not to pursue or support legal action for
research that stays within these rules:

- Test only your own or authorized deployments, data and accounts.
- Do not access, modify, exfiltrate or delete another person's data.
- Do not degrade service, run denial-of-service or load tests, or spam real
  installations.
- Do not use social engineering, phishing, physical access or credential
  stuffing against real users.
- Do not publish exploit details before a coordinated fix or disclosure date.
- Stop and report if you find a credential or personal data.

This is a statement of intent, not a waiver of third-party rights, a licence to
access systems you do not own, or a legal contract. The repository owner and
legal counsel must confirm any external policy before relying on it.

## Out of scope

- Public internet exposure, port-forwarded hosts, public CAs and cloud or
  multi-tenant hosting; these topologies are unsupported.
- Third-party provider or media service terms, outages and vulnerabilities;
  report those to the provider. Report project-specific integration flaws here.
- Vulnerabilities that require a compromised host OS, a malicious local
  process running as the same OS account, or stolen owner/admin credentials
  with no project-specific weakness. Documented residual risks are in the
  [deployment risk register](docs/design/deployment-topologies.md#62-risk-register)
  and [audit risk register](docs/design/security-audit.md#6-threat-model-and-risk-register).
- Denial-of-service volume tests, social engineering and physical attacks.
- Unsolicited bulk reports, automated scanner output without validation, and
  issues already public or fixed on current `main`.

## Related documents

- [Security overview and operator hardening checklist](docs/security-overview.md)
- [Contributing and private contact rules](CONTRIBUTING.md)
- [Support model and response targets](docs/support.md)
- [Network security mode](docs/security-network-mode.md)
- [Self-hosted deployment guide](docs/deployment-guide.md)
