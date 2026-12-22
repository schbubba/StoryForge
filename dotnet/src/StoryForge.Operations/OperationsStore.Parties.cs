using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public PartyRecord CreateParty(
        string organizationId,
        string? displayName,
        string? kind,
        string? contactReference,
        string? linkedRecordId,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var cleanName = RequirePartyName(displayName);
        var cleanKind = RequirePartyKind(kind);
        var cleanContact = OptionalPartyContact(contactReference);
        var cleanLinkedRecord = OptionalIdentifier(linkedRecordId, "linkedRecordId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            string? operationId = null;
            if (cleanLinkedRecord is not null)
            {
                var record = ReadRecordRow(connection, transaction, organizationId, cleanLinkedRecord)
                    ?? throw new OperationsValidationException(
                        "linkedRecordId was not found in the organization.");
                operationId = record.OperationId;
            }

            var partyId = OperationsIds.NewParty();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO parties (
                        party_id, organization_id, display_name, kind,
                        contact_reference, linked_record_id, created_at, updated_at)
                    VALUES (
                        $party, $organization, $name, $kind,
                        $contact, $linkedRecord, $created, $updated);
                    """;
                Add(command, "$party", partyId);
                Add(command, "$organization", organizationId);
                Add(command, "$name", cleanName);
                Add(command, "$kind", cleanKind);
                Add(command, "$contact", cleanContact);
                Add(command, "$linkedRecord", cleanLinkedRecord);
                Add(command, "$created", Timestamp(now));
                Add(command, "$updated", Timestamp(now));
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "party",
                partyId,
                "party.created",
                actor,
                "party.created",
                new Dictionary<string, object?> { ["kind"] = cleanKind },
                now);
            transaction.Commit();
            return new PartyRecord(
                partyId,
                organizationId,
                cleanName,
                cleanKind,
                cleanContact,
                cleanLinkedRecord,
                now,
                now);
        }
    }

    public PartyRecord? GetParty(string organizationId, string partyId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(partyId, "partyId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadPartyRow(connection, null, organizationId, partyId);
        }
    }

    public IReadOnlyList<PartyRecord> ListParties(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT party_id, organization_id, display_name, kind,
                       contact_reference, linked_record_id, created_at, updated_at
                FROM parties
                WHERE organization_id = $organization
                ORDER BY display_name, party_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var parties = new List<PartyRecord>();
            while (reader.Read())
            {
                parties.Add(ReadParty(reader));
            }

            return parties;
        }
    }

    public PartyChangeResult? UpdateParty(
        string organizationId,
        string partyId,
        string? displayName,
        string? kind,
        string? contactReference,
        string? linkedRecordId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(partyId, "partyId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadPartyRow(connection, transaction, organizationId, partyId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var changedFields = new List<string>();
            var name = current.DisplayName;
            if (displayName is not null)
            {
                var value = RequirePartyName(displayName);
                if (!string.Equals(value, name, StringComparison.Ordinal))
                {
                    name = value;
                    changedFields.Add("displayName");
                }
            }

            var partyKind = current.Kind;
            if (kind is not null)
            {
                var value = RequirePartyKind(kind);
                if (!string.Equals(value, partyKind, StringComparison.Ordinal))
                {
                    partyKind = value;
                    changedFields.Add("kind");
                }
            }

            var contact = current.ContactReference;
            if (contactReference is not null)
            {
                var value = OptionalPartyContact(contactReference);
                if (!string.Equals(value, contact, StringComparison.Ordinal))
                {
                    contact = value;
                    changedFields.Add("contactReference");
                }
            }

            var linkedRecord = current.LinkedRecordId;
            string? operationId = null;
            if (linkedRecordId is not null)
            {
                var value = OptionalIdentifier(linkedRecordId, "linkedRecordId");
                if (value is not null)
                {
                    var record = ReadRecordRow(connection, transaction, organizationId, value)
                        ?? throw new OperationsValidationException(
                            "linkedRecordId was not found in the organization.");
                    operationId = record.OperationId;
                }

                if (!string.Equals(value, linkedRecord, StringComparison.Ordinal))
                {
                    linkedRecord = value;
                    changedFields.Add("linkedRecordId");
                }
            }

            if (operationId is null && linkedRecord is not null)
            {
                operationId = ReadRecordRow(connection, transaction, organizationId, linkedRecord)?.OperationId;
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new PartyChangeResult(current, current, [], null, false);
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE parties
                    SET display_name = $name, kind = $kind,
                        contact_reference = $contact, linked_record_id = $linkedRecord,
                        updated_at = $updated
                    WHERE organization_id = $organization AND party_id = $party;
                    """;
                Add(command, "$name", name);
                Add(command, "$kind", partyKind);
                Add(command, "$contact", contact);
                Add(command, "$linkedRecord", linkedRecord);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$party", partyId);
                command.ExecuteNonQuery();
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "party",
                partyId,
                "party.updated",
                actor,
                "party.updated",
                new Dictionary<string, object?>
                {
                    ["changedFields"] = changedFields,
                },
                now);
            transaction.Commit();
            var updated = current with
            {
                DisplayName = name,
                Kind = partyKind,
                ContactReference = contact,
                LinkedRecordId = linkedRecord,
                UpdatedAt = now,
            };
            return new PartyChangeResult(current, updated, changedFields, timelineId, true);
        }
    }

    internal static bool PartyExists(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string partyId) =>
        ReadPartyRow(connection, transaction, organizationId, partyId) is not null;

    private static PartyRecord? ReadPartyRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string partyId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT party_id, organization_id, display_name, kind,
                   contact_reference, linked_record_id, created_at, updated_at
            FROM parties
            WHERE organization_id = $organization AND party_id = $party;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$party", partyId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadParty(reader) : null;
    }

    private static PartyRecord ReadParty(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            ParseTimestamp(reader.GetString(6)),
            ParseTimestamp(reader.GetString(7)));

    private static string RequirePartyName(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > 200 || name.Contains('\0'))
        {
            throw new OperationsValidationException(
                "displayName is required and must be at most 200 characters.");
        }

        return name;
    }

    private static string RequirePartyKind(string? value)
    {
        var kind = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!PartyKinds.IsValid(kind))
        {
            throw new OperationsValidationException("kind must be person or organization.");
        }

        return kind;
    }

    private static string? OptionalPartyContact(string? value)
    {
        var contact = value?.Trim();
        if (string.IsNullOrEmpty(contact))
        {
            return null;
        }

        if (contact.Length > 256 || contact.Contains('\0'))
        {
            throw new OperationsValidationException(
                "contactReference must be at most 256 characters.");
        }

        return contact;
    }
}
