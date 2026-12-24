using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public static class SavedViewTypes
{
    public static readonly IReadOnlyList<string> All =
    [
        "today",
        "overdue",
        "work_items",
        "queues",
        "operations",
        "commitments",
        "resources",
        "reservations",
        "events",
    ];

    public static bool IsValid(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);
}

public sealed record SavedViewRecord(
    string ViewId,
    string OrganizationId,
    string OwnerUserId,
    string Name,
    string ViewType,
    JsonElement Filters,
    JsonElement Display,
    bool Shared,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SavedViewWriteInput(
    string? Name,
    string? ViewType,
    JsonElement? Filters,
    JsonElement? Display,
    bool? Shared);

public sealed partial class OperationsStore
{
    private const string SavedViewColumns = """
        view_id, organization_id, owner_user_id, name, view_type,
        filters_json, display_json, shared, version, created_at, updated_at
        """;

    public IReadOnlyList<SavedViewRecord> ListSavedViews(
        string organizationId,
        string ownerUserId,
        string? viewType = null)
    {
        RequireOrganization(organizationId);
        var cleanOwner = OptionalIdentifier(ownerUserId, "ownerUserId");
        var cleanType = string.IsNullOrWhiteSpace(viewType)
            ? null
            : viewType.Trim().ToLowerInvariant();
        if (cleanType is not null && !SavedViewTypes.IsValid(cleanType))
        {
            throw new OperationsValidationException("viewType is not valid.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {SavedViewColumns}
                FROM operations_saved_views
                WHERE organization_id = $organization
                  AND (owner_user_id = $owner OR shared = 1)
                  AND ($viewType IS NULL OR view_type = $viewType)
                ORDER BY updated_at DESC, view_id
                LIMIT 100;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$owner", cleanOwner);
            Add(command, "$viewType", cleanType);
            using var reader = command.ExecuteReader();
            var rows = new List<SavedViewRecord>();
            while (reader.Read())
            {
                rows.Add(ReadSavedView(reader));
            }

            return rows;
        }
    }

    public SavedViewRecord? GetSavedView(string organizationId, string viewId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(viewId, "viewId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadSavedViewRow(connection, null, organizationId, viewId);
        }
    }

    public SavedViewRecord CreateSavedView(
        string organizationId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var owner = OptionalIdentifier(ownerUserId, "ownerUserId")!;
        var name = RequireSavedViewName(input.Name);
        var viewType = RequireSavedViewType(input.ViewType);
        var filters = NormalizeJsonObject(input.Filters, "filters");
        var display = NormalizeJsonObject(input.Display, "display");
        var shared = input.Shared ?? false;
        var viewId = OperationsIds.NewSavedView();
        var version = 1;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO operations_saved_views (
                    organization_id, view_id, owner_user_id, name, view_type,
                    filters_json, display_json, shared, version, created_at, updated_at)
                VALUES (
                    $organization, $id, $owner, $name, $viewType,
                    $filters, $display, $shared, 1, $created, $updated);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", viewId);
            Add(command, "$owner", owner);
            Add(command, "$name", name);
            Add(command, "$viewType", viewType);
            Add(command, "$filters", filters);
            Add(command, "$display", display);
            Add(command, "$shared", shared ? 1 : 0);
            Add(command, "$created", Timestamp(now));
            Add(command, "$updated", Timestamp(now));
            command.ExecuteNonQuery();
            return new SavedViewRecord(
                viewId,
                organizationId,
                owner,
                name,
                viewType,
                ParseJson(filters),
                ParseJson(display),
                shared,
                version,
                now,
                now);
        }
    }

    public SavedViewRecord? UpdateSavedView(
        string organizationId,
        string viewId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(viewId, "viewId");
        var owner = OptionalIdentifier(ownerUserId, "ownerUserId")!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSavedViewRow(connection, transaction, organizationId, viewId);
            if (current is null
                || !string.Equals(current.OwnerUserId, owner, StringComparison.Ordinal))
            {
                return null;
            }

            var name = input.Name is null ? current.Name : RequireSavedViewName(input.Name);
            var viewType = input.ViewType is null ? current.ViewType : RequireSavedViewType(input.ViewType);
            var filters = input.Filters is null
                ? SerializeElement(current.Filters)
                : NormalizeJsonObject(input.Filters, "filters");
            var display = input.Display is null
                ? SerializeElement(current.Display)
                : NormalizeJsonObject(input.Display, "display");
            var shared = input.Shared ?? current.Shared;
            var version = current.Version + 1;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE operations_saved_views
                    SET name = $name, view_type = $viewType,
                        filters_json = $filters, display_json = $display,
                        shared = $shared, version = $version, updated_at = $updated
                    WHERE organization_id = $organization AND view_id = $id
                      AND owner_user_id = $owner;
                    """;
                Add(command, "$name", name);
                Add(command, "$viewType", viewType);
                Add(command, "$filters", filters);
                Add(command, "$display", display);
                Add(command, "$shared", shared ? 1 : 0);
                Add(command, "$version", version);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$id", viewId);
                Add(command, "$owner", owner);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            return new SavedViewRecord(
                viewId,
                organizationId,
                owner,
                name,
                viewType,
                ParseJson(filters),
                ParseJson(display),
                shared,
                version,
                current.CreatedAt,
                now);
        }
    }

    public bool DeleteSavedView(
        string organizationId,
        string viewId,
        string ownerUserId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(viewId, "viewId");
        var owner = OptionalIdentifier(ownerUserId, "ownerUserId")!;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM operations_saved_views
                WHERE organization_id = $organization AND view_id = $id
                  AND owner_user_id = $owner;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", viewId);
            Add(command, "$owner", owner);
            return command.ExecuteNonQuery() == 1;
        }
    }

    private static SavedViewRecord ReadSavedView(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            ParseJson(reader.GetString(5)),
            ParseJson(reader.GetString(6)),
            reader.GetInt64(7) == 1,
            reader.GetInt32(8),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)));

    private static SavedViewRecord? ReadSavedViewRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string viewId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {SavedViewColumns}
            FROM operations_saved_views
            WHERE organization_id = $organization AND view_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", viewId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSavedView(reader) : null;
    }

    private static string RequireSavedViewName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                "name is required and must be at most 120 characters.");
        }

        return name;
    }

    private static string RequireSavedViewType(string? value)
    {
        var type = value?.Trim().ToLowerInvariant();
        if (!SavedViewTypes.IsValid(type))
        {
            throw new OperationsValidationException("viewType is not valid.");
        }

        return type!;
    }

    private static string NormalizeJsonObject(JsonElement? value, string name)
    {
        if (value is null || value.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return "{}";
        }

        if (value.Value.ValueKind != JsonValueKind.Object)
        {
            throw new OperationsValidationException($"{name} must be a JSON object.");
        }

        var json = value.Value.GetRawText();
        if (json.Length > 4096)
        {
            throw new OperationsValidationException($"{name} is too large.");
        }

        return json;
    }

    private static string SerializeElement(JsonElement value) => value.GetRawText();

    private static JsonElement ParseJson(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }
}
