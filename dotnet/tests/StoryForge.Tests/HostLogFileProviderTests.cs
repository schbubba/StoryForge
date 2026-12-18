using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using StoryForge.App.Web;
using StoryForge.App.Web.Logging;

namespace StoryForge.Tests;

/// <summary>The host log file starts a new file when the UTC day changes.</summary>
public sealed class HostLogFileProviderTests
{
    [Fact]
    public void A_new_day_starts_a_new_file()
    {
        var directory = TemporaryDirectory();
        var clock = new FixedTimeProvider(
            new DateTimeOffset(2026, 12, 14, 23, 59, 0, TimeSpan.Zero));
        try
        {
            using (var provider = new HostLogFileProvider(directory, clock))
            {
                var logger = provider.CreateLogger("test");
                logger.LogInformation("first");
                clock.Now = clock.Now.AddMinutes(2);
                logger.LogInformation("second");
            }

            var first = Path.Combine(directory, "host-20261214.jsonl");
            var second = Path.Combine(directory, "host-20261215.jsonl");
            Assert.True(File.Exists(first));
            Assert.True(File.Exists(second));
            Assert.Single(File.ReadAllLines(first));
            Assert.Single(File.ReadAllLines(second));
            Assert.Contains("first", File.ReadAllText(first), StringComparison.Ordinal);
            Assert.DoesNotContain("second", File.ReadAllText(first), StringComparison.Ordinal);
            Assert.Contains("second", File.ReadAllText(second), StringComparison.Ordinal);

            // The seam drives the line timestamp too, not only the file name.
            var firstTime = TimeOf(first);
            Assert.StartsWith("2026-12-14T23:59", firstTime, StringComparison.Ordinal);
            // The clock is UTC, so the offset is zero on every machine.
            Assert.EndsWith("+00:00", firstTime, StringComparison.Ordinal);
            Assert.StartsWith(
                "2026-12-15T00:01",
                TimeOf(second),
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void The_same_day_appends_to_one_file()
    {
        var directory = TemporaryDirectory();
        var clock = new FixedTimeProvider(
            new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));
        try
        {
            using (var provider = new HostLogFileProvider(directory, clock))
            {
                var logger = provider.CreateLogger("test");
                logger.LogInformation("first");
                clock.Now = clock.Now.AddMinutes(1);
                logger.LogInformation("second");
            }

            var path = Path.Combine(directory, "host-20261214.jsonl");
            Assert.Single(Directory.GetFiles(directory));
            Assert.Equal(2, File.ReadAllLines(path).Length);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void Files_older_than_the_retention_are_deleted()
    {
        var directory = TemporaryDirectory();
        var clock = new FixedTimeProvider(
            new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));
        try
        {
            var old = Path.Combine(directory, "host-20261101.jsonl");
            var boundary = Path.Combine(directory, "host-20261130.jsonl");
            var recent = Path.Combine(directory, "host-20261201.jsonl");
            var odd = Path.Combine(directory, "host-backup.jsonl");
            var other = Path.Combine(directory, "host.log");
            File.WriteAllText(old, "old\n");
            File.WriteAllText(boundary, "boundary\n");
            File.WriteAllText(recent, "recent\n");
            File.WriteAllText(odd, "odd\n");
            File.WriteAllText(other, "other\n");

            using (var provider = new HostLogFileProvider(directory, clock))
            {
                provider.CreateLogger("test").LogInformation("today");
            }

            Assert.False(File.Exists(old));
            // 14 days before today is the first day that is deleted.
            Assert.False(File.Exists(boundary));
            Assert.True(File.Exists(recent));
            Assert.True(File.Exists(odd));
            Assert.True(File.Exists(other));
            Assert.True(File.Exists(Path.Combine(directory, "host-20261214.jsonl")));
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void Secrets_are_redacted_before_a_line_is_written()
    {
        var directory = TemporaryDirectory();
        var clock = new FixedTimeProvider(
            new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero));
        try
        {
            using (var provider = new HostLogFileProvider(directory, clock))
            {
                var logger = provider.CreateLogger(
                    "Microsoft.AspNetCore.Hosting.Diagnostics");
                logger.LogInformation(
                    "Request starting HTTP/1.1 GET "
                    + "http://127.0.0.1:5123/pair?code=ABC123&token=TOKEN456&x=1");
                logger.LogInformation("Authorization: Bearer bearer-secret-123");
                logger.LogInformation(
                    "Cookie: sf_session=session-secret; sf_csrf=csrf-secret");
                logger.LogInformation(
                    "provider sk-provider-secret-123 setup token: SetupSecret456");
                logger.LogInformation("only sf_hosttoken1234567890 here");
                logger.LogError(
                    new InvalidOperationException(
                        "failed with Bearer exception-secret-789"),
                    "failure");
            }

            var text = File.ReadAllText(
                Path.Combine(directory, "host-20261214.jsonl"));
            Assert.DoesNotContain("ABC123", text, StringComparison.Ordinal);
            Assert.DoesNotContain("TOKEN456", text, StringComparison.Ordinal);
            Assert.DoesNotContain("bearer-secret-123", text, StringComparison.Ordinal);
            Assert.DoesNotContain("session-secret", text, StringComparison.Ordinal);
            Assert.DoesNotContain("csrf-secret", text, StringComparison.Ordinal);
            Assert.DoesNotContain(
                "sk-provider-secret-123",
                text,
                StringComparison.Ordinal);
            Assert.DoesNotContain("SetupSecret456", text, StringComparison.Ordinal);
            Assert.DoesNotContain(
                "sf_hosttoken1234567890",
                text,
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                "exception-secret-789",
                text,
                StringComparison.Ordinal);
            Assert.Contains("?code=***", text, StringComparison.Ordinal);
            Assert.Contains("token=***", text, StringComparison.Ordinal);
            Assert.Contains("Bearer ***", text, StringComparison.Ordinal);
            Assert.Contains("provider *** setup token: ***", text, StringComparison.Ordinal);
            Assert.Contains("setup token: ***", text, StringComparison.Ordinal);
            Assert.Contains("sf_***", text, StringComparison.Ordinal);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Host_request_log_redacts_a_pairing_code()
    {
        var data = TemporaryDirectory();
        try
        {
            var logDirectory = Path.Combine(data, "logs");
            await using (var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                }))
            {
                using var client = server.CreateClient();
                using var response = await client.GetAsync("/pair?code=ABC123");
            }

            Assert.True(Directory.Exists(logDirectory));
            var text = string.Join(
                '\n',
                Directory.GetFiles(logDirectory, "host-*.jsonl")
                    .Select(ReadShared));
            Assert.DoesNotContain("ABC123", text, StringComparison.Ordinal);
            Assert.Contains("code=***", text, StringComparison.Ordinal);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Delete(data);
        }
    }

    private static string WorkflowsDirectory() =>
        Path.Combine(RepositoryRoot(), "workflows");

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

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string TimeOf(string path)
    {
        using var line = JsonDocument.Parse(File.ReadAllLines(path)[0]);
        return line.RootElement.GetProperty("time").GetString()!;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-host-log-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
