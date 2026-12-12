using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace StoryForge.ShortDrama.Jobs;

/// <summary>How a batch chooses artifacts for expensive QA review.</summary>
public enum QaSamplingMode
{
    None,
    First,
    QuarterPoints,
    Rate,
}

/// <summary>One item's sampling decision and the reason recorded with it.</summary>
public sealed record QaSampleDecision(string ItemId, bool Sampled, string Reason);

/// <summary>
/// A reproducible sampling plan. Deterministic QA still runs for every item;
/// this plan only selects which items also receive an expensive judge or human
/// review.
/// </summary>
public sealed record QaSamplingPlan(
    QaSamplingMode Mode,
    int Count = 0,
    double Rate = 0,
    int Seed = 0)
{
    public static QaSamplingPlan None => new(QaSamplingMode.None);

    public static QaSamplingPlan First(int count) =>
        count > 0
            ? new QaSamplingPlan(QaSamplingMode.First, Count: count)
            : throw new ArgumentOutOfRangeException(nameof(count), count, "Count must be positive.");

    public static QaSamplingPlan QuarterPoints => new(QaSamplingMode.QuarterPoints);

    public static QaSamplingPlan RateOf(double rate, int seed = 0) =>
        rate is > 0 and <= 1
            ? new QaSamplingPlan(QaSamplingMode.Rate, Rate: rate, Seed: seed)
            : throw new ArgumentOutOfRangeException(
                nameof(rate), rate, "Rate must be greater than zero and at most one.");

    /// <summary>Parses <c>none</c>, <c>first:N</c>, <c>quarters</c> or <c>rate:R</c>.</summary>
    public static QaSamplingPlan Parse(string? value)
    {
        var text = string.IsNullOrWhiteSpace(value) ? "none" : value.Trim();
        if (string.Equals(text, "none", StringComparison.OrdinalIgnoreCase))
        {
            return None;
        }

        if (text.StartsWith("first:", StringComparison.OrdinalIgnoreCase))
        {
            var count = text["first:".Length..];
            if (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                || parsed < 1)
            {
                throw new FormatException(
                    $"Sampling plan '{text}' needs a positive count, for example 'first:3'.");
            }

            return First(parsed);
        }

        if (string.Equals(text, "quarters", StringComparison.OrdinalIgnoreCase)
            || string.Equals(text, "quarter-points", StringComparison.OrdinalIgnoreCase))
        {
            return QuarterPoints;
        }

        if (text.StartsWith("rate:", StringComparison.OrdinalIgnoreCase))
        {
            var rateText = text["rate:".Length..];
            if (!double.TryParse(
                    rateText,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var rate)
                || rate is <= 0 or > 1)
            {
                throw new FormatException(
                    $"Sampling plan '{text}' needs a rate above zero and at most one, "
                    + "for example 'rate:0.25'.");
            }

            return RateOf(rate);
        }

        throw new FormatException(
            $"Unknown sampling plan '{text}'. Use none, first:N, quarters or rate:R.");
    }

    /// <summary>Returns one decision per item, in the caller's order.</summary>
    public IReadOnlyList<QaSampleDecision> Select(IReadOnlyList<string> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        var selected = Mode switch
        {
            QaSamplingMode.None => new HashSet<int>(),
            QaSamplingMode.First => Enumerable
                .Range(0, Math.Min(Count, itemIds.Count))
                .ToHashSet(),
            QaSamplingMode.QuarterPoints => QuarterIndexes(itemIds.Count),
            QaSamplingMode.Rate => RateIndexes(itemIds),
            _ => throw new InvalidOperationException($"Unknown sampling mode {Mode}."),
        };

        var label = Label;
        return itemIds
            .Select((itemId, index) =>
            {
                var sampled = selected.Contains(index);
                return new QaSampleDecision(
                    itemId,
                    sampled,
                    Mode == QaSamplingMode.None || sampled
                        ? label
                        : label + ":not-selected");
            })
            .ToArray();
    }

    /// <summary>A stable description recorded on every job in the batch.</summary>
    public string Label => Mode switch
    {
        QaSamplingMode.None => "policy:none",
        QaSamplingMode.First => $"first:{Count}",
        QaSamplingMode.QuarterPoints => "quarter-points",
        QaSamplingMode.Rate =>
            $"rate:{Rate.ToString("0.####", CultureInfo.InvariantCulture)}:seed:{Seed}",
        _ => "policy:unknown",
    };

    private HashSet<int> RateIndexes(IReadOnlyList<string> itemIds)
    {
        var selected = new HashSet<int>();
        for (var index = 0; index < itemIds.Count; index++)
        {
            var input = Encoding.UTF8.GetBytes(
                Seed.ToString(CultureInfo.InvariantCulture) + ":" + itemIds[index]);
            var digest = SHA256.HashData(input);
            var value = BinaryPrimitives.ReadUInt64BigEndian(digest)
                / (double)ulong.MaxValue;
            if (value < Rate)
            {
                selected.Add(index);
            }
        }

        return selected;
    }

    private static HashSet<int> QuarterIndexes(int count)
    {
        if (count == 0)
        {
            return new HashSet<int>();
        }

        return Enumerable
            .Range(0, 4)
            .Select(quarter => (int)((long)quarter * count / 4))
            .Where(index => index < count)
            .ToHashSet();
    }
}
