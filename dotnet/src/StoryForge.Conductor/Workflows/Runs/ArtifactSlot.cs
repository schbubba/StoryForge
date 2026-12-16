using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>One binary artifact reference found in a successful step output.</summary>
public sealed record BinaryOutputReference(
    string DisplayPath,
    string Slot,
    string ArtifactId,
    string Sha256,
    string MediaType,
    long ByteLength);

/// <summary>
/// Finds binary artifact references inside a successful step output and gives
/// each one a stable slot segment for its project artifact family.
/// </summary>
public static class ArtifactSlot
{
    /// <summary>Collects every valid binary reference in stable output order.</summary>
    public static IReadOnlyList<BinaryOutputReference> FindBinaryArtifacts(
        IReadOnlyDictionary<string, JsonNode?> outputs)
    {
        var found = new List<BinaryOutputReference>();
        var usedTop = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in outputs.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            var segment = UniqueSegment(pair.Key, usedTop);
            WalkOutput(pair.Value, pair.Key, segment, pair.Key, isRoot: true, found);
        }

        return found;
    }

    internal static string NormalizeMediaType(string mediaType) =>
        mediaType.Split(';')[0].Trim().ToLowerInvariant();

    internal static bool IsValidMediaType(string mediaType)
    {
        if (string.IsNullOrEmpty(mediaType) || mediaType.Length > 128)
        {
            return false;
        }

        var slash = mediaType.IndexOf('/');
        if (slash <= 0 || slash == mediaType.Length - 1
            || mediaType.IndexOf('/', slash + 1) >= 0)
        {
            return false;
        }

        return mediaType.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '/' or '!' or '#' or '$' or '&' or '^' or '_' or '.' or '+' or '-');
    }

    private static void WalkOutput(
        JsonNode? node,
        string displayPath,
        string slotPath,
        string rootName,
        bool isRoot,
        List<BinaryOutputReference> found)
    {
        if (node is JsonObject candidate && LooksLikeArtifactReference(candidate))
        {
            if (TryReadArtifactReference(
                    candidate,
                    out var artifactId,
                    out var sha256,
                    out var mediaType,
                    out var byteLength)
                && ShouldIngestBinary(mediaType))
            {
                found.Add(new BinaryOutputReference(
                    displayPath,
                    slotPath,
                    artifactId,
                    sha256,
                    mediaType,
                    byteLength));
            }

            return;
        }

        if (node is JsonObject childObject)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in childObject.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                var skipRedundantRoot = isRoot
                    && string.Equals(pair.Key, rootName, StringComparison.Ordinal);
                var nextSlot = skipRedundantRoot
                    ? slotPath
                    : $"{slotPath}:{UniqueSegment(pair.Key, used)}";
                WalkOutput(
                    pair.Value,
                    $"{displayPath}.{pair.Key}",
                    nextSlot,
                    rootName,
                    isRoot: false,
                    found);
            }

            return;
        }

        if (node is JsonArray array)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < array.Count; index++)
            {
                var item = array[index];
                var label = item is JsonObject itemObject
                    && TryString(itemObject, "id", out var id)
                    ? id
                    : index.ToString(CultureInfo.InvariantCulture);
                var segment = UniqueSegment(label, used);
                WalkOutput(
                    item,
                    $"{displayPath}[{index}]",
                    $"{slotPath}:{segment}",
                    rootName,
                    isRoot: false,
                    found);
            }
        }
    }

    private static bool LooksLikeArtifactReference(JsonObject value) =>
        value.ContainsKey("artifactId")
        && value.ContainsKey("sha256")
        && value.ContainsKey("mediaType")
        && value.ContainsKey("byteLength");

    private static bool TryReadArtifactReference(
        JsonObject value,
        out string artifactId,
        out string sha256,
        out string mediaType,
        out long byteLength)
    {
        artifactId = string.Empty;
        sha256 = string.Empty;
        mediaType = string.Empty;
        byteLength = 0;
        if (!TryString(value, "artifactId", out var id)
            || id.Length != 64
            || !id.All(IsLowerHex)
            || !TryString(value, "sha256", out var hash)
            || hash.Length != 64
            || !hash.All(IsLowerHex)
            || !TryString(value, "mediaType", out var type)
            || !value.TryGetPropertyValue("byteLength", out var lengthNode)
            || lengthNode is null
            || !TryLong(lengthNode, out var length)
            || length <= 0)
        {
            return false;
        }

        artifactId = id;
        sha256 = hash;
        mediaType = type;
        byteLength = length;
        return true;
    }

    private static bool TryString(JsonObject value, string name, out string result)
    {
        result = string.Empty;
        if (!value.TryGetPropertyValue(name, out var node)
            || node is not JsonValue json
            || !json.TryGetValue<string>(out var text)
            || string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        result = text;
        return true;
    }

    private static bool TryLong(JsonNode node, out long result)
    {
        if (node is JsonValue json)
        {
            if (json.TryGetValue<long>(out result))
            {
                return true;
            }

            if (json.TryGetValue<int>(out var small))
            {
                result = small;
                return true;
            }

            if (json.TryGetValue<JsonElement>(out var element)
                && element.ValueKind == JsonValueKind.Number
                && element.TryGetInt64(out result))
            {
                return true;
            }
        }

        result = 0;
        return false;
    }

    private static bool ShouldIngestBinary(string mediaType)
    {
        var normalized = NormalizeMediaType(mediaType);
        return !(normalized == "application/json"
            || normalized.EndsWith("+json", StringComparison.Ordinal)
            || normalized.StartsWith("text/", StringComparison.Ordinal));
    }

    private static bool IsLowerHex(char character) =>
        character is >= '0' and <= '9' or >= 'a' and <= 'f';

    private static string UniqueSegment(string value, HashSet<string> used)
    {
        var builder = new StringBuilder();
        foreach (var character in value.Trim())
        {
            builder.Append(
                char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.'
                    ? character
                    : '_');
        }

        var baseSegment = builder.ToString().Trim('_');
        if (baseSegment.Length == 0)
        {
            baseSegment = "item";
        }

        if (baseSegment.Length > 64)
        {
            baseSegment = baseSegment[..64];
        }

        var segment = baseSegment;
        var suffix = 2;
        while (!used.Add(segment))
        {
            segment = $"{baseSegment}-{suffix}";
            suffix++;
        }

        return segment;
    }
}
