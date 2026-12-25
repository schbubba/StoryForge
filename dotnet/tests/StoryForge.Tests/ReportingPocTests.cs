using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Core.Workflows;
using StoryForge.Operations;
using StoryForge.Reporting;
using StoryForge.Reporting.Renderers;
using Xunit.Abstractions;

namespace StoryForge.Tests;

/// <summary>
/// R13 two-shape POC acceptance run: project workflow deliverable business plan
/// (DOCX + PDF) and organization Operations status report (XLSX + PDF) using
/// only generic definitions, templates and data-provider bindings.
/// </summary>
public sealed class ReportingPocTests
{
    private static readonly DateTimeOffset AsOf = StableUtcNowPlusMinutes(10);
    private const string ProjectName = "POC business plan project";
    private const string SensitiveAssigner = "user_personal_secret";
    private const int WorkItemCount = 1001;

    private readonly ITestOutputHelper _output;

    public ReportingPocTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Poc_project_and_operations_reports_meet_section_9_acceptance()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartLocalAsync(data);
            using var client = server.CreateClient();
            var organizationId = OrganizationIds.LocalOrganization;
            var projectId = await CreateProjectAsync(client, ProjectName);

            var packagePath = Path.Combine(
                TestWorkflowPackages.AllDirectory,
                "statement-of-work");
            var loaded = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform)
                .Load(packagePath);
            Assert.True(loaded.IsValid);
            var package = loaded.Package!;
            SeedProjectDeliverable(data, projectId, packagePath, package);

            var runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var run = runs.GetRun("run_poc_plan");
            Assert.NotNull(run);
            Assert.Equal(WorkflowRunStatuses.Succeeded, run!.Status);
            Assert.Equal(1, await ProjectRunCountAsync(client, projectId));

            var operations = new OperationsStore(Path.Combine(data, "operations.db"));
            SeedOperations(operations, organizationId);
            Assert.Equal(WorkItemCount, operations.ExportPhase7Rows(
                organizationId,
                "work_items",
                null,
                null,
                ReportingLimits.MaxRowsPerTable).Rows.Count);

            await PublishAsync(
                client,
                organizationId,
                Template(organizationId),
                ProjectBusinessPlanDefinition(organizationId, package.Id, package.Version),
                OperationsStatusDefinition(organizationId));

            var projectDocx = await GenerateAsync(
                client,
                $"/api/projects/{projectId}",
                "poc-project-business-plan",
                ReportFormats.Docx,
                "poc-project-docx");
            var projectPdf = await GenerateAsync(
                client,
                $"/api/projects/{projectId}",
                "poc-project-business-plan",
                ReportFormats.Pdf,
                "poc-project-pdf");
            var orgXlsx = await GenerateAsync(
                client,
                $"/api/organizations/{organizationId}",
                "poc-operations-status",
                ReportFormats.Xlsx,
                "poc-operations-xlsx");
            var orgPdf = await GenerateAsync(
                client,
                $"/api/organizations/{organizationId}",
                "poc-operations-status",
                ReportFormats.Pdf,
                "poc-operations-pdf");

            _output.WriteLine(string.Join(
                " | ",
                "R13 POC timings (ms):",
                $"project-docx={projectDocx.ElapsedMs}",
                $"project-pdf={projectPdf.ElapsedMs}",
                $"operations-xlsx={orgXlsx.ElapsedMs}",
                $"operations-pdf={orgPdf.ElapsedMs}",
                $"project-docx-bytes={projectDocx.Bytes.Length}",
                $"project-pdf-bytes={projectPdf.Bytes.Length}",
                $"operations-xlsx-bytes={orgXlsx.Bytes.Length}",
                $"operations-pdf-bytes={orgPdf.Bytes.Length}",
                $"os={Environment.OSVersion.VersionString}",
                $"runtime={Environment.Version}"));

            // Project scope: two formats, versions, lineage, downloads and audit.
            Assert.Equal("docx.openxml", projectDocx.Job.GetProperty("rendererId").GetString());
            Assert.Equal(
                "1.0.0+openxml.3.5.1",
                projectDocx.Job.GetProperty("rendererVersion").GetString());
            Assert.Equal(
                "report:poc-project-business-plan:docx",
                projectDocx.Job.GetProperty("outputArtifactId").GetString());
            Assert.Equal(1, projectDocx.Job.GetProperty("outputArtifactVersion").GetInt32());
            Assert.Equal("PK", Encoding.ASCII.GetString(projectDocx.Bytes, 0, 2));
            var docxText = ZipText(projectDocx.Bytes);
            Assert.Contains("word/document.xml", ZipEntryNames(projectDocx.Bytes));
            Assert.Contains(ProjectName, docxText, StringComparison.Ordinal);
            Assert.Contains("statement-of-work:draft", docxText, StringComparison.Ordinal);
            Assert.Contains("run_poc_plan", docxText, StringComparison.Ordinal);
            Assert.Contains("Step ID", docxText, StringComparison.Ordinal);
            Assert.Equal("project", projectDocx.SourceType("projectInfo"));
            Assert.Equal(projectId, projectDocx.SourceId("projectInfo"));
            Assert.Equal("artifact", projectDocx.SourceType("deliverable"));
            Assert.Equal("statement-of-work:draft", projectDocx.SourceId("deliverable"));
            Assert.Equal("1", projectDocx.SourceVersion("deliverable"));

            Assert.Equal(PdfReportRenderer.Id, projectPdf.Job.GetProperty("rendererId").GetString());
            Assert.Equal(
                PdfReportRenderer.Version,
                projectPdf.Job.GetProperty("rendererVersion").GetString());
            Assert.True(
                projectPdf.Bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8),
                "Project PDF must have a PDF header.");
            Assert.Contains(
                PdfDateStamp(),
                Encoding.Latin1.GetString(projectPdf.Bytes),
                StringComparison.Ordinal);
            Assert.EndsWith(
                $"/api/projects/{projectId}/reporting/generations/{projectPdf.Job.GetProperty("generationId").GetString()}/download",
                projectPdf.Job.GetProperty("outputContentUrl").GetString());
            Assert.Equal("artifact", projectPdf.SourceType("deliverable"));
            var sourceEdges = runs.ArtifactParents(
                projectId,
                "report:poc-project-business-plan:docx",
                1);
            Assert.Contains(
                sourceEdges,
                edge => edge.ParentArtifactId == "statement-of-work:draft"
                    && edge.ParentVersion == 1);
            var refreshed = await RefreshAsync(
                client,
                $"/api/projects/{projectId}",
                projectDocx.Job.GetProperty("generationId").GetString()!,
                AsOf.AddMinutes(5),
                "poc-project-docx-refresh");
            Assert.Equal(
                projectDocx.Job.GetProperty("outputArtifactId").GetString(),
                refreshed.Job.GetProperty("outputArtifactId").GetString());
            Assert.Equal(2, refreshed.Job.GetProperty("outputArtifactVersion").GetInt32());
            Assert.NotEqual(
                projectDocx.Job.GetProperty("outputSha256").GetString(),
                refreshed.Job.GetProperty("outputSha256").GetString());
            Assert.Equal("refresh", refreshed.Job.GetProperty("requestKind").GetString());
            Assert.Contains(
                runs.ArtifactParents(
                    projectId,
                    "report:poc-project-business-plan:docx",
                    2),
                edge => edge.ParentArtifactId == "report:poc-project-business-plan:docx"
                    && edge.ParentVersion == 1);
            Assert.Equal(1, await ProjectRunCountAsync(client, projectId));
            Assert.Equal(WorkflowRunStatuses.Succeeded, runs.GetRun("run_poc_plan")!.Status);

            // Organization scope: XLSX + PDF, truncation, sensitive exclusion,
            // org-scoped documents and lineage.
            Assert.Equal(XlsxReportRenderer.Id, orgXlsx.Job.GetProperty("rendererId").GetString());
            Assert.Equal(
                XlsxReportRenderer.Version,
                orgXlsx.Job.GetProperty("rendererVersion").GetString());
            Assert.Equal(
                "report:poc-operations-status:xlsx",
                orgXlsx.Job.GetProperty("outputArtifactId").GetString());
            Assert.Equal("PK", Encoding.ASCII.GetString(orgXlsx.Bytes, 0, 2));
            var xlsxText = ZipText(orgXlsx.Bytes);
            Assert.Contains("xl/workbook.xml", ZipEntryNames(orgXlsx.Bytes));
            Assert.Contains(
                $"Showing 1000 of {WorkItemCount} rows (truncated).",
                xlsxText,
                StringComparison.Ordinal);
            Assert.DoesNotContain(SensitiveAssigner, xlsxText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("assignee", xlsxText, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("operations", orgXlsx.SourceType("summary"));
            Assert.Equal(organizationId, orgXlsx.SourceId("summary"));
            Assert.Equal("operations", orgXlsx.SourceType("workItems"));
            Assert.Equal(organizationId, orgXlsx.SourceId("workItems"));
            Assert.Equal("operations", orgXlsx.SourceType("events"));
            Assert.Equal(organizationId, orgXlsx.SourceId("events"));

            Assert.Equal(PdfReportRenderer.Id, orgPdf.Job.GetProperty("rendererId").GetString());
            Assert.Equal(
                PdfReportRenderer.Version,
                orgPdf.Job.GetProperty("rendererVersion").GetString());
            Assert.True(orgPdf.Bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8));
            Assert.Contains(
                PdfDateStamp(),
                Encoding.Latin1.GetString(orgPdf.Bytes),
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                SensitiveAssigner,
                Encoding.Latin1.GetString(orgPdf.Bytes),
                StringComparison.OrdinalIgnoreCase);

            var store = new ReportingStore(Path.Combine(data, "reporting.db"));
            var snapshot = store.GetSnapshotContent(
                organizationId,
                orgXlsx.Job.GetProperty("generationId").GetString()!,
                DateTimeOffset.UtcNow);
            Assert.NotNull(snapshot);
            var snapshotJson = Encoding.UTF8.GetString(snapshot!.Content);
            Assert.Contains("\"truncated\":true", snapshotJson, StringComparison.Ordinal);
            Assert.Contains("\"bindingId\":\"workItems\"", snapshotJson, StringComparison.Ordinal);
            Assert.Contains("\"bindingId\":\"events\"", snapshotJson, StringComparison.Ordinal);
            Assert.DoesNotContain(SensitiveAssigner, snapshotJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("assignee", snapshotJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"payload\"", snapshotJson, StringComparison.OrdinalIgnoreCase);

            var pdfArtifactId = orgPdf.Job.GetProperty("outputArtifactId").GetString()!;
            var pdfArtifactVersion = orgPdf.Job.GetProperty("outputArtifactVersion").GetInt32();
            var stored = runs.GetOrganizationDocumentContent(
                organizationId,
                pdfArtifactId,
                pdfArtifactVersion);
            Assert.NotNull(stored);
            Assert.True(orgPdf.Bytes.AsSpan().SequenceEqual(stored!.Bytes));
            var organizationDocuments = Path.Combine(
                data,
                "organizations",
                organizationId,
                "documents");
            Assert.True(Directory.Exists(organizationDocuments));
            Assert.NotEmpty(Directory.EnumerateFiles(organizationDocuments, "*", SearchOption.AllDirectories));
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await client.GetAsync(
                    $"/api/projects/{projectId}/reporting/generations/{orgPdf.Job.GetProperty("generationId").GetString()}")).StatusCode);

            // Every POC generation is audited with renderer, hash and truncation
            // metadata but without document bytes, rows, parameters or sensitive values.
            var generatedEvents = await WaitForAuditEventsAsync(client, "report.generated", 5);
            var expected = new[]
            {
                projectDocx.Job,
                projectPdf.Job,
                refreshed.Job,
                orgXlsx.Job,
                orgPdf.Job,
            };
            foreach (var job in expected)
            {
                var generationId = job.GetProperty("generationId").GetString()!;
                var audit = Assert.Single(
                    generatedEvents,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == generationId);
                var metadata = audit.GetProperty("metadata");
                Assert.Equal(
                    job.GetProperty("rendererId").GetString(),
                    metadata.GetProperty("rendererId").GetString());
                Assert.Equal(
                    job.GetProperty("rendererVersion").GetString(),
                    metadata.GetProperty("rendererVersion").GetString());
                Assert.Equal(
                    job.GetProperty("outputSha256").GetString(),
                    metadata.GetProperty("outputHash").GetString());
                Assert.Equal(
                    job.GetProperty("format").GetString(),
                    metadata.GetProperty("format").GetString());
                Assert.False(string.IsNullOrWhiteSpace(
                    metadata.GetProperty("snapshotHash").GetString()));
                var serialized = audit.GetRawText();
                Assert.DoesNotContain(SensitiveAssigner, serialized, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("assignee", serialized, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("\"payload\"", serialized, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(data, serialized, StringComparison.OrdinalIgnoreCase);
                Assert.False(metadata.TryGetProperty("parameters", out _));
            }

            var xlsxAudit = Assert.Single(
                generatedEvents,
                item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                    == orgXlsx.Job.GetProperty("generationId").GetString());
            Assert.True(xlsxAudit.GetProperty("metadata").GetProperty("truncated").GetBoolean());

            var pdfAudit = Assert.Single(
                generatedEvents,
                item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                    == orgPdf.Job.GetProperty("generationId").GetString());
            Assert.True(pdfAudit.GetProperty("metadata").GetProperty("truncated").GetBoolean());
        }
        finally
        {
            Delete(data);
        }
    }

    private static void SeedProjectDeliverable(
        string data,
        string projectId,
        string packagePath,
        WorkflowPackage package)
    {
        var content = """{"text":"POC business plan draft"}""";
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();
        var directory = ProjectStorage.ArtifactsDirectory(
            Path.Combine(data, "runs.db"),
            projectId);
        Directory.CreateDirectory(directory);
        var fileName = hash + ".json";
        File.WriteAllBytes(Path.Combine(directory, fileName), bytes);
        var runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
        runs.CreateRun(
            "run_poc_plan",
            package,
            "{}",
            null,
            null,
            projectId,
            new string('a', 64),
            packagePath);
        runs.Transition(
            "run_poc_plan",
            WorkflowRunStatuses.Succeeded,
            null,
            "run.succeeded");
        runs.AddArtifact(new WorkflowArtifactRecord(
            "run_poc_plan",
            "draft",
            1,
            hash,
            "application/json",
            ProjectStorage.ArtifactRelativePath(projectId, fileName),
            bytes.LongLength,
            "step:draft#1",
            DateTimeOffset.UtcNow.AddMinutes(-1)));
    }

    private static void SeedOperations(OperationsStore operations, string organizationId)
    {
        ReportingProviderTestSupport.SeedOperationTypes(operations, organizationId);
        var actor = new OperationsActor("human", UserIds.LocalOwner);
        var operation = operations.CreateOperation(
            organizationId,
            "engagement",
            null,
            "POC Operations engagement",
            null,
            null,
            null,
            null,
            ReportingProviderTestSupport.Json(
                """{"engagement_summary":"POC status","service_line":"advisory"}"""),
            actor,
            AsOf.AddHours(-2));
        string? firstWorkItemId = null;
        for (var index = 0; index < WorkItemCount; index++)
        {
            var created = operations.CreateWorkItem(
                organizationId,
                new WorkItemCreateInput(
                    "task",
                    $"POC work item {index:D4}",
                    null,
                    index % 3 == 0 ? "high" : "normal",
                    operation.OperationId,
                    null,
                    AsOf.AddHours(1).AddMinutes(index),
                    null,
                    null),
                actor,
                AsOf.AddHours(-1).AddSeconds(index));
            firstWorkItemId ??= created.Current.WorkItemId;
        }

        Assert.NotNull(firstWorkItemId);
        Assert.NotNull(operations.AssignWorkItem(
            organizationId,
            firstWorkItemId!,
            "person",
            SensitiveAssigner,
            null,
            null,
            actor,
            AsOf.AddMinutes(-5)));
    }

    private static async Task PublishAsync(
        HttpClient client,
        string organizationId,
        ReportTemplate template,
        ReportDefinition projectDefinition,
        ReportDefinition organizationDefinition)
    {
        using (var created = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/templates",
            template with { Version = 0 }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        using (var published = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
            null))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        }

        foreach (var definition in new[] { projectDefinition, organizationDefinition })
        {
            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                definition with { Version = 0 }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/{definition.ReportKey}/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }
        }
    }

    private static async Task<GenerationResult> GenerateAsync(
        HttpClient client,
        string scopePath,
        string reportKey,
        string format,
        string idempotencyKey)
    {
        var stopwatch = Stopwatch.StartNew();
        string generationId;
        using (var accepted = await SendAsync(
            client,
            HttpMethod.Post,
            $"{scopePath}/reporting/generations",
            new
            {
                reportKey,
                definitionVersion = 1,
                templateKey = "default-project",
                templateVersion = 1,
                format,
                parameters = new Dictionary<string, string?>(),
                asOf = AsOf,
                timeZone = "UTC",
                locale = "en-US",
            },
            idempotencyKey: idempotencyKey))
        {
            var body = await accepted.Content.ReadAsStringAsync();
            Assert.True(accepted.StatusCode == HttpStatusCode.Accepted, body);
            using var json = JsonDocument.Parse(body);
            generationId = json.RootElement.GetProperty("generationId").GetString()!;
        }

        var completed = await WaitForStateAsync(
            client,
            $"{scopePath}/reporting/generations/{generationId}",
            "completed");
        var contentUrl = completed.GetProperty("outputContentUrl").GetString();
        Assert.False(string.IsNullOrWhiteSpace(contentUrl));
        using var download = await client.GetAsync(contentUrl);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        stopwatch.Stop();
        return new GenerationResult(completed, bytes, stopwatch.ElapsedMilliseconds);
    }

    private static async Task<GenerationResult> RefreshAsync(
        HttpClient client,
        string scopePath,
        string generationId,
        DateTimeOffset asOf,
        string idempotencyKey)
    {
        var stopwatch = Stopwatch.StartNew();
        string refreshedId;
        using (var accepted = await SendAsync(
            client,
            HttpMethod.Post,
            $"{scopePath}/reporting/generations/{generationId}/refresh",
            new { asOf },
            idempotencyKey: idempotencyKey))
        {
            var body = await accepted.Content.ReadAsStringAsync();
            Assert.True(accepted.StatusCode == HttpStatusCode.Accepted, body);
            using var json = JsonDocument.Parse(body);
            refreshedId = json.RootElement.GetProperty("generationId").GetString()!;
        }

        var completed = await WaitForStateAsync(
            client,
            $"{scopePath}/reporting/generations/{refreshedId}",
            "completed");
        var contentUrl = completed.GetProperty("outputContentUrl").GetString();
        Assert.False(string.IsNullOrWhiteSpace(contentUrl));
        using var download = await client.GetAsync(contentUrl);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        stopwatch.Stop();
        return new GenerationResult(completed, bytes, stopwatch.ElapsedMilliseconds);
    }

    private static ReportTemplate Template(string organizationId) =>
        new(
            ReportingSchemaVersions.Template,
            organizationId,
            "default-project",
            1,
            ReportDefinitionStatuses.Draft,
            "Default project template",
            new ReportPageSettings(),
            new ReportTypography(["Segoe UI", "Arial", "sans-serif"]),
            HeaderText: null,
            FooterText: "Confidential report",
            LogoAssetId: null,
            AllowedBlocks: ReportBlockKinds.All.ToArray());

    private static ReportDefinition ProjectBusinessPlanDefinition(
        string organizationId,
        string workflowId,
        string workflowVersion) =>
        new(
            ReportingSchemaVersions.Definition,
            organizationId,
            "poc-project-business-plan",
            1,
            ReportDefinitionStatuses.Draft,
            "POC project business plan",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Docx, ReportFormats.Pdf],
            [],
            [
                new ReportBinding(
                    "projectInfo",
                    "project.metadata",
                    new Dictionary<string, string?>()),
                new ReportBinding(
                    "deliverable",
                    "project.deliverable",
                    new Dictionary<string, string?>
                    {
                        ["workflowId"] = workflowId,
                        ["workflowVersion"] = workflowVersion,
                        ["outputName"] = "draft",
                    }),
            ],
            [
                new ReportSectionDefinition(
                    ReportBlockKinds.Heading,
                    Text: "Project business plan"),
                new ReportSectionDefinition(
                    ReportBlockKinds.KeyValue,
                    Title: "Project summary",
                    BindingId: "projectInfo",
                    Columns: ["name", "status"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Workflow deliverable",
                    BindingId: "deliverable",
                    Columns:
                    [
                        "workflow_id",
                        "output_name",
                        "artifact_id",
                        "artifact_version",
                        "run_id",
                        "step_id",
                        "status",
                    ]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Lineage,
                    Title: "Lineage"),
            ],
            new ReportTemplateReference("default-project", 1));

    private static ReportDefinition OperationsStatusDefinition(string organizationId) =>
        new(
            ReportingSchemaVersions.Definition,
            organizationId,
            "poc-operations-status",
            1,
            ReportDefinitionStatuses.Draft,
            "POC Operations status report",
            new ReportScope(ReportScopeKinds.Organization),
            [ReportFormats.Xlsx, ReportFormats.Pdf],
            [],
            [
                new ReportBinding(
                    "summary",
                    "operations.summary",
                    new Dictionary<string, string?>()),
                new ReportBinding(
                    "workItems",
                    "operations.work_items",
                    new Dictionary<string, string?>()),
                new ReportBinding(
                    "events",
                    "operations.events",
                    new Dictionary<string, string?>()),
            ],
            [
                new ReportSectionDefinition(
                    ReportBlockKinds.Heading,
                    Text: "Operations status report"),
                new ReportSectionDefinition(
                    ReportBlockKinds.Metrics,
                    Title: "Counts",
                    BindingId: "summary",
                    Metrics: ["primary_value"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Summary rows",
                    BindingId: "summary",
                    Columns: ["key", "label", "primary_value", "time_zone"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Work items",
                    BindingId: "workItems",
                    Columns:
                    [
                        "work_item_id",
                        "kind",
                        "status",
                        "priority",
                        "due_at",
                    ]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Events",
                    BindingId: "events",
                    Columns: ["event_type", "subject_type", "subject_id", "occurred_at"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Lineage,
                    Title: "Lineage"),
            ],
            new ReportTemplateReference("default-project", 1));

    private sealed record GenerationResult(
        JsonElement Job,
        byte[] Bytes,
        long ElapsedMs)
    {
        public string? SourceType(string bindingId) => Source(bindingId)?.GetProperty("sourceType").GetString();

        public string? SourceId(string bindingId) => Source(bindingId)?.GetProperty("sourceId").GetString();

        public string? SourceVersion(string bindingId) =>
            Source(bindingId)?.GetProperty("sourceVersion").GetString();

        private JsonElement? Source(string bindingId)
        {
            foreach (var source in Job.GetProperty("sources").EnumerateArray())
            {
                if (source.GetProperty("bindingId").GetString() == bindingId)
                {
                    return source;
                }
            }

            return null;
        }
    }

    private static DateTimeOffset StableUtcNowPlusMinutes(int minutes)
    {
        var value = DateTimeOffset.UtcNow.AddMinutes(minutes);
        return new DateTimeOffset(
            value.Year,
            value.Month,
            value.Day,
            value.Hour,
            value.Minute,
            value.Second,
            TimeSpan.Zero);
    }

    private static string PdfDateStamp() =>
        $"D:{AsOf.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}+00'00'";

    private static string ZipText(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var builder = new StringBuilder();
        foreach (var entry in archive.Entries)
        {
            if (entry.Length == 0)
            {
                continue;
            }

            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            builder.AppendLine(reader.ReadToEnd());
        }

        return builder.ToString();
    }

    private static HashSet<string> ZipEntryNames(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        return archive.Entries.Select(entry => entry.FullName).ToHashSet(StringComparer.Ordinal);
    }

    private static async Task<int> ProjectRunCountAsync(HttpClient client, string projectId)
    {
        using var response = await client.GetAsync("/api/projects");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var listed = Assert.Single(
            json.RootElement.EnumerateArray(),
            item => item.GetProperty("projectId").GetString() == projectId);
        return listed.GetProperty("runCount").GetInt32();
    }

    private static async Task<WebServerHandle> StartLocalAsync(string data)
    {
        var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = server.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = server.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return server;
    }

    private static async Task<string> CreateProjectAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/projects", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("projectId").GetString()!;
    }

    private static async Task<JsonElement> WaitForStateAsync(
        HttpClient client,
        string path,
        string state)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);
            var current = document.RootElement.GetProperty("state").GetString();
            if (current == state)
            {
                return document.RootElement.Clone();
            }

            if (current is "failed" or "cancelled")
            {
                throw new InvalidOperationException(
                    $"The generation reached state '{current}': {body}");
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException($"The generation did not reach state '{state}'.");
    }

    private static async Task<List<JsonElement>> WaitForAuditEventsAsync(
        HttpClient client,
        string eventType,
        int minimum)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var items = await AuditAsync(client, eventType);
            if (items.Count >= minimum)
            {
                return items;
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException(
            $"Audit events '{eventType}' did not reach {minimum}.");
    }

    private static async Task<List<JsonElement>> AuditAsync(
        HttpClient client,
        string eventType)
    {
        using var response = await client.GetAsync(
            $"/api/audit/events?eventType={Uri.EscapeDataString(eventType)}&limit=200");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(item => item.Clone())
            .ToList();
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? csrf = null,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (csrf is not null)
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-reporting-poc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
