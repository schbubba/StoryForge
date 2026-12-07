# Project instructions

## Always review code before it lands

Every change gets a code review. This is a standing rule, not a per-task choice.

- Run an independent review of the diff (`freebuff-auditor`) before committing,
  pushing or merging, and quote what it verified. If the agent is unavailable,
  say the review did not run; do not substitute reading your own diff for it.
- No exceptions for "small", "mechanical" or "behaviour-preserving" changes -
  those are exactly where slips hide.
- Review the change end to end, including the far side of a boundary: C# that
  emits a timeline must be checked against what `src/inference/media` accepts,
  not just against the C# tests.
- Fix what the review finds, or state plainly what was left and why.

Changes land the way the repo already documents (README "Contributing",
`docs/inference-service.md` § Branch and pull request workflow): branch from an
up-to-date `main`, open a pull request, wait for `Python tests`, `OpenAPI drift`
and `C# client`, then squash merge, which is how every recent change has landed.
This review rule is a working rule for the agent, not a GitHub gate: the ruleset
requires no approving review.
