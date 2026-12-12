using System.Text.Json;
using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class DraftStoreTests
{
    [Fact]
    public async Task Writes_the_text_and_a_record_describing_the_run()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);

            Assert.True(File.Exists(stored.TextPath));
            Assert.True(File.Exists(stored.RecordPath));
            Assert.Equal(draft.Text, await File.ReadAllTextAsync(stored.TextPath));
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
                Path.GetDirectoryName(stored.Directory));
            Assert.StartsWith("20261206T093000Z-", Path.GetFileName(stored.Directory), StringComparison.Ordinal);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var record = document.RootElement;

            Assert.Equal(DraftRecord.CurrentSchemaVersion, record.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(DraftRecord.EpisodeDraftArtifactType, record.GetProperty("artifactType").GetString());
            Assert.False(record.TryGetProperty("projectId", out _));
            Assert.False(record.TryGetProperty("episodeId", out _));
            Assert.False(record.TryGetProperty("artifactId", out _));
            Assert.False(record.TryGetProperty("artifactVersion", out _));
            Assert.False(record.TryGetProperty("parentArtifactId", out _));
            Assert.False(record.TryGetProperty("parentArtifactVersion", out _));
            Assert.Equal(Path.GetFileName(stored.Directory), record.GetProperty("id").GetString());
            Assert.Equal(
                EpisodePromptBuilder.Version,
                record.GetProperty("promptVersion").GetString());
            Assert.Equal(
                "The Quiet Part",
                record.GetProperty("brief").GetProperty("title").GetString());

            var storedDraft = record.GetProperty("draft");
            Assert.Equal("req_9", storedDraft.GetProperty("requestId").GetString());
            Assert.Equal("mock", storedDraft.GetProperty("providerId").GetString());
            Assert.Equal("mock-7b", storedDraft.GetProperty("modelId").GetString());
            Assert.Equal("Stop", storedDraft.GetProperty("finishReason").GetString());
            Assert.Equal("draft.md", storedDraft.GetProperty("textFile").GetString());
            Assert.Equal(25, storedDraft.GetProperty("usage").GetProperty("totalTokens").GetInt32());
            Assert.Equal(
                12345.6,
                storedDraft.GetProperty("timing").GetProperty("durationMs").GetDouble());
            Assert.Equal(
                456.7,
                storedDraft.GetProperty("timing").GetProperty("firstTokenMs").GetDouble());
            Assert.Equal(
                "2.3.0",
                storedDraft.GetProperty("engine").GetProperty("providerVersion").GetString());
            Assert.Equal(
                "vulkan",
                storedDraft.GetProperty("engine").GetProperty("backend").GetString());
            Assert.Equal(
                "cuda:0",
                storedDraft.GetProperty("engine").GetProperty("device").GetString());

            var storedRequest = record.GetProperty("request");
            Assert.Equal(2240, storedRequest.GetProperty("maxTokens").GetInt32());
            Assert.Equal("mock", storedRequest.GetProperty("providerId").GetString());
            Assert.Equal("mock-7b", storedRequest.GetProperty("modelId").GetString());
            Assert.Equal(0.7, storedRequest.GetProperty("temperature").GetDouble());
            Assert.Equal(42, storedRequest.GetProperty("seed").GetInt32());
            Assert.Equal("abc123", storedRequest.GetProperty("promptHash").GetString());

            var storedLint = record.GetProperty("lint");
            Assert.True(storedLint.GetProperty("passed").GetBoolean());
            Assert.Equal(3, storedLint.GetProperty("wordCount").GetInt32());
            Assert.Empty(storedLint.GetProperty("findings").EnumerateArray());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Records_the_draft_character_limit_in_provenance()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief) with { MaxDraftCharacters = 12345 };
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(
                brief,
                draft,
                new DraftLinter().Lint(brief, draft),
                EpisodePromptBuilder.Version);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            Assert.Equal(
                12345,
                document.RootElement
                    .GetProperty("draft")
                    .GetProperty("maxDraftCharacters")
                    .GetInt32());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Refuses_a_draft_above_the_store_size_limit()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief) with { Text = new string('x', 100) };
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root, MaxDraftBytes = 10 },
                new FixedTimeProvider(SampleData.Now));

            await Assert.ThrowsAsync<DraftLimitExceededException>(() =>
                store.SaveAsync(
                    brief,
                    draft,
                    new DraftLinter().Lint(brief, draft),
                    EpisodePromptBuilder.Version));

            Assert.False(Directory.Exists(root));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Writes_a_manifest_and_reads_planned_artifacts()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var artifacts = new EpisodeArtifacts
            {
                Outline = "An outline.",
                Scenes = new[] { "First scene.", "Second scene." },
            };

            var stored = await store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                DraftRecordScope.Flat,
                artifacts);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var files = document.RootElement
                .GetProperty("files")
                .EnumerateArray()
                .ToArray();

            Assert.Equal(4, files.Length);
            Assert.Equal("episodeDraft", files[0].GetProperty("artifactType").GetString());
            Assert.Equal("draft.md", files[0].GetProperty("fileName").GetString());
            Assert.False(files[0].TryGetProperty("scene", out _));
            Assert.Equal("outline", files[1].GetProperty("artifactType").GetString());
            Assert.Equal("outline.md", files[1].GetProperty("fileName").GetString());
            Assert.Equal("scene", files[2].GetProperty("artifactType").GetString());
            Assert.Equal("scene-01.md", files[2].GetProperty("fileName").GetString());
            Assert.Equal(1, files[2].GetProperty("scene").GetInt32());
            Assert.Equal("scene-02.md", files[3].GetProperty("fileName").GetString());
            Assert.Equal(2, files[3].GetProperty("scene").GetInt32());

            var manifest = await store.ReadManifestAsync(stored.Record.Id);
            Assert.Equal(4, manifest.Count);
            Assert.Equal("outline.md", manifest[1].FileName);
            Assert.Equal(2, manifest[3].Scene);

            Assert.Equal(
                artifacts.Outline,
                await store.ReadArtifactFileAsync(
                    stored.Record.Id,
                    new DraftRecordFile("outline", "outline.md")));
            Assert.Equal(
                "Second scene.",
                await store.ReadArtifactFileAsync(
                    stored.Record.Id,
                    new DraftRecordFile("scene", "scene-02.md", 2)));

            var unlisted = await Assert.ThrowsAsync<ArgumentException>(
                () => store.ReadArtifactFileAsync(
                    stored.Record.Id,
                    new DraftRecordFile("outline", "record.json")));
            Assert.Contains("not listed", unlisted.Message, StringComparison.Ordinal);

            await Assert.ThrowsAsync<ArgumentException>(() => store.ReadArtifactFileAsync(
                stored.Record.Id,
                new DraftRecordFile("outline", "../outside.md")));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reads_a_legacy_draft_through_the_text_file_fallback()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "legacy-v8");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "draft.md"), "Legacy text.");
            await File.WriteAllTextAsync(
                Path.Combine(directory, "record.json"),
                """
                {
                  "schemaVersion": 8,
                  "id": "legacy-v8",
                  "createdAt": "2026-12-01T00:00:00+00:00",
                  "promptVersion": "episode-v1",
                  "artifactType": "episodeDraft",
                  "brief": { "title": "Legacy" },
                  "draft": { "textFile": "draft.md" },
                  "lint": { "passed": true, "wordCount": 2, "findings": [] }
                }
                """);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var file = Assert.Single(await store.ReadManifestAsync("legacy-v8"));

            Assert.Equal("episodeDraft", file.ArtifactType);
            Assert.Equal("draft.md", file.FileName);
            Assert.Null(file.Scene);
            Assert.Equal(
                "Legacy text.",
                await store.ReadArtifactFileAsync("legacy-v8", file));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_listed_manifest_entry_that_escapes_the_record()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "bad");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "record.json"),
                """
                {
                  "files": [
                    { "artifactType": "outline", "fileName": "../outside.md" }
                  ]
                }
                """);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var exception = await Assert.ThrowsAsync<ArgumentException>(
                () => store.ReadArtifactFileAsync(
                    "bad", new DraftRecordFile("outline", "../outside.md")));

            Assert.Contains("not inside", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_unusable_episode_artifacts_before_creating_a_record()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var artifacts = new EpisodeArtifacts
            {
                Outline = "An outline.",
                Scenes = Array.Empty<string>(),
            };

            await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                DraftRecordScope.Flat,
                artifacts));

            Assert.False(Directory.Exists(root));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Writes_project_and_episode_scope_into_the_record()
    {
        var root = NewRoot();
        var (workspace, projectRoot) = await CreateWorkspaceAsync(withEpisode: true);
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                workspace.DraftScope());

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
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
            DeleteRoot(root);
            DeleteRoot(projectRoot);
        }
    }

    [Fact]
    public async Task Writes_parent_artifact_and_version_when_supplied()
    {
        var root = NewRoot();
        var (workspace, projectRoot) = await CreateWorkspaceAsync(withEpisode: true);
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                workspace.DraftScope(parentArtifactId: "outline-1", parentArtifactVersion: 3));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var record = document.RootElement;
            Assert.Equal("outline-1", record.GetProperty("parentArtifactId").GetString());
            Assert.Equal(3, record.GetProperty("parentArtifactVersion").GetInt32());

            var summary = await store.ReadSummaryAsync(stored.Record.Id);
            Assert.Equal("demo", summary.ProjectId);
            Assert.Equal("episode-1", summary.EpisodeId);
            Assert.Equal(DraftRecord.EpisodeDraftArtifactType, summary.ArtifactType);
            Assert.Null(summary.ArtifactId);
            Assert.Null(summary.ArtifactVersion);
            Assert.Equal("outline-1", summary.ParentArtifactId);
            Assert.Equal(3, summary.ParentArtifactVersion);
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(projectRoot);
        }
    }

    [Theory]
    [InlineData("outline-1", null)]
    [InlineData(null, 2)]
    public async Task Rejects_a_partial_parent_artifact_link(string? parentId, int? parentVersion)
    {
        var (workspace, projectRoot) = await CreateWorkspaceAsync(withEpisode: false);
        try
        {
            var exception = Assert.Throws<ArgumentException>(
                () => workspace.DraftScope(
                    parentArtifactId: parentId,
                    parentArtifactVersion: parentVersion));
            Assert.Contains("together", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(projectRoot);
        }
    }

    [Fact]
    public async Task Rejects_a_nonpositive_parent_artifact_version()
    {
        var (workspace, projectRoot) = await CreateWorkspaceAsync(withEpisode: false);
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => workspace.DraftScope(
                    parentArtifactId: "outline-1",
                    parentArtifactVersion: 0));
        }
        finally
        {
            DeleteRoot(projectRoot);
        }
    }

    [Fact]
    public async Task Writes_a_rating_without_touching_the_rest_of_the_record()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            var rated = await store.RateAsync(
                stored.Record.Id, 4, "  Tight middle, weak ending.  ");

            Assert.False(File.Exists(stored.RecordPath + ".tmp"));
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var record = document.RootElement;

            var rating = record.GetProperty("rating");
            Assert.Equal(4, rating.GetProperty("score").GetInt32());
            Assert.Equal(
                "Tight middle, weak ending.", rating.GetProperty("notes").GetString());
            Assert.Equal(
                SampleData.Now,
                rating.GetProperty("ratedAt").GetDateTimeOffset());
            Assert.Equal(4, rated.Rating.Score);

            Assert.Equal("The Quiet Part", record.GetProperty("brief").GetProperty("title").GetString());
            Assert.Equal(2240, record.GetProperty("request").GetProperty("maxTokens").GetInt32());
            Assert.Equal(3, record.GetProperty("lint").GetProperty("wordCount").GetInt32());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Replaces_an_existing_rating()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            await store.RateAsync(stored.Record.Id, 2, null);
            await store.RateAsync(stored.Record.Id, 5, "On second read.");

            var summary = Assert.Single(await store.ReadSummariesAsync());
            Assert.Equal(5, summary.Rating);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            Assert.Equal(5, document.RootElement
                .GetProperty("rating").GetProperty("score").GetInt32());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_rating_an_unknown_record()
    {
        var store = new DraftStore(
            new DraftStoreOptions { Directory = NewRoot() },
            new FixedTimeProvider(SampleData.Now));

        var exception = await Assert.ThrowsAsync<FileNotFoundException>(
            () => store.RateAsync("missing", 3, null));

        Assert.Contains("missing", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("sub/dir")]
    public async Task Rejects_a_record_id_that_is_not_a_single_directory(string id)
    {
        var store = new DraftStore(
            new DraftStoreOptions { Directory = NewRoot() },
            new FixedTimeProvider(SampleData.Now));

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.RateAsync(id, 3, null));
    }

    [Fact]
    public async Task Rejects_a_rating_score_outside_the_scale()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                () => store.RateAsync(stored.Record.Id, 6, null));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reads_written_records_as_summaries()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 100));
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);
            var summary = Assert.Single(await store.ReadSummariesAsync());

            Assert.Equal("The Quiet Part", summary.Title);
            Assert.Equal(3, summary.WordCount);
            Assert.Equal(100, summary.TargetWordCount);
            Assert.False(summary.LintPassed);
            Assert.Equal(1, summary.ErrorCount);
            Assert.Equal("Stop", summary.FinishReason);
            Assert.Equal(25, summary.TotalTokens);
            Assert.Equal(2240, summary.MaxTokens);
            Assert.Equal(12345.6, summary.DurationMs);
            Assert.Equal(456.7, summary.FirstTokenMs);
            Assert.Equal("2.3.0", summary.ProviderVersion);
            Assert.Equal("vulkan", summary.Backend);
            Assert.Equal("cuda:0", summary.Device);
            Assert.Equal("mock", summary.ProviderId);
            Assert.Equal("mock-7b", summary.ModelId);
            Assert.Equal(EpisodePromptBuilder.Version, summary.PromptVersion);
            Assert.Null(summary.ProjectId);
            Assert.Null(summary.EpisodeId);
            Assert.Equal(DraftRecord.EpisodeDraftArtifactType, summary.ArtifactType);
            Assert.Null(summary.ParentArtifactId);
            Assert.Null(summary.ParentArtifactVersion);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reads_a_record_written_before_request_parameters_existed()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var directory = Path.Combine(root, "legacy");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "record.json"),
                """
                {
                  "schemaVersion": 1,
                  "id": "legacy",
                  "createdAt": "2026-12-01T00:00:00+00:00",
                  "promptVersion": "episode-v0",
                  "brief": { "title": "Legacy" },
                  "draft": {
                    "providerId": "mock",
                    "modelId": "mock-7b",
                    "finishReason": "Stop"
                  },
                  "lint": { "passed": true, "wordCount": 10, "findings": [] }
                }
                """);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var summary = Assert.Single(await store.ReadSummariesAsync());

            Assert.Equal("Legacy", summary.Title);
            Assert.Null(summary.MaxTokens);
            Assert.Null(summary.TotalTokens);
            Assert.Null(summary.TargetWordCount);
            Assert.Null(summary.DurationMs);
            Assert.Null(summary.FirstTokenMs);
            Assert.Null(summary.ProviderVersion);
            Assert.Null(summary.Backend);
            Assert.Null(summary.Device);
            Assert.Null(summary.ProjectId);
            Assert.Null(summary.EpisodeId);
            Assert.Null(summary.ArtifactType);
            Assert.Null(summary.ArtifactId);
            Assert.Null(summary.ArtifactVersion);
            Assert.Null(summary.ParentArtifactId);
            Assert.Null(summary.ParentArtifactVersion);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Attaches_own_artifact_identity_after_scope_check()
    {
        var root = NewRoot();
        var (workspace, projectRoot) = await CreateWorkspaceAsync(withEpisode: true);
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var scope = workspace.DraftScope();

            var saved = await store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                scope);

            await Assert.ThrowsAsync<ArgumentException>(
                () => store.AttachArtifactAsync(
                    saved, scope, new ArtifactRef("episode-2:episodeDraft", 1)));
            Assert.Null((await store.ReadSummaryAsync(saved.Record.Id)).ArtifactId);

            var stored = await store.AttachArtifactAsync(
                saved, scope, new ArtifactRef("episode-1:episodeDraft", 2));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var record = document.RootElement;

            Assert.Equal(
                "episode-1:episodeDraft",
                record.GetProperty("artifactId").GetString());
            Assert.Equal(2, record.GetProperty("artifactVersion").GetInt32());

            var summary = await store.ReadSummaryAsync(stored.Record.Id);
            Assert.Equal("episode-1:episodeDraft", summary.ArtifactId);
            Assert.Equal(2, summary.ArtifactVersion);
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(projectRoot);
        }
    }

    [Fact]
    public async Task Reads_a_v7_record_without_own_artifact_identity()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "legacy-v7");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "record.json"),
                """
                {
                  "schemaVersion": 7,
                  "id": "legacy-v7",
                  "createdAt": "2026-12-01T00:00:00+00:00",
                  "promptVersion": "episode-v3",
                  "projectId": "demo",
                  "episodeId": "episode-1",
                  "artifactType": "episodeDraft",
                  "parentArtifactId": "outline",
                  "parentArtifactVersion": 2,
                  "brief": { "title": "Legacy v7" },
                  "draft": {
                    "providerId": "mock",
                    "modelId": "mock-7b",
                    "finishReason": "Stop"
                  },
                  "lint": { "passed": true, "wordCount": 10, "findings": [] }
                }
                """);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var summary = Assert.Single(await store.ReadSummariesAsync());

            Assert.Equal("Legacy v7", summary.Title);
            Assert.Equal("demo", summary.ProjectId);
            Assert.Equal("episode-1", summary.EpisodeId);
            Assert.Equal("episodeDraft", summary.ArtifactType);
            Assert.Null(summary.ArtifactId);
            Assert.Null(summary.ArtifactVersion);
            Assert.Equal("outline", summary.ParentArtifactId);
            Assert.Equal(2, summary.ParentArtifactVersion);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_malformed_record_with_its_path()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "broken");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "record.json");
            await File.WriteAllTextAsync(path, "{}");
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.ReadSummariesAsync());

            Assert.Contains(path, exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Writes_typed_constraints_into_the_brief_snapshot()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(
                length: new EpisodeLength(),
                bannedTerms: new[] { "ghost" },
                requiredMentions: new[] { "sea salt" },
                maxScenes: 6);
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var storedBrief = document.RootElement.GetProperty("brief");

            Assert.Equal(
                "ghost",
                Assert.Single(storedBrief.GetProperty("bannedTerms").EnumerateArray()).GetString());
            Assert.Equal(
                "sea salt",
                Assert.Single(storedBrief.GetProperty("requiredMentions").EnumerateArray()).GetString());
            Assert.Equal(6, storedBrief.GetProperty("maxScenes").GetInt32());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Writes_lint_findings_into_the_record()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 100));
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var storedLint = document.RootElement.GetProperty("lint");

            Assert.False(storedLint.GetProperty("passed").GetBoolean());
            var finding = Assert.Single(storedLint.GetProperty("findings").EnumerateArray());
            Assert.Equal("length_too_short", finding.GetProperty("code").GetString());
            Assert.Equal("Error", finding.GetProperty("severity").GetString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Keeps_same_second_runs_in_separate_directories()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var first = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);
            var second = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);

            Assert.NotEqual(first.Directory, second.Directory);
            Assert.EndsWith("-2", Path.GetFileName(second.Directory), StringComparison.Ordinal);
            Assert.NotEqual(first.Record.Id, second.Record.Id);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Uses_a_readable_name_when_the_request_id_has_no_letters_or_digits()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief) with { RequestId = "!!!" };
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);

            Assert.Equal("20261206T093000Z-draft", Path.GetFileName(stored.Directory));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void Rejects_an_empty_directory()
    {
        Assert.Throws<ArgumentException>(
            () => new DraftStore(
                new DraftStoreOptions { Directory = " " },
                new FixedTimeProvider(SampleData.Now)));
    }

    private static async Task<(ProjectWorkspace Workspace, string Root)> CreateWorkspaceAsync(
        bool withEpisode)
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-scope-{Guid.NewGuid():N}");
        var clock = new FixedTimeProvider(SampleData.Now);
        var store = new SqliteProjectStore(new ProjectStoreOptions { Directory = root }, clock);
        var stored = await store.CreateAsync("demo", "Demo");

        if (withEpisode)
        {
            var series = Series.Create("series-1", "Series One", SampleData.Now);
            var season = Season.Create("season-1", "series-1", "Season One", SampleData.Now);
            var episode = Episode.Create(
                "episode-1", "Episode One", "series-1", "season-1", SampleData.Now);
            await store.SaveHierarchyAsync("demo", new ProjectHierarchy(
                stored.Project,
                new[] { series },
                new[] { season },
                new[] { episode }));
        }

        var workspace = await new ProjectWorkspaceResolver(store)
            .ResolveAsync("demo", withEpisode ? "episode-1" : null, forWriting: false);
        return (workspace, root);
    }

    [Fact]
    public async Task Comparison_rejects_a_record_larger_than_the_limit()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "huge-record");
            Directory.CreateDirectory(directory);
            await using (var stream = new FileStream(
                Path.Combine(directory, "record.json"), FileMode.CreateNew))
            {
                stream.SetLength(DraftStore.MaxRecordBytes + 1);
            }

            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => NewStore(root).ReadSummariesAsync());

            Assert.Contains("4 MiB", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task New_records_are_owner_only_on_unix()
    {
        const UnixFileMode OwnerDirectory =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode OwnerFile =
            UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveSampleAsync(store);
            if (OperatingSystem.IsWindows())
            {
                // Windows has no Unix mode; creation there must stay unchanged.
                return;
            }

            var directory = Path.GetDirectoryName(stored.RecordPath)!;
            Assert.Equal(OwnerDirectory, File.GetUnixFileMode(directory));
            Assert.Equal(OwnerFile, File.GetUnixFileMode(stored.RecordPath));
            Assert.Equal(
                OwnerFile,
                File.GetUnixFileMode(Path.Combine(directory, "draft.md")));

            // A rewrite through the atomic replace keeps the mode.
            await store.RateAsync(stored.Record.Id, 4, "owner only");
            Assert.Equal(OwnerFile, File.GetUnixFileMode(stored.RecordPath));

            // The plan stage's artifacts are covered too, not just the record.
            var plan = SampleData.PlanStage();
            var planStage = await store.SavePlanStageAsync(plan.Artifacts, plan.Provenance);
            Assert.Equal(OwnerDirectory, File.GetUnixFileMode(planStage.Directory));
            foreach (var name in new[] { "plan-stage.json", "outline.md", "scene-01.md" })
            {
                Assert.Equal(
                    OwnerFile,
                    File.GetUnixFileMode(Path.Combine(planStage.Directory, name)));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Comparison_does_not_follow_a_linked_directory()
    {
        var root = NewRoot();
        var outside = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var outsideStore = NewStore(outside);
            await SaveSampleAsync(outsideStore);
            var linked = Path.Combine(root, "linked");
            if (!TryCreateDirectoryLink(linked, outside))
            {
                // The sandbox cannot create a link; the Linux CI runner can.
                return;
            }

            Assert.Empty(await NewStore(root).ReadSummariesAsync());
        }
        finally
        {
            var linked = Path.Combine(root, "linked");
            if (Directory.Exists(linked))
            {
                Directory.Delete(linked);
            }

            DeleteRoot(root);
            DeleteRoot(outside);
        }
    }

    [Fact]
    public async Task Rating_never_writes_through_a_predictable_temporary_file()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveSampleAsync(store);
            // A file another principal could have planted at the name the store
            // used to write through.
            var planted = stored.RecordPath + ".tmp";
            await File.WriteAllTextAsync(planted, "planted");

            var rated = await store.RateAsync(stored.Record.Id, 3, "fine");

            Assert.Equal("planted", await File.ReadAllTextAsync(planted));
            Assert.Equal(3, rated.Rating.Score);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rating_refuses_a_linked_record_directory()
    {
        var root = NewRoot();
        var outside = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(outside);
            var linked = Path.Combine(root, "linked-record");
            if (!TryCreateDirectoryLink(linked, outside))
            {
                // The sandbox cannot create a link; the Linux CI runner can.
                return;
            }

            // A complete record at the link target: without the guard the rating
            // would be written here, outside the drafts root.
            var outsideRecord = Path.Combine(outside, "record.json");
            await File.WriteAllTextAsync(
                outsideRecord,
                "{\"id\":\"linked-record\",\"brief\":{\"title\":\"Outside\"},\"files\":[]}");
            var before = await File.ReadAllTextAsync(outsideRecord);

            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.RateAsync("linked-record", 3, null));
            Assert.Equal(before, await File.ReadAllTextAsync(outsideRecord));
        }
        finally
        {
            // Removing the link itself first keeps the recursive delete away from
            // the directory it points at.
            var linked = Path.Combine(root, "linked-record");
            if (Directory.Exists(linked))
            {
                Directory.Delete(linked);
            }

            DeleteRoot(root);
            DeleteRoot(outside);
        }
    }

    [Fact]
    public async Task Rating_retries_while_another_reader_holds_the_record()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Only Windows refuses the replace while a reader holds the file.
            return;
        }

        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveSampleAsync(store);
            var hold = new FileStream(
                stored.RecordPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            Task<StoredRating> rate;
            try
            {
                rate = store.RateAsync(stored.Record.Id, 5, "held");
                var directory = Path.GetDirectoryName(stored.RecordPath)!;
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (Directory.GetFiles(directory, "*.tmp").Length == 0)
                {
                    Assert.True(
                        DateTime.UtcNow < deadline,
                        "the store never staged a replacement file");
                    await Task.Delay(5);
                }
            }
            finally
            {
                hold.Dispose();
            }

            var rated = await rate;
            Assert.Equal(5, rated.Rating.Score);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_rating_and_an_identity_attach_do_not_drop_each_other()
    {
        var root = NewRoot();
        var (workspace, projectRoot) = await CreateWorkspaceAsync(withEpisode: true);
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = NewStore(root);
            var scope = workspace.DraftScope();
            var saved = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version, attempts: null, scope);
            var artifact = new ArtifactRef(
                DraftArtifactFamily.For(scope.EpisodeId, scope.ArtifactType), 1);

            // Both edits are read-modify-write of the same record; neither may win
            // by overwriting the other's half-finished copy.
            var attach = store.AttachArtifactAsync(saved, scope, artifact);
            var rate = store.RateAsync(saved.Record.Id, 4, "both edits");
            await Task.WhenAll(attach, rate);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(saved.RecordPath));
            var record = document.RootElement;
            Assert.Equal(
                artifact.ArtifactId, record.GetProperty("artifactId").GetString());
            Assert.Equal(
                4, record.GetProperty("rating").GetProperty("score").GetInt32());
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(projectRoot);
        }
    }

    [Fact]
    public async Task Concurrent_ratings_leave_one_readable_record()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveSampleAsync(store);

            var ratings = Enumerable.Range(1, 5)
                .Select(score => store.RateAsync(stored.Record.Id, score, $"score {score}"))
                .ToArray();
            await Task.WhenAll(ratings);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var score = document.RootElement
                .GetProperty("rating")
                .GetProperty("score")
                .GetInt32();
            Assert.InRange(score, 1, 5);
            Assert.Empty(
                Directory.GetFiles(
                    Path.GetDirectoryName(stored.RecordPath)!, "*.tmp"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static DraftStore NewStore(string root) =>
        new(
            new DraftStoreOptions { Directory = root },
            new FixedTimeProvider(SampleData.Now));

    private static async Task<StoredDraft> SaveSampleAsync(DraftStore store)
    {
        var brief = SampleData.Brief(length: new EpisodeLength());
        var draft = SampleData.Draft(brief);
        var lint = new DraftLinter().Lint(brief, draft);
        return await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);
    }

    private static bool TryCreateDirectoryLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return true;
        }
        catch (Exception exception) when (
            exception is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        // A junction needs no elevation, so the Windows test can still create a
        // directory that redirects elsewhere.
        using var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
            {
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
        if (process is null)
        {
            return false;
        }

        process.WaitForExit();
        return process.ExitCode == 0 && Directory.Exists(linkPath);
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-drafts-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
