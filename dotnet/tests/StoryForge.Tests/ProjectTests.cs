using StoryForge.ShortDrama.Projects;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectTests
{
    [Theory]
    [InlineData("a")]
    [InlineData("demo")]
    [InlineData("demo-2")]
    [InlineData("a-b-c")]
    public void Accepts_lowercase_slug_ids(string id)
    {
        var project = Project.Create(id, "Title", SampleData.Now);

        Assert.Equal(id, project.Id);
    }

    [Fact]
    public void Accepts_a_sixty_four_character_id()
    {
        var id = new string('a', Project.IdMaxLength);

        Assert.Equal(id, Project.Create(id, "Title", SampleData.Now).Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Demo")]
    [InlineData("demo_1")]
    [InlineData("-demo")]
    [InlineData("demo-")]
    [InlineData("demo/one")]
    [InlineData("demo\\one")]
    [InlineData("..")]
    [InlineData("a.b")]
    public void Rejects_ids_that_are_not_lowercase_slugs(string id)
    {
        Assert.Throws<ArgumentException>(() => Project.Create(id, "Title", SampleData.Now));
    }

    [Fact]
    public void Rejects_an_id_longer_than_the_limit()
    {
        var id = new string('a', Project.IdMaxLength + 1);

        Assert.Throws<ArgumentException>(() => Project.Create(id, "Title", SampleData.Now));
    }

    [Fact]
    public void Trims_the_title_and_rejects_a_blank_one()
    {
        var project = Project.Create("demo", "  Demo Project  ", SampleData.Now);

        Assert.Equal("Demo Project", project.Title);
        Assert.Throws<ArgumentException>(
            () => Project.Create("demo", "  ", SampleData.Now));
    }

    [Fact]
    public void Rejects_a_title_longer_than_the_limit()
    {
        var title = new string('x', Project.TitleMaxLength + 1);

        Assert.Throws<ArgumentException>(
            () => Project.Create("demo", title, SampleData.Now));
    }

    [Fact]
    public void Trims_the_id_before_validation()
    {
        var project = Project.Create("  demo  ", "Title", SampleData.Now);

        Assert.Equal("demo", project.Id);
    }
}
