# Short-drama episode package

This package expresses one existing short-drama production sequence as a
declarative workflow. It is an example domain package, not part of the platform
contract.

The steps are:

1. `outline` uses `plan.generate@1.0.0` to plan the episode from the brief and
   the story context.
2. `draft` uses `text.generate@1.0.0` to write the episode from the same brief
   and the outline.
3. `review` uses `text.review@1.0.0` to review the draft.

The package carries all short-drama data models. `StoryForge.Core` and the
conductor contain no episode, scene or character concepts. The workflow
`metadata` records the domain and purpose; it does not change execution.

This is not a migration of the entire short-drama implementation. It shows that
the existing production sequence can use general platform capabilities. The
current C# commands and their tests are unchanged.

All references are relative to this directory. Copy or move the directory and
the package still loads. The package contains only YAML and documentation.

The package format and validation rules are documented in
[`docs/design/declarative-workflows.md`](../../docs/design/declarative-workflows.md).
