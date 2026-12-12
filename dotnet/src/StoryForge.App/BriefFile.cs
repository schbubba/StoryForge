using System.Text;
using System.Text.Json;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.App;

/// <summary>Reads an <see cref="EpisodeBrief"/> from a JSON file.</summary>
/// <remarks>
/// The file is the author's input, so property names are case-insensitive and
/// comments and trailing commas are tolerated. Unknown properties are ignored;
/// missing or invalid values are rejected by <see cref="EpisodeBrief.Create"/>.
/// </remarks>
public static class BriefFile
{
    /// <summary>
    /// Largest brief file the reader accepts. A brief is prose plus a little
    /// structure, far below this, so the cap bounds memory without refusing a
    /// real file.
    /// </summary>
    public const int MaxBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static async Task<EpisodeBrief> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        return Parse(await ReadTextAsync(path, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Reads a brief file as text, rejecting one larger than <see cref="MaxBytes"/>.
    /// UTF-8 (with or without a BOM) and UTF-16 in either byte order are accepted,
    /// matching what a whole-file read used to detect.
    /// </summary>
    /// <exception cref="ArgumentException">The file is larger than the limit.</exception>
    public static async Task<string> ReadTextAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // Read a bounded amount before validation: the file is the author's input
        // and may point at something huge or shared.
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream
            .ReadAsync(chunk, cancellationToken)
            .ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                throw new ArgumentException(
                    $"The brief file '{path}' is larger than the 1 MiB limit; "
                    + "shorten the brief or split it.",
                    nameof(path));
            }

            buffer.Write(chunk, 0, read);
        }

        return Decode(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3
            && bytes[0] == 0xEF
            && bytes[1] == 0xBB
            && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return new UnicodeEncoding(bigEndian: false, byteOrderMark: false)
                .GetString(bytes[2..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return new UnicodeEncoding(bigEndian: true, byteOrderMark: false)
                .GetString(bytes[2..]);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    public static EpisodeBrief Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        var document = JsonSerializer.Deserialize<BriefDocument>(json, Options)
            ?? throw new ArgumentException("The brief file is empty.", nameof(json));

        var length = document.TargetMinutes is null && document.TargetWords is null
            ? null
            : new EpisodeLength(document.TargetMinutes, document.TargetWords);

        return EpisodeBrief.Create(
            document.Title ?? string.Empty,
            document.Premise ?? string.Empty,
            document.Tone,
            length,
            document.Constraints,
            ParseCast(document.Cast),
            document.BannedTerms,
            document.RequiredMentions,
            document.MaxScenes);
    }

    private static CastMember[]? ParseCast(IReadOnlyList<CastDocument?>? cast)
    {
        if (cast is null)
        {
            return null;
        }

        var members = new CastMember[cast.Count];
        for (var index = 0; index < cast.Count; index++)
        {
            var member = cast[index]
                ?? throw new ArgumentException($"Cast member {index + 1} must be an object.", "json");
            members[index] = CastMember.Create(
                member.Name ?? string.Empty,
                member.Role,
                member.Description);
        }

        return members;
    }
}

/// <summary>JSON shape of a brief file; mapped to the validated domain type.</summary>
internal sealed record BriefDocument(
    string? Title,
    string? Premise,
    string? Tone,
    int? TargetMinutes,
    int? TargetWords,
    IReadOnlyList<string>? Constraints,
    IReadOnlyList<CastDocument?>? Cast,
    IReadOnlyList<string>? BannedTerms,
    IReadOnlyList<string>? RequiredMentions,
    int? MaxScenes);

/// <summary>JSON shape of one cast entry.</summary>
internal sealed record CastDocument(
    string? Name,
    string? Role,
    string? Description);
