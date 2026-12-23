using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using StoryForge.App.Web;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Builder drafts serialize to canonical packages through the real loader.</summary>
public sealed class WorkflowBuilderTests
{
    private const string Org = OrganizationIds.LocalOrganization;

    [Fact]
    public void Starter_drafts_validate_and_publish_through_the_normal_loader()
    {
        using var temp = new BuilderTemp();
        var builder = new WorkflowBuilderService(temp.Workflows, temp.Data);

        foreach (var template in builder.Templates())
        {
            var draft = builder.CreateDraft(Org, new WorkflowBuilderCreateRequestDto(template.Id));
            if (template.Id == "blank")
            {
                var invalid = builder.ValidateDraft(Org, draft.DraftId);
                Assert.False(invalid.Valid);
                Assert.Contains(
                    invalid.Diagnostics,
                    diagnostic => diagnostic.Severity == "error");
                continue;
            }

            var content = ToContent(draft);
            content = content with
            {
                Id = $"{template.Id}-{temp.Id}",
                Version = "1.0.0",
            };
            var saved = builder.UpdateDraft(Org, draft.DraftId, content);
            var validation = builder.ValidateDraft(Org, saved.DraftId);

            Assert.True(validation.Valid);
            Assert.DoesNotContain(
                validation.Diagnostics,
                item => item.Severity == "error");

            var published = builder.PublishDraft(Org, saved.DraftId);
            Assert.Equal(saved.Id, published.Id);
            Assert.Equal("1.0.0", published.Version);

            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var found = loader.Discover(temp.OrgWorkflows).Packages
                .Single(package => package.Id == saved.Id && package.Version == "1.0.0");
            Assert.Equal(saved.Steps.Count, found.Steps.Count);
            Assert.Contains(saved.Id, loader.Discover(temp.OrgWorkflows).Packages.Select(p => p.Id));
            Assert.Contains("1.0.0", builder.ListVersions(Org, saved.Id).Select(v => v.Version));
        }
    }

    [Fact]
    public void Validation_reports_step_context_and_publish_refuses_invalid_drafts()
    {
        using var temp = new BuilderTemp();
        var builder = new WorkflowBuilderService(temp.Workflows, temp.Data);
        var draft = builder.CreateDraft(Org, new WorkflowBuilderCreateRequestDto("text-generation"));
        var content = ToContent(draft) with
        {
            Id = "context-workflow",
            RequiredCapabilities = [],
        };
        builder.UpdateDraft(Org, draft.DraftId, content);

        var validation = builder.ValidateDraft(Org, draft.DraftId);

        Assert.False(validation.Valid);
        var capability = Assert.Single(validation.Diagnostics, diagnostic =>
            diagnostic.Code == "package.capability-missing");
        Assert.Equal("generate", capability.StepId);
        var error = Assert.Throws<WorkflowBuilderValidationException>(
            () => builder.PublishDraft(Org, draft.DraftId));
        Assert.Contains(
            error.Diagnostics,
            diagnostic => diagnostic.Code == "package.capability-missing");
        Assert.False(Directory.Exists(Path.Combine(temp.OrgWorkflows, "context-workflow-v1.0.0")));
    }

    [Fact]
    public void Validation_flags_credential_like_fields_but_allows_warnings()
    {
        using var temp = new BuilderTemp();
        var builder = new WorkflowBuilderService(temp.Workflows, temp.Data);
        var draft = builder.CreateDraft(Org, new WorkflowBuilderCreateRequestDto("text-generation"));
        var models = draft.Models
            .Select((model, index) => index == 0
                ? model with
                {
                    Fields = model.Fields.Append(new WorkflowModelFieldDto(
                        "apiKey",
                        "string",
                        false,
                        "Provider API key.",
                        null,
                        null,
                        new Dictionary<string, string>())).ToArray(),
                }
                : model)
            .ToArray();
        var content = ToContent(draft) with
        {
            Id = "credential-workflow",
            Outputs = [],
            Models = models,
            Metadata = new Dictionary<string, string> { ["apiKey"] = "not-a-real-key" },
        };
        builder.UpdateDraft(Org, draft.DraftId, content);

        var validation = builder.ValidateDraft(Org, draft.DraftId);

        Assert.False(validation.Valid);
        Assert.Contains(
            validation.Diagnostics,
            diagnostic => diagnostic.Code == "builder.credential-field");
        Assert.Contains(
            validation.Diagnostics,
            diagnostic => diagnostic is
            {
                Code: "builder.credential-field",
                ModelId: "request",
            } && diagnostic.Message.Contains("apiKey", StringComparison.Ordinal));
        Assert.Contains(
            validation.Diagnostics,
            diagnostic => diagnostic is
            {
                Code: "builder.no-final-outputs",
                Severity: "warning",
            });
    }

    [Fact]
    public void Published_versions_are_immutable_and_drafts_stay_editable()
    {
        using var temp = new BuilderTemp();
        var builder = new WorkflowBuilderService(temp.Workflows, temp.Data);
        var draft = builder.CreateDraft(Org, new WorkflowBuilderCreateRequestDto("text-generation"));
        var firstContent = ToContent(draft) with
        {
            Id = $"stable-{temp.Id}",
            Version = "1.0.0",
        };
        var saved = builder.UpdateDraft(Org, draft.DraftId, firstContent);
        builder.PublishDraft(Org, saved.DraftId);
        var packageDirectory = Path.Combine(temp.OrgWorkflows, $"{saved.Id}-v1.0.0");
        var manifestBefore = File.ReadAllText(Path.Combine(packageDirectory, "workflow.yaml"));

        var edited = builder.UpdateDraft(Org, saved.DraftId, ToContent(saved) with
        {
            Description = "Changed draft description.",
        });
        Assert.Equal("Changed draft description.", edited.Description);
        Assert.Equal(manifestBefore, File.ReadAllText(Path.Combine(packageDirectory, "workflow.yaml")));

        var conflict = Assert.Throws<WorkflowBuilderConflictException>(
            () => builder.PublishDraft(Org, saved.DraftId));
        Assert.Contains("already published", conflict.Message, StringComparison.Ordinal);

        builder.UpdateDraft(Org, saved.DraftId, ToContent(edited) with
        {
            Version = "1.1.0",
        });
        var second = builder.PublishDraft(Org, saved.DraftId);
        Assert.Equal("1.1.0", second.Version);
        Assert.Equal(
            ["1.1.0", "1.0.0"],
            builder.ListVersions(Org, saved.Id).Select(version => version.Version));
    }

    [Fact]
    public void Export_import_round_trips_models_steps_and_extra_files()
    {
        using var temp = new BuilderTemp();
        var builder = new WorkflowBuilderService(temp.Workflows, temp.Data);
        var source = builder.CreateDraft(Org, new WorkflowBuilderCreateRequestDto("review-pipeline"));
        var content = ToContent(source) with
        {
            Id = $"round-trip-{temp.Id}",
        };
        var saved = builder.UpdateDraft(Org, source.DraftId, content);
        var exported = builder.ExportDraft(Org, saved.DraftId);

        var imported = builder.ImportDraft(Org, new WorkflowBuilderImportRequestDto(
            exported.FileName,
            exported.ContentBase64));
        var importedValidation = builder.ValidateDraft(Org, imported.DraftId);
        Assert.True(importedValidation.Valid);
        Assert.Equal(saved.Id, imported.Id);
        Assert.Equal(saved.Models.Count, imported.Models.Count);
        Assert.Equal(saved.Steps.Count, imported.Steps.Count);
        Assert.Equal(
            saved.Steps.Select(step => step.DependsOn),
            imported.Steps.Select(step => step.DependsOn));

        var publish = builder.PublishDraft(Org, imported.DraftId);
        Assert.Equal(saved.Id, publish.Id);
    }

    [Fact]
    public void Import_rejects_unsafe_archives_and_invalid_packages()
    {
        using var temp = new BuilderTemp();
        var builder = new WorkflowBuilderService(temp.Workflows, temp.Data);

        var unsafeArchive = Zip(new Dictionary<string, string>
        {
            ["../escape.yaml"] = "id: escape",
        });
        Assert.Throws<ArgumentException>(() => builder.ImportDraft(Org,
            new WorkflowBuilderImportRequestDto("unsafe.zip", unsafeArchive)));

        var invalidArchive = Zip(new Dictionary<string, string>
        {
            ["workflow.yaml"] = "schema: storyforge.workflow/v1\nid: Broken Id\n",
        });
        var error = Assert.Throws<WorkflowBuilderValidationException>(
            () => builder.ImportDraft(Org,
                new WorkflowBuilderImportRequestDto("invalid.zip", invalidArchive)));
        Assert.NotEmpty(error.Diagnostics);
    }

    [Fact]
    public async Task Host_builder_endpoints_run_the_draft_lifecycle()
    {
        using var temp = new BuilderTemp();
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            WorkflowsDirectory = temp.Workflows,
            DataDirectory = temp.Data,
            UiDirectory = Path.Combine(temp.Root, "no-ui"),
        });
        using var client = server.CreateClient();

        using (var templates = await client.GetAsync("/api/workflow-builder/templates"))
        {
            Assert.Equal(HttpStatusCode.OK, templates.StatusCode);
            using var json = JsonDocument.Parse(await templates.Content.ReadAsStringAsync());
            Assert.Equal(3, json.RootElement.GetArrayLength());
        }

        using var create = await client.PostAsJsonAsync(
            "/api/workflow-builder/drafts",
            new { template = "text-generation" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<WorkflowBuilderDraftDto>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(created);
        var workflowId = $"api-builder-{temp.Id}";
        using (var update = await client.PutAsJsonAsync(
            $"/api/workflow-builder/drafts/{created!.DraftId}",
            ToContent(created) with { Id = workflowId, Version = "1.0.0" }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var validate = await client.PostAsync(
            $"/api/workflow-builder/drafts/{created.DraftId}/validate",
            null))
        {
            Assert.Equal(HttpStatusCode.OK, validate.StatusCode);
            using var json = JsonDocument.Parse(await validate.Content.ReadAsStringAsync());
            Assert.True(json.RootElement.GetProperty("valid").GetBoolean());
        }

        using (var publish = await client.PostAsync(
            $"/api/workflow-builder/drafts/{created.DraftId}/publish",
            null))
        {
            Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        }

        using (var conflict = await client.PostAsync(
            $"/api/workflow-builder/drafts/{created.DraftId}/publish",
            null))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }

        using (var versions = await client.GetAsync(
            $"/api/workflow-builder/versions/{workflowId}"))
        {
            Assert.Equal(HttpStatusCode.OK, versions.StatusCode);
            using var json = JsonDocument.Parse(await versions.Content.ReadAsStringAsync());
            Assert.Contains("1.0.0", json.RootElement.ToString());
        }

        using (var detail = await client.GetAsync($"/api/workflows/{workflowId}/1.0.0"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        }

        using (var publishedExport = await client.GetAsync(
            $"/api/workflows/{workflowId}/1.0.0/export"))
        {
            Assert.Equal(HttpStatusCode.OK, publishedExport.StatusCode);
        }

        using var export = await client.GetAsync(
            $"/api/workflow-builder/drafts/{created.DraftId}/export");
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        var exported = await export.Content.ReadFromJsonAsync<WorkflowBuilderExportDto>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(exported);
        using var imported = await client.PostAsJsonAsync(
            "/api/workflow-builder/import",
            new { fileName = exported!.FileName, contentBase64 = exported.ContentBase64 });
        Assert.Equal(HttpStatusCode.Created, imported.StatusCode);
        var importedDraft = await imported.Content.ReadFromJsonAsync<WorkflowBuilderDraftDto>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(importedDraft);
        Assert.Equal(workflowId, importedDraft!.Id);
        using var delete = await client.DeleteAsync(
            $"/api/workflow-builder/drafts/{importedDraft.DraftId}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
    }

    [Fact]
    public async Task Host_builder_draft_update_rejects_stale_if_match()
    {
        using var temp = new BuilderTemp();
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            WorkflowsDirectory = temp.Workflows,
            DataDirectory = temp.Data,
            UiDirectory = Path.Combine(temp.Root, "no-ui"),
        });
        using var client = server.CreateClient();

        using var create = await client.PostAsJsonAsync(
            "/api/workflow-builder/drafts",
            new { template = "text-generation" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<WorkflowBuilderDraftDto>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(created);
        var createEtag = create.Headers.ETag?.ToString();
        Assert.False(string.IsNullOrWhiteSpace(createEtag));

        using var read = await client.GetAsync(
            $"/api/workflow-builder/drafts/{created!.DraftId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var currentEtag = read.Headers.ETag?.ToString();
        Assert.Equal(createEtag, currentEtag);

        var firstContent = ToContent(created) with { Description = "First session edit" };
        using (var firstSave = await PutDraftAsync(
            client,
            created.DraftId,
            firstContent,
            createEtag))
        {
            Assert.Equal(HttpStatusCode.OK, firstSave.StatusCode);
            var updatedEtag = firstSave.Headers.ETag?.ToString();
            Assert.False(string.IsNullOrWhiteSpace(updatedEtag));
            Assert.NotEqual(createEtag, updatedEtag);
            currentEtag = updatedEtag;
        }

        var staleContent = firstContent with { Description = "Second session edit" };
        using (var staleSave = await PutDraftAsync(
            client,
            created.DraftId,
            staleContent,
            createEtag))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, staleSave.StatusCode);
            var error = await staleSave.Content.ReadAsStringAsync();
            Assert.Contains("changed since you read it", error, StringComparison.Ordinal);
        }

        using var preserved = await GetJsonAsync(
            client,
            $"/api/workflow-builder/drafts/{created.DraftId}");
        Assert.Equal(
            "First session edit",
            preserved.RootElement.GetProperty("description").GetString());

        using (var retrySave = await PutDraftAsync(
            client,
            created.DraftId,
            staleContent,
            currentEtag))
        {
            Assert.Equal(HttpStatusCode.OK, retrySave.StatusCode);
        }
    }

    [Fact]
    public async Task Host_draft_test_run_executes_and_stays_distinct_from_published_versions()
    {
        using var temp = new BuilderTemp();
        await using var runtime = await RevisionRuntime.StartAsync();
        runtime.Mode = RevisionRuntimeMode.ProseReply;
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            WorkflowsDirectory = temp.Workflows,
            DataDirectory = temp.Data,
            UiDirectory = Path.Combine(temp.Root, "no-ui"),
            InferenceBaseAddress = runtime.BaseAddress,
            InferenceTimeout = TimeSpan.FromSeconds(10),
        });
        using var client = server.CreateClient();

        using var projectResponse = await client.PostAsJsonAsync(
            "/api/projects",
            new { name = "Builder draft test project" });
        Assert.Equal(HttpStatusCode.Created, projectResponse.StatusCode);
        using var projectJson = JsonDocument.Parse(
            await projectResponse.Content.ReadAsStringAsync());
        var projectId = projectJson.RootElement.GetProperty("projectId").GetString()!;

        using var create = await client.PostAsJsonAsync(
            "/api/workflow-builder/drafts",
            new { template = "text-generation" });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<WorkflowBuilderDraftDto>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(created);
        var workflowId = $"draft-test-{temp.Id}";
        var baseContent = ToContent(created!);

        using (var firstVersion = await client.PutAsJsonAsync(
            $"/api/workflow-builder/drafts/{created!.DraftId}",
            baseContent with { Id = workflowId, Version = "1.0.0" }))
        {
            Assert.Equal(HttpStatusCode.OK, firstVersion.StatusCode);
        }

        using (var publish = await client.PostAsync(
            $"/api/workflow-builder/drafts/{created.DraftId}/publish",
            null))
        {
            Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        }

        using (var collisionVersion = await client.PutAsJsonAsync(
            $"/api/workflow-builder/drafts/{created.DraftId}",
            baseContent with { Id = workflowId, Version = "1.0.0-draft" }))
        {
            Assert.Equal(HttpStatusCode.OK, collisionVersion.StatusCode);
        }

        using (var publishCollision = await client.PostAsync(
            $"/api/workflow-builder/drafts/{created.DraftId}/publish",
            null))
        {
            Assert.Equal(HttpStatusCode.Created, publishCollision.StatusCode);
        }

        using (var restoreDraftVersion = await client.PutAsJsonAsync(
            $"/api/workflow-builder/drafts/{created.DraftId}",
            baseContent with { Id = workflowId, Version = "1.0.0" }))
        {
            Assert.Equal(HttpStatusCode.OK, restoreDraftVersion.StatusCode);
        }

        using var test = await client.PostAsJsonAsync(
            $"/api/workflow-builder/drafts/{created.DraftId}/test",
            new
            {
                projectId,
                inputs = new
                {
                    brief = new { topic = "Tides", details = "A short outline." },
                },
            });
        var testBody = await test.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Accepted, test.StatusCode);
        using var started = JsonDocument.Parse(testBody);
        var runId = started.RootElement.GetProperty("runId").GetString()!;

        var deadline = DateTime.UtcNow.AddSeconds(10);
        JsonElement? detail = null;
        string? status = null;
        while (DateTime.UtcNow < deadline)
        {
            using var current = await GetJsonAsync(client, $"/api/runs/{runId}");
            status = current.RootElement.GetProperty("status").GetString();
            if (status is "succeeded" or "failed" or "cancelled")
            {
                detail = current.RootElement.Clone();
                break;
            }

            await Task.Delay(50);
        }

        Assert.NotNull(detail);
        Assert.True(
            status == "succeeded",
            detail?.GetProperty("error").GetString());
        Assert.Equal(workflowId, detail!.Value.GetProperty("workflowId").GetString());
        Assert.Equal("1.0.0-draft-2", detail.Value.GetProperty("workflowVersion").GetString());
        Assert.Equal(projectId, detail.Value.GetProperty("projectId").GetString());

        using var artifacts = await GetJsonAsync(client, $"/api/runs/{runId}/artifacts");
        var artifact = artifacts.RootElement.EnumerateArray().Single(item =>
            item.GetProperty("stepId").GetString() == "generate");
        Assert.Contains(
            "text",
            artifact.GetProperty("outputs")
                .EnumerateArray()
                .Select(item => item.GetString()));
        var familyId = WorkflowRunStore.FamilyId(workflowId, "generate");
        using var content = await client.GetAsync(
            $"/api/artifacts/{Uri.EscapeDataString(familyId)}/versions/1/content?projectId={projectId}");
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.Contains(
            "Here is a new title.",
            await content.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);

        var published = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform)
            .Discover(temp.OrgWorkflows)
            .Packages
            .Where(package => package.Id == workflowId)
            .Select(package => package.Version)
            .OrderBy(version => version, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "1.0.0", "1.0.0-draft" }, published);
        Assert.False(Directory.Exists(
            Path.Combine(temp.OrgWorkflows, $"{workflowId}-v1.0.0-draft-2")));
    }

    [Fact]
    public void Copy_and_import_preserve_a_v1_schema_while_new_starters_default_to_v2()
    {
        using var temp = new BuilderTemp();
        var source = Path.Combine(RepositoryRoot(), "workflows", "example-story");
        CopyDirectory(source, Path.Combine(temp.Workflows, "example-story"));
        var builder = new WorkflowBuilderService(temp.Workflows, temp.Data);

        var starter = builder.CreateDraft(
            Org, new WorkflowBuilderCreateRequestDto("text-generation"));
        Assert.Equal("storyforge.workflow/v2", starter.Schema);

        var copied = builder.CreateDraft(Org, new WorkflowBuilderCreateRequestDto(
            CopyFromId: "example-story",
            CopyFromVersion: "1.0.0"));
        Assert.Equal("storyforge.workflow/v1", copied.Schema);

        var archive = Zip(Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetRelativePath(source, path).Replace('\\', '/'),
                path => File.ReadAllText(path)));
        var imported = builder.ImportDraft(
            Org,
            new WorkflowBuilderImportRequestDto("example-story.zip", archive));
        Assert.Equal("storyforge.workflow/v1", imported.Schema);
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

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> PutDraftAsync(
        HttpClient client,
        string draftId,
        WorkflowBuilderDraftContentDto content,
        string? ifMatch)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/workflow-builder/drafts/{draftId}")
        {
            Content = JsonContent.Create(content),
        };
        if (!string.IsNullOrWhiteSpace(ifMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return client.SendAsync(request);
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

    private static string Zip(IReadOnlyDictionary<string, string> files)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var pair in files)
            {
                var entry = archive.CreateEntry(pair.Key);
                using var stream = entry.Open();
                var bytes = Encoding.UTF8.GetBytes(pair.Value);
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        return Convert.ToBase64String(memory.ToArray());
    }

    private sealed class BuilderTemp : IDisposable
    {
        public BuilderTemp()
        {
            Id = Guid.NewGuid().ToString("N")[..8];
            Root = Path.Combine(
                Path.GetTempPath(),
                $"storyforge-workflow-builder-{Guid.NewGuid():N}");
            Workflows = Path.Combine(Root, "workflows");
            Data = Path.Combine(Root, "data");
            Directory.CreateDirectory(Workflows);
            Directory.CreateDirectory(Data);
        }

        public string Id { get; }

        public string Root { get; }

        public string Workflows { get; }

        public string Data { get; }

        public string OrgWorkflows =>
            Path.Combine(Data, "workflows", OrganizationIds.LocalOrganization);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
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
}
