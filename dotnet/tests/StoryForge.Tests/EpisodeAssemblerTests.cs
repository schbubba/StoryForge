using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodeAssemblerTests
{
    [Fact]
    public void Preserves_plan_order_and_joins_scene_prose()
    {
        var plan = Plan();
        var assembly = EpisodeAssembler.Assemble(
            SampleData.BriefWithoutLength(),
            plan,
            new[]
            {
                new EpisodeSceneText("scene-02", 2, "Mara Vance answers.", FinishReason.Stop),
                new EpisodeSceneText("scene-01", 1, "Mara Vance listens.", FinishReason.Stop),
            });

        Assert.Equal(
            "Mara Vance listens.\n\nMara Vance answers.",
            assembly.Text);
        Assert.True(assembly.Passed);
        Assert.Empty(assembly.Findings);
    }

    [Fact]
    public void A_missing_scene_blocks_assembly_with_its_id_and_number()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodeAssembler.Assemble(
                SampleData.BriefWithoutLength(),
                Plan(),
                new[]
                {
                    new EpisodeSceneText("scene-01", 1, "Mara Vance listens.", FinishReason.Stop),
                }));

        Assert.Contains("scene-02", exception.Message, StringComparison.Ordinal);
        Assert.Contains("number 2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_truncated_scene_blocks_assembly()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodeAssembler.Assemble(
                SampleData.BriefWithoutLength(),
                Plan(),
                new[]
                {
                    new EpisodeSceneText("scene-01", 1, "Mara Vance listens.", FinishReason.Length),
                    new EpisodeSceneText("scene-02", 2, "Mara Vance answers.", FinishReason.Stop),
                }));

        Assert.Contains("scene-01", exception.Message, StringComparison.Ordinal);
        Assert.Contains("token limit", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_extra_scene_not_in_the_plan_is_rejected()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodeAssembler.Assemble(
                SampleData.BriefWithoutLength(),
                Plan(),
                new[]
                {
                    new EpisodeSceneText("scene-01", 1, "Mara Vance listens.", FinishReason.Stop),
                    new EpisodeSceneText("scene-02", 2, "Mara Vance answers.", FinishReason.Stop),
                    new EpisodeSceneText("scene-03", 3, "Mara Vance leaves.", FinishReason.Stop),
                }));

        Assert.Contains("scene-03", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_short_scene_reports_its_own_length_finding()
    {
        var plan = EpisodeScenePlanBuilder.Create(
            SampleData.Outline(),
            SampleData.Brief(length: new EpisodeLength(targetWords: 840)),
            new HashSet<string>(StringComparer.Ordinal) { "mara" },
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
        var assembly = EpisodeAssembler.Assemble(
            SampleData.Brief(length: new EpisodeLength(targetWords: 840)),
            plan,
            new[]
            {
                new EpisodeSceneText("scene-01", 1, "Mara Vance listens.", FinishReason.Stop),
                new EpisodeSceneText("scene-02", 2, "Mara Vance answers.", FinishReason.Stop),
            });

        var finding = Assert.Single(
            assembly.Findings,
            item => item.Code == "scene_length_too_short" && item.SceneId == "scene-01");
        Assert.Equal("scene-01", finding.SceneId);
        Assert.False(assembly.Passed);
    }

    [Fact]
    public void A_transition_finding_names_the_scene_it_came_from()
    {
        var assembly = EpisodeAssembler.Assemble(
            SampleData.BriefWithoutLength(),
            Plan(),
            new[]
            {
                new EpisodeSceneText("scene-01", 1, "Mara Vance listens", FinishReason.Stop),
                new EpisodeSceneText("scene-02", 2, "Mara Vance answers.", FinishReason.Stop),
            });

        var finding = Assert.Single(
            assembly.Findings,
            item => item.Code == "scene_transition");
        Assert.Equal("scene-01", finding.SceneId);
        Assert.True(assembly.Passed);
    }

    private static EpisodeScenePlan Plan() =>
        EpisodeScenePlanBuilder.Create(
            SampleData.Outline(),
            SampleData.BriefWithoutLength(),
            new HashSet<string>(StringComparer.Ordinal) { "mara" },
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
}
