using StoryForge.App;

namespace StoryForge.Tests;

public sealed class RevisionCommandArgumentsTests
{
    [Fact]
    public void Parses_a_request_with_an_optional_model_target()
    {
        var parsed = RevisionCommandArguments.Parse(new[]
        {
            "revision", "request", "--project", "demo", "--artifact", "ep-1:episodeDraft",
            "--version", "2", "--instruction", "Tighten the ending.", "--author", "alice",
            "--reason", "Pacing.", "--provider", "colibri", "--model", "inkling-2",
            "--projects", "tmp/projects",
        });

        Assert.Equal(RevisionAction.Request, parsed.Action);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("ep-1:episodeDraft", parsed.ArtifactId);
        Assert.Equal(2, parsed.Version);
        Assert.Equal("Tighten the ending.", parsed.Instruction);
        Assert.Equal("alice", parsed.Author);
        Assert.Equal("Pacing.", parsed.Reason);
        Assert.Equal("colibri", parsed.ProviderId);
        Assert.Equal("inkling-2", parsed.ModelId);
        Assert.Equal("tmp/projects", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Request_requires_every_generation_input()
    {
        var parsed = RevisionCommandArguments.Parse(new[]
        {
            "revision", "request", "--project", "demo",
        });

        Assert.Equal(RevisionAction.Help, parsed.Action);
        Assert.Contains("--artifact", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Reject_requires_reviewer_and_notes()
    {
        var missingReviewer = RevisionCommandArguments.Parse(new[]
        {
            "revision", "reject", "--project", "demo", "--id", "revision-1",
            "--notes", "Not close enough.",
        });
        Assert.Contains("--reviewer", missingReviewer.Error, StringComparison.Ordinal);

        var missingNotes = RevisionCommandArguments.Parse(new[]
        {
            "revision", "reject", "--project", "demo", "--id", "revision-1",
            "--reviewer", "bob",
        });
        Assert.Contains("--notes", missingNotes.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void List_rejects_a_revision_only_option()
    {
        var parsed = RevisionCommandArguments.Parse(new[]
        {
            "revision", "list", "--project", "demo", "--id", "revision-1",
        });

        Assert.Equal(RevisionAction.Help, parsed.Action);
        Assert.Contains("Unknown argument '--id'", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parses_repair_without_a_revision_id()
    {
        var parsed = RevisionCommandArguments.Parse(new[]
        {
            "revision", "repair", "--project", "demo", "--projects", "tmp/projects",
            "--discard-pending",
        });

        Assert.Equal(RevisionAction.Repair, parsed.Action);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("tmp/projects", parsed.ProjectsPath);
        Assert.Null(parsed.RevisionId);
        Assert.True(parsed.DiscardPendingDecision);
    }

    [Fact]
    public void Parses_a_rollback_decision()
    {
        var parsed = RevisionCommandArguments.Parse(new[]
        {
            "revision", "rollback", "--project", "demo", "--id", "revision-1",
            "--reviewer", "bob", "--notes", "The earlier version was stronger.",
        });

        Assert.Equal(RevisionAction.Rollback, parsed.Action);
        Assert.Equal("revision-1", parsed.RevisionId);
        Assert.Equal("bob", parsed.Reviewer);
        Assert.Equal("The earlier version was stronger.", parsed.Notes);
    }
}
