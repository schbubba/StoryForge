using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Jobs;

namespace StoryForge.Tests;

public sealed class M6Tests
{
    [Fact]
    public void Parses_locality_and_policy_flags_for_a_draft()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "draft", "--brief", "b.json", "--local-only", "--policy", "quality",
        });

        Assert.Null(parsed.Error);
        Assert.Equal(Locality.Local, parsed.RequiredLocality);
        Assert.Equal(SelectionObjective.Quality, parsed.Objective);
    }

    [Fact]
    public void Parses_cloud_preference_for_an_episode()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "generate", "--project", "p", "--id", "e", "--prefer-cloud",
            "--cloud-only", "--policy", "latency",
        });

        Assert.Null(parsed.Error);
        Assert.Equal(Locality.Cloud, parsed.RequiredLocality);
        Assert.Equal(Locality.Cloud, parsed.PreferredLocality);
        Assert.Equal(SelectionObjective.Latency, parsed.Objective);
    }

    [Fact]
    public void Rejects_a_contradictory_locality_pair()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "draft", "--brief", "b.json", "--local-only", "--prefer-cloud",
        });

        Assert.NotNull(parsed.Error);
        Assert.Contains("contradict", parsed.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rejects_an_unknown_policy_value()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "draft", "--brief", "b.json", "--policy", "fastest",
        });

        Assert.NotNull(parsed.Error);
        Assert.Contains("--policy", parsed.Error);
    }

    [Fact]
    public void Policy_becomes_selection_criteria_but_a_model_pin_wins()
    {
        var policy = new InferenceTarget(Objective: SelectionObjective.Quality);
        Assert.Equal(
            SelectionObjective.Quality, policy.SelectionCriteria?.Objective);

        var pinned = new InferenceTarget(
            ModelId: "local-model", Objective: SelectionObjective.Quality);
        Assert.Null(pinned.SelectionCriteria);
    }

    [Fact]
    public void Model_pin_with_required_locality_is_a_usage_error()
    {
        var target = new InferenceTarget(
            ModelId: "local-model", RequiredLocality: Locality.Local);

        Assert.Throws<ArgumentException>(() => target.SelectionCriteria);
    }

    [Fact]
    public void Job_usage_aggregates_priced_stages_and_keeps_unknown_cost_unknown()
    {
        var now = DateTimeOffset.UtcNow;
        var priced = new DraftJob
        {
            Id = "job",
            ProjectId = "p",
            BriefPath = "b.json",
            BriefJson = "{}",
            Status = JobStatus.Completed,
            CreatedAt = now,
            UpdatedAt = now,
            Stages = new[]
            {
                new JobStage
                {
                    Kind = JobStageKind.Plan,
                    Status = JobStageStatus.Completed,
                    Usage = new TokenUsage
                    {
                        PromptTokens = 10,
                        CompletionTokens = 5,
                        TotalTokens = 15,
                        EstimatedCostUsd = 0.0001,
                        PricingModel = "p:m",
                    },
                },
                new JobStage
                {
                    Kind = JobStageKind.Draft,
                    Status = JobStageStatus.Completed,
                    Usage = new TokenUsage
                    {
                        PromptTokens = 20,
                        CompletionTokens = 10,
                        TotalTokens = 30,
                        EstimatedCostUsd = 0.0002,
                        PricingModel = "p:m",
                    },
                },
            },
        };

        Assert.Equal(45, priced.TotalUsage.TotalTokens);
        Assert.Equal(0.0003, priced.EstimatedCostUsd!.Value, 8);
        Assert.Equal("p:m", priced.PricingModel);

        var unpriced = priced with
        {
            Stages = new[]
            {
                priced.Stages[0],
                priced.Stages[1] with
                {
                    Usage = priced.Stages[1].Usage! with { EstimatedCostUsd = null },
                },
            },
        };
        Assert.Null(unpriced.EstimatedCostUsd);
    }
}
