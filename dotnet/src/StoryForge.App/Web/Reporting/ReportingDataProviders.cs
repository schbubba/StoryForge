using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Operations;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Host-owned reporting data-provider set. It exposes the validated catalog
/// and resolves allowlisted Operations and project datasets without direct SQL
/// from Reporting into other modules' stores.
/// </summary>
public sealed class ReportingDataProviders
{
    private readonly ReportDataProviderRegistry _registry;

    public ReportingDataProviders(
        OperationsStore operations,
        ProjectStore projects,
        WorkflowRunStore runs,
        ArtifactApi artifacts,
        WorkflowApiService workflows,
        IReportDataAuthorizer authorizer,
        ReportLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(workflows);
        ArgumentNullException.ThrowIfNull(authorizer);

        var providers = new List<IReportDataProvider>
        {
            new OperationsSummaryDataProvider(operations, authorizer),
            new ProjectMetadataDataProvider(projects, authorizer),
            new ProjectArtifactDataProvider(projects, artifacts, authorizer),
            new ProjectDeliverableDataProvider(
                projects,
                runs,
                artifacts,
                workflows,
                authorizer),
        };
        foreach (var datasetKey in ReportingOperationsCatalog.DatasetKeys)
        {
            providers.Add(new OperationsDatasetDataProvider(
                operations,
                authorizer,
                datasetKey));
        }

        _registry = new ReportDataProviderRegistry(providers, limits);
    }

    public ReportCatalog Catalog => _registry.Catalog;

    public IReadOnlyList<IReportDataProvider> Providers => _registry.Providers;

    public ReportDataset Resolve(string providerId, ReportProviderRequest request) =>
        _registry.Resolve(providerId, request);
}
