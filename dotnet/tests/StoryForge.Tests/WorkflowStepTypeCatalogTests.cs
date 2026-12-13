using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// The platform catalog owns configuration contracts. It refuses a contract
/// whose range is impossible or whose declared default is outside the range.
/// </summary>
public sealed class WorkflowStepTypeCatalogTests
{
    [Fact]
    public void Accepts_a_default_inside_its_range()
    {
        var catalog = Catalog(Configuration("32", 16, 64));

        var definition = Assert.Single(catalog.Definitions);
        var configuration = Assert.Single(definition.Configuration);
        Assert.Equal("32", configuration.Default);
    }

    [Theory]
    [InlineData("16", 32, 64, "below")]
    [InlineData("96", 32, 64, "above")]
    public void Rejects_a_default_outside_its_range(
        string defaultValue,
        decimal minimum,
        decimal maximum,
        string direction)
    {
        var error = Assert.Throws<ArgumentException>(
            () => Catalog(Configuration(defaultValue, minimum, maximum)));

        Assert.Contains("budget", error.Message);
        Assert.Contains(defaultValue, error.Message);
        Assert.Contains(direction, error.Message);
    }

    [Fact]
    public void Rejects_a_minimum_above_its_maximum()
    {
        var error = Assert.Throws<ArgumentException>(
            () => Catalog(Configuration("40", 64, 32)));

        Assert.Contains("budget", error.Message);
        Assert.Contains("minimum", error.Message);
        Assert.Contains("maximum", error.Message);
    }

    [Theory]
    [InlineData("many")]
    [InlineData("1.5")]
    [InlineData("1,234")]
    public void Rejects_an_integer_default_that_is_not_an_integer(string defaultValue)
    {
        var error = Assert.Throws<ArgumentException>(
            () => Catalog(Configuration(defaultValue, 0, 2000)));

        Assert.Contains("budget", error.Message);
        Assert.Contains("not a valid Integer", error.Message);
    }

    [Fact]
    public void Accepts_a_number_default_in_scientific_notation()
    {
        var catalog = Catalog(
            new WorkflowConfigurationDefinition(
                "budget",
                WorkflowFieldType.Number,
                false,
                "Budget.",
                "1e3",
                0,
                2000));

        Assert.Equal("1e3", Assert.Single(catalog.Definitions).Configuration[0].Default);
    }

    private static WorkflowConfigurationDefinition Configuration(
        string defaultValue,
        decimal minimum,
        decimal maximum) =>
        new(
            "budget",
            WorkflowFieldType.Integer,
            false,
            "Budget.",
            defaultValue,
            minimum,
            maximum);

    private static WorkflowStepTypeCatalog Catalog(
        WorkflowConfigurationDefinition configuration) =>
        new(
        [
            new WorkflowStepTypeDefinition(
                "test.step",
                "1.0.0",
                "Purpose.",
                "Description.",
                [new WorkflowPortDefinition("input", WorkflowDataKind.Text, true, "Input.")],
                [new WorkflowPortDefinition("output", WorkflowDataKind.Text, true, "Output.")],
                [configuration],
                new WorkflowExecutionRequirement("python", ["text-generation"]),
                [new WorkflowValidationRequirement("rule", "Rule.")])
        ]);
}
