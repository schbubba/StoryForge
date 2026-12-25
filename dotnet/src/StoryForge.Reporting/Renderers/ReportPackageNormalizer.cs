using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace StoryForge.Reporting.Renderers;

/// <summary>
/// Normalizes OOXML package container details that are not visible content:
/// random relationship ids, random core-properties part names, ZIP entry order
/// and ZIP timestamps. The normalized package is deterministic for the same
/// model, template, renderer and pinned library version.
/// </summary>
internal static class ReportPackageNormalizer
{
    private const string RelationshipNamespace =
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private const string CorePropertiesPrefix =
        "package/services/metadata/core-properties/";

    public static byte[] Normalize(
        byte[] bytes,
        DateTimeOffset timestamp,
        IReadOnlyList<string>? pictureDescriptions = null)
    {
        var entries = ReadEntries(bytes);
        var relationshipMaps = RewriteRelationships(entries, out var rewrittenRels);
        var renames = CorePropertiesRenames(entries);
        var normalized = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (path, content) in entries)
        {
            var newPath = renames.TryGetValue(path, out var renamed) ? renamed : path;
            var newContent = rewrittenRels.TryGetValue(path, out var relBytes)
                ? relBytes
                : content;

            if (!path.EndsWith(".rels", StringComparison.Ordinal))
            {
                var relationshipFile = RelationshipFileForSourcePart(path);
                if (relationshipFile is not null
                    && relationshipMaps.TryGetValue(relationshipFile, out var map))
                {
                    newContent = RewriteSourcePart(newContent, map);
                }
            }

            if (renames.Count > 0 && IsXmlPath(path))
            {
                newContent = RewriteRenamedPaths(newContent, renames);
            }

            normalized[newPath] = newContent;
        }

        if (pictureDescriptions is { Count: > 0 })
        {
            ApplyPictureDescriptions(normalized, pictureDescriptions);
        }

        return WriteDeterministicZip(normalized, timestamp);
    }

    private static void ApplyPictureDescriptions(
        IDictionary<string, byte[]> entries,
        IReadOnlyList<string> descriptions)
    {
        var drawingPaths = entries.Keys
            .Where(path => path.StartsWith("xl/drawings/drawing", StringComparison.Ordinal)
                && path.EndsWith(".xml", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var index = 0;
        foreach (var path in drawingPaths)
        {
            if (index >= descriptions.Count)
            {
                break;
            }

            var document = LoadXml(entries[path]);
            var changed = false;
            foreach (var element in document.Descendants()
                         .Where(item => item.Name.LocalName == "cNvPr")
                         .ToArray())
            {
                if (index >= descriptions.Count)
                {
                    break;
                }

                element.SetAttributeValue("descr", descriptions[index]);
                index++;
                changed = true;
            }

            if (changed)
            {
                entries[path] = SerializeXml(document);
            }
        }
    }

    private static Dictionary<string, byte[]> ReadEntries(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            using var entryStream = entry.Open();
            using var buffer = new MemoryStream();
            entryStream.CopyTo(buffer);
            entries[entry.FullName] = buffer.ToArray();
        }

        return entries;
    }

    private static Dictionary<string, Dictionary<string, string>> RewriteRelationships(
        IReadOnlyDictionary<string, byte[]> entries,
        out Dictionary<string, byte[]> rewritten)
    {
        var maps = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        rewritten = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var path in entries.Keys
                     .Where(key => key.EndsWith(".rels", StringComparison.Ordinal))
                     .OrderBy(key => key, StringComparer.Ordinal)
                     .ToArray())
        {
            var document = LoadXml(entries[path]);
            var root = document.Root!;
            var relationships = root.Elements()
                .Where(element => element.Name.LocalName == "Relationship")
                .OrderBy(element => element.Attribute("Type")?.Value ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(element => element.Attribute("Target")?.Value ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(element => element.Attribute("TargetMode")?.Value ?? string.Empty, StringComparer.Ordinal)
                .ToArray();
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var index = 1;
            foreach (var relationship in relationships)
            {
                var oldId = relationship.Attribute("Id")?.Value;
                if (oldId is null)
                {
                    continue;
                }

                var newId = $"rId{index.ToString(CultureInfo.InvariantCulture)}";
                index++;
                map[oldId] = newId;
                relationship.SetAttributeValue("Id", newId);
            }

            var orderedRoot = new XElement(
                root.Name,
                root.Attributes().Where(attribute => attribute.IsNamespaceDeclaration),
                relationships);
            var replacement = new XDocument(document.Declaration, orderedRoot);

            maps[path] = map;
            rewritten[path] = SerializeXml(replacement);
        }

        return maps;
    }

    private static Dictionary<string, string> CorePropertiesRenames(
        IReadOnlyDictionary<string, byte[]> entries)
    {
        var renames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in entries.Keys.Where(key =>
                     key.StartsWith(CorePropertiesPrefix, StringComparison.Ordinal)
                     && key.EndsWith(".psmdcp", StringComparison.Ordinal)))
        {
            renames[path] = $"{CorePropertiesPrefix}core.psmdcp";
        }

        return renames;
    }

    private static byte[] RewriteSourcePart(
        byte[] content,
        IReadOnlyDictionary<string, string> relationshipMap)
    {
        if (relationshipMap.Count == 0)
        {
            return content;
        }

        var document = LoadXml(content);
        var changed = false;
        XNamespace relationships = RelationshipNamespace;
        foreach (var attribute in document.Descendants()
                     .Attributes()
                     .Where(item => item.Name.Namespace == relationships)
                     .ToArray())
        {
            if (relationshipMap.TryGetValue(attribute.Value, out var newId))
            {
                attribute.Value = newId;
                changed = true;
            }
        }

        return changed ? SerializeXml(document) : content;
    }

    private static byte[] RewriteRenamedPaths(
        byte[] content,
        IReadOnlyDictionary<string, string> renames)
    {
        var document = LoadXml(content);
        var changed = false;
        foreach (var attribute in document.Descendants().Attributes().ToArray())
        {
            var value = attribute.Value;
            foreach (var (oldPath, newPath) in renames)
            {
                if (value.Contains(oldPath, StringComparison.Ordinal))
                {
                    attribute.Value = value.Replace(oldPath, newPath, StringComparison.Ordinal);
                    changed = true;
                    value = attribute.Value;
                }
            }
        }

        return changed ? SerializeXml(document) : content;
    }

    private static byte[] WriteDeterministicZip(
        IReadOnlyDictionary<string, byte[]> entries,
        DateTimeOffset timestamp)
    {
        var fixedTime = timestamp.ToUniversalTime().UtcDateTime;
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries.OrderBy(
                         item => item.Key,
                         StringComparer.Ordinal))
            {
                var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
                entry.LastWriteTime = fixedTime;
                using var stream = entry.Open();
                stream.Write(content);
            }
        }

        return output.ToArray();
    }

    private static string? RelationshipFileForSourcePart(string path)
    {
        var separator = path.LastIndexOf('/');
        var directory = separator < 0 ? string.Empty : path[..separator];
        var fileName = separator < 0 ? path : path[(separator + 1)..];
        if (fileName.Length == 0)
        {
            return null;
        }

        return directory.Length == 0
            ? $"_rels/{fileName}.rels"
            : $"{directory}/_rels/{fileName}.rels";
    }

    private static bool IsXmlPath(string path) =>
        path.EndsWith(".xml", StringComparison.Ordinal)
        || path.EndsWith(".rels", StringComparison.Ordinal);

    private static XDocument LoadXml(byte[] content)
    {
        using var stream = new MemoryStream(content, writable: false);
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static byte[] SerializeXml(XDocument document)
    {
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings
               {
                   Encoding = new UTF8Encoding(false),
                   Indent = false,
                   CloseOutput = false,
               }))
        {
            document.Save(writer);
        }

        return output.ToArray();
    }
}
