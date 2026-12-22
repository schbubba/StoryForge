namespace StoryForge.Operations;

/// <summary>Opaque operations identifiers with stable prefixes.</summary>
public static class OperationsIds
{
    public static string NewOperation() => New("op");

    public static string NewRecord() => New("rec");

    public static string NewParty() => New("pty");

    public static string NewCommitment() => New("cmt");

    public static string NewLink() => New("lnk");

    public static string NewTimelineEntry() => New("tl");

    private static string New(string prefix) =>
        $"{prefix}_{Guid.NewGuid():N}";
}
