using System.Text.RegularExpressions;
using StoryForge.Core.Artifacts;

namespace StoryForge.ShortDrama.Exports;

/// <summary>Output format for one deterministic export.</summary>
public enum ExportFormat
{
    Markdown = 0,
    Fountain,
}

/// <summary>One credited contributor. Credits are production metadata, not provenance.</summary>
public sealed record ExportCredit
{
    public const int MaxRoleLength = 80;
    public const int MaxNameLength = 200;

    public required string Role { get; init; }

    public required string Name { get; init; }

    /// <summary>Creates and validates one credit.</summary>
    public static ExportCredit Create(string role, string name) =>
        new() { Role = Required(role, "role"), Name = Required(name, "name") };

    internal void Validate(string parameter)
    {
        _ = Required(Role, $"{parameter}.role");
        _ = Required(Name, $"{parameter}.name");
    }

    private static string Required(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Credit {field} is required.", field);
        }

        var trimmed = value.Trim();
        var limit = field.EndsWith("role", StringComparison.Ordinal)
            ? MaxRoleLength
            : MaxNameLength;
        if (trimmed.Length > limit)
        {
            throw new ArgumentException(
                $"Credit {field} must be at most {limit} characters.", field);
        }

        if (trimmed.Contains('\n', StringComparison.Ordinal)
            || trimmed.Contains('\r', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Credit {field} must be one line.", field);
        }

        return trimmed;
    }
}

/// <summary>
/// Project-level production credits. Missing optional credits are an empty list,
/// never a reason an export fails, and they never replace model/tool provenance.
/// </summary>
public sealed record ProjectCredits
{
    public IReadOnlyList<ExportCredit> Entries { get; init; } = Array.Empty<ExportCredit>();

    /// <summary>Whether the export ends with a full rolling-credit block.</summary>
    public bool RollingCredits { get; init; }

    public bool IsEmpty => Entries.Count == 0;

    public static ProjectCredits Create(
        IEnumerable<ExportCredit>? entries = null,
        bool rollingCredits = false) =>
        new()
        {
            Entries = (entries ?? Array.Empty<ExportCredit>()).ToArray(),
            RollingCredits = rollingCredits,
        };

    internal void Validate(string parameter = "credits")
    {
        ArgumentNullException.ThrowIfNull(Entries, parameter);
        for (var index = 0; index < Entries.Count; index++)
        {
            if (Entries[index] is null)
            {
                throw new ArgumentException(
                    $"Credit {index} is required.", parameter);
            }

            Entries[index].Validate($"{parameter}[{index}]");
        }
    }
}

/// <summary>
/// A named destination/format profile. Validation happens before export so a
/// profile cannot quietly produce a document for the wrong destination.
/// </summary>
public sealed record ExportProfile
{
    public const int MaxNameLength = 64;
    public const int MaxMarkerLength = 200;

    private static readonly Regex NamePattern = new(
        "^[a-z0-9][a-z0-9-]*$",
        RegexOptions.CultureInvariant);

    public required string Name { get; init; }

    public ExportFormat Format { get; init; } = ExportFormat.Markdown;

    /// <summary>Destination name such as <c>youtube</c> or <c>podcast</c>.</summary>
    public string? Platform { get; init; }

    public bool IncludeCredits { get; init; } = true;

    /// <summary>Optional destination insertion/ad marker placed before the body.</summary>
    public string? InsertionMarker { get; init; }

    public static ExportProfile Create(
        string name,
        ExportFormat format = ExportFormat.Markdown,
        string? platform = null,
        bool includeCredits = true,
        string? insertionMarker = null) =>
        new()
        {
            Name = name?.Trim() ?? string.Empty,
            Format = format,
            Platform = platform?.Trim(),
            IncludeCredits = includeCredits,
            InsertionMarker = insertionMarker?.Trim(),
        };

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new ArgumentException("Export profile name is required.", nameof(Name));
        }

        var name = Name.Trim();
        if (name.Length > MaxNameLength || !NamePattern.IsMatch(name))
        {
            throw new ArgumentException(
                $"Export profile name '{name}' must be a lowercase slug of at most "
                + $"{MaxNameLength} characters.",
                nameof(Name));
        }

        if (!string.Equals(Name, name, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Export profile name must not have surrounding whitespace.", nameof(Name));
        }

        if (Platform is not null)
        {
            if (string.IsNullOrWhiteSpace(Platform))
            {
                throw new ArgumentException(
                    "Export profile platform must be null or non-blank.", nameof(Platform));
            }

            if (Platform.Length > MaxNameLength)
            {
                throw new ArgumentException(
                    $"Export profile platform must be at most {MaxNameLength} characters.",
                    nameof(Platform));
            }
        }

        if (InsertionMarker is not null)
        {
            if (string.IsNullOrWhiteSpace(InsertionMarker))
            {
                throw new ArgumentException(
                    "Export profile insertion marker must be null or non-blank.",
                    nameof(InsertionMarker));
            }

            if (InsertionMarker.Length > MaxMarkerLength
                || InsertionMarker.Contains('\n', StringComparison.Ordinal)
                || InsertionMarker.Contains('\r', StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "Export profile insertion marker must be one line of at most "
                    + $"{MaxMarkerLength} characters.",
                    nameof(InsertionMarker));
            }
        }
    }
}

/// <summary>Built-in profiles plus project-defined profiles.</summary>
public static class ExportProfileCatalog
{
    public const string MarkdownName = "markdown";
    public const string FountainName = "fountain";

    public static IReadOnlyList<ExportProfile> BuiltIns { get; } = new[]
    {
        ExportProfile.Create(MarkdownName, ExportFormat.Markdown),
        ExportProfile.Create(FountainName, ExportFormat.Fountain),
    };

    /// <summary>Resolves a profile name, defaulting to Markdown.</summary>
    /// <exception cref="InvalidDataException">The name is unknown or a custom profile is invalid.</exception>
    public static ExportProfile Resolve(
        string? name,
        IReadOnlyList<ExportProfile>? custom = null)
    {
        var requested = string.IsNullOrWhiteSpace(name) ? MarkdownName : name.Trim();
        var profiles = Merge(custom);
        return profiles.TryGetValue(requested, out var profile)
            ? profile
            : throw new InvalidDataException(
                $"Unknown export profile '{requested}'. Available profiles: "
                + $"{string.Join(", ", profiles.Keys.Order(StringComparer.Ordinal))}.");
    }

    /// <summary>Every built-in and custom profile keyed by name.</summary>
    public static IReadOnlyDictionary<string, ExportProfile> Merge(
        IReadOnlyList<ExportProfile>? custom)
    {
        var merged = BuiltIns.ToDictionary(profile => profile.Name, StringComparer.Ordinal);
        if (custom is null)
        {
            return merged;
        }

        foreach (var profile in custom)
        {
            ArgumentNullException.ThrowIfNull(profile);
            profile.Validate();
            if (merged.ContainsKey(profile.Name))
            {
                throw new InvalidDataException(
                    $"Export profile '{profile.Name}' is built in and cannot be redefined.");
            }

            merged.Add(profile.Name, profile);
        }

        return merged;
    }
}

/// <summary>The project-local export configuration file.</summary>
public sealed record ProjectExportSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public ProjectCredits Credits { get; init; } = new();

    public IReadOnlyList<ExportProfile> Profiles { get; init; } = Array.Empty<ExportProfile>();

    public static ProjectExportSettings Empty => new();

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Credits);
        ArgumentNullException.ThrowIfNull(Profiles);
        Credits.Validate();
        _ = ExportProfileCatalog.Merge(Profiles);

        foreach (var profile in Profiles)
        {
            if (string.Equals(profile.Name, ExportProfileCatalog.MarkdownName, StringComparison.Ordinal)
                || string.Equals(profile.Name, ExportProfileCatalog.FountainName, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Export profile '{profile.Name}' is built in and cannot be redefined.");
            }
        }
    }
}

/// <summary>Approved episode metadata included in one exported document.</summary>
public sealed record EpisodeExportMetadata
{
    public required string ProjectId { get; init; }

    public required string ProjectTitle { get; init; }

    public required string EpisodeId { get; init; }

    public required string EpisodeTitle { get; init; }

    public string? SeasonId { get; init; }

    public string? SeasonTitle { get; init; }

    public int? EpisodePosition { get; init; }

    public required ArtifactRef Artifact { get; init; }

    public string? ContentHash { get; init; }

    public required ProjectCredits Credits { get; init; }

    public required ExportProfile Profile { get; init; }

    public required DateTimeOffset ExportedAt { get; init; }
}

/// <summary>One rendered export plus the path the caller should write it to.</summary>
public sealed record ExportedDocument(
    string Text,
    ExportFormat Format,
    int EpisodeCount);
