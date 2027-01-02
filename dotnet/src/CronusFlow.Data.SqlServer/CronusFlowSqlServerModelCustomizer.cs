using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CronusFlow.Data.SqlServer;

/// <summary>
/// Applies shared SQL Server model policy to a provider-neutral module model:
/// translated check expressions, bounded key/timestamp columns and explicit
/// binary collation. Module providers add their own computed columns and
/// expression/filtered index rules through <see cref="CustomizeModuleModel"/>.
/// </summary>
public abstract class CronusFlowSqlServerModelCustomizer : RelationalModelCustomizer
{
    protected const int TimestampMaxLength = 33;
    protected const int DateMaxLength = 10;
    protected const int ConventionIndexedMaxLength = 450;
    protected const int FallbackIndexedMaxLength = 128;
    protected const string LargeJsonColumnType = "nvarchar(max)";
    public const string BinaryCollation = "Latin1_General_100_BIN2";

    private static readonly Regex LengthLimitPattern = new(
        @"length\(\s*(?:trim\(\s*)?(?<column>[A-Za-z_][A-Za-z0-9_]*)\s*\)?\s*\)\s*(?:BETWEEN\s+\d+\s+AND\s+|<=?\s*|=\s*)(?<limit>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex BlobLengthLimitPattern = new(
        @"length\(\s*CAST\(\s*(?<column>[A-Za-z_][A-Za-z0-9_]*)\s+AS\s+BLOB\s*\)\s*\)\s*(?:BETWEEN\s+\d+\s+AND\s+|<=?\s*|=\s*)(?<limit>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex EnumInPattern = new(
        @"(?<![A-Za-z0-9_])(?<column>[A-Za-z_][A-Za-z0-9_]*)\s+IN\s*\((?<values>[^)]*)\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex QuotedLiteralPattern = new(
        @"^'(?<value>(?:''|[^'])*)'$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    protected CronusFlowSqlServerModelCustomizer(ModelCustomizerDependencies dependencies)
        : base(dependencies)
    {
    }

    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);
        base.Customize(modelBuilder, context);

        var model = (IMutableModel)modelBuilder.Model;
        var checkLengths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var enumLengths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            foreach (var check in entityType.GetCheckConstraints().ToArray())
            {
                if (table is not null)
                {
                    CollectStringLengthLimits(table, check.Sql, checkLengths, enumLengths);
                }

                var name = check.Name;
                if (name is null)
                {
                    continue;
                }

                var sql = CronusFlowSqlServerDialect.TranslateCheck(check.Sql);
                entityType.RemoveCheckConstraint(name);
                entityType.AddCheckConstraint(name, sql);
            }
        }

        CustomizeModuleModel(modelBuilder, model);
        ConfigureStringLengths(modelBuilder, model, checkLengths, enumLengths);
        ConfigureCollations(modelBuilder, model, GetCollationOverrides());
        ConfigureKeyClustering(modelBuilder, model);
    }

    /// <summary>Module hook for computed columns, expression indexes and key-width policy.</summary>
    protected virtual void CustomizeModuleModel(ModelBuilder modelBuilder, IMutableModel model)
    {
    }

    /// <summary>Optional explicit collation overrides keyed by "table.column".</summary>
    protected virtual IReadOnlyDictionary<string, string>? GetCollationOverrides() => null;

    protected static void SetColumnLength(
        ModelBuilder modelBuilder,
        IMutableEntityType entityType,
        string propertyName,
        int maxLength)
    {
        var builder = modelBuilder.Entity(entityType.ClrType).Property(propertyName);
        if (maxLength > 4000)
        {
            builder.HasMaxLength(maxLength);
            builder.HasColumnType(LargeJsonColumnType);
        }
        else
        {
            builder.HasMaxLength(maxLength);
        }
    }

    protected static IMutableEntityType EntityByTable(IMutableModel model, string table) =>
        model.GetEntityTypes().Single(entityType =>
            string.Equals(entityType.GetTableName(), table, StringComparison.Ordinal));

    private static void CollectStringLengthLimits(
        string table,
        string sql,
        Dictionary<string, int> checkLengths,
        Dictionary<string, int> enumLengths)
    {
        foreach (Match match in LengthLimitPattern.Matches(sql))
        {
            if (!int.TryParse(
                    match.Groups["limit"].Value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var limit)
                || limit <= 0)
            {
                continue;
            }

            var key = $"{table}.{match.Groups["column"].Value}";
            checkLengths[key] = checkLengths.TryGetValue(key, out var existing)
                ? Math.Min(existing, limit)
                : limit;
        }

        foreach (Match match in BlobLengthLimitPattern.Matches(sql))
        {
            if (!int.TryParse(
                    match.Groups["limit"].Value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var limit)
                || limit <= 0)
            {
                continue;
            }

            // SQL Server stores nvarchar as UTF-16 (two bytes per character);
            // the translated DATALENGTH check still enforces exact byte bounds.
            var characterLimit = Math.Max(1, limit / 2);
            var key = $"{table}.{match.Groups["column"].Value}";
            checkLengths[key] = checkLengths.TryGetValue(key, out var existing)
                ? Math.Min(existing, characterLimit)
                : characterLimit;
        }

        foreach (Match match in EnumInPattern.Matches(sql))
        {
            var parts = match.Groups["values"].Value
                .Split(',')
                .Select(part => part.Trim())
                .ToArray();
            if (parts.Length == 0)
            {
                continue;
            }

            var maxLength = 0;
            var valid = true;
            foreach (var part in parts)
            {
                var literal = QuotedLiteralPattern.Match(part);
                if (!literal.Success)
                {
                    valid = false;
                    break;
                }

                var value = literal.Groups["value"].Value.Replace("''", "'", StringComparison.Ordinal);
                maxLength = Math.Max(maxLength, value.Length);
            }

            if (!valid || maxLength == 0)
            {
                continue;
            }

            var key = $"{table}.{match.Groups["column"].Value}";
            enumLengths[key] = enumLengths.TryGetValue(key, out var existing)
                ? Math.Max(existing, maxLength)
                : maxLength;
        }
    }

    private static void ConfigureStringLengths(
        ModelBuilder modelBuilder,
        IMutableModel model,
        IReadOnlyDictionary<string, int> checkLengths,
        IReadOnlyDictionary<string, int> enumLengths)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            var indexedProperties = entityType.GetKeys()
                .SelectMany(key => key.Properties)
                .Concat(entityType.GetForeignKeys().SelectMany(key => key.Properties))
                .Concat(entityType.GetIndexes().SelectMany(index => index.Properties))
                .Select(property => property.Name)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var property in entityType.GetProperties().ToArray())
            {
                if (property.GetComputedColumnSql() is not null)
                {
                    continue;
                }

                var column = property.GetColumnName();
                var key = $"{table}.{column}";
                var underlyingType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (underlyingType == typeof(DateTimeOffset))
                {
                    SetBoundedLength(modelBuilder, entityType, property, TimestampMaxLength, LargeJsonColumnType);
                    continue;
                }

                if (underlyingType == typeof(DateOnly))
                {
                    SetBoundedLength(modelBuilder, entityType, property, DateMaxLength, LargeJsonColumnType);
                    continue;
                }

                if (property.ClrType != typeof(string))
                {
                    continue;
                }

                var explicitMaxLength = property.GetMaxLength();
                if (explicitMaxLength is not null
                    && explicitMaxLength != ConventionIndexedMaxLength)
                {
                    continue;
                }

                if (!checkLengths.TryGetValue(key, out var maxLength)
                    && !enumLengths.TryGetValue(key, out maxLength))
                {
                    if (indexedProperties.Contains(property.Name))
                    {
                        SetBoundedLength(
                            modelBuilder,
                            entityType,
                            property,
                            FallbackIndexedMaxLength,
                            LargeJsonColumnType);
                        continue;
                    }

                    SetBoundedLength(modelBuilder, entityType, property, 4000, LargeJsonColumnType);
                    continue;
                }

                SetBoundedLength(modelBuilder, entityType, property, maxLength, LargeJsonColumnType);
            }
        }
    }

    private static void SetBoundedLength(
        ModelBuilder modelBuilder,
        IMutableEntityType entityType,
        IReadOnlyProperty property,
        int maxLength,
        string largeJsonColumnType)
    {
        var builder = modelBuilder.Entity(entityType.ClrType).Property(property.Name);
        if (maxLength > 4000)
        {
            builder.HasMaxLength(maxLength);
            builder.HasColumnType(largeJsonColumnType);
        }
        else
        {
            builder.HasMaxLength(maxLength);
        }
    }

    private static void ConfigureKeyClustering(ModelBuilder modelBuilder, IMutableModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            var primaryKey = entityType.FindPrimaryKey();
            if (primaryKey is null || EstimateKeyBytes(primaryKey) <= 900)
            {
                continue;
            }

            modelBuilder.Entity(entityType.ClrType)
                .HasKey(primaryKey.Properties.Select(property => property.Name).ToArray())
                .IsClustered(false);
        }
    }

    private static int EstimateKeyBytes(IReadOnlyKey key)
    {
        var total = 0;
        foreach (var property in key.Properties)
        {
            var maxLength = property.GetMaxLength();
            if (maxLength is not null)
            {
                total += maxLength.Value * 2;
                continue;
            }

            var underlyingType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (underlyingType == typeof(int) || underlyingType == typeof(float))
            {
                total += 4;
            }
            else if (underlyingType == typeof(long) || underlyingType == typeof(double))
            {
                total += 8;
            }
            else if (underlyingType == typeof(bool) || underlyingType == typeof(byte))
            {
                total += 1;
            }
            else if (underlyingType == typeof(Guid))
            {
                total += 16;
            }
            else if (underlyingType == typeof(short))
            {
                total += 2;
            }
            else
            {
                total += 16;
            }
        }

        return total;
    }

    private static void ConfigureCollations(
        ModelBuilder modelBuilder,
        IMutableModel model,
        IReadOnlyDictionary<string, string>? overrides)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            foreach (var property in entityType.GetProperties().ToArray())
            {
                var underlyingType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (property.ClrType != typeof(string)
                    && underlyingType != typeof(DateTimeOffset)
                    && underlyingType != typeof(DateOnly))
                {
                    continue;
                }

                var collation = BinaryCollation;
                if (overrides is not null
                    && table is not null
                    && overrides.TryGetValue($"{table}.{property.GetColumnName()}", out var explicitCollation))
                {
                    collation = explicitCollation;
                }

                modelBuilder.Entity(entityType.ClrType)
                    .Property(property.Name)
                    .UseCollation(collation);
            }
        }
    }
}
