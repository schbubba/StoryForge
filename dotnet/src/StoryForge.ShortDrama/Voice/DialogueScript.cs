using System.Globalization;
using System.Text.RegularExpressions;

namespace StoryForge.ShortDrama.Voice;

/// <summary>One spoken line with a stable id derived from its scene and position.</summary>
public sealed record DialogueLine(
    string Id,
    string SceneId,
    string CharacterId,
    string Text,
    int Ordinal);

/// <summary>A speaker line that could not be parsed, kept so its id is reported.</summary>
public sealed record DialogueParseError(
    string LineId,
    string SceneId,
    string Speaker,
    string Text,
    string Message);

/// <summary>Every spoken line in one scene, plus the lines that failed to parse.</summary>
public sealed record DialogueScript(
    string SceneId,
    IReadOnlyList<DialogueLine> Lines,
    IReadOnlyList<DialogueParseError> Errors);

/// <summary>
/// Extracts dialogue from a generated scene. A spoken line starts with a
/// character label followed by a colon, for example <c>mara: We should go.</c>;
/// the label is matched case-insensitively against the characters the scene plan
/// says are present. A label that names nobody in the scene is reported instead
/// of being dropped, so a speaking character can never be silently unvoiced.
/// </summary>
public static partial class DialogueScriptParser
{
    [GeneratedRegex(
        @"^(?<speaker>[A-Za-z][A-Za-z0-9 ._'\-]{0,63}):[ \t]+(?<line>\S.*)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex SpeakerLine();

    /// <summary>
    /// Parses one scene's dialogue. A speaker label that names nobody in the
    /// scene becomes a typed per-line error; every other line is still returned,
    /// so one bad label cannot block the rest of the scene.
    /// </summary>
    public static DialogueScript Extract(
        string sceneId,
        string text,
        IReadOnlyCollection<string> characterIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sceneId);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(characterIds);

        var present = characterIds.ToHashSet(StringComparer.Ordinal);
        var lines = new List<DialogueLine>();
        var errors = new List<DialogueParseError>();
        var ordinal = 0;

        foreach (var raw in text.Split('\n'))
        {
            var match = SpeakerLine().Match(raw.TrimEnd('\r'));
            if (!match.Success)
            {
                continue;
            }

            ordinal++;
            var id = string.Create(
                CultureInfo.InvariantCulture,
                $"{sceneId}:line-{ordinal:00}");
            var label = match.Groups["speaker"].Value;
            var speaker = Normalize(label);
            var spoken = match.Groups["line"].Value.Trim();
            if (!present.Contains(speaker))
            {
                errors.Add(new DialogueParseError(
                    id,
                    sceneId,
                    speaker,
                    spoken,
                    $"Dialogue line '{id}' names speaker '{label}', who is not "
                    + $"present in scene '{sceneId}'."));
                continue;
            }

            lines.Add(new DialogueLine(id, sceneId, speaker, spoken, ordinal));
        }

        return new DialogueScript(sceneId, lines, errors);
    }

    /// <summary>Normalizes a speaker label to the character-id form.</summary>
    public static string Normalize(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        var buffer = new System.Text.StringBuilder(label.Length);
        foreach (var character in label.Trim())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                buffer.Append(char.ToLowerInvariant(character));
            }
            else if (character is ' ' or '_' or '-')
            {
                buffer.Append('-');
            }
        }

        return buffer.ToString().Trim('-');
    }
}
