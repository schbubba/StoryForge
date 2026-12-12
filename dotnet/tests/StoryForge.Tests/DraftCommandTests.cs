using System.Text.Json;
using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Story;
using StoryForge.ShortDrama.Tools;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftCommandTests
{
    private const string BriefJson = """{ "title": "The Quiet Part", "premise": "A dispatcher waits." }""";

    [Fact]
    public async Task Project_hierarchy_and_episode_draft_smoke_flow()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-project-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root },
                clock);
            await store.CreateAsync("demo", "Demo");

            var hierarchy = new ProjectHierarchyCommand(store, clock);
            await hierarchy.CreateSeriesAsync(
                "demo", "series-1", "Series One", TextWriter.Null);
            await hierarchy.CreateSeasonAsync(
                "demo", "series-1", "season-1", "Season One", TextWriter.Null);
            await hierarchy.CreateEpisodeAsync(
                "demo", "episode-1", "Episode One", "series-1", "season-1", TextWriter.Null);

            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", "episode-1", forWriting: true);
            Assert.NotNull(workspace.Episode);

            const string episodeText = "A different final prose than the plan.";
            var plan = SampleData.Plan();
            var planning = new FakePlanningService(plan);
            var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
            {
                new EpisodeDraftCompleted(
                    SampleData.Draft(BriefFile.Parse(BriefJson)) with { Text = episodeText }),
            });
            var draftStore = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory },
                clock);
            var repository = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var command = new DraftCommand(
                drafting, planning, new DraftLinter(), draftStore);
            var output = new StringWriter();
            var error = new StringWriter();
            var context = new EpisodeContextAssembler().Assemble(
                BriefFile.Parse(BriefJson),
                workspace.Episode,
                await store.LoadHierarchyAsync("demo"),
                StoryBible.Create(
                    Array.Empty<Character>(),
                    Array.Empty<Location>(),
                    Array.Empty<CanonFact>()));

            var exitCode = await command.ExecuteAsync(
                BriefFile.Parse(BriefJson),
                new InferenceTarget(),
                draftStore,
                workspace.DraftScope(),
                new DraftArtifactRecorder(repository),
                context,
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Equal(1, planning.PlanCallCount);
            Assert.Same(context, planning.LastContext);
            Assert.Same(plan, drafting.LastPlan);
            Assert.Same(context, drafting.LastContext);
            Assert.Equal(1, drafting.DraftCallCount);
            var recordDirectory = Assert.Single(
                Directory.GetDirectories(workspace.DraftsDirectory));
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(recordDirectory, "record.json")));
            var record = document.RootElement;
            Assert.Equal("demo", record.GetProperty("projectId").GetString());
            Assert.Equal("episode-1", record.GetProperty("episodeId").GetString());
            Assert.Equal(
                DraftRecord.EpisodeDraftArtifactType,
                record.GetProperty("artifactType").GetString());
            Assert.Equal(
                "episode-1:episodeDraft",
                record.GetProperty("artifactId").GetString());
            Assert.Equal(1, record.GetProperty("artifactVersion").GetInt32());

            var graph = await repository.LoadAsync();
            Assert.Equal(
                new[]
                {
                    "episode-1:brief@1",
                    "episode-1:outline@1",
                    "episode-1:scene-1@1",
                    "episode-1:scene-2@1",
                    "episode-1:episodeDraft@1",
                },
                graph.Trace(new ArtifactRef("episode-1:episodeDraft", 1))
                    .Select(node => node.Ref.ToString()));

            Assert.Equal(
                plan.Outline,
                await File.ReadAllTextAsync(Path.Combine(recordDirectory, "outline.md")));
            Assert.Equal(
                plan.Scenes[0],
                await File.ReadAllTextAsync(Path.Combine(recordDirectory, "scene-01.md")));
            Assert.Equal(
                plan.Scenes[1],
                await File.ReadAllTextAsync(Path.Combine(recordDirectory, "scene-02.md")));

            Assert.Contains("record=", error.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                workspace.DraftsDirectory,
                error.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Project_draft_runs_character_extraction_without_touching_the_draft()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-project-tools-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            await store.CreateAsync("demo", "Demo");
            await new ProjectHierarchyCommand(store, clock).CreateEpisodeAsync(
                "demo", "episode-1", "Episode One", null, null, TextWriter.Null);
            await store.SaveStoryBibleAsync("demo", StoryBible.Create(new[]
            {
                Character.Create("mara", "Mara", SampleData.Now),
            }));
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", "episode-1", forWriting: true);
            var draftStore = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var repository = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var command = new DraftCommand(
                new FakeDraftingService(new EpisodeDraftEvent[]
                {
                    new EpisodeDraftCompleted(
                        SampleData.Draft(BriefFile.Parse(BriefJson)) with
                        {
                            Text = "Mara waits for the final call.",
                        }),
                }),
                new FakePlanningService(SampleData.Plan()),
                new DraftLinter(),
                draftStore);
            var toolRunner = new ProjectToolRunner(
                new StoryToolCatalog(new IStoryTool[] { new CharacterExtractionTool() }),
                new StoryToolRunner(clock),
                workspace.Project.Directory,
                clock);
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(
                BriefFile.Parse(BriefJson),
                new InferenceTarget(),
                draftStore,
                workspace.DraftScope(),
                new DraftArtifactRecorder(repository),
                context: null,
                new StringWriter(),
                error,
                toolRunner: toolRunner);

            Assert.Equal(0, exitCode);
            var graph = await repository.LoadAsync();
            Assert.True(
                graph.Versions("episode-1:toolResult").Count == 1,
                error.ToString());
            var toolResult = Assert.Single(graph.Versions("episode-1:toolResult"));
            Assert.Contains(
                "episode-1:episodeDraft@1",
                graph.Inputs(toolResult.Ref).Select(edge => edge.Parent.ToString()));
            Assert.Contains("tool=character-extraction status=succeeded", error.ToString());
            Assert.True(Directory.Exists(Path.Combine(
                workspace.Project.Directory, ToolResultStore.DirectoryName)));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Saves_the_record_before_graph_work_fails()
    {
        var (workspace, projectRoot) = await CreateWorkspaceAsync();
        try
        {
            var draftStore = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory },
                new FixedTimeProvider(SampleData.Now));
            var command = new DraftCommand(
                new FakeDraftingService(new EpisodeDraftEvent[]
                {
                    new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
                }),
                new FakePlanningService(),
                new DraftLinter(),
                draftStore);
            var missing = new ArtifactGraphRepository(new ProjectDatabase(
                Path.Combine(projectRoot, "missing")));
            var error = new StringWriter();

            await Assert.ThrowsAsync<InvalidDataException>(() => command.ExecuteAsync(
                BriefFile.Parse(BriefJson),
                new InferenceTarget(),
                draftStore,
                workspace.DraftScope(),
                new DraftArtifactRecorder(missing),
                new StringWriter(),
                error));

            var directory = Assert.Single(
                Directory.GetDirectories(workspace.DraftsDirectory));
            using (var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json"))))
            {
                Assert.False(document.RootElement.TryGetProperty("artifactId", out _));
                Assert.False(document.RootElement.TryGetProperty("artifactVersion", out _));
            }

            Assert.Contains($"record={directory}", error.ToString(), StringComparison.Ordinal);

            var repository = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var retry = new DraftCommand(
                new FakeDraftingService(new EpisodeDraftEvent[]
                {
                    new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
                }),
                new FakePlanningService(),
                new DraftLinter(),
                draftStore);

            Assert.Equal(0, await retry.ExecuteAsync(
                BriefFile.Parse(BriefJson),
                new InferenceTarget(),
                draftStore,
                workspace.DraftScope(),
                new DraftArtifactRecorder(repository),
                new StringWriter(),
                new StringWriter()));

            var graph = await repository.LoadAsync();
            Assert.Single(graph.Versions("episode-1:episodeDraft"));

            var summaries = await draftStore.ReadSummariesAsync();
            Assert.Equal(2, summaries.Count);
            Assert.Null(summaries[0].ArtifactId);
            Assert.Equal("episode-1:episodeDraft", summaries[1].ArtifactId);
            Assert.Equal(1, summaries[1].ArtifactVersion);
        }
        finally
        {
            DeleteRoot(projectRoot);
        }
    }

    [Fact]
    public async Task Writes_streamed_text_saves_a_record_and_reports_lint()
    {
        var briefPath = await WriteBriefAsync(BriefJson);
        var (command, root) = CreateCommand(new FakeDraftingService(new EpisodeDraftEvent[]
        {
            new EpisodeDraftDelta("Hello "),
            new EpisodeDraftDelta("world"),
            new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
        }));
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal($"Hello world{Environment.NewLine}", output.ToString());

            var diagnostics = error.ToString();
            Assert.Contains("record=", diagnostics, StringComparison.Ordinal);
            Assert.Contains(
                "lint: passed words=3 target=none findings=0",
                diagnostics,
                StringComparison.Ordinal);
            Assert.Contains("request=req_9", diagnostics, StringComparison.Ordinal);
            Assert.Contains("provider=mock", diagnostics, StringComparison.Ordinal);
            Assert.Contains("model=mock-7b", diagnostics, StringComparison.Ordinal);
            Assert.Contains("tokens=25", diagnostics, StringComparison.Ordinal);

            var draftDirectory = Assert.Single(Directory.GetDirectories(root));
            Assert.True(File.Exists(Path.Combine(draftDirectory, "draft.md")));
            Assert.True(File.Exists(Path.Combine(draftDirectory, "outline.md")));
            Assert.True(File.Exists(Path.Combine(draftDirectory, "scene-01.md")));
            Assert.True(File.Exists(Path.Combine(draftDirectory, "scene-02.md")));
            Assert.True(File.Exists(Path.Combine(draftDirectory, "record.json")));
            Assert.True(File.Exists(Path.Combine(draftDirectory, "plan-stage.json")));
            using var recordDocument = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(draftDirectory, "record.json")));
            using var planDocument = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(draftDirectory, "plan-stage.json")));
            Assert.Equal("Plan", planDocument.RootElement.GetProperty("stage").GetString());
            Assert.Equal(
                EpisodePromptBuilder.PlanVersion,
                planDocument.RootElement.GetProperty("promptVersion").GetString());
            Assert.Equal(
                64,
                planDocument.RootElement.GetProperty("promptHash").GetString()!.Length);
            Assert.False(recordDocument.RootElement.TryGetProperty("stages", out _));
            Assert.Contains(
                "outline.md",
                recordDocument.RootElement
                    .GetProperty("files")
                    .EnumerateArray()
                    .Select(file => file.GetProperty("fileName").GetString()));
            Assert.Contains(
                "scene-02.md",
                recordDocument.RootElement
                    .GetProperty("files")
                    .EnumerateArray()
                    .Select(file => file.GetProperty("fileName").GetString()));
            Assert.Contains(
                draftDirectory,
                diagnostics,
                StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Writes_project_and_episode_scope_into_the_saved_record()
    {
        var briefPath = await WriteBriefAsync(BriefJson);
        var (workspace, projectRoot) = await CreateWorkspaceAsync();
        try
        {
            var store = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory },
                new FixedTimeProvider(SampleData.Now));
            var command = new DraftCommand(
                new FakeDraftingService(new EpisodeDraftEvent[]
                {
                    new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
                }),
                new FakePlanningService(),
                new DraftLinter(),
                store);
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(
                await BriefFile.ReadAsync(briefPath),
                new InferenceTarget(),
                store,
                workspace.DraftScope(),
                output,
                error);

            Assert.Equal(0, exitCode);
            var directory = Assert.Single(Directory.GetDirectories(workspace.DraftsDirectory));
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            var record = document.RootElement;
            Assert.Equal(DraftRecord.CurrentSchemaVersion, record.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("demo", record.GetProperty("projectId").GetString());
            Assert.Equal("episode-1", record.GetProperty("episodeId").GetString());
            Assert.Equal(
                DraftRecord.EpisodeDraftArtifactType,
                record.GetProperty("artifactType").GetString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(projectRoot);
        }
    }

    [Fact]
    public async Task Passes_provider_and_model_selection_to_the_drafting_service()
    {
        var briefPath = await WriteBriefAsync(BriefJson);
        var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
        {
            new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
        });
        var (command, root) = CreateCommand(drafting);
        try
        {
            var target = new InferenceTarget("colibri", "inkling-2-mini-colibri");

            var exitCode = await command.ExecuteAsync(
                briefPath, target, new StringWriter(), new StringWriter());

            Assert.Equal(0, exitCode);
            Assert.Equal("colibri", drafting.LastTarget!.ProviderId);
            Assert.Equal("inkling-2-mini-colibri", drafting.LastTarget.ModelId);
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Saves_a_record_even_when_lint_fails()
    {
        var briefPath = await WriteBriefAsync(
            """{ "title": "The Quiet Part", "premise": "A dispatcher waits.", "cast": [ { "name": "Sam Okafor" } ] }""");
        var (command, root) = CreateCommand(new FakeDraftingService(new EpisodeDraftEvent[]
        {
            new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
        }));
        try
        {
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, new StringWriter(), error);

            Assert.Equal(0, exitCode);
            Assert.Contains("lint: failed", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("cast_missing", error.ToString(), StringComparison.Ordinal);
            Assert.Single(Directory.GetDirectories(root));
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Fails_when_the_stream_never_reports_a_completed_draft()
    {
        var briefPath = await WriteBriefAsync(BriefJson);
        var (command, root) = CreateCommand(new FakeDraftingService(new EpisodeDraftEvent[]
        {
            new EpisodeDraftDelta("Half a scene"),
        }));
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(1, exitCode);
            Assert.Contains("stage=draft", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("completed draft", error.ToString(), StringComparison.Ordinal);

            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.True(File.Exists(Path.Combine(directory, "outline.md")));
            Assert.True(File.Exists(Path.Combine(directory, "plan-stage.json")));
            Assert.False(File.Exists(Path.Combine(directory, "record.json")));
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Leaves_the_plan_stage_when_the_draft_stage_fails()
    {
        var briefPath = await WriteBriefAsync(BriefJson);
        var drafting = new FakeDraftingService(
            Array.Empty<EpisodeDraftEvent>(),
            draftFailure: new HttpRequestException("draft failed"));
        var (command, root) = CreateCommand(drafting);
        try
        {
            var error = new StringWriter();

            await Assert.ThrowsAsync<HttpRequestException>(() =>
                command.ExecuteAsync(briefPath, new StringWriter(), error));

            Assert.Contains("stage=draft failed", error.ToString(), StringComparison.Ordinal);
            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.True(File.Exists(Path.Combine(directory, "outline.md")));
            Assert.True(File.Exists(Path.Combine(directory, "scene-01.md")));
            Assert.True(File.Exists(Path.Combine(directory, "plan-stage.json")));
            Assert.False(File.Exists(Path.Combine(directory, "record.json")));
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_unusable_brief_before_drafting()
    {
        var briefPath = await WriteBriefAsync("""{ "title": "No premise" }""");
        var drafting = new FakeDraftingService(Array.Empty<EpisodeDraftEvent>());
        var (command, root) = CreateCommand(drafting);
        try
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => command.ExecuteAsync(briefPath, new StringWriter(), new StringWriter()));
            Assert.Null(drafting.LastBrief);
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Fails_before_drafting_when_planning_fails()
    {
        var briefPath = await WriteBriefAsync(BriefJson);
        var failure = new InvalidDataException("the plan was unusable");
        var planning = new FakePlanningService(failure: failure);
        var drafting = new FakeDraftingService(Array.Empty<EpisodeDraftEvent>());
        var (command, root) = CreateCommand(drafting, planning);
        try
        {
            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ExecuteAsync(briefPath, new StringWriter(), new StringWriter()));

            Assert.Same(failure, exception);
            Assert.Equal(1, planning.PlanCallCount);
            Assert.Equal(0, drafting.DraftCallCount);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Repairs_once_when_only_typed_constraints_fail()
    {
        const string json = """
            { "title": "Salt", "premise": "A cook waits.", "bannedTerms": ["ghost"], "requiredMentions": ["sea salt"] }
            """;
        var briefPath = await WriteBriefAsync(json);
        var brief = BriefFile.Parse(json);
        var initial = SampleData.Draft(brief) with
        {
            Text = "A ghost waits.",
            RequestId = "req_initial",
        };
        var repair = SampleData.Draft(brief) with
        {
            Text = "The sea salt waits.",
            RequestId = "req_repair",
        };
        var drafting = new FakeDraftingService(
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(initial) },
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(repair) });
        var (command, root) = CreateCommand(drafting);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal($"The sea salt waits.{Environment.NewLine}", output.ToString());
            Assert.Equal(1, drafting.DraftCallCount);
            Assert.Equal(1, drafting.RepairCallCount);
            Assert.Same(initial, drafting.LastRepairPreviousDraft);
            Assert.Collection(
                drafting.LastRepairFindings,
                finding => Assert.StartsWith("banned_term:", finding, StringComparison.Ordinal),
                finding => Assert.StartsWith("required_mention:", finding, StringComparison.Ordinal));
            Assert.Contains("repair: attempting 2 finding(s) once", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("repair: completed request=req_repair lint=passed", error.ToString(), StringComparison.Ordinal);

            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(
                "The sea salt waits.",
                await File.ReadAllTextAsync(Path.Combine(directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            var record = document.RootElement;
            Assert.Equal(EpisodePromptBuilder.RepairVersion, record.GetProperty("promptVersion").GetString());
            Assert.True(record.GetProperty("lint").GetProperty("passed").GetBoolean());

            var attempts = record.GetProperty("attempts").EnumerateArray().ToArray();
            Assert.Equal(2, attempts.Length);
            Assert.Equal("initial", attempts[0].GetProperty("kind").GetString());
            Assert.Equal("req_initial", attempts[0].GetProperty("requestId").GetString());
            Assert.Equal(EpisodePromptBuilder.Version, attempts[0].GetProperty("promptVersion").GetString());
            Assert.False(attempts[0].GetProperty("lint").GetProperty("passed").GetBoolean());
            Assert.Equal(2, attempts[0].GetProperty("lint").GetProperty("findings").GetArrayLength());
            Assert.Equal("repair", attempts[1].GetProperty("kind").GetString());
            Assert.Equal("req_repair", attempts[1].GetProperty("requestId").GetString());
            Assert.Equal(
                EpisodePromptBuilder.RepairVersion,
                attempts[1].GetProperty("promptVersion").GetString());
            Assert.True(attempts[1].GetProperty("lint").GetProperty("passed").GetBoolean());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Expands_a_draft_that_fails_only_on_length()
    {
        const string json = """
            { "title": "Short", "premise": "A cook waits.", "targetWords": 100 }
            """;
        var briefPath = await WriteBriefAsync(json);
        var brief = BriefFile.Parse(json);
        var initial = SampleData.Draft(brief) with
        {
            Text = "A cook waits.",
            RequestId = "req_initial",
        };
        var expandedText = string.Join(' ', Enumerable.Repeat("The kitchen waits.", 30));
        var expanded = SampleData.Draft(brief) with
        {
            Text = expandedText,
            RequestId = "req_expand",
        };
        var drafting = new FakeDraftingService(
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(initial) },
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(expanded) });
        var (command, root) = CreateCommand(drafting);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal($"{expandedText}{Environment.NewLine}", output.ToString());
            Assert.Equal(1, drafting.RepairCallCount);
            Assert.Contains("length: draft is 3 words; expanding toward 100", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("length: expanded to 90 words lint=passed", error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("length_too_short", error.ToString(), StringComparison.Ordinal);

            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(
                expandedText,
                await File.ReadAllTextAsync(Path.Combine(directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            var record = document.RootElement;
            Assert.Equal(EpisodePromptBuilder.RepairVersion, record.GetProperty("promptVersion").GetString());
            Assert.True(record.GetProperty("lint").GetProperty("passed").GetBoolean());

            var attempts = record.GetProperty("attempts").EnumerateArray().ToArray();
            Assert.Equal(2, attempts.Length);
            Assert.Equal("initial", attempts[0].GetProperty("kind").GetString());
            Assert.Equal("expand", attempts[1].GetProperty("kind").GetString());
            Assert.Equal("req_expand", attempts[1].GetProperty("requestId").GetString());
            Assert.Equal(
                EpisodePromptBuilder.RepairVersion,
                attempts[1].GetProperty("promptVersion").GetString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Repairs_mixed_length_and_typed_findings_with_all_findings()
    {
        const string json = """
            { "title": "Mixed", "premise": "A cook waits.", "targetWords": 100, "bannedTerms": ["ghost"] }
            """;
        var briefPath = await WriteBriefAsync(json);
        var brief = BriefFile.Parse(json);
        var initial = SampleData.Draft(brief) with
        {
            Text = "A ghost waits.",
            RequestId = "req_initial",
        };
        var repairedText = string.Join(' ', Enumerable.Repeat("The kitchen waits.", 30));
        var repair = SampleData.Draft(brief) with
        {
            Text = repairedText,
            RequestId = "req_repair",
        };
        var drafting = new FakeDraftingService(
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(initial) },
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(repair) });
        var (command, root) = CreateCommand(drafting);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal($"{repairedText}{Environment.NewLine}", output.ToString());
            Assert.Equal(1, drafting.DraftCallCount);
            Assert.Equal(1, drafting.RepairCallCount);
            Assert.Same(initial, drafting.LastRepairPreviousDraft);
            Assert.Collection(
                drafting.LastRepairFindings,
                finding => Assert.StartsWith("length_too_short:", finding, StringComparison.Ordinal),
                finding => Assert.StartsWith("banned_term:", finding, StringComparison.Ordinal));
            Assert.Contains("repair: attempting 2 finding(s) once", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("repair: completed request=req_repair lint=passed", error.ToString(), StringComparison.Ordinal);

            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(
                repairedText,
                await File.ReadAllTextAsync(Path.Combine(directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            var record = document.RootElement;
            Assert.Equal(EpisodePromptBuilder.RepairVersion, record.GetProperty("promptVersion").GetString());
            Assert.True(record.GetProperty("lint").GetProperty("passed").GetBoolean());

            var attempts = record.GetProperty("attempts").EnumerateArray().ToArray();
            Assert.Equal(2, attempts.Length);
            Assert.Equal("initial", attempts[0].GetProperty("kind").GetString());
            Assert.Equal("repair", attempts[1].GetProperty("kind").GetString());
            Assert.Equal("req_repair", attempts[1].GetProperty("requestId").GetString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Expands_after_a_repair_that_fixes_typed_errors_but_stays_short()
    {
        const string json = """
            { "title": "Mixed", "premise": "A cook waits.", "targetWords": 100, "bannedTerms": ["ghost"] }
            """;
        var briefPath = await WriteBriefAsync(json);
        var brief = BriefFile.Parse(json);
        var initial = SampleData.Draft(brief) with
        {
            Text = "A ghost waits.",
            RequestId = "req_initial",
        };
        var repairedShort = SampleData.Draft(brief) with
        {
            Text = "The kitchen waits.",
            RequestId = "req_repair",
        };
        var expandedText = string.Join(' ', Enumerable.Repeat("The kitchen waits.", 30));
        var expanded = SampleData.Draft(brief) with
        {
            Text = expandedText,
            RequestId = "req_expand",
        };
        var drafting = new FakeDraftingService(
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(initial) },
            repairEventSets: new[]
            {
                new EpisodeDraftEvent[] { new EpisodeDraftCompleted(repairedShort) },
                new EpisodeDraftEvent[] { new EpisodeDraftCompleted(expanded) },
            });
        var (command, root) = CreateCommand(drafting);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal($"{expandedText}{Environment.NewLine}", output.ToString());
            Assert.Equal(2, drafting.RepairCallCount);
            Assert.Contains(
                "length: repair is still short; expanding the repaired draft",
                error.ToString(),
                StringComparison.Ordinal);
            Assert.Contains(
                "length: expanded to 90 words lint=passed",
                error.ToString(),
                StringComparison.Ordinal);
            Assert.Collection(
                drafting.LastRepairFindings,
                finding => Assert.StartsWith("length_too_short:", finding, StringComparison.Ordinal));

            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(
                expandedText,
                await File.ReadAllTextAsync(Path.Combine(directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            var record = document.RootElement;
            Assert.True(record.GetProperty("lint").GetProperty("passed").GetBoolean());

            var attempts = record.GetProperty("attempts").EnumerateArray().ToArray();
            Assert.Equal(3, attempts.Length);
            Assert.Equal("initial", attempts[0].GetProperty("kind").GetString());
            Assert.Equal("repair", attempts[1].GetProperty("kind").GetString());
            Assert.Equal("expand", attempts[2].GetProperty("kind").GetString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_longer_truncated_expansion_and_tries_again()
    {
        const string json = """
            { "title": "Short", "premise": "A cook waits.", "targetWords": 100 }
            """;
        var briefPath = await WriteBriefAsync(json);
        var brief = BriefFile.Parse(json);
        var initial = SampleData.Draft(brief) with
        {
            Text = "A cook waits.",
            RequestId = "req_initial",
        };
        var truncatedText = string.Join(' ', Enumerable.Repeat("The kitchen waits.", 30));
        var truncated = SampleData.Draft(brief) with
        {
            Text = truncatedText,
            RequestId = "req_truncated",
            FinishReason = FinishReason.Length,
        };
        var passingText = string.Join(' ', Enumerable.Repeat("The kitchen stays quiet.", 30));
        var passing = SampleData.Draft(brief) with
        {
            Text = passingText,
            RequestId = "req_passing",
            FinishReason = FinishReason.Stop,
        };
        var drafting = new FakeDraftingService(
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(initial) },
            repairEventSets: new[]
            {
                new EpisodeDraftEvent[] { new EpisodeDraftCompleted(truncated) },
                new EpisodeDraftEvent[] { new EpisodeDraftCompleted(passing) },
            });
        var (command, root) = CreateCommand(drafting);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal($"{passingText}{Environment.NewLine}", output.ToString());
            Assert.Equal(2, drafting.RepairCallCount);
            Assert.Contains(
                "length: expanded to 90 words lint=failed",
                error.ToString(),
                StringComparison.Ordinal);
            Assert.True(
                error.ToString().Contains(
                    "length: expanded to 120 words lint=passed",
                    StringComparison.Ordinal),
                error.ToString());

            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(
                passingText,
                await File.ReadAllTextAsync(Path.Combine(directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            var record = document.RootElement;
            Assert.True(record.GetProperty("lint").GetProperty("passed").GetBoolean());

            var attempts = record.GetProperty("attempts").EnumerateArray().ToArray();
            Assert.Equal(3, attempts.Length);
            Assert.Equal("initial", attempts[0].GetProperty("kind").GetString());
            Assert.Equal("expand", attempts[1].GetProperty("kind").GetString());
            Assert.Equal("expand", attempts[2].GetProperty("kind").GetString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Caps_repair_at_one_attempt_when_the_repair_also_fails()
    {
        const string json = """
            { "title": "Still Ghostly", "premise": "A cook waits.", "bannedTerms": ["ghost"] }
            """;
        var briefPath = await WriteBriefAsync(json);
        var brief = BriefFile.Parse(json);
        var initial = SampleData.Draft(brief) with
        {
            Text = "A ghost waits.",
            RequestId = "req_initial",
        };
        var repair = SampleData.Draft(brief) with
        {
            Text = "A ghost returns.",
            RequestId = "req_repair",
        };
        var drafting = new FakeDraftingService(
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(initial) },
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(repair) });
        var (command, root) = CreateCommand(drafting);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal(1, drafting.RepairCallCount);
            Assert.Equal($"A ghost returns.{Environment.NewLine}", output.ToString());
            Assert.Contains("repair: completed request=req_repair lint=failed", error.ToString(), StringComparison.Ordinal);

            var directory = Assert.Single(Directory.GetDirectories(root));
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            Assert.Equal(2, document.RootElement.GetProperty("attempts").GetArrayLength());
            Assert.False(document.RootElement.GetProperty("lint").GetProperty("passed").GetBoolean());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Records_a_failed_repair_and_keeps_the_initial_draft()
    {
        const string json = """
            { "title": "Salt", "premise": "A cook waits.", "bannedTerms": ["ghost"] }
            """;
        var briefPath = await WriteBriefAsync(json);
        var brief = BriefFile.Parse(json);
        var initial = SampleData.Draft(brief) with
        {
            Text = "A ghost waits.",
            RequestId = "req_initial",
        };
        var failure = new HttpRequestException("connection reset");
        var drafting = new FakeDraftingService(
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(initial) },
            repairFailure: failure);
        var (command, root) = CreateCommand(drafting);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal(1, drafting.RepairCallCount);
            Assert.Equal($"A ghost waits.{Environment.NewLine}", output.ToString());
            Assert.Contains(
                "repair: failed (transport: connection reset); keeping the initial draft",
                error.ToString(),
                StringComparison.Ordinal);
            Assert.Contains("banned_term", error.ToString(), StringComparison.Ordinal);

            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(
                "A ghost waits.",
                await File.ReadAllTextAsync(Path.Combine(directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            var record = document.RootElement;
            Assert.Equal(EpisodePromptBuilder.Version, record.GetProperty("promptVersion").GetString());
            Assert.Equal("req_initial", record.GetProperty("draft").GetProperty("requestId").GetString());
            Assert.False(record.GetProperty("lint").GetProperty("passed").GetBoolean());
            Assert.Contains(
                "banned_term",
                record.GetProperty("lint").GetProperty("findings").EnumerateArray()
                    .Select(finding => finding.GetProperty("code").GetString()),
                StringComparer.Ordinal);

            var attempts = record.GetProperty("attempts").EnumerateArray().ToArray();
            Assert.Equal(2, attempts.Length);
            Assert.Equal("initial", attempts[0].GetProperty("kind").GetString());
            Assert.Equal("req_initial", attempts[0].GetProperty("requestId").GetString());
            Assert.False(attempts[0].GetProperty("lint").GetProperty("passed").GetBoolean());

            Assert.Equal("repair", attempts[1].GetProperty("kind").GetString());
            Assert.Equal(
                EpisodePromptBuilder.RepairVersion,
                attempts[1].GetProperty("promptVersion").GetString());
            Assert.False(attempts[1].TryGetProperty("requestId", out _));
            Assert.False(attempts[1].TryGetProperty("lint", out _));
            Assert.Equal(
                "transport",
                attempts[1].GetProperty("failure").GetProperty("code").GetString());
            Assert.Equal(
                "HttpRequestException",
                attempts[1].GetProperty("failure").GetProperty("type").GetString());
            Assert.Equal(
                "connection reset",
                attempts[1].GetProperty("failure").GetProperty("message").GetString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Preserves_the_initial_draft_when_a_repair_throws_an_IOException()
    {
        const string json = """
            { "title": "Salt", "premise": "A cook waits.", "bannedTerms": ["ghost"] }
            """;
        var briefPath = await WriteBriefAsync(json);
        var brief = BriefFile.Parse(json);
        var initial = SampleData.Draft(brief) with
        {
            Text = "A ghost waits.",
            RequestId = "req_initial",
        };
        var drafting = new FakeDraftingService(
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(initial) },
            repairFailure: new IOException("connection reset by peer"));
        var (command, root) = CreateCommand(drafting);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal(1, drafting.RepairCallCount);
            Assert.Equal($"A ghost waits.{Environment.NewLine}", output.ToString());
            Assert.Contains(
                "repair: failed (transport: connection reset by peer); keeping the initial draft",
                error.ToString(),
                StringComparison.Ordinal);

            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(
                "A ghost waits.",
                await File.ReadAllTextAsync(Path.Combine(directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            var record = document.RootElement;
            Assert.Equal(EpisodePromptBuilder.Version, record.GetProperty("promptVersion").GetString());
            Assert.Equal("req_initial", record.GetProperty("draft").GetProperty("requestId").GetString());
            Assert.False(record.GetProperty("lint").GetProperty("passed").GetBoolean());

            var attempts = record.GetProperty("attempts").EnumerateArray().ToArray();
            Assert.Equal(2, attempts.Length);
            Assert.Equal("repair", attempts[1].GetProperty("kind").GetString());
            Assert.Equal(
                "transport",
                attempts[1].GetProperty("failure").GetProperty("code").GetString());
            Assert.Equal(
                "IOException",
                attempts[1].GetProperty("failure").GetProperty("type").GetString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Preserves_the_initial_draft_when_the_repair_stream_ends_without_a_draft()
    {
        const string json = """
            { "title": "Salt", "premise": "A cook waits.", "bannedTerms": ["ghost"] }
            """;
        var briefPath = await WriteBriefAsync(json);
        var brief = BriefFile.Parse(json);
        var initial = SampleData.Draft(brief) with
        {
            Text = "A ghost waits.",
            RequestId = "req_initial",
        };
        var drafting = new FakeDraftingService(
            new EpisodeDraftEvent[] { new EpisodeDraftCompleted(initial) },
            new EpisodeDraftEvent[] { new EpisodeDraftDelta("Half a scene") });
        var (command, root) = CreateCommand(drafting);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal($"A ghost waits.{Environment.NewLine}", output.ToString());
            Assert.Contains("repair: failed (incomplete_stream:", error.ToString(), StringComparison.Ordinal);

            var directory = Assert.Single(Directory.GetDirectories(root));
            Assert.Equal(
                "A ghost waits.",
                await File.ReadAllTextAsync(Path.Combine(directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(Path.Combine(directory, "record.json")));
            var record = document.RootElement;
            Assert.Equal(EpisodePromptBuilder.Version, record.GetProperty("promptVersion").GetString());

            var attempts = record.GetProperty("attempts").EnumerateArray().ToArray();
            Assert.Equal(2, attempts.Length);
            Assert.Equal(
                "incomplete_stream",
                attempts[1].GetProperty("failure").GetProperty("code").GetString());
            Assert.Equal(
                "IncompleteStream",
                attempts[1].GetProperty("failure").GetProperty("type").GetString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    private static async Task<(ProjectWorkspace Workspace, string Root)> CreateWorkspaceAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-project-{Guid.NewGuid():N}");
        var clock = new FixedTimeProvider(SampleData.Now);
        var store = new SqliteProjectStore(new ProjectStoreOptions { Directory = root }, clock);
        await store.CreateAsync("demo", "Demo");

        var hierarchy = new ProjectHierarchyCommand(store, clock);
        await hierarchy.CreateSeriesAsync("demo", "series-1", "Series One", TextWriter.Null);
        await hierarchy.CreateSeasonAsync(
            "demo", "series-1", "season-1", "Season One", TextWriter.Null);
        await hierarchy.CreateEpisodeAsync(
            "demo", "episode-1", "Episode One", "series-1", "season-1", TextWriter.Null);

        var workspace = await new ProjectWorkspaceResolver(store)
            .ResolveAsync("demo", "episode-1", forWriting: true);
        return (workspace, root);
    }

    private static (DraftCommand Command, string Root) CreateCommand(
        FakeDraftingService drafting,
        FakePlanningService? planning = null)
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-drafts-{Guid.NewGuid():N}");
        var store = new DraftStore(
            new DraftStoreOptions { Directory = root },
            new FixedTimeProvider(SampleData.Now));

        return (new DraftCommand(
            drafting, planning ?? new FakePlanningService(), new DraftLinter(), store), root);
    }

    private static async Task<string> WriteBriefAsync(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, json);
        return path;
    }

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
