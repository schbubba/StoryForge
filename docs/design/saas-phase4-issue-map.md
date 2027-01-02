# Phase 4 SaaS issue map

Status: **issue map created 2027-01-02.** The owner approved and created the
Phase 4 backlog issues listed here. This map links planned IDs to issue
numbers. It does not claim Phase 4 implementation, production customer traffic,
live cloud deployment, managed RDS proof, production signing, on-call
readiness, live monitoring/SIEM, legal/privacy clearance or penetration-test
acceptance.

Related records:
[SaaS implementation roadmap](saas-implementation-roadmap.md) §6,
[SaaS security model](saas-security-model.md),
[SaaS architecture](saas-architecture.md) §5.3.1,
[SaaS Phase 0 decision log](saas-phase0-decision-log.md),
[Phase 3 acceptance evidence](../reports/saas-phase3-acceptance-evidence-2027-01-02.md),
[external-dependency backlog](../backlog/README.md) and
[documentation index](../README.md).

## 1. Phase tracker

| Planned ID | Issue | Title |
|---|---|---|
| `PHASE4` | [#1511](https://github.com/schbubba/CronusFlow/issues/1511) | Phase 4: Hosted runtime, public ingress and operations tracker |

## 2. Phase 4 hosted runtime, public ingress and operations issues (`P4OPS`)

| Planned ID | Issue | Title | Depends on |
|---|---|---|---|
| `P4OPS-01` | [#1496](https://github.com/schbubba/CronusFlow/issues/1496) | Phase 4 operations: build reproducible host, runtime and migration container images | None; builds on Phase 3 |
| `P4OPS-02` | [#1499](https://github.com/schbubba/CronusFlow/issues/1499) | Phase 4 operations: add infrastructure-as-code for the hosted deployment stack | Phase 3; `P0-RAW-5` |
| `P4OPS-03` | [#1497](https://github.com/schbubba/CronusFlow/issues/1497) | Phase 4 operations: add deployment pipeline with staged rollout and rollback | `P4OPS-01`, `P4OPS-02` |
| `P4OPS-04` | [#1498](https://github.com/schbubba/CronusFlow/issues/1498) | Phase 4 operations: harden public ingress, trusted proxies, TLS, WAF and request limits | `P4OPS-02` |
| `P4OPS-05` | [#1500](https://github.com/schbubba/CronusFlow/issues/1500) | Phase 4 operations: add hosted health/readiness and platform operational endpoints | `P4OPS-02`, coordinates `P4OPS-03` |
| `P4OPS-06` | [#1503](https://github.com/schbubba/CronusFlow/issues/1503) | Phase 4 operations: add centralized metrics, logs and traces with tenant labels and secret redaction | `P4OPS-05`, coordinates `P4OPS-12` |
| `P4OPS-07` | [#1501](https://github.com/schbubba/CronusFlow/issues/1501) | Phase 4 operations: add dashboards, alerts, SLOs and RTO/RPO targets | `P4OPS-06`, coordinates `P4OPS-08`, `P4OPS-09` |
| `P4OPS-08` | [#1502](https://github.com/schbubba/CronusFlow/issues/1502) | Phase 4 operations: automate backup/PITR and prove restore drills | `P4OPS-02`, `P4OPS-03`, `P4OPS-05` |
| `P4OPS-09` | [#1506](https://github.com/schbubba/CronusFlow/issues/1506) | Phase 4 operations: add incident runbooks, on-call escalation and tabletop exercises | coordinates `P4OPS-04`, `P4OPS-06`, `P4OPS-07`, `P4OPS-08` |
| `P4OPS-10` | [#1504](https://github.com/schbubba/CronusFlow/issues/1504) | Phase 4 operations: move release signing to production key custody and signed metadata | coordinates `P4OPS-01`, `P4OPS-03`, `P4OPS-11`; external #979 |
| `P4OPS-11` | [#1505](https://github.com/schbubba/CronusFlow/issues/1505) | Phase 4 operations: add dependency and image vulnerability gates to release evidence | `P4OPS-01` |
| `P4OPS-12` | [#1507](https://github.com/schbubba/CronusFlow/issues/1507) | Phase 4 operations: define hosted runtime service roles, pools and per-tenant concurrency | `P4OPS-01`, `P4OPS-02`, `P4OPS-05`; Phase 3 shared state |
| `P4OPS-13` | [#1510](https://github.com/schbubba/CronusFlow/issues/1510) | Phase 4 operations: add provider-key and cost monitoring hooks with budget alerts | `P4OPS-06`, `P4OPS-12` |
| `P4OPS-14` | [#1508](https://github.com/schbubba/CronusFlow/issues/1508) | Phase 4 operations: verify hosted public TLS smoke and end-to-end flows | `P4OPS-01`–`P4OPS-06`, `P4OPS-12`, `P4OPS-13` |
| `P4OPS-15` | [#1509](https://github.com/schbubba/CronusFlow/issues/1509) | Phase 4 operations: run operational acceptance verification and readiness report | `P4OPS-01`–`P4OPS-14` |

## 3. Dependency order

1. Start with `P4OPS-01` (images) and `P4OPS-02` (infrastructure-as-code).
2. Add `P4OPS-03` (deployment/rollback), `P4OPS-04` (ingress), `P4OPS-05`
   (health/operations endpoints), `P4OPS-06` (telemetry) and `P4OPS-07`
   (dashboards/alerts/SLOs).
3. Add backup/restore, runbooks, signing, vulnerability gates, runtime roles
   and cost hooks (`P4OPS-08`–`P4OPS-13`).
4. Verify public TLS smoke/E2E (`P4OPS-14`), then run acceptance verification
   and the readiness report (`P4OPS-15`) before closing tracker #1511.

The exact issue-level blockers and feeds are listed in each issue body.

## 4. Guardrails and external blockers

- No production customer traffic, billing, prices, plan enforcement or pooled
  routes are enabled by Phase 4. Self-hosted SQLite and package behavior stay
  unchanged.
- Managed RDS/PITR proof and pooled hosted enablement remain Phase 9
  (#1323/#1359/#1360). The PostgreSQL pooled option stays deferred under
  `P0-PG-1` (#1326).
- Live cloud deployment, domain/certificate, monitoring/SIEM, on-call staffing,
  production signing key/certificate custody, legal/privacy review,
  penetration testing and cloud budget/account inputs are external blockers
  until evidence exists. They must be recorded as blockers, not claimed as
  complete.
- Existing production signing items remain in the
  [external-dependency backlog](../backlog/README.md), including #979, #971 and
  managed RDS proof.
