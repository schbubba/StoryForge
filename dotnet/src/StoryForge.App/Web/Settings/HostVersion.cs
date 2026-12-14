using System.Reflection;

namespace StoryForge.App.Web.Settings;

/// <summary>The host's informational version, with the assembly version as a fallback.</summary>
internal static class HostVersion
{
    public static string Current { get; } = Read();

    private static string Read()
    {
        var assembly = typeof(HostVersion).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        return string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString() ?? "unknown"
            : informational;
    }
}
