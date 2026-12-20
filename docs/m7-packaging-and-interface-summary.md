# M7: Packaging and Interface — Capability and Coverage Summary

**Status:** Historical snapshot. M7 completed on 2026-12-07 with all four
milestone issues closed. The implementation merged through pull request #129
after the required CI checks passed. The old `export episode` and
`export season` commands, `export-settings.json` profiles and embedded review
UI were later removed. Current export is `POST /api/projects/{projectId}/exports`,
which renders one Markdown file, and the current client is the React UI in `ui/`.

## What M7 delivered

M7 turned approved story work into a package a reader can receive and a reviewer can
inspect:

- **Approved exports (#62).** At M7, `export episode` and `export season` rendered
  deterministic Markdown or Fountain from approved artifact versions. Unapproved
  or missing versions were refused instead of exported silently, and artifact
  metadata recorded the export. Both commands were later removed; the current
  host exposes one project export route that renders Markdown.
- **Credits (#63).** Project-level credits, including optional rolling credits, are
  stored apart from technical provenance and inserted through export profiles.
- **Export profiles (#65).** Named profiles in `export-settings.json` hold platform,
  format, credit and insertion-marker settings. Profiles are validated before an
  export starts.
- **Local review UI (#64).** `web` starts a loopback-only ASP.NET Core Kestrel server
  with embedded HTML, CSS and JavaScript. It browses projects, episodes, artifacts,
  versions and deterministic diffs, shows QA evidence, and records approve/reject
  decisions without calling a model. No external CDN is used.

## Verification

- StoryForge tests at merge: 962 passed, including export, credit, profile and web
  endpoint coverage.
- Client, contract and stub-server tests: 40 passed.
- The required `Python tests`, `OpenAPI drift` and `C# client` checks passed.
- The review UI endpoints were exercised over a real loopback Kestrel server; the page
  itself was not visually inspected in a browser in this environment.

## Limitations

- Exports are deterministic text packages, not EPUB/PDF layout engines.
- At M7, the review UI was a local single-user tool with no authentication; it
  bound loopback only. The current React UI is served by the host and supports
  Network mode, accounts, organizations and scoped permissions.
- At M7, export settings lived in project-local `export-settings.json`; that file
  and named export profiles were later removed.
