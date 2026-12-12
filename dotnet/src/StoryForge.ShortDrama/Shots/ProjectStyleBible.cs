using System.Globalization;
using System.Text;
using StoryForge.Core.Artifacts;

namespace StoryForge.ShortDrama.Shots;

/// <summary>One optional character reference image from the style bible.</summary>
public sealed record CharacterReference
{
    /// <summary>Character the reference depicts.</summary>
    public required string CharacterId { get; init; }

    /// <summary>Project-relative path of the reference image.</summary>
    public required string ImagePath { get; init; }

    /// <summary>What the reference establishes, such as face or wardrobe.</summary>
    public string? Description { get; init; }
}

/// <summary>
/// The visual rules every still in a project follows. The bible is stored with
/// the project and hashed into each shot prompt, so a prompt can be checked
/// against the exact style it was written from.
/// </summary>
public sealed record ProjectStyleBible
{
    /// <summary>Overall look, such as "muted 35mm film".</summary>
    public required string VisualStyle { get; init; }

    /// <summary>Colour palette the images should stay within.</summary>
    public required string Palette { get; init; }

    /// <summary>Period the production design follows.</summary>
    public required string Era { get; init; }

    /// <summary>Frame shape as <c>width:height</c>, such as <c>16:9</c>.</summary>
    public required string AspectRatio { get; init; }

    /// <summary>Optional reference image per character.</summary>
    public IReadOnlyList<CharacterReference> CharacterReferences { get; init; } =
        Array.Empty<CharacterReference>();

    /// <summary>The reference for one character, or <see langword="null"/>.</summary>
    public CharacterReference? ReferenceFor(string characterId) =>
        CharacterReferences.FirstOrDefault(reference =>
            string.Equals(reference.CharacterId, characterId, StringComparison.Ordinal));

    /// <summary>Width and height parsed from <see cref="AspectRatio"/>.</summary>
    public (int Width, int Height) AspectRatioParts()
    {
        var parts = AspectRatio.Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height)
            || width < 1
            || height < 1)
        {
            throw new InvalidDataException(
                $"Aspect ratio '{AspectRatio}' must be two positive integers, such as '16:9'.");
        }

        return (width, height);
    }

    /// <summary>Validates every field and reference.</summary>
    /// <exception cref="InvalidDataException">A field is blank or a reference is unusable.</exception>
    public void Validate()
    {
        RequireText(VisualStyle, "visual style");
        RequireText(Palette, "palette");
        RequireText(Era, "era");
        _ = AspectRatioParts();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in CharacterReferences)
        {
            if (reference is null)
            {
                throw new InvalidDataException("A style-bible reference is missing.");
            }

            RequireText(reference.CharacterId, "reference character id");
            RequireText(reference.ImagePath, "reference image path");
            if (!seen.Add(reference.CharacterId))
            {
                throw new InvalidDataException(
                    $"The style bible names character '{reference.CharacterId}' more than once.");
            }

            if (Path.IsPathRooted(reference.ImagePath))
            {
                throw new InvalidDataException(
                    $"Reference image '{reference.ImagePath}' must be a project-relative path.");
            }

            if (reference.ImagePath.Split(
                    new[] { '/', '\\' },
                    StringSplitOptions.RemoveEmptyEntries)
                .Any(segment => segment == ".."))
            {
                throw new InvalidDataException(
                    $"Reference image '{reference.ImagePath}' escapes the project directory.");
            }
        }
    }

    /// <summary>
    /// Canonical text hashed into prompts. References are sorted by character id
    /// so the hash does not depend on how the bible was assembled.
    /// </summary>
    public string CanonicalText()
    {
        var text = new StringBuilder()
            .Append("visualStyle\t").Append(VisualStyle).Append('\n')
            .Append("palette\t").Append(Palette).Append('\n')
            .Append("era\t").Append(Era).Append('\n')
            .Append("aspectRatio\t").Append(AspectRatio).Append('\n');

        foreach (var reference in CharacterReferences
            .OrderBy(item => item.CharacterId, StringComparer.Ordinal))
        {
            text.Append("reference\t")
                .Append(reference.CharacterId).Append('\t')
                .Append(reference.ImagePath).Append('\t')
                .Append(reference.Description ?? string.Empty).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>SHA-256 of <see cref="CanonicalText"/>.</summary>
    public string Hash() => ArtifactContentHash.OfText(CanonicalText());

    private static void RequireText(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"The style bible needs a {field}.");
        }
    }
}
