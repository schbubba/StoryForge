using System.Reflection;
using System.Runtime.Serialization;
using System.Text.Json;
using InferencePlatform.Client.Internal;
using InferencePlatform.Contracts;
using InferencePlatform.Generated;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Abstractions.Serialization;
using Microsoft.Kiota.Http.HttpClientLibrary;

namespace InferencePlatform.Client.ContractTests;

/// <summary>
/// Contract tests run offline against the committed <c>openapi.json</c>. They
/// fail when the generated client, the hand-written SSE frame mirror, or the
/// published contract version drift apart.
/// </summary>
public sealed class OpenApiContractTests
{
    private const string ModelsNamespace = "InferencePlatform.Generated.Models";

    private static readonly JsonDocument Document = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "openapi.json")));

    private static JsonElement Schemas =>
        Document.RootElement.GetProperty("components").GetProperty("schemas");

    private static Dictionary<string, Type> ModelTypes() =>
        typeof(InferenceApiClient).Assembly.GetTypes()
            .Where(type => type.Namespace == ModelsNamespace && type.IsClass && !type.IsAbstract)
            .ToDictionary(type => type.Name, StringComparer.Ordinal);

    private static Dictionary<string, Type> EnumTypes() =>
        typeof(InferenceApiClient).Assembly.GetTypes()
            .Where(type => type.Namespace == ModelsNamespace && type.IsEnum)
            .ToDictionary(type => type.Name, StringComparer.Ordinal);

    [Fact]
    public void Published_contract_version_matches_the_client()
    {
        Assert.Equal(InferenceContract.Version, Document.RootElement.GetProperty("info").GetProperty("version").GetString());
        Assert.Equal("3.1.0", Document.RootElement.GetProperty("openapi").GetString());
    }

    [Fact]
    public void Every_published_path_is_reachable_through_the_generated_client()
    {
        var adapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider())
        {
            BaseUrl = "http://localhost",
        };
        var api = new InferenceApiClient(adapter);

        // RequestInformation carries the fully resolved URI, so this asserts both
        // that every published path is reachable and that path parameters are
        // substituted rather than dropped.
        var body = new Generated.Models.InferenceRequest
        {
            Messages = new List<Generated.Models.ChatMessage>
            {
                new() { Role = Generated.Models.MessageRole.User, Content = "hi" },
            },
        };
        var generatedPaths = new[]
        {
            ResolvePath(api.V1.Capabilities.ToGetRequestInformation()),
            ResolvePath(api.V1.Health.ToGetRequestInformation()),
            ResolvePath(api.V1.Inference.ToPostRequestInformation(body)),
            ResolvePath(api.V1.Inference.Stream.ToPostRequestInformation(body)),
            ResolvePath(api.V1.Media.Generate.ToPostRequestInformation(
                new Generated.Models.MediaRequest())),
            ResolvePath(api.V1.Metrics.ToGetRequestInformation()),
            ResolvePath(api.V1.Models.ToGetRequestInformation()),
            ResolvePath(api.V1.Models["__model__"].ToGetRequestInformation())
                .Replace("__model__", "{model_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Providers.ToGetRequestInformation()),
            ResolvePath(api.V1.Providers["__provider__"].ToGetRequestInformation())
                .Replace("__provider__", "{provider_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Providers["__provider__"].Models.ToGetRequestInformation())
                .Replace("__provider__", "{provider_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Providers["__provider__"].Models["__model__"].Load
                    .ToPostRequestInformation(new Generated.Models.LoadModelOptions()))
                .Replace("__provider__", "{provider_id}", StringComparison.Ordinal)
                .Replace("__model__", "{model_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Providers["__provider__"].Models["__model__"].Unload
                    .ToPostRequestInformation())
                .Replace("__provider__", "{provider_id}", StringComparison.Ordinal)
                .Replace("__model__", "{model_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Auth.Me.ToGetRequestInformation()),
            ResolvePath(api.V1.Admin.Diagnostics.Occurrences.ToGetRequestInformation()),
            ResolvePath(api.V1.Admin.Diagnostics.Occurrences["__occurrence_id__"]
                    .ToGetRequestInformation())
                .Replace("__occurrence_id__", "{occurrence_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Admin.Diagnostics.OccurrenceIds.ToGetRequestInformation()),
            ResolvePath(api.V1.Admin.Diagnostics.Fingerprints.Query
                    .ToPostRequestInformation(
                        new Generated.Models.DiagnosticFingerprintQueryRequest())),
            ResolvePath(api.V1.Admin.Config.ToGetRequestInformation()),
            ResolvePath(api.V1.Admin.Config.ToPutRequestInformation(
                new Generated.Models.RuntimeConfig())),
            ResolvePath(api.V1.Admin.Keys.ToGetRequestInformation()),
            ResolvePath(api.V1.Admin.Keys.ToPostRequestInformation(
                new Generated.Models.ApiKeyCreateRequest())),
            ResolvePath(api.V1.Admin.Keys["__key__"].ToDeleteRequestInformation())
                .Replace("__key__", "{key_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Admin.Integrations["__integration__"].Verify
                    .ToPostRequestInformation(
                        new Generated.Models.IntegrationVerificationRequest()))
                .Replace("__integration__", "{integration_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Admin.Integrations["__integration__"].Credential
                    .ToPutRequestInformation(
                        new Generated.Models.IntegrationCredentialUpdateRequest()))
                .Replace("__integration__", "{integration_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Admin.Integrations.Connections["__organization__"]
                    ["__connection__"].Secret.ToPutRequestInformation(
                        new Generated.Models.IntegrationSecretUpdateRequest()))
                .Replace("__organization__", "{organization_id}", StringComparison.Ordinal)
                .Replace("__connection__", "{connection_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Admin.Integrations.Connections["__organization__"]
                    ["__connection__"].Secret.Resolve.ToPostRequestInformation())
                .Replace("__organization__", "{organization_id}", StringComparison.Ordinal)
                .Replace("__connection__", "{connection_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Admin.Connections["__connection__"].Credential
                    .ToGetRequestInformation())
                .Replace("__connection__", "{connection_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Admin.Connections["__connection__"].Verify
                    .ToPostRequestInformation(
                        new Generated.Models.ConnectionVerificationRequest()))
                .Replace("__connection__", "{connection_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Admin.Calendar.Connections["__organization__"]["__connection__"]
                    .Secret.ToPutRequestInformation(
                        new Generated.Models.CalendarSecretUpdateRequest()))
                .Replace("__organization__", "{organization_id}", StringComparison.Ordinal)
                .Replace("__connection__", "{connection_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Admin.Calendar.Connections["__organization__"]["__connection__"]
                    .Secret.Resolve.ToPostRequestInformation())
                .Replace("__organization__", "{organization_id}", StringComparison.Ordinal)
                .Replace("__connection__", "{connection_id}", StringComparison.Ordinal),
            ResolvePath(api.V1.Workflow.Steps.Execute.ToPostRequestInformation(
                new Generated.Models.WorkflowStepRequest())),
            ResolvePath(api.V1.Workflow.Artifacts.ToPostRequestInformation(
                new MemoryStream())),
            ResolvePath(api.V1.Workflow.Artifacts["__artifact__"]
                    .ToGetRequestInformation())
                .Replace("__artifact__", "{artifact_id}", StringComparison.Ordinal),
        }.ToHashSet(StringComparer.Ordinal);

        var publishedPaths = Document.RootElement.GetProperty("paths").EnumerateObject()
            .Select(path => path.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(publishedPaths, generatedPaths);
    }

    private static string ResolvePath(RequestInformation information)
    {
        information.PathParameters["baseurl"] = "http://localhost";
        return information.URI.AbsolutePath;
    }

    [Fact]
    public void Every_object_schema_has_a_generated_model_with_the_same_fields()
    {
        var models = ModelTypes();
        var missing = new List<string>();

        foreach (var schema in Schemas.EnumerateObject())
        {
            if (!schema.Value.TryGetProperty("type", out var type) || type.GetString() != "object")
            {
                continue;
            }

            // Kiota does not emit schemas reachable only from text/event-stream;
            // the SSE mirror below covers StreamEvent.
            if (schema.Name == "StreamEvent")
            {
                continue;
            }

            // Kiota 1.39 inlines a dictionary value schema into its parent's
            // additional-data model, so ModelScore has no standalone class. The
            // client still serialises the same wire shape through WireMapper.
            if (schema.Name == "ModelScore")
            {
                continue;
            }

            // The same Kiota limitation applies to the dictionary value in
            // PricingSettings.models; the generated helper keeps the raw shape.
            if (schema.Name == "ModelPricing")
            {
                continue;
            }

            if (!models.TryGetValue(schema.Name, out var model))
            {
                missing.Add(schema.Name);
                continue;
            }

            var instance = Activator.CreateInstance(model)!;
            var deserializers = (IDictionary<string, Action<IParseNode>>)model
                .GetMethod("GetFieldDeserializers")!
                .Invoke(instance, null)!;

            var published = schema.Value.GetProperty("properties").EnumerateObject()
                .Select(property => property.Name)
                .ToHashSet(StringComparer.Ordinal);
            var generated = deserializers.Keys.ToHashSet(StringComparer.Ordinal);

            Assert.True(
                published.SetEquals(generated),
                $"{schema.Name} fields differ. Only in OpenAPI: [{string.Join(", ", published.Except(generated))}]. "
                + $"Only generated: [{string.Join(", ", generated.Except(published))}].");
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void Every_enum_member_matches_the_published_values()
    {
        var enums = EnumTypes();

        foreach (var schema in Schemas.EnumerateObject())
        {
            if (!schema.Value.TryGetProperty("enum", out var published))
            {
                continue;
            }

            // Stream events are mirrored by hand; the generated project cannot
            // emit this enum because the schema is only reachable from SSE.
            if (schema.Name == "StreamEventType")
            {
                continue;
            }

            Assert.True(enums.TryGetValue(schema.Name, out var type), $"{schema.Name} has no generated enum.");
            var generated = Enum.GetValues(type!)
                .Cast<object>()
                .Select(value => type!.GetField(value.ToString()!)!.GetCustomAttribute<EnumMemberAttribute>()?.Value)
                .Where(value => value is not null)
                .ToHashSet(StringComparer.Ordinal);

            var expected = published.EnumerateArray().Select(item => item.GetString()).ToHashSet(StringComparer.Ordinal);
            Assert.True(
                expected.SetEquals(generated),
                $"{schema.Name} enum differs. Only in OpenAPI: [{string.Join(", ", expected.Except(generated))}]. "
                + $"Only generated: [{string.Join(", ", generated.Except(expected))}].");
        }
    }

    [Fact]
    public void Stream_event_is_not_generated_and_the_hand_written_mirror_covers_it()
    {
        // Kiota ignores non-JSON success media types, so the SSE frame model never
        // reaches the generated project. If a future version starts emitting it,
        // this assertion fails on purpose so the mirror can be replaced.
        Assert.DoesNotContain("StreamEvent", ModelTypes().Keys);
        Assert.DoesNotContain("StreamEventType", EnumTypes().Keys);

        var published = Schemas.GetProperty("StreamEvent").GetProperty("properties").EnumerateObject()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.True(
            published.SetEquals(StreamEventParser.WirePropertyNames().ToHashSet(StringComparer.Ordinal)),
            "The hand-written StreamEvent mirror no longer matches the published schema.");
    }

    [Fact]
    public void The_stream_event_mirror_round_trips_metadata()
    {
        var published = Schemas.GetProperty("StreamEvent").GetProperty("properties");
        Assert.True(published.TryGetProperty("metadata", out _));

        var streamEvent = StreamEventParser.Parse(
            new SseFrame(
                "metadata",
                """{"type":"metadata","request_id":"req_meta","metadata":{"route":"primary","attempt":2}}"""),
            fallbackRequestId: null);

        Assert.Equal("primary", streamEvent.Metadata["route"].GetString());
        Assert.Equal(2, streamEvent.Metadata["attempt"].GetInt32());
    }

    [Fact]
    public void Generated_models_do_not_include_schemas_the_document_does_not_publish()
    {
        var published = Schemas.EnumerateObject().Select(schema => schema.Name).ToHashSet(StringComparer.Ordinal);
        var inline = new[]
        {
            "_structured", "_metadata", "_details", "_arguments", "_parameters",
            "_json_schema", "_extra", "_model_scores", "_models", "_providers",
            "_integration_endpoints", "_configuration", "_inputs", "_outputs",
            "_output_schema", "_status",
        };

        var extra = ModelTypes().Keys
            .Where(name => inline.Any(name.EndsWith) is false)
            .Where(name => !published.Contains(name))
            .ToList();

        Assert.Empty(extra);
    }
}
