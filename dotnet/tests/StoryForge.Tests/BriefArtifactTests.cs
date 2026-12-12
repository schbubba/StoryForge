using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class BriefArtifactTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Equal_briefs_share_a_canonical_form_and_hash()
    {
        var first = EpisodeBrief.Create(
            "  The Quiet Part  ",
            "A dispatcher answers.",
            tone: "Wry.",
            length: new EpisodeLength(22, 2_400),
            constraints: new[] { "No ghosts." },
            cast: new[] { CastMember.Create("Mara Vance", "protagonist", "Dry.") },
            bannedTerms: new[] { "gun" },
            requiredMentions: new[] { "sea salt" },
            maxScenes: 6);

        var second = EpisodeBrief.Create(
            "The Quiet Part",
            "A dispatcher answers.",
            tone: "Wry.",
            length: new EpisodeLength(22, 2_400),
            constraints: new List<string> { "No ghosts." },
            cast: new List<CastMember> { CastMember.Create("Mara Vance", "protagonist", "Dry.") },
            bannedTerms: new List<string> { "gun" },
            requiredMentions: new List<string> { "sea salt" },
            maxScenes: 6);

        Assert.Equal(
            BriefCanonicalizer.Canonicalize(first),
            BriefCanonicalizer.Canonicalize(second));
        Assert.Equal(
            BriefCanonicalizer.ComputeHash(first),
            BriefCanonicalizer.ComputeHash(second));
    }

    [Fact]
    public void Hash_changes_when_any_brief_field_changes()
    {
        var hashes = new[]
        {
            Hash(Brief()),
            Hash(Brief(title: "Another Part")),
            Hash(Brief(premise: "Another answer.")),
            Hash(Brief(tone: "Dry.")),
            Hash(Brief(length: new EpisodeLength(20, null))),
            Hash(Brief(length: new EpisodeLength(null, 2_000))),
            Hash(Brief(constraints: new[] { "Other." })),
            Hash(Brief(cast: new[] { CastMember.Create("Mara", "protagonist", "Dry.") })),
            Hash(Brief(cast: new[] { CastMember.Create("Mara", "protagonist") })),
            Hash(Brief(cast: new[] { CastMember.Create("Mara", description: "Dry.") })),
            Hash(Brief(banned: new[] { "gun" })),
            Hash(Brief(required: new[] { "sea salt" })),
            Hash(Brief(maxScenes: 6)),
            Hash(Brief(maxScenes: 7)),
        };

        Assert.Equal(hashes.Length, hashes.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Hash_keeps_constraint_order()
    {
        Assert.NotEqual(
            Hash(Brief(constraints: new[] { "First.", "Second." })),
            Hash(Brief(constraints: new[] { "Second.", "First." })));
    }

    [Fact]
    public void Digest_is_a_lowercase_sha256_hex()
    {
        var hash = Hash(Brief());

        Assert.Equal(64, hash.Length);
        Assert.All(hash, character => Assert.True(character is >= '0' and <= '9' or >= 'a' and <= 'f'));
    }

    [Fact]
    public void A_new_brief_family_starts_at_version_one()
    {
        var decision = BriefArtifactVersioner.Plan(
            new ArtifactGraph("demo"),
            BriefArtifactFamily.ForEpisode("ep-1"),
            Brief());

        Assert.Equal("ep-1:brief@1", decision.Ref.ToString());
        Assert.False(decision.Reused);
        Assert.True(decision.IsNew);
        Assert.Null(decision.PreviousRef);
        Assert.Equal(BriefCanonicalizer.ComputeHash(Brief()), decision.ContentHash);
    }

    [Fact]
    public void An_unchanged_brief_reuses_the_recorded_head()
    {
        var graph = new ArtifactGraph("demo");
        var family = BriefArtifactFamily.ForEpisode("ep-1");
        var brief = Brief();

        var first = BriefArtifactVersioner.Plan(graph, family, brief);
        graph.AddNode(BriefArtifactVersioner.CreateNode(
            "demo", first, Now, episodeId: "ep-1"));

        var second = BriefArtifactVersioner.Plan(graph, family, brief);

        Assert.True(second.Reused);
        Assert.False(second.IsNew);
        Assert.Equal(first.Ref, second.Ref);
        Assert.Null(second.PreviousRef);
    }

    [Fact]
    public void A_changed_brief_appends_a_version_linked_to_the_head()
    {
        var graph = new ArtifactGraph("demo");
        var family = BriefArtifactFamily.ForEpisode("ep-1");

        var first = BriefArtifactVersioner.Plan(graph, family, Brief());
        graph.AddNode(BriefArtifactVersioner.CreateNode(
            "demo", first, Now, episodeId: "ep-1"));

        var changed = Brief(premise: "A different answer.");
        var second = BriefArtifactVersioner.Plan(graph, family, changed);

        Assert.False(second.Reused);
        Assert.Equal("ep-1:brief@2", second.Ref.ToString());
        Assert.Equal(first.Ref, second.PreviousRef);
        Assert.NotEqual(first.ContentHash, second.ContentHash);
    }

    [Fact]
    public void The_appended_brief_becomes_the_reused_head()
    {
        var graph = new ArtifactGraph("demo");
        var family = BriefArtifactFamily.Project;
        var changed = Brief(premise: "A different answer.");

        graph.AddNode(BriefArtifactVersioner.CreateNode(
            "demo", BriefArtifactVersioner.Plan(graph, family, Brief()), Now));
        graph.AddNode(BriefArtifactVersioner.CreateNode(
            "demo", BriefArtifactVersioner.Plan(graph, family, changed), Now, episodeId: null));

        var decision = BriefArtifactVersioner.Plan(graph, family, changed);

        Assert.True(decision.Reused);
        Assert.Equal("project:brief@2", decision.Ref.ToString());
    }

    [Fact]
    public void Rejects_a_family_that_does_not_hold_briefs()
    {
        var exception = Assert.Throws<ArgumentException>(() => BriefArtifactVersioner.Plan(
            new ArtifactGraph("demo"),
            "ep-1:draft",
            Brief()));

        Assert.Contains("not a brief family", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_head_that_is_not_a_brief()
    {
        var graph = new ArtifactGraph("demo");
        var family = BriefArtifactFamily.ForEpisode("ep-1");
        graph.AddNode(ArtifactNode.Create(
            "demo",
            new ArtifactRef(family, 1),
            ArtifactTypes.EpisodeDraft,
            ArtifactStatus.Draft,
            Now));

        var exception = Assert.Throws<ArgumentException>(
            () => BriefArtifactVersioner.Plan(graph, family, Brief()));

        Assert.Contains("not a brief", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateNode_refuses_a_reused_decision()
    {
        var graph = new ArtifactGraph("demo");
        var family = BriefArtifactFamily.Project;
        var brief = Brief();

        var first = BriefArtifactVersioner.Plan(graph, family, brief);
        graph.AddNode(BriefArtifactVersioner.CreateNode("demo", first, Now));
        var reused = BriefArtifactVersioner.Plan(graph, family, brief);

        Assert.Throws<ArgumentException>(
            () => BriefArtifactVersioner.CreateNode("demo", reused, Now));
    }

    [Fact]
    public void CreateNode_records_the_hash_scope_and_status()
    {
        var decision = BriefArtifactVersioner.Plan(
            new ArtifactGraph("demo"),
            BriefArtifactFamily.ForEpisode("ep-1"),
            Brief());

        var node = BriefArtifactVersioner.CreateNode(
            "demo",
            decision,
            Now,
            status: ArtifactStatus.Approved,
            episodeId: "ep-1",
            recordId: "20261206T120000Z-abc123");

        Assert.Equal(ArtifactTypes.Brief, node.ArtifactType);
        Assert.Equal(ArtifactStatus.Approved, node.Status);
        Assert.Equal("ep-1", node.EpisodeId);
        Assert.Equal("20261206T120000Z-abc123", node.RecordId);
        Assert.Equal(decision.ContentHash, node.ContentHash);
    }

    [Fact]
    public void Names_project_and_episode_brief_families()
    {
        Assert.Equal("project:brief", BriefArtifactFamily.Project);
        Assert.Equal("ep-1:brief", BriefArtifactFamily.ForEpisode("ep-1"));
        Assert.True(BriefArtifactFamily.IsBriefFamily(BriefArtifactFamily.Project));
        Assert.True(BriefArtifactFamily.IsBriefFamily("ep-1:brief"));
        Assert.False(BriefArtifactFamily.IsBriefFamily("ep-1:draft"));
    }

    [Fact]
    public void Rejects_an_episode_named_project()
    {
        Assert.Throws<ArgumentException>(() => BriefArtifactFamily.ForEpisode("project"));
    }

    private static string Hash(EpisodeBrief brief) => BriefCanonicalizer.ComputeHash(brief);

    private static EpisodeBrief Brief(
        string title = "The Quiet Part",
        string premise = "A dispatcher answers.",
        string? tone = "Wry.",
        EpisodeLength? length = null,
        IEnumerable<string>? constraints = null,
        IEnumerable<CastMember>? cast = null,
        IEnumerable<string>? banned = null,
        IEnumerable<string>? required = null,
        int? maxScenes = null)
    {
        return EpisodeBrief.Create(
            title,
            premise,
            tone,
            length,
            constraints,
            cast,
            banned,
            required,
            maxScenes);
    }
}
