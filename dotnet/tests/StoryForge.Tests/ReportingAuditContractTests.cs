using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;

namespace StoryForge.Tests;

/// <summary>
/// Reporting audit contract, closed-category compatibility, safe metadata
/// validation, redaction and safe error output. R4 adds contracts only.
/// </summary>
public sealed class ReportingAuditContractTests
{
    private const string SentinelSecret = "sk_live_super_secret_value";
    private const string SentinelPrompt = "summarize the confidential customer record";
    private const string SentinelRow = "Jane Doe private row value";
    private const string SentinelPath = @"C:\Users\owner\Documents\report-output.pdf";
    private const string SentinelBytes = "JVBERi0xLjQKJcfsj6IKNSAwIG9iago=";

    [Fact]
    public void Audit_contract_adds_reporting_category_and_keeps_existing_categories()
    {
        Assert.Contains("reporting", AuditContract.Categories);
        Assert.Contains(ReportingAuditContract.Category, AuditContract.Categories);
        Assert.Contains("operations", AuditContract.Categories);
        foreach (var existing in new[]
                 {
                     "authentication",
                     "authorization",
                     "data_access",
                     "projects",
                     "workflows",
                     "agents",
                     "credentials",
                     "deployment",
                     "administration",
                     "system",
                 })
        {
            Assert.Contains(existing, AuditContract.Categories);
        }

        Assert.Equal(
            [
                "report.definition.published",
                "report.template.published",
                "report.definition.archived",
                "report.template.archived",
                "report.generation.requested",
                "report.generated",
                "report.generation.failed",
                "report.generation.cancelled",
                "report.document.read",
                "report.document.downloaded",
            ],
            ReportingAuditEvents.All);
        Assert.Equal("reporting", ReportingAuditEvents.Category);
        Assert.Equal(
            ReportingAuditEvents.All.Count,
            ReportingAuditEvents.Definitions.Count);
    }

    [Fact]
    public void Approved_events_validate_and_only_carry_safe_metadata()
    {
        foreach (var eventType in ReportingAuditEvents.All)
        {
            var auditEvent = SampleEvent(eventType);
            var metadata = ReportingAuditContract.Validate(auditEvent);
            Assert.Equal(
                "org_a",
                metadata.GetProperty("organizationId").GetString());
            var expectedKeys = auditEvent.Metadata.Keys
                .Append("organizationId")
                .OrderBy(key => key, StringComparer.Ordinal);
            var actualKeys = metadata.EnumerateObject()
                .Select(property => property.Name)
                .OrderBy(key => key, StringComparer.Ordinal);
            Assert.Equal(expectedKeys, actualKeys);
            var json = metadata.GetRawText();
            Assert.DoesNotContain(SentinelSecret, json, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelPrompt, json, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelRow, json, StringComparison.Ordinal);
            Assert.DoesNotContain("documentBytes", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("rowValues", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("parameters", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("prompt", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("path", json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Contract_rejects_unknown_events_missing_keys_and_unsafe_metadata()
    {
        var generated = SampleEvent(ReportingAuditEvents.Generated);
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(generated with
            {
                EventType = "report.deleted",
            }));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(generated with
            {
                TargetId = string.Empty,
            }));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(generated with
            {
                Metadata = null!,
            }));

        var missing = new Dictionary<string, object?>(generated.Metadata);
        missing.Remove("snapshotHash");
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(generated with { Metadata = missing }));

        foreach (var (key, value) in new (string, object?)[]
                 {
                     ("documentBytes", SentinelBytes),
                     ("rowValues", SentinelRow),
                     ("parameters", "email=" + SentinelSecret),
                     ("prompt", SentinelPrompt),
                     ("path", SentinelPath),
                     ("filePath", SentinelPath),
                     ("secret", SentinelSecret),
                     ("signedUrl", "https://example.test/report?signature=" + SentinelSecret),
                     ("content", SentinelBytes),
                     ("rows", new[] { SentinelRow }),
                     ("notes", SentinelPrompt),
                     ("organizationId", "org_a"),
                 })
        {
            var exception = Assert.Throws<ReportingAuditValidationException>(
                () => ReportingAuditContract.Validate(WithMetadata(generated, key, value)));
            Assert.DoesNotContain(SentinelSecret, exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelPrompt, exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelRow, exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelPath, exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelBytes, exception.Message, StringComparison.Ordinal);
        }

        foreach (var (key, value) in new (string, object?)[]
                 {
                     ("rowCount", -1),
                     ("rowCount", "42"),
                     ("byteCount", ReportingLimits.MaxOutputBytes + 1L),
                     ("truncated", "false"),
                     ("format", "html"),
                     ("scopeKind", "installation"),
                     ("reportKey", "client status"),
                     ("reportKey", SentinelSecret),
                     ("reportKey", SentinelPath),
                     ("rendererVersion", "1.0; rm -rf /"),
                     ("snapshotHash", "ABCDEF"),
                     ("outputHash", new string('A', 64)),
                     ("artifactId", SentinelBytes),
                     ("reportVersion", 0),
                     ("reportVersion", ReportingIdentifiers.MaxVersion + 1),
                 })
        {
            Assert.Throws<ReportingAuditValidationException>(
                () => ReportingAuditContract.Validate(WithMetadata(generated, key, value)));
        }

        var changedFields = WithMetadata(
            generated,
            "changedFields",
            new[] { SentinelPrompt });
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(changedFields));
        var emptyChangedFields = new Dictionary<string, object?>(generated.Metadata)
        {
            ["changedFields"] = Array.Empty<string>(),
        };
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(generated with
            {
                Metadata = emptyChangedFields,
            }));

        var published = SampleEvent(ReportingAuditEvents.DefinitionPublished);
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(WithMetadata(
                published,
                "changedFields",
                new[] { "title", SentinelRow })));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(WithMetadata(
                published,
                "changedFields",
                "title")));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(WithMetadata(
                published,
                "changedFields",
                Array.Empty<string>())));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(WithMetadata(
                published,
                "outcome",
                "published with notes")));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(WithMetadata(
                published,
                "projectId",
                "proj_1\nnext line")));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(WithMetadata(
                generated,
                "sourceRefs",
                new object[] { SentinelRow })));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(WithMetadata(
                generated,
                "metadata",
                new Dictionary<string, object?> { ["secret"] = SentinelSecret })));
    }

    [Fact]
    public void Contract_rejects_scope_and_artifact_metadata_mismatches()
    {
        var generated = SampleEvent(ReportingAuditEvents.Generated);
        var missingProject = new Dictionary<string, object?>(generated.Metadata);
        missingProject.Remove("projectId");
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(generated with
            {
                Metadata = missingProject,
            }));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(WithMetadata(
                generated with
                {
                    Metadata = new Dictionary<string, object?>(generated.Metadata)
                    {
                        ["scopeKind"] = "organization",
                    },
                },
                "reportKey",
                "client_status")));

        var withoutArtifactVersion = new Dictionary<string, object?>(generated.Metadata);
        withoutArtifactVersion.Remove("artifactVersion");
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(generated with
            {
                Metadata = withoutArtifactVersion,
            }));
        Assert.Throws<ReportingAuditValidationException>(
            () => ReportingAuditContract.Validate(WithMetadata(
                generated,
                "sourceRefs",
                new[] { "C:/Users/owner/file" })));
    }

    [Fact]
    public void Validated_reporting_event_records_with_reporting_category_and_safe_output()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var auditEvent = SampleEvent(ReportingAuditEvents.Generated);
        var metadata = ReportingAuditContract.Validate(auditEvent);
        var record = store.Append(
            new AuditEventSubmission(
                AuditContract.SchemaVersion,
                null,
                auditEvent.EventType,
                ReportingAuditContract.Category,
                DateTimeOffset.UtcNow,
                "success",
                "info",
                new AuditActorRef("human", null, "owner"),
                null,
                new AuditTargetRef(auditEvent.TargetType, auditEvent.TargetId),
                auditEvent.Action,
                null,
                metadata,
                new AuditSourceRef(AuditService.HostProducer)),
            AuditService.HostProducer,
            out var duplicate);

        Assert.False(duplicate);
        Assert.Equal("reporting", record.Category);
        var query = store.Query(new AuditQuery(Category: "reporting", Limit: 10));
        var item = Assert.Single(query.Items);
        Assert.Equal(ReportingAuditEvents.Generated, item.EventType);
        Assert.Equal("org_a", item.Metadata.GetProperty("organizationId").GetString());
        Assert.Equal("gen_1", item.Metadata.GetProperty("generationId").GetString());
        Assert.Equal("pdf", item.Metadata.GetProperty("format").GetString());
        var raw = item.Metadata.GetRawText();
        foreach (var forbidden in new[]
                 {
                     SentinelSecret,
                     SentinelPrompt,
                     SentinelRow,
                     SentinelPath,
                     SentinelBytes,
                     "documentBytes",
                     "rowValues",
                     "parameters",
                     "prompt",
                     "secret",
                     "path",
                 })
        {
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("documentBytes", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("rowValues", raw, StringComparison.OrdinalIgnoreCase);
        Assert.True(store.VerifyIntegrity().Valid);
    }

    [Fact]
    public void Safe_error_contract_never_echoes_unsafe_input()
    {
        foreach (var pair in ReportingErrorContract.Messages)
        {
            var problem = ReportingErrorContract.ProblemFor(pair.Key);
            Assert.Equal(pair.Key, problem.Code);
            Assert.Equal(pair.Value, problem.Message);
            Assert.False(string.IsNullOrWhiteSpace(problem.Message));
            Assert.DoesNotContain(SentinelSecret, problem.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelPrompt, problem.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelRow, problem.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelPath, problem.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelBytes, problem.Message, StringComparison.Ordinal);
        }

        var unsafeCode = $"{ReportingErrorCodes.RendererFailed}?secret={SentinelSecret}";
        var fallback = ReportingErrorContract.ProblemFor(unsafeCode);
        Assert.Equal(ReportingErrorCodes.RequestFailed, fallback.Code);
        Assert.DoesNotContain(SentinelSecret, fallback.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelSecret, fallback.Code, StringComparison.Ordinal);
        Assert.Equal(ReportingErrorCodes.RequestFailed, ReportingErrorContract.ProblemFor(null).Code);
    }

    private static ReportingAuditEvent WithMetadata(
        ReportingAuditEvent auditEvent,
        string key,
        object? value)
    {
        var metadata = new Dictionary<string, object?>(auditEvent.Metadata)
        {
            [key] = value,
        };
        return auditEvent with { Metadata = metadata };
    }

    private static ReportingAuditEvent SampleEvent(string eventType) =>
        eventType switch
        {
            ReportingAuditEvents.DefinitionPublished => new(
                eventType,
                "org_a",
                "publish",
                "report_definition",
                "report_definition:client_status",
                new Dictionary<string, object?>
                {
                    ["reportKey"] = "client_status",
                    ["version"] = 2,
                    ["changedFields"] = new[] { "title", "sections" },
                    ["outcome"] = "published",
                    ["projectId"] = "proj_1",
                }),
            ReportingAuditEvents.TemplatePublished => new(
                eventType,
                "org_a",
                "publish",
                "report_template",
                "report_template:default",
                new Dictionary<string, object?>
                {
                    ["templateKey"] = "default",
                    ["version"] = 1,
                    ["changedFields"] = new[] { "typography" },
                    ["outcome"] = "published",
                }),
            ReportingAuditEvents.DefinitionArchived => new(
                eventType,
                "org_a",
                "archive",
                "report_definition",
                "report_definition:client_status",
                new Dictionary<string, object?>
                {
                    ["reportKey"] = "client_status",
                    ["version"] = 2,
                    ["outcome"] = "archived",
                }),
            ReportingAuditEvents.TemplateArchived => new(
                eventType,
                "org_a",
                "archive",
                "report_template",
                "report_template:default",
                new Dictionary<string, object?>
                {
                    ["templateKey"] = "default",
                    ["version"] = 1,
                    ["outcome"] = "archived",
                }),
            ReportingAuditEvents.GenerationRequested => new(
                eventType,
                "org_a",
                "request",
                "report_generation",
                "gen_1",
                new Dictionary<string, object?>
                {
                    ["generationId"] = "gen_1",
                    ["reportKey"] = "client_status",
                    ["reportVersion"] = 2,
                    ["templateKey"] = "default",
                    ["templateVersion"] = 1,
                    ["format"] = "pdf",
                    ["scopeKind"] = "project",
                    ["projectId"] = "proj_1",
                    ["snapshotHash"] = new string('a', 64),
                    ["sourceRefs"] = new[] { "artifact:art_1:2" },
                    ["idempotencyKey"] = "request_1",
                }),
            ReportingAuditEvents.Generated => new(
                eventType,
                "org_a",
                "generate",
                "report_generation",
                "gen_1",
                new Dictionary<string, object?>
                {
                    ["generationId"] = "gen_1",
                    ["reportKey"] = "client_status",
                    ["reportVersion"] = 2,
                    ["templateKey"] = "default",
                    ["templateVersion"] = 1,
                    ["format"] = "pdf",
                    ["rendererId"] = "playwright",
                    ["rendererVersion"] = "1.2.3",
                    ["scopeKind"] = "project",
                    ["projectId"] = "proj_1",
                    ["snapshotHash"] = new string('a', 64),
                    ["outputHash"] = new string('b', 64),
                    ["rowCount"] = 42,
                    ["byteCount"] = 1024,
                    ["truncated"] = false,
                    ["sourceRefs"] = new[] { "artifact:art_1:2" },
                    ["warningCodes"] = new[] { "none" },
                    ["artifactId"] = "report_artifact",
                    ["artifactVersion"] = 1,
                }),
            ReportingAuditEvents.GenerationFailed => new(
                eventType,
                "org_a",
                "generate",
                "report_generation",
                "gen_1",
                new Dictionary<string, object?>
                {
                    ["generationId"] = "gen_1",
                    ["reportKey"] = "client_status",
                    ["reportVersion"] = 2,
                    ["templateKey"] = "default",
                    ["templateVersion"] = 1,
                    ["format"] = "pdf",
                    ["scopeKind"] = "organization",
                    ["errorCode"] = ReportingErrorCodes.RendererFailed,
                    ["rendererId"] = "playwright",
                    ["rendererVersion"] = "1.2.3",
                }),
            ReportingAuditEvents.GenerationCancelled => new(
                eventType,
                "org_a",
                "cancel",
                "report_generation",
                "gen_1",
                new Dictionary<string, object?>
                {
                    ["generationId"] = "gen_1",
                    ["reportKey"] = "client_status",
                    ["reportVersion"] = 2,
                    ["scopeKind"] = "project",
                    ["projectId"] = "proj_1",
                    ["format"] = "pdf",
                    ["templateKey"] = "default",
                    ["templateVersion"] = 1,
                    ["outcome"] = "cancelled",
                    ["reasonCode"] = "user_cancelled",
                }),
            ReportingAuditEvents.DocumentRead => new(
                eventType,
                "org_a",
                "read",
                "organization_document",
                "report_artifact",
                new Dictionary<string, object?>
                {
                    ["artifactId"] = "report_artifact",
                    ["artifactVersion"] = 1,
                    ["reportKey"] = "client_status",
                    ["reportVersion"] = 2,
                    ["scopeKind"] = "organization",
                    ["byteCount"] = 2048,
                    ["format"] = "pdf",
                    ["templateVersion"] = 1,
                    ["generationId"] = "gen_1",
                }),
            ReportingAuditEvents.DocumentDownloaded => new(
                eventType,
                "org_a",
                "download",
                "artifact",
                "report_artifact",
                new Dictionary<string, object?>
                {
                    ["artifactId"] = "report_artifact",
                    ["artifactVersion"] = 1,
                    ["reportKey"] = "client_status",
                    ["reportVersion"] = 2,
                    ["scopeKind"] = "project",
                    ["projectId"] = "proj_1",
                    ["byteCount"] = 2048,
                    ["format"] = "pdf",
                    ["templateVersion"] = 1,
                    ["generationId"] = "gen_1",
                }),
            _ => throw new InvalidOperationException($"No sample for {eventType}."),
        };

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-reporting-audit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
