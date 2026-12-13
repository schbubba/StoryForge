using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace StoryForge.Conductor.Workflows;

/// <summary>The type of a condition literal or runtime value.</summary>
public enum WhenValueKind
{
    Null,
    Text,
    Number,
    Boolean,
    Array,
    Object,
}

/// <summary>
/// One constrained step condition: compare one field of an earlier step
/// output with a typed literal. There is no expression language.
/// </summary>
public sealed record WorkflowWhenCondition(
    string SourceStep,
    string SourceOutput,
    string? Path,
    string Operator,
    string Literal,
    WhenValueKind LiteralKind)
{
    private static readonly Regex Pattern = new(
        "^(?<left>[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+(?:\\.[A-Za-z0-9_-]+)*)"
        + "\\s*(?<op><=|>=|==|!=|<|>|contains)\\s*(?<right>.+)$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    /// <summary>Parses '&lt;step&gt;.&lt;output&gt;[.&lt;field&gt;] &lt;operator&gt; &lt;value&gt;'.</summary>
    public static bool TryParse(
        string text,
        out WorkflowWhenCondition? condition,
        out string? error)
    {
        condition = null;
        error = null;
        if (text.Length > 512)
        {
            error = "must be at most 512 characters.";
            return false;
        }

        var match = Pattern.Match(text.Trim());
        if (!match.Success)
        {
            error = "must look like '<step>.<output>[.<field>] <operator> <value>'.";
            return false;
        }

        var left = match.Groups["left"].Value;
        var separator = left.IndexOf('.', StringComparison.Ordinal);
        var rest = left[(separator + 1)..];
        var outputEnd = rest.IndexOf('.', StringComparison.Ordinal);
        var sourceStep = left[..separator];
        var sourceOutput = outputEnd < 0 ? rest : rest[..outputEnd];
        var path = outputEnd < 0 ? null : rest[(outputEnd + 1)..];

        var literal = match.Groups["right"].Value.Trim();
        var quoted = literal.Length >= 2
            && ((literal[0] == '"' && literal[^1] == '"')
                || (literal[0] == '\'' && literal[^1] == '\''));
        WhenValueKind kind;
        if (quoted)
        {
            literal = literal[1..^1];
            kind = WhenValueKind.Text;
        }
        else if (literal == "null")
        {
            kind = WhenValueKind.Null;
        }
        else if (bool.TryParse(literal, out var boolean))
        {
            kind = WhenValueKind.Boolean;
            literal = boolean ? "true" : "false";
        }
        else if (decimal.TryParse(
            literal,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out _))
        {
            kind = WhenValueKind.Number;
        }
        else
        {
            kind = WhenValueKind.Text;
        }

        if (kind == WhenValueKind.Text && literal.Length == 0)
        {
            error = "needs a value after the operator.";
            return false;
        }

        condition = new(
            sourceStep,
            sourceOutput,
            path,
            match.Groups["op"].Value,
            literal,
            kind);
        return true;
    }

    /// <summary>Evaluates the condition against one output value.</summary>
    public bool TryEvaluate(JsonNode? source, out bool result, out string? error)
    {
        result = false;
        error = null;
        if (Path is not null)
        {
            var current = source;
            foreach (var segment in Path.Split('.'))
            {
                if (current is JsonObject item
                    && item.TryGetPropertyValue(segment, out var child))
                {
                    current = child;
                    continue;
                }

                if (current is JsonArray array
                    && int.TryParse(
                        segment,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var index)
                    && index >= 0
                    && index < array.Count)
                {
                    current = array[index];
                    continue;
                }

                error = $"path '{Path}' names no value.";
                return false;
            }

            source = current;
        }

        if (LiteralKind == WhenValueKind.Null)
        {
            if (Operator is not ("==" or "!="))
            {
                error = "null can only use '==' or '!='.";
                return false;
            }

            result = (source is null) == (Operator == "==");
            return true;
        }

        if (source is null)
        {
            error = "the value is missing.";
            return false;
        }

        if (Operator == "contains")
        {
            if (LiteralKind != WhenValueKind.Text)
            {
                error = "contains needs a text value.";
                return false;
            }

            if (source is JsonArray items)
            {
                result = items.Any(item =>
                    KindOf(item) == WhenValueKind.Text
                    && string.Equals(Scalar(item), Literal, StringComparison.Ordinal));
                return true;
            }

            if (KindOf(source) != WhenValueKind.Text)
            {
                error = "contains needs text or an array of text.";
                return false;
            }

            result = Scalar(source)!.Contains(Literal, StringComparison.Ordinal);
            return true;
        }

        var sourceKind = KindOf(source);
        if (sourceKind != LiteralKind)
        {
            error = $"cannot compare {Describe(sourceKind)} with {Describe(LiteralKind)}.";
            return false;
        }

        if (sourceKind == WhenValueKind.Number)
        {
            var left = Number(source);
            var right = Number(Literal);
            result = Compare(left.CompareTo(right));
            return true;
        }

        if (sourceKind is WhenValueKind.Text or WhenValueKind.Boolean)
        {
            result = Compare(string.CompareOrdinal(Scalar(source), Literal));
            return true;
        }

        error = $"cannot compare {Describe(sourceKind)}.";
        return false;
    }

    private bool Compare(int order) => Operator switch
    {
        "==" => order == 0,
        "!=" => order != 0,
        "<" => order < 0,
        "<=" => order <= 0,
        ">" => order > 0,
        ">=" => order >= 0,
        _ => false,
    };

    private static WhenValueKind KindOf(JsonNode? node)
    {
        if (node is null)
        {
            return WhenValueKind.Null;
        }

        if (node is JsonArray)
        {
            return WhenValueKind.Array;
        }

        if (node is JsonObject)
        {
            return WhenValueKind.Object;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out _))
            {
                return WhenValueKind.Text;
            }

            if (value.TryGetValue<bool>(out _))
            {
                return WhenValueKind.Boolean;
            }

            if (value.TryGetValue<decimal>(out _))
            {
                return WhenValueKind.Number;
            }
        }

        return WhenValueKind.Object;
    }

    private static decimal Number(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<decimal>(out var number)
            ? number
            : 0m;

    private static decimal Number(string text) =>
        decimal.TryParse(
            text,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var number)
            ? number
            : 0m;

    private static string? Scalar(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<string>(out var text))
        {
            return text;
        }

        return value.ToJsonString();
    }

    private static string Describe(WhenValueKind kind) => kind switch
    {
        WhenValueKind.Null => "null",
        WhenValueKind.Text => "text",
        WhenValueKind.Number => "number",
        WhenValueKind.Boolean => "boolean",
        WhenValueKind.Array => "an array",
        WhenValueKind.Object => "an object",
        _ => "a value",
    };
}
