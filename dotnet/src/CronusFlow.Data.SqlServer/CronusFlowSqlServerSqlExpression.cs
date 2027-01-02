using System.Text;

namespace CronusFlow.Data.SqlServer;

/// <summary>
/// Compares SQL Server check, filter and computed expressions by their syntax tree.
/// SQL Server rewrites stored expressions (for example BETWEEN becomes two
/// comparisons and IN becomes an OR chain), so exact text comparison is not valid.
/// </summary>
internal static class CronusFlowSqlServerSqlExpression
{
    internal static bool AreEquivalent(string? left, string? right) =>
        TryCanonical(left, out var leftCanonical)
        && TryCanonical(right, out var rightCanonical)
        && string.Equals(leftCanonical, rightCanonical, StringComparison.Ordinal);

    internal static bool TryCanonical(string? sql, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(sql))
        {
            return false;
        }

        try
        {
            var parser = new Parser(Tokenize(sql));
            canonical = parser.Parse().Canonical();
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static List<Token> Tokenize(string sql)
    {
        var tokens = new List<Token>();
        var index = 0;
        while (index < sql.Length)
        {
            var character = sql[index];
            if (char.IsWhiteSpace(character))
            {
                index++;
                continue;
            }

            if ((character == 'N' || character == 'n') && index + 1 < sql.Length && sql[index + 1] == '\'')
            {
                index++;
                character = '\'';
            }

            if (character == '\'')
            {
                var start = index;
                index++;
                var closed = false;
                while (index < sql.Length)
                {
                    if (sql[index] == '\'')
                    {
                        if (index + 1 < sql.Length && sql[index + 1] == '\'')
                        {
                            index += 2;
                            continue;
                        }

                        index++;
                        closed = true;
                        break;
                    }

                    index++;
                }

                if (!closed)
                {
                    throw new FormatException("Unterminated SQL string literal.");
                }

                tokens.Add(new Token(TokenKind.String, sql[start..index]));
                continue;
            }

            if (char.IsAsciiDigit(character))
            {
                var start = index;
                index++;
                while (index < sql.Length && char.IsAsciiDigit(sql[index]))
                {
                    index++;
                }

                var number = long.Parse(sql[start..index], System.Globalization.CultureInfo.InvariantCulture);
                tokens.Add(new Token(
                    TokenKind.Number,
                    number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                continue;
            }

            if (character == '[')
            {
                var start = index + 1;
                var end = sql.IndexOf(']', start);
                if (end < 0)
                {
                    throw new FormatException("Unterminated SQL identifier.");
                }

                tokens.Add(new Token(TokenKind.Identifier, sql[start..end].ToLowerInvariant()));
                index = end + 1;
                continue;
            }

            if (char.IsAsciiLetter(character) || character == '_')
            {
                var start = index;
                index++;
                while (index < sql.Length
                       && (char.IsAsciiLetterOrDigit(sql[index]) || sql[index] == '_'))
                {
                    index++;
                }

                tokens.Add(new Token(TokenKind.Identifier, sql[start..index].ToLowerInvariant()));
                continue;
            }

            if (character is '(' or ')' or ',')
            {
                tokens.Add(new Token(TokenKind.Punctuation, character.ToString()));
                index++;
                continue;
            }

            if (character is '+' or '-')
            {
                tokens.Add(new Token(TokenKind.Arithmetic, character.ToString()));
                index++;
                continue;
            }

            if (character is '<' or '>' or '=' or '!')
            {
                if (index + 1 < sql.Length)
                {
                    var pair = sql.Substring(index, 2);
                    if (pair is "<>" or "<=" or ">=" or "!=")
                    {
                        tokens.Add(new Token(TokenKind.Operator, pair));
                        index += 2;
                        continue;
                    }
                }

                if (character is '<' or '>' or '=')
                {
                    tokens.Add(new Token(TokenKind.Operator, character.ToString()));
                    index++;
                    continue;
                }
            }

            throw new FormatException($"Unsupported SQL token at position {index}.");
        }

        tokens.Add(new Token(TokenKind.End, string.Empty));
        return tokens;
    }

    private enum TokenKind
    {
        Identifier,
        String,
        Number,
        Operator,
        Arithmetic,
        Punctuation,
        End,
    }

    private readonly record struct Token(TokenKind Kind, string Text);

    private sealed class Parser
    {
        private readonly List<Token> _tokens;
        private int _index;

        public Parser(List<Token> tokens)
        {
            _tokens = tokens;
        }

        public Node Parse()
        {
            var node = ParseOr();
            if (Peek().Kind != TokenKind.End)
            {
                throw new FormatException("Unexpected trailing SQL token.");
            }

            return node;
        }

        private Token Peek(int offset = 0) =>
            _tokens[Math.Min(_index + offset, _tokens.Count - 1)];

        private Token Take(TokenKind? kind = null, string? value = null)
        {
            var token = Peek();
            if (kind is not null && token.Kind != kind)
            {
                throw new FormatException("Unexpected SQL token kind.");
            }

            if (value is not null && !string.Equals(token.Text, value, StringComparison.Ordinal))
            {
                throw new FormatException("Unexpected SQL keyword.");
            }

            _index++;
            return token;
        }

        private bool Accept(TokenKind? kind = null, string? value = null)
        {
            var token = Peek();
            if (kind is not null && token.Kind != kind)
            {
                return false;
            }

            if (value is not null && !string.Equals(token.Text, value, StringComparison.Ordinal))
            {
                return false;
            }

            _index++;
            return true;
        }

        private Node ParseOr()
        {
            var items = new List<Node> { ParseAnd() };
            while (Accept(TokenKind.Identifier, "or"))
            {
                items.Add(ParseAnd());
            }

            return items.Count > 1 ? new ListOperationNode("or", items) : items[0];
        }

        private Node ParseAnd()
        {
            var items = new List<Node> { ParseNot() };
            while (Accept(TokenKind.Identifier, "and"))
            {
                items.Add(ParseNot());
            }

            return items.Count > 1 ? new ListOperationNode("and", items) : items[0];
        }

        private Node ParseNot()
        {
            if (Accept(TokenKind.Identifier, "not"))
            {
                return new NotNode(ParseNot());
            }

            return ParseComparison();
        }

        private Node ParseComparison()
        {
            var left = ParseAdditive();
            while (true)
            {
                var token = Peek();
                if (token.Kind == TokenKind.Operator)
                {
                    var operation = Take().Text;
                    left = new ComparisonNode(operation, left, ParseAdditive());
                    continue;
                }

                if (IsIdentifier(token, "is"))
                {
                    Take();
                    var negated = Accept(TokenKind.Identifier, "not");
                    Take(TokenKind.Identifier, "null");
                    left = new IsNullNode(left, negated);
                    continue;
                }

                if (IsIdentifier(token, "collate"))
                {
                    Take();
                    var collation = Take(TokenKind.Identifier).Text;
                    left = new CollateNode(left, collation);
                    continue;
                }

                if (IsIdentifier(token, "like")
                    || (IsIdentifier(token, "not") && IsIdentifier(Peek(1), "like")))
                {
                    var negated = Accept(TokenKind.Identifier, "not");
                    Take(TokenKind.Identifier, "like");
                    var pattern = ParseAdditive();
                    var like = new LikeNode(left, pattern);
                    left = negated ? new NotNode(like) : like;
                    continue;
                }

                if (IsIdentifier(token, "between")
                    || (IsIdentifier(token, "not") && IsIdentifier(Peek(1), "between")))
                {
                    var negated = Accept(TokenKind.Identifier, "not");
                    Take(TokenKind.Identifier, "between");
                    var low = ParseAdditive();
                    Take(TokenKind.Identifier, "and");
                    var high = ParseAdditive();
                    var between = new ListOperationNode(
                        "and",
                        new List<Node>
                        {
                            new ComparisonNode(">=", left, low),
                            new ComparisonNode("<=", left, high),
                        });
                    left = negated ? new NotNode(between) : between;
                    continue;
                }

                if (IsIdentifier(token, "in")
                    || (IsIdentifier(token, "not") && IsIdentifier(Peek(1), "in")))
                {
                    var negated = Accept(TokenKind.Identifier, "not");
                    Take(TokenKind.Identifier, "in");
                    Take(TokenKind.Punctuation, "(");
                    var values = new List<Node> { ParseAdditive() };
                    while (Accept(TokenKind.Punctuation, ","))
                    {
                        values.Add(ParseAdditive());
                    }

                    Take(TokenKind.Punctuation, ")");
                    var matches = values
                        .Select(value => (Node)new ComparisonNode("=", left, value))
                        .ToList();
                    var inList = new ListOperationNode("or", matches);
                    left = negated ? new NotNode(inList) : inList;
                    continue;
                }

                break;
            }

            return left;
        }

        private Node ParseAdditive()
        {
            var left = ParsePrimary();
            while (Peek().Kind == TokenKind.Arithmetic)
            {
                var operation = Take().Text;
                left = new ArithmeticNode(operation, left, ParsePrimary());
            }

            return left;
        }

        private Node ParsePrimary()
        {
            var token = Take();
            if (token.Kind == TokenKind.Arithmetic
                && token.Text is "-" or "+")
            {
                return new UnaryNode(token.Text, ParsePrimary());
            }

            if (token.Kind is TokenKind.String or TokenKind.Number)
            {
                return new LiteralNode(token.Kind == TokenKind.String ? "string" : "number", token.Text);
            }

            if (token.Kind == TokenKind.Identifier)
            {
                if (!Accept(TokenKind.Punctuation, "("))
                {
                    return new LiteralNode("ident", token.Text);
                }

                var arguments = new List<Node>();
                if (!Accept(TokenKind.Punctuation, ")"))
                {
                    arguments.Add(ParseOr());
                    while (Accept(TokenKind.Punctuation, ","))
                    {
                        arguments.Add(ParseOr());
                    }

                    Take(TokenKind.Punctuation, ")");
                }

                return new CallNode(token.Text, arguments);
            }

            if (token.Kind == TokenKind.Punctuation && token.Text == "(")
            {
                var node = ParseOr();
                Take(TokenKind.Punctuation, ")");
                return node;
            }

            throw new FormatException("Unexpected SQL primary expression.");
        }

        private static bool IsIdentifier(Token token, string value) =>
            token.Kind == TokenKind.Identifier
            && string.Equals(token.Text, value, StringComparison.Ordinal);
    }

    private abstract record Node
    {
        public abstract string Canonical();
    }

    private sealed record LiteralNode(string Kind, string Value) : Node
    {
        public override string Canonical() => $"{Kind}:{Value}";
    }

    private sealed record ListOperationNode(string Kind, List<Node> Items) : Node
    {
        public override string Canonical()
        {
            var children = Flatten(Items)
                .Select(item => item.Canonical())
                .OrderBy(item => item, StringComparer.Ordinal);
            return $"{Kind.ToUpperInvariant()}({string.Join(",", children)})";
        }

        private IEnumerable<Node> Flatten(IEnumerable<Node> items)
        {
            foreach (var item in items)
            {
                if (item is ListOperationNode nested
                    && string.Equals(nested.Kind, Kind, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var child in nested.Flatten(nested.Items))
                    {
                        yield return child;
                    }
                }
                else
                {
                    yield return item;
                }
            }
        }
    }

    private sealed record NotNode(Node Child) : Node
    {
        public override string Canonical() => $"NOT({Child.Canonical()})";
    }

    private sealed record IsNullNode(Node Child, bool Negated) : Node
    {
        public override string Canonical() =>
            $"{(Negated ? "ISNOTNULL" : "ISNULL")}({Child.Canonical()})";
    }

    private sealed record ComparisonNode(string Operation, Node Left, Node Right) : Node
    {
        public override string Canonical() =>
            $"CMP({Operation},{Left.Canonical()},{Right.Canonical()})";
    }

    private sealed record ArithmeticNode(string Operation, Node Left, Node Right) : Node
    {
        public override string Canonical() =>
            $"ARITH({Operation},{Left.Canonical()},{Right.Canonical()})";
    }

    private sealed record UnaryNode(string Operation, Node Child) : Node
    {
        public override string Canonical() =>
            $"UNARY({Operation},{Child.Canonical()})";
    }

    private sealed record CollateNode(Node Child, string Collation) : Node
    {
        public override string Canonical() => $"COLLATE({Child.Canonical()},{Collation})";
    }

    private sealed record LikeNode(Node Left, Node Pattern) : Node
    {
        public override string Canonical() => $"LIKE({Left.Canonical()},{Pattern.Canonical()})";
    }

    private sealed record CallNode(string Name, List<Node> Arguments) : Node
    {
        public override string Canonical() =>
            $"CALL({Name},{string.Join(",", Arguments.Select(argument => argument.Canonical()))})";
    }
}
