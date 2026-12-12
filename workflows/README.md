# Workflow packages

A workflow package is one directory with a `workflow.yaml` manifest and its
model files. Packages are portable: all references use paths relative to the
package root.

`StoryForge.Conductor.Workflows.WorkflowPackageLoader.Discover` treats each immediate
child directory of a configured directory as a package. It also accepts the
configured directory itself when it has a manifest.

The package format, supported step types, validation rules and the C# to Python
boundary are documented in
[`docs/design/declarative-workflows.md`](../docs/design/declarative-workflows.md).

`example-story` is the minimal reference package. `short-drama-episode`
expresses one existing short-drama production sequence with general platform
step types and package-local data models. It is an example, not a migration of
the complete short-drama implementation.
