using System.Globalization;

namespace StoryForge.App;

internal static class ArtifactReference
{
    public static string Format(string? artifactId, int? version) =>
        artifactId is null
            ? "-"
            : version is int value
                ? $"{artifactId}@v{value.ToString(CultureInfo.InvariantCulture)}"
                : artifactId;
}
