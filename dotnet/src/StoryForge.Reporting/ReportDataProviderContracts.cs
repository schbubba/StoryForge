namespace StoryForge.Reporting;

/// <summary>
/// One provider resolution request. The organization and project ids are the
/// caller's already-authorized scope; providers still verify owner scope and
/// field access before returning data.
/// </summary>
public sealed record ReportProviderRequest(
    string OrganizationId,
    string? ProjectId,
    DateTimeOffset AsOf,
    string TimeZone,
    IReadOnlyDictionary<string, string?>? Parameters = null,
    int? RowLimit = null,
    IReadOnlySet<string>? GrantedConfidentialFields = null)
{
    public IReadOnlyDictionary<string, string?> SafeParameters =>
        Parameters ?? EmptyParameters;

    private static readonly IReadOnlyDictionary<string, string?> EmptyParameters =
        new Dictionary<string, string?>(StringComparer.Ordinal);
}

/// <summary>One server-side reporting provider that builds a bounded typed dataset.</summary>
public interface IReportDataProvider
{
    string ProviderId { get; }

    ReportDatasetDescriptor Descriptor { get; }

    ReportDataset Resolve(ReportProviderRequest request);
}

/// <summary>
/// Host-owned caller authority boundary. R5 adapters call this before reading
/// source stores; R11 supplies the authenticated caller's implementation.
/// </summary>
public interface IReportDataAuthorizer
{
    void DemandOrganization(string organizationId);

    void DemandProject(string organizationId, string projectId);
}
