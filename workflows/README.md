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
expresses the text sequence: outline, draft and review. `short-drama-production`
adds two approval gates, a shot list, stills, voice, music, effects, a timeline
and one rendered MP4. It needs an image, speech, music and effect engine, and
ffmpeg for the render. `freelancer-onboarding-kit` drafts a set of client
documents, validates their word ranges, invites a change request at one
approval and bundles the result. All packages use general platform step types
and package-local data models; the old C# project and its commands are removed.
