using System.Text.RegularExpressions;
using StoryForge.Core.Episodes;
using StoryForge.Core.Story;

namespace StoryForge.Core.Qa;

/// <summary>How strongly a continuity finding is supported.</summary>
public enum QaContinuitySeverity
{
    /// <summary>The text directly conflicts with approved canon or the plan.</summary>
    Hard = 0,

    /// <summary>The text may conflict or references something the bible does not establish.</summary>
    Possible,
}

/// <summary>One continuity finding. Findings never change canon.</summary>
public sealed record QaContinuityFinding(
    string Code,
    QaContinuitySeverity Severity,
    string Message,
    string? FactId,
    string? SceneId,
    string Evidence)
{
    public bool IsHard => Severity == QaContinuitySeverity.Hard;
}

/// <summary>The bible and scene metadata a continuity run checks against.</summary>
public sealed record QaContinuityContext(
    EpisodeBrief Brief,
    StoryBible Bible,
    string? EpisodeId = null,
    int? SceneNumber = null,
    string? SceneId = null,
    IReadOnlyList<string>? SceneCharacterIds = null,
    string? LocationId = null,
    IReadOnlyList<string>? SceneProps = null);

/// <summary>
/// Deterministic continuity checks. They deliberately cover only what can be
/// checked without judgement: planned references, cast-to-bible gaps, knowledge
/// state, and simple subject/verb/object canon statements. Anything subtler is
/// left to the continuity judge.
/// </summary>
public sealed class QaContinuityChecker
{
    private static readonly Regex SentencePattern = new(
        @"(?<=[.!?])\s+|\r?\n+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ClausePattern = new(
        @"^(?<verb>is|are|was|were|has|have|knows|know|lives\s+in|works\s+at)\s+(?<object>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public IReadOnlyList<QaContinuityFinding> Check(
        string text,
        QaContinuityContext context)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(context);

        var findings = new List<QaContinuityFinding>();
        AddReferenceFindings(text, context, findings);
        AddCanonFindings(text, context, findings);
        AddKnowledgeFindings(text, context, findings);

        return findings
            .GroupBy(
                finding => (finding.Code, finding.FactId, finding.SceneId, finding.Evidence),
                StringTupleComparer.Instance)
            .Select(group => group.First())
            .OrderBy(finding => finding.Severity)
            .ThenBy(finding => finding.Code, StringComparer.Ordinal)
            .ThenBy(finding => finding.FactId, StringComparer.Ordinal)
            .ToArray();
    }

    private static void AddReferenceFindings(
        string text,
        QaContinuityContext context,
        List<QaContinuityFinding> findings)
    {
        if (context.SceneCharacterIds is { } characterIds)
        {
            foreach (var characterId in characterIds)
            {
                if (context.Bible.FindCharacter(characterId) is null)
                {
                    findings.Add(new QaContinuityFinding(
                        "unknown_character",
                        QaContinuitySeverity.Hard,
                        $"The scene plan references character '{characterId}', which is not in the story bible.",
                        FactId: null,
                        context.SceneId,
                        $"scene plan character: {characterId}"));
                }
            }

            foreach (var character in context.Bible.Characters)
            {
                if (!characterIds.Contains(character.Id, StringComparer.Ordinal)
                    && text.Contains(character.Name, StringComparison.OrdinalIgnoreCase))
                {
                    findings.Add(new QaContinuityFinding(
                        "unplanned_character",
                        QaContinuitySeverity.Possible,
                        $"Character '{character.Name}' appears in the text but is not in the scene plan.",
                        FactId: null,
                        context.SceneId,
                        $"text character: {character.Name}"));
                }
            }
        }

        if (context.LocationId is string locationId)
        {
            var location = context.Bible.FindLocation(locationId);
            if (location is null)
            {
                findings.Add(new QaContinuityFinding(
                    "unknown_location",
                    QaContinuitySeverity.Hard,
                    $"The scene plan references location '{locationId}', which is not in the story bible.",
                    FactId: null,
                    context.SceneId,
                    $"scene plan location: {locationId}"));
            }
            else if (context.SceneProps is { } props)
            {
                foreach (var prop in props)
                {
                    if (!location.Props.Contains(prop, StringComparer.OrdinalIgnoreCase))
                    {
                        findings.Add(new QaContinuityFinding(
                            "unplanned_prop",
                            QaContinuitySeverity.Possible,
                            $"Prop '{prop}' is planned for {location.Name} but is not one of its bible props.",
                            FactId: null,
                            context.SceneId,
                            $"scene plan prop: {prop}"));
                    }
                }
            }

            if (location is not null)
            {
                AddTextReferenceFindings(text, context, location, findings);
            }
        }

        if (context.Bible.Characters.Count == 0)
        {
            return;
        }

        var knownNames = context.Bible.Characters
            .Select(character => character.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var castMember in context.Brief.Cast)
        {
            if (!knownNames.Contains(castMember.Name))
            {
                findings.Add(new QaContinuityFinding(
                    "cast_not_in_bible",
                    QaContinuitySeverity.Possible,
                    $"Cast member '{castMember.Name}' is not established in the story bible.",
                    FactId: null,
                    context.SceneId,
                    $"brief cast: {castMember.Name}"));
            }
        }
    }

    private static void AddTextReferenceFindings(
        string text,
        QaContinuityContext context,
        Location location,
        List<QaContinuityFinding> findings)
    {
        foreach (var other in context.Bible.Locations)
        {
            if (!string.Equals(other.Id, location.Id, StringComparison.Ordinal)
                && text.Contains(other.Name, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(new QaContinuityFinding(
                    "unplanned_location",
                    QaContinuitySeverity.Possible,
                    $"Location '{other.Name}' appears in the text but is not the planned scene location.",
                    FactId: null,
                    context.SceneId,
                    $"text location: {other.Name}"));
            }
        }

        if (context.SceneProps is not { } plannedProps)
        {
            return;
        }

        foreach (var prop in location.Props)
        {
            if (!plannedProps.Contains(prop, StringComparer.OrdinalIgnoreCase)
                && text.Contains(prop, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(new QaContinuityFinding(
                    "unplanned_prop",
                    QaContinuitySeverity.Possible,
                    $"Prop '{prop}' appears in the text but is not in the scene plan.",
                    FactId: null,
                    context.SceneId,
                    $"text prop: {prop}"));
            }
        }
    }

    private static void AddCanonFindings(
        string text,
        QaContinuityContext context,
        List<QaContinuityFinding> findings)
    {
        foreach (var fact in context.Bible.CanonFacts.Where(fact =>
            fact.IsApproved && context.Bible.FindSuperseding(fact.Id) is null))
        {
            if (!TryParseFactClause(fact, out var factVerb, out var factObject))
            {
                continue;
            }

            var subject = Regex.Escape(fact.Subject);
            var clausePattern = new Regex(
                @"\b" + subject + @"\s+(?<verb>is|are|was|were|has|have|knows|know|lives\s+in|works\s+at)\s+(?<object>[^.;!?]+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var negationPattern = new Regex(
                @"\b" + subject
                + @"\s+(?:does\s+not|doesn't|did\s+not|didn't|never)\s+(?<verb>know|have|live\s+in|work\s+at)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (var sentence in SplitSentences(text))
            {
                if (!sentence.Contains(fact.Subject, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var negation = negationPattern.Match(sentence);
                if (negation.Success
                    && string.Equals(
                        CanonicalVerb(negation.Groups["verb"].Value),
                        factVerb,
                        StringComparison.Ordinal))
                {
                    findings.Add(Contradiction(
                        fact, sentence, $"the text negates '{fact.Statement}'", context.SceneId));
                    continue;
                }

                foreach (Match clause in clausePattern.Matches(sentence))
                {
                    if (!string.Equals(
                        CanonicalVerb(clause.Groups["verb"].Value),
                        factVerb,
                        StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var objectText = NormalizeObject(clause.Groups["object"].Value);
                    if (objectText.Length == 0)
                    {
                        continue;
                    }

                    if (objectText.StartsWith("not ", StringComparison.Ordinal)
                        && objectText[4..].Contains(factObject, StringComparison.OrdinalIgnoreCase))
                    {
                        findings.Add(Contradiction(
                            fact, sentence, $"the text negates '{fact.Statement}'", context.SceneId));
                        continue;
                    }

                    if (objectText.Contains(factObject, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    findings.Add(Contradiction(
                        fact,
                        sentence,
                        $"the text says '{objectText}' where canon says '{factObject}'",
                        context.SceneId));
                }
            }
        }
    }

    private static void AddKnowledgeFindings(
        string text,
        QaContinuityContext context,
        List<QaContinuityFinding> findings)
    {
        if (context.EpisodeId is null)
        {
            return;
        }

        var sentences = SplitSentences(text);
        foreach (var character in context.Bible.Characters)
        {
            var state = character.ResolveState(context.EpisodeId, context.SceneNumber);
            var knowledge = character.Knowledge
                .Concat(state?.State.TemporaryKnowledge ?? Array.Empty<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (knowledge.Length == 0)
            {
                continue;
            }

            foreach (var sentence in sentences)
            {
                if (!sentence.Contains(character.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var negation = Regex.Match(
                    sentence,
                    @"\b" + Regex.Escape(character.Name)
                    + @"\s+(?:does\s+not|doesn't|did\s+not|didn't|never)\s+(?<verb>know|have|live\s+in|work\s+at)\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (negation.Success
                    && string.Equals(
                        CanonicalVerb(negation.Groups["verb"].Value), "know", StringComparison.Ordinal))
                {
                    foreach (var entry in knowledge)
                    {
                        if (sentence.Contains(entry, StringComparison.OrdinalIgnoreCase))
                        {
                            findings.Add(new QaContinuityFinding(
                                "knowledge_contradiction",
                                QaContinuitySeverity.Hard,
                                $"{character.Name} is established as knowing '{entry}' but the text negates it.",
                                FactId: null,
                                context.SceneId,
                                TrimEvidence(sentence)));
                        }
                    }

                    continue;
                }

                var knows = Regex.Match(
                    sentence,
                    @"\b" + Regex.Escape(character.Name)
                    + @"\s+(?:knows|know)\s+(?<object>[^.;!?]+)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (!knows.Success)
                {
                    continue;
                }

                var learned = NormalizeObject(knows.Groups["object"].Value);
                if (learned.Length > 0
                    && !knowledge.Any(entry =>
                        learned.Contains(entry, StringComparison.OrdinalIgnoreCase)
                        || entry.Contains(learned, StringComparison.OrdinalIgnoreCase)))
                {
                    findings.Add(new QaContinuityFinding(
                        "unapproved_knowledge",
                        QaContinuitySeverity.Possible,
                        $"{character.Name} knows '{learned}' in the text, but the bible does not establish it.",
                        FactId: null,
                        context.SceneId,
                        TrimEvidence(sentence)));
                }
            }
        }
    }

    private static QaContinuityFinding Contradiction(
        CanonFact fact,
        string sentence,
        string reason,
        string? sceneId) =>
        new(
            "canon_contradiction",
            QaContinuitySeverity.Hard,
            $"Approved canon '{fact.Statement}' conflicts with the text: {reason}.",
            fact.Id,
            sceneId,
            TrimEvidence(sentence));

    private static bool TryParseFactClause(
        CanonFact fact,
        out string verb,
        out string obj)
    {
        verb = string.Empty;
        obj = string.Empty;
        var statement = fact.Statement.Trim();
        var subjectIndex = statement.IndexOf(fact.Subject, StringComparison.OrdinalIgnoreCase);
        if (subjectIndex < 0)
        {
            return false;
        }

        var tail = statement[(subjectIndex + fact.Subject.Length)..].Trim();
        var match = ClausePattern.Match(tail);
        if (!match.Success)
        {
            return false;
        }

        verb = CanonicalVerb(match.Groups["verb"].Value);
        obj = NormalizeObject(match.Groups["object"].Value);
        return obj.Length > 0;
    }

    private static string CanonicalVerb(string verb)
    {
        var normalized = Regex.Replace(verb.Trim().ToLowerInvariant(), @"\s+", " ");
        return normalized switch
        {
            "is" or "are" or "was" or "were" => "be",
            "has" or "have" => "have",
            "knows" or "know" => "know",
            "lives in" or "live in" => "live in",
            "works at" or "work at" => "work at",
            _ => normalized,
        };
    }

    private static string NormalizeObject(string value)
    {
        var text = value.Trim().TrimEnd('.', '!', '?', ';', ',').Trim();
        text = Regex.Replace(text, @"\s+", " ");
        return text.ToLowerInvariant();
    }

    private static IEnumerable<string> SplitSentences(string text) =>
        SentencePattern.Split(text)
            .Select(sentence => sentence.Trim())
            .Where(sentence => sentence.Length > 0);

    private static string TrimEvidence(string sentence) =>
        sentence.Length <= 400 ? sentence : sentence[..400] + "…";

    private sealed class StringTupleComparer : IEqualityComparer<(string, string?, string?, string)>
    {
        public static StringTupleComparer Instance { get; } = new();

        public bool Equals(
            (string, string?, string?, string) x,
            (string, string?, string?, string) y) =>
            string.Equals(x.Item1, y.Item1, StringComparison.Ordinal)
            && string.Equals(x.Item2, y.Item2, StringComparison.Ordinal)
            && string.Equals(x.Item3, y.Item3, StringComparison.Ordinal)
            && string.Equals(x.Item4, y.Item4, StringComparison.Ordinal);

        public int GetHashCode((string, string?, string?, string) obj) =>
            HashCode.Combine(obj.Item1, obj.Item2, obj.Item3, obj.Item4);
    }
}
