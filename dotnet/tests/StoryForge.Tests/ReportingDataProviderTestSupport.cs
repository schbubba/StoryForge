using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Operations;
using StoryForge.App.Web.Reporting;
using StoryForge.App.Web.Uploads;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Operations;
using StoryForge.Reporting;

namespace StoryForge.Tests;

internal sealed class ReportingProviderFixture : IDisposable
{
    public ReportingProviderFixture()
    {
        Root = TemporaryDirectory();
        Operations = new OperationsStore(Path.Combine(Root, "operations.db"));
        Projects = new ProjectStore(Path.Combine(Root, "runs.db"));
        Runs = new WorkflowRunStore(Path.Combine(Root, "runs.db"));
        Artifacts = new ArtifactApi(
            Runs,
            Projects,
            new ProjectUploadStore(Path.Combine(Root, "runs.db")));
        Workflows = new WorkflowApiService(TestWorkflowPackages.AllDirectory, Root);
        Providers = new ReportingDataProviders(
            Operations,
            Projects,
            Runs,
            Artifacts,
            Workflows,
            new AllowAllReportAuthorizer());
    }

    public string Root { get; }

    public OperationsStore Operations { get; }

    public ProjectStore Projects { get; }

    public WorkflowRunStore Runs { get; }

    public ArtifactApi Artifacts { get; }

    public WorkflowApiService Workflows { get; }

    public ReportingDataProviders Providers { get; }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-reporting-provider-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}

internal sealed class AllowAllReportAuthorizer : IReportDataAuthorizer
{
    public void DemandOrganization(string organizationId)
    {
    }

    public void DemandProject(string organizationId, string projectId)
    {
    }
}

internal static class ReportingProviderTestSupport
{
    public static readonly DateTimeOffset Now =
        new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    public static readonly OperationsActor Owner = new("human", "user_owner");

    public static void SeedOperationTypes(OperationsStore store, string organizationId)
    {
        var catalog = new OperationsSampleCatalog(
            Path.Combine(TestWorkflowPackages.RepositoryRoot(), "samples"));
        var sample = catalog.Find("professional-services", "v1")
            ?? throw new InvalidOperationException("Professional services sample was not found.");
        foreach (var draft in sample.OperationTypes)
        {
            store.CreateOperationTypeDraft(organizationId, draft, Now);
            store.PublishOperationType(organizationId, draft.TypeKey, 1, Now);
        }

        foreach (var draft in sample.RecordTypes)
        {
            store.CreateRecordTypeDraft(organizationId, draft, Now);
            store.PublishRecordType(organizationId, draft.TypeKey, 1, Now);
        }
    }

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static string? Text(
        ReportDatasetRow row,
        ReportDataset dataset,
        string column) =>
        row.Cells[Index(dataset, column)].Text;

    public static decimal? Number(
        ReportDatasetRow row,
        ReportDataset dataset,
        string column) =>
        row.Cells[Index(dataset, column)].Number;

    private static int Index(ReportDataset dataset, string column)
    {
        for (var index = 0; index < dataset.Columns.Count; index++)
        {
            if (string.Equals(dataset.Columns[index].Name, column, StringComparison.Ordinal))
            {
                return index;
            }
        }

        throw new InvalidOperationException($"Column '{column}' was not found.");
    }
}
