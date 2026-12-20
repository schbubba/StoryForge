# Define organization scoping for published workflows and drafts

Status: open design spike; priority later. Archived from GitHub issue
[#816](https://github.com/schbubba/StoryForge/issues/816) on 2026-12-20.
Related design: [MCP server](../design/mcp-server.md).

## Objective

Decide whether published workflow packages and workflow-builder drafts should
remain installation-global or have organization ownership and visibility.
Today the workflow catalog is shared by all organizations: any principal with
`workflow.read` can list all valid published packages, and drafts under the
data directory are not organization-scoped.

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

## Acceptance criteria

- [ ] A design decision is recorded in `docs/design/` and linked from the MCP
  design.
- [ ] The impact on custom workflow discovery and organization isolation is
  explicit.
- [ ] Any implementation work is split into separate issues.
