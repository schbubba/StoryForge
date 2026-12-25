using System.Globalization;

namespace StoryForge.Reporting.Renderers;

internal sealed record ReportColumnFormat(
    string ValueType,
    string Token,
    string? ExcelPattern,
    string DisplayPattern);

internal static class ReportRenderFormats
{
    public const string MissingMarker = "(none)";

    public static ReportColumnFormat Resolve(
        string valueType,
        string? format,
        string field)
    {
        var token = string.IsNullOrWhiteSpace(format)
            ? "default"
            : format.Trim().ToLowerInvariant();

        switch (valueType)
        {
            case ReportValueTypes.Integer:
                return token switch
                {
                    "default" or "general" => new(
                        valueType,
                        "general",
                        "General",
                        "0"),
                    "0" => new(valueType, "0", "0", "0"),
                    "0.00" => new(valueType, "0.00", "0.00", "0.00"),
                    "0.000" => new(valueType, "0.000", "0.000", "0.000"),
                    "#,##0" => new(valueType, "#,##0", "#,##0", "#,##0"),
                    "#,##0.00" => new(valueType, "#,##0.00", "#,##0.00", "#,##0.00"),
                    _ => throw Unsupported(field, token, valueType),
                };
            case ReportValueTypes.Number:
                return token switch
                {
                    "default" or "general" => new(
                        valueType,
                        "general",
                        "General",
                        "0.############################"),
                    "0" => new(valueType, "0", "0", "0"),
                    "0.00" => new(valueType, "0.00", "0.00", "0.00"),
                    "0.000" => new(valueType, "0.000", "0.000", "0.000"),
                    "#,##0" => new(valueType, "#,##0", "#,##0", "#,##0"),
                    "#,##0.00" => new(valueType, "#,##0.00", "#,##0.00", "#,##0.00"),
                    _ => throw Unsupported(field, token, valueType),
                };
            case ReportValueTypes.Date:
                return token switch
                {
                    "default" or "iso" or "yyyy-mm-dd" => new(
                        valueType,
                        "yyyy-mm-dd",
                        "yyyy-mm-dd",
                        "yyyy-MM-dd"),
                    _ => throw Unsupported(field, token, valueType),
                };
            case ReportValueTypes.DateTime:
                return token switch
                {
                    "default" or "iso" => new(
                        valueType,
                        "iso",
                        "yyyy-mm-dd hh:mm:ss",
                        "yyyy-MM-dd'T'HH:mm:ss'Z'"),
                    "yyyy-mm-dd hh:mm" => new(
                        valueType,
                        "yyyy-mm-dd hh:mm",
                        "yyyy-mm-dd hh:mm",
                        "yyyy-MM-dd HH:mm"),
                    _ => throw Unsupported(field, token, valueType),
                };
            case ReportValueTypes.Text:
            case ReportValueTypes.Boolean:
                if (token == "default")
                {
                    return new ReportColumnFormat(valueType, "default", null, string.Empty);
                }

                throw Unsupported(field, token, valueType);
            default:
                throw new ReportingValidationException(
                    $"{field} has an unsupported value type '{valueType}'.",
                    ReportRenderSupport.InvalidFormatCode);
        }
    }

    public static string FormatValue(ReportValue value, ReportColumnFormat format)
    {
        switch (value.Type)
        {
            case ReportValueTypes.Null:
                return MissingMarker;
            case ReportValueTypes.Text:
                return value.Text ?? MissingMarker;
            case ReportValueTypes.Integer:
            case ReportValueTypes.Number:
                if (value.Number is null)
                {
                    return MissingMarker;
                }

                return value.Number.Value.ToString(
                    format.DisplayPattern,
                    CultureInfo.InvariantCulture);
            case ReportValueTypes.Boolean:
                return value.Boolean is null
                    ? MissingMarker
                    : value.Boolean.Value ? "true" : "false";
            case ReportValueTypes.Date:
            case ReportValueTypes.DateTime:
                if (value.Timestamp is null)
                {
                    return MissingMarker;
                }

                return FormatTimestamp(
                    value.Timestamp.Value,
                    format.ValueType == ReportValueTypes.Date);
            default:
                return MissingMarker;
        }
    }

    public static string FormatTimestamp(DateTimeOffset value, bool dateOnly = false)
    {
        var utc = value.ToUniversalTime();
        return dateOnly
            ? utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    private static ReportingValidationException Unsupported(
        string field,
        string token,
        string valueType) =>
        new(
            $"{field} format '{token}' is not supported for {valueType} values.",
            ReportRenderSupport.InvalidFormatCode);
}
