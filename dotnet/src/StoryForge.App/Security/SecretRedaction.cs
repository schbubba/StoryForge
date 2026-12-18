using StoryForge.Core.Diagnostics;

namespace StoryForge.App.Security;

/// <summary>
/// Host log and bundle redaction. Delegates to the shared Core diagnostics
/// implementation so C# and Python apply the same rules and fixtures.
/// </summary>
internal static class SecretRedaction
{
    public static string Redact(string text) => DiagnosticRedaction.Redact(text);
}
