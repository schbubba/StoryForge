namespace StoryForge.Reporting;

/// <summary>
/// Validated registry of server-side data providers. It validates provider
/// metadata, request limits, field projection, sensitivity and typed output.
/// </summary>
public sealed class ReportDataProviderRegistry
{
    private readonly Dictionary<string, IReportDataProvider> _providers;
    private readonly ReportLimits _limits;

    public ReportDataProviderRegistry(
        IEnumerable<IReportDataProvider> providers,
        ReportLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _limits = ReportCatalogValidator.ValidateLimits(limits);
        _providers = new Dictionary<string, IReportDataProvider>(StringComparer.Ordinal);
        var descriptors = new List<ReportDatasetDescriptor>();
        foreach (var provider in providers)
        {
            if (provider is null)
            {
                throw new ReportingValidationException(
                    "A report provider is not valid.",
                    ReportingErrorCodes.ValidationFailed);
            }

            if (!ReportingIdentifiers.IsValid(provider.ProviderId)
                || provider.Descriptor is null
                || !string.Equals(provider.Descriptor.Id, provider.ProviderId, StringComparison.Ordinal))
            {
                throw new ReportingValidationException(
                    "A report provider is not valid.",
                    ReportingErrorCodes.ValidationFailed);
            }

            if (!_providers.TryAdd(provider.ProviderId, provider))
            {
                throw new ReportingValidationException(
                    "A report provider is not valid.",
                    ReportingErrorCodes.ValidationFailed);
            }

            descriptors.Add(provider.Descriptor);
        }

        if (descriptors.Count == 0)
        {
            throw new ReportingValidationException(
                "The report catalog is not valid.",
                "report.catalog.invalid");
        }

        Catalog = ReportCatalogValidator.Validate(new ReportCatalog(
            descriptors,
            ReportBlockKinds.All,
            _limits));
    }

    public ReportCatalog Catalog { get; }

    public IReadOnlyList<IReportDataProvider> Providers => _providers.Values.ToArray();

    public ReportDataset Resolve(string providerId, ReportProviderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(providerId)
            || !_providers.TryGetValue(providerId, out var provider))
        {
            throw new ReportingValidationException(
                "A requested report binding was not found.",
                ReportingErrorCodes.BindingNotFound);
        }

        var normalized = Normalize(request, provider);
        ReportDataset dataset;
        try
        {
            dataset = provider.Resolve(normalized);
        }
        catch (ReportingException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new ReportingValidationException(
                "The report request failed.",
                ReportingErrorCodes.RequestFailed);
        }

        ValidateDataset(dataset, provider, normalized);
        return dataset;
    }

    private ReportProviderRequest Normalize(
        ReportProviderRequest request,
        IReportDataProvider provider)
    {
        if (!ReportingIdentifiers.IsValid(request.OrganizationId)
            || (request.ProjectId is not null && !ReportingIdentifiers.IsValid(request.ProjectId)))
        {
            throw InvalidRequest();
        }

        if (request.AsOf == default)
        {
            throw InvalidRequest();
        }

        if (string.IsNullOrWhiteSpace(request.TimeZone))
        {
            throw InvalidRequest();
        }

        var timeZone = ReportValidationHelpers.RequireTimeZone(request.TimeZone, "timeZone");
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _))
        {
            throw InvalidRequest();
        }

        var parameters = request.Parameters
            ?? new Dictionary<string, string?>(StringComparer.Ordinal);
        if (parameters.Count > 20)
        {
            throw InvalidRequest();
        }

        foreach (var (key, value) in parameters)
        {
            if (!ReportingIdentifiers.IsValid(key))
            {
                throw InvalidRequest();
            }

            if (value is not null)
            {
                ReportValidationHelpers.OptionalText(value, 500, "request parameter");
            }
        }

        if (request.GrantedConfidentialFields is not null)
        {
            if (request.GrantedConfidentialFields.Count > 100)
            {
                throw InvalidRequest();
            }

            foreach (var field in request.GrantedConfidentialFields)
            {
                if (!ReportingIdentifiers.IsValid(field))
                {
                    throw InvalidRequest();
                }
            }
        }

        var descriptor = provider.Descriptor;
        var maxRows = Math.Min(
            descriptor.MaxRowLimit,
            _limits.MaxRowsPerTable);
        var defaultRows = Math.Min(descriptor.DefaultRowLimit, maxRows);
        var rowLimit = request.RowLimit ?? defaultRows;
        if (rowLimit < 1 || rowLimit > maxRows)
        {
            throw new ReportingValidationException(
                "The report request exceeds an approved limit.",
                ReportingErrorCodes.LimitExceeded);
        }

        return request with
        {
            TimeZone = timeZone,
            Parameters = parameters,
            RowLimit = rowLimit,
        };
    }

    private void ValidateDataset(
        ReportDataset? dataset,
        IReportDataProvider provider,
        ReportProviderRequest request)
    {
        if (dataset is null
            || !string.Equals(dataset.DatasetId, provider.ProviderId, StringComparison.Ordinal)
            || !string.Equals(dataset.ProviderId, provider.ProviderId, StringComparison.Ordinal))
        {
            throw ProviderFailed();
        }

        try
        {
            ReportDatasetValidator.Validate(dataset, _limits);
        }
        catch (ReportingValidationException exception)
            when (string.Equals(
                exception.Code,
                "report.field.not_allowed",
                StringComparison.Ordinal)
                || string.Equals(
                    exception.Code,
                    ReportingErrorCodes.FieldNotAllowed,
                    StringComparison.Ordinal))
        {
            throw FieldNotAllowed();
        }

        var allowed = ReportDatasetProjector
            .AllowedFields(provider.Descriptor, request.GrantedConfidentialFields)
            .ToDictionary(field => field.Name, StringComparer.Ordinal);
        if (dataset.Columns.Count != allowed.Count)
        {
            foreach (var column in dataset.Columns)
            {
                if (!allowed.ContainsKey(column.Name))
                {
                    throw FieldNotAllowed();
                }
            }

            throw ProviderFailed();
        }

        foreach (var column in dataset.Columns)
        {
            if (!allowed.TryGetValue(column.Name, out var field)
                || !string.Equals(column.ValueType, field.ValueType, StringComparison.Ordinal)
                || !string.Equals(column.Sensitivity, field.Sensitivity, StringComparison.Ordinal))
            {
                throw FieldNotAllowed();
            }
        }

        var rowLimit = request.RowLimit ?? provider.Descriptor.DefaultRowLimit;
        if (dataset.ReturnedRowCount > rowLimit
            || dataset.Rows.Count > rowLimit
            || dataset.AsOf != request.AsOf
            || !string.Equals(dataset.TimeZone, request.TimeZone, StringComparison.Ordinal)
            || dataset.SourceReferences.Any(reference =>
                !string.Equals(reference.ProviderId, provider.ProviderId, StringComparison.Ordinal)
                || reference.AsOf != request.AsOf))
        {
            throw ProviderFailed();
        }
    }

    private static ReportingValidationException InvalidRequest() =>
        new(
            "The report request is not valid.",
            ReportingErrorCodes.ValidationFailed);

    private static ReportingValidationException FieldNotAllowed() =>
        new(
            "A requested report field is not allowed.",
            ReportingErrorCodes.FieldNotAllowed);

    private static ReportingValidationException ProviderFailed() =>
        new(
            "The report request failed.",
            ReportingErrorCodes.RequestFailed);
}
