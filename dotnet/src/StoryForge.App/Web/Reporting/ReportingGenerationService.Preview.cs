using System.Globalization;
using StoryForge.App.Security;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

internal sealed partial class ReportingGenerationService
{
    private const int PreviewRowLimit = 25;

    public ReportPreviewResponseDto Preview(
        RbacPrincipal principal,
        string organizationId,
        string? projectId,
        ReportPreviewRequestDto? body)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (body is null)
        {
            throw Validation("report.request.invalid");
        }

        var project = RequireRequestScope(principal, organizationId, projectId);
        organizationId = project is null
            ? organizationId
            : RbacService.EffectiveOrganizationId(project);
        var definition = RequireDefinition(
            organizationId,
            body.ReportKey,
            body.DefinitionVersion);
        var template = RequireTemplate(
            organizationId,
            body.TemplateKey,
            body.TemplateVersion);
        ValidatePinnedVersions(definition, template);
        ValidateScope(definition, projectId);
        var parameters = ReportGenerationRequestValidator.ValidateParameters(
            definition,
            body.Parameters);
        var timeZone = ValidateTimeZone(body.TimeZone);
        var locale = ValidateLocale(body.Locale);
        var asOf = (body.AsOf ?? _utcNow()).ToUniversalTime();
        var referencedFields = ReferencedFields(definition);
        var catalog = ReportCatalogDefaults.Create();
        var providers = _providersFactory(principal);
        var datasets = new List<ReportPreviewDatasetDto>();
        var warnings = new List<string>();
        foreach (var binding in definition.Bindings
                     .Where(item => referencedFields.ContainsKey(item.Id))
                     .OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            var fields = referencedFields[binding.Id];
            if (fields.Count == 0)
            {
                continue;
            }

            var providerParameters = ResolveProviderParameters(
                binding.Parameters,
                parameters);
            var dataset = providers.Resolve(
                binding.Provider,
                new ReportProviderRequest(
                    organizationId,
                    projectId,
                    asOf,
                    timeZone,
                    providerParameters,
                    PreviewRowLimit));
            var previewColumns = new List<ReportPreviewColumnDto>();
            var keptIndexes = new List<int>();
            for (var index = 0; index < dataset.Columns.Count; index++)
            {
                var column = dataset.Columns[index];
                if (!fields.Contains(column.Name))
                {
                    continue;
                }

                keptIndexes.Add(index);
                previewColumns.Add(new ReportPreviewColumnDto(
                    column.Name,
                    column.Label,
                    column.ValueType,
                    column.Sensitivity,
                    IsRedacted(column.Sensitivity)));
            }

            if (previewColumns.Count == 0)
            {
                continue;
            }

            var rows = dataset.Rows
                .Select(row => keptIndexes
                    .Select((cellIndex, columnIndex) => PreviewCell(
                        cellIndex < row.Cells.Count ? row.Cells[cellIndex] : null,
                        previewColumns[columnIndex].Redacted))
                    .ToArray())
                .ToArray();
            if (dataset.Truncated)
            {
                warnings.Add(
                    $"Preview for binding '{binding.Id}' is limited to {PreviewRowLimit} rows.");
            }

            if (previewColumns.Any(column => column.Redacted))
            {
                warnings.Add(
                    $"Sensitive fields are redacted in the preview for binding '{binding.Id}'.");
            }

            datasets.Add(new ReportPreviewDatasetDto(
                binding.Id,
                binding.Provider,
                catalog.FindDataset(binding.Provider)?.Label ?? binding.Provider,
                dataset.TotalRowCount,
                dataset.ReturnedRowCount,
                dataset.Truncated,
                PreviewRowLimit,
                previewColumns,
                rows));
        }

        return new ReportPreviewResponseDto(
            definition.ReportKey,
            definition.Version,
            template.TemplateKey,
            template.Version,
            definition.Scope.Kind,
            projectId,
            asOf,
            timeZone,
            locale,
            definition.Sensitivity,
            datasets,
            warnings);
    }

    private static Dictionary<string, HashSet<string>> ReferencedFields(
        ReportDefinition definition)
    {
        var fields = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var section in definition.Sections)
        {
            if (string.IsNullOrWhiteSpace(section.BindingId))
            {
                continue;
            }

            if (!fields.TryGetValue(section.BindingId, out var names))
            {
                names = new HashSet<string>(StringComparer.Ordinal);
                fields[section.BindingId] = names;
            }

            if (section.Columns is not null)
            {
                names.UnionWith(section.Columns);
            }

            if (section.Metrics is not null)
            {
                names.UnionWith(section.Metrics);
            }
        }

        return fields;
    }

    private static Dictionary<string, string?> ResolveProviderParameters(
        IReadOnlyDictionary<string, string?> bindingParameters,
        IReadOnlyDictionary<string, string?> requestParameters)
    {
        var resolved = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in bindingParameters)
        {
            string? providerValue = value;
            if (value is not null
                && value.StartsWith("param.", StringComparison.Ordinal))
            {
                requestParameters.TryGetValue(value["param.".Length..], out providerValue);
                if (providerValue is null)
                {
                    continue;
                }
            }

            resolved[key] = providerValue;
        }

        return resolved;
    }

    private static bool IsRedacted(string? sensitivity) =>
        string.Equals(sensitivity, ReportSensitivities.Confidential, StringComparison.Ordinal)
        || string.Equals(sensitivity, ReportSensitivities.Restricted, StringComparison.Ordinal);

    private static string? PreviewCell(ReportValue? value, bool redacted)
    {
        if (redacted || value is null)
        {
            return null;
        }

        return value.Type switch
        {
            ReportValueTypes.Text => value.Text,
            ReportValueTypes.Number or ReportValueTypes.Integer =>
                value.Number?.ToString(CultureInfo.InvariantCulture),
            ReportValueTypes.Boolean => value.Boolean is null
                ? null
                : value.Boolean.Value ? "true" : "false",
            ReportValueTypes.Date or ReportValueTypes.DateTime =>
                value.Timestamp?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            _ => null,
        };
    }
}

