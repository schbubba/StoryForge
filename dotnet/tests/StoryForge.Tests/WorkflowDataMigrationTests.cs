using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryForge.App.Web;
using StoryForge.App.Web.Workflows;
using StoryForge.Core.Organizations;

namespace StoryForge.Tests;

/// <summary>Legacy writer drafts migrate safely into the local organization.</summary>
public sealed class WorkflowDataMigrationTests
{
    [Fact]
    public void Legacy_drafts_move_to_local_organization_and_repeat_safely()
    {
        var root = TemporaryDirectory();
        try
        {
            var workflows = Path.Combine(root, "workflows");
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(workflows);
            Directory.CreateDirectory(data);
            var builder = new WorkflowBuilderService(workflows, data);
            var draft = builder.CreateDraft(
                OrganizationIds.LocalOrganization,
                new WorkflowBuilderCreateRequestDto("text-generation"));
            var organizationPath = OrganizationDraftPath(data, draft.DraftId);
            var legacyDirectory = Path.Combine(data, "workflow-builder", "drafts");
            Directory.CreateDirectory(legacyDirectory);
            var legacyPath = Path.Combine(legacyDirectory, draft.DraftId + ".json");
            File.Move(organizationPath, legacyPath);
            Assert.False(File.Exists(organizationPath));

            WorkflowDraftMigration.MigrateLegacyDrafts(data);

            Assert.True(File.Exists(organizationPath));
            Assert.False(File.Exists(legacyPath));
            Assert.False(Directory.Exists(legacyDirectory));
            Assert.NotNull(builder.GetDraft(OrganizationIds.LocalOrganization, draft.DraftId));

            WorkflowDraftMigration.MigrateLegacyDrafts(data);

            Assert.True(File.Exists(organizationPath));
            Assert.NotNull(builder.GetDraft(OrganizationIds.LocalOrganization, draft.DraftId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Legacy_migration_keeps_conflicts_and_invalid_names_in_place_with_diagnostics()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var legacyDirectory = Path.Combine(data, "workflow-builder", "drafts");
            var organizationDirectory = Path.Combine(
                data,
                "workflow-builder",
                "organizations",
                OrganizationIds.LocalOrganization,
                "drafts");
            Directory.CreateDirectory(legacyDirectory);
            Directory.CreateDirectory(organizationDirectory);
            File.WriteAllText(
                Path.Combine(legacyDirectory, "draft-conflict.json"),
                """{"marker":"legacy"}""");
            File.WriteAllText(
                Path.Combine(organizationDirectory, "draft-conflict.json"),
                """{"marker":"organization"}""");
            File.WriteAllText(
                Path.Combine(legacyDirectory, "draft-new.json"),
                """{"marker":"new"}""");
            File.WriteAllText(
                Path.Combine(legacyDirectory, "Bad Name.json"),
                """{"marker":"invalid"}""");
            File.WriteAllText(
                Path.Combine(legacyDirectory, "notes.txt"),
                "not a draft");
            Directory.CreateDirectory(Path.Combine(legacyDirectory, "nested"));
            var logger = new RecordingLogger();

            WorkflowDraftMigration.MigrateLegacyDrafts(data, logger);

            Assert.Equal(
                """{"marker":"organization"}""",
                File.ReadAllText(Path.Combine(organizationDirectory, "draft-conflict.json")));
            Assert.True(File.Exists(Path.Combine(legacyDirectory, "draft-conflict.json")));
            Assert.True(File.Exists(Path.Combine(legacyDirectory, "Bad Name.json")));
            Assert.True(File.Exists(Path.Combine(legacyDirectory, "notes.txt")));
            Assert.True(Directory.Exists(Path.Combine(legacyDirectory, "nested")));
            Assert.Equal(
                """{"marker":"new"}""",
                File.ReadAllText(Path.Combine(organizationDirectory, "draft-new.json")));
            Assert.True(Directory.Exists(legacyDirectory));
            Assert.Contains(
                logger.Messages,
                message => message.Contains("draft-conflict", StringComparison.Ordinal)
                    && message.Contains("already has a draft", StringComparison.Ordinal));
            Assert.Contains(
                logger.Messages,
                message => message.Contains("Bad Name.json", StringComparison.Ordinal)
                    && message.Contains("not a valid draft id", StringComparison.Ordinal));
            Assert.Contains(
                logger.Messages,
                message => message.Contains("notes.txt", StringComparison.Ordinal)
                    && message.Contains("not a valid draft file", StringComparison.Ordinal));
            Assert.Contains(
                logger.Messages,
                message => message.Contains("nested", StringComparison.Ordinal)
                    && message.Contains("not a valid draft file", StringComparison.Ordinal));

            var conflictLogs = logger.Messages.Count(message =>
                message.Contains("already has a draft", StringComparison.Ordinal));
            var invalidLogs = logger.Messages.Count(message =>
                message.Contains("not a valid draft id", StringComparison.Ordinal));
            WorkflowDraftMigration.MigrateLegacyDrafts(data, logger);

            Assert.Equal(
                conflictLogs + 1,
                logger.Messages.Count(message =>
                    message.Contains("already has a draft", StringComparison.Ordinal)));
            Assert.Equal(
                invalidLogs + 1,
                logger.Messages.Count(message =>
                    message.Contains("not a valid draft id", StringComparison.Ordinal)));
            Assert.True(File.Exists(Path.Combine(legacyDirectory, "draft-conflict.json")));
            Assert.True(File.Exists(Path.Combine(legacyDirectory, "Bad Name.json")));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Host_start_migrates_legacy_drafts_before_serving()
    {
        var root = TemporaryDirectory();
        try
        {
            var workflows = Path.Combine(root, "workflows");
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(workflows);
            Directory.CreateDirectory(data);
            var builder = new WorkflowBuilderService(workflows, data);
            var draft = builder.CreateDraft(
                OrganizationIds.LocalOrganization,
                new WorkflowBuilderCreateRequestDto("text-generation"));
            var organizationPath = OrganizationDraftPath(data, draft.DraftId);
            var legacyDirectory = Path.Combine(data, "workflow-builder", "drafts");
            Directory.CreateDirectory(legacyDirectory);
            File.Move(organizationPath, Path.Combine(legacyDirectory, draft.DraftId + ".json"));

            await using var server = await new WebCommand().StartAsync(new WebCommandOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                DataDirectory = data,
                WorkflowsDirectory = workflows,
                UiDirectory = Path.Combine(root, "no-ui"),
            });
            using var client = server.CreateClient();

            using var response = await client.GetAsync("/api/workflow-builder/drafts");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Contains(
                document.RootElement.EnumerateArray(),
                item => item.GetProperty("draftId").GetString() == draft.DraftId);
            Assert.True(File.Exists(organizationPath));
            Assert.False(Directory.Exists(legacyDirectory));
        }
        finally
        {
            Delete(root);
        }
    }

    private static string OrganizationDraftPath(string data, string draftId) =>
        Path.Combine(
            data,
            "workflow-builder",
            "organizations",
            OrganizationIds.LocalOrganization,
            "drafts",
            draftId + ".json");

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-draft-migration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
