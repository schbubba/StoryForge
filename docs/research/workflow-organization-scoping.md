# Define organization scoping for published workflows and drafts

Status: decided design spike; implementation complete in #830-#835. Archived
from GitHub issue [#816](https://github.com/schbubba/StoryForge/issues/816) on
2026-12-20. Related design:
[workflow organization scoping](../design/workflow-organization-scoping.md) and
[MCP server](../design/mcp-server.md).

## Objective

Decide whether published workflow packages and workflow-builder drafts should
remain installation-global or have organization ownership and visibility.
At the time of the spike, the workflow catalog was shared by all organizations:
any principal with `workflow.read` could list all valid published packages, and
drafts under the data directory were not organization-scoped.

MCP discovery must expose exactly what the host allows. This item resolves the
underlying visibility rule; the MCP gateway must not add its own filtering.

This is part of the MCP server backlog from #811. The design is recorded in
[MCP server](../design/mcp-server.md).

## Scope

- Document today's workflow and draft visibility against the RBAC and
  organization model.
- Compare options: global catalog, organization-owned packages, and
  published-only visibility with org-scoped drafts.
- Define the effects on workflow discovery, the workflow builder,
  export/publish, run snapshots, existing packages and migration.
- Define how MCP workflow listing and resources should reflect the chosen rule.
- Record the recommendation and follow-up implementation issues; do not
  implement the change in this item.

## Out of scope

- No MCP implementation.
- No workflow package or RBAC change in this item.

## Outcome

[Workflow organization scoping](../design/workflow-organization-scoping.md)
decides the rule. Installation packages stay shared. Workflow-builder packages
and drafts belong to one organization and are visible only when that
organization is active. The host catalog is authoritative; MCP adds no filter.
The spike opened no issues itself. The follow-ups were later opened as
#830-#835, implemented the design and are closed.

## Acceptance criteria

- [x] A design decision is recorded in `docs/design/` and linked from the MCP
  design.
- [x] The impact on custom workflow discovery and organization isolation is
  explicit.
- [x] Any implementation work is split into separate issues in the design.
