namespace StoryForge.Reporting;

/// <summary>Validates the canonical document model and renderer-independent blocks.</summary>
public static class ReportDocumentValidator
{
    public const string InvalidCode = "report.document.invalid";

    private static readonly IReadOnlySet<string> AssetMediaTypes = new HashSet<string>(
        ["image/png", "image/jpeg", "image/webp"],
        StringComparer.Ordinal);

    public static ReportDocumentModel Validate(
        ReportDocumentModel model,
        ReportLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        var effectiveLimits = ReportCatalogValidator.ValidateLimits(limits);

        if (!string.Equals(
                model.SchemaVersion,
                ReportingSchemaVersions.DocumentModel,
                StringComparison.Ordinal))
        {
            throw Invalid("schemaVersion is not the approved document model schema version.", "report.version.invalid");
        }

        if (model.Metadata is null)
        {
            throw Invalid("metadata is required.", InvalidCode);
        }

        ValidateMetadata(model.Metadata);

        var assetIds = new HashSet<string>(StringComparer.Ordinal);
        if (model.Assets is null)
        {
            throw Invalid("assets must be a list.", InvalidCode);
        }

        if (model.Assets.Count > effectiveLimits.MaxAssets)
        {
            throw Invalid(
                $"Document contains more than {effectiveLimits.MaxAssets} assets.",
                "report.limit.exceeded");
        }

        foreach (var asset in model.Assets)
        {
            if (asset is null)
            {
                throw Invalid("assets must not contain null entries.", InvalidCode);
            }

            var id = ReportingIdentifiers.Validate(asset.Id, "asset.id", InvalidCode);
            if (!assetIds.Add(id))
            {
                throw Invalid($"Asset '{id}' is declared more than once.", InvalidCode);
            }

            if (!AssetMediaTypes.Contains(asset.MediaType ?? string.Empty))
            {
                throw Invalid($"Asset '{id}' has an unsupported media type.", InvalidCode);
            }

            ReportValidationHelpers.RequireText(
                asset.AltText,
                200,
                $"asset '{id}' altText",
                InvalidCode,
                plain: true);
            if (asset.Content is null
                || asset.Content.Length == 0
                || asset.Content.Length > effectiveLimits.MaxAssetBytes)
            {
                throw Invalid(
                    $"Asset '{id}' content must be between 1 and {effectiveLimits.MaxAssetBytes} bytes.",
                    "report.limit.exceeded");
            }
        }

        if (model.Sections is null
            || model.Sections.Count == 0
            || model.Sections.Count > effectiveLimits.MaxSections)
        {
            throw Invalid(
                $"sections must contain 1 to {effectiveLimits.MaxSections} entries.",
                InvalidCode);
        }

        foreach (var section in model.Sections)
        {
            if (section is null)
            {
                throw Invalid("sections must not contain null entries.", InvalidCode);
            }

            ValidateBlock(section, effectiveLimits, assetIds);
        }

        return model;
    }

    private static void ValidateMetadata(ReportDocumentMetadata metadata)
    {
        ReportValidationHelpers.RequireText(
            metadata.Title,
            ReportingLimits.MaxTitleLength,
            "metadata.title",
            InvalidCode);
        ReportValidationHelpers.OptionalText(
            metadata.Subtitle,
            ReportingLimits.MaxTitleLength,
            "metadata.subtitle",
            InvalidCode);
        ReportValidationHelpers.RequireText(
            metadata.OrganizationLabel,
            200,
            "metadata.organizationLabel",
            InvalidCode);
        ReportValidationHelpers.OptionalText(
            metadata.ProjectLabel,
            200,
            "metadata.projectLabel",
            InvalidCode);
        if (metadata.GeneratedAt == default || metadata.AsOf == default)
        {
            throw Invalid("metadata generatedAt and asOf are required.", InvalidCode);
        }

        ReportValidationHelpers.RequireTimeZone(metadata.TimeZone, "metadata.timeZone");
        ReportValidationHelpers.RequireLocale(metadata.Locale, "metadata.locale");
        ReportingIdentifiers.Validate(metadata.ReportKey, "metadata.reportKey");
        ReportingIdentifiers.ValidateVersion(metadata.ReportVersion, "metadata.reportVersion");
        ReportingIdentifiers.Validate(metadata.TemplateKey, "metadata.templateKey");
        ReportingIdentifiers.ValidateVersion(metadata.TemplateVersion, "metadata.templateVersion");
        ReportingIdentifiers.Validate(metadata.RendererId, "metadata.rendererId");
        ReportingIdentifiers.ValidateVersionToken(
            metadata.RendererVersion,
            "metadata.rendererVersion");
        if (!ReportFormats.IsValid(metadata.Format))
        {
            throw Invalid($"Unsupported metadata format '{metadata.Format}'.", "report.format.invalid");
        }

        if (!ReportSensitivities.IsValid(metadata.Sensitivity))
        {
            throw Invalid("metadata sensitivity is invalid.", InvalidCode);
        }
    }

    private static void ValidateBlock(
        ReportDocumentBlock block,
        ReportLimits limits,
        IReadOnlySet<string> assetIds)
    {
        switch (block)
        {
            case ReportHeadingBlock heading:
                ReportValidationHelpers.RequireDataText(
                    heading.Text,
                    500,
                    "heading text",
                    InvalidCode);
                if (heading.Level is < 1 or > 6)
                {
                    throw Invalid("heading level must be between 1 and 6.", InvalidCode);
                }

                break;
            case ReportParagraphBlock paragraph:
                ReportValidationHelpers.RequireDataText(
                    paragraph.Text,
                    ReportingLimits.MaxTextLength,
                    "paragraph text",
                    InvalidCode);
                break;
            case ReportKeyValueBlock keyValue:
                ValidateBlockTitle(keyValue.Title);
                ValidateKeyValueItems(keyValue.Items);
                break;
            case ReportMetricsBlock metrics:
                ValidateBlockTitle(metrics.Title);
                ValidateMetrics(metrics.Metrics);
                break;
            case ReportTableBlock table:
                ValidateBlockTitle(table.Title);
                ValidateTable(table, limits);
                break;
            case ReportImageBlock image:
                ReportingIdentifiers.Validate(image.AssetId, "image.assetId", InvalidCode);
                if (!assetIds.Contains(image.AssetId))
                {
                    throw Invalid($"Image block references unknown asset '{image.AssetId}'.", InvalidCode);
                }

                ReportValidationHelpers.RequireText(
                    image.AltText,
                    200,
                    "image altText",
                    InvalidCode,
                    plain: true);
                ReportValidationHelpers.OptionalText(
                    image.Caption,
                    200,
                    "image caption",
                    InvalidCode);
                break;
            case ReportPageBreakBlock _:
                break;
            case ReportLineageBlock lineage:
                ValidateBlockTitle(lineage.Title);
                ValidateLineage(lineage.Entries);
                break;
            case ReportChartBlock chart:
                ValidateBlockTitle(chart.Title);
                ValidateChart(chart);
                break;
            default:
                if (ReportBlockKinds.IsKnown(block.Kind))
                {
                    throw Invalid(
                        $"Block kind '{block.Kind}' requires its supported payload type.",
                        InvalidCode);
                }

                throw Invalid($"Unsupported block kind '{block.Kind}'.", "report.block.unknown");
        }
    }

    private static void ValidateBlockTitle(string? title)
    {
        ReportValidationHelpers.OptionalText(
            title,
            ReportingLimits.MaxTitleLength,
            "block title",
            InvalidCode);
    }

    private static void ValidateKeyValueItems(IReadOnlyList<ReportKeyValueItem>? items)
    {
        if (items is null || items.Count == 0 || items.Count > 100)
        {
            throw Invalid("keyValue items must contain 1 to 100 entries.", InvalidCode);
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null)
            {
                throw Invalid("keyValue items must not contain null entries.", InvalidCode);
            }

            var key = ReportingIdentifiers.Validate(item.Key, "keyValue.key", InvalidCode);
            if (!keys.Add(key))
            {
                throw Invalid($"keyValue key '{key}' is duplicated.", InvalidCode);
            }

            ReportValidationHelpers.RequireText(item.Label, 200, "keyValue.label", InvalidCode);
            ReportValidationHelpers.RequireDataText(
                item.Value,
                ReportingLimits.MaxTextLength,
                "keyValue.value",
                InvalidCode);
        }
    }

    private static void ValidateMetrics(IReadOnlyList<ReportMetricItem>? metrics)
    {
        if (metrics is null || metrics.Count == 0 || metrics.Count > ReportingLimits.MaxMetrics)
        {
            throw Invalid(
                $"metrics must contain 1 to {ReportingLimits.MaxMetrics} entries.",
                InvalidCode);
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var metric in metrics)
        {
            if (metric is null)
            {
                throw Invalid("metrics must not contain null entries.", InvalidCode);
            }

            var key = ReportingIdentifiers.Validate(metric.Key, "metric.key", InvalidCode);
            if (!keys.Add(key))
            {
                throw Invalid($"Metric key '{key}' is duplicated.", InvalidCode);
            }

            ReportValidationHelpers.RequireText(metric.Label, 200, "metric.label", InvalidCode);
            ReportValidationHelpers.RequireDataText(
                metric.Value,
                ReportingLimits.MaxTextLength,
                "metric.value",
                InvalidCode);
            ReportValidationHelpers.OptionalText(metric.Unit, 50, "metric.unit", InvalidCode);
        }
    }

    private static void ValidateTable(ReportTableBlock table, ReportLimits limits)
    {
        if (table.Columns is null
            || table.Columns.Count == 0
            || table.Columns.Count > ReportingLimits.MaxTableColumns)
        {
            throw Invalid(
                $"table columns must contain 1 to {ReportingLimits.MaxTableColumns} entries.",
                InvalidCode);
        }

        var columns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in table.Columns)
        {
            if (column is null)
            {
                throw Invalid("table columns must not contain null entries.", InvalidCode);
            }

            var name = ReportingIdentifiers.Validate(column.Name, "table column.name", InvalidCode);
            if (!columns.Add(name))
            {
                throw Invalid($"Table column '{name}' is duplicated.", InvalidCode);
            }

            ReportValidationHelpers.RequireText(column.Label, 200, $"table column '{name}' label", InvalidCode);
            if (!ReportValueTypes.IsScalar(column.ValueType))
            {
                throw Invalid($"Table column '{name}' has an unsupported value type.", InvalidCode);
            }

            if (!ReportTextAlignments.IsValid(column.Alignment))
            {
                throw Invalid($"Table column '{name}' has an invalid alignment.", InvalidCode);
            }

            ReportValidationHelpers.OptionalText(
                column.Format,
                64,
                $"table column '{name}' format",
                InvalidCode);
        }

        if (table.Rows is null)
        {
            throw Invalid("table rows must be a list.", InvalidCode);
        }

        if (table.Rows.Count > limits.MaxRowsPerTable)
        {
            throw Invalid(
                $"Table contains more than {limits.MaxRowsPerTable} rows.",
                "report.limit.exceeded");
        }

        if (table.TotalRowCount < table.Rows.Count
            || table.Truncated != (table.Rows.Count < table.TotalRowCount))
        {
            throw Invalid(
                "Table totalRowCount and truncated must describe the returned rows consistently.",
                InvalidCode);
        }

        foreach (var row in table.Rows)
        {
            if (row is null)
            {
                throw Invalid("table rows must not contain null entries.", InvalidCode);
            }

            if (row.Cells is null || row.Cells.Count != table.Columns.Count)
            {
                throw Invalid("Every table row must contain one cell per column.", InvalidCode);
            }

            for (var index = 0; index < row.Cells.Count; index++)
            {
                ReportDatasetValidator.ValidateCellValue(
                    row.Cells[index],
                    table.Columns[index].ValueType,
                    $"table cell '{table.Columns[index].Name}'",
                    InvalidCode);
            }
        }
    }

    private static void ValidateLineage(IReadOnlyList<ReportLineageEntry>? entries)
    {
        if (entries is null || entries.Count == 0)
        {
            throw Invalid("lineage entries must contain at least one entry.", InvalidCode);
        }

        foreach (var entry in entries)
        {
            if (entry is null)
            {
                throw Invalid("lineage entries must not contain null entries.", InvalidCode);
            }

            ReportingIdentifiers.Validate(entry.SourceType, "lineage.sourceType", InvalidCode);
            ReportingIdentifiers.ValidateSourceId(entry.SourceId, "lineage.sourceId", InvalidCode);
            ReportValidationHelpers.OptionalText(
                entry.SourceVersion,
                100,
                "lineage.sourceVersion",
                InvalidCode);
            ReportValidationHelpers.OptionalText(entry.Label, 200, "lineage.label", InvalidCode);
            ReportValidationHelpers.OptionalDataText(entry.Detail, 1000, "lineage.detail", InvalidCode);
        }
    }

    private static void ValidateChart(ReportChartBlock chart)
    {
        if (!ReportChartKinds.IsValid(chart.ChartKind))
        {
            throw Invalid("chartKind must be bar or line.", InvalidCode);
        }

        if (chart.Series is null || chart.Series.Count == 0 || chart.Series.Count > 20)
        {
            throw Invalid("chart series must contain 1 to 20 entries.", InvalidCode);
        }

        foreach (var series in chart.Series)
        {
            if (series is null)
            {
                throw Invalid("chart series must not contain null entries.", InvalidCode);
            }

            ReportValidationHelpers.RequireText(series.Label, 200, "chart series label", InvalidCode);
            if (series.Points is null || series.Points.Count == 0 || series.Points.Count > 1000)
            {
                throw Invalid("chart points must contain 1 to 1000 entries.", InvalidCode);
            }

            foreach (var point in series.Points)
            {
                if (point is null)
                {
                    throw Invalid("chart points must not contain null entries.", InvalidCode);
                }

                ReportValidationHelpers.RequireText(point.Label, 200, "chart point label", InvalidCode);
            }
        }
    }

    private static ReportingValidationException Invalid(string message, string code) =>
        new(message, code);
}
