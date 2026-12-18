using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Workflows;

/// <summary>
/// Keeps the existing <c>error</c>, <c>diagnostics</c> and <c>code</c> fields
/// and adds the current request trace id without changing every endpoint.
/// </summary>
internal sealed class WorkflowErrorResponseDtoJsonConverter
    : JsonConverter<WorkflowErrorResponseDto>
{
    public override WorkflowErrorResponseDto Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var error = root.TryGetProperty("error", out var errorElement)
            && errorElement.ValueKind == JsonValueKind.String
                ? errorElement.GetString() ?? string.Empty
                : string.Empty;
        var diagnostics = root.TryGetProperty("diagnostics", out var diagnosticsElement)
            && diagnosticsElement.ValueKind == JsonValueKind.Array
                ? diagnosticsElement.Deserialize<List<WorkflowDiagnosticDto>>(options) ?? []
                : [];
        var code = root.TryGetProperty("code", out var codeElement)
            && codeElement.ValueKind == JsonValueKind.String
                ? codeElement.GetString()
                : null;
        var traceId = root.TryGetProperty("traceId", out var traceElement)
            && traceElement.ValueKind == JsonValueKind.String
                ? traceElement.GetString()
                : null;
        return new WorkflowErrorResponseDto(error, diagnostics, code, traceId);
    }

    public override void Write(
        Utf8JsonWriter writer,
        WorkflowErrorResponseDto value,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("error", value.Error);
        writer.WritePropertyName("diagnostics");
        JsonSerializer.Serialize(writer, value.Diagnostics, options);
        if (value.Code is null)
        {
            writer.WriteNull("code");
        }
        else
        {
            writer.WriteString("code", value.Code);
        }

        var traceId = value.TraceId ?? HostTraceContext.Current;
        if (traceId is null)
        {
            writer.WriteNull("traceId");
        }
        else
        {
            writer.WriteString("traceId", traceId);
        }

        writer.WriteEndObject();
    }
}
