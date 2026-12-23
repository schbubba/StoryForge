using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private static OperationRecord? ReadOperationRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string operationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {OperationRowColumns}
            FROM operations
            WHERE organization_id = $organization AND operation_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", operationId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadOperation(reader) : null;
    }

    private static OperationRecord ReadOperation(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            ParseTimestamp(reader.GetString(13)),
            ParseTimestamp(reader.GetString(14)),
            reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15)),
            reader.IsDBNull(16) ? null : ParseTimestamp(reader.GetString(16)));

    private static string RequireOperationTitle(string? value)
    {
        var title = value?.Trim() ?? string.Empty;
        if (title.Length == 0 || title.Length > 200)
        {
            throw new OperationsValidationException(
                "title is required and must be at most 200 characters.");
        }

        return title;
    }

    private static string NormalizePriority(string? value)
    {
        var priority = string.IsNullOrWhiteSpace(value)
            ? OperationPriorities.Normal
            : value.Trim().ToLowerInvariant();
        if (!OperationPriorities.IsValid(priority))
        {
            throw new OperationsValidationException(
                "priority must be low, normal, high or urgent.");
        }

        return priority;
    }

    private static string? OptionalText(string? value, int maxLength, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength || text.Contains('\0'))
        {
            throw new OperationsValidationException($"{name} must be at most {maxLength} characters.");
        }

        return text;
    }

    private static string? OptionalIdentifier(string? value, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!OperationsDefinitionValidator.IsSafeToken(text, 128))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }

        return text;
    }

    private static void RequireIdentifier(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 200))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }
    }

    private static void RequireState(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 64))
        {
            throw new OperationsValidationException($"{name} must be a safe state identifier.");
        }
    }

    private static void EnsureExpectedUpdatedAt(
        DateTimeOffset current,
        DateTimeOffset? expected)
    {
        if (expected is not null && current != expected.Value)
        {
            throw new OperationsPreconditionFailedException(
                "The resource changed since it was read. Reload and try again.");
        }
    }
}
