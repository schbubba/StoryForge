using System.Text.Json;
using StoryForge.ShortDrama.Story;

namespace StoryForge.ShortDrama.Tools;

/// <summary>Values written to a tool result's status field.</summary>
public static class StoryToolStatus
{
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
}

/// <summary>
/// The stable identity and declared capabilities of a tool. Tools are registered
/// explicitly in code; this is a contract for the one or two real tools the
/// product ships, not a plugin loader.
/// </summary>
public sealed record StoryToolDescriptor
{
    public required string Id { get; init; }

    public required string Version { get; init; }

    public required string Description { get; init; }

    public required IReadOnlyList<string> Capabilities { get; init; }

    public static StoryToolDescriptor Create(
        string id,
        string version,
        string description,
        IReadOnlyList<string> capabilities)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(capabilities);
        if (id.Length > 64
            || id.Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '-')))
        {
            throw new ArgumentException(
                "A tool id contains only ASCII letters, digits and hyphens.", nameof(id));
        }

        return new StoryToolDescriptor
        {
            Id = id,
            Version = version,
            Description = description,
            Capabilities = capabilities.ToArray(),
        };
    }
}

/// <summary>One immutable artifact version supplied to a tool.</summary>
public sealed record StoryToolInput
{
    public required string ArtifactId { get; init; }

    public required int Version { get; init; }

    public required string ArtifactType { get; init; }

    public required string ContentHash { get; init; }
}

/// <summary>
/// A tool request carries only the exact inputs the tool may read: artifact
/// text, project canon, and explicit parameters. It never opens a project for
/// writing and never mutates the input.
/// </summary>
public sealed record StoryToolRequest
{
    public required string ProjectId { get; init; }

    public string? EpisodeId { get; init; }

    public required IReadOnlyList<StoryToolInput> Inputs { get; init; }

    public required string Text { get; init; }

    public required StoryBible Bible { get; init; }

    public IReadOnlyDictionary<string, string> Parameters { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ProjectId);
        ArgumentNullException.ThrowIfNull(Inputs);
        if (Inputs.Count == 0)
        {
            throw new ArgumentException("A tool request needs at least one input.", nameof(Inputs));
        }

        foreach (var input in Inputs)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(input.ArtifactId);
            ArgumentException.ThrowIfNullOrWhiteSpace(input.ArtifactType);
            ArgumentException.ThrowIfNullOrWhiteSpace(input.ContentHash);
            if (input.Version < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(input.Version), "An artifact version must be at least one.");
            }
        }

        ArgumentNullException.ThrowIfNull(Text);
        ArgumentNullException.ThrowIfNull(Bible);
        ArgumentNullException.ThrowIfNull(Parameters);
    }
}

/// <summary>A media file a tool produced alongside its JSON result.</summary>
public sealed record StoryToolArtifact
{
    /// <summary>Graph artifact type, such as <c>media</c>.</summary>
    public required string ArtifactType { get; init; }

    /// <summary>Suggested filename; only its extension is used for storage.</summary>
    public required string FileName { get; init; }

    /// <summary>IANA media type, such as <c>image/svg+xml</c>.</summary>
    public required string MediaType { get; init; }

    /// <summary>The exact bytes, base64 encoded.</summary>
    public required string ContentBase64 { get; init; }

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ArtifactType);
        ArgumentException.ThrowIfNullOrWhiteSpace(FileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(MediaType);
        ArgumentException.ThrowIfNullOrWhiteSpace(ContentBase64);
        _ = Convert.FromBase64String(ContentBase64);
    }
}

/// <summary>The deterministic output a successful tool returns.</summary>
public sealed record StoryToolOutput
{
    public required string Summary { get; init; }

    /// <summary>Compact, UTF-8 JSON. The result store persists it unchanged.</summary>
    public required string ResultJson { get; init; }

    public IReadOnlyList<StoryToolArtifact> Artifacts { get; init; } =
        Array.Empty<StoryToolArtifact>();
}

/// <summary>A tool result plus any media the tool produced.</summary>
public sealed record StoryToolRun(
    StoryToolResult Result,
    IReadOnlyList<StoryToolArtifact> Artifacts);

/// <summary>Where a result came from, including the exact input versions.</summary>
public sealed record StoryToolProvenance
{
    public required string ToolId { get; init; }

    public required string ToolVersion { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required DateTimeOffset CompletedAt { get; init; }

    public required IReadOnlyList<StoryToolInput> Inputs { get; init; }

    public required IReadOnlyDictionary<string, string> Parameters { get; init; }
}

/// <summary>A failure is stored with the same provenance as a success.</summary>
public sealed record StoryToolError
{
    public required string Code { get; init; }

    public required string Message { get; init; }
}

/// <summary>
/// The durable record of one tool invocation. This is what the result store
/// writes and what the graph node hashes.
/// </summary>
public sealed record StoryToolResult
{
    public required string Status { get; init; }

    public required string Summary { get; init; }

    public required JsonElement Output { get; init; }

    public required StoryToolProvenance Provenance { get; init; }

    public StoryToolError? Error { get; init; }

    public void Validate()
    {
        if (Status is not (StoryToolStatus.Succeeded or StoryToolStatus.Failed))
        {
            throw new InvalidDataException($"Unknown tool status '{Status}'.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(Summary);
        if (Output.ValueKind == JsonValueKind.Undefined)
        {
            throw new InvalidDataException("A tool result needs output JSON.");
        }

        ArgumentNullException.ThrowIfNull(Provenance);
        ArgumentException.ThrowIfNullOrWhiteSpace(Provenance.ToolId);
        ArgumentException.ThrowIfNullOrWhiteSpace(Provenance.ToolVersion);
        if (Provenance.CompletedAt < Provenance.StartedAt)
        {
            throw new InvalidDataException("A tool result completes before it starts.");
        }

        ArgumentNullException.ThrowIfNull(Provenance.Inputs);
        ArgumentNullException.ThrowIfNull(Provenance.Parameters);
        if (Status == StoryToolStatus.Failed && Error is null)
        {
            throw new InvalidDataException("A failed tool result needs an error.");
        }
    }
}

/// <summary>
/// A tool is a pure read of its request. The runner, not the tool, records
/// provenance, timing, failures and storage.
/// </summary>
public interface IStoryTool
{
    StoryToolDescriptor Descriptor { get; }

    Task<StoryToolOutput> RunAsync(
        StoryToolRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The explicit set of tools this build ships. Adding a tool means adding one
/// entry here and its tests; there is no discovery or loading from disk.
/// </summary>
public sealed class StoryToolCatalog
{
    private readonly IReadOnlyDictionary<string, IStoryTool> _tools;

    public StoryToolCatalog(IEnumerable<IStoryTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        var byId = new Dictionary<string, IStoryTool>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            ArgumentNullException.ThrowIfNull(tool);
            if (!byId.TryAdd(tool.Descriptor.Id, tool))
            {
                throw new ArgumentException(
                    $"Tool '{tool.Descriptor.Id}' is registered more than once.", nameof(tools));
            }
        }

        _tools = byId;
    }

    public IReadOnlyList<IStoryTool> Tools =>
        _tools.Values.OrderBy(tool => tool.Descriptor.Id, StringComparer.Ordinal).ToArray();

    public IStoryTool Get(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return _tools.TryGetValue(id, out var tool)
            ? tool
            : throw new KeyNotFoundException($"No tool '{id}' is registered.");
    }
}
