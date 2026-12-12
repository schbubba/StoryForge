using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Sfx;

/// <summary>How a project is distributed, which decides which licences may be used.</summary>
public enum DistributionProfile
{
    Personal = 0,
    Commercial,
}

/// <summary>One curated sound effect and the terms it is used under.</summary>
public sealed record SoundEffectAsset
{
    public required string Id { get; init; }

    /// <summary>Where the file came from, such as a library name or URL.</summary>
    public required string Source { get; init; }

    /// <summary>SPDX-style licence name, such as CC0-1.0 or CC-BY-4.0.</summary>
    public required string Licence { get; init; }

    /// <summary>The exact credit line the licence requires.</summary>
    public string Attribution { get; init; } = string.Empty;

    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();

    /// <summary>Known length of the effect, used by the timeline.</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>Path relative to the project's <c>sfx/library/</c> directory.</summary>
    public required string Path { get; init; }

    /// <summary>Whether using the asset requires a visible credit.</summary>
    public bool RequiresAttribution => LicencePolicy.RequiresAttribution(Licence);

    /// <summary>Validates every field the manifest depends on.</summary>
    /// <exception cref="InvalidDataException">A field is missing or unusable.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            throw new InvalidDataException("A sound effect needs an id.");
        }

        if (Id.IndexOfAny(new[] { '/', '\\' }) >= 0)
        {
            throw new InvalidDataException(
                $"Sound effect id '{Id}' must be a single name without path separators.");
        }

        if (string.IsNullOrWhiteSpace(Source))
        {
            throw new InvalidDataException(
                $"Sound effect '{Id}' has no source; record where the file came from.");
        }

        if (string.IsNullOrWhiteSpace(Licence))
        {
            throw new InvalidDataException(
                $"Sound effect '{Id}' has no licence; record the terms it is used under.");
        }

        if (RequiresAttribution && string.IsNullOrWhiteSpace(Attribution))
        {
            throw new InvalidDataException(
                $"Sound effect '{Id}' uses licence '{Licence}', which requires attribution; "
                + "record the exact credit line in its attribution.");
        }

        if (DurationSeconds is <= 0)
        {
            throw new InvalidDataException(
                $"Sound effect '{Id}' has a duration of {DurationSeconds}; it must be positive.");
        }

        if (string.IsNullOrWhiteSpace(Path))
        {
            throw new InvalidDataException($"Sound effect '{Id}' has no library path.");
        }

        if (System.IO.Path.IsPathRooted(Path))
        {
            throw new InvalidDataException(
                $"Sound effect '{Id}' path '{Path}' must be relative to the project library.");
        }

        var segments = Path
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment == ".."))
        {
            throw new InvalidDataException(
                $"Sound effect '{Id}' path '{Path}' must stay inside the project library.");
        }
    }

    /// <summary>Canonical text used to hash the manifest revision.</summary>
    public string CanonicalText()
    {
        var text = new StringBuilder()
            .Append("id\t").Append(Id).Append('\n')
            .Append("source\t").Append(Source).Append('\n')
            .Append("licence\t").Append(Licence).Append('\n')
            .Append("attribution\t").Append(Attribution).Append('\n')
            .Append("tags\t").AppendJoin(",", Tags.Order(StringComparer.Ordinal)).Append('\n')
            .Append("duration\t").Append(DurationSeconds is double duration
                ? duration.ToString("0.###", CultureInfo.InvariantCulture)
                : string.Empty).Append('\n')
            .Append("path\t").Append(Path).Append('\n');
        return text.ToString();
    }
}

/// <summary>Licence rules for a distribution profile.</summary>
public static class LicencePolicy
{
    /// <summary>
    /// Non-public-domain licence names this policy accepts for commercial
    /// distribution: CC BY and CC BY-SA in the listed versions, plus names that
    /// state commercial or royalty-free use. A public-domain dedication is
    /// accepted through <see cref="IsPublicDomain"/>, so that rule has one owner.
    /// Anything else - including a typo, "All rights reserved", proprietary or
    /// evaluation-only terms, or a long form such as "Creative Commons
    /// Attribution 4.0" - is refused instead of being assumed permissive.
    /// Spaces and hyphens are equivalent, so "CC BY 4.0" matches "cc-by-4.0".
    /// </summary>
    private static readonly HashSet<string> CommercialLicences = new(StringComparer.Ordinal)
    {
        "cc-by-1.0", "cc-by-2.0", "cc-by-2.5", "cc-by-3.0", "cc-by-4.0",
        "cc-by-sa-1.0", "cc-by-sa-2.0", "cc-by-sa-2.5", "cc-by-sa-3.0",
        "cc-by-sa-4.0", "commercial", "royalty-free",
    };

    /// <summary>
    /// Whether the commercial profile accepts this licence. Only a public-domain
    /// dedication or a name on the allowlist passes; an unrecognised licence is
    /// not treated as permissive.
    /// </summary>
    private static bool PermitsCommercialUse(string licence)
    {
        ArgumentNullException.ThrowIfNull(licence);
        if (IsPublicDomain(licence))
        {
            return true;
        }

        var normalized = Regex.Replace(
            licence.Trim().ToLowerInvariant(), "\\s+", "-");
        return CommercialLicences.Contains(normalized);
    }

    /// <summary>
    /// Whether a licence requires a visible credit. Every licence except a
    /// public-domain dedication does, so a blank attribution is never enough.
    /// </summary>
    public static bool RequiresAttribution(string licence)
    {
        ArgumentNullException.ThrowIfNull(licence);
        return !IsPublicDomain(licence);
    }

    /// <summary>Whether a licence asks for no credit at all.</summary>
    public static bool IsPublicDomain(string licence)
    {
        ArgumentNullException.ThrowIfNull(licence);
        var normalized = licence.Trim().ToLowerInvariant();
        return normalized is "cc0" or "cc0-1.0" or "cc0 1.0" or "public-domain"
            or "public domain" or "unlicense";
    }

    /// <summary>
    /// Rejects an asset the profile may not use. The error names both the asset
    /// and its licence so the fix is unambiguous.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// A commercial project selected an asset whose licence is not on the
    /// commercial allowlist.
    /// </exception>
    public static void EnsureAllowed(SoundEffectAsset asset, DistributionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (profile == DistributionProfile.Commercial
            && !PermitsCommercialUse(asset.Licence))
        {
            throw new InvalidDataException(
                $"Sound effect '{asset.Id}' uses licence '{asset.Licence}', which does "
                + "not permit commercial distribution. Choose a commercially licensed "
                + "effect or change the distribution profile.");
        }
    }
}

/// <summary>One explicit effect marker resolved from a scene plan.</summary>
public sealed record SfxPlacement
{
    public required string Id { get; init; }

    public required string SceneId { get; init; }

    public required string EffectId { get; init; }

    /// <summary>Offset from the start of the scene, in seconds.</summary>
    public required double TimeSeconds { get; init; }

    public required double GainDb { get; init; }

    /// <summary>-1 is hard left, 1 is hard right.</summary>
    public required double Pan { get; init; }

    /// <summary>
    /// Requested length for a generated effect. A library effect uses its own
    /// recorded duration instead.
    /// </summary>
    public double? DurationSeconds { get; init; }

    public string CanonicalText()
    {
        var text = new StringBuilder()
            .Append("id\t").Append(Id).Append('\n')
            .Append("scene\t").Append(SceneId).Append('\n')
            .Append("effect\t").Append(EffectId).Append('\n')
            .Append("time\t").Append(
                TimeSeconds.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n')
            .Append("gain\t").Append(
                GainDb.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n')
            .Append("pan\t").Append(
                Pan.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n')
            .Append("duration\t").Append(DurationSeconds is double duration
                ? duration.ToString("0.###", CultureInfo.InvariantCulture)
                : string.Empty).Append('\n');
        return text.ToString();
    }
}

/// <summary>
/// A deterministic set of effect placements for one scene plan, bound to the
/// manifest revision it was planned against.
/// </summary>
public sealed record SfxPlan
{
    public required string ScenePlanHash { get; init; }

    public required string ManifestHash { get; init; }

    public required IReadOnlyList<SfxPlacement> Placements { get; init; }

    public IReadOnlyList<string> ScenesWithoutEffects { get; init; } = Array.Empty<string>();

    public string CanonicalText()
    {
        var text = new StringBuilder()
            .Append("scenePlan\t").Append(ScenePlanHash).Append('\n')
            .Append("manifest\t").Append(ManifestHash).Append('\n');
        foreach (var placement in Placements)
        {
            text.Append('\n').Append(placement.CanonicalText());
        }

        if (ScenesWithoutEffects.Count > 0)
        {
            text.Append("\nsilence\t")
                .AppendJoin(",", ScenesWithoutEffects)
                .Append('\n');
        }

        return text.ToString();
    }

    public string Hash() => ArtifactContentHash.OfText(CanonicalText());

    public string RenderMarkdown()
    {
        var text = new StringBuilder()
            .Append("# Sound effect plan\n\n")
            .Append("Scene plan hash: ").Append(ScenePlanHash).Append('\n')
            .Append("Manifest hash: ").Append(ManifestHash).Append('\n')
            .Append("Placements: ").Append(
                Placements.Count.ToString(CultureInfo.InvariantCulture)).Append('\n');

        foreach (var placement in Placements)
        {
            text.Append("\n## ").Append(placement.Id).Append('\n')
                .Append("- scene: ").Append(placement.SceneId).Append('\n')
                .Append("- effect: ").Append(placement.EffectId).Append('\n')
                .Append("- time: ").Append(
                    placement.TimeSeconds.ToString("0.###", CultureInfo.InvariantCulture))
                .Append(" s\n")
                .Append("- gain: ").Append(
                    placement.GainDb.ToString("0.###", CultureInfo.InvariantCulture))
                .Append(" dB\n")
                .Append("- pan: ").Append(
                    placement.Pan.ToString("0.###", CultureInfo.InvariantCulture))
                .Append('\n');
            if (placement.DurationSeconds is double duration)
            {
                text.Append("- duration: ").Append(
                    duration.ToString("0.###", CultureInfo.InvariantCulture)).Append(" s\n");
            }
        }

        if (ScenesWithoutEffects.Count > 0)
        {
            text.Append("\nScenes without effects: ")
                .AppendJoin(", ", ScenesWithoutEffects)
                .Append('\n');
        }

        return text.ToString().TrimEnd() + "\n";
    }
}

/// <summary>
/// Parses explicit <c>{sfx:id at 1.5 gain=-6 pan=0.2 duration=2}</c> markers from
/// scene text. Tokens may appear in any order, unknown or malformed tokens fail
/// closed, and a scene with no marker gets no effect; nothing is inferred.
/// </summary>
public static class SfxPlanBuilder
{
    private static readonly Regex IdPattern = new(
        "^[A-Za-z0-9._-]+$",
        RegexOptions.CultureInvariant);

    /// <summary>The hash that identifies a scene plan's content.</summary>
    public static string ScenePlanHash(EpisodeScenePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return ArtifactContentHash.OfText(plan.RenderMarkdown());
    }

    /// <summary>Builds the placements for every scene in plan order.</summary>
    /// <exception cref="InvalidDataException">
    /// The plan has no scenes, a marker is invalid, or a marker falls outside
    /// the scene it targets.
    /// </exception>
    public static SfxPlan Create(
        EpisodeScenePlan plan,
        string manifestHash,
        double wordsPerMinute = 150.0,
        double defaultSceneSeconds = 25.0)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestHash);
        if (wordsPerMinute is < 60 or > 300)
        {
            throw new InvalidDataException(
                $"Words per minute must be 60 to 300; it is {wordsPerMinute}.");
        }

        if (defaultSceneSeconds is < 1 or > 600)
        {
            throw new InvalidDataException(
                $"Default scene duration must be 1 to 600 seconds; it is {defaultSceneSeconds}.");
        }

        if (plan.Scenes.Count == 0)
        {
            throw new InvalidDataException("The scene plan has no scenes to place effects in.");
        }

        var placements = new List<SfxPlacement>();
        var silent = new List<string>();
        foreach (var scene in plan.Scenes)
        {
            var sceneSeconds = scene.TargetWords is int words && words > 0
                ? Math.Max(1.0, words / wordsPerMinute * 60.0)
                : defaultSceneSeconds;
            var found = 0;
            var text = string.Join(" ", new[] { scene.Objective }.Concat(scene.Beats));
            var searchFrom = 0;
            while (true)
            {
                var start = text.IndexOf("{sfx:", searchFrom, StringComparison.OrdinalIgnoreCase);
                if (start < 0)
                {
                    break;
                }

                var close = text.IndexOf('}', start);
                if (close < 0)
                {
                    throw Malformed(scene.Id, text[start..]);
                }

                var marker = ParseMarker(text[start..(close + 1)], scene.Id);
                found++;
                var id = $"sfx-{scene.Id}-{found.ToString("00", CultureInfo.InvariantCulture)}";
                if (marker.TimeSeconds < 0 || marker.TimeSeconds > sceneSeconds)
                {
                    throw new InvalidDataException(
                        $"Effect '{marker.EffectId}' in cue '{id}' starts at "
                        + $"{marker.TimeSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s, outside "
                        + $"scene '{scene.Id}' (0 to {sceneSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s).");
                }

                if (marker.GainDb is < -60 or > 12)
                {
                    throw new InvalidDataException(
                        $"Effect '{marker.EffectId}' in cue '{id}' has gain {marker.GainDb} dB; "
                        + "it must be -60 to 12 dB.");
                }

                if (marker.Pan is < -1 or > 1)
                {
                    throw new InvalidDataException(
                        $"Effect '{marker.EffectId}' in cue '{id}' has pan {marker.Pan}; "
                        + "it must be -1 to 1.");
                }

                if (marker.DurationSeconds is double duration && (duration < 0.1 || duration > 600))
                {
                    throw new InvalidDataException(
                        $"Effect '{marker.EffectId}' in cue '{id}' has duration {duration} s; "
                        + "it must be 0.1 to 600 s.");
                }

                placements.Add(new SfxPlacement
                {
                    Id = id,
                    SceneId = scene.Id,
                    EffectId = marker.EffectId,
                    TimeSeconds = marker.TimeSeconds,
                    GainDb = marker.GainDb,
                    Pan = marker.Pan,
                    DurationSeconds = marker.DurationSeconds,
                });
                searchFrom = close + 1;
            }

            if (found == 0)
            {
                silent.Add(scene.Id);
            }
        }

        return new SfxPlan
        {
            ScenePlanHash = ScenePlanHash(plan),
            ManifestHash = manifestHash,
            Placements = placements,
            ScenesWithoutEffects = silent,
        };
    }

    private static ParsedMarker ParseMarker(string raw, string sceneId)
    {
        var body = raw["{sfx:".Length..^1];
        var tokens = body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || !IdPattern.IsMatch(tokens[0]))
        {
            throw Malformed(sceneId, raw);
        }

        double? time = null;
        double? gain = null;
        double? pan = null;
        double? duration = null;
        for (var index = 1; index < tokens.Length; index++)
        {
            var token = tokens[index];
            if (string.Equals(token, "at", StringComparison.Ordinal))
            {
                if (time is not null
                    || ++index >= tokens.Length
                    || !TryNumber(tokens[index], out var value))
                {
                    throw Malformed(sceneId, raw);
                }

                time = value;
            }
            else if (TryParameter(token, "gain=", gain, out var gainValue))
            {
                gain = gainValue;
            }
            else if (TryParameter(token, "pan=", pan, out var panValue))
            {
                pan = panValue;
            }
            else if (TryParameter(token, "duration=", duration, out var durationValue))
            {
                duration = durationValue;
            }
            else
            {
                throw Malformed(sceneId, raw);
            }
        }

        return new ParsedMarker(
            tokens[0], time ?? 0.0, gain ?? 0.0, pan ?? 0.0, duration);
    }

    private static bool TryParameter(
        string token,
        string prefix,
        double? existing,
        out double value)
    {
        value = 0.0;
        return existing is null
            && token.StartsWith(prefix, StringComparison.Ordinal)
            && TryNumber(token[prefix.Length..], out value);
    }

    private static bool TryNumber(string value, out double parsed) =>
        double.TryParse(
            value,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out parsed);

    private static InvalidDataException Malformed(string sceneId, string raw)
    {
        var text = raw.Length > 120 ? raw[..120] + "..." : raw;
        return new InvalidDataException(
            $"Scene '{sceneId}' has a malformed sound-effect marker '{text}'; "
            + "use {sfx:<id> [at <seconds>] [gain=<dB>] [pan=<-1..1>] [duration=<seconds>]}.");
    }

    private sealed record ParsedMarker(
        string EffectId,
        double TimeSeconds,
        double GainDb,
        double Pan,
        double? DurationSeconds);
}
