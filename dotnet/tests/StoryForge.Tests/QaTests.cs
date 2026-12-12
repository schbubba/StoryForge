using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Qa;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class QaTests
{
    [Fact]
    public void Scene_checks_use_the_scene_target_and_do_not_require_the_whole_cast()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(targetWords: 100),
            cast: new[]
            {
                CastMember.Create("mara", "Mara", "Lead"),
                CastMember.Create("joe", "Joe", "Supporting"),
            });
        var checker = new QaDeterministicChecker();

        var scene = checker.Check(brief, "The switchboard hums.", "scene-01", 40);
        var draft = checker.Check(brief, "The switchboard hums.");

        Assert.Equal(3, scene.WordCount);
        Assert.Equal(40, scene.TargetWordCount);
        Assert.Contains(scene.Findings, finding => finding.Code == "length_too_short");
        Assert.DoesNotContain(scene.Findings, finding => finding.Code == "cast_missing");
        Assert.Contains(draft.Findings, finding => finding.Code == "cast_missing");
    }

    [Fact]
    public async Task Writes_each_report_as_a_new_file_and_reads_it_back()
    {
        var root = NewRoot();
        try
        {
            var checker = new QaDeterministicChecker();
            var brief = SampleData.BriefWithoutLength();
            var artifact = QaArtifact.Create(
                "episode-1:episodeDraft",
                ArtifactTypes.EpisodeDraft,
                ArtifactContentHash.OfText("The switchboard hums."),
                recordId: "episode-1");
            var report = checker.Check(brief, "The switchboard hums.");
            var store = new QaReportStore(new FixedTimeProvider(SampleData.Now));

            var first = await store.WriteAsync(root, artifact, report);
            var second = await store.WriteAsync(root, artifact, report);
            var reports = await store.ReadAllAsync(root);

            Assert.NotEqual(first.Path, second.Path);
            Assert.Equal(2, reports.Count);
            Assert.All(reports, stored => Assert.True(File.Exists(stored.Path)));
            Assert.Equal(artifact.ContentHash, reports[0].Report.Artifact.ContentHash);
            Assert.Equal(report.Findings.Count, reports[0].Report.Deterministic.Findings.Count);
            Assert.Null(reports[0].Report.Judgment);
            Assert.Contains(reports, stored => stored.Report.ReportId == first.Report.ReportId);
            Assert.Contains(reports, stored => stored.Report.ReportId == second.Report.ReportId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_a_legacy_draft_without_modifying_its_record()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 100));
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var saved = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);
            var original = await File.ReadAllTextAsync(saved.RecordPath);
            var reports = new QaReportStore(new FixedTimeProvider(SampleData.Now));
            var command = new QaCommand(new QaTargetReader(new QaDeterministicChecker()), reports);
            var output = new StringWriter();

            var exitCode = await command.ReportAsync(
                store, saved.Record.Id, sceneId: null, output);

            Assert.Equal(0, exitCode);
            var text = output.ToString();
            Assert.Contains($"artifact={saved.Record.Id}", text, StringComparison.Ordinal);
            Assert.Contains("type=episodeDraft", text, StringComparison.Ordinal);
            Assert.Contains("passed=false", text, StringComparison.Ordinal);
            Assert.Contains("length_too_short", text, StringComparison.Ordinal);
            Assert.Equal(original, await File.ReadAllTextAsync(saved.RecordPath));

            var listed = new StringWriter();
            Assert.Equal(0, await command.ListAsync(store, saved.Record.Id, listed));
            Assert.Contains("report=qa-", listed.ToString(), StringComparison.Ordinal);
            Assert.Contains("passed=false", listed.ToString(), StringComparison.Ordinal);
            Assert.Contains("judge=-", listed.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Scopes_reports_to_the_requested_artifact()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.BriefWithoutLength();
            var report = new QaDeterministicChecker().Check(brief, "The switchboard hums.");
            var store = new QaReportStore(new FixedTimeProvider(SampleData.Now));
            var draft = QaArtifact.Create(
                "episode-1:episodeDraft",
                ArtifactTypes.EpisodeDraft,
                ArtifactContentHash.OfText("The switchboard hums."));
            var scene = QaArtifact.Create(
                "episode-1:scene-01",
                ArtifactTypes.Scene,
                ArtifactContentHash.OfText("The switchboard hums."));

            await store.WriteAsync(root, draft, report);
            await store.WriteAsync(root, scene, report);

            var draftReports = await store.ReadAllAsync(root, draft.ArtifactId);
            var sceneReports = await store.ReadAllAsync(root, scene.ArtifactId);

            Assert.Equal(draft.ArtifactId, Assert.Single(draftReports).Report.Artifact.ArtifactId);
            Assert.Equal(scene.ArtifactId, Assert.Single(sceneReports).Report.Artifact.ArtifactId);
            Assert.Equal(2, (await store.ReadAllAsync(root)).Count);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_legacy_record_path_outside_the_drafts_directory()
    {
        var root = NewRoot();
        var outside = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(outside);
            await File.WriteAllTextAsync(
                Path.Combine(outside, "record.json"),
                """
                {
                  "schemaVersion": 1,
                  "id": "outside",
                  "createdAt": "2026-12-01T00:00:00+00:00",
                  "promptVersion": "episode-v0",
                  "brief": { "title": "Outside" },
                  "draft": { "finished": true }
                }
                """);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var reader = new QaTargetReader(new QaDeterministicChecker());

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => reader.LoadAsync(store, outside));

            Assert.Contains("must be a single directory name", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(outside);
        }
    }

    [Fact]
    public async Task Records_a_human_rating_bound_to_the_artifact_hash()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.BriefWithoutLength();
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var saved = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);
            var ratings = new QaRatingStore(new FixedTimeProvider(SampleData.Now));
            var command = new QaCommand(
                new QaTargetReader(new QaDeterministicChecker()),
                new QaReportStore(new FixedTimeProvider(SampleData.Now)),
                ratings: ratings);
            var output = new StringWriter();

            var exitCode = await command.RateAsync(
                store, saved.Record.Id, sceneId: null, score: 4, "  Tight middle.  ", output);

            Assert.Equal(0, exitCode);
            Assert.Contains("score=4", output.ToString(), StringComparison.Ordinal);
            var stored = Assert.Single(await ratings.ReadAllAsync(saved.Directory));
            Assert.Equal(4, stored.Rating.Score);
            Assert.Equal("Tight middle.", stored.Rating.Notes);
            Assert.Equal(
                ArtifactContentHash.OfText("The switchboard hums."),
                stored.Rating.ContentHash);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Refuses_to_read_a_report_whose_file_name_does_not_match_its_id()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "qa");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "wrong.json"),
                """
                {
                  "schemaVersion": 1,
                  "reportId": "right",
                  "createdAt": "2026-12-06T09:30:00+00:00",
                  "artifact": {
                    "artifactId": "episode-1",
                    "artifactType": "episodeDraft",
                    "contentHash": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
                  },
                  "deterministic": {
                    "wordCount": 3,
                    "findings": []
                  }
                }
                """);
            var store = new QaReportStore(new FixedTimeProvider(SampleData.Now));

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.ReadAllAsync(root));

            Assert.Contains("does not match", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-qa-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
