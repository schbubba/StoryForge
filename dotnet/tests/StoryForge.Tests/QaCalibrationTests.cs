using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Qa;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class QaCalibrationTests
{
    [Fact]
    public void Reports_bias_agreement_uncertainty_and_per_dimension_correlation()
    {
        var samples = new[]
        {
            Sample(4, 3, ("coherence", 4)),
            Sample(3, 3, ("coherence", 3)),
            Sample(5, 4, ("coherence", 5)),
        };

        var report = QaCalibrationReport.From(samples, minimumSamples: 5);

        Assert.Equal(3, report.SampleCount);
        Assert.False(report.MeetsMinimumEvidence);
        Assert.Equal(4, report.MeanJudge, precision: 6);
        Assert.Equal(10d / 3, report.MeanHuman, precision: 6);
        Assert.Equal(2d / 3, report.MeanDifference, precision: 6);
        Assert.Equal(2d / 3, report.MeanAbsoluteDifference, precision: 6);
        Assert.True(report.DifferenceStandardError > 0);
        Assert.Equal(0.8660254, report.Correlation!.Value, precision: 6);
        Assert.True(report.IsOptimistic);
        Assert.Equal(3, Assert.Single(report.Dimensions).SampleCount);
        Assert.Equal(0.8660254, report.Dimensions[0].Correlation!.Value, precision: 6);
        Assert.Equal(QaJudgePromptBuilder.Version, report.PromptVersion);
        Assert.Equal("judge-provider", report.Provider);
        Assert.Equal("judge-model", report.Model);
        Assert.False(report.CanInfluenceRouting);
        Assert.False(report.CanInfluenceApproval);
    }

    [Fact]
    public void Dimension_bias_compares_with_the_overall_human_score()
    {
        var samples = new[]
        {
            Sample(4, 3, ("coherence", 5), ("dialogue", 2)),
            Sample(4, 3, ("coherence", 4), ("dialogue", 3)),
        };

        var report = QaCalibrationReport.From(samples);

        var coherence = Assert.Single(
            report.Dimensions.Where(item => item.Name == "coherence"));
        var dialogue = Assert.Single(
            report.Dimensions.Where(item => item.Name == "dialogue"));

        Assert.Equal(3, coherence.MeanOverallHuman, precision: 6);
        Assert.Equal(3, dialogue.MeanOverallHuman, precision: 6);
        Assert.Equal(1.5, coherence.MeanDifferenceFromOverallHuman, precision: 6);
        Assert.Equal(-0.5, dialogue.MeanDifferenceFromOverallHuman, precision: 6);
        Assert.Equal(1.5, coherence.MeanAbsoluteDifferenceFromOverallHuman, precision: 6);
        Assert.Equal(0.5, dialogue.MeanAbsoluteDifferenceFromOverallHuman, precision: 6);
        Assert.Null(coherence.Correlation);
        Assert.True(coherence.IsOptimistic);
        Assert.False(dialogue.IsOptimistic);
    }

    [Fact]
    public void Empty_calibration_is_explicit_and_does_not_claim_evidence()
    {
        var report = QaCalibrationReport.From(Array.Empty<QaCalibrationSample>());

        Assert.Equal(0, report.SampleCount);
        Assert.False(report.MeetsMinimumEvidence);
        Assert.Null(report.Correlation);
        Assert.Empty(report.Dimensions);
        Assert.Null(report.Difference95);
    }

    [Fact]
    public async Task Reads_a_human_rating_with_its_timestamp()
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
            await store.RateAsync(saved.Record.Id, 4, "  Tight middle.  ");

            var rating = await store.ReadRatingAsync(saved.Record.Id);

            Assert.NotNull(rating);
            Assert.Equal(4, rating!.Score);
            Assert.Equal("Tight middle.", rating.Notes);
            Assert.Equal(SampleData.Now, rating.RatedAt);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Calibrates_only_rated_episode_drafts_and_prints_evidence()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.BriefWithoutLength();
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var reports = new QaReportStore(new FixedTimeProvider(SampleData.Now));

            var first = await SaveRatedDraftAsync(store, brief, 3);
            var second = await SaveRatedDraftAsync(store, brief, 5);
            await WriteJudgmentAsync(reports, first, judgeScore: 4);
            await WriteJudgmentAsync(reports, second, judgeScore: 4);
            await WriteDeterministicOnlyAsync(reports, first);

            var command = NewCommand(reports);
            var output = new StringWriter();
            var exitCode = await command.ExecuteAsync(store, minimumSamples: 2, output);

            Assert.Equal(0, exitCode);
            var text = output.ToString();
            Assert.Contains("samples=2 minimum=2 meets-minimum=true", text, StringComparison.Ordinal);
            Assert.Contains("judge=4.00 human=4.00 bias=0.00", text, StringComparison.Ordinal);
            Assert.Contains("correlation=", text, StringComparison.Ordinal);
            Assert.Contains("dimension=coherence", text, StringComparison.Ordinal);
            Assert.Contains(
                "human-overall=4.00 bias-vs-overall-human=0.00",
                text,
                StringComparison.Ordinal);
            Assert.Contains("provider=mock model=judge-model", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Stale_report_hash_is_not_calibrated()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.BriefWithoutLength();
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var reports = new QaReportStore(new FixedTimeProvider(SampleData.Now));
            var saved = await SaveRatedDraftAsync(store, brief, 4);
            var artifact = QaArtifact.Create(
                saved.Record.Id,
                ArtifactTypes.EpisodeDraft,
                ArtifactContentHash.OfText("Text the judge saw."),
                recordId: saved.Record.Id);
            await reports.WriteAsync(
                saved.Directory,
                artifact,
                new QaDeterministicReport
                {
                    WordCount = 4,
                    Findings = Array.Empty<QaFinding>(),
                },
                Judgment(5));

            var output = new StringWriter();
            await NewCommand(reports).ExecuteAsync(store, minimumSamples: 1, output);

            Assert.Contains("samples=0", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Multiple_judgments_for_one_hash_count_once()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.BriefWithoutLength();
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var reports = new QaReportStore(new FixedTimeProvider(SampleData.Now));
            var saved = await SaveRatedDraftAsync(store, brief, 3);
            await WriteJudgmentAsync(reports, saved, judgeScore: 4);
            await WriteJudgmentAsync(reports, saved, judgeScore: 5);

            var output = new StringWriter();
            await NewCommand(reports).ExecuteAsync(store, minimumSamples: 1, output);

            Assert.Contains("samples=1", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Hash_bound_sidecar_rating_wins_over_the_legacy_rating()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.BriefWithoutLength();
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var reports = new QaReportStore(new FixedTimeProvider(SampleData.Now));
            var ratings = new QaRatingStore(new FixedTimeProvider(SampleData.Now));
            var saved = await SaveRatedDraftAsync(store, brief, 3);
            await WriteJudgmentAsync(reports, saved, judgeScore: 4);
            await ratings.WriteAsync(
                saved.Directory,
                saved.Record.Id,
                ArtifactContentHash.OfText("The switchboard hums."),
                5,
                "The sidecar is the newer signal.");

            var output = new StringWriter();
            await new QaCalibrationCommand(
                    reports,
                    ratings,
                    new QaTargetReader(new QaDeterministicChecker()))
                .ExecuteAsync(store, minimumSamples: 1, output);

            Assert.Contains("human=5.00", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Keeps_separate_judge_configurations_for_the_same_hash()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.BriefWithoutLength();
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var reports = new QaReportStore(new FixedTimeProvider(SampleData.Now));
            var saved = await SaveRatedDraftAsync(store, brief, 4);
            await WriteJudgmentAsync(reports, saved, 4, "provider-a", "model-a");
            await WriteJudgmentAsync(reports, saved, 5, "provider-b", "model-b");

            var output = new StringWriter();
            await NewCommand(reports).ExecuteAsync(store, minimumSamples: 1, output);

            var text = output.ToString();
            Assert.Contains("samples=1", text, StringComparison.Ordinal);
            Assert.Contains("provider=provider-a model=model-a", text, StringComparison.Ordinal);
            Assert.Contains("provider=provider-b model=model-b", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Newest_human_rating_wins_between_sidecar_and_legacy_record()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.BriefWithoutLength();
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now.AddMinutes(2)));
            var reports = new QaReportStore(new FixedTimeProvider(SampleData.Now));
            var ratings = new QaRatingStore(new FixedTimeProvider(SampleData.Now));
            var saved = await SaveRatedDraftAsync(store, brief, 3);
            await WriteJudgmentAsync(reports, saved, 4);
            await ratings.WriteAsync(
                saved.Directory,
                saved.Record.Id,
                ArtifactContentHash.OfText("The switchboard hums."),
                5,
                null);

            var output = new StringWriter();
            await new QaCalibrationCommand(
                    reports,
                    ratings,
                    new QaTargetReader(new QaDeterministicChecker()))
                .ExecuteAsync(store, minimumSamples: 1, output);

            Assert.Contains("human=3.00", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rates_a_generated_scene_from_an_outline_first_episode()
    {
        var root = NewRoot();
        try
        {
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var stored = await store.SaveOutlineStageAsync(
                SampleData.Brief(),
                SampleData.Outline(),
                OutlineReview.Draft,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.Outline,
                    EpisodePromptBuilder.OutlineVersion,
                    new string('a', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.Outline }),
                DraftRecordScope.Flat,
                new[] { "mara" },
                Array.Empty<string>(),
                Array.Empty<string>());
            var approved = await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var plan = EpisodeScenePlanBuilder.Create(
                approved.Outline,
                approved.Brief,
                approved.AllowedCharacterIds.ToHashSet(StringComparer.Ordinal),
                approved.AllowedLocationIds.ToHashSet(StringComparer.Ordinal));
            await store.SaveScenePlanAsync(
                approved,
                plan,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.ScenePlan,
                    EpisodePromptBuilder.ScenePlanVersion,
                    new string('b', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.ScenePlan }));
            var scene = plan.Scenes[0];
            var draft = SampleData.Draft(approved.Brief) with
            {
                Text = "The switchboard hums.",
                PromptHash = new string('c', 64),
            };
            await store.SaveSceneAsync(
                approved,
                scene,
                draft,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.SceneGeneration,
                    EpisodePromptBuilder.SceneVersion,
                    new string('c', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.Scene }));
            var ratings = new QaRatingStore(new FixedTimeProvider(SampleData.Now));
            var command = new QaCommand(
                new QaTargetReader(new QaDeterministicChecker()),
                new QaReportStore(new FixedTimeProvider(SampleData.Now)),
                ratings: ratings);

            var exitCode = await command.RateAsync(
                store, Path.GetFileName(approved.Directory), scene.Id, 5, null, TextWriter.Null);

            Assert.Equal(0, exitCode);
            var rating = Assert.Single(await ratings.ReadAllAsync(approved.Directory));
            Assert.Equal(5, rating.Rating.Score);
            Assert.Contains(scene.Id, rating.Rating.ArtifactId, StringComparison.Ordinal);
            Assert.Equal(
                ArtifactContentHash.OfText("The switchboard hums."),
                rating.Rating.ContentHash);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Calibration_skips_scene_reports_without_a_human_rating()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.BriefWithoutLength();
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var reports = new QaReportStore(new FixedTimeProvider(SampleData.Now));

            var saved = await SaveRatedDraftAsync(store, brief, 4);
            var artifact = QaArtifact.Create(
                saved.Record.Id + ":scene-01",
                ArtifactTypes.Scene,
                ArtifactContentHash.OfText("The switchboard hums."),
                recordId: saved.Record.Id);
            await reports.WriteAsync(
                saved.Directory,
                artifact,
                new QaDeterministicReport
                {
                    WordCount = 3,
                    Findings = Array.Empty<QaFinding>(),
                },
                Judgment(5));

            var output = new StringWriter();
            await NewCommand(reports)
                .ExecuteAsync(store, minimumSamples: 1, output);

            Assert.Contains("samples=0", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static QaCalibrationCommand NewCommand(QaReportStore reports) =>
        new(reports, new QaRatingStore(new FixedTimeProvider(SampleData.Now)),
            new QaTargetReader(new QaDeterministicChecker()));

    private static async Task<StoredDraft> SaveRatedDraftAsync(
        DraftStore store,
        EpisodeBrief brief,
        int score)
    {
        var draft = SampleData.Draft(brief);
        var lint = new DraftLinter().Lint(brief, draft);
        var saved = await store.SaveAsync(
            brief, draft, lint, EpisodePromptBuilder.Version);
        await store.RateAsync(saved.Record.Id, score, null);
        return saved;
    }

    private static Task<StoredQaReport> WriteJudgmentAsync(
        QaReportStore reports,
        StoredDraft saved,
        int judgeScore,
        string provider = "mock",
        string model = "judge-model")
    {
        var artifact = QaArtifact.Create(
            saved.Record.Id,
            ArtifactTypes.EpisodeDraft,
            ArtifactContentHash.OfText("The switchboard hums."),
            recordId: saved.Record.Id);
        return reports.WriteAsync(
            saved.Directory,
            artifact,
            new QaDeterministicReport
            {
                WordCount = 3,
                Findings = Array.Empty<QaFinding>(),
            },
            Judgment(judgeScore, provider, model));
    }

    private static Task<StoredQaReport> WriteDeterministicOnlyAsync(
        QaReportStore reports,
        StoredDraft saved)
    {
        var artifact = QaArtifact.Create(
            saved.Record.Id,
            ArtifactTypes.EpisodeDraft,
            ArtifactContentHash.OfText("The switchboard hums."),
            recordId: saved.Record.Id);
        return reports.WriteAsync(
            saved.Directory,
            artifact,
            new QaDeterministicReport
            {
                WordCount = 3,
                Findings = Array.Empty<QaFinding>(),
            });
    }

    private static QaCalibrationSample Sample(
        int judge,
        int human,
        params (string Name, int Score)[] dimensions) =>
        new(
            "record",
            new string('a', 64),
            judge,
            human,
            SampleData.Now,
            SampleData.Now,
            "judge-provider",
            "judge-model",
            QaJudgePromptBuilder.Version,
            dimensions.ToDictionary(
                item => item.Name,
                item => (double)item.Score,
                StringComparer.Ordinal));

    private static QaJudgment Judgment(
        int score,
        string provider = "mock",
        string model = "judge-model") => new()
    {
        ProviderId = provider,
        ModelId = model,
        RequestId = "req_judge",
        PromptVersion = QaJudgePromptBuilder.Version,
        PromptHash = new string('a', 64),
        JudgedAt = SampleData.Now,
        Summary = "A controlled episode.",
        Dimensions = QaJudgePromptBuilder.DimensionNames
            .Select(name => QaJudgeDimension.Create(name, score, "Concrete evidence."))
            .ToArray(),
    };

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-calibration-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
