using System.Globalization;

namespace StoryForge.Reporting;

/// <summary>
/// Applies catalog field projection, sensitivity rules and safe value
/// normalization before a dataset enters snapshots, models or renderers.
/// </summary>
public static class ReportDatasetProjector
{
    public static IReadOnlyList<ReportFieldDescriptor> AllowedFields(
        ReportDatasetDescriptor descriptor,
        IReadOnlySet<string>? grantedConfidentialFields)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var fields = new List<ReportFieldDescriptor>();
        foreach (var field in descriptor.Fields)
        {
            if (field is null || !field.Reportable)
            {
                continue;
            }

            if (field.Sensitivity == ReportSensitivities.Restricted)
            {
                continue;
            }

            if (field.Sensitivity == ReportSensitivities.Confidential
                && !(grantedConfidentialFields?.Contains(field.Name) ?? false))
            {
                continue;
            }

            fields.Add(field);
        }

        return fields;
    }

    public static ReportDataset Project(
        ReportDatasetDescriptor descriptor,
        IEnumerable<IReadOnlyDictionary<string, object?>> rows,
        int totalRowCount,
        bool truncated,
        ReportProviderRequest request,
        IReadOnlyList<ReportSourceReference> sourceReferences)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(sourceReferences);

        var fields = AllowedFields(descriptor, request.GrantedConfidentialFields);
        var columns = fields
            .Select(field => new ReportDatasetColumn(
                field.Name,
                field.Label,
                field.ValueType,
                field.Sensitivity))
            .ToArray();
        var projectedRows = new List<ReportDatasetRow>();
        foreach (var row in rows)
        {
            ArgumentNullException.ThrowIfNull(row);
            var cells = new List<ReportValue>(fields.Count);
            foreach (var field in fields)
            {
                row.TryGetValue(field.Name, out var raw);
                cells.Add(ToValue(raw, field));
            }

            projectedRows.Add(new ReportDatasetRow(cells));
        }

        return new ReportDataset(
            descriptor.Id,
            descriptor.Id,
            columns,
            projectedRows,
            Math.Max(totalRowCount, projectedRows.Count),
            projectedRows.Count,
            truncated || projectedRows.Count < totalRowCount,
            request.AsOf,
            request.TimeZone,
            sourceReferences);
    }

    private static ReportValue ToValue(object? raw, ReportFieldDescriptor field)
    {
        if (raw is null or DBNull)
        {
            return new ReportValue(ReportValueTypes.Null);
        }

        try
        {
            return field.ValueType switch
            {
                ReportValueTypes.Text => new ReportValue(
                    ReportValueTypes.Text,
                    Text: NormalizeText(Convert.ToString(raw, CultureInfo.InvariantCulture), field)),
                ReportValueTypes.Number => new ReportValue(
                    ReportValueTypes.Number,
                    Number: Convert.ToDecimal(raw, CultureInfo.InvariantCulture)),
                ReportValueTypes.Integer => new ReportValue(
                    ReportValueTypes.Integer,
                    Number: Convert.ToDecimal(
                        Convert.ToInt64(raw, CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture)),
                ReportValueTypes.Boolean => new ReportValue(
                    ReportValueTypes.Boolean,
                    Boolean: raw is bool boolean
                        ? boolean
                        : Convert.ToBoolean(raw, CultureInfo.InvariantCulture)),
                ReportValueTypes.Date or ReportValueTypes.DateTime => new ReportValue(
                    field.ValueType,
                    Timestamp: NormalizeTimestamp(raw)),
                _ => throw ProviderFailed(),
            };
        }
        catch (ReportingException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is FormatException
                or InvalidCastException
                or OverflowException
                or ArgumentException)
        {
            throw ProviderFailed();
        }
    }

    private static string NormalizeText(string? value, ReportFieldDescriptor field)
    {
        var text = value ?? string.Empty;
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsControl(character) && character is not '\n' and not '\r' and not '\t')
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(character);
            }
        }

        var maxLength = Math.Min(field.MaxLength ?? ReportingLimits.MaxTextLength, ReportingLimits.MaxTextLength);
        var clean = builder.ToString();
        return clean.Length <= maxLength ? clean : clean[..maxLength];
    }

    private static DateTimeOffset NormalizeTimestamp(object raw) => raw switch
    {
        DateTimeOffset value => value.ToUniversalTime(),
        DateTime value => new DateTimeOffset(
            DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUniversalTime(),
        DateOnly value => new DateTimeOffset(
            DateTime.SpecifyKind(value.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc)),
        string value when DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
            out var parsed) => parsed.ToUniversalTime(),
        _ => throw ProviderFailed(),
    };

    private static ReportingValidationException ProviderFailed() =>
        new(
            "The report request failed.",
            ReportingErrorCodes.RequestFailed);
}
