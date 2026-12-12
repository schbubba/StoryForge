namespace StoryForge.ShortDrama.Revisions;

/// <summary>
/// The single transition policy for revision decisions. Status is derived from
/// the append-only decision log; callers use the same rules when recording one.
/// </summary>
public static class RevisionDecisionPolicy
{
    public static bool CanApply(RevisionStatus current, RevisionDecisionKind decision) =>
        current switch
        {
            RevisionStatus.Generated => decision is RevisionDecisionKind.Accepted
                or RevisionDecisionKind.Rejected,
            RevisionStatus.Accepted => decision == RevisionDecisionKind.RolledBack,
            _ => false,
        };

    public static RevisionStatus Apply(
        RevisionStatus current,
        RevisionDecisionKind decision)
    {
        if (!CanApply(current, decision))
        {
            throw new InvalidDataException(
                $"Revision is {current.ToString().ToLowerInvariant()} and cannot be "
                + $"{decision.ToString().ToLowerInvariant()}.");
        }

        return decision switch
        {
            RevisionDecisionKind.Accepted => RevisionStatus.Accepted,
            RevisionDecisionKind.Rejected => RevisionStatus.Rejected,
            RevisionDecisionKind.RolledBack => RevisionStatus.RolledBack,
            _ => throw new ArgumentOutOfRangeException(nameof(decision)),
        };
    }

    /// <summary>Replays a decision log, rejecting an impossible sequence.</summary>
    public static RevisionStatus StatusOf(IEnumerable<RevisionDecisionRecord> decisions)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        var status = RevisionStatus.Generated;
        foreach (var decision in decisions)
        {
            status = Apply(status, decision.Decision);
        }

        return status;
    }
}
