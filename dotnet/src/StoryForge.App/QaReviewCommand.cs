using StoryForge.App.Storage;
using StoryForge.ShortDrama.Qa;

namespace StoryForge.App;

/// <summary>Records and reads hash-bound human decisions for saved artifacts.</summary>
public sealed class QaReviewCommand
{
    private readonly QaTargetReader _targets;
    private readonly QaReviewStore _reviews;

    public QaReviewCommand(QaTargetReader targets, QaReviewStore reviews)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(reviews);
        _targets = targets;
        _reviews = reviews;
    }

    public async Task<int> ReviewAsync(
        DraftStore store,
        string id,
        string? sceneId,
        QaReviewDecision decision,
        string reviewer,
        string? notes,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var target = await _targets
            .LoadAsync(store, id, sceneId, cancellationToken)
            .ConfigureAwait(false);
        var stored = await _reviews
            .WriteAsync(
                target.Directory,
                target.ArtifactId,
                target.ContentHash,
                decision,
                reviewer,
                notes,
                cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync(
                $"review={stored.Path} artifact={stored.Review.ArtifactId} "
                + $"hash={stored.Review.ContentHash} "
                + $"status={Status(stored.Review.Decision)} "
                + $"revision-requested={Bool(stored.Review.RevisionRequested)} "
                + $"reviewer={stored.Review.Reviewer}")
            .ConfigureAwait(false);
        if (stored.Review.Notes is string reviewNotes)
        {
            await output.WriteLineAsync($"notes={reviewNotes}").ConfigureAwait(false);
        }

        return 0;
    }

    public async Task<int> StatusAsync(
        DraftStore store,
        string id,
        string? sceneId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var target = await _targets
            .LoadAsync(store, id, sceneId, cancellationToken)
            .ConfigureAwait(false);
        var state = await StateAsync(target, cancellationToken).ConfigureAwait(false);
        if (state.Review is null)
        {
            await output.WriteLineAsync(
                    $"artifact={target.ArtifactId} hash={target.ContentHash} "
                    + "status=pending current=false")
                .ConfigureAwait(false);
            return 0;
        }

        var status = state.IsCurrent ? Status(state.Decision!.Value) : "stale";
        await output.WriteLineAsync(
                $"artifact={target.ArtifactId} hash={target.ContentHash} "
                + $"status={status} "
                + (state.IsCurrent ? string.Empty : $"previous={Status(state.Decision!.Value)} ")
                + $"current={Bool(state.IsCurrent)} "
                + $"revision-requested={Bool(state.Review.RevisionRequested)} "
                + $"reviewer={state.Review.Reviewer} "
                + $"reviewed-hash={state.Review.ContentHash} "
                + $"decided={state.Review.DecidedAt:O}")
            .ConfigureAwait(false);
        if (state.Review.Notes is string notes)
        {
            await output.WriteLineAsync($"notes={notes}").ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Returns 0 only for an approval of the current content hash.</summary>
    public async Task<int> GateAsync(
        DraftStore store,
        string id,
        string? sceneId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(output);

        var target = await _targets
            .LoadAsync(store, id, sceneId, cancellationToken)
            .ConfigureAwait(false);
        var state = await StateAsync(target, cancellationToken).ConfigureAwait(false);
        if (state.IsApproved)
        {
            await output.WriteLineAsync(
                    $"artifact={target.ArtifactId} hash={target.ContentHash} gate=approved")
                .ConfigureAwait(false);
            return 0;
        }

        var reason = state.Review is null
            ? "no review has been recorded"
            : state.IsCurrent
                ? $"the latest review is {Status(state.Decision!.Value)}"
                : "the latest review belongs to different content";
        await output.WriteLineAsync(
                $"artifact={target.ArtifactId} hash={target.ContentHash} "
                + $"gate=blocked reason={reason}")
            .ConfigureAwait(false);
        return 3;
    }

    private async Task<QaReviewState> StateAsync(
        QaTarget target,
        CancellationToken cancellationToken)
    {
        var current = await _reviews
            .ReadCurrentAsync(
                target.Directory, target.ArtifactId, target.ContentHash, cancellationToken)
            .ConfigureAwait(false);
        if (current is not null)
        {
            return new QaReviewState(
                target.ArtifactId,
                target.ContentHash,
                current.Review.Decision,
                current.Review,
                IsCurrent: true,
                IsApproved: current.Review.Decision == QaReviewDecision.Approved);
        }

        var latest = await _reviews
            .ReadLatestAsync(target.Directory, target.ArtifactId, cancellationToken)
            .ConfigureAwait(false);
        return new QaReviewState(
            target.ArtifactId,
            target.ContentHash,
            latest?.Review.Decision,
            latest?.Review,
            IsCurrent: false,
            IsApproved: false);
    }

    private static string Status(QaReviewDecision decision) => decision switch
    {
        QaReviewDecision.Approved => "approved",
        QaReviewDecision.Rejected => "rejected",
        QaReviewDecision.RevisionRequested => "revision-requested",
        _ => throw new ArgumentOutOfRangeException(nameof(decision)),
    };

    private static string Bool(bool value) => value ? "true" : "false";
}
