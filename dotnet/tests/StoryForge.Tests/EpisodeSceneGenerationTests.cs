using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodeSceneGenerationTests
{
    [Fact]
    public void Scene_prompt_contains_its_plan_and_previous_scene_only()
    {
        var plan = Plan();
        var messages = new EpisodePromptBuilder().BuildScene(
            ContextSample.Brief,
            plan,
            plan.Scenes[0],
            new[] { "Mara Vance hangs up the phone." },
            ContextSample.Create());

        var user = messages[1].Content!;
        Assert.Contains("Scene 1 of 2", user, StringComparison.Ordinal);
        Assert.Contains("Objective: Mara takes the night call.", user, StringComparison.Ordinal);
        Assert.Contains("The switchboard hums.", user, StringComparison.Ordinal);
        Assert.Contains("Previous scene", user, StringComparison.Ordinal);
        Assert.Contains("Mara Vance hangs up the phone.", user, StringComparison.Ordinal);
        Assert.Contains("Project context", user, StringComparison.Ordinal);
        Assert.DoesNotContain("Mara Vance answers.", user, StringComparison.Ordinal);
    }

    [Fact]
    public void Scene_prompt_omits_supporting_characters_not_in_the_scene()
    {
        var plan = Plan();
        var messages = new EpisodePromptBuilder().BuildScene(
            ContextSample.Brief,
            plan,
            plan.Scenes[0],
            Array.Empty<string>(),
            ContextSample.CreateWithSupportingCharacter());

        var user = messages[1].Content!;
        Assert.Contains("Mara Vance", user, StringComparison.Ordinal);
        Assert.Contains("No supernatural explanation.", user, StringComparison.Ordinal);
        Assert.DoesNotContain("Jonas Reed", user, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_stage_has_a_distinct_available_prompt_version()
    {
        var versions = new[]
        {
            EpisodePromptBuilder.OutlineVersion,
            EpisodePromptBuilder.ScenePlanVersion,
            EpisodePromptBuilder.SceneVersion,
            EpisodePromptBuilder.AssemblyVersion,
        };

        Assert.Equal(versions.Length, versions.Distinct(StringComparer.Ordinal).Count());
        Assert.All(versions, version => Assert.True(EpisodePromptVersions.IsAvailable(version)));
        Assert.False(EpisodePromptVersions.IsAvailable("missing-v1"));
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodePromptVersions.EnsureAvailable("missing-v1", "Scene"));
        Assert.Contains("missing-v1", exception.Message, StringComparison.Ordinal);

        var wrongStage = Assert.Throws<InvalidDataException>(
            () => EpisodePromptVersions.EnsureAvailable(
                GenerationStageKind.SceneGeneration,
                EpisodePromptBuilder.ScenePlanVersion,
                "Scene"));
        Assert.Contains("requires", wrongStage.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Completed_scene_provenance_carries_the_draft_prompt_hash()
    {
        var draft = new EpisodeDraft
        {
            Brief = SampleData.Brief(),
            Text = "Mara Vance listens.",
            ProviderId = "mock",
            ModelId = "mock-7b",
            RequestId = "req_scene",
            FinishReason = FinishReason.Stop,
            PromptHash = new string('d', 64),
            CreatedAt = SampleData.Now,
        };

        var provenance = GenerationStageProvenance.ForCompletedStage(
            GenerationStageKind.SceneGeneration,
            draft,
            EpisodePromptBuilder.SceneVersion,
            new[] { "scene" });

        Assert.Equal(GenerationStageKind.SceneGeneration, provenance.Stage);
        Assert.Equal(EpisodePromptBuilder.SceneVersion, provenance.PromptVersion);
        Assert.Equal(draft.PromptHash, provenance.PromptHash);
        Assert.Equal("req_scene", provenance.RequestId);
    }

    private static EpisodeScenePlan Plan() =>
        EpisodeScenePlanBuilder.Create(
            SampleData.Outline(),
            SampleData.Brief(),
            new HashSet<string>(StringComparer.Ordinal) { "mara" },
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
}
