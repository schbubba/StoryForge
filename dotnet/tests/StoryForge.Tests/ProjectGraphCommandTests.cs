using System.Text.Json;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ProjectGraphCommandTests
{
    [Fact]
    public async Task Backfills_a_legacy_project_record_and_is_idempotent()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "legacy-v7",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(0, code);
            Assert.Contains("backfilled: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                "backfill legacy-v7 artifact=episode-1:episodeDraft@1",
                output.ToString(),
                StringComparison.Ordinal);
            var graph = await Repository(projectPath).LoadAsync();
            var node = Assert.Single(graph.Nodes);
            Assert.Equal("legacy-v7", node.RecordId);
            Assert.Equal("episode-1", node.EpisodeId);
            Assert.Equal("episodeDraft", node.ArtifactType);
            Assert.Equal("episode-1:episodeDraft", node.Ref.ArtifactId);
            Assert.Equal(1, node.Ref.Version);
            Assert.Equal(ArtifactContentHash.OfText("A legacy draft."), node.ContentHash);
            var identity = await ReadIdentityAsync(projectPath, "legacy-v7");
            Assert.Equal("episode-1:episodeDraft", identity.ArtifactId);
            Assert.Equal(1, identity.ArtifactVersion);

            var secondOutput = new StringWriter();
            var secondCode = await command.BackfillAsync("demo", dryRun: false, secondOutput);

            Assert.Equal(0, secondCode);
            Assert.Contains("already-linked: 1", secondOutput.ToString(), StringComparison.Ordinal);
            Assert.Single((await Repository(projectPath).LoadAsync()).Nodes);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reconciles_a_graph_node_written_before_its_record_attach()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "crash-window",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false);
            var repository = Repository(projectPath);
            var graph = new ArtifactGraph("demo");
            graph.AddNode(ArtifactNode.Create(
                "demo",
                new ArtifactRef("episode-1:episodeDraft", 1),
                "episodeDraft",
                ArtifactStatus.Draft,
                SampleData.Now,
                episodeId: "episode-1",
                recordId: "crash-window",
                contentHash: ArtifactContentHash.OfText("A legacy draft.")));
            await repository.SaveAsync(graph);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(0, code);
            Assert.Contains("reconciled: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                "reconcile crash-window artifact=episode-1:episodeDraft@1",
                output.ToString(),
                StringComparison.Ordinal);
            var identity = await ReadIdentityAsync(projectPath, "crash-window");
            Assert.Equal("episode-1:episodeDraft", identity.ArtifactId);
            Assert.Equal(1, identity.ArtifactVersion);
            Assert.Single((await repository.LoadAsync()).Nodes);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Backfills_versions_in_creation_order_with_input_edges()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "older",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false,
                createdAt: SampleData.Now.AddMinutes(-1));
            await WriteRecordAsync(
                projectPath,
                "newer",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(0, code);
            Assert.Contains("backfilled: 2", output.ToString(), StringComparison.Ordinal);
            var graph = await Repository(projectPath).LoadAsync();
            Assert.Equal(2, graph.Nodes.Count);
            var newer = Assert.Single(graph.Nodes, node => node.RecordId == "newer");
            Assert.Equal(2, newer.Ref.Version);
            Assert.Contains(
                graph.Inputs(newer.Ref),
                edge => edge.Parent.Equals(new ArtifactRef("episode-1:episodeDraft", 1)));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Backfills_a_manifest_record_with_brief_outline_and_scenes()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteManifestRecordAsync(projectPath, "manifest-v9");
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(0, code);
            Assert.Contains("backfilled: 1", output.ToString(), StringComparison.Ordinal);
            var graph = await Repository(projectPath).LoadAsync();
            Assert.Equal(5, graph.Nodes.Count);
            var draft = Assert.Single(
                graph.Nodes, node => node.ArtifactType == "episodeDraft");
            var traceTypes = graph.Trace(draft.Ref)
                .Select(node => node.ArtifactType)
                .ToArray();
            Assert.Contains("brief", traceTypes);
            Assert.Contains("outline", traceTypes);
            Assert.Contains("scene", traceTypes);
            Assert.Contains("episodeDraft", traceTypes);
            var scenes = graph.Inputs(draft.Ref)
                .Where(edge => edge.Parent.ArtifactId.StartsWith("episode-1:scene-", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal(2, scenes.Length);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Backfills_a_schema_9_record_saved_through_the_draft_store()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            var brief = SampleData.Brief(
                title: "The Quiet Part",
                premise: "A dispatcher waits for a call she has not heard in years.",
                tone: "Grounded and quietly tense.",
                length: new EpisodeLength(targetMinutes: 8, targetWords: 1100),
                constraints: new[] { "No supernatural explanation." },
                cast: new[] { CastMember.Create("Mara", "Dispatcher", "Night shift.") },
                bannedTerms: new[] { "ghost" },
                requiredMentions: new[] { "dispatch" },
                maxScenes: 4);
            var artifacts = SampleData.Plan();
            var draft = SampleData.Draft(brief) with { Text = "Draft text." };
            var lint = new LintReport
            {
                Passed = true,
                WordCount = 2,
                TargetWordCount = 1100,
            };
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", "episode-1", forWriting: true);
            var draftStore = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory },
                new FixedTimeProvider(SampleData.Now));
            var stored = await draftStore.SaveAsync(
                brief,
                draft,
                lint,
                "episode-v1",
                attempts: null,
                scope: workspace.DraftScope(),
                artifacts: artifacts);
            Assert.Null((await ReadIdentityAsync(projectPath, stored.Record.Id)).ArtifactId);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(0, code);
            Assert.Contains("backfilled: 1", output.ToString(), StringComparison.Ordinal);
            var graph = await Repository(projectPath).LoadAsync();
            Assert.Equal(5, graph.Nodes.Count);
            var briefNode = Assert.Single(
                graph.Nodes, node => node.ArtifactType == ArtifactTypes.Brief);
            Assert.Equal(BriefCanonicalizer.ComputeHash(brief), briefNode.ContentHash);
            Assert.Equal("episode-1", briefNode.EpisodeId);
            Assert.Equal(stored.Record.Id, briefNode.RecordId);
            var outlineNode = Assert.Single(
                graph.Nodes, node => node.ArtifactType == ArtifactTypes.Outline);
            Assert.Equal(ArtifactContentHash.OfText(artifacts.Outline), outlineNode.ContentHash);
            var sceneNodes = graph.Nodes
                .Where(node => node.ArtifactType == ArtifactTypes.Scene)
                .OrderBy(node => node.Ref.ArtifactId, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(2, sceneNodes.Length);
            Assert.Equal(
                ArtifactContentHash.OfText(artifacts.Scenes[0]), sceneNodes[0].ContentHash);
            Assert.Equal(
                ArtifactContentHash.OfText(artifacts.Scenes[1]), sceneNodes[1].ContentHash);
            var draftNode = Assert.Single(
                graph.Nodes, node => node.ArtifactType == "episodeDraft");
            Assert.Equal(ArtifactContentHash.OfText(draft.Text), draftNode.ContentHash);
            var traceTypes = graph.Trace(draftNode.Ref)
                .Select(node => node.ArtifactType)
                .ToArray();
            Assert.Contains("brief", traceTypes);
            Assert.Contains("outline", traceTypes);
            Assert.Contains("scene", traceTypes);
            Assert.Contains("episodeDraft", traceTypes);
            Assert.Equal(
                "episode-1:episodeDraft",
                (await ReadIdentityAsync(projectPath, stored.Record.Id)).ArtifactId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Backfills_a_v7_record_without_a_text_file_field()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "legacy-v7",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false,
                includeTextFile: false);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(0, code);
            Assert.Contains("backfilled: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Equal("episode-1:episodeDraft",
                (await ReadIdentityAsync(projectPath, "legacy-v7")).ArtifactId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_crash_node_whose_content_hash_differs()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "crash-window",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false);
            var repository = Repository(projectPath);
            var graph = new ArtifactGraph("demo");
            graph.AddNode(ArtifactNode.Create(
                "demo",
                new ArtifactRef("episode-1:episodeDraft", 1),
                "episodeDraft",
                ArtifactStatus.Draft,
                SampleData.Now,
                episodeId: "episode-1",
                recordId: "crash-window",
                contentHash: ArtifactContentHash.OfText("different content")));
            await repository.SaveAsync(graph);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(3, code);
            Assert.Contains(
                "skip crash-window: graph node content hash differs",
                output.ToString(),
                StringComparison.Ordinal);
            Assert.Null((await ReadIdentityAsync(projectPath, "crash-window")).ArtifactId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reconciles_a_full_manifest_graph_after_identity_loss()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteManifestRecordAsync(projectPath, "manifest-v9");
            var command = NewCommand(store);
            Assert.Equal(0, await command.BackfillAsync("demo", dryRun: false, TextWriter.Null));
            await RemoveIdentityAsync(projectPath, "manifest-v9");
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(0, code);
            Assert.Contains("reconciled: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(5, (await Repository(projectPath).LoadAsync()).Nodes.Count);
            Assert.Equal(
                "episode-1:episodeDraft",
                (await ReadIdentityAsync(projectPath, "manifest-v9")).ArtifactId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Failed_full_manifest_build_saves_only_the_draft_node()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteManifestRecordAsync(projectPath, "manifest-v9", selfParent: true);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(0, code);
            Assert.Contains("draft-only manifest-v9:", output.ToString(), StringComparison.Ordinal);
            var graph = await Repository(projectPath).LoadAsync();
            var node = Assert.Single(graph.Nodes);
            Assert.Equal("episodeDraft", node.ArtifactType);
            Assert.Equal("episode-1:episodeDraft", node.Ref.ArtifactId);
            Assert.Equal(1, node.Ref.Version);
            Assert.DoesNotContain(
                graph.Nodes, candidate => candidate.ArtifactType == ArtifactTypes.Brief);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Falls_back_to_a_draft_node_when_manifest_content_is_missing()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteManifestRecordAsync(projectPath, "manifest-v9");
            File.Delete(Path.Combine(projectPath, "drafts", "manifest-v9", "outline.md"));
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(0, code);
            Assert.Contains("draft-only manifest-v9:", output.ToString(), StringComparison.Ordinal);
            Assert.Single((await Repository(projectPath).LoadAsync()).Nodes);
            Assert.Equal(
                "episode-1:episodeDraft",
                (await ReadIdentityAsync(projectPath, "manifest-v9")).ArtifactId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_a_record_whose_id_does_not_match_its_directory()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "claimed-id",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false,
                directoryName: "physical-directory");
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(3, code);
            Assert.Contains(
                "skip physical-directory: record id 'claimed-id' does not match directory 'physical-directory'",
                output.ToString(),
                StringComparison.Ordinal);
            Assert.Empty((await Repository(projectPath).LoadAsync()).Nodes);
            Assert.Null(
                (await ReadIdentityAsync(projectPath, "physical-directory")).ArtifactId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_a_nested_record_instead_of_reading_the_wrong_directory()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "legacy-v7",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false,
                directoryName: Path.Combine("archive", "legacy"));
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(3, code);
            Assert.Contains(
                "record is not directly under the drafts directory",
                output.ToString(),
                StringComparison.Ordinal);
            Assert.Empty((await Repository(projectPath).LoadAsync()).Nodes);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_unlinked_when_identity_attach_fails_after_graph_commit()
    {
        var root = NewRoot();
        string? recordPath = null;
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "legacy-v7",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false);
            // Readable but not replaceable: the record can be scanned, and the
            // identity attach after the graph commit is what fails.
            recordPath = Path.Combine(
                projectPath, "drafts", "legacy-v7", "record.json");
            MakeRecordUnwritable(recordPath);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(3, code);
            Assert.Contains("unlinked: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                "graph node committed but identity attach failed",
                output.ToString(),
                StringComparison.Ordinal);
            Assert.Single((await Repository(projectPath).LoadAsync()).Nodes);
            Assert.Null((await ReadIdentityAsync(projectPath, "legacy-v7")).ArtifactId);
        }
        finally
        {
            if (recordPath is not null && File.Exists(recordPath))
            {
                MakeRecordWritableAgain(recordPath);
            }

            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_a_malformed_record_and_keeps_scanning()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "legacy-v7",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false);
            var malformed = Path.Combine(projectPath, "drafts", "broken");
            Directory.CreateDirectory(malformed);
            await File.WriteAllTextAsync(
                Path.Combine(malformed, "record.json"), "{ not json");
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(3, code);
            Assert.Contains("backfilled: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("skipped: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("skip broken:", output.ToString(), StringComparison.Ordinal);
            Assert.Single((await Repository(projectPath).LoadAsync()).Nodes);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Dry_run_reports_backfill_without_writing()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "legacy-v7",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: false);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: true, output);

            Assert.Equal(0, code);
            Assert.Contains("dry-run: true", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("backfilled: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Empty((await Repository(projectPath).LoadAsync()).Nodes);
            var identity = await ReadIdentityAsync(projectPath, "legacy-v7");
            Assert.Null(identity.ArtifactId);
            Assert.Null(identity.ArtifactVersion);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_a_record_whose_identity_has_no_graph_node()
    {
        var root = NewRoot();
        try
        {
            var (store, projectPath) = await CreateProjectWithEpisodeAsync(root);
            await WriteRecordAsync(
                projectPath,
                "orphan",
                schemaVersion: 7,
                episodeId: "episode-1",
                withIdentity: true);
            var command = NewCommand(store);
            var output = new StringWriter();

            var code = await command.BackfillAsync("demo", dryRun: false, output);

            Assert.Equal(3, code);
            Assert.Contains("skipped: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                "skip orphan: identity has no matching graph node",
                output.ToString(),
                StringComparison.Ordinal);
            Assert.Empty((await Repository(projectPath).LoadAsync()).Nodes);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static ProjectGraphCommand NewCommand(SqliteProjectStore store) =>
        new(store, new FixedTimeProvider(SampleData.Now));

    private static ArtifactGraphRepository Repository(string projectPath) =>
        new(new ProjectDatabase(projectPath));

    private static async Task<(SqliteProjectStore Store, string ProjectPath)>
        CreateProjectWithEpisodeAsync(string root)
    {
        var store = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root },
            new FixedTimeProvider(SampleData.Now));
        var stored = await store.CreateAsync("demo", "Demo");
        var series = Series.Create("series-1", "Series One", SampleData.Now);
        var season = Season.Create("season-1", "series-1", "Season One", SampleData.Now);
        var episode = Episode.Create(
            "episode-1", "Episode One", "series-1", "season-1", SampleData.Now);
        await store.SaveHierarchyAsync(
            "demo",
            new ProjectHierarchy(
                stored.Project,
                new[] { series },
                new[] { season },
                new[] { episode }));
        return (store, stored.Directory);
    }

    private static async Task WriteRecordAsync(
        string projectPath,
        string id,
        int schemaVersion,
        string episodeId,
        bool withIdentity,
        DateTimeOffset? createdAt = null,
        bool includeTextFile = true,
        string? directoryName = null)
    {
        var directory = Path.Combine(projectPath, "drafts", directoryName ?? id);
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "draft.md"), "A legacy draft.");
        var record = new Dictionary<string, object?>
        {
            ["schemaVersion"] = schemaVersion,
            ["id"] = id,
            ["createdAt"] = (createdAt ?? SampleData.Now).ToString("O"),
            ["promptVersion"] = "episode-v1",
            ["projectId"] = "demo",
            ["episodeId"] = episodeId,
            ["artifactType"] = "episodeDraft",
            ["brief"] = new { title = $"Record {id}" },
            ["draft"] = includeTextFile
                ? new { textFile = "draft.md", providerId = "mock", modelId = "mock-7b" }
                : new { providerId = "mock", modelId = "mock-7b" },
            ["lint"] = new
            {
                passed = true,
                wordCount = 3,
                findings = Array.Empty<object>(),
            },
        };
        if (withIdentity)
        {
            record["artifactId"] = "episode-1:episodeDraft";
            record["artifactVersion"] = 1;
        }

        await File.WriteAllTextAsync(
            Path.Combine(directory, "record.json"),
            JsonSerializer.Serialize(record));
    }

    private static async Task WriteManifestRecordAsync(
        string projectPath,
        string id,
        bool selfParent = false)
    {
        var directory = Path.Combine(projectPath, "drafts", id);
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "draft.md"), "Draft text.");
        await File.WriteAllTextAsync(Path.Combine(directory, "outline.md"), "Outline text.");
        await File.WriteAllTextAsync(Path.Combine(directory, "scene-01.md"), "Scene one.");
        await File.WriteAllTextAsync(Path.Combine(directory, "scene-02.md"), "Scene two.");
        var record = new
        {
            schemaVersion = 9,
            id,
            createdAt = SampleData.Now.ToString("O"),
            promptVersion = "episode-v1",
            projectId = "demo",
            episodeId = "episode-1",
            artifactType = "episodeDraft",
            parentArtifactId = selfParent ? "episode-1:episodeDraft" : null,
            parentArtifactVersion = selfParent ? 1 : (int?)null,
            files = new object[]
            {
                new { artifactType = "episodeDraft", fileName = "draft.md" },
                new { artifactType = "outline", fileName = "outline.md" },
                new { artifactType = "scene", fileName = "scene-01.md", scene = 1 },
                new { artifactType = "scene", fileName = "scene-02.md", scene = 2 },
            },
            brief = new
            {
                title = "Record manifest-v9",
                premise = "A dispatcher waits.",
                tone = "Quietly tense.",
                length = new { targetMinutes = 8, targetWords = 1100 },
                cast = new[] { new { name = "Mara", role = "Dispatcher" } },
                constraints = new[] { "No supernatural explanation." },
                bannedTerms = new[] { "ghost" },
                requiredMentions = new[] { "dispatch" },
                maxScenes = 4,
            },
            draft = new { textFile = "draft.md", providerId = "mock", modelId = "mock-7b" },
            lint = new { passed = true, wordCount = 2, findings = Array.Empty<object>() },
        };
        await File.WriteAllTextAsync(
            Path.Combine(directory, "record.json"),
            JsonSerializer.Serialize(record));
    }

    private static async Task RemoveIdentityAsync(string projectPath, string id)
    {
        var path = Path.Combine(projectPath, "drafts", id, "record.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))
            as System.Text.Json.Nodes.JsonObject
            ?? throw new InvalidDataException($"{path} is not a JSON object.");
        node.Remove("artifactId");
        node.Remove("artifactVersion");
        await File.WriteAllTextAsync(path, node.ToJsonString());
    }

    private static async Task<(string? ArtifactId, int? ArtifactVersion)> ReadIdentityAsync(
        string projectPath,
        string id)
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(projectPath, "drafts", id, "record.json")));
        var root = document.RootElement;
        return (
            root.TryGetProperty("artifactId", out var artifactId) ? artifactId.GetString() : null,
            root.TryGetProperty("artifactVersion", out var version) ? version.GetInt32() : null);
    }

    private static void MakeRecordUnwritable(string recordPath)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(
                recordPath, File.GetAttributes(recordPath) | FileAttributes.ReadOnly);
            return;
        }

        File.SetUnixFileMode(
            Path.GetDirectoryName(recordPath)!,
            UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    private static void MakeRecordWritableAgain(string recordPath)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(
                recordPath, File.GetAttributes(recordPath) & ~FileAttributes.ReadOnly);
            return;
        }

        File.SetUnixFileMode(
            Path.GetDirectoryName(recordPath)!,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-graph-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
