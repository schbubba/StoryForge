using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.Core.Diagnostics;

namespace StoryForge.Tests;

/// <summary>Shared diagnostic contract, fingerprint and redaction fixtures.</summary>
public sealed class DiagnosticContractTests
{
    [Fact]
    public void Schema_and_fixtures_are_checked_in()
    {
        var schema = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(
                RepositoryRoot(),
                "schemas",
                "diagnostics.schema.json"))).RootElement;
        Assert.Equal(
            "storyforge.diagnostic/v1",
            schema.GetProperty("$defs").GetProperty("DiagnosticEvent")
                .GetProperty("properties").GetProperty("schema").GetProperty("const")
                .GetString());
        var schemaKeys = schema.GetProperty("$defs").GetProperty("DiagnosticEvent")
            .GetProperty("properties").GetProperty("details")
            .GetProperty("propertyNames").GetProperty("enum")
            .EnumerateArray()
            .Select(item => item.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(DiagnosticContract.SafeDetailKeys, schemaKeys);
        var envelopeRefs = schema.GetProperty("anyOf").EnumerateArray()
            .Select(entry => entry.GetProperty("$ref").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(2, envelopeRefs.Count);
        Assert.Contains("#/$defs/DiagnosticEvent", envelopeRefs);
        Assert.Contains("#/$defs/ErrorOccurrence", envelopeRefs);
        foreach (var definition in new[] { "DiagnosticEvent", "ErrorOccurrence" })
        {
            Assert.Equal(
                "(?:[Zz]|[+-]00:00)$",
                schema.GetProperty("$defs").GetProperty(definition)
                    .GetProperty("properties").GetProperty("timestamp")
                    .GetProperty("pattern").GetString());
        }

        foreach (var name in new[]
                 {
                     "events.json", "fingerprints.json", "redaction.json", "codes.json",
                 })
        {
            Assert.True(File.Exists(Path.Combine(FixturesDirectory(), name)));
        }
    }

    [Fact]
    public void Valid_event_fixtures_parse()
    {
        foreach (var item in Fixture("events.json").GetProperty("valid_events").EnumerateArray())
        {
            var diagnosticEvent = DiagnosticJson.ParseEvent(
                item.GetProperty("event").GetRawText());
            Assert.True(Enum.IsDefined(diagnosticEvent.Severity));
        }
    }

    [Fact]
    public void Invalid_event_fixtures_are_rejected()
    {
        foreach (var item in Fixture("events.json").GetProperty("invalid_events").EnumerateArray())
        {
            var json = item.GetProperty("event").GetRawText();
            Assert.ThrowsAny<Exception>(() => DiagnosticJson.ParseEvent(json));
        }
    }

    [Fact]
    public void Valid_occurrence_fixtures_parse()
    {
        foreach (var item in Fixture("events.json").GetProperty("valid_occurrences").EnumerateArray())
        {
            var occurrence = DiagnosticJson.ParseOccurrence(
                item.GetProperty("occurrence").GetRawText());
            Assert.NotEqual(DiagnosticSeverity.Debug, occurrence.Severity);
        }
    }

    [Fact]
    public void Invalid_occurrence_fixtures_are_rejected()
    {
        foreach (var item in Fixture("events.json").GetProperty("invalid_occurrences").EnumerateArray())
        {
            var json = item.GetProperty("occurrence").GetRawText();
            Assert.ThrowsAny<Exception>(() => DiagnosticJson.ParseOccurrence(json));
        }
    }

    [Fact]
    public void Fingerprint_fixture_vectors_match()
    {
        var data = Fixture("fingerprints.json");
        Assert.Equal("v1", data.GetProperty("version").GetString());
        foreach (var item in data.GetProperty("cases").EnumerateArray())
        {
            var inputs = JsonSerializer.Deserialize<FingerprintInputs>(
                item.GetProperty("input").GetRawText())!;
            Assert.Equal(
                item.GetProperty("canonical").GetString(),
                DiagnosticFingerprint.Canonicalize(inputs));
            Assert.Equal(
                item.GetProperty("fingerprint").GetString(),
                DiagnosticFingerprint.Compute(inputs));
        }
    }

    [Fact]
    public void Shared_redaction_fixtures_match()
    {
        var data = Fixture("redaction.json");
        foreach (var item in data.GetProperty("text_cases").EnumerateArray())
        {
            Assert.Equal(
                item.GetProperty("output").GetString(),
                DiagnosticRedaction.Redact(item.GetProperty("input").GetString()!));
        }

        foreach (var item in data.GetProperty("data_cases").EnumerateArray())
        {
            var input = JsonSerializer.Deserialize<object>(
                item.GetProperty("input").GetRawText());
            var redacted = DiagnosticRedaction.RedactData(input);
            AssertJsonEqual(item.GetProperty("output"), redacted);
        }

        foreach (var item in data.GetProperty("details_cases").EnumerateArray())
        {
            var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(
                item.GetProperty("input").GetRawText());
            var cleaned = DiagnosticRedaction.SanitizeDetails(input);
            AssertJsonEqual(item.GetProperty("output"), cleaned);
        }

        foreach (var item in data.GetProperty("path_cases").EnumerateArray())
        {
            var roots = item.GetProperty("roots").EnumerateObject()
                .ToDictionary(
                    property => property.Name,
                    property => property.Value.GetString()!,
                    StringComparer.Ordinal);
            var scrubber = new DiagnosticPathScrubber(roots);
            Assert.Equal(
                item.GetProperty("output").GetString(),
                DiagnosticRedaction.ScrubPaths(
                    item.GetProperty("input").GetString()!,
                    scrubber));
        }
    }

    [Fact]
    public void Factory_redacts_and_computes_fingerprint()
    {
        var paths = new DiagnosticPathScrubber(new Dictionary<string, string>
        {
            ["<artifact>"] = "/home/alice/artifacts",
        });
        var diagnosticEvent = DiagnosticEvent.Create(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Inference,
            DiagnosticSourceBoundary.ProviderAdapter,
            "inference.chat",
            "Provider timed out sk-secret12345678 at /home/alice/artifacts/out.png",
            code: "inference.provider-timeout",
            providerId: "openai",
            integrationId: "openai",
            errorFamily: "ProviderTimeoutError",
            httpStatus: 504,
            details: new Dictionary<string, object?>
            {
                ["http_status"] = 504,
                ["unknown"] = "drop me",
                ["setting"] = "sk-secret12345678",
                ["nested"] = new Dictionary<string, object?> { ["bad"] = true },
            },
            paths: paths);

        Assert.DoesNotContain("sk-secret", diagnosticEvent.Message, StringComparison.Ordinal);
        Assert.Contains("<artifact>/out.png", diagnosticEvent.Message, StringComparison.Ordinal);
        Assert.NotNull(diagnosticEvent.Details);
        Assert.Equal(504, diagnosticEvent.Details!["http_status"]);
        Assert.Equal("***", diagnosticEvent.Details["setting"]);
        Assert.False(diagnosticEvent.Details.ContainsKey("unknown"));
        Assert.False(diagnosticEvent.Details.ContainsKey("nested"));
        Assert.NotNull(diagnosticEvent.OccurrenceId);
        Assert.StartsWith("occ_rt_", diagnosticEvent.OccurrenceId, StringComparison.Ordinal);
        Assert.Equal(
            DiagnosticFingerprint.Compute(new FingerprintInputs
            {
                Category = "inference",
                Code = "inference.provider-timeout",
                ErrorFamily = "ProviderTimeoutError",
                HttpStatus = 504,
                IntegrationId = "openai",
                Operation = "inference.chat",
                ProviderId = "openai",
                SourceBoundary = "provider.adapter",
            }),
            diagnosticEvent.Fingerprint);

        var occurrence = diagnosticEvent.ToOccurrence();
        Assert.Equal(diagnosticEvent.Fingerprint, occurrence.Fingerprint);
        Assert.Null(occurrence.ExceptionType);
    }

    [Fact]
    public void Debug_events_cannot_become_durable_occurrences()
    {
        var diagnosticEvent = DiagnosticEvent.Create(
            DiagnosticSeverity.Debug,
            DiagnosticCategory.Host,
            DiagnosticSourceBoundary.HostApi,
            "run.execute",
            "Debug detail");
        Assert.Null(diagnosticEvent.OccurrenceId);
        Assert.Null(diagnosticEvent.Fingerprint);
        Assert.Throws<InvalidOperationException>(() => diagnosticEvent.ToOccurrence());

        var occurrence = new ErrorOccurrence
        {
            Schema = DiagnosticContract.Schema,
            OccurrenceId = DiagnosticFactory.NewOccurrenceId("host"),
            Timestamp = DateTimeOffset.UtcNow,
            Severity = DiagnosticSeverity.Debug,
            Code = "host.unhandled-exception",
            Category = DiagnosticCategory.Host,
            SourceBoundary = DiagnosticSourceBoundary.HostApi,
            Operation = "run.execute",
            Message = "Debug detail",
            Fingerprint = "v1:178b32db84f8e0cead5836f0fd377930",
            FingerprintVersion = "v1",
        };
        Assert.Throws<ArgumentException>(() => occurrence.Validate());
    }

    [Fact]
    public void Boundary_occurrence_ids_use_expected_prefixes()
    {
        Assert.StartsWith("occ_host_", DiagnosticFactory.NewOccurrenceId("host"));
        Assert.StartsWith(
            "occ_host_",
            DiagnosticFactory.NewOccurrenceId(DiagnosticSourceBoundary.HostConductor));
        Assert.StartsWith(
            "occ_rt_",
            DiagnosticFactory.NewOccurrenceId(DiagnosticSourceBoundary.ProviderAdapter));
        Assert.Throws<ArgumentException>(() => DiagnosticFactory.NewOccurrenceId("Host"));
        Assert.Throws<ArgumentException>(() => DiagnosticEvent.Create(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Host,
            DiagnosticSourceBoundary.HostApi,
            "run.execute",
            "Failed",
            code: "host.unhandled-exception",
            traceId: "invalid trace id"));
    }

    [Fact]
    public void Unknown_codes_are_accepted_while_registry_codes_stay_known()
    {
        var diagnosticEvent = DiagnosticEvent.Create(
            DiagnosticSeverity.Warning,
            DiagnosticCategory.Integration,
            DiagnosticSourceBoundary.IntegrationCatalog,
            "integration.load",
            "Skipped an optional entry",
            code: "thirdparty.unknown-code");
        Assert.Equal("thirdparty.unknown-code", diagnosticEvent.Code);
        Assert.False(DiagnosticCodeRegistry.IsKnown("thirdparty.unknown-code"));
        foreach (var (code, category) in DiagnosticCodeRegistry.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(code));
            Assert.True(Enum.IsDefined(category));
        }
    }

    [Fact]
    public void Default_serialization_emits_schema_alias()
    {
        var diagnosticEvent = DiagnosticJson.ParseEvent(
            Fixture("events.json").GetProperty("valid_events")
                .EnumerateArray().First().GetProperty("event").GetRawText());
        using var document = JsonDocument.Parse(DiagnosticJson.SerializeEvent(diagnosticEvent));
        Assert.Equal(
            "storyforge.diagnostic/v1",
            document.RootElement.GetProperty("schema").GetString());
        Assert.False(document.RootElement.TryGetProperty("schema_", out _));

        var occurrence = DiagnosticJson.ParseOccurrence(
            Fixture("events.json").GetProperty("valid_occurrences")
                .EnumerateArray().First().GetProperty("occurrence").GetRawText());
        using var occurrenceDocument = JsonDocument.Parse(
            DiagnosticJson.SerializeOccurrence(occurrence));
        Assert.Equal(
            "storyforge.diagnostic/v1",
            occurrenceDocument.RootElement.GetProperty("schema").GetString());
        Assert.False(occurrenceDocument.RootElement.TryGetProperty("schema_", out _));
    }

    [Fact]
    public void Registry_matches_shared_fixture_and_fixture_codes_are_registered()
    {
        var fixture = Fixture("codes.json");
        var fixtureCodes = fixture.GetProperty("codes").EnumerateObject()
            .ToDictionary(
                property => property.Name,
                property => property.Value.GetString()!,
                StringComparer.Ordinal);
        var registryCodes = DiagnosticCodeRegistry.All.ToDictionary(
            pair => pair.Key,
            pair => DiagnosticContract.WireValue(pair.Value),
            StringComparer.Ordinal);
        Assert.Equal(fixtureCodes.Count, registryCodes.Count);
        foreach (var (code, category) in fixtureCodes)
        {
            Assert.True(registryCodes.TryGetValue(code, out var actual), code);
            Assert.Equal(category, actual);
        }

        var unknown = fixture.GetProperty("unknown_examples").EnumerateArray()
            .Select(item => item.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("thirdparty.unknown-code", unknown);
        foreach (var code in unknown)
        {
            Assert.False(DiagnosticCodeRegistry.IsKnown(code), code);
        }

        var events = Fixture("events.json");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in new[] { "valid_events", "invalid_events" })
        {
            foreach (var item in events.GetProperty(section).EnumerateArray())
            {
                if (item.GetProperty("event").TryGetProperty("code", out var code) &&
                    code.ValueKind == JsonValueKind.String)
                {
                    seen.Add(code.GetString()!);
                }
            }
        }

        foreach (var section in new[] { "valid_occurrences", "invalid_occurrences" })
        {
            foreach (var item in events.GetProperty(section).EnumerateArray())
            {
                if (item.GetProperty("occurrence").TryGetProperty("code", out var code) &&
                    code.ValueKind == JsonValueKind.String)
                {
                    seen.Add(code.GetString()!);
                }
            }
        }

        foreach (var code in seen)
        {
            Assert.True(
                DiagnosticCodeRegistry.IsKnown(code) || unknown.Contains(code),
                $"Unregistered fixture code: {code}");
        }

        Assert.Contains("thirdparty.unknown-code", seen);
    }

    [Fact]
    public void RedactData_handles_typed_dictionaries_and_json_objects()
    {
        var typed = new Dictionary<string, string>
        {
            ["authorization"] = "Bearer secret-token-value",
            ["x"] = "sf_abcdefgh1234",
        };
        var redacted = Assert.IsType<Dictionary<string, object?>>(
            DiagnosticRedaction.RedactData(typed));
        Assert.Equal("***", redacted["authorization"]);
        Assert.Equal("sf_***", redacted["x"]);

        var node = JsonNode.Parse(
            "{\"api_key\":\"sk-secret12345678\",\"nested\":{\"token\":\"abc\"},"
            + "\"items\":[{\"password\":\"p\"}]}")!.AsObject();
        var jsonRedacted = Assert.IsType<Dictionary<string, object?>>(
            DiagnosticRedaction.RedactData(node));
        Assert.Equal("***", jsonRedacted["api_key"]);
        var nested = Assert.IsType<Dictionary<string, object?>>(jsonRedacted["nested"]);
        Assert.Equal("***", nested["token"]);
        var items = Assert.IsType<List<object?>>(jsonRedacted["items"]);
        var first = Assert.IsType<Dictionary<string, object?>>(Assert.Single(items));
        Assert.Equal("***", first["password"]);

        var custom = new CustomReadOnlyDictionary(new Dictionary<string, string>
        {
            ["authorization"] = "Bearer secret-token-value",
            ["x"] = "sf_abcdefgh1234",
        });
        var customRedacted = Assert.IsType<Dictionary<string, object?>>(
            DiagnosticRedaction.RedactData(custom));
        Assert.Equal("***", customRedacted["authorization"]);
        Assert.Equal("sf_***", customRedacted["x"]);
    }

    [Fact]
    public void SanitizeDetails_utf8_byte_limit_matches_shared_contract()
    {
        var keys = new[]
        {
            "attempt",
            "count",
            "error_family",
            "http_status",
            "limit",
            "limit_name",
            "retry_after_seconds",
            "setting",
            "status_code",
            "upstream_status",
        };
        var details = new Dictionary<string, object?>();
        foreach (var key in keys)
        {
            details[key] = string.Concat(Enumerable.Repeat("\U0001F600", 256));
        }

        var cleaned = DiagnosticRedaction.SanitizeDetails(details);
        Assert.NotNull(cleaned);
        Assert.Equal(
            new[] { "attempt", "count", "error_family" },
            cleaned!.Keys.ToArray());
        Assert.All(
            cleaned.Values,
            value => Assert.Equal(string.Concat(Enumerable.Repeat("\U0001F600", 256)), value));
    }

    [Fact]
    public void Json_derived_details_and_empty_error_family_match_fingerprint_rules()
    {
        var details = JsonSerializer.Deserialize<Dictionary<string, object?>>(
            "{\"http_status\":504,\"error_family\":\"DetailFamily\"}")!;
        var diagnosticEvent = DiagnosticEvent.Create(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Inference,
            DiagnosticSourceBoundary.ProviderAdapter,
            "inference.chat",
            "Provider timed out",
            code: "inference.provider-timeout",
            providerId: "openai",
            integrationId: "openai",
            errorFamily: string.Empty,
            exceptionType: "ProviderTimeoutError",
            details: details);
        Assert.Equal(
            DiagnosticFingerprint.Compute(new FingerprintInputs
            {
                Category = "inference",
                Code = "inference.provider-timeout",
                ErrorFamily = "ProviderTimeoutError",
                HttpStatus = 504,
                IntegrationId = "openai",
                Operation = "inference.chat",
                ProviderId = "openai",
                SourceBoundary = "provider.adapter",
            }),
            diagnosticEvent.Fingerprint);
        Assert.Equal(504L, Convert.ToInt64(diagnosticEvent.Details!["http_status"]));
    }

    [Fact]
    public void Factory_unicode_lengths_and_exception_type_truncation()
    {
        var message = string.Concat(Enumerable.Repeat("\U0001F600", 999)) + "x";
        var setting = string.Concat(Enumerable.Repeat("\U0001F600", 256));
        var diagnosticEvent = DiagnosticEvent.Create(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Runtime,
            DiagnosticSourceBoundary.WorkflowRuntime,
            "workflow.step.execute",
            message,
            code: "runtime.unhandled-exception",
            exceptionType: new string('E', 130),
            details: new Dictionary<string, object?> { ["setting"] = setting });
        Assert.Equal(message, diagnosticEvent.Message);
        Assert.NotNull(diagnosticEvent.Exception);
        Assert.Equal(new string('E', 128), diagnosticEvent.Exception!.Type);
        Assert.False(
            diagnosticEvent.Exception.Type.EndsWith("...", StringComparison.Ordinal));
        Assert.Equal(setting, diagnosticEvent.Details!["setting"]);
    }

    [Fact]
    public void Factory_truncates_and_redacts_exception_stack()
    {
        var diagnosticEvent = DiagnosticEvent.Create(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Runtime,
            DiagnosticSourceBoundary.WorkflowRuntime,
            "workflow.step.execute",
            new string('m', 1200),
            code: "runtime.unhandled-exception",
            exceptionType: "RuntimeError",
            exceptionStack: "Traceback /home/alice/secret.txt " + new string('x', 17000),
            timestamp: new DateTimeOffset(2026, 12, 18, 14, 0, 0, TimeSpan.Zero));
        Assert.Equal(1000, diagnosticEvent.Message.Length);
        Assert.EndsWith("...", diagnosticEvent.Message, StringComparison.Ordinal);
        Assert.NotNull(diagnosticEvent.Exception);
        Assert.NotNull(diagnosticEvent.Exception!.Stack);
        Assert.True(diagnosticEvent.Exception.Stack.Length <= 16000);
        Assert.DoesNotContain("/home/alice", diagnosticEvent.Exception.Stack, StringComparison.Ordinal);
        Assert.Contains("<home>", diagnosticEvent.Exception.Stack, StringComparison.Ordinal);
    }

    private static JsonElement Fixture(string name)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(FixturesDirectory(), name)));
        return document.RootElement.Clone();
    }

    private static string FixturesDirectory() =>
        Path.Combine(RepositoryRoot(), "schemas", "fixtures", "diagnostics");

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static void AssertJsonEqual(JsonElement expected, object? actual)
    {
        var actualJson = JsonSerializer.Serialize(actual);
        var expectedNode = JsonNode.Parse(JsonSerializer.Serialize(expected));
        var actualNode = JsonNode.Parse(actualJson);
        Assert.True(
            JsonNode.DeepEquals(expectedNode, actualNode),
            $"Expected {expectedNode?.ToJsonString()}, got {actualNode?.ToJsonString()}.");
    }

    private sealed class CustomReadOnlyDictionary(Dictionary<string, string> inner)
        : IReadOnlyDictionary<string, string>
    {
        public string this[string key] => inner[key];

        public IEnumerable<string> Keys => inner.Keys;

        public IEnumerable<string> Values => inner.Values;

        public int Count => inner.Count;

        public bool ContainsKey(string key) => inner.ContainsKey(key);

        public bool TryGetValue(string key, out string value)
        {
            if (inner.TryGetValue(key, out var found))
            {
                value = found;
                return true;
            }

            value = string.Empty;
            return false;
        }

        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() =>
            inner.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }
}
