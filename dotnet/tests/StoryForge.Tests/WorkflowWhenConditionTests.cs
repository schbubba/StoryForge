using System.Text.Json.Nodes;
using StoryForge.Conductor.Workflows;

namespace StoryForge.Tests;

/// <summary>Step conditions compare one output field with a typed literal.</summary>
public sealed class WorkflowWhenConditionTests
{
    private static readonly JsonNode Value = JsonNode.Parse(
        """{"result":{"score":10,"notes":"a good draft","tags":["a","b"],"flag":true}}""")!["result"]!;

    [Theory]
    [InlineData("review.result.score < 9", false)]
    [InlineData("review.result.score > 9", true)]
    [InlineData("review.result.score == 10", true)]
    [InlineData("review.result.score != 10", false)]
    [InlineData("review.result.notes contains 'good'", true)]
    [InlineData("review.result.tags contains 'b'", true)]
    [InlineData("review.result.flag == true", true)]
    [InlineData("review.result.flag == True", true)]
    [InlineData("review.result.flag == false", false)]
    [InlineData("review.result.score == null", false)]
    public void Conditions_compare_numbers_text_and_arrays(string text, bool expected)
    {
        Assert.True(
            WorkflowWhenCondition.TryParse(text, out var condition, out var error),
            error);

        Assert.True(condition!.TryEvaluate(Value, out var result, out var failure), failure);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("review.result.notes < 4", "cannot compare text with number")]
    [InlineData("review.result.score contains 1", "contains needs a text value")]
    [InlineData("review.result.score == '10'", "cannot compare number with text")]
    [InlineData("review.result.score > true", "cannot compare number with boolean")]
    public void Mixed_types_report_an_error(string text, string expected)
    {
        Assert.True(
            WorkflowWhenCondition.TryParse(text, out var condition, out _));

        Assert.False(condition!.TryEvaluate(Value, out _, out var error));
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_path_reports_an_error()
    {
        Assert.True(
            WorkflowWhenCondition.TryParse(
                "review.result.missing == 1",
                out var condition,
                out _));

        Assert.False(condition!.TryEvaluate(Value, out _, out var error));
        Assert.Contains("names no value", error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unsupported_condition_reports_the_shape()
    {
        Assert.False(WorkflowWhenCondition.TryParse("review.score", out _, out var error));
        Assert.Contains("must look like", error, StringComparison.Ordinal);
    }
}
