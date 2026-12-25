namespace StoryForge.Reporting;

/// <summary>Validates resolved datasets, column sensitivity and typed cell values.</summary>
public static class ReportDatasetValidator
{
    public const string InvalidCode = "report.dataset.invalid";

    public static ReportDataset Validate(ReportDataset dataset, ReportLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var effectiveLimits = ReportCatalogValidator.ValidateLimits(limits);

        ReportingIdentifiers.Validate(dataset.DatasetId, "datasetId");
        ReportingIdentifiers.Validate(dataset.ProviderId, "providerId");
        ReportValidationHelpers.RequireTimeZone(dataset.TimeZone, "timeZone");

        if (dataset.AsOf == default)
        {
            throw Invalid("asOf is required.", InvalidCode);
        }

        if (dataset.Columns is null
            || dataset.Columns.Count == 0
            || dataset.Columns.Count > ReportingLimits.MaxTableColumns)
        {
            throw Invalid(
                $"columns must contain 1 to {ReportingLimits.MaxTableColumns} entries.",
                InvalidCode);
        }

        var columnNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in dataset.Columns)
        {
            if (column is null)
            {
                throw Invalid("columns must not contain null entries.", InvalidCode);
            }

            var name = ReportingIdentifiers.Validate(column.Name, "column.name", InvalidCode);
            if (!columnNames.Add(name))
            {
                throw Invalid($"Column '{name}' is declared more than once.", InvalidCode);
            }

            ReportValidationHelpers.RequireText(column.Label, 200, $"column '{name}' label", InvalidCode);
            if (!ReportValueTypes.IsScalar(column.ValueType))
            {
                throw Invalid($"Column '{name}' has an unsupported value type.", InvalidCode);
            }

            if (!ReportSensitivities.IsValid(column.Sensitivity))
            {
                throw Invalid($"Column '{name}' has an invalid sensitivity.", InvalidCode);
            }

            if (column.Sensitivity == ReportSensitivities.Restricted)
            {
                throw Invalid($"Restricted column '{name}' cannot enter Reporting.", "report.field.not_allowed");
            }
        }

        if (dataset.Rows is null)
        {
            throw Invalid("rows must be a list.", InvalidCode);
        }

        if (dataset.ReturnedRowCount != dataset.Rows.Count
            || dataset.TotalRowCount < dataset.ReturnedRowCount
            || dataset.Truncated != (dataset.ReturnedRowCount < dataset.TotalRowCount))
        {
            throw Invalid(
                "returnedRowCount, totalRowCount and truncated must describe the returned rows consistently.",
                InvalidCode);
        }

        if (dataset.Rows.Count > effectiveLimits.MaxRowsPerTable)
        {
            throw Invalid(
                $"Dataset returns more than {effectiveLimits.MaxRowsPerTable} rows.",
                "report.limit.exceeded");
        }

        foreach (var row in dataset.Rows)
        {
            if (row is null)
            {
                throw Invalid("rows must not contain null entries.", InvalidCode);
            }

            if (row.Cells is null || row.Cells.Count != dataset.Columns.Count)
            {
                throw Invalid(
                    "Every dataset row must contain one cell per column.",
                    InvalidCode);
            }

            for (var index = 0; index < row.Cells.Count; index++)
            {
                ValidateCellValue(
                    row.Cells[index],
                    dataset.Columns[index].ValueType,
                    $"dataset row cell '{dataset.Columns[index].Name}'",
                    InvalidCode);
            }
        }

        if (dataset.SourceReferences is null || dataset.SourceReferences.Count == 0)
        {
            throw Invalid("sourceReferences must contain at least one reference.", InvalidCode);
        }

        foreach (var reference in dataset.SourceReferences)
        {
            ValidateSourceReference(reference, InvalidCode);
        }

        ReportValidationHelpers.OptionalSnapshotHash(dataset.SnapshotHash, "snapshotHash");
        return dataset;
    }

    internal static void ValidateCellValue(
        ReportValue? value,
        string expectedType,
        string field,
        string code)
    {
        if (value is null)
        {
            throw Invalid($"{field} is required.", code);
        }

        if (value.Type == ReportValueTypes.Null)
        {
            return;
        }

        if (!string.Equals(value.Type, expectedType, StringComparison.Ordinal))
        {
            throw Invalid(
                $"{field} has type '{value.Type}', expected '{expectedType}'.",
                code);
        }

        switch (expectedType)
        {
            case ReportValueTypes.Text:
                if (value.Text is null)
                {
                    throw Invalid($"{field} text value is required.", code);
                }

                if (value.Text.Length > ReportingLimits.MaxTextLength)
                {
                    throw Invalid(
                        $"{field} must be at most {ReportingLimits.MaxTextLength} characters.",
                        code);
                }

                if (ReportValidationHelpers.HasControlCharacters(value.Text))
                {
                    throw Invalid($"{field} must not contain control characters.", code);
                }

                break;
            case ReportValueTypes.Number:
                if (value.Number is null)
                {
                    throw Invalid($"{field} number value is required.", code);
                }

                break;
            case ReportValueTypes.Integer:
                if (value.Number is null || value.Number != decimal.Truncate(value.Number.Value))
                {
                    throw Invalid($"{field} integer value requires a whole number.", code);
                }

                break;
            case ReportValueTypes.Boolean:
                if (value.Boolean is null)
                {
                    throw Invalid($"{field} boolean value is required.", code);
                }

                break;
            case ReportValueTypes.Date:
            case ReportValueTypes.DateTime:
                if (value.Timestamp is null)
                {
                    throw Invalid($"{field} timestamp value is required.", code);
                }

                break;
            default:
                throw Invalid($"{field} has an unsupported value type.", code);
        }
    }

    private static void ValidateSourceReference(
        ReportSourceReference? reference,
        string code)
    {
        if (reference is null)
        {
            throw Invalid("sourceReferences must not contain null entries.", code);
        }

        ReportingIdentifiers.Validate(reference.SourceType, "sourceReference.sourceType", code);
        ValidateSourceId(reference.SourceId, code);
        ReportingIdentifiers.Validate(reference.ProviderId, "sourceReference.providerId", code);
        ReportValidationHelpers.OptionalText(
            reference.SourceVersion,
            100,
            "sourceReference.sourceVersion",
            code);
        if (reference.RowCount < 0)
        {
            throw Invalid("sourceReference.rowCount must not be negative.", code);
        }

        if (reference.AsOf == default)
        {
            throw Invalid("sourceReference.asOf is required.", code);
        }

        ReportValidationHelpers.OptionalSnapshotHash(
            reference.SnapshotHash,
            "sourceReference.snapshotHash");
    }

    private static void ValidateSourceId(string? value, string code)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200)
        {
            throw Invalid(
                "sourceReference.sourceId must be a bounded source identifier.",
                code);
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || value.Any(character => char.IsWhiteSpace(character)
                || char.IsControl(character)
                || character is '/' or '\\' or '@'))
        {
            throw Invalid(
                "sourceReference.sourceId must be a safe source identifier.",
                code);
        }
    }

    private static ReportingValidationException Invalid(string message, string code) =>
        new(message, code);
}
