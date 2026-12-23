using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private static IReadOnlyList<RecordRelationRecord> ValidateRecordRelations(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        RecordTypeDefinitionSchema schema,
        IReadOnlyList<RecordRelationInput> requested)
    {
        if (requested.Count > 64)
        {
            throw new OperationsValidationException("A record can contain at most 64 relations.");
        }

        var definitions = schema.Relations.ToDictionary(relation => relation.Name, StringComparer.Ordinal);
        var values = new List<RecordRelationRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in requested)
        {
            if (input is null)
            {
                throw new OperationsValidationException("relations must not contain null entries.");
            }

            var relationName = input.Relation?.Trim() ?? string.Empty;
            if (!definitions.TryGetValue(relationName, out var definition))
            {
                throw new OperationsValidationException(
                    $"Relation '{relationName}' is not declared by the record type.");
            }

            var targetType = input.TargetType?.Trim() ?? string.Empty;
            if (!string.Equals(targetType, definition.Target, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    $"Relation '{relationName}' must target {definition.Target}.");
            }

            var targetId = input.TargetId?.Trim() ?? string.Empty;
            if (!OperationsDefinitionValidator.IsSafeToken(targetId, 200))
            {
                throw new OperationsValidationException(
                    $"Relation '{relationName}' requires a safe targetId.");
            }

            string? targetTypeKey = null;
            switch (targetType)
            {
                case "record":
                {
                    var target = ReadRecordRow(connection, transaction, organizationId, targetId)
                        ?? throw new OperationsValidationException(
                            $"Relation '{relationName}' target record was not found.");
                    if (definition.TargetTypeKey is not null
                        && !string.Equals(
                            target.RecordTypeKey,
                            definition.TargetTypeKey,
                            StringComparison.Ordinal))
                    {
                        throw new OperationsValidationException(
                            $"Relation '{relationName}' target record has the wrong type.");
                    }

                    targetTypeKey = target.RecordTypeKey;
                    break;
                }
                case "party":
                    if (!PartyExists(connection, transaction, organizationId, targetId))
                    {
                        throw new OperationsValidationException(
                            $"Relation '{relationName}' target party was not found.");
                    }

                    break;
                case "operation":
                    if (ReadOperationRow(connection, transaction, organizationId, targetId) is null)
                    {
                        throw new OperationsValidationException(
                            $"Relation '{relationName}' target operation was not found.");
                    }

                    break;
                case "user":
                case "resource":
                    break;
                default:
                    throw new OperationsValidationException(
                        $"Relation '{relationName}' has an unsupported target type.");
            }

            var key = $"{relationName}\u001f{targetType}\u001f{targetId}";
            if (!seen.Add(key))
            {
                throw new OperationsValidationException("relations contains a duplicate entry.");
            }

            values.Add(new RecordRelationRecord(relationName, targetType, targetId, targetTypeKey));
        }

        foreach (var definition in schema.Relations)
        {
            var count = values.Count(value =>
                string.Equals(value.RelationName, definition.Name, StringComparison.Ordinal));
            if (count > 1
                && !string.Equals(definition.Cardinality, "many", StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    $"Relation '{definition.Name}' allows at most one target.");
            }

            if (definition.Required && count == 0)
            {
                throw new OperationsValidationException(
                    $"Relation '{definition.Name}' is required.");
            }
        }

        return values;
    }
}
