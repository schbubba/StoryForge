using System.Text.Json;
using Microsoft.Extensions.Logging;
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
