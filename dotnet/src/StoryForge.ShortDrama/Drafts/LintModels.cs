using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Drafts;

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

/// <summary>Stable lint codes for constraints that can be repaired deterministically.</summary>
public static class TypedConstraintLint
{
    public const string BannedTerm = "banned_term";

    public const string RequiredMention = "required_mention";

    public const string TooManyScenes = "too_many_scenes";

    /// <summary>Whether a finding can be fixed by rewriting against its typed brief fields.</summary>
    public static bool IsTypedConstraint(string code) =>
        code is BannedTerm or RequiredMention or TooManyScenes;
}

/// <summary>One deterministic finding about a draft.</summary>
/// <param name="Code">Stable identifier, for example <c>cast_missing</c>.</param>
/// <param name="Severity">How serious the finding is.</param>
/// <param name="Message">Human-readable explanation with the numbers behind it.</param>
public sealed record LintFinding(string Code, LintSeverity Severity, string Message)
{
    /// <summary>Whether this finding is one of the typed brief constraints.</summary>
    public bool IsTypedConstraint => TypedConstraintLint.IsTypedConstraint(Code);
}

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
