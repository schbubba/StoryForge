using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StoryForge.Reporting;

/// <summary>
/// Validates generation parameters against a published definition and builds
/// canonical request fingerprints. Failures never echo parameter values.
/// </summary>
public static class ReportGenerationRequestValidator
{
    public static IReadOnlyDictionary<string, string?> ValidateParameters(
        ReportDefinition definition,
        IReadOnlyDictionary<string, string?>? supplied)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var provided = supplied
            ?? new Dictionary<string, string?>(StringComparer.Ordinal);
        if (provided.Count > ReportingLimits.MaxParameters)
        {
            throw Invalid();
        }

        var declared = definition.Parameters
            .ToDictionary(parameter => parameter.Key, StringComparer.Ordinal);
        foreach (var key in provided.Keys)
        {
            if (!declared.ContainsKey(key))
            {
                throw Invalid();
            }
        }

        var normalized = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var parameter in definition.Parameters)
        {
            provided.TryGetValue(parameter.Key, out var raw);
            var value = NormalizeValue(raw);
            if (value is null)
            {
                value = NormalizeValue(parameter.DefaultValue);
            }

            if (value is null)
            {
                if (parameter.Required)
                {
                    throw Invalid();
                }

                normalized[parameter.Key] = null;
                continue;
            }

            ValidateType(parameter, value);
            normalized[parameter.Key] = value;
        }

        return normalized;
    }

    public static string Fingerprint(
        string organizationId,
        string? projectId,
        string requestKind,
        string? previousGenerationId,
        string reportKey,
        int definitionVersion,
        string templateKey,
        int templateVersion,
        string format,
        IReadOnlyDictionary<string, string?>? parameters,
        string? asOf,
        string? timeZone,
        string? locale)
    {
        var canonical = new SortedDictionary<string, string?>(StringComparer.Ordinal)
        {
            ["organizationId"] = organizationId,
            ["projectId"] = projectId,
            ["requestKind"] = requestKind,
            ["previousGenerationId"] = previousGenerationId,
            ["reportKey"] = reportKey,
            ["definitionVersion"] = definitionVersion.ToString(CultureInfo.InvariantCulture),
            ["templateKey"] = templateKey,
            ["templateVersion"] = templateVersion.ToString(CultureInfo.InvariantCulture),
            ["format"] = format,
            ["asOf"] = asOf,
            ["timeZone"] = timeZone,
            ["locale"] = locale,
        };
        if (parameters is not null)
        {
            foreach (var (key, value) in parameters.OrderBy(
                         pair => pair.Key,
                         StringComparer.Ordinal))
            {
                canonical[$"parameter.{key}"] = value;
            }
        }

        var bytes = Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(canonical, new JsonSerializerOptions
            {
                WriteIndented = false,
            }));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string? NormalizeValue(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length > 500
            || value.Any(character =>
                char.IsControl(character)
                && character is not '\n' and not '\r' and not '\t'))
        {
            throw Invalid();
        }

        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static void ValidateType(ReportParameterDefinition parameter, string value)
    {
        if (parameter.AllowedValues is not null
            && !parameter.AllowedValues.Contains(value, StringComparer.Ordinal))
        {
            throw Invalid();
        }

        var valid = parameter.Type switch
        {
            ReportValueTypes.Text => value.Length <= 500,
            ReportValueTypes.Number => decimal.TryParse(
                value,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out _),
            ReportValueTypes.Integer => long.TryParse(
                value,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out _),
            ReportValueTypes.Boolean => value is "true" or "false",
            ReportValueTypes.Date => DateOnly.TryParseExact(
                value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out _),
            ReportValueTypes.DateTime or "timestamp" => DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out _),
            "enum" => parameter.AllowedValues is not null
                && parameter.AllowedValues.Contains(value, StringComparer.Ordinal),
            _ => false,
        };
        if (!valid)
        {
            throw Invalid();
        }
    }

    private static ReportingValidationException Invalid() =>
        new(
            "A report parameter is not valid.",
            "report.parameter.invalid");
}
