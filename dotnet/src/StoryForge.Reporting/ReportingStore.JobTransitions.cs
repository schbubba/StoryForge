using Microsoft.Data.Sqlite;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    public ReportGenerationJobRecord? CompleteGenerationJob(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        string? rendererId = null,
        string? rendererVersion = null,
        string? outputArtifactId = null,
        int? outputArtifactVersion = null,
        string? outputSha256 = null,
        ReportGenerationAuditRequest? audit = null)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var owner = RequireSafeText(leaseOwner, 128, nameof(leaseOwner));
        if ((rendererId is null) != (rendererVersion is null))
        {
            throw new ReportingValidationException(
                "rendererId and rendererVersion must be supplied together.",
                "report.job.invalid");
        }

        if (rendererId is not null)
        {
            ReportingIdentifiers.Validate(rendererId, nameof(rendererId));
            ReportingIdentifiers.ValidateVersionToken(rendererVersion, nameof(rendererVersion));
        }

        if ((outputArtifactId is null) != (outputArtifactVersion is null))
        {
            throw new ReportingValidationException(
                "outputArtifactId and outputArtifactVersion must be supplied together.",
                "report.job.invalid");
        }

        if (outputArtifactId is not null)
        {
            RequireSafeText(outputArtifactId, 256, nameof(outputArtifactId));
            ReportingIdentifiers.ValidateVersion(
                outputArtifactVersion!.Value,
                nameof(outputArtifactVersion));
        }

        var hash = NormalizeSha256(outputSha256);
        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET state = 'completed',
                        error_code = NULL,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        next_attempt_at = NULL,
                        renderer_id = $renderer,
                        renderer_version = $rendererVersion,
                        output_artifact_id = $artifact,
                        output_artifact_version = $artifactVersion,
                        output_sha256 = $outputHash,
                        updated_at = $now,
                        completed_at = $now,
                        terminal_at = $now,
                        snapshot_expires_at = $expiry,
                        row_version = row_version + 1
                    WHERE organization_id = $organization
                      AND generation_id = $generation
                      AND state = 'running'
                      AND lease_owner = $owner
                      AND cancellation_requested = 0
                      AND lease_expires_at > $now;
                    """;
                Add(update, "$renderer", rendererId);
                Add(update, "$rendererVersion", rendererVersion);
                Add(update, "$artifact", outputArtifactId);
                Add(update, "$artifactVersion", outputArtifactVersion);
                Add(update, "$outputHash", hash);
                Add(update, "$now", timestamp);
                Add(update, "$expiry", expiry);
                Add(update, "$organization", organizationId);
                Add(update, "$generation", generationId);
                Add(update, "$owner", owner);
                if (update.ExecuteNonQuery() != 1)
                {
                    var current = ReadJob(connection, transaction, organizationId, generationId);
                    if (current is null)
                    {
                        transaction.Commit();
                        return null;
                    }

                    throw new ReportingConflictException(
                        "The generation job was cancelled or its lease was lost.",
                        "report.generation.lease-lost");
                }
            }

            SetSnapshotExpiry(connection, transaction, organizationId, generationId, expiry);
            if (audit is not null)
            {
                InsertGenerationAuditWithin(
                    connection,
                    transaction,
                    organizationId,
                    generationId,
                    audit,
                    now);
            }

            var completed = ReadJob(connection, transaction, organizationId, generationId)!;
            transaction.Commit();
            return completed;
        }
    }

    public ReportGenerationJobRecord? FailGenerationJob(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        string errorCode,
        bool retryable,
        TimeSpan? retryDelay = null)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var owner = RequireSafeText(leaseOwner, 128, nameof(leaseOwner));
        if (!ReportingIdentifiers.IsValid(errorCode))
        {
            throw new ReportingValidationException(
                "errorCode must be a stable reporting error code.",
                "report.job.invalid");
        }

        var delay = retryDelay ?? TimeSpan.Zero;
        if (delay < TimeSpan.Zero
            || delay > TimeSpan.FromSeconds(ReportingJobPolicies.MaxRetryDelaySeconds))
        {
            throw new ReportingValidationException(
                "retryDelay is outside the allowed range.",
                "report.job.invalid");
        }

        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadJob(connection, transaction, organizationId, generationId);
            if (current is null)
            {
                transaction.Commit();
                return null;
            }

            if (!string.Equals(current.State, ReportingGenerationJobStates.Running, StringComparison.Ordinal)
                || !string.Equals(current.LeaseOwner, owner, StringComparison.Ordinal)
                || current.LeaseExpiresAt is null
                || current.LeaseExpiresAt <= now)
            {
                throw new ReportingConflictException(
                    "The generation job lease was lost.",
                    "report.generation.lease-lost");
            }

            var cancel = current.CancellationRequested;
            var finalFailure = cancel || !retryable || current.Attempts >= current.MaxAttempts;
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                if (finalFailure)
                {
                    update.CommandText =
                        """
                        UPDATE report_generation_jobs
                        SET state = $state,
                            error_code = $error,
                            lease_owner = NULL,
                            lease_expires_at = NULL,
                            next_attempt_at = NULL,
                            updated_at = $now,
                            terminal_at = $now,
                            snapshot_expires_at = $expiry,
                            row_version = row_version + 1
                        WHERE organization_id = $organization
                          AND generation_id = $generation;
                        """;
                    Add(
                        update,
                        "$state",
                        cancel
                            ? ReportingGenerationJobStates.Cancelled
                            : ReportingGenerationJobStates.Failed);
                    Add(
                        update,
                        "$error",
                        cancel ? "report.generation.cancelled" : errorCode);
                    Add(update, "$expiry", expiry);
                }
                else
                {
                    update.CommandText =
                        """
                        UPDATE report_generation_jobs
                        SET state = 'queued',
                            error_code = $error,
                            lease_owner = NULL,
                            lease_expires_at = NULL,
                            next_attempt_at = $next,
                            updated_at = $now,
                            row_version = row_version + 1
                        WHERE organization_id = $organization
                          AND generation_id = $generation;
                        """;
                    Add(update, "$error", errorCode);
                    Add(update, "$next", Timestamp(now.Add(delay)));
                }

                Add(update, "$now", timestamp);
                Add(update, "$organization", organizationId);
                Add(update, "$generation", generationId);
                update.ExecuteNonQuery();
            }

            if (finalFailure)
            {
                SetSnapshotExpiry(connection, transaction, organizationId, generationId, expiry);
            }

            var updated = ReadJob(connection, transaction, organizationId, generationId)!;
            transaction.Commit();
            return updated;
        }
    }

    public ReportGenerationJobRecord? RequestGenerationCancellation(
        string organizationId,
        string generationId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadJob(connection, transaction, organizationId, generationId);
            if (current is null)
            {
                transaction.Commit();
                return null;
            }

            if (ReportingGenerationJobStates.IsTerminal(current.State))
            {
                transaction.Commit();
                return current;
            }

            if (string.Equals(current.State, ReportingGenerationJobStates.Queued, StringComparison.Ordinal))
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET state = 'cancelled',
                        cancellation_requested = 1,
                        error_code = 'report.generation.cancelled',
                        updated_at = $now,
                        terminal_at = $now,
                        snapshot_expires_at = $expiry,
                        row_version = row_version + 1
                    WHERE organization_id = $organization
                      AND generation_id = $generation;
                    """;
                Add(update, "$now", timestamp);
                Add(update, "$expiry", expiry);
                Add(update, "$organization", organizationId);
                Add(update, "$generation", generationId);
                update.ExecuteNonQuery();
                SetSnapshotExpiry(connection, transaction, organizationId, generationId, expiry);
            }
            else
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET cancellation_requested = 1,
                        updated_at = $now,
                        row_version = row_version + 1
                    WHERE organization_id = $organization
                      AND generation_id = $generation
                      AND state = 'running';
                    """;
                Add(update, "$now", timestamp);
                Add(update, "$organization", organizationId);
                Add(update, "$generation", generationId);
                update.ExecuteNonQuery();
            }

            var updated = ReadJob(connection, transaction, organizationId, generationId)!;
            transaction.Commit();
            return updated;
        }
    }

    public ReportGenerationJobRecord? AcknowledgeGenerationCancellation(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var owner = RequireSafeText(leaseOwner, 128, nameof(leaseOwner));
        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadJob(connection, transaction, organizationId, generationId);
            if (current is null)
            {
                transaction.Commit();
                return null;
            }

            if (string.Equals(current.State, ReportingGenerationJobStates.Cancelled, StringComparison.Ordinal))
            {
                transaction.Commit();
                return current;
            }

            if (!string.Equals(current.State, ReportingGenerationJobStates.Running, StringComparison.Ordinal)
                || !string.Equals(current.LeaseOwner, owner, StringComparison.Ordinal)
                || !current.CancellationRequested
                || current.LeaseExpiresAt is null
                || current.LeaseExpiresAt <= now)
            {
                throw new ReportingConflictException(
                    "The generation job cannot acknowledge cancellation with this lease.",
                    "report.generation.lease-lost");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET state = 'cancelled',
                        error_code = 'report.generation.cancelled',
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        next_attempt_at = NULL,
                        updated_at = $now,
                        terminal_at = $now,
                        snapshot_expires_at = $expiry,
                        row_version = row_version + 1
                    WHERE organization_id = $organization
                      AND generation_id = $generation;
                    """;
                Add(update, "$now", timestamp);
                Add(update, "$expiry", expiry);
                Add(update, "$organization", organizationId);
                Add(update, "$generation", generationId);
                update.ExecuteNonQuery();
            }

            SetSnapshotExpiry(connection, transaction, organizationId, generationId, expiry);
            var updated = ReadJob(connection, transaction, organizationId, generationId)!;
            transaction.Commit();
            return updated;
        }
    }

}
