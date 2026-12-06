using StoryForge.App;

namespace StoryForge.Tests;

public sealed class ProjectCanonArgumentsTests
{
    [Fact]
    public void Parses_canon_propose_with_a_supersede_link()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "canon", "propose", "--project", "demo", "--id", "mara-night-desk",
            "--statement", "Mara worked the night desk.",
            "--subject", "Mara Vance", "--source", "episode-1:draft@2",
            "--supersedes", "mara-desk", "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectCanonPropose, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("mara-night-desk", parsed.ProjectNodeId);
        Assert.Equal("Mara worked the night desk.", parsed.CanonStatement);
        Assert.Equal("Mara Vance", parsed.CanonSubject);
        Assert.Equal("episode-1:draft@2", parsed.CanonSource);
        Assert.Equal("mara-desk", parsed.CanonSupersedesId);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_canon_list_without_an_id()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "canon", "list", "--project", "demo",
        });

        Assert.Equal(CommandKind.ProjectCanonList, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Null(parsed.ProjectNodeId);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_canon_approve_and_reject_with_a_note()
    {
        var approve = CommandArguments.Parse(new[]
        {
            "project", "canon", "approve", "--project", "demo", "--id", "fact",
            "--note", "Matches the outline.",
        });
        var reject = CommandArguments.Parse(new[]
        {
            "project", "canon", "reject", "--project", "demo", "--id", "fact",
        });

        Assert.Equal(CommandKind.ProjectCanonApprove, approve.Kind);
        Assert.Equal("Matches the outline.", approve.CanonDecisionNote);
        Assert.Null(approve.Error);
        Assert.Equal(CommandKind.ProjectCanonReject, reject.Kind);
        Assert.Null(reject.CanonDecisionNote);
        Assert.Null(reject.Error);
    }

    [Fact]
    public void Requires_statement_subject_and_source_for_propose()
    {
        var missingStatement = CommandArguments.Parse(new[]
        {
            "project", "canon", "propose", "--project", "demo", "--id", "fact",
            "--subject", "Mara", "--source", "draft",
        });
        var missingSubject = CommandArguments.Parse(new[]
        {
            "project", "canon", "propose", "--project", "demo", "--id", "fact",
            "--statement", "Mara worked.", "--source", "draft",
        });
        var missingSource = CommandArguments.Parse(new[]
        {
            "project", "canon", "propose", "--project", "demo", "--id", "fact",
            "--statement", "Mara worked.", "--subject", "Mara",
        });

        Assert.Contains("'--statement' is required", missingStatement.Error!, StringComparison.Ordinal);
        Assert.Contains("'--subject' is required", missingSubject.Error!, StringComparison.Ordinal);
        Assert.Contains("'--source' is required", missingSource.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_unknown_canon_argument()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "canon", "show", "--project", "demo", "--id", "fact",
            "--note", "nope",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("Unknown argument '--note'", parsed.Error!, StringComparison.Ordinal);
    }
}
