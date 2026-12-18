using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace StoryForge.Core.Diagnostics;

/// <summary>The eight exact v1 fingerprint input fields.</summary>
public sealed record FingerprintInputs
{
    [JsonPropertyName("category")]
    public string? Category { get; init; } = string.Empty;

    [JsonPropertyName("code")]
    public string? Code { get; init; } = string.Empty;

    [JsonPropertyName("error_family")]
    public string? ErrorFamily { get; init; } = string.Empty;

    [JsonPropertyName("http_status")]
    public int? HttpStatus { get; init; }

    [JsonPropertyName("integration_id")]
    public string? IntegrationId { get; init; } = string.Empty;

    [JsonPropertyName("operation")]
    public string? Operation { get; init; } = string.Empty;

    [JsonPropertyName("provider_id")]
    public string? ProviderId { get; init; } = string.Empty;

    [JsonPropertyName("source_boundary")]
    public string? SourceBoundary { get; init; } = string.Empty;
}

public static class DiagnosticFingerprint
{
    public static string Canonicalize(FingerprintInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var builder = new StringBuilder();
        builder.Append('{');
        builder.Append("\"category\":");
        AppendJsonString(builder, Normalize(inputs.Category));
        builder.Append(",\"code\":");
        AppendJsonString(builder, Normalize(inputs.Code));
        builder.Append(",\"error_family\":");
        AppendJsonString(builder, Normalize(inputs.ErrorFamily));
        builder.Append(",\"http_status\":");
        builder.Append(
            inputs.HttpStatus is null
                ? "null"
                : inputs.HttpStatus.Value.ToString(CultureInfo.InvariantCulture));
        builder.Append(",\"integration_id\":");
        AppendJsonString(builder, Normalize(inputs.IntegrationId));
        builder.Append(",\"operation\":");
        AppendJsonString(builder, Normalize(inputs.Operation));
        builder.Append(",\"provider_id\":");
        AppendJsonString(builder, Normalize(inputs.ProviderId));
        builder.Append(",\"source_boundary\":");
        AppendJsonString(builder, Normalize(inputs.SourceBoundary));
        builder.Append('}');
        return builder.ToString();
    }

    public static string Compute(FingerprintInputs inputs)
    {
        var canonical = Canonicalize(inputs);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        var hex = Convert.ToHexString(digest).ToLowerInvariant();
        return DiagnosticContract.FingerprintVersion + ":" + hex[..32];
    }

    private static string Normalize(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim().Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(trimmed.Length);
        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (rune.Value > 127)
            {
                builder.Append('?');
            }
            else if (rune.Value >= 'A' && rune.Value <= 'Z')
            {
                builder.Append((char)(rune.Value + 32));
            }
            else
            {
                builder.Append((char)rune.Value);
            }
        }

        return builder.ToString();
    }

    private static void AppendJsonString(StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (ch < 0x20)
                    {
                        builder.Append("\\u");
                        builder.Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        builder.Append('"');
    }
}
