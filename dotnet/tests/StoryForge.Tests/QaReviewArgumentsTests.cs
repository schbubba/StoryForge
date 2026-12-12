using StoryForge.App;
using StoryForge.ShortDrama.Qa;

namespace StoryForge.Tests;

public sealed class QaReviewArgumentsTests
{
    [Theory]
    [InlineData("approve", QaReviewDecision.Approved)]
    [InlineData("reject", QaReviewDecision.Rejected)]
    [InlineData("revision", QaReviewDecision.RevisionRequested)]
    public void Parses_review_decisions(string value, QaReviewDecision expected)
    {
        var parsed = QaCommandArguments.Parse(new[]
        {
            "qa", "review", "--id", "episode", "--decision", value,
            "--reviewer", "editor", "--notes", "Reason.", "--scene", "scene-01",
        });

        Assert.Null(parsed.Error);
        Assert.Equal(QaAction.Review, parsed.Action);
        Assert.Equal(expected, parsed.ReviewDecision);
        Assert.Equal("editor", parsed.Reviewer);
        Assert.Equal("Reason.", parsed.Notes);
        Assert.Equal("scene-01", parsed.SceneId);
    }

    [Fact]
    public void Status_and_gate_take_no_decision()
    {
        var status = QaCommandArguments.Parse(
            new[] { "qa", "status", "--id", "episode", "--scene", "scene-01" });
        var gate = QaCommandArguments.Parse(
            new[] { "qa", "gate", "--id", "episode" });

        Assert.Null(status.Error);
        Assert.Equal(QaAction.Status, status.Action);
        Assert.Null(gate.Error);
        Assert.Equal(QaAction.Gate, gate.Action);
    }

    [Fact]
    public void Review_requires_a_decision_and_reviewer()
    {
        var missingDecision = QaCommandArguments.Parse(
            new[] { "qa", "review", "--id", "episode", "--reviewer", "editor" });
        var missingReviewer = QaCommandArguments.Parse(
            new[] { "qa", "review", "--id", "episode", "--decision", "approve" });

        Assert.Contains("requires '--decision' and '--reviewer'", missingDecision.Error);
        Assert.Contains("requires '--decision' and '--reviewer'", missingReviewer.Error);
    }

    [Fact]
    public void Continuity_accepts_a_bare_ai_flag()
    {
        var parsed = QaCommandArguments.Parse(new[]
        {
            "qa", "continuity", "--id", "episode", "--scene", "scene-01", "--ai",
            "--provider", "mock", "--model", "model-1",
        });

        Assert.Null(parsed.Error);
        Assert.Equal(QaAction.Continuity, parsed.Action);
        Assert.True(parsed.UseAi);
        Assert.Equal("mock", parsed.ProviderId);
        Assert.Equal("scene-01", parsed.SceneId);
    }

    [Fact]
    public void Ai_flag_is_rejected_for_non_continuity_actions()
    {
        var parsed = QaCommandArguments.Parse(new[]
        {
            "qa", "review", "--id", "episode", "--decision", "approve",
            "--reviewer", "editor", "--ai",
        });

        Assert.Contains("Unknown argument '--ai'", parsed.Error);
    }

    [Fact]
    public void Invalid_decision_and_gate_notes_are_rejected()
    {
        var invalid = QaCommandArguments.Parse(new[]
        {
            "qa", "review", "--id", "episode", "--decision", "maybe",
            "--reviewer", "editor",
        });
        var notesOnGate = QaCommandArguments.Parse(new[]
        {
            "qa", "gate", "--id", "episode", "--notes", "nope",
        });

        Assert.Contains("approve, reject or revision", invalid.Error);
        Assert.Contains("Unknown argument '--notes'", notesOnGate.Error);
    }
}
