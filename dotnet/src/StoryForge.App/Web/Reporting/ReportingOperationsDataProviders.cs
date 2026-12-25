using StoryForge.Operations;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

internal sealed class OperationsSummaryDataProvider : IReportDataProvider
{
    private readonly OperationsStore _operations;
    private readonly IReportDataAuthorizer _authorizer;

    public OperationsSummaryDataProvider(
        OperationsStore operations,
        IReportDataAuthorizer authorizer)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(authorizer);
        _operations = operations;
        _authorizer = authorizer;
    }

    public string ProviderId => ReportingOperationsCatalog.SummaryProviderId;

    public ReportDatasetDescriptor Descriptor => ReportingOperationsCatalog.Summary;

    public ReportDataset Resolve(ReportProviderRequest request)
    {
        _authorizer.DemandOrganization(request.OrganizationId);
        ReportDataProviderParameters.RejectUnknown(request);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZone);
        var asOf = request.AsOf.ToUniversalTime();
        var localDate = TimeZoneInfo.ConvertTime(asOf, zone).Date;
        var dayStart = LocalMidnightUtc(localDate, zone);
        var dayEnd = LocalMidnightUtc(localDate.AddDays(1), zone);
        OperationsPhase7Metrics metrics;
        try
        {
            metrics = _operations.GetPhase7Metrics(
                request.OrganizationId,
                asOf,
                dayStart,
                dayEnd);
        }
        catch (Exception exception) when (exception is OperationsException or ArgumentException)
        {
            throw ProviderFailed();
        }

        var rows = new List<IReadOnlyDictionary<string, object?>>();
        void Add(
            string group,
            string key,
            string label,
            int primary,
            int? secondary = null,
            int? tertiary = null)
        {
            rows.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["group"] = group,
                ["key"] = key,
                ["label"] = label,
                ["primary_value"] = primary,
                ["secondary_value"] = secondary,
                ["tertiary_value"] = tertiary,
                ["time_zone"] = request.TimeZone,
            });
        }

        var counts = metrics.Counts;
        Add("counts", "due_today", "Due today", counts.DueToday);
        Add("counts", "overdue_work_items", "Overdue work items", counts.OverdueWorkItems);
        Add("counts", "open_work_items", "Open work items", counts.OpenWorkItems);
        Add("counts", "at_risk_commitments", "At-risk commitments", counts.AtRiskCommitments);
        Add("counts", "breached_commitments", "Breached commitments", counts.BreachedCommitments);
        Add("counts", "waiting_decisions", "Waiting decisions", counts.WaitingDecisions);
        Add("counts", "failed_rule_runs", "Failed rule runs", counts.FailedRuleRuns);
        Add(
            "counts",
            "failed_integration_actions",
            "Failed integration actions",
            counts.FailedIntegrationActions);
        Add(
            "counts",
            "reservation_conflicts",
            "Reservation conflicts",
            counts.ReservationConflicts);
        Add("counts", "unclaimed_queue_work", "Unclaimed queue work", counts.UnclaimedQueueWork);
        Add("counts", "failed_linked_runs", "Failed linked runs", counts.FailedLinkedRuns);
        foreach (var aging in metrics.Aging)
        {
            Add("aging", aging.Bucket, aging.Bucket, aging.OpenWorkItems, aging.OverdueWorkItems);
        }

        foreach (var queue in metrics.ByQueue)
        {
            Add(
                "queue",
                queue.QueueId,
                string.IsNullOrWhiteSpace(queue.Name) ? queue.QueueId : queue.Name,
                queue.OpenWorkItems,
                queue.OverdueWorkItems,
                queue.WaitingDecisions);
        }

        var limit = request.RowLimit ?? Descriptor.DefaultRowLimit;
        var page = rows.Take(limit).ToArray();
        var source = new ReportSourceReference(
            "operations",
            request.OrganizationId,
            "phase7-summary",
            ProviderId,
            request.AsOf,
            page.Length);
        return ReportDatasetProjector.Project(
            Descriptor,
            page,
            rows.Count,
            page.Length < rows.Count,
            request,
            [source]);
    }

    private static DateTimeOffset LocalMidnightUtc(DateTime localDate, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(localDate, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(unspecified))
        {
            return new DateTimeOffset(
                TimeZoneInfo.ConvertTimeToUtc(unspecified.AddHours(1), zone));
        }

        if (zone.IsAmbiguousTime(unspecified))
        {
            var offset = zone.GetAmbiguousTimeOffsets(unspecified).Max();
            return new DateTimeOffset(unspecified, offset).ToUniversalTime();
        }

        return new DateTimeOffset(
            TimeZoneInfo.ConvertTimeToUtc(unspecified, zone)).ToUniversalTime();
    }

    private static ReportingValidationException ProviderFailed() =>
        new(
            ReportingErrorContract.ProblemFor(ReportingErrorCodes.RequestFailed).Message,
            ReportingErrorCodes.RequestFailed);
}

internal sealed class OperationsDatasetDataProvider : IReportDataProvider
{
    private readonly OperationsStore _operations;
    private readonly IReportDataAuthorizer _authorizer;
    private readonly string _datasetKey;
    private readonly ReportDatasetDescriptor _descriptor;

    public OperationsDatasetDataProvider(
        OperationsStore operations,
        IReportDataAuthorizer authorizer,
        string datasetKey)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(authorizer);
        if (!ReportingOperationsCatalog.DatasetKeys.Contains(datasetKey, StringComparer.Ordinal))
        {
            throw new ArgumentException("Unknown operations dataset.", nameof(datasetKey));
        }

        _operations = operations;
        _authorizer = authorizer;
        _datasetKey = datasetKey;
        _descriptor = ReportingOperationsCatalog.Dataset(datasetKey);
    }

    public string ProviderId => _descriptor.Id;

    public ReportDatasetDescriptor Descriptor => _descriptor;

    public ReportDataset Resolve(ReportProviderRequest request)
    {
        _authorizer.DemandOrganization(request.OrganizationId);
        ReportDataProviderParameters.RejectUnknown(request, "from", "to");
        var from = ReportDataProviderParameters.OptionalTimestamp(request, "from");
        var to = ReportDataProviderParameters.OptionalTimestamp(request, "to");
        if (from is not null && to is not null && to <= from)
        {
            throw new ReportingValidationException(
                ReportingErrorContract.ProblemFor(ReportingErrorCodes.ValidationFailed).Message,
                ReportingErrorCodes.ValidationFailed);
        }

        var limit = request.RowLimit ?? Descriptor.DefaultRowLimit;
        OperationsExportData data;
        try
        {
            data = _operations.ExportPhase7Rows(
                request.OrganizationId,
                _datasetKey,
                from,
                to,
                limit);
        }
        catch (Exception exception) when (exception is OperationsException or ArgumentException)
        {
            throw ProviderFailed();
        }

        var total = data.Truncated ? data.Rows.Count + 1 : data.Rows.Count;
        var source = new ReportSourceReference(
            "operations",
            request.OrganizationId,
            _datasetKey,
            ProviderId,
            request.AsOf,
            data.Rows.Count);
        return ReportDatasetProjector.Project(
            Descriptor,
            data.Rows,
            total,
            data.Truncated,
            request,
            [source]);
    }

    private static ReportingValidationException ProviderFailed() =>
        new(
            ReportingErrorContract.ProblemFor(ReportingErrorCodes.RequestFailed).Message,
            ReportingErrorCodes.RequestFailed);
}
