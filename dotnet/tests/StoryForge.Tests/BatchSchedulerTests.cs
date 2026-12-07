using StoryForge.App;

namespace StoryForge.Tests;

public sealed class BatchSchedulerTests
{
    [Fact]
    public async Task Never_exceeds_the_configured_concurrency()
    {
        var scheduler = new BatchScheduler();
        var active = 0;
        var peak = 0;

        var results = await scheduler.RunAsync(
            Enumerable.Range(0, 6).ToArray(),
            maxConcurrency: 2,
            async (item, cancellationToken) =>
            {
                var current = Interlocked.Increment(ref active);
                InterlockedMax(ref peak, current);
                await Task.Delay(20, cancellationToken);
                Interlocked.Decrement(ref active);
            });

        Assert.All(results, result => Assert.True(result.Succeeded));
        Assert.Equal(2, peak);
    }

    [Fact]
    public async Task One_failure_does_not_stop_other_items()
    {
        var scheduler = new BatchScheduler();

        var results = await scheduler.RunAsync(
            new[] { 1, 2, 3 },
            maxConcurrency: 2,
            (item, _) => item == 2
                ? Task.FromException(new InvalidDataException("broken brief"))
                : Task.CompletedTask);

        Assert.Equal(3, results.Count);
        Assert.True(results[0].Succeeded);
        Assert.False(results[1].Succeeded);
        Assert.Contains("broken brief", results[1].Error, StringComparison.Ordinal);
        Assert.True(results[2].Succeeded);
    }

    [Fact]
    public async Task Rejects_an_invalid_concurrency()
    {
        var scheduler = new BatchScheduler();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            scheduler.RunAsync(
                Array.Empty<int>(),
                maxConcurrency: 0,
                (_, _) => Task.CompletedTask));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current)
        {
            var observed = Interlocked.CompareExchange(ref target, value, current);
            if (observed == current)
            {
                return;
            }

            current = observed;
        }
    }
}
