using System.Text;
using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Web.Reporting;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Core.Workflows;
using StoryForge.Reporting;

using static StoryForge.Tests.ReportingProviderTestSupport;

namespace StoryForge.Tests;

/// <summary>R5 project providers, sensitivity projection and caller authority.</summary>
public sealed class ReportingProjectDataProviderTests
{
    [Fact]
    public void Project_metadata_and_artifact_providers_enforce_safe_fields_and_scope()
    {
        using var fixture = new ReportingProviderFixture();
        var project = fixture.Projects.CreateInOrganization(
            "PROJECT_METADATA_NAME",
            "Safe description",
            """{"apiKey":"SETTINGS_SECRET_MARKER"}""",
            UserIds.LocalOwner,
            "org_a");
        var other = fixture.Projects.CreateInOrganization(
            "Other project",
            null,
            null,
            UserIds.LocalOwner,
            "org_a");
        var foreign = fixture.Projects.CreateInOrganization(
            "Foreign project",
            null,
            null,
            UserIds.LocalOwner,
            "org_b");
        var contentText = """{"title":"ARTIFACT_CONTENT_MARKER"}""";
        RevisionFixture.Seed(fixture.Runs, project.ProjectId, "run_a", "outline", contentText);
        var artifact = Assert.Single(fixture.Runs.ListProjectArtifacts(project.ProjectId));
        var request = new ReportProviderRequest("org_a", project.ProjectId, Now, "UTC");

        var metadata = fixture.Providers.Resolve("project.metadata", request);
        Assert.Equal(
            ["project_id", "name", "description", "status", "created_at", "updated_at"],
            metadata.Columns.Select(column => column.Name).ToArray());
        Assert.Equal("PROJECT_METADATA_NAME", Text(metadata.Rows[0], metadata, "name"));
        Assert.DoesNotContain(
            "SETTINGS_SECRET_MARKER",
            JsonSerializer.Serialize(metadata),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            project.RootDirectory,
            JsonSerializer.Serialize(metadata),
            StringComparison.Ordinal);

        var artifactRequest = request with
        {
            Parameters = new Dictionary<string, string?>
            {
                ["artifactId"] = artifact.ArtifactId,
                ["version"] = artifact.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
        };
        var defaultArtifact = fixture.Providers.Resolve("project.artifact", artifactRequest);
        Assert.DoesNotContain(defaultArtifact.Columns, column => column.Name == "content");
        Assert.Equal(
            artifact.ArtifactId,
            Text(defaultArtifact.Rows[0], defaultArtifact, "artifact_id"));
        Assert.DoesNotContain(
            "ARTIFACT_CONTENT_MARKER",
            JsonSerializer.Serialize(defaultArtifact),
            StringComparison.Ordinal);

        var granted = fixture.Providers.Resolve(
            "project.artifact",
            artifactRequest with
            {
                GrantedConfidentialFields = new HashSet<string>(
                    ["content"],
                    StringComparer.Ordinal),
            });
        Assert.Contains(granted.Columns, column => column.Name == "content");
        Assert.Equal(contentText, Text(granted.Rows[0], granted, "content"));
        Assert.DoesNotContain(
            "ArtifactsDirectory",
            JsonSerializer.Serialize(granted),
            StringComparison.OrdinalIgnoreCase);

        Assert.Equal(
            ReportingErrorCodes.BindingNotFound,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "project.metadata",
                    request with { OrganizationId = "org_b" })).Code);
        Assert.Equal(
            ReportingErrorCodes.BindingNotFound,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "project.metadata",
                    request with { ProjectId = foreign.ProjectId })).Code);
        Assert.Equal(
            ReportingErrorCodes.BindingNotFound,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "project.artifact",
                    request with
                    {
                        ProjectId = other.ProjectId,
                        Parameters = artifactRequest.Parameters,
                    })).Code);
        Assert.Equal(
            ReportingErrorCodes.BindingNotFound,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "project.artifact",
                    artifactRequest with
                    {
                        Parameters = new Dictionary<string, string?>
                        {
                            ["artifactId"] = "missing-artifact",
                            ["version"] = "1",
                        },
                    })).Code);
        Assert.Equal(
            ReportingErrorCodes.ValidationFailed,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "project.artifact",
                    request with
                    {
                        Parameters = new Dictionary<string, string?> { ["artifactId"] = "x" },
                    })).Code);
    }

    [Fact]
    public void Project_deliverable_resolves_declared_output_and_validated_artifact()
    {
        using var fixture = new ReportingProviderFixture();
        var project = fixture.Projects.CreateInOrganization(
            "Deliverable project",
            null,
            null,
            UserIds.LocalOwner,
            "org_a");
        var other = fixture.Projects.CreateInOrganization(
            "Other deliverable project",
            null,
            null,
            UserIds.LocalOwner,
            "org_a");
        var packagePath = Path.Combine(TestWorkflowPackages.AllDirectory, "statement-of-work");
        var loaded = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform).Load(packagePath);
        Assert.True(loaded.IsValid);
        var package = loaded.Package!;
        var content = """{"text":"DELIVERABLE_CONTENT_MARKER"}""";
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();
        var directory = ProjectStorage.ArtifactsDirectory(
            fixture.Runs.DatabasePath,
            project.ProjectId);
        Directory.CreateDirectory(directory);
        var fileName = hash + ".json";
        File.WriteAllBytes(Path.Combine(directory, fileName), bytes);
        fixture.Runs.CreateRun(
            "run_deliverable",
            package,
            "{}",
            null,
            null,
            project.ProjectId,
            new string('a', 64),
            packagePath);
        fixture.Runs.Transition(
            "run_deliverable",
            WorkflowRunStatuses.Succeeded,
            null,
            "run.succeeded");
        var createdAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        fixture.Runs.AddArtifact(new WorkflowArtifactRecord(
            "run_deliverable",
            "draft",
            1,
            hash,
            "application/json",
            ProjectStorage.ArtifactRelativePath(project.ProjectId, fileName),
            bytes.LongLength,
            "step:draft#1",
            createdAt));
        var request = new ReportProviderRequest(
            "org_a",
            project.ProjectId,
            DateTimeOffset.UtcNow.AddMinutes(5),
            "UTC",
            new Dictionary<string, string?>
            {
                ["workflowId"] = package.Id,
                ["workflowVersion"] = package.Version,
                ["outputName"] = "draft",
            });

        var dataset = fixture.Providers.Resolve("project.deliverable", request);
        Assert.DoesNotContain(dataset.Columns, column => column.Name == "content");
        var row = Assert.Single(dataset.Rows);
        Assert.Equal(package.Id, Text(row, dataset, "workflow_id"));
        Assert.Equal("draft", Text(row, dataset, "output_name"));
        Assert.Equal("statement-of-work:draft", Text(row, dataset, "artifact_id"));
        Assert.Equal(1, Number(row, dataset, "artifact_version"));
        Assert.Equal("run_deliverable", Text(row, dataset, "run_id"));
        Assert.Equal("draft", Text(row, dataset, "step_id"));
        Assert.DoesNotContain(
            "DELIVERABLE_CONTENT_MARKER",
            JsonSerializer.Serialize(dataset),
            StringComparison.Ordinal);

        var granted = fixture.Providers.Resolve(
            "project.deliverable",
            request with
            {
                GrantedConfidentialFields = new HashSet<string>(
                    ["content"],
                    StringComparer.Ordinal),
            });
        Assert.Equal(content, Text(granted.Rows[0], granted, "content"));
        Assert.Equal(
            dataset.Rows.Count,
            fixture.Providers.Resolve(
                "project.deliverable",
                request with
                {
                    Parameters = new Dictionary<string, string?>
                    {
                        ["workflowId"] = package.Id,
                        ["workflowVersion"] = package.Version,
                        ["outputName"] = "draft",
                        ["runId"] = "run_deliverable",
                    },
                }).Rows.Count);

        Assert.Equal(
            ReportingErrorCodes.BindingNotFound,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "project.deliverable",
                    request with { ProjectId = other.ProjectId })).Code);
        Assert.Equal(
            ReportingErrorCodes.BindingNotFound,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "project.deliverable",
                    request with
                    {
                        Parameters = new Dictionary<string, string?>
                        {
                            ["workflowId"] = package.Id,
                            ["workflowVersion"] = package.Version,
                            ["outputName"] = "missing-output",
                        },
                    })).Code);
        Assert.Equal(
            ReportingErrorCodes.BindingNotFound,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "project.deliverable",
                    request with
                    {
                        Parameters = new Dictionary<string, string?>
                        {
                            ["workflowId"] = package.Id,
                            ["workflowVersion"] = package.Version,
                            ["outputName"] = "draft",
                            ["runId"] = "run_missing",
                        },
                    })).Code);
    }

    [Fact]
    public void Project_deliverable_matches_declared_output_family_revisions_and_pages()
    {
        using var fixture = new ReportingProviderFixture();
        var project = fixture.Projects.CreateInOrganization(
            "Deliverable semantics project",
            null,
            null,
            UserIds.LocalOwner,
            "org_a");
        var directory = ProjectStorage.ArtifactsDirectory(
            fixture.Runs.DatabasePath,
            project.ProjectId);
        Directory.CreateDirectory(directory);

        var binaryPath = Path.Combine(
            TestWorkflowPackages.AllDirectory,
            "freelancer-onboarding-kit");
        var binaryLoaded = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform)
            .Load(binaryPath);
        Assert.True(binaryLoaded.IsValid);
        var binaryPackage = binaryLoaded.Package!;
        var binaryBytes = Encoding.UTF8.GetBytes("BINARY_DELIVERABLE");
        var binaryHash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(binaryBytes))
            .ToLowerInvariant();
        File.WriteAllBytes(Path.Combine(directory, binaryHash + ".zip"), binaryBytes);
        fixture.Runs.CreateRun(
            "run_binary",
            binaryPackage,
            "{}",
            null,
            null,
            project.ProjectId,
            new string('b', 64),
            binaryPath);
        fixture.Runs.Transition("run_binary", WorkflowRunStatuses.Succeeded, null, "run.succeeded");
        fixture.Runs.AddArtifact(new WorkflowArtifactRecord(
            "run_binary",
            "bundle",
            1,
            binaryHash,
            "application/zip",
            ProjectStorage.ArtifactRelativePath(project.ProjectId, binaryHash + ".zip"),
            binaryBytes.LongLength,
            "step:bundle#1",
            Now.AddMinutes(-3),
            Slot: "bundle"));
        fixture.Runs.AddArtifact(new WorkflowArtifactRecord(
            "run_binary",
            "bundle",
            1,
            binaryHash,
            "application/json",
            ProjectStorage.ArtifactRelativePath(project.ProjectId, binaryHash + ".zip"),
            binaryBytes.LongLength,
            "step:bundle#1",
            Now.AddMinutes(-2),
            Slot: "manifest"));
        fixture.Runs.AddArtifact(new WorkflowArtifactRecord(
            "run_binary",
            "bundle",
            2,
            binaryHash,
            "application/json",
            ProjectStorage.ArtifactRelativePath(project.ProjectId, binaryHash + ".zip"),
            binaryBytes.LongLength,
            "step:bundle#2",
            Now.AddMinutes(-1),
            Slot: "manifest"));

        var binaryRequest = new ReportProviderRequest(
            "org_a",
            project.ProjectId,
            DateTimeOffset.UtcNow.AddMinutes(5),
            "UTC",
            new Dictionary<string, string?>
            {
                ["workflowId"] = binaryPackage.Id,
                ["workflowVersion"] = binaryPackage.Version,
                ["outputName"] = "kit",
            });
        var binaryDataset = fixture.Providers.Resolve("project.deliverable", binaryRequest);
        var binaryRow = Assert.Single(binaryDataset.Rows);
        Assert.Equal(
            $"{binaryPackage.Id}:bundle:bundle",
            Text(binaryRow, binaryDataset, "artifact_id"));
        Assert.Equal(1, Number(binaryRow, binaryDataset, "artifact_version"));

        var jsonPath = Path.Combine(
            TestWorkflowPackages.AllDirectory,
            "statement-of-work");
        var jsonLoaded = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform)
            .Load(jsonPath);
        Assert.True(jsonLoaded.IsValid);
        var jsonPackage = jsonLoaded.Package!;
        var jsonBytes = Encoding.UTF8.GetBytes("""{"text":"SOURCE"}""");
        var jsonHash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(jsonBytes))
            .ToLowerInvariant();
        File.WriteAllBytes(Path.Combine(directory, jsonHash + ".json"), jsonBytes);
        fixture.Runs.CreateRun(
            "run_json",
            jsonPackage,
            "{}",
            null,
            null,
            project.ProjectId,
            new string('c', 64),
            jsonPath);
        fixture.Runs.Transition("run_json", WorkflowRunStatuses.Succeeded, null, "run.succeeded");
        fixture.Runs.AddArtifact(new WorkflowArtifactRecord(
            "run_json",
            "draft",
            1,
            jsonHash,
            "application/json",
            ProjectStorage.ArtifactRelativePath(project.ProjectId, jsonHash + ".json"),
            jsonBytes.LongLength,
            "step:draft#1",
            Now.AddMinutes(-2)));
        var revisionContent = """{"text":"REVISION"}""";
        var revisionBytes = Encoding.UTF8.GetBytes(revisionContent);
        var revisionHash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(revisionBytes))
            .ToLowerInvariant();
        File.WriteAllBytes(Path.Combine(directory, revisionHash + ".json"), revisionBytes);
        fixture.Runs.AddArtifactRevision(
            "rev_deliverable",
            project.ProjectId,
            $"{jsonPackage.Id}:draft",
            1,
            "Tighten the wording",
            "user_owner",
            "application/json",
            ProjectStorage.ArtifactRelativePath(
                project.ProjectId,
                revisionHash + ".json"),
            revisionBytes.LongLength,
            revisionHash);
        var jsonRequest = new ReportProviderRequest(
            "org_a",
            project.ProjectId,
            DateTimeOffset.UtcNow.AddMinutes(5),
            "UTC",
            new Dictionary<string, string?>
            {
                ["workflowId"] = jsonPackage.Id,
                ["workflowVersion"] = jsonPackage.Version,
                ["outputName"] = "draft",
            });
        var revised = fixture.Providers.Resolve("project.deliverable", jsonRequest);
        var revisedRow = Assert.Single(revised.Rows);
        Assert.Equal(2, Number(revisedRow, revised, "artifact_version"));
        var revisedContent = fixture.Providers.Resolve(
            "project.deliverable",
            jsonRequest with
            {
                GrantedConfidentialFields = new HashSet<string>(
                    ["content"],
                    StringComparer.Ordinal),
            });
        Assert.Equal(revisionContent, Text(revisedContent.Rows[0], revisedContent, "content"));

        var pagingProject = fixture.Projects.CreateInOrganization(
            "Deliverable paging project",
            null,
            null,
            UserIds.LocalOwner,
            "org_a");
        var pagingDirectory = ProjectStorage.ArtifactsDirectory(
            fixture.Runs.DatabasePath,
            pagingProject.ProjectId);
        Directory.CreateDirectory(pagingDirectory);
        File.WriteAllBytes(Path.Combine(pagingDirectory, jsonHash + ".json"), jsonBytes);
        fixture.Runs.CreateRun(
            "run_paged",
            jsonPackage,
            "{}",
            null,
            null,
            pagingProject.ProjectId,
            new string('d', 64),
            jsonPath);
        fixture.Runs.Transition("run_paged", WorkflowRunStatuses.Succeeded, null, "run.succeeded");
        for (var attempt = 1; attempt <= 501; attempt++)
        {
            fixture.Runs.AddArtifact(new WorkflowArtifactRecord(
                "run_paged",
                "draft",
                attempt,
                jsonHash,
                "application/json",
                ProjectStorage.ArtifactRelativePath(
                    pagingProject.ProjectId,
                    jsonHash + ".json"),
                jsonBytes.LongLength,
                $"step:draft#{attempt}",
                Now.AddMinutes(-1)));
        }

        var paged = fixture.Providers.Resolve(
            "project.deliverable",
            jsonRequest with { ProjectId = pagingProject.ProjectId });
        Assert.Equal(501, Number(paged.Rows[0], paged, "artifact_version"));
    }

    [Fact]
    public void Registry_rejects_provider_output_outside_request_bounds_and_metadata()
    {
        var descriptor = new ReportDatasetDescriptor(
            "synthetic.bounds",
            "Synthetic bounds",
            "Test provider for output metadata enforcement.",
            [new ReportFieldDescriptor(
                "value",
                "Value",
                ReportValueTypes.Text,
                ReportSensitivities.Internal,
                true)],
            10,
            10);
        ReportDataset Project(ReportProviderRequest request, int rows = 1) =>
            ReportDatasetProjector.Project(
                descriptor,
                Enumerable.Range(0, rows)
                    .Select(index => new Dictionary<string, object?>
                    {
                        ["value"] = $"VALUE_{index}",
                    })
                    .ToArray(),
                rows,
                false,
                request,
                [new ReportSourceReference(
                    "probe",
                    "org_a",
                    "1",
                    descriptor.Id,
                    request.AsOf,
                    rows)]);
        var request = new ReportProviderRequest(
            "org_a",
            null,
            Now,
            "UTC",
            RowLimit: 1);
        Assert.Equal(
            ReportingErrorCodes.RequestFailed,
            Assert.Throws<ReportingValidationException>(() =>
                new ReportDataProviderRegistry(
                    [new DelegateProvider(descriptor, current => Project(current, rows: 2))])
                    .Resolve(descriptor.Id, request)).Code);
        Assert.Equal(
            ReportingErrorCodes.RequestFailed,
            Assert.Throws<ReportingValidationException>(() =>
                new ReportDataProviderRegistry(
                    [new DelegateProvider(descriptor, current => Project(current) with
                    {
                        AsOf = current.AsOf.AddMinutes(1),
                    })])
                    .Resolve(descriptor.Id, request with { RowLimit = 10 })).Code);
        Assert.Equal(
            ReportingErrorCodes.RequestFailed,
            Assert.Throws<ReportingValidationException>(() =>
                new ReportDataProviderRegistry(
                    [new DelegateProvider(descriptor, current => Project(current) with
                    {
                        TimeZone = "America/New_York",
                    })])
                    .Resolve(descriptor.Id, request with { RowLimit = 10 })).Code);
        Assert.Equal(
            ReportingErrorCodes.RequestFailed,
            Assert.Throws<ReportingValidationException>(() =>
                new ReportDataProviderRegistry(
                    [new DelegateProvider(descriptor, current => Project(current) with
                    {
                        ProviderId = "synthetic.other",
                    })])
                    .Resolve(descriptor.Id, request with { RowLimit = 10 })).Code);
        Assert.Equal(
            ReportingErrorCodes.RequestFailed,
            Assert.Throws<ReportingValidationException>(() =>
                new ReportDataProviderRegistry(
                    [new DelegateProvider(descriptor, current => Project(current) with
                    {
                        SourceReferences =
                        [
                            new ReportSourceReference(
                                "probe",
                                "org_a",
                                "1",
                                "synthetic.other",
                                current.AsOf,
                                1),
                        ],
                    })])
                    .Resolve(descriptor.Id, request with { RowLimit = 10 })).Code);
    }

    [Fact]
    public void Registry_projects_confidential_and_restricted_fields_without_grant()
    {
        var descriptor = new ReportDatasetDescriptor(
            "synthetic.probe",
            "Synthetic probe",
            "Test provider for field sensitivity projection.",
            [
                new ReportFieldDescriptor("public_field", "Public", ReportValueTypes.Text, ReportSensitivities.Public, true),
                new ReportFieldDescriptor("internal_field", "Internal", ReportValueTypes.Text, ReportSensitivities.Internal, true),
                new ReportFieldDescriptor("confidential_field", "Confidential", ReportValueTypes.Text, ReportSensitivities.Confidential, true),
                new ReportFieldDescriptor("restricted_field", "Restricted", ReportValueTypes.Text, ReportSensitivities.Restricted, false),
                new ReportFieldDescriptor("hidden_field", "Hidden", ReportValueTypes.Text, ReportSensitivities.Internal, false),
            ],
            10,
            10);
        var provider = new SyntheticProvider(descriptor);
        var registry = new ReportDataProviderRegistry([provider]);
        var request = new ReportProviderRequest("org_a", null, Now, "UTC");
        var dataset = registry.Resolve("synthetic.probe", request);
        Assert.Equal(
            ["public_field", "internal_field"],
            dataset.Columns.Select(column => column.Name).ToArray());
        var serialized = JsonSerializer.Serialize(dataset);
        Assert.DoesNotContain("CONFIDENTIAL_SECRET", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("RESTRICTED_SECRET", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("HIDDEN_SECRET", serialized, StringComparison.Ordinal);

        var granted = registry.Resolve(
            "synthetic.probe",
            request with
            {
                GrantedConfidentialFields = new HashSet<string>(
                    ["confidential_field"],
                    StringComparer.Ordinal),
            });
        Assert.Equal(
            ["public_field", "internal_field", "confidential_field"],
            granted.Columns.Select(column => column.Name).ToArray());
        Assert.Equal("CONFIDENTIAL_SECRET", Text(granted.Rows[0], granted, "confidential_field"));
        Assert.DoesNotContain("RESTRICTED_SECRET", JsonSerializer.Serialize(granted), StringComparison.Ordinal);

        var unsafeProvider = new UnsafeProvider(descriptor);
        var unsafeRegistry = new ReportDataProviderRegistry([unsafeProvider]);
        var error = Assert.Throws<ReportingValidationException>(() =>
            unsafeRegistry.Resolve("synthetic.probe", request));
        Assert.Equal(ReportingErrorCodes.FieldNotAllowed, error.Code);
        Assert.DoesNotContain("RESTRICTED_SECRET", error.Message, StringComparison.Ordinal);

        var failureDescriptor = new ReportDatasetDescriptor(
            "synthetic.failure",
            "Synthetic failure",
            "Test provider that throws.",
            [new ReportFieldDescriptor("value", "Value", ReportValueTypes.Text, ReportSensitivities.Internal, true)],
            10,
            10);
        var failingRegistry = new ReportDataProviderRegistry([new ThrowingProvider(failureDescriptor)]);
        var failure = Assert.Throws<ReportingValidationException>(() =>
            failingRegistry.Resolve("synthetic.failure", request));
        Assert.Equal(ReportingErrorCodes.RequestFailed, failure.Code);
        Assert.DoesNotContain("THROW_SECRET", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rbac_authorizer_requires_organization_and_project_reporting_read()
    {
        using var fixture = new ReportingProviderFixture();
        var security = new SecurityStore(Path.Combine(fixture.Root, "app.db"));
        var projects = new ProjectStore(fixture.Runs.DatabasePath);
        var rbac = new RbacService(security, projects);
        security.SetUserActiveOrganization(
            UserIds.LocalOwner,
            OrganizationIds.LocalOrganization);
        var project = projects.CreateInOrganization(
            "RBAC project",
            null,
            null,
            UserIds.LocalOwner,
            OrganizationIds.LocalOrganization);
        var owner = new RbacPrincipal(RbacPrincipal.UserType, UserIds.LocalOwner);
        var authorizer = new ReportingRbacDataAuthorizer(rbac, owner);
        authorizer.DemandOrganization(OrganizationIds.LocalOrganization);
        authorizer.DemandProject(OrganizationIds.LocalOrganization, project.ProjectId);

        var member = security.CreateUserAccount("Member", "member", "salt", "hash");
        security.SetProjectRoleAssignments(
            OrganizationIds.LocalOrganization,
            project.ProjectId,
            RbacPrincipal.UserType,
            member.UserId,
            [RbacRoles.Manager],
            UserIds.LocalOwner);
        var memberAuthorizer = new ReportingRbacDataAuthorizer(
            rbac,
            new RbacPrincipal(RbacPrincipal.UserType, member.UserId));
        Assert.Equal(
            ReportingErrorCodes.GenerationForbidden,
            Assert.Throws<ReportingValidationException>(() =>
                memberAuthorizer.DemandOrganization(OrganizationIds.LocalOrganization)).Code);
        Assert.Equal(
            ReportingErrorCodes.GenerationForbidden,
            Assert.Throws<ReportingValidationException>(() =>
                memberAuthorizer.DemandProject(
                    OrganizationIds.LocalOrganization,
                    project.ProjectId)).Code);
    }

    private sealed class SyntheticProvider(ReportDatasetDescriptor descriptor) : IReportDataProvider
    {
        public string ProviderId => descriptor.Id;

        public ReportDatasetDescriptor Descriptor => descriptor;

        public ReportDataset Resolve(ReportProviderRequest request)
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["public_field"] = "PUBLIC_VALUE",
                ["internal_field"] = "INTERNAL_VALUE",
                ["confidential_field"] = "CONFIDENTIAL_SECRET",
                ["restricted_field"] = "RESTRICTED_SECRET",
                ["hidden_field"] = "HIDDEN_SECRET",
            };
            return ReportDatasetProjector.Project(
                Descriptor,
                [row],
                1,
                false,
                request,
                [new ReportSourceReference(
                    "probe",
                    "org_a",
                    "1",
                    ProviderId,
                    request.AsOf,
                    1)]);
        }
    }

    private sealed class UnsafeProvider(ReportDatasetDescriptor descriptor) : IReportDataProvider
    {
        public string ProviderId => descriptor.Id;

        public ReportDatasetDescriptor Descriptor => descriptor;

        public ReportDataset Resolve(ReportProviderRequest request)
        {
            var columns = Descriptor.Fields
                .Select(field => new ReportDatasetColumn(
                    field.Name,
                    field.Label,
                    field.ValueType,
                    field.Sensitivity))
                .ToArray();
            var cells = new[]
            {
                new ReportValue(ReportValueTypes.Text, Text: "PUBLIC_VALUE"),
                new ReportValue(ReportValueTypes.Text, Text: "INTERNAL_VALUE"),
                new ReportValue(ReportValueTypes.Text, Text: "CONFIDENTIAL_SECRET"),
                new ReportValue(ReportValueTypes.Text, Text: "RESTRICTED_SECRET"),
                new ReportValue(ReportValueTypes.Text, Text: "HIDDEN_SECRET"),
            };
            return new ReportDataset(
                ProviderId,
                ProviderId,
                columns,
                [new ReportDatasetRow(cells)],
                1,
                1,
                false,
                request.AsOf,
                request.TimeZone,
                [new ReportSourceReference(
                    "probe",
                    "org_a",
                    "1",
                    ProviderId,
                    request.AsOf,
                    1)]);
        }
    }

    private sealed class ThrowingProvider(ReportDatasetDescriptor descriptor) : IReportDataProvider
    {
        public string ProviderId => descriptor.Id;

        public ReportDatasetDescriptor Descriptor => descriptor;

        public ReportDataset Resolve(ReportProviderRequest request) =>
            throw new InvalidOperationException("THROW_SECRET");
    }

    private sealed class DelegateProvider(
        ReportDatasetDescriptor descriptor,
        Func<ReportProviderRequest, ReportDataset> resolve) : IReportDataProvider
    {
        public string ProviderId => descriptor.Id;

        public ReportDatasetDescriptor Descriptor => descriptor;

        public ReportDataset Resolve(ReportProviderRequest request) => resolve(request);
    }
}
