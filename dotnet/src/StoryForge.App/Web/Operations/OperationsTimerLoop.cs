using System.Globalization;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Host-owned timer loop for durable time triggers. The loop starts once at
/// host start and then runs on a configurable interval. Due instants and
/// claims live in `operations.db`; this loop is only a wake-up driver.
/// </summary>
internal sealed class OperationsTimerLoop
{
    public const int DefaultIntervalSeconds = 15;
    public const int MinIntervalSeconds = 5;
    public const int MaxIntervalSeconds = 60;

    private readonly OperationsRuleRunner _runner;
    private readonly TimeSpan _interval;
    private readonly Func<DateTimeOffset> _clock;

    public OperationsTimerLoop(
        OperationsRuleRunner runner,
        TimeSpan? interval = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _interval = interval ?? TimeSpan.FromSeconds(DefaultIntervalSeconds);
        if (_interval <= TimeSpan.Zero)
        {
            _interval = TimeSpan.FromSeconds(DefaultIntervalSeconds);
        }

        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public TimeSpan Interval => _interval;

    public static TimeSpan ResolveInterval(string? configured)
    {
        var seconds = DefaultIntervalSeconds;
        if (!string.IsNullOrWhiteSpace(configured)
            && int.TryParse(
                configured.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed))
        {
            seconds = Math.Clamp(parsed, MinIntervalSeconds, MaxIntervalSeconds);
        }

        return TimeSpan.FromSeconds(seconds);
    }

    public Task<int> TickAsync(CancellationToken cancellationToken = default) =>
        _runner.ProcessTimeTriggersOnceAsync(_clock(), cancellationToken);

    public async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // A transient storage failure must not stop the timer loop; the
                // next tick re-reads durable due rows.
            }

            try
            {
                await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
