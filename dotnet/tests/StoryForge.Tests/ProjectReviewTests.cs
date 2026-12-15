using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Projects;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;

namespace StoryForge.Tests;

/// <summary>
/// Archive refuses while a run is active, the review queue reads waiting runs,
/// and the store lists both from the run records.
/// </summary>
public sealed class ProjectReviewTests
{
    [Fact]
    public void Store_refuses_archive_for_each_active_state_and_keeps_terminal_runs()
    {
        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "runs.db");
            var runs = new WorkflowRunStore(path);
            var projects = new ProjectStore(path);
            SeedProject(path, "project_one");
            SeedRun(path, "run_queued", "project_one", WorkflowRunStatuses.Queued);
            SeedRun(path, "run_running", "project_one", WorkflowRunStatuses.Running);
            SeedRun(
                path,
                "run_waiting",
                "project_one",
                WorkflowRunStatuses.WaitingForApproval);
            SeedRun(path, "run_done", "project_one", WorkflowRunStatuses.Succeeded);
            SeedRun(path, "run_failed", "project_one", WorkflowRunStatuses.Failed);
            SeedRun(path, "run_cancelled", "project_one", WorkflowRunStatuses.Cancelled);
            SeedRun(path, "run_other", "project_two", WorkflowRunStatuses.Running);

            var blocked = Assert.Throws<ProjectArchiveBlockedException>(
                () => projects.SetStatus("project_one", ProjectStatuses.Archived));
            Assert.Equal(
                ["run_queued", "run_running", "run_waiting"],
                blocked.RunIds);
            Assert.Equal(
                ProjectStatuses.Active,
                projects.Get("project_one")!.Status);

            SetStatus(path, "run_queued", WorkflowRunStatuses.Cancelled);
            SetStatus(path, "run_running", WorkflowRunStatuses.Cancelled);
            SetStatus(path, "run_waiting", WorkflowRunStatuses.Cancelled);

            var archived = projects.SetStatus("project_one", ProjectStatuses.Archived);
            Assert.Equal(ProjectStatuses.Archived, archived!.Status);
            Assert.Equal(6, runs.ListRuns(500, 0, "project_one").Count);

            var restored = projects.SetStatus("project_one", ProjectStatuses.Active);
            Assert.Equal(ProjectStatuses.Active, restored!.Status);
            Assert.Equal(6, runs.ListRuns(500, 0, "project_one").Count);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Store_lists_pending_approvals_oldest_first_and_drops_a_decided_run()
    {
        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(path);
            _ = new ProjectStore(path);
            SeedProject(path, "project_one");
            SeedRun(
                path,
                "run_late",
                "project_one",
                WorkflowRunStatuses.WaitingForApproval,
                "2026-12-13T02:00:00Z");
            SeedRun(
                path,
                "run_early",
                "project_one",
                WorkflowRunStatuses.WaitingForApproval,
                "2026-12-13T01:00:00Z");
            SeedRun(path, "run_done", "project_one", WorkflowRunStatuses.Succeeded);
            SeedWaitingStep(path, "run_late", "review");
            SeedWaitingStep(path, "run_early", "review");

            var pending = store.ListPendingApprovals("project_one");
            Assert.Equal(
                ["run_early", "run_late"],
                pending.Select(item => item.RunId));
            Assert.All(pending, item => Assert.Equal("review", item.StepId));
            Assert.All(pending, item => Assert.Equal(1, item.Attempt));

            store.Transition(
                "run_early",
                WorkflowRunStatuses.Running,
                null,
                "run.resumed");

            Assert.Equal(
                ["run_late"],
                store.ListPendingApprovals("project_one").Select(item => item.RunId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Api_archives_when_runs_are_finished_and_restores_without_deleting()
    {
        var store = new FakeProjectStore();
        var project = store.Create("Archive me", null);
        var api = new ProjectApi(store, _ => []);

        var archived = api.Archive(project.ProjectId);
        Assert.Equal(ProjectStatuses.Archived, archived!.Status);
        Assert.Equal(ProjectStatuses.Archived, store.Get(project.ProjectId)!.Status);

        var restored = api.Restore(project.ProjectId);
        Assert.Equal(ProjectStatuses.Active, restored!.Status);
        Assert.NotNull(store.Get(project.ProjectId));
    }

    [Fact]
    public void Api_reads_the_review_queue_oldest_first_and_returns_empty_cleanly()
    {
        var store = new FakeProjectStore();
        var project = store.Create("Review me", null);
        var waiting = new[]
        {
            new ProjectPendingApprovalRecord(
                "run_early",
                "review",
                1,
                DateTimeOffset.UtcNow.AddHours(-2)),
            new ProjectPendingApprovalRecord(
                "run_late",
                "draft",
                2,
                DateTimeOffset.UtcNow.AddMinutes(-5)),
        };
        var api = new ProjectApi(store, _ => waiting);

        var queue = api.Approvals(project.ProjectId)!;

        Assert.Equal(["run_early", "run_late"], queue.Select(item => item.RunId));
        Assert.Equal(2, queue[1].Attempt);
        Assert.Equal(
            $"/runs/{queue[0].RunId}#step-{queue[0].StepId}",
            queue[0].RunLink);
        Assert.True(queue[0].AgeSeconds >= 7000);
        Assert.Empty(new ProjectApi(store, _ => []).Approvals(project.ProjectId)!);
        Assert.Null(api.Approvals("project_missing"));
    }

    private static void SetStatus(string path, string runId, string status)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE runs SET status = $status WHERE run_id = $id;";
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$id", runId);
        command.ExecuteNonQuery();
    }

    private static void SeedProject(string path, string projectId)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO projects (
                project_id, name, description, status, settings_json,
                root_directory, created_at, updated_at)
            VALUES ($id, $id, NULL, 'active', '{}', '/tmp', $now, $now);
            """;
        command.Parameters.AddWithValue("$id", projectId);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    private static void SeedRun(
        string path,
        string runId,
        string projectId,
        string status,
        string updatedAt = "2026-12-13T00:00:00Z")
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO runs (
                run_id, workflow_id, workflow_version, package_path, status,
                provider, model, inputs_json, error, created_at, updated_at,
                project_id)
            VALUES ($id, 'pkg', '1.0.0', '/tmp/pkg', $status, NULL, NULL, '{}',
                NULL, $now, $now, $project);
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$now", updatedAt);
        command.ExecuteNonQuery();
    }

    private static void SeedWaitingStep(string path, string runId, string stepId)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO run_events (
                run_id, sequence, type, payload_json, created_at)
            VALUES ($run, 1, 'run.waiting_for_approval',
                '{"stepId":"' || $step || '"}', $now);
            """;
        command.Parameters.AddWithValue("$run", runId);
        command.Parameters.AddWithValue("$step", stepId);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    private static string TemporaryDirectory() =>
        Directory.CreateDirectory(
            Path.Combine(
                Path.GetTempPath(),
                "storyforge-projectreview",
                Guid.NewGuid().ToString("N")))
            .FullName;

    private static void Delete(string directory)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>An in-memory project store for API rules.</summary>
    private sealed class FakeProjectStore : IProjectStore
    {
        private readonly Dictionary<string, ProjectRecord> _projects =
            new(StringComparer.Ordinal);
        private readonly List<ProjectLocationRecord> _locations = [];
        private int _next;

        public ProjectRecord Create(
            string name,
            string? description,
            string? settingsJson = null)
        {
            var project = new ProjectRecord(
                $"project_{_next++}",
                name,
                description,
                ProjectStatuses.Active,
                settingsJson ?? ProjectSettings.Empty.ToJson(),
                "/tmp/project",
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow);
            _projects.Add(project.ProjectId, project);
            return project;
        }

        public ProjectRecord? Get(string projectId) =>
            _projects.TryGetValue(projectId, out var project) ? project : null;

        public IReadOnlyList<ProjectSummaryRecord> List(
            bool includeArchived,
            int limit = 50,
            int offset = 0) =>
            _projects.Values
                .Where(project =>
                    includeArchived || project.Status == ProjectStatuses.Active)
                .Select(project => new ProjectSummaryRecord(project, 0))
                .ToArray();

        public ProjectRecord? Update(
            string projectId,
            string? name,
            string? description)
        {
            var result = UpdateIfMatch(projectId, name, description, null, null);
            return result.Outcome == ProjectConditionalOutcome.Success
                ? result.Project
                : null;
        }

        public ProjectRecord? SetStatus(string projectId, string status)
        {
            var project = Get(projectId);
            if (project is null)
            {
                return null;
            }

            var changed = project with
            {
                Status = status,
                UpdatedAt = Next(project.UpdatedAt),
            };
            _projects[projectId] = changed;
            return changed;
        }

        public ProjectConditionalResult UpdateIfMatch(
            string projectId,
            string? name,
            string? description,
            string? settingsJson,
            string? ifMatchHeader)
        {
            var project = Get(projectId);
            if (project is null)
            {
                return new(ProjectConditionalOutcome.NotFound, null);
            }

            if (!ProjectEtags.MatchesIfMatch(ifMatchHeader, ProjectEtags.For(project)))
            {
                return new(ProjectConditionalOutcome.PreconditionFailed, null);
            }

            var changed = project with
            {
                Name = name ?? project.Name,
                Description = description ?? project.Description,
                SettingsJson = settingsJson ?? project.SettingsJson,
                UpdatedAt = Next(project.UpdatedAt),
            };
            _projects[projectId] = changed;
            return new(ProjectConditionalOutcome.Success, changed);
        }

        public ProjectConditionalResult SetStatusIfMatch(
            string projectId,
            string status,
            string? ifMatchHeader)
        {
            var project = Get(projectId);
            if (project is null)
            {
                return new(ProjectConditionalOutcome.NotFound, null);
            }

            if (!ProjectEtags.MatchesIfMatch(ifMatchHeader, ProjectEtags.For(project)))
            {
                return new(ProjectConditionalOutcome.PreconditionFailed, null);
            }

            if (project.Status == status)
            {
                throw new InvalidOperationException(
                    $"Project '{projectId}' is already {status}.");
            }

            var changed = project with
            {
                Status = status,
                UpdatedAt = Next(project.UpdatedAt),
            };
            _projects[projectId] = changed;
            return new(ProjectConditionalOutcome.Success, changed);
        }

        public ProjectRecord? UpdateSettings(string projectId, string settingsJson)
        {
            var project = Get(projectId);
            if (project is null)
            {
                return null;
            }

            var changed = project with
            {
                SettingsJson = settingsJson,
                UpdatedAt = Next(project.UpdatedAt),
            };
            _projects[projectId] = changed;
            return changed;
        }

        public IReadOnlyList<ProjectLocationRecord> ListLocations(string projectId) =>
            _locations
                .Where(location => location.ProjectId == projectId)
                .OrderBy(location => location.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        public ProjectLocationRecord? CreateLocation(
            string projectId,
            string name,
            string? description)
        {
            if (Get(projectId) is null)
            {
                return null;
            }

            var now = DateTimeOffset.UtcNow;
            var location = new ProjectLocationRecord(
                projectId,
                $"location_{_next++}",
                name,
                description,
                now,
                now);
            _locations.Add(location);
            return location;
        }

        public ProjectLocationRecord? UpdateLocation(
            string projectId,
            string locationId,
            string? name,
            string? description)
        {
            var index = _locations.FindIndex(location =>
                location.ProjectId == projectId && location.LocationId == locationId);
            if (index < 0)
            {
                return null;
            }

            var current = _locations[index];
            var changed = current with
            {
                Name = name ?? current.Name,
                Description = description ?? current.Description,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            _locations[index] = changed;
            return changed;
        }

        public bool DeleteLocation(string projectId, string locationId) =>
            _locations.RemoveAll(location =>
                location.ProjectId == projectId && location.LocationId == locationId) > 0;

        private static DateTimeOffset Next(DateTimeOffset current)
        {
            var now = DateTimeOffset.UtcNow;
            return now > current ? now : current.AddTicks(1);
        }
    }
}
