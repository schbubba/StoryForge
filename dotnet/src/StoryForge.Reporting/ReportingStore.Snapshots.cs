using Microsoft.Data.Sqlite;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    public ReportSnapshotRecord SaveSnapshot(
        string organizationId,
        string generationId,
        byte[] canonicalUtf8Json,
        string highestSensitivity,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        ArgumentNullException.ThrowIfNull(canonicalUtf8Json);
        if (canonicalUtf8Json.Length == 0)
        {
            throw new ReportingValidationException(
                "A canonical snapshot cannot be empty.",
                "report.snapshot.invalid");
        }

        if (canonicalUtf8Json.LongLength > _limits.MaxSnapshotBytes)
        {
            throw new ReportingValidationException(
                $"The canonical snapshot exceeds the {_limits.MaxSnapshotBytes} byte limit.",
                "report.limit.exceeded");
        }

        if (highestSensitivity == ReportSensitivities.Restricted)
        {
            throw new ReportingValidationException(
                "Restricted data cannot enter a reporting snapshot.",
                "report.field.not_allowed");
        }

        if (!ReportSensitivities.IsValid(highestSensitivity)
            || highestSensitivity == ReportSensitivities.Restricted)
        {
            throw new ReportingValidationException(
                "highestSensitivity is not a reporting sensitivity class.",
                "report.snapshot.invalid");
        }

        var hash = Hash(canonicalUtf8Json);
        var snapshotId = $"rs_{Guid.NewGuid():N}";
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var job = ReadJob(connection, transaction, organizationId, generationId)
                ?? throw new ReportingNotFoundException(
                    "Generation job was not found.",
                    "report.generation.not_found");
            if (ReportingGenerationJobStates.IsTerminal(job.State))
            {
                throw new ReportingConflictException(
                    "A snapshot cannot be saved for a terminal generation job.",
                    "report.snapshot.exists");
            }

            using (var existing = connection.CreateCommand())
            {
                existing.Transaction = transaction;
                existing.CommandText =
                    """
                    SELECT snapshot_id
                    FROM report_snapshots
                    WHERE organization_id = $organization AND generation_id = $generation;
                    """;
                Add(existing, "$organization", organizationId);
                Add(existing, "$generation", generationId);
                if (existing.ExecuteScalar() is not null)
                {
                    throw new ReportingConflictException(
                        "The generation job already has a snapshot.",
                        "report.snapshot.exists");
                }
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText =
                    """
                    INSERT INTO report_snapshots (
                        organization_id, generation_id, snapshot_id, snapshot_bytes,
                        byte_length, sha256, highest_sensitivity, created_at,
                        expires_at, deleted_at, expired)
                    VALUES (
                        $organization, $generation, $snapshot, $bytes,
                        $length, $hash, $sensitivity, $now,
                        NULL, NULL, 0);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$generation", generationId);
                Add(insert, "$snapshot", snapshotId);
                insert.Parameters.Add("$bytes", SqliteType.Blob).Value = canonicalUtf8Json;
                Add(insert, "$length", (long)canonicalUtf8Json.Length);
                Add(insert, "$hash", hash);
                Add(insert, "$sensitivity", highestSensitivity);
                Add(insert, "$now", timestamp);
                insert.ExecuteNonQuery();
            }

            var metadata = ReadSnapshotMetadata(connection, transaction, organizationId, generationId)!;
            transaction.Commit();
            return metadata;
        }
    }

    public ReportSnapshotRecord? GetSnapshotMetadata(
        string organizationId,
        string generationId)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        lock (_gate)
        {
            using var connection = Open();
            return ReadSnapshotMetadata(connection, null, organizationId, generationId);
        }
    }

    public ReportSnapshotContentRecord? GetSnapshotContent(
        string organizationId,
        string generationId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT snapshot_bytes, snapshot_id, sha256, byte_length,
                       highest_sensitivity, created_at, expires_at, deleted_at, expired
                FROM report_snapshots
                WHERE organization_id = $organization AND generation_id = $generation;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$generation", generationId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var bytes = (byte[])reader.GetValue(0);
            var metadata = new ReportSnapshotRecord(
                reader.GetString(1),
                organizationId,
                generationId,
                reader.GetString(2),
                reader.GetInt64(3),
                reader.GetString(4),
                ParseTimestamp(reader.GetString(5)),
                reader.IsDBNull(6) ? null : ParseTimestamp(reader.GetString(6)),
                reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)),
                reader.GetInt32(8) == 1);
            if (metadata.Expired
                || metadata.DeletedAt is not null
                || (metadata.ExpiresAt is not null && metadata.ExpiresAt <= now))
            {
                return null;
            }

            if (bytes.LongLength != metadata.ByteLength
                || !string.Equals(Hash(bytes), metadata.Sha256, StringComparison.Ordinal))
            {
                throw new ReportingCorruptionException(
                    "The stored reporting snapshot failed its integrity check.");
            }

            return new ReportSnapshotContentRecord(metadata, bytes);
        }
    }

    /// <summary>
    /// Deletes expired snapshot payloads while keeping generation provenance and
    /// snapshot metadata. Safe to call repeatedly.
    /// </summary>
    public ReportSnapshotCleanupResult CleanupExpiredSnapshots(DateTimeOffset now)
    {
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                """
                UPDATE report_snapshots
                SET snapshot_bytes = X'',
                    deleted_at = $now,
                    expired = 1
                WHERE deleted_at IS NULL
                  AND expires_at IS NOT NULL
                  AND expires_at <= $now;
                """;
            Add(command, "$now", timestamp);
            var expired = command.ExecuteNonQuery();
            using (var jobs = connection.CreateCommand())
            {
                jobs.Transaction = transaction;
                jobs.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET snapshot_expired = 1,
                        updated_at = $now
                    WHERE snapshot_expired = 0
                      AND EXISTS (
                          SELECT 1 FROM report_snapshots s
                          WHERE s.organization_id = report_generation_jobs.organization_id
                            AND s.generation_id = report_generation_jobs.generation_id
                            AND s.expired = 1
                            AND s.deleted_at IS NOT NULL);
                    """;
                Add(jobs, "$now", timestamp);
                jobs.ExecuteNonQuery();
            }

            transaction.Commit();
            return new ReportSnapshotCleanupResult(expired);
        }
    }

    public ReportSourceReferenceRecord AddSourceReference(
        string organizationId,
        string generationId,
        ReportSourceReferenceInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        ArgumentNullException.ThrowIfNull(input);
        ReportingIdentifiers.Validate(input.SourceType, nameof(input.SourceType));
        var sourceId = RequireSafeText(input.SourceId, 256, nameof(input.SourceId));
        var version = input.SourceVersion is null
            ? null
            : ReportingIdentifiers.ValidateVersionToken(
                input.SourceVersion,
                nameof(input.SourceVersion));
        var hash = NormalizeSha256(input.SourceHash);
        var binding = input.BindingId is null
            ? null
            : ReportingIdentifiers.Validate(input.BindingId, nameof(input.BindingId));
        var referenceId = $"rr_{Guid.NewGuid():N}";
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (ReadJob(connection, transaction, organizationId, generationId) is null)
            {
                throw new ReportingNotFoundException(
                    "Generation job was not found.",
                    "report.generation.not_found");
            }

            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText =
                """
                INSERT INTO report_source_references (
                    organization_id, reference_id, generation_id, source_type,
                    source_id, source_version, source_hash, binding_id, created_at)
                VALUES (
                    $organization, $reference, $generation, $type,
                    $source, $version, $hash, $binding, $now);
                """;
            Add(insert, "$organization", organizationId);
            Add(insert, "$reference", referenceId);
            Add(insert, "$generation", generationId);
            Add(insert, "$type", input.SourceType);
            Add(insert, "$source", sourceId);
            Add(insert, "$version", version);
            Add(insert, "$hash", hash);
            Add(insert, "$binding", binding);
            Add(insert, "$now", timestamp);
            insert.ExecuteNonQuery();
            transaction.Commit();
            return new ReportSourceReferenceRecord(
                referenceId,
                organizationId,
                generationId,
                input.SourceType,
                sourceId,
                version,
                hash,
                binding,
                now);
        }
    }

    public IReadOnlyList<ReportSourceReferenceRecord> ListSourceReferences(
        string organizationId,
        string generationId)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT reference_id, organization_id, generation_id, source_type,
                       source_id, source_version, source_hash, binding_id, created_at
                FROM report_source_references
                WHERE organization_id = $organization AND generation_id = $generation
                ORDER BY created_at, reference_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$generation", generationId);
            using var reader = command.ExecuteReader();
            var rows = new List<ReportSourceReferenceRecord>();
            while (reader.Read())
            {
                rows.Add(new ReportSourceReferenceRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    ParseTimestamp(reader.GetString(8))));
            }

            return rows;
        }
    }

    private static ReportSnapshotRecord? ReadSnapshotMetadata(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string generationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            SELECT snapshot_id, sha256, byte_length, highest_sensitivity,
                   created_at, expires_at, deleted_at, expired
            FROM report_snapshots
            WHERE organization_id = $organization AND generation_id = $generation;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$generation", generationId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new ReportSnapshotRecord(
            reader.GetString(0),
            organizationId,
            generationId,
            reader.GetString(1),
            reader.GetInt64(2),
            reader.GetString(3),
            ParseTimestamp(reader.GetString(4)),
            reader.IsDBNull(5) ? null : ParseTimestamp(reader.GetString(5)),
            reader.IsDBNull(6) ? null : ParseTimestamp(reader.GetString(6)),
            reader.GetInt32(7) == 1);
    }
}
