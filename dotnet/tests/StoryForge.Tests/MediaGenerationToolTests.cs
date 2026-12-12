using System.Text;
using StoryForge.ShortDrama.Tools;

namespace StoryForge.Tests;

public sealed class MediaGenerationToolTests
{
    [Fact]
    public async Task Produces_a_valid_svg_and_wav_with_provenance_metadata()
    {
        var output = await new MediaGenerationTool().RunAsync(
            CharacterExtractionToolTests.Request("Mara waits at the switchboard."));

        Assert.Equal(2, output.Artifacts.Count);
        var svgArtifact = output.Artifacts[0];
        Assert.Equal("media", svgArtifact.ArtifactType);
        Assert.Equal("image/svg+xml", svgArtifact.MediaType);
        Assert.Equal("scene.svg", svgArtifact.FileName);
        var svg = Encoding.UTF8.GetString(
            Convert.FromBase64String(svgArtifact.ContentBase64));
        Assert.Contains("<svg", svg);
        Assert.Contains("Mara waits at the switchboard.", svg);
        Assert.Contains("media-generation", svg);
        Assert.Contains("storyforge-placeholder-v1", svg);

        var wavArtifact = output.Artifacts[1];
        Assert.Equal("audio/wav", wavArtifact.MediaType);
        Assert.Equal("scene.wav", wavArtifact.FileName);
        var wav = Convert.FromBase64String(wavArtifact.ContentBase64);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.True(wav.Length > 44);
    }

    [Fact]
    public void Declares_its_media_capabilities()
    {
        var descriptor = new MediaGenerationTool().Descriptor;

        Assert.Equal("media-generation", descriptor.Id);
        Assert.Contains("write-media", descriptor.Capabilities);
        Assert.Contains("fake", descriptor.Capabilities);
    }
}
