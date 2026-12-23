# Maintainability burn-down report (issue #990)

Date: 2026-12-23. Snapshot: `0247731` (the 2026-12-22 nightly report).

## Result against the frozen snapshot

The 2026-12-22 nightly report had **27 active findings** (25 baselined, 0 expired).
On this branch, **all 27 snapshot findings are resolved (27 of 27, 100%)**; the
acceptance target was at least 22 of 27 (80%). No new baseline suppression or
exception was added for this burn-down:

- `SecurityService.cs` was already below the 800-line threshold on current
  `main` before this branch.
- The remaining 26 findings were split by cohesive responsibility in this
  branch, with no public API, route, RBAC, audit, database schema, migration or
  generated-contract changes.

Resolved findings (27):

| Area | Resolved snapshot findings |
|---|---|
| Host security and audit (7) | `AuditServer.cs`, `AuthEndpoints.cs`, `RbacAuthorization.cs`, `RbacService.cs`, `SecurityService.cs` (already resolved), `SecurityStore.Rbac.Agents.cs`, `SecurityStore.cs` |
| Host operations and workflow APIs (4) | `OperationsEndpoints.Operations.cs`, `OperationsEndpoints.Work.cs`, `WorkflowRunApi.cs`, `WorkflowEvaluationValidator.cs` |
| Operations storage (7) | `OperationsStore.cs`, `OperationsStore.Definitions.cs`, `OperationsStore.Operations.cs`, `OperationsStore.Records.cs`, `OperationsStore.Runs.cs`, `OperationsStore.TeamsQueues.cs`, `OperationsStore.WorkItems.cs` |
| Python runtime and scripts (7) | `scripts/mcp_smoke.py:run_gateway_scenario`, `scripts/measure_diagnostics.py:run_measurements`, `src/inference/contracts/diagnostics.py` (module and `create_event`), `src/inference/mcp/bridge.py:McpBridgeApp.__call__`, `src/inference/mcp/tools.py:build_tool_definitions`, `src/inference/workflow/service.py:WorkflowStepService._execute` |
| UI (2) | `ui/src/components/WorkflowBuilderModelEditor.tsx`, `ui/src/pages/organizations/AgentsCard.tsx` |

Each target now meets the nightly thresholds (C# and Python modules at most 800
lines, Python functions at most 100 lines, TypeScript modules at most 500
lines). Focused tests cover the moved behavior; existing suites were not
weakened. `tests/unit/test_docs_and_compatibility.py` now checks migrations in
both `OperationsStore.cs` and `OperationsStore.Schema.cs` because the schema
split moved migrations 4–14 without changing their order or content.

## Rolling report and remaining work

A dry run of `scripts/nightly_review.py` on this branch reports **34 active
findings** outside the frozen 2026-12-22 snapshot (for example newer operations
modules and scripts added after that snapshot). They remain visible in the
rolling #641 report for normal weekly maintainability triage; they are not
hidden by baseline entries and are outside #990's frozen-snapshot acceptance
scope. The next nightly run on `main` will publish the post-split count.
No baseline entries were added or removed.

## Verification

- `scripts/nightly_review.py --dry-run` shows no snapshot finding in the active
  list.
- Focused .NET tests and solution build, UI typecheck/build, targeted Python
  pytest and Ruff, OpenAPI drift, docs link checks and `git diff --check` were
  run. The full UI suite had one existing timing-sensitive failure in
  `ProjectExports.test.tsx` (1 failed, 490 passed); the focused rerun passed
  13/13 for ProjectExports and 61/61 across the related settings, organizations
  and builder suites. CI must be green before squash merge.
