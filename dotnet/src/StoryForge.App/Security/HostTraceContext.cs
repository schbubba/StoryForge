namespace StoryForge.App.Security;

/// <summary>
/// Carries the current host request trace id through async calls. Background
/// work that does not start in a request uses its own fresh id.
/// </summary>
internal static class HostTraceContext
{
    private static readonly AsyncLocal<string?> CurrentValue = new();

    public static string? Current
    {
        get => CurrentValue.Value;
        set => CurrentValue.Value = value;
    }
}
