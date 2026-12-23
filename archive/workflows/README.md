# Archived workflow packages

These packages are archived as a result of issue #989. They are not part of the
default distribution and are not discovered from `workflows/` in a new install.

- [`short-drama-episode`](short-drama-episode/README.md) (`short-drama-episode@1.0.0`)
- [`short-drama-production`](short-drama-production/README.md) (`short-drama-production@1.0.0`)

The package identities, versions, models, steps and files are preserved. The
default package scripts copy only `workflows/`, so they exclude this directory.

To validate or load an archived package from the source tree, point the host or
CLI at this directory, for example:

```bash
dotnet run --project dotnet/src/StoryForge.App -- workflow validate --workflows archive/workflows
```

An operator can also copy an archived package directory into an installation
`workflows/` directory or an organization-owned package directory. Existing
installations keep previously installed copies during upgrade because the
installer preserves directories from the previous version's `workflows/`.

The story packages are outside core 1.0 scope. They need image, speech, music
and effect engines for a full media run, and that run is not verified. Automated
tests use fake media engines, which do not produce real generative video or
effects. See [the story-production scope decision](../../docs/design/story-production-scope.md)
and the package READMEs for details. For package layout, schema rules and
acceptance checks, see the [workflow authoring guide](../../docs/workflow-authoring.md).
