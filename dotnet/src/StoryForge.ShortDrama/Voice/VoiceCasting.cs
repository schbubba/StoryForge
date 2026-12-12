using System.Globalization;
using System.Text;
using StoryForge.Core.Artifacts;

namespace StoryForge.ShortDrama.Voice;

/// <summary>One character's chosen voice and delivery.</summary>
public sealed record VoiceCastEntry
{
    /// <summary>Story-bible character the voice belongs to.</summary>
    public required string CharacterId { get; init; }

    /// <summary>Media engine id, such as <c>kokoro</c> or <c>fake-speech</c>.</summary>
    public required string Engine { get; init; }

    /// <summary>Engine-specific voice id, such as <c>af_heart</c>.</summary>
    public required string VoiceId { get; init; }

    /// <summary>Speaking rate multiplier; 1.0 is the engine default.</summary>
    public double Rate { get; init; } = 1.0;

    /// <summary>
    /// Pitch shift in semitones; 0 is the engine default. Kokoro shifts pitch by
    /// resampling, so its rendered duration scales with the shift; the manifest
    /// records the duration the engine actually returned.
    /// </summary>
    public double Pitch { get; init; }

    /// <summary>RMS level each rendered line is normalized to, in dBFS.</summary>
    public double LoudnessDbfs { get; init; } = -18.0;
}

/// <summary>
/// A project's casting map: exactly one voice per character, stored with the
/// project and hashed so a rendered line can be tied to the cast it used.
/// </summary>
public sealed record VoiceCastingMap
{
    /// <summary>Largest accepted number of cast voices.</summary>
    public const int MaxVoices = 200;

    /// <summary>One entry per cast character, in stable character-id order.</summary>
    public IReadOnlyList<VoiceCastEntry> Voices { get; init; } = Array.Empty<VoiceCastEntry>();

    /// <summary>Creates a validated map.</summary>
    /// <exception cref="InvalidDataException">
    /// An entry is unusable, a character appears twice, or the map is too large.
    /// </exception>
    public static VoiceCastingMap Create(IEnumerable<VoiceCastEntry> voices)
    {
        ArgumentNullException.ThrowIfNull(voices);

        var ordered = voices
            .Select(Validate)
            .OrderBy(entry => entry.CharacterId, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length > MaxVoices)
        {
            throw new InvalidDataException(
                $"A casting map holds at most {MaxVoices} voices; it has {ordered.Length}.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in ordered)
        {
            if (!seen.Add(entry.CharacterId))
            {
                throw new InvalidDataException(
                    $"Character '{entry.CharacterId}' is cast more than once.");
            }
        }

        return new VoiceCastingMap { Voices = ordered };
    }

    /// <summary>The cast entry for one character, or <see langword="null"/>.</summary>
    public VoiceCastEntry? For(string characterId) =>
        Voices.FirstOrDefault(entry =>
            string.Equals(entry.CharacterId, characterId, StringComparison.Ordinal));

    /// <summary>Canonical text hashed into each rendered line's provenance.</summary>
    public string CanonicalText()
    {
        var text = new StringBuilder();
        foreach (var entry in Voices.OrderBy(item => item.CharacterId, StringComparer.Ordinal))
        {
            text.Append("voice\t")
                .Append(entry.CharacterId).Append('\t')
                .Append(entry.Engine).Append('\t')
                .Append(entry.VoiceId).Append('\t')
                .Append(entry.Rate.ToString("0.###", CultureInfo.InvariantCulture)).Append('\t')
                .Append(entry.Pitch.ToString("0.###", CultureInfo.InvariantCulture)).Append('\t')
                .Append(entry.LoudnessDbfs.ToString("0.###", CultureInfo.InvariantCulture))
                .Append('\n');
        }

        return text.ToString();
    }

    /// <summary>SHA-256 of <see cref="CanonicalText"/>.</summary>
    public string Hash() => ArtifactContentHash.OfText(CanonicalText());

    private static VoiceCastEntry Validate(VoiceCastEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.CharacterId))
        {
            throw new InvalidDataException("A voice cast entry needs a character id.");
        }

        if (string.IsNullOrWhiteSpace(entry.Engine)
            || entry.Engine.Length > 64
            || !entry.Engine.All(character =>
                char.IsAsciiLetterOrDigit(character) || character == '-'))
        {
            throw new InvalidDataException(
                $"Character '{entry.CharacterId}' needs a lowercase engine id, such as 'kokoro'.");
        }

        if (string.IsNullOrWhiteSpace(entry.VoiceId) || entry.VoiceId.Length > 128)
        {
            throw new InvalidDataException(
                $"Character '{entry.CharacterId}' needs a voice id of at most 128 characters.");
        }

        if (entry.Rate is < 0.5 or > 2.0)
        {
            throw new InvalidDataException(
                $"Character '{entry.CharacterId}' has rate {entry.Rate}; it must be 0.5 to 2.0.");
        }

        if (entry.Pitch is < -12.0 or > 12.0)
        {
            throw new InvalidDataException(
                $"Character '{entry.CharacterId}' has pitch {entry.Pitch}; it must be -12 to 12.");
        }

        if (entry.LoudnessDbfs is < -40.0 or > -5.0)
        {
            throw new InvalidDataException(
                $"Character '{entry.CharacterId}' has loudness {entry.LoudnessDbfs}; "
                + "it must be -40 to -5 dBFS.");
        }

        return entry with
        {
            CharacterId = entry.CharacterId.Trim(),
            Engine = entry.Engine.Trim(),
            VoiceId = entry.VoiceId.Trim(),
        };
    }
}
