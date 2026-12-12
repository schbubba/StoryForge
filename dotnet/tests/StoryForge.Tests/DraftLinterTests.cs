using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftLinterTests
{
    private readonly DraftLinter _linter = new();

    [Fact]
    public void Passes_a_plain_draft_when_the_brief_sets_no_length()
    {
        var brief = SampleData.Brief(length: new EpisodeLength());

        var report = _linter.Lint(brief, Draft(brief, "The switchboard hums."));

        Assert.True(report.Passed);
        Assert.Empty(report.Findings);
        Assert.Equal(3, report.WordCount);
        Assert.Null(report.TargetWordCount);
    }

    [Fact]
    public void Fails_a_draft_below_the_minimum_length()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 100));

        var report = _linter.Lint(brief, Draft(brief, "Mara waits."));

        Assert.False(report.Passed);
        var finding = Assert.Single(report.Findings);
        Assert.Equal("length_too_short", finding.Code);
        Assert.Equal(LintSeverity.Error, finding.Severity);
        Assert.Contains("2 words", finding.Message, StringComparison.Ordinal);
        Assert.Contains("minimum 75", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Warns_above_the_maximum_length_without_failing()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 10));
        const string Text =
            "one two three four five six seven eight nine ten eleven twelve "
            + "thirteen fourteen fifteen sixteen seventeen eighteen nineteen twenty";

        var report = _linter.Lint(brief, Draft(brief, Text));

        Assert.True(report.Passed);
        var finding = Assert.Single(report.Findings);
        Assert.Equal("length_too_long", finding.Code);
        Assert.Equal(LintSeverity.Warning, finding.Severity);
        Assert.Contains("maximum 13", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Converts_minutes_to_words_at_the_documented_rate()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetMinutes: 2));

        var report = _linter.Lint(brief, Draft(brief, "Mara waits."));

        Assert.Equal(280, report.TargetWordCount);
        Assert.Contains(
            report.Findings,
            finding => finding.Code == "length_too_short"
                && finding.Message.Contains("target is 280", StringComparison.Ordinal));
    }

    [Fact]
    public void Prefers_an_explicit_word_target_over_minutes()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(targetMinutes: 10, targetWords: 50));

        var report = _linter.Lint(brief, Draft(brief, "Mara waits."));

        Assert.Equal(50, report.TargetWordCount);
    }

    [Fact]
    public void Reports_each_missing_cast_member()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(),
            cast: new[]
            {
                CastMember.Create("Mara Vance", "Dispatcher"),
                CastMember.Create("Sam Okafor", "Caller"),
            });

        var report = _linter.Lint(brief, Draft(brief, "Mara Vance waits by the radio."));

        var finding = Assert.Single(report.Findings);
        Assert.Equal("cast_missing", finding.Code);
        Assert.Contains("Sam Okafor", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Matches_cast_names_ignoring_case()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(),
            cast: new[] { CastMember.Create("Mara Vance") });

        var report = _linter.Lint(brief, Draft(brief, "mara vance waits by the radio."));

        Assert.True(report.Passed);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Fails_a_truncated_draft()
    {
        var brief = SampleData.Brief(length: new EpisodeLength());

        var report = _linter.Lint(
            brief,
            Draft(brief, "The switchboard hums and then", FinishReason.Length));

        var finding = Assert.Single(report.Findings);
        Assert.Equal("truncated", finding.Code);
        Assert.Equal(LintSeverity.Error, finding.Severity);
        Assert.False(report.Passed);
    }

    [Fact]
    public void Warns_when_generation_finishes_for_another_reason()
    {
        var brief = SampleData.Brief(length: new EpisodeLength());

        var report = _linter.Lint(
            brief,
            Draft(brief, "The switchboard hums.", FinishReason.ContentFilter));

        var finding = Assert.Single(report.Findings);
        Assert.Equal("finish_reason", finding.Code);
        Assert.Equal(LintSeverity.Warning, finding.Severity);
        Assert.True(report.Passed);
    }

    [Fact]
    public void Warns_about_borrowed_markdown_formatting()
    {
        var brief = SampleData.Brief(length: new EpisodeLength());

        var report = _linter.Lint(brief, Draft(brief, "# Act One\n**The switchboard hums.**"));

        Assert.Equal(
            new[] { "markdown_heading", "markdown_emphasis" },
            report.Findings.Select(finding => finding.Code).ToArray());
        Assert.True(report.Passed);
    }

    [Fact]
    public void Warns_when_the_draft_opens_with_meta_text()
    {
        var brief = SampleData.Brief(length: new EpisodeLength());

        var report = _linter.Lint(
            brief,
            Draft(brief, "Title: The Quiet Part\nThe switchboard hums."));

        var finding = Assert.Single(report.Findings);
        Assert.Equal("meta_text", finding.Code);
        Assert.Equal(LintSeverity.Warning, finding.Severity);
    }

    [Fact]
    public void Warns_about_a_repeated_sentence()
    {
        var brief = SampleData.Brief(length: new EpisodeLength());
        const string Sentence =
            "The switchboard hums and nobody answers it for a very long time.";

        var report = _linter.Lint(brief, Draft(brief, $"{Sentence} {Sentence}"));

        var finding = Assert.Single(report.Findings);
        Assert.Equal("repeated_sentence", finding.Code);
        Assert.Contains("2 times", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Fails_an_empty_draft()
    {
        var brief = SampleData.Brief(length: new EpisodeLength());

        var report = _linter.Lint(brief, Draft(brief, "   \n  "));

        var finding = Assert.Single(report.Findings);
        Assert.Equal("empty_draft", finding.Code);
        Assert.False(report.Passed);
        Assert.Equal(0, report.WordCount);
    }

    [Fact]
    public void Produces_the_same_findings_in_the_same_order()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(targetWords: 100),
            cast: new[] { CastMember.Create("Sam Okafor") });

        var first = _linter.Lint(brief, Draft(brief, "**Mara waits.**"));
        var second = _linter.Lint(brief, Draft(brief, "**Mara waits.**"));

        Assert.Equal(
            first.Findings.Select(finding => (finding.Code, finding.Message)),
            second.Findings.Select(finding => (finding.Code, finding.Message)));
    }

    [Fact]
    public void Fails_a_banned_term_case_insensitively()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(),
            bannedTerms: new[] { "ghost" });

        var report = _linter.Lint(brief, Draft(brief, "A GHOST waits by the radio."));

        Assert.False(report.Passed);
        var finding = Assert.Single(report.Findings);
        Assert.Equal("banned_term", finding.Code);
        Assert.Contains("'ghost'", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Does_not_match_a_banned_term_inside_a_longer_word()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(),
            bannedTerms: new[] { "ghost" });

        var report = _linter.Lint(brief, Draft(brief, "Ghosts gather by the radio."));

        Assert.True(report.Passed);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Fails_a_banned_phrase()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(),
            bannedTerms: new[] { "cell phone" });

        var report = _linter.Lint(brief, Draft(brief, "Her cell phone rings twice."));

        var finding = Assert.Single(report.Findings);
        Assert.Equal("banned_term", finding.Code);
    }

    [Fact]
    public void Fails_a_missing_required_mention()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(),
            requiredMentions: new[] { "sea salt" });

        var report = _linter.Lint(brief, Draft(brief, "The jar sits on the table."));

        var finding = Assert.Single(report.Findings);
        Assert.Equal("required_mention", finding.Code);
        Assert.Contains("sea salt", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Matches_required_mentions_ignoring_case()
    {
        var brief = SampleData.Brief(
            length: new EpisodeLength(),
            requiredMentions: new[] { "sea salt" });

        var report = _linter.Lint(brief, Draft(brief, "She labels the SEA SALT jar."));

        Assert.True(report.Passed);
        Assert.Empty(report.Findings);
    }

    [Fact]
    public void Fails_when_the_draft_has_too_many_scenes()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(), maxScenes: 2);
        var text = "One.\n***\nTwo.\n***\nThree.";

        var report = _linter.Lint(brief, Draft(brief, text));

        var finding = Assert.Single(report.Findings);
        Assert.Equal("too_many_scenes", finding.Code);
        Assert.Contains("3 scenes", finding.Message, StringComparison.Ordinal);
        Assert.Contains("maximum is 2", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Accepts_a_scene_count_at_the_limit_and_ignores_the_divider_as_markdown()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(), maxScenes: 2);
        var text = "The switchboard hums.\n***\nNobody answers it.";

        var report = _linter.Lint(brief, Draft(brief, text));

        Assert.True(report.Passed);
        Assert.Empty(report.Findings);
    }

    private static EpisodeDraft Draft(
        EpisodeBrief brief,
        string text,
        FinishReason finishReason = FinishReason.Stop) => new()
    {
        Brief = brief,
        Text = text,
        ProviderId = "mock",
        ModelId = "mock-7b",
        RequestId = "req_9",
        FinishReason = finishReason,
        CreatedAt = SampleData.Now,
    };
}
