using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Organizations;

namespace StoryForge.Tests;

/// <summary>Workflow packages and drafts are isolated by the active organization.</summary>
public sealed class WorkflowOrganizationScopingTests
{
    private const string OrgA = "org_alpha";
    private const string OrgB = "org_beta";

    [Fact]
    public void Catalog_and_builder_isolate_two_organizations()
    {
        using var temp = new ScopedTemp();
        CopyExamplePackage(temp);

        var builder = new WorkflowBuilderService(temp.Workflows, temp.Data);
        var draft = builder.CreateDraft(OrgA, new WorkflowBuilderCreateRequestDto("text-generation"));
        var saved = builder.UpdateDraft(
            OrgA,
            draft.DraftId,
            ToContent(draft) with
            {
                Id = "org-alpha-workflow",
                Version = "1.0.0",
                Description = "Alpha scope workflow",
            });
        var published = builder.PublishDraft(OrgA, saved.DraftId);

        Assert.Equal("org-alpha-workflow", published.Id);
        Assert.Equal("1.0.0", published.Version);
        Assert.True(File.Exists(Path.Combine(
            temp.Data,
            "workflows",
            OrgA,
            "org-alpha-workflow-v1.0.0",
            "workflow.yaml")));
        Assert.True(File.Exists(Path.Combine(
            temp.Data,
            "workflow-builder",
            "organizations",
            OrgA,
            "drafts",
            saved.DraftId + ".json")));
        Assert.False(File.Exists(Path.Combine(
            temp.Data,
            "workflow-builder",
            "drafts",
            saved.DraftId + ".json")));

        var service = new WorkflowApiService(temp.Workflows, temp.Data);
        var alphaCatalog = service.List(OrgA);
        Assert.Empty(alphaCatalog.Diagnostics);
        Assert.Equal(2, alphaCatalog.Packages.Count);
        Assert.Contains(
            alphaCatalog.Packages,
            package => package.Id == "example-story"
                && package.Scope == WorkflowScopes.Installation);
        var alphaPackage = Assert.Single(
            alphaCatalog.Packages,
            package => package.Id == "org-alpha-workflow");
        Assert.Equal(WorkflowScopes.Organization, alphaPackage.Scope);
        Assert.Equal("org-alpha-workflow-v1.0.0", alphaPackage.Path);

        var betaCatalog = service.List(OrgB);
        Assert.Empty(betaCatalog.Diagnostics);
        var betaInstallation = Assert.Single(betaCatalog.Packages);
        Assert.Equal("example-story", betaInstallation.Id);
        Assert.Equal(WorkflowScopes.Installation, betaInstallation.Scope);

        var alphaDetail = service.Find(OrgA, "org-alpha-workflow", "1.0.0").Package;
        Assert.NotNull(alphaDetail);
        Assert.Equal(WorkflowScopes.Organization, alphaDetail!.Scope);
        Assert.Equal("org-alpha-workflow-v1.0.0", alphaDetail.Path);
        Assert.Null(service.Find(OrgB, "org-alpha-workflow", "1.0.0").Package);

        var validated = service.Validate(
            OrgA,
            "org-alpha-workflow-v1.0.0",
            WorkflowScopes.Organization);
        Assert.True(validated.Valid);
        Assert.Equal("org-alpha-workflow", validated.Id);
        var installationValidated = service.Validate(
            OrgA,
            "example-story",
            WorkflowScopes.Installation);
        Assert.True(installationValidated.Valid);
        Assert.Throws<ArgumentException>(() => service.Validate(
            OrgB,
            "org-alpha-workflow-v1.0.0",
            WorkflowScopes.Organization));
        Assert.Throws<ArgumentException>(() => service.Validate(
            OrgA,
            "example-story",
            "global"));
        Assert.Throws<ArgumentException>(() => service.Validate(
            OrgA,
            "../outside",
            WorkflowScopes.Organization));

        var alphaDrafts = builder.ListDrafts(OrgA);
        Assert.Contains(alphaDrafts, item => item.DraftId == saved.DraftId);
        Assert.Empty(builder.ListDrafts(OrgB));
        Assert.Null(builder.GetDraft(OrgB, saved.DraftId));
        Assert.Throws<KeyNotFoundException>(
            () => builder.ValidateDraft(OrgB, saved.DraftId));
        Assert.Throws<KeyNotFoundException>(
            () => builder.ExportDraft(OrgB, saved.DraftId));
        Assert.Throws<KeyNotFoundException>(
            () => builder.PublishDraft(OrgB, saved.DraftId));
        Assert.False(builder.DeleteDraft(OrgB, saved.DraftId));
        Assert.Throws<KeyNotFoundException>(() => builder.CreateDraft(
            OrgB,
            new WorkflowBuilderCreateRequestDto(
                "copy",
                "org-alpha-workflow",
                "1.0.0")));
        Assert.Throws<KeyNotFoundException>(
            () => builder.ExportPublished(OrgB, "org-alpha-workflow", "1.0.0"));

        var copiedFromInstallation = builder.CreateDraft(
            OrgA,
            new WorkflowBuilderCreateRequestDto("copy", "example-story", "1.0.0"));
        Assert.Equal("example-story", copiedFromInstallation.Id);
        Assert.Contains(
            builder.ListDrafts(OrgA),
            item => item.DraftId == copiedFromInstallation.DraftId);

        var additionalVersion = builder.UpdateDraft(
            OrgA,
            saved.DraftId,
            ToContent(saved) with
            {
                Version = "1.1.0",
            });
        builder.PublishDraft(OrgA, additionalVersion.DraftId);
        var alphaVersions = builder.ListVersions(OrgA, "org-alpha-workflow");
        Assert.Equal(["1.1.0", "1.0.0"], alphaVersions.Select(item => item.Version));
        Assert.All(
            alphaVersions,
            item => Assert.Equal(WorkflowScopes.Organization, item.Scope));
        Assert.Empty(builder.ListVersions(OrgB, "org-alpha-workflow"));

        var duplicate = Assert.Throws<WorkflowBuilderConflictException>(
            () => builder.PublishDraft(OrgA, additionalVersion.DraftId));
        Assert.Contains("already published", duplicate.Message, StringComparison.Ordinal);

        var exported = builder.ExportPublished(OrgA, "org-alpha-workflow", "1.0.0");
        var imported = builder.ImportDraft(
            OrgB,
            new WorkflowBuilderImportRequestDto(exported.FileName, exported.ContentBase64));
        Assert.Contains(
            builder.ListDrafts(OrgB),
            item => item.DraftId == imported.DraftId);
        var betaDraft = builder.UpdateDraft(
            OrgB,
            imported.DraftId,
            ToContent(imported) with
            {
                Description = "Beta scope workflow",
            });
        builder.PublishDraft(OrgB, betaDraft.DraftId);
        Assert.Equal(
            "Alpha scope workflow",
            service.Find(OrgA, "org-alpha-workflow", "1.0.0").Package!.Description);
        Assert.Equal(
            "Beta scope workflow",
            service.Find(OrgB, "org-alpha-workflow", "1.0.0").Package!.Description);

        var reservedDraft = builder.CreateDraft(
            OrgA,
            new WorkflowBuilderCreateRequestDto("text-generation"));
        var reservedSaved = builder.UpdateDraft(
            OrgA,
            reservedDraft.DraftId,
            ToContent(reservedDraft) with
            {
                Id = "example-story",
                Version = "2.0.0",
            });
        var reserved = Assert.Throws<WorkflowBuilderConflictException>(
            () => builder.PublishDraft(OrgA, reservedSaved.DraftId));
        Assert.Contains(
            "reserved by an installation package",
            reserved.Message,
            StringComparison.Ordinal);
        Assert.Contains("Choose a new id", reserved.Message, StringComparison.Ordinal);

        CopyDirectory(
            Path.Combine(temp.Data, "workflows", OrgA, "org-alpha-workflow-v1.0.0"),
            Path.Combine(temp.Workflows, "org-alpha-workflow-v1.0.0"));
        var collided = service.List(OrgA);
        Assert.DoesNotContain(
            collided.Packages,
            package => package.Id == "org-alpha-workflow");
        Assert.Contains(
            collided.Packages,
            package => package.Id == "example-story");
        var collision = Assert.Single(
            collided.Diagnostics,
            diagnostic => diagnostic.Code == "package.scope-collision");
        Assert.Contains("'org-alpha-workflow'", collision.Message, StringComparison.Ordinal);
        Assert.Null(collision.Package);
        Assert.All(collided.Diagnostics, diagnostic =>
        {
            Assert.DoesNotContain(temp.Root, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(temp.Data, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Null(service.Find(OrgA, "org-alpha-workflow", "1.0.0").Package);
        Assert.Contains(
            service.Find(OrgA, "org-alpha-workflow", "1.0.0").Diagnostics,
            diagnostic => diagnostic.Code == "package.scope-collision");
        Assert.Empty(builder.ListVersions(OrgA, "org-alpha-workflow"));
        Assert.Throws<KeyNotFoundException>(
            () => builder.ExportPublished(OrgA, "org-alpha-workflow", "1.0.0"));
    }

    [Fact]
    public void Validation_diagnostics_do_not_expose_absolute_root_paths()
    {
        using var temp = new ScopedTemp();
        CopyExamplePackage(temp);
        var organizationRoot = Path.Combine(temp.Data, "workflows", OrgA);
        var package = Path.Combine(organizationRoot, "locked-package");
        Directory.CreateDirectory(package);
        var manifest = Path.Combine(package, "workflow.yaml");
        File.WriteAllText(
            manifest,
            "schema: storyforge.workflow/v1\nid: Broken Id\n");
        var service = new WorkflowApiService(temp.Workflows, temp.Data);
        using (var hold = new FileStream(
            manifest,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None))
        {
            var result = service.Validate(OrgA, "locked-package", "organization");
            Assert.False(result.Valid);
            Assert.NotEmpty(result.Diagnostics);
            Assert.All(result.Diagnostics, diagnostic =>
            {
                Assert.DoesNotContain(temp.Root, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(temp.Data, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
                Assert.True(diagnostic.File is null
                    || !diagnostic.File.Contains(temp.Data, StringComparison.OrdinalIgnoreCase));
            });
        }

        var nested = Path.Combine(package, "nested", "file.yaml");
        var sanitized = WorkflowCatalog.SanitizeDiagnostics(
            [new WorkflowDiagnostic("package.invalid", $"Cannot read '{nested}'.", nested)],
            package,
            organizationRoot);
        var diagnostic = Assert.Single(sanitized);
        Assert.DoesNotContain(temp.Data, diagnostic.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(temp.Data, diagnostic.File!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Host_scopes_catalog_builder_and_permissions_by_active_organization()
    {
        using var temp = new ScopedTemp();
        CopyExamplePackage(temp);
        await SetupOwnerAsync(temp);
        await using var server = await StartNetworkAsync(temp);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(
            owner,
            "owner",
            "correct horse battery");

        using var create = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/workflow-builder/drafts",
            new { template = "text-generation" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await create.Content.ReadFromJsonAsync<WorkflowBuilderDraftDto>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(created);
        var workflowId = $"host-scope-{temp.Id}";
        using (var update = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/workflow-builder/drafts/{created!.DraftId}",
            ToContent(created) with
            {
                Id = workflowId,
                Version = "1.0.0",
                Description = "Local scope workflow",
            },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var publish = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{created!.DraftId}/publish",
            null,
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        }

        Assert.True(File.Exists(Path.Combine(
            temp.Data,
            "workflows",
            OrganizationIds.LocalOrganization,
            $"{workflowId}-v1.0.0",
            "workflow.yaml")));
        Assert.True(File.Exists(Path.Combine(
            temp.Data,
            "workflow-builder",
            "organizations",
            OrganizationIds.LocalOrganization,
            "drafts",
            created!.DraftId + ".json")));

        using (var list = JsonDocument.Parse(await owner.GetStringAsync("/api/workflows")))
        {
            var packages = list.RootElement.GetProperty("packages")
                .EnumerateArray()
                .ToArray();
            Assert.Contains(
                packages,
                package => package.GetProperty("id").GetString() == "example-story"
                    && package.GetProperty("scope").GetString() == "installation");
            Assert.Contains(
                packages,
                package => package.GetProperty("id").GetString() == workflowId
                    && package.GetProperty("scope").GetString() == "organization");
            Assert.Equal(0, list.RootElement.GetProperty("diagnostics").GetArrayLength());
        }

        using (var detail = JsonDocument.Parse(
            await owner.GetStringAsync($"/api/workflows/{workflowId}/1.0.0")))
        {
            Assert.Equal(
                "organization",
                detail.RootElement.GetProperty("scope").GetString());
            Assert.Equal(
                "Local scope workflow",
                detail.RootElement.GetProperty("description").GetString());
        }

        using (var versions = JsonDocument.Parse(
            await owner.GetStringAsync($"/api/workflow-builder/versions/{workflowId}")))
        {
            var version = Assert.Single(versions.RootElement.EnumerateArray());
            Assert.Equal("1.0.0", version.GetProperty("version").GetString());
            Assert.Equal("organization", version.GetProperty("scope").GetString());
        }

        using (var validate = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/workflows/validate",
            new { path = $"{workflowId}-v1.0.0", scope = "organization" },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, validate.StatusCode);
            using var json = JsonDocument.Parse(await validate.Content.ReadAsStringAsync());
            Assert.True(json.RootElement.GetProperty("valid").GetBoolean());
        }

        using (var unknownScope = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/workflows/validate",
            new { path = $"{workflowId}-v1.0.0", scope = "global" },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknownScope.StatusCode);
        }

        string projectId;
        using (var createProject = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/projects",
            new { name = "Scoped workflow run project" },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createProject.StatusCode);
            using var json = JsonDocument.Parse(
                await createProject.Content.ReadAsStringAsync());
            projectId = json.RootElement.GetProperty("projectId").GetString()!;
        }

        using (var startRun = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/runs",
            new
            {
                projectId,
                workflowId,
                version = "1.0.0",
                inputs = new { brief = new { topic = "Scoped workflow" } },
            },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Accepted, startRun.StatusCode);
            using var json = JsonDocument.Parse(
                await startRun.Content.ReadAsStringAsync());
            Assert.False(string.IsNullOrWhiteSpace(
                json.RootElement.GetProperty("runId").GetString()));
        }

        using var createOrganization = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Second workflow tenant" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createOrganization.StatusCode);
        string secondOrganizationId;
        using (var organization = JsonDocument.Parse(
            await createOrganization.Content.ReadAsStringAsync()))
        {
            secondOrganizationId = organization.RootElement
                .GetProperty("organizationId")
                .GetString()!;
        }

        Assert.NotEqual(OrganizationIds.LocalOrganization, secondOrganizationId);
        using (var list = JsonDocument.Parse(await owner.GetStringAsync("/api/workflows")))
        {
            var packages = list.RootElement.GetProperty("packages")
                .EnumerateArray()
                .ToArray();
            var installation = Assert.Single(packages);
            Assert.Equal("example-story", installation.GetProperty("id").GetString());
            Assert.Equal("installation", installation.GetProperty("scope").GetString());
            Assert.Equal(0, list.RootElement.GetProperty("diagnostics").GetArrayLength());
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/workflows/{workflowId}/1.0.0")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/workflows/{workflowId}/1.0.0/export")).StatusCode);
        using (var versions = JsonDocument.Parse(
            await owner.GetStringAsync($"/api/workflow-builder/versions/{workflowId}")))
        {
            Assert.Equal(0, versions.RootElement.GetArrayLength());
        }

        using (var drafts = JsonDocument.Parse(
            await owner.GetStringAsync("/api/workflow-builder/drafts")))
        {
            Assert.Equal(0, drafts.RootElement.GetArrayLength());
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync(
                $"/api/workflow-builder/drafts/{created!.DraftId}")).StatusCode);
        using (var crossUpdate = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/workflow-builder/drafts/{created!.DraftId}",
            ToContent(created) with { Version = "1.2.0" },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossUpdate.StatusCode);
        }

        using (var crossValidate = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{created!.DraftId}/validate",
            null,
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossValidate.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync(
                $"/api/workflow-builder/drafts/{created!.DraftId}/export")).StatusCode);
        using (var crossPublish = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{created!.DraftId}/publish",
            null,
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossPublish.StatusCode);
        }

        using (var crossDelete = await SendAsync(
            owner,
            HttpMethod.Delete,
            $"/api/workflow-builder/drafts/{created!.DraftId}",
            null,
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossDelete.StatusCode);
        }

        using (var validateUnavailable = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/workflows/validate",
            new { path = $"{workflowId}-v1.0.0", scope = "organization" },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, validateUnavailable.StatusCode);
        }

        var secondWorkflowId = $"host-scope-second-{temp.Id}";
        var secondDraft = await CreateDraftAsync(owner, ownerCsrf, "text-generation");
        using (var update = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/workflow-builder/drafts/{secondDraft.DraftId}",
            ToContent(secondDraft) with
            {
                Id = secondWorkflowId,
                Version = "1.0.0",
                Description = "Second scope workflow",
            },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var publish = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{secondDraft.DraftId}/publish",
            null,
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        }

        using (var detail = JsonDocument.Parse(
            await owner.GetStringAsync($"/api/workflows/{secondWorkflowId}/1.0.0")))
        {
            Assert.Equal(
                "Second scope workflow",
                detail.RootElement.GetProperty("description").GetString());
        }

        var duplicateDraft = await CreateDraftAsync(owner, ownerCsrf, "text-generation");
        using (var update = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/workflow-builder/drafts/{duplicateDraft.DraftId}",
            ToContent(duplicateDraft) with
            {
                Id = secondWorkflowId,
                Version = "1.0.0",
            },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var duplicate = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{duplicateDraft.DraftId}/publish",
            null,
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
            using var json = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync());
            Assert.Contains(
                "already published",
                json.RootElement.GetProperty("error").GetString(),
                StringComparison.Ordinal);
        }

        var reservedDraft = await CreateDraftAsync(owner, ownerCsrf, "text-generation");
        using (var update = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/workflow-builder/drafts/{reservedDraft.DraftId}",
            ToContent(reservedDraft) with
            {
                Id = "example-story",
                Version = "2.0.0",
            },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var reserved = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{reservedDraft.DraftId}/publish",
            null,
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, reserved.StatusCode);
            using var json = JsonDocument.Parse(await reserved.Content.ReadAsStringAsync());
            Assert.Contains(
                "Choose a new id",
                json.RootElement.GetProperty("error").GetString(),
                StringComparison.Ordinal);
        }

        using (var switchBack = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = OrganizationIds.LocalOrganization },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchBack.StatusCode);
        }

        using (var list = JsonDocument.Parse(await owner.GetStringAsync("/api/workflows")))
        {
            var packages = list.RootElement.GetProperty("packages")
                .EnumerateArray()
                .ToArray();
            Assert.DoesNotContain(
                packages,
                package => package.GetProperty("id").GetString() == secondWorkflowId);
            var local = Assert.Single(
                packages,
                package => package.GetProperty("id").GetString() == workflowId);
            Assert.Equal("organization", local.GetProperty("scope").GetString());
        }

        using (var detail = JsonDocument.Parse(
            await owner.GetStringAsync($"/api/workflows/{workflowId}/1.0.0")))
        {
            Assert.Equal(
                "Local scope workflow",
                detail.RootElement.GetProperty("description").GetString());
        }

        using (var createUser = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/users",
            new
            {
                displayName = "Workflow contributor",
                loginName = "workflow-contributor",
                password = "contributor-pass-12345",
                roles = new[] { "contributor" },
            },
            ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createUser.StatusCode);
        }

        using var contributor = Client(server);
        var (_, contributorCsrf) = await LoginAsync(
            contributor,
            "workflow-contributor",
            "contributor-pass-12345");
        Assert.Equal(
            HttpStatusCode.OK,
            (await contributor.GetAsync("/api/workflows")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await contributor.GetAsync(
                $"/api/workflows/{workflowId}/1.0.0")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await contributor.GetAsync("/api/workflow-builder/drafts")).StatusCode);
        using (var forbiddenCreate = await SendAsync(
            contributor,
            HttpMethod.Post,
            "/api/workflow-builder/drafts",
            new { template = "blank" },
            contributorCsrf))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenCreate.StatusCode);
        }

        using (var forbiddenPublish = await SendAsync(
            contributor,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{created!.DraftId}/publish",
            null,
            contributorCsrf))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenPublish.StatusCode);
        }

        using (var forbiddenDelete = await SendAsync(
            contributor,
            HttpMethod.Delete,
            $"/api/workflow-builder/drafts/{created!.DraftId}",
            null,
            contributorCsrf))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenDelete.StatusCode);
        }

        CopyDirectory(
            Path.Combine(
                temp.Data,
                "workflows",
                OrganizationIds.LocalOrganization,
                $"{workflowId}-v1.0.0"),
            Path.Combine(temp.Workflows, "local-scope-collision"));
        using (var list = JsonDocument.Parse(await owner.GetStringAsync("/api/workflows")))
        {
            var packages = list.RootElement.GetProperty("packages")
                .EnumerateArray()
                .ToArray();
            Assert.DoesNotContain(
                packages,
                package => package.GetProperty("id").GetString() == workflowId);
            Assert.Contains(
                list.RootElement.GetProperty("diagnostics").EnumerateArray(),
                diagnostic => diagnostic.GetProperty("code").GetString()
                    == "package.scope-collision");
        }

        using (var detail = await owner.GetAsync($"/api/workflows/{workflowId}/1.0.0"))
        {
            Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
            using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
            Assert.Contains(
                json.RootElement.GetProperty("diagnostics").EnumerateArray(),
                diagnostic => diagnostic.GetProperty("code").GetString()
                    == "package.scope-collision");
        }
    }

    [Fact]
    public async Task Host_two_organizations_isolate_list_detail_and_run_start_but_share_installation()
    {
        using var temp = new ScopedTemp();
        CopyExamplePackage(temp);
        await SetupOwnerAsync(temp);
        await using var server = await StartNetworkAsync(temp);

        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(
            owner,
            "owner",
            "correct horse battery");

        var alphaWorkflowId = $"host-alpha-{temp.Id}";
        var alphaDraft = await CreateDraftAsync(owner, csrf, "text-generation");
        using (var update = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/workflow-builder/drafts/{alphaDraft.DraftId}",
            ToContent(alphaDraft) with
            {
                Id = alphaWorkflowId,
                Version = "1.0.0",
                Description = "Alpha tenant workflow",
            },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var publish = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/workflow-builder/drafts/{alphaDraft.DraftId}/publish",
            null,
            csrf))
        {
            Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        }

        using (var list = JsonDocument.Parse(await owner.GetStringAsync("/api/workflows")))
        {
            var packages = list.RootElement.GetProperty("packages")
                .EnumerateArray()
                .ToArray();
            Assert.Contains(
                packages,
                package => package.GetProperty("id").GetString() == "example-story"
                    && package.GetProperty("scope").GetString() == "installation");
            Assert.Contains(
                packages,
                package => package.GetProperty("id").GetString() == alphaWorkflowId
                    && package.GetProperty("scope").GetString() == "organization");
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync("/api/workflows/example-story/1.0.0")).StatusCode);
        using (var detail = await owner.GetAsync($"/api/workflows/{alphaWorkflowId}/1.0.0"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
            Assert.Equal(
                "Alpha tenant workflow",
                json.RootElement.GetProperty("description").GetString());
        }

        string alphaProjectId;
        using (var createProject = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/projects",
            new { name = "Alpha tenant project" },
            csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createProject.StatusCode);
            using var json = JsonDocument.Parse(
                await createProject.Content.ReadAsStringAsync());
            alphaProjectId = json.RootElement.GetProperty("projectId").GetString()!;
        }

        using (var startRun = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/runs",
            new
            {
                projectId = alphaProjectId,
                workflowId = alphaWorkflowId,
                version = "1.0.0",
                inputs = new { brief = new { topic = "Alpha tenant run" } },
            },
            csrf))
        {
            Assert.Equal(HttpStatusCode.Accepted, startRun.StatusCode);
        }

        using var createOrganization = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Beta workflow tenant" },
            csrf);
        Assert.Equal(HttpStatusCode.Created, createOrganization.StatusCode);
        string betaOrganizationId;
        using (var organization = JsonDocument.Parse(
            await createOrganization.Content.ReadAsStringAsync()))
        {
            betaOrganizationId = organization.RootElement
                .GetProperty("organizationId")
                .GetString()!;
        }

        Assert.NotEqual(OrganizationIds.LocalOrganization, betaOrganizationId);
        using (var switchBeta = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = betaOrganizationId },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchBeta.StatusCode);
        }

        using (var list = JsonDocument.Parse(await owner.GetStringAsync("/api/workflows")))
        {
            var packages = list.RootElement.GetProperty("packages")
                .EnumerateArray()
                .ToArray();
            var installation = Assert.Single(packages);
            Assert.Equal("example-story", installation.GetProperty("id").GetString());
            Assert.Equal("installation", installation.GetProperty("scope").GetString());
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync("/api/workflows/example-story/1.0.0")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/workflows/{alphaWorkflowId}/1.0.0")).StatusCode);

        string betaProjectId;
        using (var createProject = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/projects",
            new { name = "Beta tenant project" },
            csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createProject.StatusCode);
            using var json = JsonDocument.Parse(
                await createProject.Content.ReadAsStringAsync());
            betaProjectId = json.RootElement.GetProperty("projectId").GetString()!;
        }

        using (var startRun = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/runs",
            new
            {
                projectId = betaProjectId,
                workflowId = alphaWorkflowId,
                version = "1.0.0",
                inputs = new { brief = new { topic = "Cross-tenant run" } },
            },
            csrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, startRun.StatusCode);
        }

        using (var switchAlpha = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = OrganizationIds.LocalOrganization },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchAlpha.StatusCode);
        }

        using (var detail = await owner.GetAsync($"/api/workflows/{alphaWorkflowId}/1.0.0"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        }
    }

    [Fact]
    public async Task Host_backup_restore_keeps_org_workflow_ownership_and_run_data()
    {
        using var source = new ScopedTemp();
        CopyExamplePackage(source);
        await SetupOwnerAsync(source);
        var localWorkflowId = $"backup-local-{source.Id}";
        var secondWorkflowId = $"backup-second-{source.Id}";
        string localDraftId;
        string secondDraftId;
        string secondOrganizationId;
        string runId;
        string backupId;
        await using (var server = await StartNetworkAsync(source))
        {
            using var owner = Client(server);
            var (_, csrf) = await LoginAsync(
                owner,
                "owner",
                "correct horse battery");
            var draft = await CreateDraftAsync(owner, csrf, "text-generation");
            localDraftId = draft.DraftId;
            using (var update = await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/workflow-builder/drafts/{draft.DraftId}",
                ToContent(draft) with
                {
                    Id = localWorkflowId,
                    Version = "1.0.0",
                    Description = "Local backup workflow",
                },
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            }

            using (var publish = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/workflow-builder/drafts/{draft.DraftId}/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
            }

            string projectId;
            using (var createProject = await SendAsync(
                owner,
                HttpMethod.Post,
                "/api/projects",
                new { name = "Backup ownership project" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, createProject.StatusCode);
                using var json = JsonDocument.Parse(
                    await createProject.Content.ReadAsStringAsync());
                projectId = json.RootElement.GetProperty("projectId").GetString()!;
            }

            using (var startRun = await SendAsync(
                owner,
                HttpMethod.Post,
                "/api/runs",
                new
                {
                    projectId,
                    workflowId = localWorkflowId,
                    version = "1.0.0",
                    inputs = new { brief = new { topic = "Backup ownership" } },
                },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Accepted, startRun.StatusCode);
                using var json = JsonDocument.Parse(
                    await startRun.Content.ReadAsStringAsync());
                runId = json.RootElement.GetProperty("runId").GetString()!;
            }

            using (var createOrganization = await SendAsync(
                owner,
                HttpMethod.Post,
                "/api/organizations",
                new { name = "Second backup tenant" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, createOrganization.StatusCode);
                using var json = JsonDocument.Parse(
                    await createOrganization.Content.ReadAsStringAsync());
                secondOrganizationId = json.RootElement
                    .GetProperty("organizationId")
                    .GetString()!;
            }

            var secondDraft = await CreateDraftAsync(owner, csrf, "text-generation");
            secondDraftId = secondDraft.DraftId;
            using (var update = await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/workflow-builder/drafts/{secondDraft.DraftId}",
                ToContent(secondDraft) with
                {
                    Id = secondWorkflowId,
                    Version = "1.0.0",
                    Description = "Second tenant backup workflow",
                },
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            }

            using (var publish = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/workflow-builder/drafts/{secondDraft.DraftId}/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
            }

            using var backup = await SendAsync(
                owner,
                HttpMethod.Post,
                "/api/settings/backups",
                null,
                csrf);
            Assert.Equal(HttpStatusCode.Created, backup.StatusCode);
            using var backupJson = JsonDocument.Parse(
                await backup.Content.ReadAsStringAsync());
            backupId = backupJson.RootElement.GetProperty("backupId").GetString()!;
        }

        using var restored = new ScopedTemp();
        CopyExamplePackage(restored);
        ZipFile.ExtractToDirectory(
            Path.Combine(source.Data, "backups", backupId + ".zip"),
            restored.Data);
        File.Delete(Path.Combine(restored.Data, "manifest.json"));

        await using var restoredServer = await StartNetworkAsync(restored);
        using var restoredOwner = Client(restoredServer);
        var (_, restoredCsrf) = await LoginAsync(
            restoredOwner,
            "owner",
            "correct horse battery");
        using (var switchLocal = await SendAsync(
            restoredOwner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = OrganizationIds.LocalOrganization },
            restoredCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchLocal.StatusCode);
        }

        using (var list = JsonDocument.Parse(
            await restoredOwner.GetStringAsync("/api/workflows")))
        {
            var packages = list.RootElement.GetProperty("packages")
                .EnumerateArray()
                .ToArray();
            Assert.Contains(
                packages,
                package => package.GetProperty("id").GetString() == localWorkflowId
                    && package.GetProperty("scope").GetString() == "organization");
            Assert.DoesNotContain(
                packages,
                package => package.GetProperty("id").GetString() == secondWorkflowId);
        }

        using (var drafts = JsonDocument.Parse(
            await restoredOwner.GetStringAsync("/api/workflow-builder/drafts")))
        {
            var draftsArray = drafts.RootElement.EnumerateArray().ToArray();
            Assert.Contains(
                draftsArray,
                draft => draft.GetProperty("draftId").GetString() == localDraftId);
            Assert.DoesNotContain(
                draftsArray,
                draft => draft.GetProperty("draftId").GetString() == secondDraftId);
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await restoredOwner.GetAsync(
                    $"/api/workflow-builder/drafts/{secondDraftId}")).StatusCode);
        }

        using (var run = await restoredOwner.GetAsync($"/api/runs/{runId}"))
        {
            Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        }

        using (var switchSecond = await SendAsync(
            restoredOwner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = secondOrganizationId },
            restoredCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchSecond.StatusCode);
        }

        using (var list = JsonDocument.Parse(
            await restoredOwner.GetStringAsync("/api/workflows")))
        {
            var packages = list.RootElement.GetProperty("packages")
                .EnumerateArray()
                .ToArray();
            Assert.Contains(
                packages,
                package => package.GetProperty("id").GetString() == secondWorkflowId
                    && package.GetProperty("scope").GetString() == "organization");
            Assert.DoesNotContain(
                packages,
                package => package.GetProperty("id").GetString() == localWorkflowId);
        }

        using (var drafts = JsonDocument.Parse(
            await restoredOwner.GetStringAsync("/api/workflow-builder/drafts")))
        {
            var draftsArray = drafts.RootElement.EnumerateArray().ToArray();
            Assert.Contains(
                draftsArray,
                draft => draft.GetProperty("draftId").GetString() == secondDraftId);
            Assert.DoesNotContain(
                draftsArray,
                draft => draft.GetProperty("draftId").GetString() == localDraftId);
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await restoredOwner.GetAsync($"/api/runs/{runId}")).StatusCode);
        }
    }

    private static async Task<WorkflowBuilderDraftDto> CreateDraftAsync(
        HttpClient client,
        string csrf,
        string template)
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
        return draft!;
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

    private sealed class ScopedTemp : IDisposable
    {
        public ScopedTemp()
        {
            Id = Guid.NewGuid().ToString("N")[..8];
            Root = Path.Combine(
                Path.GetTempPath(),
                $"storyforge-workflow-scope-{Guid.NewGuid():N}");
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
