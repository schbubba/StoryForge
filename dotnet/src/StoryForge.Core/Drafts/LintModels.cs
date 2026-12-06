using StoryForge.Core.Episodes;

namespace StoryForge.Core.Drafts;

/// <summary>How serious a lint finding is.</summary>
public enum LintSeverity
{
    /// <summary>Worth knowing, not a failure.</summary>
    Info = 0,

    /// <summary>Likely unintended output that a reader would notice.</summary>
    Warning,

    /// <summary>The draft does not satisfy something the brief asked for.</summary>
    Error,
}

/// <summary>One deterministic finding about a draft.</summary>
/// <param name="Code">Stable identifier, for example <c>cast_missing</c>.</param>
/// <param name="Severity">How serious the finding is.</param>
/// <param name="Message">Human-readable explanation with the numbers behind it.</param>
public sealed record LintFinding(string Code, LintSeverity Severity, string Message);

/// <summary>Deterministic checks of one draft against its brief.</summary>
/// <remarks>
/// Only what can be checked without judgement is here. Whether a premise is
/// honoured or a tone is held needs human or model evaluation, not lint.
/// </remarks>
public sealed record LintReport
{
    /// <summary>True when no finding is an <see cref="LintSeverity.Error"/>.</summary>
    public required bool Passed { get; init; }

    public required int WordCount { get; init; }

    /// <summary>Words implied by the brief's target, or <see langword="null"/> when it asked for none.</summary>
    public int? TargetWordCount { get; init; }

    public IReadOnlyList<LintFinding> Findings { get; init; } = Array.Empty<LintFinding>();
}

/// <summary>Assumptions the lint makes explicit because the brief does not state them.</summary>
public sealed record LintOptions
{
    /// <summary>Words per minute used to turn a runtime target into a word target.</summary>
    public int WordsPerMinute { get; init; } = EpisodeLength.DefaultWordsPerMinute;

    /// <summary>Allowed deviation either side of the target, as a fraction (0.25 = ±25%).</summary>
    public double LengthTolerance { get; init; } = 0.25;
}
