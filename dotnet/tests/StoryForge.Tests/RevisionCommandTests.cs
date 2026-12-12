using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Revisions;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class RevisionCommandTests
{
    [Fact]
    public async Task Request_links_a_new_draft_version_without_rewriting_the_target()
    {
        using var fixture = await Fixture.CreateAsync();
        var output = new StringWriter();

        var exitCode = await fixture.Command.RequestAsync(
            "demo",
            "ep-1:episodeDraft",
            1,
            "Make the ending less abrupt.",
            "alice",
            "The current ending reads as a cut.",
            inferenceTarget: null,
            output);

        Assert.Equal(0, exitCode);
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        Assert.Equal(RevisionStatus.Generated, revision.Status);
        Assert.Equal(new ArtifactRef("ep-1:episodeDraft", 1), revision.Request.Target);
        Assert.Equal(new ArtifactRef("ep-1:episodeDraft", 2), revision.Request.Result);
        Assert.Equal(ArtifactStatus.Approved, revision.Request.TargetStatus);
        Assert.Equal(new ArtifactRef("ep-1:episodeDraft", 1), revision.Request.PriorApproved);
        Assert.Equal("alice", revision.Request.Author);
        Assert.Equal(
            new ArtifactRef("ep-1:episodeDraft", 1), fixture.Service.LastTarget!.Ref);
        Assert.Equal("The current ending reads as a cut.", revision.Request.Reason);
        Assert.Equal("The switchboard hums, then answers.", revision.Text);
        Assert.Equal(
            "The current ending reads as a cut.", fixture.Service.LastReason);
        Assert.Equal(
            "Make the ending less abrupt.", fixture.Service.LastInstruction);

        var graph = await fixture.Repository.LoadAsync();
        var target = graph.GetNode(new ArtifactRef("ep-1:episodeDraft", 1));
        var result = graph.GetNode(new ArtifactRef("ep-1:episodeDraft", 2));
        Assert.Equal(ArtifactStatus.Approved, target.Status);
        Assert.Equal(ArtifactStatus.Draft, result.Status);
        Assert.Equal(revision.Request.RevisionId, result.RecordId);
        Assert.Equal(revision.Request.ContentHash, result.ContentHash);
        Assert.Equal("The switchboard hums.", await File.ReadAllTextAsync(
            fixture.SavedDraft.TextPath));
        var input = Assert.Single(graph.Inputs(result.Ref));
        Assert.Equal(target.Ref, input.Parent);
        Assert.Equal(ArtifactEdgeRole.Primary, input.Role);
        Assert.Contains("revision=", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("result=ep-1:episodeDraft@2", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accept_approves_the_revision_and_supersedes_an_approved_target()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        var output = new StringWriter();

        Assert.Equal(0, await fixture.Command.AcceptAsync(
            "demo", revision.Request.RevisionId, "bob", "Clearer ending.", output));

        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(
            ArtifactStatus.Superseded,
            graph.GetNode(revision.Request.Target).Status);
        Assert.Equal(
            ArtifactStatus.Approved,
            graph.GetNode(revision.Request.Result).Status);
        var stored = await fixture.Revisions.ReadAsync(
            fixture.Project.Directory, revision.Request.RevisionId);
        Assert.Equal(RevisionStatus.Accepted, stored.Status);
        var decision = Assert.Single(stored.Decisions);
        Assert.Equal(RevisionDecisionKind.Accepted, decision.Decision);
        Assert.Equal("bob", decision.Reviewer);
        Assert.Equal(1, decision.Sequence);

        var listed = new StringWriter();
        Assert.Equal(0, await fixture.Command.ListAsync("demo", listed));
        Assert.Contains("status=accepted", listed.ToString(), StringComparison.Ordinal);

        var shown = new StringWriter();
        Assert.Equal(0, await fixture.Command.ShowAsync(
            "demo", revision.Request.RevisionId, shown));
        Assert.Contains("The switchboard hums, then answers.", shown.ToString(), StringComparison.Ordinal);
        Assert.Contains("target-status=approved", shown.ToString(), StringComparison.Ordinal);
        Assert.Contains("prior-approved=ep-1:episodeDraft@1", shown.ToString(), StringComparison.Ordinal);
        Assert.Contains("decision=accepted", shown.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reject_rejects_only_the_generated_version_and_is_terminal()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        var output = new StringWriter();

        Assert.Equal(0, await fixture.Command.RejectAsync(
            "demo",
            revision.Request.RevisionId,
            "bob",
            "The new ending drops the tape.",
            output));

        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(
            ArtifactStatus.Approved,
            graph.GetNode(revision.Request.Target).Status);
        Assert.Equal(
            ArtifactStatus.Rejected,
            graph.GetNode(revision.Request.Result).Status);
        var stored = await fixture.Revisions.ReadAsync(
            fixture.Project.Directory, revision.Request.RevisionId);
        Assert.Equal(RevisionStatus.Rejected, stored.Status);
        Assert.Equal(
            "The new ending drops the tape.", Assert.Single(stored.Decisions).Notes);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Command.RollbackAsync(
                "demo",
                revision.Request.RevisionId,
                "bob",
                notes: null,
                output));
    }

    [Fact]
    public async Task Rollback_restores_the_target_after_a_revision_was_accepted()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        var output = new StringWriter();
        await fixture.Command.AcceptAsync(
            "demo", revision.Request.RevisionId, "bob", notes: null, output);

        Assert.Equal(0, await fixture.Command.RollbackAsync(
            "demo",
            revision.Request.RevisionId,
            "bob",
            "The original was stronger.",
            output));

        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(
            ArtifactStatus.Approved,
            graph.GetNode(revision.Request.Target).Status);
        Assert.Equal(
            ArtifactStatus.Superseded,
            graph.GetNode(revision.Request.Result).Status);
        var stored = await fixture.Revisions.ReadAsync(
            fixture.Project.Directory, revision.Request.RevisionId);
        Assert.Equal(RevisionStatus.RolledBack, stored.Status);
        Assert.Equal(2, stored.Decisions.Count);
        Assert.Equal(2, stored.Decisions[^1].Sequence);
        Assert.Equal(RevisionDecisionKind.RolledBack, stored.Decisions[^1].Decision);
    }

    [Fact]
    public async Task Accepting_two_revisions_leaves_only_the_newest_approved()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var first = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        await fixture.Command.AcceptAsync(
            "demo", first.Request.RevisionId, "bob", notes: null, new StringWriter());

        await fixture.RequestAsync();
        var revisions = await fixture.Revisions.ReadAllAsync(fixture.Project.Directory);
        var second = Assert.Single(
            revisions, revision => revision.Request.RevisionId != first.Request.RevisionId);
        Assert.Equal(ArtifactStatus.Superseded, second.Request.TargetStatus);
        await fixture.Command.AcceptAsync(
            "demo", second.Request.RevisionId, "bob", notes: null, new StringWriter());

        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(ArtifactStatus.Superseded, graph.GetNode(first.Request.Result).Status);
        Assert.Equal(ArtifactStatus.Superseded, graph.GetNode(second.Request.Target).Status);
        Assert.Equal(ArtifactStatus.Approved, graph.GetNode(second.Request.Result).Status);
        Assert.Single(graph.Versions("ep-1:episodeDraft").Where(node =>
            node.Status == ArtifactStatus.Approved));
    }

    [Fact]
    public async Task Rollback_restores_a_draft_target_to_draft()
    {
        using var fixture = await Fixture.CreateAsync(ArtifactStatus.Draft);
        await fixture.RequestAsync();
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        Assert.Equal(ArtifactStatus.Draft, revision.Request.TargetStatus);
        await fixture.Command.AcceptAsync(
            "demo", revision.Request.RevisionId, "bob", notes: null, new StringWriter());

        Assert.Equal(0, await fixture.Command.RollbackAsync(
            "demo", revision.Request.RevisionId, "bob", notes: null, new StringWriter()));

        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(ArtifactStatus.Draft, graph.GetNode(revision.Request.Target).Status);
        Assert.Equal(ArtifactStatus.Superseded, graph.GetNode(revision.Request.Result).Status);
    }

    [Fact]
    public async Task Rollback_refuses_when_a_newer_version_is_approved()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var first = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        await fixture.Command.AcceptAsync(
            "demo", first.Request.RevisionId, "bob", notes: null, new StringWriter());
        await fixture.RequestAsync();
        var revisions = await fixture.Revisions.ReadAllAsync(fixture.Project.Directory);
        var second = Assert.Single(
            revisions, revision => revision.Request.RevisionId != first.Request.RevisionId);
        await fixture.Command.AcceptAsync(
            "demo", second.Request.RevisionId, "bob", notes: null, new StringWriter());

        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Command.RollbackAsync(
                "demo", first.Request.RevisionId, "bob", notes: null, new StringWriter()));

        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(ArtifactStatus.Approved, graph.GetNode(second.Request.Result).Status);
        var stored = await fixture.Revisions.ReadAsync(
            fixture.Project.Directory, first.Request.RevisionId);
        Assert.Equal(RevisionStatus.Accepted, stored.Status);
        Assert.Single(stored.Decisions);
    }

    [Fact]
    public async Task Failed_graph_write_removes_the_new_decision()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        fixture.GraphStore.FailSaves = true;

        await Assert.ThrowsAsync<IOException>(
            () => fixture.Command.AcceptAsync(
                "demo", revision.Request.RevisionId, "bob", notes: null, new StringWriter()));

        fixture.GraphStore.FailSaves = false;
        var stored = await fixture.Revisions.ReadAsync(
            fixture.Project.Directory, revision.Request.RevisionId);
        Assert.Equal(RevisionStatus.Generated, stored.Status);
        Assert.Empty(stored.Decisions);
        Assert.Null(await fixture.Revisions.ReadPendingDecisionAsync(
            fixture.Project.Directory, revision.Request.RevisionId));
        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(ArtifactStatus.Draft, graph.GetNode(revision.Request.Result).Status);
    }

    [Fact]
    public async Task Staging_directory_is_ignored_by_revision_reads()
    {
        using var fixture = await Fixture.CreateAsync();
        var staging = Path.Combine(
            fixture.Project.Directory,
            "revisions",
            "revision-20261207T000000Z-12345678.tmp-dead");
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(staging, "request.json"), "{ not json");

        Assert.Empty(await fixture.Revisions.ReadAllAsync(fixture.Project.Directory));
    }

    [Fact]
    public async Task New_request_skips_versions_reserved_by_an_interrupted_request()
    {
        using var fixture = await Fixture.CreateAsync();
        const string text = FixedRevisionService.RevisedText;
        var interrupted = OrphanRequest(
            "revision-20261207T000000Z-aaaaaaaa", text);
        await fixture.Revisions.WriteAsync(fixture.Project.Directory, interrupted, text);

        await fixture.RequestAsync();

        var revisions = await fixture.Revisions.ReadAllAsync(fixture.Project.Directory);
        var newRevision = Assert.Single(
            revisions,
            revision => revision.Request.RevisionId != interrupted.RevisionId);
        Assert.Equal(3, newRevision.Request.Result.Version);
        Assert.Equal(0, await fixture.Command.RepairAsync("demo", new StringWriter()));
        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(ArtifactStatus.Draft, graph.GetNode(interrupted.Result).Status);
        Assert.Equal(ArtifactStatus.Draft, graph.GetNode(newRevision.Request.Result).Status);
    }

    [Fact]
    public async Task Pending_decision_blocks_another_revision_until_repaired()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        await fixture.RequestAsync();
        var revisions = await fixture.Revisions.ReadAllAsync(fixture.Project.Directory);
        var first = revisions[0];
        var second = revisions[1];
        await fixture.Revisions.BeginDecisionAsync(
            fixture.Project.Directory,
            first.Request.RevisionId,
            RevisionDecisionKind.Accepted,
            "bob",
            notes: null,
            SampleData.Now);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Revisions.BeginDecisionAsync(
                fixture.Project.Directory,
                second.Request.RevisionId,
                RevisionDecisionKind.Accepted,
                "bob",
                notes: null,
                SampleData.Now));
        Assert.Contains("unfinished", exception.Message, StringComparison.Ordinal);

        Assert.Equal(0, await fixture.Command.RepairAsync("demo", new StringWriter()));
        Assert.Null(await fixture.Revisions.ReadPendingDecisionAsync(
            fixture.Project.Directory, first.Request.RevisionId));
    }

    [Fact]
    public async Task Rollback_refuses_when_target_status_changed_after_request()
    {
        using var fixture = await Fixture.CreateAsync(ArtifactStatus.Draft);
        await fixture.RequestAsync();
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        var graph = await fixture.Repository.LoadAsync();
        graph.SetStatus(revision.Request.Target, ArtifactStatus.Rejected);
        await fixture.Repository.SaveAsync(graph);
        await fixture.Command.AcceptAsync(
            "demo", revision.Request.RevisionId, "bob", notes: null, new StringWriter());

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Command.RollbackAsync(
                "demo", revision.Request.RevisionId, "bob", notes: null, new StringWriter()));

        Assert.Contains("status changed", exception.Message, StringComparison.Ordinal);
        var stored = await fixture.Revisions.ReadAsync(
            fixture.Project.Directory, revision.Request.RevisionId);
        Assert.Equal(RevisionStatus.Accepted, stored.Status);
        Assert.Null(await fixture.Revisions.ReadPendingDecisionAsync(
            fixture.Project.Directory, revision.Request.RevisionId));
    }

    [Fact]
    public async Task Rollback_restores_the_previously_approved_version()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var first = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        await fixture.Command.AcceptAsync(
            "demo", first.Request.RevisionId, "bob", notes: null, new StringWriter());
        await fixture.RequestAsync();
        var revisions = await fixture.Revisions.ReadAllAsync(fixture.Project.Directory);
        var second = Assert.Single(
            revisions, revision => revision.Request.RevisionId != first.Request.RevisionId);
        Assert.Equal(first.Request.Result, second.Request.PriorApproved);
        await fixture.Command.AcceptAsync(
            "demo", second.Request.RevisionId, "bob", notes: null, new StringWriter());

        Assert.Equal(0, await fixture.Command.RollbackAsync(
            "demo", second.Request.RevisionId, "bob", notes: null, new StringWriter()));

        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(ArtifactStatus.Superseded, graph.GetNode(second.Request.Result).Status);
        Assert.Equal(ArtifactStatus.Approved, graph.GetNode(first.Request.Result).Status);
        Assert.Single(graph.Versions("ep-1:episodeDraft").Where(node =>
            node.Status == ArtifactStatus.Approved));
    }

    [Fact]
    public async Task Repair_can_discard_an_applicable_pending_decision()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        await fixture.Revisions.BeginDecisionAsync(
            fixture.Project.Directory,
            revision.Request.RevisionId,
            RevisionDecisionKind.Accepted,
            "bob",
            notes: null,
            SampleData.Now);
        var output = new StringWriter();

        Assert.Equal(0, await fixture.Command.RepairAsync(
            "demo", output, discardPendingDecision: true));

        Assert.Null(await fixture.Revisions.ReadPendingDecisionAsync(
            fixture.Project.Directory, revision.Request.RevisionId));
        var stored = await fixture.Revisions.ReadAsync(
            fixture.Project.Directory, revision.Request.RevisionId);
        Assert.Equal(RevisionStatus.Generated, stored.Status);
        Assert.Empty(stored.Decisions);
        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(ArtifactStatus.Draft, graph.GetNode(revision.Request.Result).Status);
    }

    [Fact]
    public async Task Repair_can_discard_a_malformed_pending_marker()
    {
        using var fixture = await Fixture.CreateAsync();
        var revisionsDirectory = Path.Combine(fixture.Project.Directory, "revisions");
        Directory.CreateDirectory(revisionsDirectory);
        var pending = Path.Combine(revisionsDirectory, "pending-decision.json");
        await File.WriteAllTextAsync(pending, "{ malformed");

        Assert.Equal(0, await fixture.Command.RepairAsync(
            "demo", new StringWriter(), discardPendingDecision: true));

        Assert.False(File.Exists(pending));
    }

    [Fact]
    public async Task Repair_restores_a_request_whose_graph_write_was_interrupted()
    {
        using var fixture = await Fixture.CreateAsync();
        const string text = FixedRevisionService.RevisedText;
        var request = RevisionRequest.Create(
            "revision-20261207T000000Z-12345678",
            "demo",
            new ArtifactRef("ep-1:episodeDraft", 1),
            new ArtifactRef("ep-1:episodeDraft", 2),
            ArtifactTypes.EpisodeDraft,
            ArtifactStatus.Approved,
            "ep-1",
            "Make the ending less abrupt.",
            "alice",
            "The current ending reads as a cut.",
            SampleData.Now,
            ArtifactContentHash.OfText(text),
            new RevisionProvenance
            {
                ProviderId = "fake",
                ModelId = "fake-1",
                RequestId = "req_revision",
                PromptVersion = ArtifactRevisionPromptBuilder.Version,
                PromptHash = new string('b', 64),
            });
        await fixture.Revisions.WriteAsync(fixture.Project.Directory, request, text);
        var output = new StringWriter();

        Assert.Equal(0, await fixture.Command.RepairAsync("demo", output));

        var graph = await fixture.Repository.LoadAsync();
        var result = graph.GetNode(request.Result);
        Assert.Equal(ArtifactStatus.Draft, result.Status);
        Assert.Equal(request.RevisionId, result.RecordId);
        Assert.Equal(request.ContentHash, result.ContentHash);
        Assert.Equal(request.Target, Assert.Single(graph.Inputs(result.Ref)).Parent);
        Assert.Contains("repaired-requests=1", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repair_commits_a_pending_decision_after_an_interruption()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));
        var pending = await fixture.Revisions.BeginDecisionAsync(
            fixture.Project.Directory,
            revision.Request.RevisionId,
            RevisionDecisionKind.Accepted,
            "bob",
            "Clearer ending.",
            SampleData.Now);
        var output = new StringWriter();

        Assert.Equal(0, await fixture.Command.RepairAsync("demo", output));

        Assert.Null(await fixture.Revisions.ReadPendingDecisionAsync(
            fixture.Project.Directory, revision.Request.RevisionId));
        var stored = await fixture.Revisions.ReadAsync(
            fixture.Project.Directory, revision.Request.RevisionId);
        Assert.Equal(RevisionStatus.Accepted, stored.Status);
        Assert.Equal(pending.Record.Sequence, Assert.Single(stored.Decisions).Sequence);
        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(ArtifactStatus.Approved, graph.GetNode(revision.Request.Result).Status);
        Assert.Equal(ArtifactStatus.Superseded, graph.GetNode(revision.Request.Target).Status);
        Assert.Contains("repaired-decisions=1", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reject_without_notes_leaves_the_graph_unchanged()
    {
        using var fixture = await Fixture.CreateAsync();
        await fixture.RequestAsync();
        var revision = Assert.Single(await fixture.Revisions.ReadAllAsync(
            fixture.Project.Directory));

        await Assert.ThrowsAsync<ArgumentException>(
            () => fixture.Command.RejectAsync(
                "demo",
                revision.Request.RevisionId,
                "bob",
                notes: "  ",
                new StringWriter()));

        var graph = await fixture.Repository.LoadAsync();
        Assert.Equal(ArtifactStatus.Draft, graph.GetNode(revision.Request.Result).Status);
        var stored = await fixture.Revisions.ReadAsync(
            fixture.Project.Directory, revision.Request.RevisionId);
        Assert.Empty(stored.Decisions);
    }

    private static RevisionRequest OrphanRequest(string revisionId, string text) =>
        RevisionRequest.Create(
            revisionId,
            "demo",
            new ArtifactRef("ep-1:episodeDraft", 1),
            new ArtifactRef("ep-1:episodeDraft", 2),
            ArtifactTypes.EpisodeDraft,
            ArtifactStatus.Approved,
            "ep-1",
            "Make the ending less abrupt.",
            "alice",
            "The current ending reads as a cut.",
            SampleData.Now,
            ArtifactContentHash.OfText(text),
            new RevisionProvenance
            {
                ProviderId = "fake",
                ModelId = "fake-1",
                RequestId = "req_revision",
                PromptVersion = ArtifactRevisionPromptBuilder.Version,
                PromptHash = new string('b', 64),
            });

    private sealed class FixedRevisionService : IArtifactRevisionService
    {
        public const string RevisedText = "The switchboard hums, then answers.";

        public ArtifactNode? LastTarget { get; private set; }

        public string? LastInstruction { get; private set; }

        public string? LastReason { get; private set; }

        public Task<ArtifactRevisionResult> ReviseAsync(
            ArtifactNode target,
            string targetText,
            string instruction,
            string reason,
            InferenceTarget? inferenceTarget = null,
            CancellationToken cancellationToken = default)
        {
            LastTarget = target;
            LastInstruction = instruction;
            LastReason = reason;
            return Task.FromResult(new ArtifactRevisionResult
            {
                Text = RevisedText,
                ContentHash = ArtifactContentHash.OfText(RevisedText),
                Provenance = new RevisionProvenance
                {
                    ProviderId = "fake",
                    ModelId = "fake-1",
                    RequestId = "req_revision",
                    PromptVersion = ArtifactRevisionPromptBuilder.Version,
                    PromptHash = new string('b', 64),
                    Usage = new TokenUsage
                    {
                        PromptTokens = 10,
                        CompletionTokens = 5,
                        TotalTokens = 15,
                    },
                },
                CreatedAt = SampleData.Now,
            });
        }
    }

    private sealed class Fixture : IDisposable
    {
        private Fixture(
            string root,
            StoredProject project,
            StoredDraft savedDraft,
            ArtifactGraphRepository repository,
            SwitchableGraphStore graphStore,
            RevisionStore revisions,
            FixedRevisionService service,
            RevisionCommand command)
        {
            Root = root;
            Project = project;
            SavedDraft = savedDraft;
            Repository = repository;
            GraphStore = graphStore;
            Revisions = revisions;
            Service = service;
            Command = command;
        }

        public string Root { get; }

        public StoredProject Project { get; }

        public StoredDraft SavedDraft { get; }

        public ArtifactGraphRepository Repository { get; }

        public SwitchableGraphStore GraphStore { get; }

        public RevisionStore Revisions { get; }

        public FixedRevisionService Service { get; }

        public RevisionCommand Command { get; }

        public static async Task<Fixture> CreateAsync(
            string targetStatus = ArtifactStatus.Approved)
        {
            var root = Path.Combine(Path.GetTempPath(), $"storyforge-revision-{Guid.NewGuid():N}");
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = Path.Combine(root, "projects") },
                clock);
            var project = await projects.CreateAsync("demo", "Demo");
            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = Path.Combine(project.Directory, "drafts") },
                clock);
            var brief = SampleData.BriefWithoutLength();
            var draft = SampleData.Draft(brief);
            var saved = await drafts.SaveAsync(
                brief,
                draft,
                new DraftLinter().Lint(brief, draft),
                EpisodePromptBuilder.Version);
            var text = await File.ReadAllTextAsync(saved.TextPath);
            var repository = new ArtifactGraphRepository(new ProjectDatabase(project.Directory));
            var graph = new ArtifactGraph("demo");
            graph.AddNode(ArtifactNode.Create(
                "demo",
                new ArtifactRef("ep-1:episodeDraft", 1),
                ArtifactTypes.EpisodeDraft,
                targetStatus,
                SampleData.Now,
                episodeId: "ep-1",
                recordId: saved.Record.Id,
                contentHash: ArtifactContentHash.OfText(text)));
            await repository.SaveAsync(graph);

            var revisions = new RevisionStore();
            var service = new FixedRevisionService();
            var graphStore = new SwitchableGraphStore(repository);
            var command = new RevisionCommand(
                projects,
                service,
                revisions,
                new ProjectArtifactContentReader(revisions, clock),
                clock,
                _ => graphStore);
            return new Fixture(
                root, project, saved, repository, graphStore, revisions, service, command);
        }

        public async Task RequestAsync()
        {
            Assert.Equal(0, await Command.RequestAsync(
                "demo",
                "ep-1:episodeDraft",
                1,
                "Make the ending less abrupt.",
                "alice",
                "The current ending reads as a cut.",
                inferenceTarget: null,
                new StringWriter()));
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed class SwitchableGraphStore : IArtifactGraphStore
    {
        private readonly IArtifactGraphStore _inner;

        public SwitchableGraphStore(IArtifactGraphStore inner)
        {
            _inner = inner;
        }

        public bool FailSaves { get; set; }

        public Task<ArtifactGraphSnapshot> LoadSnapshotAsync(
            CancellationToken cancellationToken = default) =>
            _inner.LoadSnapshotAsync(cancellationToken);

        public Task SaveAsync(
            ArtifactGraph graph,
            string? expectedRevision,
            CancellationToken cancellationToken = default) =>
            FailSaves
                ? Task.FromException(new IOException("The graph store is unavailable."))
                : _inner.SaveAsync(graph, expectedRevision, cancellationToken);
    }
}
