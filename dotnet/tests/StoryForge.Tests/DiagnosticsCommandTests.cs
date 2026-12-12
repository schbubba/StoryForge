using System.Text.Json;
using StoryForge.App;

namespace StoryForge.Tests;

public sealed class DiagnosticsCommandTests
{
    [Fact]
    public async Task Reports_an_unreachable_service_without_failing()
    {
        using var data = new TempDirectory();
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(data.Path),
            new Uri("http://127.0.0.1:1"),
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        var text = output.ToString();
        Assert.Contains("app:", text, StringComparison.Ordinal);
        Assert.Contains("dotnet:", text, StringComparison.Ordinal);
        Assert.Contains("python:", text, StringComparison.Ordinal);
        Assert.Contains("inference:", text, StringComparison.Ordinal);
        Assert.Contains("unreachable", text, StringComparison.Ordinal);
        Assert.Contains("runs: none", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writes_one_json_object_when_asked()
    {
        using var data = new TempDirectory();
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(data.Path) with { Json = true },
            new Uri("http://127.0.0.1:1"),
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(output.ToString());
        var root = document.RootElement;
        Assert.True(root.TryGetProperty("appVersion", out _));
        Assert.True(root.TryGetProperty("dotnetVersion", out _));
        Assert.True(root.TryGetProperty("packages", out var packages));
        Assert.True(packages.GetInt32() > 0);
        Assert.True(root.TryGetProperty("runs", out var runs));
        Assert.Equal(JsonValueKind.Array, runs.ValueKind);
        Assert.Equal("unreachable", root.GetProperty("inference").GetString());
        Assert.Equal("http://127.0.0.1:1/", root.GetProperty("inferenceBaseAddress").GetString());
    }

    [Fact]
    public async Task Works_when_the_data_directory_is_absent()
    {
        var missing = Path.Combine(
            Path.GetTempPath(),
            "storyforge-missing-" + Guid.NewGuid().ToString("N"));
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(missing),
            new Uri("http://127.0.0.1:1"),
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        Assert.Contains("runs.db: missing", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reports_a_broken_workflow_directory_without_failing()
    {
        using var data = new TempDirectory();
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(data.Path) with { WorkflowsDirectory = Path.Combine(data.Path, "absent") },
            new Uri("http://127.0.0.1:1"),
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        Assert.Contains("workflows:", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reports_a_corrupt_database_without_failing()
    {
        using var data = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(data.Path, "runs.db"), "not a database");
        var output = new StringWriter();

        var code = await DiagnosticsCommand.ExecuteAsync(
            Options(data.Path),
            new Uri("http://127.0.0.1:1"),
            null,
            output,
            new StringWriter());

        Assert.Equal(0, code);
        Assert.Contains("runs: unreadable", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Parses_the_options()
    {
        var options = DiagnosticsOptions.Parse(
            ["--data", "state", "--workflows", "flows", "--json"]);

        Assert.Equal("state", options.DataDirectory);
        Assert.Equal("flows", options.WorkflowsDirectory);
        Assert.True(options.Json);
    }

    [Fact]
    public void Rejects_an_unknown_option() =>
        Assert.Throws<ArgumentException>(() => DiagnosticsOptions.Parse(["--nope"]));

    private static DiagnosticsOptions Options(string dataDirectory) => new()
    {
        DataDirectory = dataDirectory,
        WorkflowsDirectory = WorkflowsDirectory(),
    };

    private static string WorkflowsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            "workflows");
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-diagnostics-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // Do not hide a test failure behind cleanup.
            }
        }
    }
}
