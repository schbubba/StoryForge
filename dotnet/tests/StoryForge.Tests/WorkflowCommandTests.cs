using StoryForge.App;

namespace StoryForge.Tests;

public sealed class WorkflowCommandTests
{
    [Fact]
    public async Task Validate_accepts_the_example_package()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await Application.RunAsync(
            ["workflow", "validate", "--workflows", Path.Combine(RepositoryRoot(), "workflows")],
            output,
            error);

        Assert.Equal(0, exitCode);
        Assert.Contains("example-story 1.0.0", output.ToString());
        Assert.Contains("statement-of-work 1.0.0", output.ToString());
        Assert.DoesNotContain("short-drama-episode", output.ToString());
        Assert.DoesNotContain("short-drama-production", output.ToString());
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task Validate_accepts_the_archived_story_packages()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await Application.RunAsync(
            ["workflow", "validate", "--workflows", Path.Combine(RepositoryRoot(), "archive", "workflows")],
            output,
            error);

        Assert.Equal(0, exitCode);
        Assert.Contains("short-drama-episode 1.0.0", output.ToString());
        Assert.Contains("short-drama-production 1.0.0", output.ToString());
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task Types_lists_step_types_and_capabilities()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await Application.RunAsync(["workflow", "types"], output, error);

        Assert.Equal(0, exitCode);
        Assert.Contains("text.generate@1.0.0", output.ToString());
        Assert.DoesNotContain("shots.plan", output.ToString());
        Assert.Contains("plan.generate@1.0.0", output.ToString());
        Assert.Contains("media.generate@1.0.0", output.ToString());
        Assert.Contains("timeline.build@1.0.0", output.ToString());
        Assert.Contains("timeline.render@1.0.0", output.ToString());
        Assert.Contains("human.approval@1.0.0", output.ToString());
        Assert.Contains("text.review@1.1.0", output.ToString());
        Assert.Contains("text.validate@1.0.0", output.ToString());
        Assert.Contains("template.render@1.0.0", output.ToString());
        Assert.Contains("foreach.generate@1.1.0", output.ToString());
        Assert.Contains("data.select@1.0.0", output.ToString());
        Assert.Contains("data.collect@1.0.0", output.ToString());
        Assert.Contains("data.merge@1.0.0", output.ToString());
        Assert.Contains("text-generation@1.0.0", output.ToString());
        Assert.Contains("validation@1.0.0", output.ToString());
        Assert.Contains("templating@1.0.0", output.ToString());
        Assert.Contains("media-generation@1.0.0", output.ToString());
        Assert.Contains("approval@1.0.0", output.ToString());
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public void Approve_cancel_and_batch_parse_the_arguments()
    {
        var approve = WorkflowCommandArguments.Parse(
        [
            "workflow", "approve", "run_1", "outline",
            "--decision", "approved", "--note", "Fine.", "--actor", "tester",
            "--data", "state",
        ]);

        Assert.Equal(WorkflowAction.Approve, approve.Action);
        Assert.Equal("run_1", approve.RunId);
        Assert.Equal("outline", approve.StepId);
        Assert.Equal("approved", approve.Decision);
        Assert.Equal("Fine.", approve.Note);
        Assert.Equal("tester", approve.Actor);
        Assert.Equal("state", approve.DataDirectory);

        var cancel = WorkflowCommandArguments.Parse(["workflow", "cancel", "run_1"]);
        Assert.Equal(WorkflowAction.Cancel, cancel.Action);
        Assert.Equal("run_1", cancel.RunId);

        var batch = WorkflowCommandArguments.Parse(
        [
            "workflow", "batch",
            "--inputs", "runs.json",
            "--project", "project_test",
        ]);
        Assert.Equal(WorkflowAction.Batch, batch.Action);
        Assert.Equal("project_test", batch.ProjectId);
        Assert.Null(batch.PackageId);

        var season = WorkflowCommandArguments.Parse(["workflow", "season"]);
        Assert.Equal(WorkflowAction.Help, season.Action);
        Assert.Equal("Unknown workflow command 'season'.", season.Error);
    }

    [Fact]
    public void Run_parses_required_package_and_input_options()
    {
        var parsed = WorkflowCommandArguments.Parse(
        [
            "workflow", "run",
            "--id", "example-story",
            "--version", "1.0.0",
            "--inputs", "inputs.json",
            "--provider", "local",
            "--model", "model-1",
            "--out", "out",
            "--project", "project_test",
        ]);

        Assert.Equal(WorkflowAction.Run, parsed.Action);
        Assert.Equal("project_test", parsed.ProjectId);
        Assert.Equal("example-story", parsed.PackageId);
        Assert.Equal("1.0.0", parsed.PackageVersion);
        Assert.Equal("inputs.json", parsed.InputsPath);
        Assert.Equal("local", parsed.Provider);
        Assert.Equal("model-1", parsed.Model);
        Assert.Equal("out", parsed.OutPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public async Task Validate_reports_a_bad_package()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-workflow-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "bad"));
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exitCode = await Application.RunAsync(
                ["workflow", "validate", "--workflows", root],
                output,
                error);

            Assert.Equal(3, exitCode);
            Assert.Contains("package.manifest-missing", error.ToString());
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task Batch_stops_before_a_run_when_the_project_is_unknown()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-batch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exit = await Application.RunAsync(
            [
                "workflow", "batch",
                "--workflows", Path.Combine(RepositoryRoot(), "workflows"),
                "--inputs", "missing.json",
                "--project", "project_missing",
                "--data", root,
            ],
            output,
            error);

            Assert.Equal(3, exit);
            Assert.Contains(
                "Project 'project_missing' was not found.",
                error.ToString(),
                StringComparison.Ordinal);
            Assert.DoesNotContain("needs a run service", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(
                directory.FullName,
                "workflows",
                "example-story",
                "workflow.yaml")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Repository root was not found.");
    }
}
