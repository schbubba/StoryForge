using System.Globalization;

namespace StoryForge.Reporting;

public sealed record ReportDocumentBuildInput(
    ReportDefinition Definition,
    ReportTemplate Template,
    string Format,
    string RendererId,
    string RendererVersion,
    string OrganizationLabel,
    string? ProjectLabel,
    DateTimeOffset GeneratedAt,
    DateTimeOffset AsOf,
    string TimeZone,
    string Locale,
    string Sensitivity,
    IReadOnlyDictionary<string, ReportDataset> Datasets,
    IReadOnlyDictionary<string, ReportDocumentAsset>? Assets = null);

/// <summary>
/// Builds the canonical report document model from a published definition,
/// template and projected binding datasets. It never reads source stores.
/// </summary>
public static class ReportDocumentBuilder
{
    public static ReportDocumentModel Build(ReportDocumentBuildInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Definition);
        ArgumentNullException.ThrowIfNull(input.Template);
        ArgumentNullException.ThrowIfNull(input.Datasets);
        var assets = input.Assets
            ?? new Dictionary<string, ReportDocumentAsset>(StringComparer.Ordinal);
        var usedAssets = new SortedDictionary<string, ReportDocumentAsset>(StringComparer.Ordinal);
        var sections = new List<ReportDocumentBlock>();
        foreach (var section in input.Definition.Sections)
        {
            sections.Add(BuildBlock(input, section, assets, usedAssets));
        }

        if (!string.IsNullOrWhiteSpace(input.Template.LogoAssetId))
        {
            if (!assets.TryGetValue(input.Template.LogoAssetId, out var logo))
            {
                throw Invalid("report.document.asset-missing");
            }

            usedAssets[logo.Id] = logo;
        }

        var model = new ReportDocumentModel(
            ReportingSchemaVersions.DocumentModel,
            new ReportDocumentMetadata(
                input.Definition.Title,
                input.Template.Title,
                input.OrganizationLabel,
                input.ProjectLabel,
                input.GeneratedAt,
                input.AsOf,
                input.TimeZone,
                input.Locale,
                input.Definition.ReportKey,
                input.Definition.Version,
                input.Template.TemplateKey,
                input.Template.Version,
                input.RendererId,
                input.RendererVersion,
                input.Format,
                input.Sensitivity),
            sections,
            usedAssets.Values.ToArray());
        return ReportDocumentValidator.Validate(model);
    }

    private static ReportDocumentBlock BuildBlock(
        ReportDocumentBuildInput input,
        ReportSectionDefinition section,
        IReadOnlyDictionary<string, ReportDocumentAsset> assets,
        IDictionary<string, ReportDocumentAsset> usedAssets)
    {
        var binding = ResolveBinding(input.Definition, section);
        return section.Kind switch
        {
            ReportBlockKinds.Heading => new ReportHeadingBlock(section.Text!),
            ReportBlockKinds.Paragraph => new ReportParagraphBlock(section.Text!),
            ReportBlockKinds.KeyValue => KeyValue(section, RequireDataset(input, binding)),
            ReportBlockKinds.Metrics => Metrics(section, RequireDataset(input, binding)),
            ReportBlockKinds.Table => Table(section, RequireDataset(input, binding)),
            ReportBlockKinds.Image => Image(section, assets, usedAssets),
            ReportBlockKinds.PageBreak => new ReportPageBreakBlock(),
            ReportBlockKinds.Lineage => Lineage(section, input.Datasets),
            ReportBlockKinds.Chart => Chart(section, RequireDataset(input, binding)),
            _ => throw Invalid("report.block.unknown"),
        };
    }

    private static ReportBinding? ResolveBinding(
        ReportDefinition definition,
        ReportSectionDefinition section) =>
        section.BindingId is null
            ? null
            : definition.Bindings.FirstOrDefault(binding =>
                string.Equals(binding.Id, section.BindingId, StringComparison.Ordinal));

    private static ReportDataset RequireDataset(
        ReportDocumentBuildInput input,
        ReportBinding? binding)
    {
        if (binding is null
            || !input.Datasets.TryGetValue(binding.Id, out var dataset))
        {
            throw Invalid(ReportingErrorCodes.BindingNotFound);
        }

        return dataset;
    }

    private static ReportKeyValueBlock KeyValue(
        ReportSectionDefinition section,
        ReportDataset dataset)
    {
        var fields = section.Columns!;
        var items = new List<ReportKeyValueItem>(fields.Count);
        foreach (var name in fields)
        {
            var index = ColumnIndex(dataset, name);
            var column = dataset.Columns[index];
            items.Add(new ReportKeyValueItem(
                name,
                column.Label,
                dataset.Rows.Count == 0
                    ? string.Empty
                    : FormatValue(dataset.Rows[0].Cells[index])));
        }

        return new ReportKeyValueBlock(section.Title, items);
    }

    private static ReportMetricsBlock Metrics(
        ReportSectionDefinition section,
        ReportDataset dataset)
    {
        var fields = section.Metrics!;
        var metrics = new List<ReportMetricItem>(fields.Count);
        foreach (var name in fields)
        {
            var index = ColumnIndex(dataset, name);
            var column = dataset.Columns[index];
            metrics.Add(new ReportMetricItem(
                name,
                column.Label,
                dataset.Rows.Count == 0
                    ? string.Empty
                    : FormatValue(dataset.Rows[0].Cells[index])));
        }

        return new ReportMetricsBlock(section.Title, metrics);
    }

    private static ReportTableBlock Table(
        ReportSectionDefinition section,
        ReportDataset dataset)
    {
        var fields = section.Columns!;
        var indices = fields.Select(name => ColumnIndex(dataset, name)).ToArray();
        var columns = indices
            .Select(index =>
            {
                var column = dataset.Columns[index];
                return new ReportTableColumn(
                    column.Name,
                    column.Label,
                    column.ValueType,
                    IsNumeric(column.ValueType)
                        ? ReportTextAlignments.Right
                        : ReportTextAlignments.Left);
            })
            .ToArray();
        var rows = dataset.Rows
            .Take(ReportingLimits.MaxRowsPerTable)
            .Select(row => new ReportTableRow(
                indices.Select(index => row.Cells[index]).ToArray()))
            .ToArray();
        return new ReportTableBlock(
            section.Title,
            columns,
            rows,
            dataset.TotalRowCount,
            dataset.Truncated || rows.Length < dataset.TotalRowCount);
    }

    private static ReportImageBlock Image(
        ReportSectionDefinition section,
        IReadOnlyDictionary<string, ReportDocumentAsset> assets,
        IDictionary<string, ReportDocumentAsset> usedAssets)
    {
        var assetId = section.Asset!;
        if (!assets.TryGetValue(assetId, out var asset))
        {
            throw Invalid("report.document.asset-missing");
        }

        usedAssets[assetId] = asset;
        return new ReportImageBlock(assetId, section.AltText!);
    }

    private static ReportLineageBlock Lineage(
        ReportSectionDefinition section,
        IReadOnlyDictionary<string, ReportDataset> datasets)
    {
        var entries = new List<ReportLineageEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dataset in datasets.Values)
        {
            foreach (var source in dataset.SourceReferences)
            {
                var key = $"{source.SourceType}:{source.SourceId}:{source.SourceVersion}";
                if (!seen.Add(key))
                {
                    continue;
                }

                entries.Add(new ReportLineageEntry(
                    source.SourceType,
                    source.SourceId,
                    source.SourceVersion,
                    source.ProviderId,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{source.RowCount} rows at {source.AsOf:yyyy-MM-ddTHH:mm:ssZ}")));
                if (entries.Count >= 100)
                {
                    break;
                }
            }

            if (entries.Count >= 100)
            {
                break;
            }
        }

        if (entries.Count == 0)
        {
            entries.Add(new ReportLineageEntry(
                "report",
                "report",
                null,
                section.Title ?? "Report",
                "No source references"));
        }

        return new ReportLineageBlock(section.Title ?? "Lineage", entries);
    }

    private static ReportChartBlock Chart(
        ReportSectionDefinition section,
        ReportDataset dataset)
    {
        var metricNames = section.Metrics!;
        var labelIndex = -1;
        for (var index = 0; index < dataset.Columns.Count; index++)
        {
            var candidate = dataset.Columns[index];
            if (!metricNames.Contains(candidate.Name, StringComparer.Ordinal)
                && !IsNumeric(candidate.ValueType))
            {
                labelIndex = index;
                break;
            }
        }

        var labelColumn = labelIndex < 0 ? null : dataset.Columns[labelIndex];
        var series = new List<ReportChartSeries>(metricNames.Count);
        foreach (var metricName in metricNames)
        {
            var index = ColumnIndex(dataset, metricName);
            var column = dataset.Columns[index];
            var points = dataset.Rows
                .Take(1000)
                .Select((row, rowIndex) => new ReportChartPoint(
                    labelColumn is null || rowIndex >= row.Cells.Count
                        ? rowIndex.ToString(CultureInfo.InvariantCulture)
                        : FormatValue(row.Cells[labelIndex]),
                    row.Cells[index].Type is ReportValueTypes.Number or ReportValueTypes.Integer
                        ? row.Cells[index].Number
                        : null))
                .ToArray();
            series.Add(new ReportChartSeries(column.Label, points));
        }

        return new ReportChartBlock(
            section.Title ?? "Chart",
            section.ChartKind!,
            series);
    }

    private static int ColumnIndex(ReportDataset dataset, string name)
    {
        for (var index = 0; index < dataset.Columns.Count; index++)
        {
            if (string.Equals(dataset.Columns[index].Name, name, StringComparison.Ordinal))
            {
                return index;
            }
        }

        throw Invalid(ReportingErrorCodes.FieldNotAllowed);
    }

    private static bool IsNumeric(string valueType) =>
        valueType is ReportValueTypes.Number or ReportValueTypes.Integer;

    private static string FormatValue(ReportValue value) => value.Type switch
    {
        ReportValueTypes.Null => string.Empty,
        ReportValueTypes.Text => value.Text ?? string.Empty,
        ReportValueTypes.Number => value.Number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        ReportValueTypes.Integer => value.Number?.ToString("0", CultureInfo.InvariantCulture) ?? string.Empty,
        ReportValueTypes.Boolean => value.Boolean is null ? string.Empty : value.Boolean.Value ? "true" : "false",
        ReportValueTypes.Date => value.Timestamp?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
        ReportValueTypes.DateTime => value.Timestamp?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) ?? string.Empty,
        _ => string.Empty,
    };

    private static ReportingValidationException Invalid(string code) =>
        new(ReportingErrorContract.ProblemFor(code).Message, code);
}
