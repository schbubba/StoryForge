using System.Globalization;

using StoryForge.App;

namespace StoryForge.Tests;

/// <summary>
/// Every CLI number reads the invariant culture. The tests run under a culture
/// whose positive sign is not <c>+</c>, so a current-culture parse of
/// <c>"+2"</c> fails while the invariant parse must still read 2.
/// </summary>
public sealed class NumericArgumentCultureTests
{
    [Fact]
    public void The_shared_parser_reads_a_signed_integer() =>
        WithCulture(SignedCulture(), () =>
        {
            Assert.True(NumericArguments.TryParseInteger("+42", out var parsed));
            Assert.Equal(42, parsed);
        });

    [Fact]
    public void Batch_concurrency_and_sample_seed_read_numbers() =>
        WithCulture(SignedCulture(), () =>
        {
            var parsed = BatchCommandArguments.Parse(new[]
            {
                "batch", "start", "--project", "demo", "--manifest", "batch.json",
                "--concurrency", "+2", "--sample-seed", "+7",
            });

            Assert.Null(parsed.Error);
            Assert.Equal(2, parsed.Concurrency);
            Assert.Equal(7, parsed.QaSampleSeed);
        });

    [Fact]
    public void Qa_minimum_samples_and_score_read_numbers() =>
        WithCulture(SignedCulture(), () =>
        {
            var calibrate = QaCommandArguments.Parse(
                new[] { "qa", "calibrate", "--min-samples", "+3" });
            var rated = QaCommandArguments.Parse(
                new[] { "qa", "rate", "--id", "rec", "--score", "+4" });

            Assert.Null(calibrate.Error);
            Assert.Equal(3, calibrate.MinimumSamples);
            Assert.Null(rated.Error);
            Assert.Equal(4, rated.Score);
        });

    [Fact]
    public void Revision_version_reads_a_number() =>
        WithCulture(SignedCulture(), () =>
        {
            var parsed = RevisionCommandArguments.Parse(new[]
            {
                "revision", "request", "--project", "demo", "--artifact", "ep-1:episodeDraft",
                "--version", "+2", "--instruction", "Tighten the ending.",
                "--author", "alice", "--reason", "Pacing.",
            });

            Assert.Null(parsed.Error);
            Assert.Equal(2, parsed.Version);
        });

    [Fact]
    public void A_decimal_reads_the_invariant_point() =>
        WithCulture(new CultureInfo("de-DE"), () =>
        {
            // de-DE reads '.' as a group separator: a current-culture parse
            // would return 15, not 1.5.
            Assert.True(NumericArguments.TryParseDecimal("1.5", out var parsed));
            Assert.Equal(1.5, parsed);
        });

    [Fact]
    public void A_cli_decimal_reads_the_invariant_point() =>
        WithCulture(new CultureInfo("de-DE"), () =>
        {
            var parsed = EpisodeCommandArguments.Parse(new[]
            {
                "episode", "assemble", "--id", "record-1", "--project", "demo",
                "--episode", "ep-1", "--out", "episode.mp4", "--loudness", "-12.5",
            });

            Assert.Null(parsed.Error);
            Assert.Equal(-12.5, parsed.LoudnessLufs);
        });

    [Fact]
    public void A_negative_integer_reads_the_invariant_sign() =>
        WithCulture(SignedCulture(), () =>
        {
            var parsed = BatchCommandArguments.Parse(new[]
            {
                "batch", "start", "--project", "demo", "--manifest", "batch.json",
                "--sample-seed", "-2",
            });

            Assert.Null(parsed.Error);
            Assert.Equal(-2, parsed.QaSampleSeed);
        });

    [Fact]
    public void An_unreadable_number_keeps_its_message() =>
        WithCulture(SignedCulture(), () =>
        {
            var parsed = BatchCommandArguments.Parse(new[]
            {
                "batch", "start", "--project", "demo", "--manifest", "batch.json",
                "--concurrency", "many",
            });

            Assert.Equal(BatchAction.Help, parsed.Action);
            Assert.Contains("positive integer", parsed.Error, StringComparison.Ordinal);
        });

    private static CultureInfo SignedCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        // Signs the invariant culture does not use: a current-culture parse of
        // "+2" or "-2", or one that ignores the invariant grammar, fails here.
        culture.NumberFormat.PositiveSign = "++";
        culture.NumberFormat.NegativeSign = "\u2212\u2212";
        return culture;
    }

    private static void WithCulture(CultureInfo culture, Action body)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            body();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
