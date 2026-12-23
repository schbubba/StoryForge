using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Batches;
using StoryForge.App.Web.Exports;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Settings;
using StoryForge.App.Web.SystemApi;
using StoryForge.App.Web.Uploads;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>The workflow API uses the conductor and publishes a stable contract.</summary>
public sealed class WorkflowApiTests
{
    private const string Org = OrganizationIds.LocalOrganization;

    [Fact]
    public void Web_options_accept_a_workflow_directory()
    {
        var options = WebCommandOptions.Parse(["--workflows", "custom-workflows"]);

        Assert.Equal("custom-workflows", options.WorkflowsDirectory);
    }

    [Fact]
    public void Service_lists_inspects_and_validates_packages()
    {
        var service = new WorkflowApiService(WorkflowsDirectory());

        var list = service.List(Org);

        Assert.Empty(list.Diagnostics);
        Assert.Equal(5, list.Packages.Count);
        Assert.Contains(list.Packages, package => package.Id == "example-story");
        Assert.Contains(list.Packages, package => package.Id == "statement-of-work");
        Assert.Contains(list.Packages, package => package.Id == "workflow-idea-research");
        Assert.DoesNotContain(
            list.Packages,
            package => package.Id is "short-drama-episode" or "short-drama-production");

        var archived = new WorkflowApiService(ArchiveWorkflowsDirectory());
        var archivedList = archived.List(Org);
        Assert.Empty(archivedList.Diagnostics);
        Assert.Equal(2, archivedList.Packages.Count);
        var summary = archivedList.Packages.Single(package => package.Id == "short-drama-episode");
        Assert.Equal("short-drama-episode", summary.Path);
        Assert.Equal("video", summary.Category);
        Assert.Equal("short-drama", summary.Subcategory);

        var validation = archived.Validate(Org, summary.Path);
        Assert.True(validation.Valid);
        Assert.Equal("short-drama-episode", validation.Id);

        var detail = archived.Find(Org, "short-drama-episode", "1.0.0").Package;

        Assert.NotNull(detail);
        Assert.Equal("short-drama-episode", detail.Path);
        Assert.Equal("video", detail.Category);
        Assert.Equal("short-drama", detail.Subcategory);
        Assert.False(string.IsNullOrWhiteSpace(detail.Schema));
        Assert.Equal(3, detail.Steps.Count);
        Assert.Equal(2, detail.Inputs.Count);
        Assert.Equal(
            new[] { "brief", "context" },
            detail.Inputs.Select(input => input.Name));
        Assert.All(detail.Inputs, input => Assert.True(input.Required));
        Assert.All(detail.Models, model => Assert.False(Path.IsPathRooted(model.Path)));
        Assert.Empty(detail.Outputs);
        var kit = service.Find(Org, "freelancer-onboarding-kit", "1.0.0").Package;
        Assert.NotNull(kit);
        Assert.Contains(
            kit.Outputs,
            output => output.Name == "kit"
                && output.Model == "models/bundle-asset.yaml"
                && output.From == "bundle.bundle");
        var plan = detail.Steps
            .Single(step => step.Id == "draft")
            .Inputs
            .Single(input => input.Name == "plan");
        Assert.Equal("models/episode-outline.yaml", plan.Model);
        Assert.Equal("outline.plan", plan.From);
        var cast = detail.Models
            .Single(model => model.Id == "episode-brief")
            .Fields
            .Single(field => field.Name == "cast");
        Assert.Equal("reference", cast.Items?.Type);
        Assert.Equal("models/cast-member.yaml", cast.Items?.Model);
        Assert.Null(service.Find(Org, "missing", "1.0.0").Package);
    }

    [Fact]
    public void Service_validates_a_package_path_and_rejects_escape()
    {
        var root = TemporaryDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "broken"));
            var service = new WorkflowApiService(root);

            var invalid = service.Validate(Org, "broken");

            Assert.False(invalid.Valid);
            Assert.Null(invalid.Id);
            Assert.Contains(
                invalid.Diagnostics,
                diagnostic => diagnostic.Code == "package.manifest-missing");

            Assert.Throws<ArgumentException>(() => service.Validate(Org, "../outside"));
            Assert.Throws<ArgumentException>(() => service.Validate(Org, "/outside"));
            Assert.Throws<ArgumentException>(
                () => service.Validate(Org, "broken/../broken"));
            Assert.Throws<ArgumentException>(
                () => service.Validate(Org, "broken/./workflow.yaml"));

            Directory.CreateDirectory(Path.Combine(root, ".hidden"));
            var hidden = service.Validate(Org, ".hidden");
            Assert.Equal(".hidden", hidden.Path);
            Assert.False(hidden.Valid);
            Assert.Contains(
                hidden.Diagnostics,
                diagnostic => diagnostic.Code == "package.manifest-missing");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Service_reports_a_missing_root_without_an_absolute_path()
    {
        var parent = TemporaryDirectory();
        try
        {
            var root = Path.Combine(parent, "missing");
            var service = new WorkflowApiService(root);

            var list = service.List(Org);

            var diagnostic = Assert.Single(list.Diagnostics);
            Assert.Equal("package.discovery-failed", diagnostic.Code);
            Assert.DoesNotContain(root, diagnostic.Message);
            Assert.DoesNotContain(root.Replace('\\', '/'), diagnostic.Message);
        }
        finally
        {
            Delete(parent);
        }
    }

    [Fact]
    public void Service_attributes_a_broken_package_to_its_relative_path()
    {
        var root = TemporaryDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "broken"));
            var service = new WorkflowApiService(root);

            var list = service.List(Org);

            var diagnostic = Assert.Single(list.Diagnostics);
            Assert.Equal("package.manifest-missing", diagnostic.Code);
            Assert.Equal("broken", diagnostic.Package);
            Assert.DoesNotContain(root, diagnostic.Message);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Service_exposes_the_shared_input_and_output_schemas()
    {
        var service = new WorkflowApiService(WorkflowsDirectory());
        var detail = service.Find(Org, "workflow-idea-research", "1.0.0").Package;
        Assert.NotNull(detail);
        var loaded = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform)
            .Load(Path.Combine(WorkflowsDirectory(), "workflow-idea-research"));
        Assert.True(loaded.IsValid);
        Assert.Equal(
            WorkflowJsonSchemaBuilder.BuildInputs(loaded.Package!).ToJsonString(),
            detail!.InputSchema.ToJsonString());
        Assert.Equal(
            WorkflowJsonSchemaBuilder.BuildOutputs(loaded.Package!).ToJsonString(),
            detail.OutputSchema.ToJsonString());
        Assert.True(detail.InputSchema["properties"]!.AsObject().ContainsKey("brief"));
        Assert.Equal(
            ["report", "dossier"],
            detail.OutputSchema["required"]!
                .AsArray()
                .Select(node => node!.GetValue<string>())
                .ToArray());
        var example = service.Find(Org, "example-story", "1.0.0").Package;
        Assert.NotNull(example);
        Assert.Empty(example!.OutputSchema);
    }

    [Fact]
    public void Service_lists_the_supported_contracts()
    {
        var contracts = new WorkflowApiService(WorkflowsDirectory()).Contracts();

        Assert.Contains(contracts.StepTypes, type => type.Id == "plan.generate");
        var generate = contracts.StepTypes.Single(type => type.Id == "text.generate");
        Assert.Contains(generate.Inputs, port => port.Name == "plan");
        Assert.Contains(generate.Inputs, port => port.Name == "structuredContext");
        Assert.Contains(
            contracts.Capabilities,
            capability => capability.Id == "text-generation" && capability.Version == "1.0.0");
    }

    [Fact]
    public void OpenApi_document_covers_the_workflow_routes_and_schemas()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepositoryRoot(), "openapi.app.json")));
        var paths = document.RootElement.GetProperty("paths");
        foreach (var path in new[]
        {
            "/api/workflows",
            "/api/workflows/{id}/{version}",
            "/api/workflows/validate",
            "/api/workflow-contracts",
            "/api/runs",
            "/api/runs/{runId}",
            "/api/runs/{runId}/cancel",
            "/api/runs/{runId}/artifacts",
            "/api/runs/{runId}/steps",
            "/api/runs/{runId}/retry",
            "/api/runs/{runId}/steps/{stepId}/retry",
            "/api/runs/{runId}/steps/{stepId}/decision",
            "/api/runs/{runId}/events",
            "/api/runs/{runId}/resume",
            "/api/workflows/{id}/{version}/export",
            "/api/workflow-builder/templates",
            "/api/workflow-builder/drafts",
            "/api/workflow-builder/drafts/{draftId}",
            "/api/workflow-builder/drafts/{draftId}/validate",
            "/api/workflow-builder/drafts/{draftId}/export",
            "/api/workflow-builder/drafts/{draftId}/publish",
            "/api/workflow-builder/import",
            "/api/workflow-builder/versions/{id}",
            "/api/workflow-builder/drafts/{draftId}/test",
            "/api/health",
            "/api/health/ready",
            "/api/health/ready/summary",
            "/api/info",
            "/api/batches",
            "/api/batches/{batchId}",
            "/api/batches/{batchId}/cancel",
            "/api/projects",
            "/api/projects/{projectId}",
            "/api/projects/{projectId}/archive",
            "/api/projects/{projectId}/restore",
            "/api/projects/{projectId}/exports",
            "/api/exports/{exportId}",
            "/api/projects/{projectId}/uploads",
            "/api/projects/{projectId}/uploads/{artifactId}",
            "/api/settings",
            "/api/connections",
            "/api/connections/{connectionId}",
            "/api/connections/{connectionId}/credential",
            "/api/connections/{connectionId}/verify",
            "/api/projects/{projectId}/connections",
            "/api/projects/{projectId}/connections/{connectionId}",
            "/api/settings/providers",
            "/api/settings/providers/{providerId}",
            "/api/settings/providers/{providerId}/credential",
            "/api/settings/providers/{providerId}/verify",
            "/api/settings/providers/{providerId}/models",
            "/api/settings/providers/{providerId}/models/{modelId}/load",
            "/api/settings/providers/{providerId}/models/{modelId}/unload",
            "/api/settings/models",
            "/api/settings/backups",
            "/api/settings/diagnostics",
            "/api/settings/diagnostics/{bundleId}",
            "/api/settings/tls",
            "/api/settings/tls/ca",
            "/api/settings/tls/generate",
            "/api/settings/tls/import",
            "/api/auth/setup",
            "/api/auth/login",
            "/api/auth/logout",
            "/api/auth/me",
            "/api/user/preferences",
            "/api/auth/devices",
            "/api/auth/devices/{id}",
            "/api/auth/tokens",
            "/api/auth/tokens/{id}",
            "/api/auth/pairing-codes",
            "/pair",
            "/openapi.app.json",
        })
        {
            Assert.True(paths.TryGetProperty(path, out _), path);
        }

        var schemas = document.RootElement
            .GetProperty("components")
            .GetProperty("schemas");
        foreach (var schema in new[]
        {
            "WorkflowRunSteps",
            "WorkflowRunAttempt",
            "WorkflowRetryRefused",
            "HostSettings",
            "HostSettingsUpdateRequest",
            "AuthMe",
            "UserPreferences",
            "UserPreferencesUpdateRequest",
            "Connection",
            "ConnectionVerificationSummary",
            "ConnectionList",
            "ConnectionCreateRequest",
            "ConnectionUpdateRequest",
            "ConnectionCredentialRequest",
            "ConnectionCredentialStatus",
            "ConnectionGrantRequest",
            "ProjectConnectionGrant",
            "ProjectConnectionGrantList",
            "ProviderSettings",
            "ProviderSettingsList",
            "ProviderCredentialRequest",
            "ProviderCredentialStatus",
            "ProviderUpdateRequest",
            "ProviderVerificationRequest",
            "ProviderVerification",
            "ProviderModel",
            "ProviderModelList",
            "RuntimeModelList",
            "HostBackup",
            "HostBackupList",
            "DiagnosticsBundle",
            "TlsStatus",
            "TlsImportRequest",
            "WorkflowListResponse",
            "WorkflowPackageDetail",
            "WorkflowOutput",
            "WorkflowValidationRequest",
            "WorkflowValidationResponse",
            "WorkflowContractsResponse",
            "WorkflowBuilderTemplate",
            "WorkflowBuilderDraftSummary",
            "WorkflowBuilderDraft",
            "WorkflowBuilderDraftContent",
            "WorkflowBuilderCreateRequest",
            "WorkflowBuilderDiagnostic",
            "WorkflowBuilderValidationResponse",
            "WorkflowBuilderExport",
            "WorkflowBuilderImportRequest",
            "WorkflowBuilderPublishResponse",
            "WorkflowBuilderTestRunRequest",
            "WorkflowErrorResponse",
            "ProjectSummary",
            "ProjectDetail",
            "Health",
            "HealthCheck",
            "Readiness",
            "ReadinessSummary",
            "Info",
            "Export",
            "ExportBlocked",
            "UploadResult",
            "BatchCreateRequest",
            "BatchItem",
            "BatchChild",
            "BatchSummary",
            "BatchDetail",
        })
        {
            Assert.True(schemas.TryGetProperty(schema, out _), schema);
        }
    }

    [Fact]
    public void OpenApi_schemas_match_the_dtos()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepositoryRoot(), "openapi.app.json")));
        var schemas = document.RootElement
            .GetProperty("components")
            .GetProperty("schemas");

        foreach (var (type, name) in DocumentedDtos)
        {
            Assert.True(schemas.TryGetProperty(name, out var schema), name);
            var documented = schema.GetProperty("properties")
                .EnumerateObject()
                .Select(property => property.Name)
                .ToHashSet(StringComparer.Ordinal);
            var dto = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name))
                .ToHashSet(StringComparer.Ordinal);
            Assert.True(
                dto.SetEquals(documented),
                $"{name}: DTO has {string.Join(", ", dto.Except(documented))}; "
                + $"document has {string.Join(", ", documented.Except(dto))}");
        }
    }

    [Fact]
    public async Task Host_serializes_missing_category_and_subcategory_as_null()
    {
        var parent = TemporaryDirectory();
        try
        {
            var root = Path.Combine(parent, "workflows");
            var package = Path.Combine(root, "example-story");
            CopyDirectory(Path.Combine(WorkflowsDirectory(), "example-story"), package);
            var manifestPath = Path.Combine(package, "workflow.yaml");
            var manifest = File.ReadAllText(manifestPath)
                .Replace("category: example", string.Empty, StringComparison.Ordinal)
                .Replace("subcategory: story", string.Empty, StringComparison.Ordinal);
            File.WriteAllText(manifestPath, manifest);

            await using var server = await new WebCommand()
                .StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = root,
                    DataDirectory = Path.Combine(parent, "data"),
                });
            using var client = server.CreateClient();

            using var list = await GetJsonAsync(client, "/api/workflows");
            var summary = Assert.Single(
                list.RootElement.GetProperty("packages").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, summary.GetProperty("category").ValueKind);
            Assert.Equal(JsonValueKind.Null, summary.GetProperty("subcategory").ValueKind);

            using var detail = await GetJsonAsync(
                client,
                "/api/workflows/example-story/1.0.0");
            Assert.Equal(JsonValueKind.Null, detail.RootElement.GetProperty("category").ValueKind);
            Assert.Equal(JsonValueKind.Null, detail.RootElement.GetProperty("subcategory").ValueKind);
        }
        finally
        {
            Delete(parent);
        }
    }

    [Fact]
    public async Task Host_serves_the_workflow_api()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await new WebCommand()
                .StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var list = await GetJsonAsync(client, "/api/workflows");
            Assert.Equal(5, list.RootElement.GetProperty("packages").GetArrayLength());
            Assert.Equal(0, list.RootElement.GetProperty("diagnostics").GetArrayLength());
            Assert.DoesNotContain(
                list.RootElement.GetProperty("packages").ToString(),
                "short-drama",
                StringComparison.Ordinal);
            var summary = list.RootElement.GetProperty("packages")
                .EnumerateArray()
                .Single(package =>
                    package.GetProperty("id").GetString() == "example-story");
            var path = summary.GetProperty("path").GetString();
            Assert.Equal("example-story", path);
            Assert.Equal("example", summary.GetProperty("category").GetString());
            Assert.Equal("story", summary.GetProperty("subcategory").GetString());

            using var detail = await GetJsonAsync(
                client,
                "/api/workflows/example-story/1.0.0");
            Assert.Equal(
                "example-story",
                detail.RootElement.GetProperty("id").GetString());
            Assert.Equal(path, detail.RootElement.GetProperty("path").GetString());
            Assert.False(
                string.IsNullOrWhiteSpace(
                    detail.RootElement.GetProperty("schema").GetString()));

            using var contracts = await GetJsonAsync(client, "/api/workflow-contracts");
            Assert.Contains(
                "plan.generate",
                contracts.RootElement.GetProperty("stepTypes").ToString(),
                StringComparison.Ordinal);

            using var openapi = await GetJsonAsync(client, "/openapi.app.json");
            Assert.True(
                openapi.RootElement
                    .GetProperty("paths")
                    .TryGetProperty("/api/workflows", out _));

            using var validate = await client.PostAsJsonAsync(
                "/api/workflows/validate",
                new { path });
            Assert.Equal(HttpStatusCode.OK, validate.StatusCode);
            using var validation = JsonDocument.Parse(
                await validate.Content.ReadAsStringAsync());
            Assert.True(validation.RootElement.GetProperty("valid").GetBoolean());
            Assert.Equal(
                "example-story",
                validation.RootElement.GetProperty("id").GetString());

            using var outside = await client.PostAsJsonAsync(
                "/api/workflows/validate",
                new { path = "../outside" });
            Assert.Equal(HttpStatusCode.BadRequest, outside.StatusCode);

            using var inner = await client.PostAsJsonAsync(
                "/api/workflows/validate",
                new { path = "example-story/../statement-of-work" });
            Assert.Equal(HttpStatusCode.BadRequest, inner.StatusCode);

            using var missing = await client.GetAsync("/api/workflows/missing/1.0.0");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

            using var runs = await GetJsonAsync(client, "/api/runs");
            Assert.Equal(0, runs.RootElement.GetArrayLength());

            using var missingRun = await client.GetAsync("/api/runs/run_missing");
            Assert.Equal(HttpStatusCode.NotFound, missingRun.StatusCode);

            using var badInputs = await client.PostAsJsonAsync(
                "/api/runs",
                new { workflowId = "example-story", version = "1.0.0", inputs = "text" });
            Assert.Equal(HttpStatusCode.BadRequest, badInputs.StatusCode);

            using var missingProject = await client.PostAsJsonAsync(
                "/api/runs",
                new { workflowId = "missing", version = "1.0.0" });
            Assert.Equal(HttpStatusCode.BadRequest, missingProject.StatusCode);

            using var createProject = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Workflow API project" });
            Assert.Equal(HttpStatusCode.Created, createProject.StatusCode);
            using var projectJson = JsonDocument.Parse(
                await createProject.Content.ReadAsStringAsync());
            var projectId = projectJson.RootElement.GetProperty("projectId").GetString();
            using var unknownWorkflow = await client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    projectId,
                    workflowId = "missing",
                    version = "1.0.0",
                    inputs = new { },
                });
            Assert.Equal(HttpStatusCode.NotFound, unknownWorkflow.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_a_missing_workflow_root_without_an_absolute_path()
    {
        var parent = TemporaryDirectory();
        try
        {
            var root = Path.Combine(parent, "missing");
            await using var server = await new WebCommand()
                .StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = root,
                    DataDirectory = Path.Combine(parent, "data"),
                });
            using var client = server.CreateClient();

            using var list = await GetJsonAsync(client, "/api/workflows");
            var diagnostics = list.RootElement.GetProperty("diagnostics");
            Assert.Equal(1, diagnostics.GetArrayLength());
            var message = diagnostics[0].GetProperty("message").GetString();
            Assert.NotNull(message);
            Assert.DoesNotContain(root, message);
        }
        finally
        {
            Delete(parent);
        }
    }

    [Fact]
    public async Task Run_event_stream_sends_full_event_frames_and_resumes_from_last_event_id()
    {
        var parent = TemporaryDirectory();
        try
        {
            var data = Path.Combine(parent, "data");
            Directory.CreateDirectory(data);
            var runs = Path.Combine(data, "runs.db");
            _ = new WorkflowRunStore(runs);
            SeedRunWithEvents(runs, "run_sse");
            await using var server = await new WebCommand().StartAsync(new WebCommandOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                DataDirectory = data,
                WorkflowsDirectory = WorkflowsDirectory(),
                UiDirectory = Path.Combine(parent, "no-ui"),
            });
            using var client = server.CreateClient();

            using (var response = await client.GetAsync("/api/runs/run_sse/events"))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(
                    "text/event-stream",
                    response.Content.Headers.ContentType?.MediaType);
                var body = await response.Content.ReadAsStringAsync();
                var frames = body.Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
                Assert.Equal(3, frames.Length);
                var events = frames.Select(ReadEventFrame).ToArray();
                Assert.Equal([1L, 2L, 3L], events.Select(item => item.Sequence));
                Assert.Equal(
                    ["run.queued", "step.started", "run.succeeded"],
                    events.Select(item => item.Type));
                Assert.All(events, item => Assert.False(string.IsNullOrWhiteSpace(item.Payload)));
                Assert.All(events, item => Assert.True(item.CreatedAt > DateTimeOffset.MinValue));
            }

            using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/runs/run_sse/events"))
            {
                request.Headers.Add("Last-Event-ID", "2");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var body = await response.Content.ReadAsStringAsync();
                var frames = body.Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
                var resumed = Assert.Single(frames);
                Assert.StartsWith("id: 3", resumed, StringComparison.Ordinal);
                Assert.Equal(3, ReadEventFrame(resumed).Sequence);
            }

            using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/runs/run_sse/events"))
            {
                request.Headers.Add("Last-Event-ID", "3");
                using var response = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            }
        }
        finally
        {
            Delete(parent);
        }
    }

    [Fact]
    public async Task Run_event_reconnect_sends_headers_before_the_next_event()
    {
        var parent = TemporaryDirectory();
        try
        {
            var data = Path.Combine(parent, "data");
            Directory.CreateDirectory(data);
            var runs = Path.Combine(data, "runs.db");
            _ = new WorkflowRunStore(runs);
            SeedRunWithEvents(runs, "run_idle");
            using (var connection = new SqliteConnection($"Data Source={runs}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "UPDATE runs SET status = 'waiting_for_approval' WHERE run_id = 'run_idle';";
                command.ExecuteNonQuery();
            }
            await using var server = await new WebCommand().StartAsync(new WebCommandOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                DataDirectory = data,
                WorkflowsDirectory = WorkflowsDirectory(),
                UiDirectory = Path.Combine(parent, "no-ui"),
            });
            using var client = server.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/runs/run_idle/events");
            request.Headers.Add("Last-Event-ID", "3");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(
                "text/event-stream",
                response.Content.Headers.ContentType?.MediaType);
        }
        finally
        {
            Delete(parent);
        }
    }

    private static (long Sequence, string Type, string Payload, DateTimeOffset CreatedAt) ReadEventFrame(
        string frame)
    {
        var lines = frame.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("id: ", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("data: ", lines[1], StringComparison.Ordinal);
        var sequence = long.Parse(lines[0]["id: ".Length..], CultureInfo.InvariantCulture);
        using var document = JsonDocument.Parse(lines[1]["data: ".Length..]);
        var root = document.RootElement;
        Assert.Equal(sequence, root.GetProperty("sequence").GetInt64());
        Assert.False(root.TryGetProperty("event", out _));
        return (
            sequence,
            root.GetProperty("type").GetString()!,
            root.GetProperty("payload").GetString()!,
            root.GetProperty("createdAt").GetDateTimeOffset());
    }

    private static void SeedRunWithEvents(string path, string runId)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO runs (
                    run_id, workflow_id, workflow_version, package_path, status,
                    provider, model, inputs_json, error, created_at, updated_at)
                VALUES ($id, 'pkg', '1.0.0', '/tmp/pkg', 'succeeded', NULL, NULL,
                    '{}', NULL, $now, $now);
                """;
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        }

        foreach (var (sequence, type, payload) in new[]
        {
            (1L, "run.queued", "{}"),
            (2L, "step.started", "{\"stepId\":\"draft\"}"),
            (3L, "run.succeeded", "{\"status\":\"succeeded\"}"),
        })
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO run_events (
                    run_id, sequence, type, payload_json, created_at)
                VALUES ($run, $sequence, $type, $payload, $now);
                """;
            command.Parameters.AddWithValue("$run", runId);
            command.Parameters.AddWithValue("$sequence", sequence);
            command.Parameters.AddWithValue("$type", type);
            command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            command.ExecuteNonQuery();
        }
    }

    private static readonly (Type Type, string Schema)[] DocumentedDtos =
    [
        (typeof(WorkflowPackageSummaryDto), "WorkflowPackageSummary"),
        (typeof(WorkflowPackageDetailDto), "WorkflowPackageDetail"),
        (typeof(WorkflowInputDto), "WorkflowInput"),
        (typeof(WorkflowOutputDto), "WorkflowOutput"),
        (typeof(WorkflowModelDto), "WorkflowModel"),
        (typeof(WorkflowModelFieldDto), "WorkflowModelField"),
        (typeof(WorkflowModelArrayItemDto), "WorkflowModelArrayItem"),
        (typeof(WorkflowStepDto), "WorkflowStep"),
        (typeof(WorkflowStepInputDto), "WorkflowStepInput"),
        (typeof(WorkflowStepOutputDto), "WorkflowStepOutput"),
        (typeof(WorkflowDiagnosticDto), "WorkflowDiagnostic"),
        (typeof(WorkflowListResponseDto), "WorkflowListResponse"),
        (typeof(WorkflowValidationRequestDto), "WorkflowValidationRequest"),
        (typeof(WorkflowValidationResponseDto), "WorkflowValidationResponse"),
        (typeof(WorkflowErrorResponseDto), "WorkflowErrorResponse"),
        (typeof(WorkflowContractsResponseDto), "WorkflowContractsResponse"),
        (typeof(WorkflowStepTypeDto), "WorkflowStepType"),
        (typeof(WorkflowPortDto), "WorkflowPort"),
        (typeof(WorkflowConfigurationDto), "WorkflowConfiguration"),
        (typeof(WorkflowExecutionDto), "WorkflowExecution"),
        (typeof(WorkflowValidationRequirementDto), "WorkflowValidationRequirement"),
        (typeof(WorkflowCapabilityDto), "WorkflowCapability"),
        (typeof(WorkflowBuilderTemplateDto), "WorkflowBuilderTemplate"),
        (typeof(WorkflowBuilderDraftSummaryDto), "WorkflowBuilderDraftSummary"),
        (typeof(WorkflowBuilderDraftDto), "WorkflowBuilderDraft"),
        (typeof(WorkflowBuilderDraftContentDto), "WorkflowBuilderDraftContent"),
        (typeof(WorkflowBuilderCreateRequestDto), "WorkflowBuilderCreateRequest"),
        (typeof(WorkflowBuilderDiagnosticDto), "WorkflowBuilderDiagnostic"),
        (typeof(WorkflowBuilderValidationResponseDto), "WorkflowBuilderValidationResponse"),
        (typeof(WorkflowBuilderExportDto), "WorkflowBuilderExport"),
        (typeof(WorkflowBuilderImportRequestDto), "WorkflowBuilderImportRequest"),
        (typeof(WorkflowBuilderPublishResponseDto), "WorkflowBuilderPublishResponse"),
        (typeof(WorkflowBuilderTestRunRequestDto), "WorkflowBuilderTestRunRequest"),
        (typeof(WorkflowRunStartRequestDto), "WorkflowRunStartRequest"),
        (typeof(WorkflowRunStartResponseDto), "WorkflowRunStartResponse"),
        (typeof(WorkflowRunSummaryDto), "WorkflowRunSummary"),
        (typeof(WorkflowRunStepDto), "WorkflowRunStep"),
        (typeof(WorkflowRunAttemptDto), "WorkflowRunAttempt"),
        (typeof(WorkflowRunStepsDto), "WorkflowRunSteps"),
        (typeof(WorkflowRetryRefusedDto), "WorkflowRetryRefused"),
        (typeof(WorkflowApprovalDto), "WorkflowApproval"),
        (typeof(WorkflowRunDetailDto), "WorkflowRunDetail"),
        (typeof(WorkflowRunEventDto), "WorkflowRunEvent"),
        (typeof(WorkflowDecisionRequestDto), "WorkflowDecisionRequest"),
        (typeof(ProjectCreateRequestDto), "ProjectCreateRequest"),
        (typeof(ProjectUpdateRequestDto), "ProjectUpdateRequest"),
        (typeof(ProjectSummaryDto), "ProjectSummary"),
        (typeof(ProjectDetailDto), "ProjectDetail"),
        (typeof(ProjectApprovalDto), "ProjectApproval"),
        (typeof(ProjectArchiveBlockedDto), "ProjectArchiveBlocked"),
        (typeof(HostSettingsDto), "HostSettings"),
        (typeof(ArtifactVersionSummaryDto), "ArtifactVersionSummary"),
        (typeof(ArtifactListDto), "ArtifactList"),
        (typeof(ArtifactFamilyDto), "ArtifactFamily"),
        (typeof(ArtifactLinkDto), "ArtifactLink"),
        (typeof(ArtifactVersionDetailDto), "ArtifactVersionDetail"),
        (typeof(ArtifactChangeDto), "ArtifactChange"),
        (typeof(ArtifactDiffDto), "ArtifactDiff"),
        (typeof(ConnectionDto), "Connection"),
        (typeof(ConnectionListDto), "ConnectionList"),
        (typeof(ConnectionCredentialStatusDto), "ConnectionCredentialStatus"),
        (typeof(ProjectConnectionGrantDto), "ProjectConnectionGrant"),
        (typeof(ProjectConnectionGrantListDto), "ProjectConnectionGrantList"),
        (typeof(ProviderSettingsDto), "ProviderSettings"),
        (typeof(ProviderSettingsListDto), "ProviderSettingsList"),
        (typeof(ProviderCredentialStatusDto), "ProviderCredentialStatus"),
        (typeof(ProviderVerificationDto), "ProviderVerification"),
        (typeof(ProviderModel), "ProviderModel"),
        (typeof(ProviderModelList), "ProviderModelList"),
        (typeof(RuntimeModelList), "RuntimeModelList"),
        (typeof(HostBackupDto), "HostBackup"),
        (typeof(HostBackupListDto), "HostBackupList"),
        (typeof(DiagnosticsBundleDto), "DiagnosticsBundle"),
        (typeof(TlsStatusDto), "TlsStatus"),
        (typeof(HealthDto), "Health"),
        (typeof(HealthCheckDto), "HealthCheck"),
        (typeof(ReadinessDto), "Readiness"),
        (typeof(ReadinessSummaryDto), "ReadinessSummary"),
        (typeof(InfoDto), "Info"),
        (typeof(ExportDto), "Export"),
        (typeof(ExportBlockedDto), "ExportBlocked"),
        (typeof(UploadResultDto), "UploadResult"),
        (typeof(BatchCreateRequestDto), "BatchCreateRequest"),
        (typeof(BatchItemDto), "BatchItem"),
        (typeof(BatchChildDto), "BatchChild"),
        (typeof(BatchSummaryDto), "BatchSummary"),
        (typeof(BatchDetailDto), "BatchDetail"),
    ];

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }

    private static string WorkflowsDirectory() =>
        Path.Combine(RepositoryRoot(), "workflows");

    private static string ArchiveWorkflowsDirectory() => TestWorkflowPackages.ArchiveDirectory;

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-workflow-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(
                directory,
                Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    private static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
