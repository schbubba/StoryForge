using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Settings;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Workflow connection resolution, authorization and dispatch provenance.</summary>
public sealed class ConnectionWorkflowTests
{
    [Fact]
    public async Task Run_start_selects_explicit_and_single_grant_connections_and_refuses_ambiguous()
    {
        var root = TemporaryDirectory();
        try
        {
            var projectId = CreateProject(root);
            var connections = CreateService(root, new CredentialHandler());
            var package = LoadPackage(root);
            var firstId = AddConnection(root, "inference:openai", "First");
            var secondId = AddConnection(root, "inference:openai", "Second");
            AddGrant(root, projectId, firstId, "inference:openai", ["chat"]);

            var explicitSelection = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                new Dictionary<string, string> { ["inference:openai"] = firstId });
            Assert.Equal(firstId, explicitSelection["inference:openai"]);

            var singleGrant = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                null);
            Assert.Equal(firstId, singleGrant["inference:openai"]);

            AddGrant(root, projectId, secondId, "inference:openai", ["chat"]);
            var ambiguous = await Assert.ThrowsAsync<ConnectionException>(() =>
                connections.ResolveWorkflowConnectionsAsync(projectId, package, null));
            Assert.Equal(409, ambiguous.StatusCode);
            Assert.Equal("workflow_connection_ambiguous", ambiguous.Code);

            var selectedSecond = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                new Dictionary<string, string> { ["inference:openai"] = secondId });
            Assert.Equal(secondId, selectedSecond["inference:openai"]);

            var differentConnection = AddConnection(root, "inference:anthropic", "Other");
            var mismatch = await Assert.ThrowsAsync<ConnectionException>(() =>
                connections.ResolveWorkflowConnectionsAsync(
                    projectId,
                    package,
                    new Dictionary<string, string>
                    {
                        ["inference:openai"] = differentConnection,
                    }));
            Assert.Equal("workflow_connection_service_mismatch", mismatch.Code);

            var defaultSelection = await Assert.ThrowsAsync<ConnectionException>(() =>
                connections.ResolveWorkflowConnectionsAsync(
                    projectId,
                    package,
                    new Dictionary<string, string>
                    {
                        ["inference:openai"] = "default-inference-openai",
                    }));
            Assert.Equal("workflow_connection_default_not_selectable", defaultSelection.Code);

            var unknownKey = await Assert.ThrowsAsync<ConnectionException>(() =>
                connections.ResolveWorkflowConnectionsAsync(
                    projectId,
                    package,
                    new Dictionary<string, string> { ["media:fake"] = firstId }));
            Assert.Equal("workflow_connection_not_required", unknownKey.Code);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Run_start_uses_project_default_before_single_grant_and_falls_back_when_default_lacks_operation()
    {
        var root = TemporaryDirectory();
        try
        {
            var projectId = CreateProject(root);
            var connections = CreateService(root, new CredentialHandler());
            var package = LoadPackage(root);
            var firstId = AddConnection(root, "inference:openai", "First");
            var secondId = AddConnection(root, "inference:openai", "Second");
            AddGrant(root, projectId, firstId, "inference:openai", ["chat"], isDefault: true);
            AddGrant(root, projectId, secondId, "inference:openai", ["chat"]);

            var defaultSelection = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                null);
            Assert.Equal(firstId, defaultSelection["inference:openai"]);

            var explicitSelection = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                new Dictionary<string, string> { ["inference:openai"] = secondId });
            Assert.Equal(secondId, explicitSelection["inference:openai"]);

            AddGrant(root, projectId, firstId, "inference:openai", ["list_models"], isDefault: true);
            var fallbackSelection = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                null);
            Assert.Equal(secondId, fallbackSelection["inference:openai"]);

            AddGrant(root, projectId, secondId, "inference:openai", ["list_models"]);
            var denied = await Assert.ThrowsAsync<ConnectionException>(() =>
                connections.ResolveWorkflowConnectionsAsync(projectId, package, null));
            Assert.Equal(403, denied.StatusCode);
            Assert.Equal("connection_grant_operation_denied", denied.Code);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Run_start_uses_installation_default_when_it_is_the_project_default()
    {
        var root = TemporaryDirectory();
        try
        {
            var projectId = CreateProject(root);
            var connections = CreateService(root, new CredentialHandler());
            var package = LoadPackage(root);
            await connections.ListAsync();
            AddGrant(
                root,
                projectId,
                "default-inference-openai",
                "inference:openai",
                ["chat"],
                isDefault: true);

            var selected = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                null);
            Assert.Equal("default-inference-openai", selected["inference:openai"]);
            var store = new ConnectionStore(Path.Combine(root, "data", "app.db"));
            Assert.Equal(
                "default-inference-openai",
                store.FindDefault(projectId, "inference:openai")?.ConnectionId);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Project_default_clears_when_grant_revoked_or_connection_disabled()
    {
        var root = TemporaryDirectory();
        try
        {
            var projectId = CreateProject(root);
            var connections = CreateService(root, new CredentialHandler());
            var package = LoadPackage(root);
            var connectionId = AddConnection(root, "inference:openai", "Default");
            AddGrant(root, projectId, connectionId, "inference:openai", ["chat"], isDefault: true);
            var store = new ConnectionStore(Path.Combine(root, "data", "app.db"));
            Assert.NotNull(store.FindDefault(projectId, "inference:openai"));

            var selected = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                null);
            Assert.Equal(connectionId, selected["inference:openai"]);

            store.RevokeGrant(projectId, connectionId, DateTimeOffset.UtcNow);
            Assert.Null(store.FindDefault(projectId, "inference:openai"));

            AddGrant(root, projectId, connectionId, "inference:openai", ["chat"], isDefault: true);
            Assert.NotNull(store.FindDefault(projectId, "inference:openai"));
            store.DisableUserConnection(connectionId, DateTimeOffset.UtcNow);
            Assert.Null(store.FindDefault(projectId, "inference:openai"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Run_start_refuses_wrong_operation_disabled_missing_secret_and_keeps_default_when_no_grant()
    {
        var root = TemporaryDirectory();
        try
        {
            var projectId = CreateProject(root);
            var handler = new CredentialHandler();
            var connections = CreateService(root, handler);
            var package = LoadPackage(root);
            var connectionId = AddConnection(root, "inference:openai", "Account");

            var noGrant = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                null);
            Assert.Equal("default-inference-openai", noGrant["inference:openai"]);

            var missingGrant = await Assert.ThrowsAsync<ConnectionException>(() =>
                connections.ResolveWorkflowConnectionsAsync(
                    projectId,
                    package,
                    new Dictionary<string, string> { ["inference:openai"] = connectionId }));
            Assert.Equal("connection_grant_missing", missingGrant.Code);

            AddGrant(root, projectId, connectionId, "inference:openai", ["list_models"]);
            var wrongOperation = await Assert.ThrowsAsync<ConnectionException>(() =>
                connections.ResolveWorkflowConnectionsAsync(projectId, package, null));
            Assert.Equal("connection_grant_operation_denied", wrongOperation.Code);

            AddGrant(root, projectId, connectionId, "inference:openai", ["chat"]);
            handler.SecretSet = false;
            var missingSecret = await Assert.ThrowsAsync<ConnectionException>(() =>
                connections.ResolveWorkflowConnectionsAsync(
                    projectId,
                    package,
                    new Dictionary<string, string> { ["inference:openai"] = connectionId }));
            Assert.Equal("connection_secret_missing", missingSecret.Code);

            handler.SecretSet = true;
            var store = new ConnectionStore(Path.Combine(root, "data", "app.db"));
            store.UpdateUserConnection(
                connectionId,
                "Account",
                null,
                "disabled",
                "{}",
                DateTimeOffset.UtcNow,
                revokeGrants: false);
            var disabled = await Assert.ThrowsAsync<ConnectionException>(() =>
                connections.ResolveWorkflowConnectionsAsync(
                    projectId,
                    package,
                    new Dictionary<string, string> { ["inference:openai"] = connectionId }));
            Assert.Equal("connection_disabled", disabled.Code);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Dispatch_sends_capability_and_records_provenance_and_refuses_without_runtime_call()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new RecordingRuntime();
            var authorizer = new FakeAuthorizer();
            var service = new WorkflowRunService(
                store,
                Loader(),
                runtime,
                connectionAuthorizer: authorizer);
            var bindings = new Dictionary<string, string>
            {
                ["inference:openai"] = "conn-one",
            };
            var runId = service.Start(
                package,
                Inputs(),
                projectId: "project_test",
                connections: bindings);
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Single(runtime.Requests);
            var sent = runtime.Requests[0];
            Assert.Equal("inference:openai", sent.ServiceKind);
            Assert.Equal("chat", sent.Operation);
            Assert.Equal("conn-one", sent.ConnectionId);
            Assert.Equal("capability-1", sent.CapabilityToken);
            Assert.Equal(1, sent.Attempt);
            Assert.Equal("project_test", sent.ProjectId);
            var step = store.GetStep(runId, "draft")!;
            Assert.Equal("inference:openai", step.ServiceKind);
            Assert.Equal("conn-one", step.ConnectionId);
            Assert.Equal("chat", step.Operation);
            var run = store.GetRun(runId)!;
            Assert.Contains("conn-one", run.ConnectionsJson!, StringComparison.Ordinal);

            var refusedRoot = TemporaryDirectory();
            try
            {
                var refusedPackage = LoadPackage(refusedRoot);
                var refusedStore = new WorkflowRunStore(
                    Path.Combine(refusedRoot, "data", "runs.db"));
                var refusedRuntime = new RecordingRuntime();
                var refusedService = new WorkflowRunService(
                    refusedStore,
                    Loader(),
                    refusedRuntime,
                    connectionAuthorizer: new RefusingAuthorizer());
                var refusedRun = refusedService.Start(
                    refusedPackage,
                    Inputs(),
                    projectId: "project_test",
                    connections: bindings);
                await refusedService.ExecuteAsync(refusedRun);
                Assert.Equal(WorkflowRunStatuses.Failed, refusedStore.GetRun(refusedRun)!.Status);
                Assert.Empty(refusedRuntime.Requests);
                var refusedStep = refusedStore.GetStep(refusedRun, "draft")!;
                Assert.Equal(WorkflowRunStatuses.Failed, refusedStep.Status);
                Assert.Equal("conn-one", refusedStep.ConnectionId);
                Assert.Contains("connection_grant_missing", refusedStep.DiagnosticsJson!, StringComparison.Ordinal);
            }
            finally
            {
                Delete(refusedRoot);
            }
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Run_start_with_no_user_grant_dispatches_the_default_connection_with_a_capability()
    {
        var root = TemporaryDirectory();
        try
        {
            var projectId = CreateProject(root);
            var handler = new CredentialHandler();
            var connections = CreateService(root, handler);
            var package = LoadPackage(root);
            var resolved = await connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                null);
            Assert.Equal("default-inference-openai", resolved["inference:openai"]);

            using var issuer = CapabilityTokenIssuer.Ensure(Path.Combine(root, "data"));
            var authorizer = new WorkflowStepConnectionAuthorizer(connections, issuer);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new RecordingRuntime();
            var service = new WorkflowRunService(
                store,
                Loader(),
                runtime,
                connectionAuthorizer: authorizer);
            var runId = service.Start(
                package,
                Inputs(),
                projectId: projectId,
                connections: resolved);
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Single(runtime.Requests);
            Assert.Equal("default-inference-openai", runtime.Requests[0].ConnectionId);
            Assert.False(string.IsNullOrWhiteSpace(runtime.Requests[0].CapabilityToken));
            Assert.Equal(
                "default-inference-openai",
                store.GetStep(runId, "draft")!.ConnectionId);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Run_and_batch_http_endpoints_resolve_connections_dispatch_and_map_refusal_codes()
    {
        var root = TemporaryDirectory();
        try
        {
            var workflows = Path.Combine(root, "workflows");
            WritePackage(Path.Combine(workflows, "service-test"));
            var data = Path.Combine(root, "data");
            var ui = Path.Combine(root, "ui");
            Directory.CreateDirectory(ui);
            File.WriteAllText(
                Path.Combine(ui, "index.html"),
                "<!doctype html><title>test</title>");
            var handler = new WebWorkflowHandler();
            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = workflows,
                    DataDirectory = data,
                    UiDirectory = ui,
                    RuntimeHttpClient = new HttpClient(handler, disposeHandler: false),
                    ProviderTimeout = TimeSpan.FromSeconds(2),
                    InferenceTimeout = TimeSpan.FromSeconds(5),
                });
            using var client = server.CreateClient();

            using var projectResponse = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "HTTP connection project" });
            Assert.Equal(HttpStatusCode.Created, projectResponse.StatusCode);
            using var projectDocument = JsonDocument.Parse(
                await projectResponse.Content.ReadAsStringAsync());
            var projectId = projectDocument.RootElement.GetProperty("projectId").GetString()!;

            using var connectionResponse = await client.PostAsJsonAsync(
                "/api/connections",
                new { serviceKind = "inference:openai", label = "HTTP account" });
            Assert.Equal(HttpStatusCode.Created, connectionResponse.StatusCode);
            using var connectionDocument = JsonDocument.Parse(
                await connectionResponse.Content.ReadAsStringAsync());
            var connectionId = connectionDocument.RootElement
                .GetProperty("connectionId").GetString()!;
            var connections = new Dictionary<string, string>
            {
                ["inference:openai"] = connectionId,
            };

            using var refusedRun = await client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    workflowId = "service-test",
                    version = "1.0.0",
                    inputs = new { brief = new { title = "The Quiet Part" } },
                    projectId,
                    connections,
                });
            Assert.Equal(HttpStatusCode.Forbidden, refusedRun.StatusCode);
            using (var error = JsonDocument.Parse(
                       await refusedRun.Content.ReadAsStringAsync()))
            {
                Assert.Equal(
                    "connection_grant_missing",
                    error.RootElement.GetProperty("code").GetString());
            }

            using var refusedBatch = await client.PostAsJsonAsync(
                "/api/batches",
                new
                {
                    projectId,
                    workflowId = "service-test",
                    version = "1.0.0",
                    items = new object[]
                    {
                        new { inputs = new { brief = new { title = "The Quiet Part" } } },
                    },
                    connections,
                });
            Assert.Equal(HttpStatusCode.Forbidden, refusedBatch.StatusCode);
            using (var error = JsonDocument.Parse(
                       await refusedBatch.Content.ReadAsStringAsync()))
            {
                Assert.Equal(
                    "connection_grant_missing",
                    error.RootElement.GetProperty("code").GetString());
            }

            using var grant = await client.PutAsJsonAsync(
                $"/api/projects/{projectId}/connections/{connectionId}",
                new { operations = new[] { "chat" } });
            Assert.Equal(HttpStatusCode.OK, grant.StatusCode);

            using var started = await client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    workflowId = "service-test",
                    version = "1.0.0",
                    inputs = new { brief = new { title = "The Quiet Part" } },
                    projectId,
                    connections,
                });
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            using var startedDocument = JsonDocument.Parse(
                await started.Content.ReadAsStringAsync());
            var runId = startedDocument.RootElement.GetProperty("runId").GetString()!;

            JsonDocument? detail = null;
            try
            {
                for (var attempt = 0; attempt < 100; attempt++)
                {
                    using var response = await client.GetAsync($"/api/runs/{runId}");
                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                    var body = await response.Content.ReadAsStringAsync();
                    detail?.Dispose();
                    detail = JsonDocument.Parse(body);
                    var status = detail.RootElement.GetProperty("status").GetString();
                    if (status == WorkflowRunStatuses.Succeeded)
                    {
                        break;
                    }

                    await Task.Delay(50);
                }

                Assert.NotNull(detail);
                Assert.Equal(
                    WorkflowRunStatuses.Succeeded,
                    detail!.RootElement.GetProperty("status").GetString());
                Assert.Equal(
                    connectionId,
                    detail.RootElement.GetProperty("connections")
                        .GetProperty("inference:openai")
                        .GetString());
                var step = detail.RootElement.GetProperty("steps")[0];
                Assert.Equal("inference:openai", step.GetProperty("serviceKind").GetString());
                Assert.Equal(connectionId, step.GetProperty("connectionId").GetString());
                Assert.Equal("chat", step.GetProperty("operation").GetString());
            }
            finally
            {
                detail?.Dispose();
            }

            Assert.Single(handler.StepBodies);
            using var sent = JsonDocument.Parse(handler.StepBodies[0]);
            Assert.Equal("inference:openai", sent.RootElement.GetProperty("service_kind").GetString());
            Assert.Equal(connectionId, sent.RootElement.GetProperty("connection_id").GetString());
            Assert.False(string.IsNullOrWhiteSpace(
                sent.RootElement.GetProperty("capability_token").GetString()));
            Assert.Equal(1, sent.RootElement.GetProperty("attempt").GetInt32());
            Assert.Equal(projectId, sent.RootElement.GetProperty("project_id").GetString());
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Package_validation_rejects_invalid_service_declarations()
    {
        var root = TemporaryDirectory();
        try
        {
            var cases = new (string Name, Func<string, string> Mutate)[]
            {
                (
                    "missing-operation",
                    text => string.Join(
                        "\n",
                        text.Split('\n').Where(line =>
                            !line.TrimStart().StartsWith("operation:", StringComparison.Ordinal)))),
                (
                    "wrong-operation",
                    text => text.Replace("operation: chat", "operation: generate", StringComparison.Ordinal)),
                (
                    "wrong-category",
                    text => text.Replace(
                        "service-kind: inference:openai",
                        "service-kind: media:openai",
                        StringComparison.Ordinal)),
                (
                    "deterministic-step",
                    text => text.Replace(
                        "uses: text.generate@1.0.0",
                        "uses: human.approval@1.0.0",
                        StringComparison.Ordinal)),
            };
            foreach (var (name, mutate) in cases)
            {
                var directory = Path.Combine(root, name);
                WritePackage(directory);
                var manifest = Path.Combine(directory, "workflow.yaml");
                var original = File.ReadAllText(manifest);
                var mutated = mutate(original);
                Assert.NotEqual(original, mutated);
                File.WriteAllText(manifest, mutated);
                var loaded = Loader().Load(directory);
                Assert.False(loaded.IsValid, name);
                Assert.Contains(
                    loaded.Diagnostics,
                    diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepServiceInvalid);
            }
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Service_step_without_resolved_binding_is_refused_before_runtime_call()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new RecordingRuntime();
            var service = new WorkflowRunService(
                store,
                Loader(),
                runtime,
                connectionAuthorizer: new FakeAuthorizer());
            var runId = service.Start(
                package,
                Inputs(),
                projectId: "project_test");
            await service.ExecuteAsync(runId);

            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            Assert.Empty(runtime.Requests);
            var step = store.GetStep(runId, "draft")!;
            Assert.Equal(WorkflowRunStatuses.Failed, step.Status);
            Assert.Null(step.ConnectionId);
            Assert.Contains(
                "workflow_connection_binding_missing",
                step.DiagnosticsJson!,
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Retry_and_resume_refuse_after_real_grant_revocation_before_runtime()
    {
        var root = TemporaryDirectory();
        try
        {
            var projectId = CreateProject(root);
            var connections = CreateService(root, new CredentialHandler());
            var package = LoadPackage(root);
            var connectionId = AddConnection(root, "inference:openai", "Account");
            AddGrant(root, projectId, connectionId, "inference:openai", ["chat"]);
            var bindings = new Dictionary<string, string>
            {
                ["inference:openai"] = connectionId,
            };
            using var issuer = CapabilityTokenIssuer.Ensure(Path.Combine(root, "data"));
            var authorizer = new WorkflowStepConnectionAuthorizer(connections, issuer);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new RecordingRuntime(failFirst: true);
            var service = new WorkflowRunService(
                store,
                Loader(),
                runtime,
                connectionAuthorizer: authorizer);
            var runId = service.Start(
                package,
                Inputs(),
                projectId: projectId,
                connections: bindings);
            await service.ExecuteAsync(runId);
            Assert.Single(runtime.Requests);

            new ConnectionStore(Path.Combine(root, "data", "app.db"))
                .RevokeGrant(projectId, connectionId, DateTimeOffset.UtcNow);
            service.RetryStep(runId, "draft");
            await service.ExecuteAsync(runId);
            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            Assert.Single(runtime.Requests);
            Assert.Contains(
                "connection_grant_missing",
                store.GetStep(runId, "draft")!.DiagnosticsJson!,
                StringComparison.Ordinal);

            AddGrant(root, projectId, connectionId, "inference:openai", ["chat"]);
            var resumeRuntime = new RecordingRuntime();
            var resumeService = new WorkflowRunService(
                store,
                Loader(),
                resumeRuntime,
                connectionAuthorizer: authorizer);
            var resumeRun = resumeService.Start(
                package,
                Inputs(),
                projectId: projectId,
                connections: bindings);
            new ConnectionStore(Path.Combine(root, "data", "app.db"))
                .RevokeGrant(projectId, connectionId, DateTimeOffset.UtcNow);
            resumeService.Resume(resumeRun);
            await resumeService.ExecuteAsync(resumeRun);
            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(resumeRun)!.Status);
            Assert.Empty(resumeRuntime.Requests);
            Assert.Contains(
                "connection_grant_missing",
                store.GetStep(resumeRun, "draft")!.DiagnosticsJson!,
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Retry_rechecks_and_issues_a_new_capability_for_the_next_attempt()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = LoadPackage(root);
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var runtime = new RecordingRuntime(failFirst: true);
            var authorizer = new FakeAuthorizer();
            var service = new WorkflowRunService(
                store,
                Loader(),
                runtime,
                connectionAuthorizer: authorizer);
            var bindings = new Dictionary<string, string>
            {
                ["inference:openai"] = "conn-one",
            };
            var runId = service.Start(
                package,
                Inputs(),
                projectId: "project_test",
                connections: bindings);
            await service.ExecuteAsync(runId);
            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(runId)!.Status);
            Assert.Equal(1, store.GetStep(runId, "draft")!.Attempt);

            service.RetryStep(runId, "draft");
            await service.ExecuteAsync(runId);
            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
            Assert.Equal(2, store.GetStep(runId, "draft")!.Attempt);
            Assert.Equal([1, 2], authorizer.Attempts);
            Assert.Equal(["capability-1", "capability-2"], runtime.Requests.Select(r => r.CapabilityToken));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Runtime_client_serializes_connection_binding_and_capability_fields()
    {
        string? captured = null;
        var handler = new CaptureHandler(body => captured = body);
        using var client = new HttpClient(handler, disposeHandler: false);
        using var runtime = new WorkflowStepRuntimeClient(
            new Uri("http://127.0.0.1:8080"),
            httpClient: client);
        var response = await runtime.ExecuteAsync(new WorkflowStepRequest(
            "run-one",
            "workflow-one",
            "1.0.0",
            "draft",
            "text.generate",
            "1.0.0",
            new Dictionary<string, string> { ["instruction"] = "Write" },
            new Dictionary<string, JsonNode?> { ["request"] = JsonNode.Parse("""{ "title": "T" }""") },
            "text",
            ServiceKind: "inference:openai",
            Operation: "chat",
            ConnectionId: "conn-one",
            CapabilityToken: "token-one",
            Attempt: 2,
            ProjectId: "project-one"));

        Assert.True(response.Succeeded);
        Assert.NotNull(captured);
        using var document = JsonDocument.Parse(captured!);
        var root = document.RootElement;
        Assert.Equal("inference:openai", root.GetProperty("service_kind").GetString());
        Assert.Equal("chat", root.GetProperty("operation").GetString());
        Assert.Equal("conn-one", root.GetProperty("connection_id").GetString());
        Assert.Equal("token-one", root.GetProperty("capability_token").GetString());
        Assert.Equal(2, root.GetProperty("attempt").GetInt32());
        Assert.Equal("project-one", root.GetProperty("project_id").GetString());
    }

    [Fact]
    public async Task Host_issued_capability_and_serialized_request_verify_in_python()
    {
        var root = TemporaryDirectory();
        Directory.CreateDirectory(root);
        try
        {
            var repo = RepositoryRoot();
            var python = FindPython(repo);
            if (python is null)
            {
                return;
            }

            using var issuer = CapabilityTokenIssuer.Ensure(root);
            var token = issuer.Issue(
                "run-one",
                "draft",
                2,
                "project-one",
                "conn-one",
                "chat",
                TimeSpan.FromSeconds(30));
            string? captured = null;
            using var client = new HttpClient(
                new CaptureHandler(body => captured = body),
                disposeHandler: false);
            using var runtime = new WorkflowStepRuntimeClient(
                new Uri("http://127.0.0.1:8080"),
                httpClient: client);
            var response = await runtime.ExecuteAsync(new WorkflowStepRequest(
                "run-one",
                "workflow-one",
                "1.0.0",
                "draft",
                "text.generate",
                "1.0.0",
                new Dictionary<string, string> { ["instruction"] = "Write" },
                new Dictionary<string, JsonNode?>
                {
                    ["request"] = JsonNode.Parse("""{ "title": "T" }"""),
                },
                "text",
                ServiceKind: "inference:openai",
                Operation: "chat",
                ConnectionId: "conn-one",
                CapabilityToken: token,
                Attempt: 2,
                ProjectId: "project-one"));
            Assert.True(response.Succeeded);
            var bodyPath = Path.Combine(root, "request.json");
            File.WriteAllText(bodyPath, captured!, new UTF8Encoding(false));
            var script = """
                import json, os, sys
                sys.path.insert(0, os.path.join(sys.argv[1], 'src'))
                from inference.security.capabilities import WorkflowCapabilityVerifier
                body = json.load(open(sys.argv[3], encoding='utf-8'))
                verifier = WorkflowCapabilityVerifier.from_file(sys.argv[2])
                claims = verifier.verify(
                    body['capability_token'],
                    run_id=body['run_id'],
                    step_id=body['step_id'],
                    attempt=body['attempt'],
                    project_id=body['project_id'],
                    connection_id=body['connection_id'],
                    operation=body['operation'],
                )
                assert claims.connection_id == body['connection_id']
                assert claims.attempt == body['attempt']
                """;
            var start = new ProcessStartInfo(python)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(script);
            start.ArgumentList.Add(repo);
            start.ArgumentList.Add(issuer.PublicKeyPath);
            start.ArgumentList.Add(bodyPath);
            using var process = Process.Start(start)!;
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(
                process.ExitCode == 0,
                $"Python verifier failed ({process.ExitCode}): {stderr}{stdout}");
        }
        finally
        {
            Delete(root);
        }
    }

    private static string? FindPython(string repo)
    {
        var candidates = new List<string>();
        if (Environment.GetEnvironmentVariable("STORYFORGE_TEST_PYTHON") is { } configured
            && File.Exists(configured))
        {
            candidates.Add(configured);
        }

        candidates.Add(Path.Combine(repo, ".venv", "Scripts", "python.exe"));
        candidates.Add(Path.Combine(repo, ".venv", "bin", "python"));
        candidates.Add("python");
        candidates.Add("python3");
        foreach (var candidate in candidates)
        {
            if (candidate.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !File.Exists(candidate))
            {
                continue;
            }

            try
            {
                var probe = new ProcessStartInfo(candidate)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                probe.ArgumentList.Add("-c");
                probe.ArgumentList.Add("import cryptography");
                using var process = Process.Start(probe);
                if (process is null)
                {
                    continue;
                }

                process.WaitForExit(10000);
                if (process.ExitCode == 0)
                {
                    return candidate;
                }
            }
            catch (Exception exception) when (
                exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // Try the next interpreter.
            }
        }

        return null;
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
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static WorkflowPackageLoader Loader() => new(WorkflowStepTypeCatalog.Platform);

    private static WorkflowPackage LoadPackage(string root)
    {
        var directory = Path.Combine(root, "service-test");
        WritePackage(directory);
        var loaded = Loader().Load(directory);
        Assert.True(
            loaded.IsValid,
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(d => d.Message)));
        return loaded.Package!;
    }

    private static void WritePackage(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            """
            schema: storyforge.workflow/v2
            id: service-test
            name: Service test
            version: 1.0.0
            description: Generates one text output using a connection.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/text.yaml
            steps:
              - id: draft
                uses: text.generate@1.0.0
                description: Draft the text.
                service-kind: inference:openai
                operation: chat
                config:
                  instruction: Write one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "brief.yaml"),
            """
            schema: storyforge.data-model/v1
            id: brief
            name: Brief
            version: 1.0.0
            kind: object
            description: A brief.
            fields:
              - name: title
                type: string
                required: true
                description: The title.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "text.yaml"),
            """
            schema: storyforge.data-model/v1
            id: draft-text
            name: Draft text
            version: 1.0.0
            kind: text
            description: Draft text.
            """);
    }

    private static string CreateProject(string root)
    {
        var data = Path.Combine(root, "data");
        Directory.CreateDirectory(data);
        var projects = new ProjectStore(Path.Combine(data, "runs.db"));
        return projects.Create("Connection project", null).ProjectId;
    }

    private static string AddConnection(string root, string serviceKind, string label)
    {
        var store = new ConnectionStore(Path.Combine(root, "data", "app.db"));
        var id = "conn-" + Guid.NewGuid().ToString("N")[..12];
        var now = DateTimeOffset.UtcNow;
        store.CreateUserConnection(new ConnectionRecord(
            id,
            ConnectionService.LocalOwnerUserId,
            serviceKind,
            label,
            null,
            "bearer",
            "{}",
            "connection-" + id,
            "active",
            now,
            now,
            null,
            null));
        return id;
    }

    private static void AddGrant(
        string root,
        string projectId,
        string connectionId,
        string serviceKind,
        string[] operations,
        bool? isDefault = null)
    {
        var store = new ConnectionStore(Path.Combine(root, "data", "app.db"));
        store.UpsertGrant(
            projectId,
            connectionId,
            serviceKind,
            operations,
            ConnectionService.LocalOwnerUserId,
            DateTimeOffset.UtcNow,
            isDefault);
    }

    private static ConnectionService CreateService(string root, HttpMessageHandler handler)
    {
        var data = Path.Combine(root, "data");
        var projects = new ProjectStore(Path.Combine(data, "runs.db"));
        var transport = new ProviderSettingsTransport(
            new Uri("http://127.0.0.1:8080"),
            httpClient: new HttpClient(handler, disposeHandler: false));
        return new ConnectionService(
            new ConnectionStore(Path.Combine(data, "app.db")),
            transport,
            projects);
    }

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal)
        {
            ["brief"] = JsonNode.Parse("""{ "title": "The Quiet Part" }"""),
        };

    private static string TemporaryDirectory() =>
        Path.Combine(Path.GetTempPath(), "sf-conn-workflow-" + Guid.NewGuid().ToString("N"));

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        private readonly Action<string> _capture;

        public CaptureHandler(Action<string> capture)
        {
            _capture = capture;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            _capture(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"status":"succeeded","outputs":{"text":"ok"},"diagnostics":[]}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        }
    }

    private class CredentialHandler : HttpMessageHandler
    {
        public bool SecretSet { get; set; } = true;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get
                && request.RequestUri!.AbsolutePath == "/v1/admin/config")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new
                        {
                            config = new { providers = new { openai = true } },
                            integrations = new object[]
                            {
                                new
                                {
                                    definition_id = "openai",
                                    display_name = "OpenAI",
                                    enabled = true,
                                    accepts_api_key = true,
                                    api_key_set = true,
                                    api_key_source = "environment",
                                    restart_required = false,
                                    warning = (string?)null,
                                    verified = true,
                                    verified_at = "2026-12-16T18:00:00Z",
                                },
                            },
                            media_integrations = Array.Empty<object>(),
                        }),
                        Encoding.UTF8,
                        "application/json"),
                });
            }

            if (request.Method == HttpMethod.Get
                && request.RequestUri!.AbsolutePath.Contains("/credential", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(new
                        {
                            api_key_set = SecretSet,
                            api_key_source = SecretSet ? "managed" : "unset",
                            restart_required = false,
                            warning = (string?)null,
                        }),
                        Encoding.UTF8,
                        "application/json"),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent(
                    """{"error":{"code":"not_found","message":"No such route."}}""",
                    Encoding.UTF8,
                    "application/json"),
            });
        }
    }

    private sealed class WebWorkflowHandler : CredentialHandler
    {
        public List<string> StepBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get
                && request.RequestUri!.AbsolutePath == "/v1/health")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        RuntimeStubServer.HealthyHealth,
                        Encoding.UTF8,
                        "application/json"),
                };
            }

            if (request.Method == HttpMethod.Post
                && request.RequestUri!.AbsolutePath == "/v1/workflow/steps/execute")
            {
                StepBodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"status":"succeeded","outputs":{"text":"ok"},"diagnostics":[]}""",
                        Encoding.UTF8,
                        "application/json"),
                };
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class FakeAuthorizer : IWorkflowStepConnectionAuthorizer
    {
        public List<int> Attempts { get; } = [];

        public Task<WorkflowStepAuthorizationResult> AuthorizeAsync(
            WorkflowStepAuthorizationRequest request,
            CancellationToken cancellationToken = default)
        {
            Attempts.Add(request.Attempt);
            return Task.FromResult(new WorkflowStepAuthorizationResult(
                request.ServiceKind,
                request.Operation,
                request.ConnectionId,
                "capability-" + request.Attempt));
        }
    }

    private sealed class RefusingAuthorizer : IWorkflowStepConnectionAuthorizer
    {
        public Task<WorkflowStepAuthorizationResult> AuthorizeAsync(
            WorkflowStepAuthorizationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new WorkflowConnectionException(
                "connection_grant_missing",
                "Project no longer has an active grant.");
    }

    private sealed class RecordingRuntime : IWorkflowStepRuntime
    {
        private readonly bool _failFirst;

        public RecordingRuntime(bool failFirst = false)
        {
            _failFirst = failFirst;
        }

        public List<WorkflowStepRequest> Requests { get; } = [];

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (_failFirst && Requests.Count == 1)
            {
                return Task.FromResult(new WorkflowStepResponse(
                    WorkflowRunStatuses.Failed,
                    new Dictionary<string, JsonNode?>(),
                    ["temporary failure"]));
            }

            return Task.FromResult(new WorkflowStepResponse(
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, JsonNode?> { ["text"] = "ok" },
                []));
        }
    }
}
