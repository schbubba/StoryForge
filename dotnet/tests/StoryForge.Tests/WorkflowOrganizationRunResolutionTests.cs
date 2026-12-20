using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// Runs, batches and draft tests resolve packages from the project organization.
/// </summary>
public sealed class WorkflowOrganizationRunResolutionTests
{
    private const string OrgA = OrganizationIds.LocalOrganization;

    [Fact]
    public async Task Host_resolves_run_batch_and_draft_test_packages_by_project_organization()
    {
        using var temp = new ScopedTemp();
        CopyExamplePackage(temp);
        await SetupOwnerAsync(temp);
        await using var server = await StartNetworkAsync(temp);
        using var owner = Client(server);
        var login = await LoginAsync(owner, "owner", "correct horse battery");
        using (login.Response)
        {
            var csrf = login.Csrf;

            var workflowA = $"scope-a-{temp.Id}";
            var draftA = await CreatePublishedDraftAsync(
                owner,
                csrf,
                "text-generation",
                workflowA,
                "Owner organization workflow");
            using (var collisionUpdate = await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/workflow-builder/drafts/{draftA.DraftId}",
                ToContent(draftA) with { Version = "1.0.0-draft" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, collisionUpdate.StatusCode);
            }

            using (var collisionPublish = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/workflow-builder/drafts/{draftA.DraftId}/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, collisionPublish.StatusCode);
            }

            using (var restoreDraft = await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/workflow-builder/drafts/{draftA.DraftId}",
                ToContent(draftA) with { Version = "1.0.0" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, restoreDraft.StatusCode);
            }

            var projectA = await CreateProjectAsync(owner, csrf, "Org A project");
            Assert.Equal(HttpStatusCode.Accepted, (await StartRunAsync(
                owner,
                csrf,
                projectA,
                workflowA,
                "Org A run")).StatusCode);
            using var batchA = await StartBatchAsync(
                owner,
                csrf,
                projectA,
                workflowA,
                "Org A batch");
            Assert.Equal(HttpStatusCode.Created, batchA.StatusCode);
            using var testA = await TestDraftAsync(owner, csrf, projectA, draftA.DraftId);
            Assert.Equal(HttpStatusCode.Accepted, testA.StatusCode);
            using (var testRun = JsonDocument.Parse(
                await testA.Content.ReadAsStringAsync()))
            {
                var runId = testRun.RootElement.GetProperty("runId").GetString()!;
                using var detail = JsonDocument.Parse(
                    await owner.GetStringAsync($"/api/runs/{runId}"));
                Assert.Equal(
                    "1.0.0-draft-2",
                    detail.RootElement.GetProperty("workflowVersion").GetString());
            }

            using (var createOrganization = await SendAsync(
                owner,
                HttpMethod.Post,
                "/api/organizations",
                new { name = "Second run tenant" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, createOrganization.StatusCode);
                using var organization = JsonDocument.Parse(
                    await createOrganization.Content.ReadAsStringAsync());
                Assert.NotEqual(
                    OrgA,
                    organization.RootElement.GetProperty("organizationId").GetString());
            }

            Assert.Equal(HttpStatusCode.NotFound, (await StartRunAsync(
                owner,
                csrf,
                projectA,
                workflowA,
                "Org A project in org B")).StatusCode);
            var workflowB = $"scope-b-{temp.Id}";
            var draftB = await CreatePublishedDraftAsync(
                owner,
                csrf,
                "text-generation",
                workflowB,
                "Second organization workflow");
            var projectB = await CreateProjectAsync(owner, csrf, "Org B project");

            Assert.Equal(HttpStatusCode.Accepted, (await StartRunAsync(
                owner,
                csrf,
                projectB,
                workflowB,
                "Org B run")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await StartRunAsync(
                owner,
                csrf,
                projectB,
                workflowA,
                "Org A workflow in org B")).StatusCode);
            using var hiddenBatch = await StartBatchAsync(
                owner,
                csrf,
                projectB,
                workflowA,
                "Org A batch in org B");
            Assert.Equal(HttpStatusCode.NotFound, hiddenBatch.StatusCode);
            using var hiddenTest = await TestDraftAsync(owner, csrf, projectB, draftA.DraftId);
            Assert.Equal(HttpStatusCode.NotFound, hiddenTest.StatusCode);
            using var testB = await TestDraftAsync(owner, csrf, projectB, draftB.DraftId);
            Assert.Equal(HttpStatusCode.Accepted, testB.StatusCode);

            using (var switchBack = await SendAsync(
                owner,
                HttpMethod.Put,
                "/api/organizations/active",
                new { organizationId = OrgA },
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, switchBack.StatusCode);
            }

            Assert.Equal(HttpStatusCode.NotFound, (await StartRunAsync(
                owner,
                csrf,
                projectA,
                workflowB,
                "Org B workflow in org A")).StatusCode);
            using var hiddenBatchInA = await StartBatchAsync(
                owner,
                csrf,
                projectA,
                workflowB,
                "Org B batch in org A");
            Assert.Equal(HttpStatusCode.NotFound, hiddenBatchInA.StatusCode);
            using var hiddenTestInA = await TestDraftAsync(owner, csrf, projectA, draftB.DraftId);
            Assert.Equal(HttpStatusCode.NotFound, hiddenTestInA.StatusCode);
        }
    }

    [Fact]
    public async Task Builder_endpoint_without_rbac_uses_project_organization()
    {
        using var temp = new ScopedTemp();
        CopyExamplePackage(temp);
        const string organizationId = "org_local_project";
        var builder = new WorkflowBuilderService(temp.Workflows, temp.Data);
        var draft = builder.CreateDraft(
            organizationId,
            new WorkflowBuilderCreateRequestDto("text-generation"));
        var saved = builder.UpdateDraft(
            organizationId,
            draft.DraftId,
            ToContent(draft) with
            {
                Id = $"local-project-{temp.Id}",
                Version = "1.0.0",
                Description = "Local project organization workflow",
            });
        var projects = new ProjectStore(Path.Combine(temp.Data, "runs.db"));
        var project = projects.CreateInOrganization(
            "Local organization project",
            null,
            null,
            null,
            organizationId);
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var store = new WorkflowRunStore(projects.DatabasePath);
        var runs = new WorkflowRunService(store, loader, new FakeRuntime());
        var runApi = new WorkflowRunApi(runs, loader, projects, autoRun: false);

        var webBuilder = WebApplication.CreateBuilder();
        webBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = webBuilder.Build();
        WorkflowBuilderEndpoints.Map(
            app,
            new WorkflowBuilderService(temp.Workflows, temp.Data, loader, runApi),
            projects);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using (var missingProject = await client.PostAsJsonAsync(
            $"/api/workflow-builder/drafts/{saved.DraftId}/test",
            new { inputs = new { brief = new { topic = "Missing project" } } }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingProject.StatusCode);
        }

        using var response = await client.PostAsJsonAsync(
            $"/api/workflow-builder/drafts/{saved.DraftId}/test",
            new
            {
                projectId = project.ProjectId,
                inputs = new { brief = new { topic = "Local project scope" } },
            });
        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, responseBody);
        using var started = JsonDocument.Parse(responseBody);
        var runId = started.RootElement.GetProperty("runId").GetString()!;
        Assert.Equal("1.0.0-draft", store.GetRun(runId)!.WorkflowVersion);
    }

    [Fact]
    public async Task Snapshot_retry_resume_and_artifacts_work_after_org_package_leaves_catalog()
    {
        var root = TemporaryDirectory();
        var org = $"org_snapshot_{Guid.NewGuid():N}"[..24];
        try
        {
            var workflows = Path.Combine(root, "workflows");
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(workflows);
            Directory.CreateDirectory(data);
            var builder = new WorkflowBuilderService(workflows, data);
            var draft = builder.CreateDraft(org, new WorkflowBuilderCreateRequestDto("text-generation"));
            var workflowId = $"snapshot-org-{Guid.NewGuid():N}"[..28];
            var saved = builder.UpdateDraft(
                org,
                draft.DraftId,
                ToContent(draft) with
                {
                    Id = workflowId,
                    Version = "1.0.0",
                    Description = "Snapshot scope workflow",
                });
            builder.PublishDraft(org, saved.DraftId);

            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(store.DatabasePath);
            var project = projects.CreateInOrganization(
                "Snapshot project",
                null,
                null,
                null,
                org);
            var runtime = new FakeRuntime();
            var runs = new WorkflowRunService(store, loader, runtime);
            var api = new WorkflowRunApi(runs, loader, projects, autoRun: false);
            var inputs = JsonSerializer.SerializeToElement(new
            {
                brief = new { topic = "Snapshot scope" },
            });

            var (queued, queuedError) = await api.StartAsync(
                workflows,
                data,
                new WorkflowRunStartRequestDto(
                    workflowId,
                    "1.0.0",
                    inputs,
                    null,
                    null,
                    project.ProjectId));
            Assert.Null(queuedError);
            Assert.NotNull(queued);

            var (retryRun, retryError) = await api.StartAsync(
                workflows,
                data,
                new WorkflowRunStartRequestDto(
                    workflowId,
                    "1.0.0",
                    inputs,
                    null,
                    null,
                    project.ProjectId));
            Assert.Null(retryError);
            Assert.NotNull(retryRun);

            var (resumeRun, resumeError) = await api.StartAsync(
                workflows,
                data,
                new WorkflowRunStartRequestDto(
                    workflowId,
                    "1.0.0",
                    inputs,
                    null,
                    null,
                    project.ProjectId));
            Assert.Null(resumeError);
            Assert.NotNull(resumeRun);

            Directory.Delete(
                Path.Combine(data, "workflows", org, $"{workflowId}-v1.0.0"),
                recursive: true);
            var catalog = new WorkflowCatalog(workflows, data, loader);
            Assert.Null(catalog.FindPackage(org, workflowId, "1.0.0"));
            var (missing, error) = await api.StartAsync(
                workflows,
                data,
                new WorkflowRunStartRequestDto(
                    workflowId,
                    "1.0.0",
                    inputs,
                    null,
                    null,
                    project.ProjectId));
            Assert.Null(missing);
            Assert.Contains("was not found", error, StringComparison.Ordinal);

            await runs.ExecuteAsync(queued!.RunId);
            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(queued.RunId)!.Status);
            Assert.NotEmpty(api.Artifacts(queued.RunId)!);

            runtime.Fail = true;
            await runs.ExecuteAsync(retryRun!.RunId);
            Assert.Equal(WorkflowRunStatuses.Failed, store.GetRun(retryRun.RunId)!.Status);
            runtime.Fail = false;
            api.RetryStep(retryRun.RunId, "generate");
            await WaitForRunAsync(store, retryRun.RunId, WorkflowRunStatuses.Succeeded);
            Assert.NotEmpty(api.Artifacts(retryRun.RunId)!);

            api.Resume(resumeRun!.RunId);
            await WaitForRunAsync(store, resumeRun.RunId, WorkflowRunStatuses.Succeeded);
            Assert.NotEmpty(api.Artifacts(resumeRun.RunId)!);
        }
        finally
        {
            Delete(root);
        }
    }

    private static async Task<WorkflowBuilderDraftDto> CreatePublishedDraftAsync(
        HttpClient client,
        string csrf,
        string template,
        string workflowId,
        string description)
    {
        using var create = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/workflow-builder/drafts",
            new { template },
            csrf);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var draft = await create.Content.ReadFromJsonAsync<WorkflowBuilderDraftDto>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(draft);
        WorkflowBuilderDraftDto updated;
        using (var update = await SendAsync(
            client,
            HttpMethod.Put,
            $"/api/workflow-builder/drafts/{draft!.DraftId}",
            ToContent(draft) with
            {
                Id = workflowId,
                Version = "1.0.0",
                Description = description,
            },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            updated = (await update.Content.ReadFromJsonAsync<WorkflowBuilderDraftDto>(
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }))!;
        }

        using (var publish = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{updated.DraftId}/publish",
            null,
            csrf))
        {
            Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        }

        return updated;
    }

    private static async Task<string> CreateProjectAsync(
        HttpClient client,
        string csrf,
        string name)
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/projects",
            new { name },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("projectId").GetString()!;
    }

    private static Task<HttpResponseMessage> StartRunAsync(
        HttpClient client,
        string csrf,
        string projectId,
        string workflowId,
        string topic) =>
        SendAsync(
            client,
            HttpMethod.Post,
            "/api/runs",
            new
            {
                projectId,
                workflowId,
                version = "1.0.0",
                inputs = new { brief = new { topic } },
            },
            csrf);

    private static Task<HttpResponseMessage> StartBatchAsync(
        HttpClient client,
        string csrf,
        string projectId,
        string workflowId,
        string topic) =>
        SendAsync(
            client,
            HttpMethod.Post,
            "/api/batches",
            new
            {
                projectId,
                workflowId,
                version = "1.0.0",
                items = new[]
                {
                    new { inputs = new { brief = new { topic } } },
                },
            },
            csrf);

    private static Task<HttpResponseMessage> TestDraftAsync(
        HttpClient client,
        string csrf,
        string projectId,
        string draftId) =>
        SendAsync(
            client,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{draftId}/test",
            new
            {
                projectId,
                inputs = new { brief = new { topic = "Draft scope" } },
            },
            csrf);

    private static async Task WaitForRunAsync(
        WorkflowRunStore store,
        string runId,
        string status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var run = store.GetRun(runId);
            if (run?.Status == status)
            {
                return;
            }

            if (run is not null && WorkflowRunStatuses.IsTerminal(run.Status))
            {
                Assert.Fail($"Run '{runId}' stopped with {run.Status}: {run.Error}");
            }

            await Task.Delay(25);
        }

        Assert.Fail($"Run '{runId}' did not reach {status}.");
    }

    private static WorkflowBuilderDraftContentDto ToContent(WorkflowBuilderDraftDto draft) =>
        new(
            draft.Schema,
            draft.Id,
            draft.Name,
            draft.Version,
            draft.Description,
            draft.Category,
            draft.Subcategory,
            draft.Metadata,
            draft.RequiredCapabilities,
            draft.Inputs,
            draft.Outputs,
            draft.Models,
            draft.Steps);

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request);
    }

    private static async Task SetupOwnerAsync(ScopedTemp temp)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = temp.Data,
            WorkflowsDirectory = temp.Workflows,
            UiDirectory = Path.Combine(temp.Root, "no-ui"),
        });
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartNetworkAsync(ScopedTemp temp) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = temp.Data,
            WorkflowsDirectory = temp.Workflows,
            UiDirectory = Path.Combine(temp.Root, "no-ui"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static void CopyExamplePackage(ScopedTemp temp) =>
        CopyDirectory(
            RepositoryPath("workflows", "example-story"),
            Path.Combine(temp.Workflows, "example-story"));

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

    private static string RepositoryPath(params string[] segments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
        return Path.Combine(new[] { root }.Concat(segments).ToArray());
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-org-snapshot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public bool Fail { get; set; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("The runtime failed.");
            }

            return Task.FromResult(new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("Snapshot output."),
                },
                []));
        }
    }

    private sealed class ScopedTemp : IDisposable
    {
        public ScopedTemp()
        {
            Id = Guid.NewGuid().ToString("N")[..8];
            Root = Path.Combine(
                Path.GetTempPath(),
                $"storyforge-org-run-{Guid.NewGuid():N}");
            Workflows = Path.Combine(Root, "workflows");
            Data = Path.Combine(Root, "data");
            Directory.CreateDirectory(Workflows);
            Directory.CreateDirectory(Data);
        }

        public string Id { get; }

        public string Root { get; }

        public string Workflows { get; }

        public string Data { get; }

        public void Dispose()
        {
            Delete(Root);
        }
    }
}
