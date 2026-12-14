using StoryForge.Core.Projects;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.App.Web.Projects;

/// <summary>
/// Runs one bounded model judgment to a deadline inside the runtime timeout and
/// reads the latest stored judgment. A timeout answers 504 rather than 502 and
/// stores nothing, so no partial success is recorded.
/// </summary>
internal sealed class QaJudgments
{
    private readonly WorkflowRunStore _store;
    private readonly IProjectStore _projects;
    private readonly IQaJudge _judge;
    private readonly QaSummary _summary;
    private readonly TimeSpan _deadline;

    /// <param name="runtimeTimeout">
    /// The runtime timeout. Each judgment runs to a deadline 250 ms inside it
    /// (half of it at or below 500 ms), so a slow runtime answers 504 rather
    /// than 502.
    /// </param>
    public QaJudgments(
        WorkflowRunStore store,
        IProjectStore projects,
        IQaJudge judge,
        QaSummary summary,
        TimeSpan runtimeTimeout)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(judge);
        ArgumentNullException.ThrowIfNull(summary);
        _store = store;
        _projects = projects;
        _judge = judge;
        _summary = summary;
        _deadline = JudgeTimeout(runtimeTimeout);
    }

    /// <summary>
    /// Runs one bounded model judgment to the deadline from
    /// <see cref="JudgeTimeout"/>. A timeout answers 504 rather than 502 and
    /// stores nothing, so no partial success is recorded.
    /// </summary>
    public async Task<QaJudgmentDto?> JudgeAsync(
        string projectId,
        QaJudgmentRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var summary = _summary.Summarize(projectId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_deadline != Timeout.InfiniteTimeSpan)
        {
            timeout.CancelAfter(_deadline);
        }
        try
        {
            var result = await _judge.JudgeAsync(projectId, summary, request.Model, timeout.Token)
                .ConfigureAwait(false);
            var stored = _store.AddQaJudgment(
                projectId,
                result.Model,
                result.Result);
            return new QaJudgmentDto(
                stored.JudgmentId,
                projectId,
                stored.Model,
                stored.Result,
                stored.CreatedAt);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new QaJudgeTimeoutException(
                "The model judgment did not finish inside its time limit.");
        }
    }

    /// <summary>The latest stored judgment for a project, or null when there is none.</summary>
    public QaJudgmentDto? LatestJudgment(string projectId) =>
        _store.LatestQaJudgment(projectId) is { } judgment
            ? new QaJudgmentDto(
                judgment.JudgmentId,
                judgment.ProjectId,
                judgment.Model,
                judgment.Result,
                judgment.CreatedAt)
            : null;

    /// <summary>
    /// Derives the deadline for one judgment from the runtime timeout. The
    /// deadline sits 250 ms inside that timeout (half of it at or below
    /// 500 ms), so a slow runtime answers 504 instead of 502. An infinite
    /// runtime timeout stays infinite.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The timeout is zero or negative and not infinite.
    /// </exception>
    internal static TimeSpan JudgeTimeout(TimeSpan runtimeTimeout)
    {
        if (runtimeTimeout == Timeout.InfiniteTimeSpan)
        {
            return Timeout.InfiniteTimeSpan;
        }

        if (runtimeTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(runtimeTimeout));
        }

        // Never return zero for a tiny but valid timeout; the deadline must
        // stay positive.
        var deadline = runtimeTimeout > TimeSpan.FromMilliseconds(500)
            ? runtimeTimeout - TimeSpan.FromMilliseconds(250)
            : runtimeTimeout / 2;
        return deadline > TimeSpan.Zero ? deadline : TimeSpan.FromTicks(1);
    }
}
