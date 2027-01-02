using System.Text.RegularExpressions;

namespace CronusFlow.Data.SqlServer;

/// <summary>Translates provider-neutral SQLite check expressions to SQL Server syntax.</summary>
public static class CronusFlowSqlServerDialect
{
    private static readonly Regex LengthTrimPattern = new(
        @"length\(\s*trim\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex LengthPattern = new(
        @"length\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ReservedKeyPattern = new(
        @"(?<![A-Za-z0-9_\[\]])key(?![A-Za-z0-9_\]])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex LengthBlobPattern = new(
        @"length\(\s*CAST\(\s*(?<column>[A-Za-z_][A-Za-z0-9_]*)\s+AS\s+BLOB\s*\)\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex NotGlobPattern = new(
        @"(?<column>[A-Za-z_][A-Za-z0-9_]*)\s+NOT\s+GLOB\s+'\*\[\^(?<chars>[^\]]+)\]\*'",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SubstrFirstPattern = new(
        @"substr\(\s*(?<column>[A-Za-z_][A-Za-z0-9_]*)\s*,\s*1\s*,\s*1\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SubstrLastPattern = new(
        @"substr\(\s*(?<column>[A-Za-z_][A-Za-z0-9_]*)\s*,\s*-\s*1\s*,\s*1\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string TranslateCheck(string sqliteSql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqliteSql);
        var sql = LengthBlobPattern.Replace(
            sqliteSql,
            "DATALENGTH(CONVERT(varbinary(max), $1))");
        sql = NotGlobPattern.Replace(
            sql,
            "${column} COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^${chars}]%'");
        sql = SubstrFirstPattern.Replace(sql, "LEFT($1, 1)");
        sql = SubstrLastPattern.Replace(sql, "RIGHT($1, 1)");
        sql = LengthTrimPattern.Replace(sql, "LEN(LTRIM(RTRIM($1)))");
        sql = LengthPattern.Replace(sql, "(LEN($1 + N'x') - 1)");
        sql = ReservedKeyPattern.Replace(sql, "[key]");
        if (Regex.IsMatch(
                sql,
                @"(?<![A-Za-z0-9_])length\(",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            || Regex.IsMatch(
                sql,
                @"(?<![A-Za-z0-9_])trim\(",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            || sql.Contains("GLOB", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("substr(", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("strftime(", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The SQLite check expression was not fully translated for SQL Server: {sqliteSql}");
        }

        return sql;
    }
}
