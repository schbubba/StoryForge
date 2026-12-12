using StoryForge.ShortDrama.Episodes;

namespace StoryForge.Tests;

public sealed class CastMemberTests
{
    [Fact]
    public void Trims_every_supplied_field()
    {
        var member = CastMember.Create("  Mara Vance  ", "  Dispatcher  ", "  Impatient with herself.  ");

        Assert.Equal("Mara Vance", member.Name);
        Assert.Equal("Dispatcher", member.Role);
        Assert.Equal("Impatient with herself.", member.Description);
    }

    [Fact]
    public void Only_a_name_is_required()
    {
        var member = CastMember.Create("Ellis");

        Assert.Equal("Ellis", member.Name);
        Assert.Null(member.Role);
        Assert.Null(member.Description);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Rejects_a_blank_name(string name)
    {
        var exception = Assert.Throws<ArgumentException>(() => CastMember.Create(name));
        Assert.Contains("Cast member name is required", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_name_beyond_the_limit()
    {
        var name = new string('n', CastMember.NameMaxLength + 1);
        Assert.Throws<ArgumentException>(() => CastMember.Create(name));
    }

    [Fact]
    public void Accepts_a_name_exactly_at_the_limit()
    {
        var name = new string('n', CastMember.NameMaxLength);
        Assert.Equal(name, CastMember.Create(name).Name);
    }

    [Fact]
    public void Rejects_a_role_beyond_the_limit()
    {
        var role = new string('r', CastMember.RoleMaxLength + 1);
        Assert.Throws<ArgumentException>(() => CastMember.Create("Ellis", role));
    }

    [Fact]
    public void Rejects_a_description_beyond_the_limit()
    {
        var description = new string('d', CastMember.DescriptionMaxLength + 1);
        Assert.Throws<ArgumentException>(() => CastMember.Create("Ellis", description: description));
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("")]
    public void Treats_blank_role_and_description_as_absent(string blank)
    {
        var member = CastMember.Create("Ellis", blank, blank);

        Assert.Null(member.Role);
        Assert.Null(member.Description);
    }
}
