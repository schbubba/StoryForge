using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using StoryForge.Core.Projects;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Artifacts;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// Artifacts live under the project directory, the migration resumes, package
/// snapshots are reused, and one project archive restores on a clean host.
/// </summary>
public sealed class ProjectStorageTests
{
    [Fact]
    public async Task New_artifacts_and_manifest_live_under_the_project_directory()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var service = new WorkflowRunService(
                store,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform),
                new FakeRuntime());
            var package = RepoPackage();

            var runId = service.Start(package, Inputs(), projectId: "project_storage");
            await service.ExecuteAsync(runId);

            Assert.False(
                store.GetRun(runId)!.Status == WorkflowRunStatuses.Failed,
                store.GetRun(runId)!.Error);
            var artifacts = store.ListArtifacts(runId);
            Assert.NotEmpty(artifacts);
            Assert.All(
                artifacts,
                artifact => Assert.StartsWith(
                    "projects/project_storage/artifacts/",
                    artifact.RelativePath,
                    StringComparison.Ordinal));
            Assert.All(
                artifacts,
                artifact => Assert.True(File.Exists(Path.Combine(
                    data,
                    artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar)))));

            var manifest = Path.Combine(
                data,
                "projects",
                "project_storage",
                "artifacts",
                "manifest.json");
            Assert.True(File.Exists(manifest));
            var entries = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!;
            Assert.Equal("storyforge-project-artifacts", entries["format"]!.GetValue<string>());
            Assert.Equal(
                artifacts.Count,
                entries["artifacts"]!.AsArray().Count);
            Assert.Equal(
                artifacts.Select(artifact => Path.GetFileName(artifact.RelativePath))
                    .ToHashSet(StringComparer.Ordinal),
                entries["artifacts"]!.AsArray()
                    .Select(entry => entry!["file"]!.GetValue<string>())
                    .ToHashSet(StringComparer.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Manifest_is_written_once_when_the_run_stops()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var manifest = Path.Combine(
                data,
                "projects",
                "project_manifest",
                "artifacts",
                "manifest.json");
            var sawManifest = false;
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var service = new WorkflowRunService(
                store,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform),
                new FakeRuntime(() => sawManifest |= File.Exists(manifest)));

            var runId = service.Start(
                RepoPackage(),
                Inputs(),
                projectId: "project_manifest");
            await service.ExecuteAsync(runId);

            Assert.False(sawManifest);
            Assert.True(File.Exists(manifest));
            var entries = JsonNode.Parse(await File.ReadAllTextAsync(manifest))!;
            Assert.Equal(
                store.ListArtifacts(runId).Count,
                entries["artifacts"]!.AsArray().Count);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Migration_moves_global_artifact_files_and_resumes_cleanly()
    {
        var root = TemporaryDirectory();
        try
        {
            var (data, database, store, projects, project, bytes) =
                SeedLegacyArtifact(root);

            _ = new ProjectStore(database);
            var moved = store.ListArtifacts("run_old").Single();
            Assert.Equal(
                $"projects/{project.ProjectId}/artifacts/legacy.json",
                moved.RelativePath);
            Assert.True(File.Exists(Path.Combine(
                data,
                moved.RelativePath.Replace('/', Path.DirectorySeparatorChar))));
            Assert.True(File.Exists(Path.Combine(data, "artifacts", "legacy.json")));

            _ = new ProjectStore(database);
            Assert.Single(store.ListArtifacts("run_old"));

            var api = new ArtifactApi(store, projects);
            var content = api.Content(project.ProjectId, "pkg:outline", 1);
            Assert.NotNull(content);
            Assert.Equal(bytes, content!.Bytes);
            Assert.Equal(1, store.CountProjectArtifacts(project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Migration_repairs_a_truncated_target_from_the_old_file()
    {
        var root = TemporaryDirectory();
        try
        {
            var (data, database, store, _, project, bytes) =
                SeedLegacyArtifact(root);
            var target = Path.Combine(
                data,
                "projects",
                project.ProjectId,
                "artifacts",
                "legacy.json");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, "trunc");

            _ = new ProjectStore(database);

            Assert.Equal(bytes, File.ReadAllBytes(target));
            Assert.Equal(
                $"projects/{project.ProjectId}/artifacts/legacy.json",
                store.ListArtifacts("run_old").Single().RelativePath);
            Assert.Empty(Directory.GetFiles(
                Path.GetDirectoryName(target)!, "*.tmp"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task A_run_executes_from_its_snapshot_after_the_live_package_breaks()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var live = Path.Combine(root, "live");
            CopyDirectory(
                Path.Combine(RepositoryRoot(), "archive", "workflows", "short-drama-episode"),
                live);
            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var loaded = loader.Load(live);
            Assert.True(loaded.IsValid);
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var service = new WorkflowRunService(store, loader, new FakeRuntime());
            var runId = service.Start(
                loaded.Package!,
                Inputs(),
                projectId: "project_snapshot");

            File.WriteAllText(Path.Combine(live, "workflow.yaml"), "not: [valid");
            await service.ExecuteAsync(runId);

            var run = store.GetRun(runId)!;
            Assert.False(run.Status == WorkflowRunStatuses.Failed, run.Error);
            Assert.NotEqual(live, run.ResolvedPackagePath);
            Assert.True(File.Exists(
                Path.Combine(run.ResolvedPackagePath, "workflow.yaml")));
            Assert.NotEmpty(store.ListArtifacts(runId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Backup_and_restore_carry_runs_artifacts_and_snapshots()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(store.DatabasePath);
            var project = projects.Create("Backup", null);
            using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "UPDATE projects SET owner_user_id = 'user_other' WHERE project_id = $id;";
                command.Parameters.AddWithValue("$id", project.ProjectId);
                command.ExecuteNonQuery();
            }
            var service = new WorkflowRunService(
                store,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform),
                new FakeRuntime());
            var runId = service.Start(RepoPackage(), Inputs(), projectId: project.ProjectId);
            await service.ExecuteAsync(runId);
            Assert.False(
                store.GetRun(runId)!.Status == WorkflowRunStatuses.Failed,
                store.GetRun(runId)!.Error);

            var before = new ArtifactApi(store, projects);
            var families = before.List(project.ProjectId)!;
            Assert.NotEmpty(families.Families);
            var family = families.Families[0];
            var content = before.Content(project.ProjectId, family.ArtifactId, 1);
            Assert.NotNull(content);

            var secrets = Path.Combine(data, "secrets");
            Directory.CreateDirectory(secrets);
            File.WriteAllText(Path.Combine(secrets, "vault.json"), "VAULT-JSON-MARKER");
            File.WriteAllText(Path.Combine(secrets, "vault.key"), "VAULT-KEY-MARKER");
            var archive = Path.Combine(root, "backup.zip");
            ProjectBackup.Create(store.DatabasePath, project.ProjectId, archive);
            Assert.True(File.Exists(archive));
            using (var backupArchive = ZipFile.OpenRead(archive))
            {
                foreach (var entry in backupArchive.Entries)
                {
                    Assert.DoesNotContain(
                        "secrets",
                        entry.FullName,
                        StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(
                        "vault",
                        entry.FullName,
                        StringComparison.OrdinalIgnoreCase);
                    if (entry.Length == 0)
                    {
                        continue;
                    }

                    using var reader = new StreamReader(entry.Open());
                    var entryText = await reader.ReadToEndAsync();
                    Assert.DoesNotContain("VAULT-JSON-MARKER", entryText, StringComparison.Ordinal);
                    Assert.DoesNotContain("VAULT-KEY-MARKER", entryText, StringComparison.Ordinal);
                }
            }

            var restoredRoot = Path.Combine(root, "restored");
            var restoredStore = new WorkflowRunStore(
                Path.Combine(restoredRoot, "runs.db"));
            var restoredProjects = new ProjectStore(restoredStore.DatabasePath);
            var restoredId = ProjectBackup.Restore(
                restoredStore.DatabasePath,
                archive);
            Assert.Equal(project.ProjectId, restoredId);
            Assert.False(Directory.Exists(Path.Combine(restoredRoot, "secrets")));

            var restoredProject = restoredProjects.Get(project.ProjectId);
            Assert.NotNull(restoredProject);
            Assert.Equal("user_local_owner", restoredProject.OwnerUserId);
            Assert.Single(restoredStore.ListRuns(500, 0, project.ProjectId));
            Assert.Equal(
                store.GetSteps(runId).Count,
                restoredStore.GetSteps(runId).Count);
            Assert.Empty(restoredStore.ListPendingApprovals(project.ProjectId));
            var after = new ArtifactApi(restoredStore, restoredProjects);
            var restoredContent = after.Content(project.ProjectId, family.ArtifactId, 1);
            Assert.NotNull(restoredContent);
            Assert.Equal(content!.Bytes, restoredContent!.Bytes);

            var snapshot = restoredStore.ListRuns(500, 0, project.ProjectId)
                .Single()
                .PackageSnapshotPath;
            Assert.NotNull(snapshot);
            Assert.True(Directory.Exists(snapshot));
            var snapshotRoot = Path.Combine(
                restoredRoot,
                "projects",
                project.ProjectId,
                "packages");
            Assert.StartsWith(snapshotRoot, snapshot!, StringComparison.OrdinalIgnoreCase);

            var existing = Assert.Throws<InvalidOperationException>(
                () => ProjectBackup.Restore(restoredStore.DatabasePath, archive));
            Assert.Contains("already exists", existing.Message);
            Assert.Equal(
                project.ProjectId,
                ProjectBackup.Restore(
                    restoredStore.DatabasePath,
                    archive,
                    overwrite: true));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Restore_ignores_removed_artifact_columns_in_a_legacy_archive()
    {
        var root = TemporaryDirectory();
        try
        {
            var (_, database, store, _, project, bytes) = SeedLegacyArtifact(root);
            _ = new ProjectStore(database);
            Assert.Equal(1, store.CountProjectArtifacts(project.ProjectId));

            var archive = Path.Combine(root, "legacy.zip");
            ProjectBackup.Create(database, project.ProjectId, archive);
            RewriteArchiveProjectDb(archive, """
                CREATE TABLE project_artifacts_legacy (
                    project_id TEXT NOT NULL,
                    artifact_id TEXT NOT NULL,
                    version INTEGER NOT NULL,
                    artifact_type TEXT NOT NULL,
                    status TEXT NOT NULL,
                    content_hash TEXT NULL,
                    record_id TEXT NULL,
                    episode_id TEXT NULL,
                    run_id TEXT NOT NULL,
                    step_id TEXT NOT NULL,
                    attempt INTEGER NOT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (project_id, artifact_id, version)
                );
                INSERT INTO project_artifacts_legacy (
                    project_id, artifact_id, version, artifact_type, status,
                    content_hash, record_id, episode_id, run_id, step_id,
                    attempt, created_at)
                SELECT project_id, artifact_id, version, artifact_type, status,
                    content_hash, 'record_legacy', 'episode_legacy', run_id,
                    step_id, attempt, created_at
                FROM project_artifacts;
                DROP TABLE project_artifacts;
                ALTER TABLE project_artifacts_legacy RENAME TO project_artifacts;
                """);

            var restoredDatabase = Path.Combine(root, "restored", "runs.db");
            var restoredStore = new WorkflowRunStore(restoredDatabase);
            var restoredProjects = new ProjectStore(restoredDatabase);
            var restoredId = ProjectBackup.Restore(restoredDatabase, archive);

            Assert.Equal(project.ProjectId, restoredId);
            Assert.NotNull(restoredProjects.Get(project.ProjectId));
            Assert.Equal(1, restoredStore.CountProjectArtifacts(project.ProjectId));
            var content = new ArtifactApi(restoredStore, restoredProjects)
                .Content(project.ProjectId, "pkg:outline", 1);
            Assert.NotNull(content);
            Assert.Equal(bytes, content!.Bytes);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Restore_with_overwrite_removes_files_not_in_the_archive()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(store.DatabasePath);
            var project = projects.Create("Restore cleanup", null);
            var projectDirectory = ProjectStorage.ProjectDirectory(
                store.DatabasePath,
                project.ProjectId);
            Directory.CreateDirectory(Path.Combine(projectDirectory, "artifacts"));
            var kept = Path.Combine(projectDirectory, "artifacts", "keep.txt");
            File.WriteAllText(kept, "keep");
            var archive = Path.Combine(root, "backup.zip");
            ProjectBackup.Create(store.DatabasePath, project.ProjectId, archive);

            var stale = Path.Combine(projectDirectory, "artifacts", "stale.txt");
            var staleDirectory = Path.Combine(projectDirectory, "stale-dir");
            File.WriteAllText(stale, "stale");
            Directory.CreateDirectory(staleDirectory);

            Assert.Equal(
                project.ProjectId,
                ProjectBackup.Restore(store.DatabasePath, archive, overwrite: true));

            Assert.True(File.Exists(kept));
            Assert.False(File.Exists(stale));
            Assert.False(Directory.Exists(staleDirectory));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Restore_with_overwrite_keeps_old_files_when_copying_fails()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(store.DatabasePath);
            var project = projects.Create("Restore failure", null);
            var artifacts = Path.Combine(
                ProjectStorage.ProjectDirectory(store.DatabasePath, project.ProjectId),
                "artifacts");
            Directory.CreateDirectory(artifacts);
            var keep = Path.Combine(artifacts, "keep.txt");
            File.WriteAllText(keep, "keep");
            var archive = Path.Combine(root, "backup.zip");
            ProjectBackup.Create(store.DatabasePath, project.ProjectId, archive);

            var old = Path.Combine(artifacts, "old.txt");
            File.WriteAllText(old, "old");
            File.Delete(keep);
            Directory.CreateDirectory(keep);

            var failure = Record.Exception(
                () => ProjectBackup.Restore(store.DatabasePath, archive, overwrite: true));

            Assert.True(
                failure is IOException or UnauthorizedAccessException,
                failure?.ToString());
            Assert.True(File.Exists(old));
            Assert.NotNull(projects.Get(project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Restore_refuses_an_unknown_format_version()
    {
        var root = TemporaryDirectory();
        try
        {
            var archive = Path.Combine(root, "unknown.zip");
            var staging = Path.Combine(root, "staging");
            Directory.CreateDirectory(staging);
            File.WriteAllText(
                Path.Combine(staging, "format.json"),
                """{"format":"storyforge-project","version":99,"projectId":"project_x"}""");
            ZipFile.CreateFromDirectory(staging, archive);
            var database = Path.Combine(root, "data", "runs.db");
            _ = new WorkflowRunStore(database);
            _ = new ProjectStore(database);

            var error = Assert.Throws<InvalidOperationException>(
                () => ProjectBackup.Restore(database, archive));
            Assert.Contains("not supported", error.Message);

            var unsafeArchive = Path.Combine(root, "unsafe.zip");
            File.WriteAllText(
                Path.Combine(staging, "format.json"),
                """{"format":"storyforge-project","version":1,"projectId":"../escape"}""");
            if (File.Exists(unsafeArchive))
            {
                File.Delete(unsafeArchive);
            }

            ZipFile.CreateFromDirectory(staging, unsafeArchive);
            var unsafeError = Assert.Throws<InvalidOperationException>(
                () => ProjectBackup.Restore(database, unsafeArchive));
            Assert.Contains("safe project id", unsafeError.Message);
        }
        finally
        {
            Delete(root);
        }
    }

    private static (
        string Data,
        string Database,
        WorkflowRunStore Store,
        ProjectStore Projects,
        ProjectRecord Project,
        byte[] Bytes) SeedLegacyArtifact(string root)
    {
        var data = Path.Combine(root, "data");
        var database = Path.Combine(data, "runs.db");
        var store = new WorkflowRunStore(database);
        var projects = new ProjectStore(database);
        var project = projects.Create("Storage", null);
        store.CreateRun("run_old", Package(), "{}", null, null, project.ProjectId);

        var bytes = """{"outline":"One"}"""u8.ToArray();
        var artifactId = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Directory.CreateDirectory(Path.Combine(data, "artifacts"));
        File.WriteAllBytes(
            Path.Combine(data, "artifacts", "legacy.json"),
            bytes);
        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO run_artifacts (
                run_id, step_id, attempt, artifact_id, media_type,
                relative_path, byte_length, source, created_at, project_id)
            VALUES ('run_old', 'outline', 1, $artifact,
                'application/json', 'artifacts\legacy.json', $bytes,
                'step:outline#1', '2026-12-14T00:00:00Z', $project);
            """;
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$bytes", bytes.Length);
        command.Parameters.AddWithValue("$project", project.ProjectId);
        command.ExecuteNonQuery();
        return (data, database, store, projects, project, bytes);
    }

    private static void RewriteArchiveProjectDb(string archive, string sql)
    {
        var staging = TemporaryDirectory();
        try
        {
            ZipFile.ExtractToDirectory(archive, staging);
            using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(staging, "project.db"),
                    Pooling = false,
                }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }

            File.Delete(archive);
            ZipFile.CreateFromDirectory(staging, archive);
        }
        finally
        {
            Delete(staging);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    private static WorkflowPackage RepoPackage()
    {
        var root = RepositoryRoot();
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var loaded = loader.Load(Path.Combine(root, "archive", "workflows", "short-drama-episode"));
        Assert.True(loaded.IsValid, string.Join("; ", loaded.Diagnostics.Select(d => d.Message)));
        return loaded.Package!;
    }

    private static WorkflowPackage Package() => new(
        "/tmp/package",
        "schema",
        "pkg",
        "Package",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal)
        {
            ["brief"] = JsonNode.Parse(
                """{ "title": "The Quiet Part", "premise": "A clerk finds a second ledger." }"""),
            ["context"] = new JsonObject(),
        };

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

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-storage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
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
        private readonly Action? _onExecute;

        public FakeRuntime(Action? onExecute = null)
        {
            _onExecute = onExecute;
        }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            _onExecute?.Invoke();
            return Task.FromResult(Response(request));
        }

        private static WorkflowStepResponse Response(WorkflowStepRequest request) =>
            new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = request.TypeId switch
                    {
                        "plan.generate" => JsonNode.Parse("""
                            {
                              "title": "The Quiet Part",
                              "logline": "A clerk finds a second ledger.",
                              "acts": [
                                {
                                  "id": "act-1",
                                  "summary": "The clerk opens the drawer.",
                                  "scenes": [
                                    {
                                      "id": "scene-1",
                                      "objective": "Find the ledger.",
                                      "beats": ["She opens the drawer."]
                                    }
                                  ]
                                }
                              ]
                            }
                            """),
                        "text.review" => JsonNode.Parse(
                            """{"score":3,"notes":"Good."}"""),
                        _ => JsonValue.Create("The switchboard hummed."),
                    },
                },
                []);
    }
}
