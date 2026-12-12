using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class DraftArtifactFamilyTests
{
    [Fact]
    public void Names_project_and_episode_families_by_artifact_type()
    {
        Assert.Equal(
            "project:episodeDraft",
            DraftArtifactFamily.For(null, DraftRecord.EpisodeDraftArtifactType));
        Assert.Equal(
            "episode-1:episodeDraft",
            DraftArtifactFamily.For("episode-1", DraftRecord.EpisodeDraftArtifactType));
    }

    [Fact]
    public void Rejects_the_brief_artifact_type()
    {
        Assert.Throws<ArgumentException>(
            () => DraftArtifactFamily.For(null, ArtifactTypes.Brief));
        Assert.Throws<ArgumentException>(
            () => DraftArtifactFamily.For("episode-1", ArtifactTypes.Brief));
    }

    [Fact]
    public void Rejects_an_episode_named_project()
    {
        Assert.Throws<ArgumentException>(
            () => DraftArtifactFamily.ForEpisode("project", DraftRecord.EpisodeDraftArtifactType));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Not A Slug")]
    public void Rejects_an_unusable_episode_id(string episodeId)
    {
        Assert.Throws<ArgumentException>(
            () => DraftArtifactFamily.ForEpisode(episodeId, DraftRecord.EpisodeDraftArtifactType));
    }

    [Fact]
    public void Hash_is_stable_lowercase_sha256()
    {
        Assert.Equal(
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            ArtifactContentHash.OfText(string.Empty));
        Assert.Equal(
            ArtifactContentHash.OfText("The switchboard hums."),
            ArtifactContentHash.OfText("The switchboard hums."));
        Assert.NotEqual(
            ArtifactContentHash.OfText("The switchboard hums."),
            ArtifactContentHash.OfText("The switchboard hums!"));
    }
}
