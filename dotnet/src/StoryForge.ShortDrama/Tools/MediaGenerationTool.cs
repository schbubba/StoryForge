using System.Globalization;
using System.Text;
using System.Text.Json;

namespace StoryForge.ShortDrama.Tools;

/// <summary>
/// A deterministic placeholder media tool. It produces a valid SVG still and a
/// one-second WAV tone from the input text; no image, voice or video engine is
/// involved. Provider selection stays explicit through the tool id.
/// </summary>
public sealed class MediaGenerationTool : IStoryTool
{
    private const int SampleRate = 8_000;
    private const int DurationSeconds = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public StoryToolDescriptor Descriptor { get; } = StoryToolDescriptor.Create(
        "media-generation",
        "1",
        "Generates deterministic placeholder SVG and WAV media from generated text.",
        new[] { "write-media", "deterministic", "fake" });

    public Task<StoryToolOutput> RunAsync(
        StoryToolRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        var model = request.Parameters.TryGetValue("model", out var configured)
            ? configured
            : "storyforge-placeholder-v1";
        var input = request.Inputs[0];
        var snippet = Snippet(request.Text);
        var svg = Svg(input.ArtifactId, model, request.Parameters, snippet);
        var wav = Wav();

        var artifacts = new[]
        {
            new StoryToolArtifact
            {
                ArtifactType = "media",
                FileName = "scene.svg",
                MediaType = "image/svg+xml",
                ContentBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)),
            },
            new StoryToolArtifact
            {
                ArtifactType = "media",
                FileName = "scene.wav",
                MediaType = "audio/wav",
                ContentBase64 = Convert.ToBase64String(wav),
            },
        };

        var payload = new
        {
            schemaVersion = 1,
            model,
            parameters = request.Parameters,
            media = artifacts.Select(artifact => new
            {
                artifact.ArtifactType,
                artifact.FileName,
                artifact.MediaType,
                bytes = Convert.FromBase64String(artifact.ContentBase64).Length,
            }),
        };
        return Task.FromResult(new StoryToolOutput
        {
            Summary = "Generated 1 SVG still and 1 WAV audio placeholder.",
            ResultJson = JsonSerializer.Serialize(payload, JsonOptions),
            Artifacts = artifacts,
        });
    }

    private static string Snippet(string text)
    {
        var collapsed = string.Join(
            ' ',
            text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= 240 ? collapsed : collapsed[..240];
    }

    private static string Svg(
        string artifactId,
        string model,
        IReadOnlyDictionary<string, string> parameters,
        string snippet)
    {
        var metadata = JsonSerializer.Serialize(
            new
            {
                tool = "media-generation",
                version = "1",
                model,
                parameters,
                input = artifactId,
            },
            JsonOptions);
        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="1280" height="720" viewBox="0 0 1280 720">
              <rect width="1280" height="720" fill="#10151f"/>
              <text x="64" y="120" fill="#f4f7fb" font-family="sans-serif" font-size="42">StoryForge media placeholder</text>
              <text x="64" y="200" fill="#9fb3c8" font-family="sans-serif" font-size="24">{Escape(artifactId)}</text>
              <text x="64" y="300" fill="#f4f7fb" font-family="sans-serif" font-size="28">{Escape(snippet)}</text>
              <metadata>{Escape(metadata)}</metadata>
            </svg>
            """;
    }

    private static byte[] Wav()
    {
        var samples = SampleRate * DurationSeconds;
        var dataSize = samples;
        using var stream = new MemoryStream(44 + dataSize);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate);
        writer.Write((short)1);
        writer.Write((short)8);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        for (var index = 0; index < samples; index++)
        {
            var value = 128 + (int)(20 * Math.Sin(
                2 * Math.PI * 440 * index / SampleRate));
            writer.Write((byte)Math.Clamp(value, 0, 255));
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static string Escape(string value) =>
        value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);
}
