using Microsoft.Data.Sqlite;
using StoryForge.Reporting.Audit;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    private const string JobSelect =
        """
        SELECT organization_id, generation_id, project_id, report_key, definition_version,
               template_key, template_version, format, idempotency_key, request_fingerprint,
               review_policy, state, attempts, max_attempts, lease_owner, lease_expires_at,
               next_attempt_at, error_code, cancellation_requested, renderer_id, renderer_version,
               output_artifact_id, output_artifact_version, output_sha256, created_at, updated_at,
               started_at, completed_at, terminal_at, snapshot_expires_at,
               snapshot_expired, row_version
        FROM report_generation_jobs
        """;

    public ReportGenerationCreateResult CreateGenerationJob(
        ReportGenerationJobRequest request,
        DateTimeOffset now) =>
        CreateGenerationJob(request, null, now);

    public ReportGenerationCreateResult CreateGenerationJob(
        ReportGenerationJobRequest request,
        ReportGenerationRequestInput? requestInput,
        DateTimeOffset now)
    {
        if (requestInput is not null)
        {
            ValidateRequestInput(requestInput);
        }
        ArgumentNullException.ThrowIfNull(request);
        RequireOrganization(request.OrganizationId);
        RequireOptionalId(request.ProjectId, nameof(request.ProjectId));
        ReportingIdentifiers.Validate(request.ReportKey, nameof(request.ReportKey));
        ReportingIdentifiers.ValidateVersion(
            request.DefinitionVersion,
            nameof(request.DefinitionVersion));
        ReportingIdentifiers.Validate(request.TemplateKey, nameof(request.TemplateKey));
        ReportingIdentifiers.ValidateVersion(request.TemplateVersion, nameof(request.TemplateVersion));
        if (!ReportFormats.IsValid(request.Format))
        {
            throw new ReportingValidationException(
                "format must be xlsx, docx or pdf.",
                "report.format.invalid");
        }

        RequireIdempotencyKey(request.IdempotencyKey);
        var fingerprint = RequireFingerprint(request.RequestFingerprint);
        if (request.MaxAttempts < 1 || request.MaxAttempts > ReportingJobPolicies.MaxAttempts)
        {
            throw new ReportingValidationException(
                $"maxAttempts must be between 1 and {ReportingJobPolicies.MaxAttempts}.",
                "report.job.invalid");
        }

        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existing = FindGenerationByIdempotency(
                connection,
                transaction,
                request.OrganizationId,
                request.IdempotencyKey);
            if (existing is not null)
            {
                if (!string.Equals(
                        existing.RequestFingerprint,
                        fingerprint,
                        StringComparison.Ordinal))
                {
                    throw new ReportingConflictException(
                        "The idempotency key was already used with a different request.",
                        "report.idempotency.conflict");
                }

                transaction.Commit();
                return new ReportGenerationCreateResult(existing, Created: false);
            }

            var definition = ReadDefinition(
                connection,
                transaction,
                request.OrganizationId,
                request.ReportKey,
                request.DefinitionVersion)
                ?? throw new ReportingNotFoundException(
                    "Report definition version was not found.",
                    "report.version.not_found");
            var template = ReadTemplate(
                connection,
                transaction,
                request.OrganizationId,
                request.TemplateKey,
                request.TemplateVersion)
                ?? throw new ReportingNotFoundException(
                    "Report template version was not found.",
                    "report.version.not_found");
            if (definition.Definition.Scope is null
                || !ReportScopeKinds.IsValid(definition.Definition.Scope.Kind))
            {
                throw new ReportingCorruptionException(
                    "The report definition has an invalid scope.",
                    "report.definition.corrupt");
            }

            if (!string.Equals(
                    definition.Definition.Status,
                    ReportDefinitionStatuses.Published,
                    StringComparison.Ordinal))
            {
                throw new ReportingValidationException(
                    "Report definition version must be published.",
                    "report.version.not_published");
            }

            if (!string.Equals(
                    template.Template.Status,
                    ReportDefinitionStatuses.Published,
                    StringComparison.Ordinal))
            {
                throw new ReportingValidationException(
                    "Report template version must be published.",
                    "report.version.not_published");
            }

            var projectScoped = string.Equals(
                definition.Definition.Scope.Kind,
                ReportScopeKinds.Project,
                StringComparison.Ordinal);
            if (projectScoped != !string.IsNullOrEmpty(request.ProjectId))
            {
                throw new ReportingValidationException(
                    projectScoped
                        ? "A project-scoped report generation requires a project id."
                        : "An organization-scoped report generation must not have a project id.",
                    "report.scope.invalid");
            }

            if (template.Template.OrganizationId != request.OrganizationId)
            {
                throw new ReportingNotFoundException(
                    "Report template version was not found.",
                    "report.version.not_found");
            }

            var generationId = $"rg_{Guid.NewGuid():N}";
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText =
                    """
                    INSERT INTO report_generation_jobs (
                        organization_id, generation_id, project_id, report_key,
                        definition_version, template_key, template_version, format,
                        idempotency_key, request_fingerprint, review_policy, state,
                        attempts, max_attempts, cancellation_requested, created_at, updated_at)
                    VALUES (
                        $organization, $generation, $project, $report,
                        $definition, $template, $templateVersion, $format,
                        $idempotency, $fingerprint, $review, 'queued',
                        0, $maxAttempts, 0, $now, $now);
                    """;
                Add(insert, "$organization", request.OrganizationId);
                Add(insert, "$generation", generationId);
                Add(insert, "$project", request.ProjectId);
                Add(insert, "$report", request.ReportKey);
                Add(insert, "$definition", request.DefinitionVersion);
                Add(insert, "$template", request.TemplateKey);
                Add(insert, "$templateVersion", request.TemplateVersion);
                Add(insert, "$format", request.Format);
                Add(insert, "$idempotency", request.IdempotencyKey);
                Add(insert, "$fingerprint", fingerprint);
                Add(insert, "$review", definition.Definition.ReviewPolicy);
                Add(insert, "$maxAttempts", request.MaxAttempts);
                Add(insert, "$now", timestamp);
                insert.ExecuteNonQuery();
            }

            if (requestInput is not null)
            {
                InsertGenerationRequest(
                    connection,
                    transaction,
                    request.OrganizationId,
                    generationId,
                    requestInput,
                    timestamp);
            }

            var created = ReadJob(
                connection,
                transaction,
                request.OrganizationId,
                generationId)!;
            transaction.Commit();
            return new ReportGenerationCreateResult(created, Created: true);
        }
    }

    public ReportGenerationJobRecord? GetGenerationJob(
        string organizationId,
        string generationId)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        lock (_gate)
        {
            using var connection = Open();
            return ReadJob(connection, null, organizationId, generationId);
        }
    }

    public IReadOnlyList<ReportGenerationJobRecord> ListGenerationJobs(
        string organizationId,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        if (limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"""
                {JobSelect}
                WHERE organization_id = $organization
                ORDER BY created_at DESC, generation_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<ReportGenerationJobRecord>();
            while (reader.Read())
            {
                rows.Add(ReadJobColumns(reader));
            }

            return rows;
        }
    }

    public ReportGenerationJobRecord? ClaimGenerationJob(
        string organizationId,
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration)
    {
        RequireOrganization(organizationId);
        var owner = RequireSafeText(leaseOwner, 128, nameof(leaseOwner));
        if (leaseDuration <= TimeSpan.Zero
            || leaseDuration > TimeSpan.FromSeconds(ReportingJobPolicies.MaxLeaseSeconds))
        {
            throw new ReportingValidationException(
                $"Lease duration must be between 1 and {ReportingJobPolicies.MaxLeaseSeconds} seconds.",
                "report.job.invalid");
        }

        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.Add(leaseDuration))!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            _ = RecoverExpiredWithin(connection, transaction, organizationId, now);
            string? generationId = null;
            long expectedVersion = 0;
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText =
                    $"""
                    {JobSelect}
                    WHERE organization_id = $organization
                      AND cancellation_requested = 0
                      AND attempts < max_attempts
                      AND (
                        (state = 'queued'
                         AND (next_attempt_at IS NULL OR next_attempt_at <= $now))
                        OR (state = 'running'
                            AND lease_expires_at IS NOT NULL
                            AND lease_expires_at <= $now)
                      )
                    ORDER BY created_at, generation_id
                    LIMIT 1;
                    """;
                Add(select, "$organization", organizationId);
                Add(select, "$now", timestamp);
                using var reader = select.ExecuteReader();
                if (reader.Read())
                {
                    generationId = reader.GetString(1);
                    expectedVersion = reader.GetInt64(31);
                }
            }

            if (generationId is null)
            {
                transaction.Commit();
                return null;
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET state = 'running',
                        attempts = attempts + 1,
                        lease_owner = $owner,
                        lease_expires_at = $expiry,
                        next_attempt_at = NULL,
                        started_at = COALESCE(started_at, $now),
                        updated_at = $now,
                        row_version = row_version + 1
                    WHERE organization_id = $organization
                      AND generation_id = $generation
                      AND row_version = $expectedVersion
                      AND cancellation_requested = 0
                      AND (state = 'queued'
                           OR (state = 'running' AND lease_expires_at <= $now));
                    """;
                Add(update, "$owner", owner);
                Add(update, "$expiry", expiry);
                Add(update, "$now", timestamp);
                Add(update, "$organization", organizationId);
                Add(update, "$generation", generationId);
                Add(update, "$expectedVersion", expectedVersion);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new ReportingConflictException(
                        "The generation job could not be claimed.",
                        "report.generation.claim-conflict");
                }
            }

            var claimed = ReadJob(connection, transaction, organizationId, generationId)!;
            transaction.Commit();
            return claimed;
        }
    }

    public int RecoverExpiredGenerationLeases(string organizationId, DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var recovered = RecoverExpiredWithin(connection, transaction, organizationId, now);
            transaction.Commit();
            return recovered.Count;
        }
    }

    public IReadOnlyList<ReportGenerationJobRecord> RecoverExpiredGenerationJobs(
        string organizationId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var recovered = RecoverExpiredWithin(connection, transaction, organizationId, now);
            transaction.Commit();
            return recovered;
        }
    }

    public bool RenewGenerationLease(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var owner = RequireSafeText(leaseOwner, 128, nameof(leaseOwner));
        if (leaseDuration <= TimeSpan.Zero
            || leaseDuration > TimeSpan.FromSeconds(ReportingJobPolicies.MaxLeaseSeconds))
        {
            throw new ReportingValidationException(
                $"Lease duration must be between 1 and {ReportingJobPolicies.MaxLeaseSeconds} seconds.",
                "report.job.invalid");
        }

        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.Add(leaseDuration))!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText =
                """
                UPDATE report_generation_jobs
                SET lease_expires_at = $expiry,
                    updated_at = $now,
                    row_version = row_version + 1
                WHERE organization_id = $organization
                  AND generation_id = $generation
                  AND state = 'running'
                  AND lease_owner = $owner
                  AND cancellation_requested = 0
                  AND lease_expires_at > $now;
                """;
            Add(update, "$expiry", expiry);
            Add(update, "$now", timestamp);
            Add(update, "$organization", organizationId);
            Add(update, "$generation", generationId);
            Add(update, "$owner", owner);
            var changed = update.ExecuteNonQuery() == 1;
            transaction.Commit();
            return changed;
        }
    }

    private IReadOnlyList<ReportGenerationJobRecord> RecoverExpiredWithin(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        DateTimeOffset now)
    {
        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        var recoveredJobs = new List<ReportGenerationJobRecord>();
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = $"""
                {JobSelect}
                WHERE organization_id = $organization
                  AND state = 'running'
                  AND lease_expires_at IS NOT NULL
                  AND lease_expires_at <= $now
                  AND (cancellation_requested = 1 OR attempts >= max_attempts)
                ORDER BY created_at, generation_id;
                """;
            Add(select, "$now", timestamp);
            Add(select, "$organization", organizationId);
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                recoveredJobs.Add(ReadJobColumns(reader));
            }
        }

        int recovered;
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText =
                """
                UPDATE report_generation_jobs
                SET state = CASE
                        WHEN cancellation_requested = 1 THEN 'cancelled'
                        ELSE 'failed'
                    END,
                    error_code = CASE
                        WHEN cancellation_requested = 1 THEN 'report.generation.cancelled'
                        ELSE COALESCE(error_code, 'report.lease_expired')
                    END,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = NULL,
                    updated_at = $now,
                    terminal_at = COALESCE(terminal_at, $now),
                    snapshot_expires_at = COALESCE(snapshot_expires_at, $expiry),
                    row_version = row_version + 1
                WHERE organization_id = $organization
                  AND state = 'running'
                  AND lease_expires_at IS NOT NULL
                  AND lease_expires_at <= $now
                  AND (cancellation_requested = 1 OR attempts >= max_attempts);
                """;
            Add(update, "$now", timestamp);
            Add(update, "$expiry", expiry);
            Add(update, "$organization", organizationId);
            recovered = update.ExecuteNonQuery();
        }

        if (recovered > 0)
        {
            using var snapshots = connection.CreateCommand();
            snapshots.Transaction = transaction;
            snapshots.CommandText =
                """
                UPDATE report_snapshots
                SET expires_at = $expiry
                WHERE organization_id = $organization
                  AND expires_at IS NULL
                  AND deleted_at IS NULL
                  AND generation_id IN (
                      SELECT generation_id FROM report_generation_jobs
                      WHERE organization_id = $organization AND terminal_at IS NOT NULL);
                """;
            Add(snapshots, "$expiry", expiry);
            Add(snapshots, "$organization", organizationId);
            snapshots.ExecuteNonQuery();
        }

        if (recovered == 0)
        {
            return [];
        }

        var recoveredRecords = recoveredJobs
            .Select(job => ReadJob(connection, transaction, organizationId, job.GenerationId)!)
            .ToArray();
        foreach (var recoveredJob in recoveredRecords)
        {
            EnqueueRecoveredGenerationAudit(
                connection,
                transaction,
                organizationId,
                recoveredJob,
                now);
        }

        return recoveredRecords;
    }

    private static void EnqueueRecoveredGenerationAudit(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        ReportGenerationJobRecord job,
        DateTimeOffset now)
    {
        if (!ReportingGenerationJobStates.IsTerminal(job.State))
        {
            return;
        }

        var scopeKind = job.ProjectId is null
            ? ReportScopeKinds.Organization
            : ReportScopeKinds.Project;
        if (string.Equals(job.State, ReportingGenerationJobStates.Cancelled, StringComparison.Ordinal))
        {
            var cancelledMetadata = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["generationId"] = job.GenerationId,
                ["reportKey"] = job.ReportKey,
                ["reportVersion"] = job.DefinitionVersion,
                ["scopeKind"] = scopeKind,
                ["outcome"] = "cancelled",
                ["format"] = job.Format,
                ["templateKey"] = job.TemplateKey,
                ["templateVersion"] = job.TemplateVersion,
                ["reasonCode"] = "lease_expired",
            };
            if (job.ProjectId is not null)
            {
                cancelledMetadata["projectId"] = job.ProjectId;
            }

            InsertGenerationAuditWithin(
                connection,
                transaction,
                organizationId,
                job.GenerationId,
                new ReportGenerationAuditRequest(
                    ReportingAuditEvents.GenerationCancelled,
                    "cancel",
                    ReportingAuditContract.SuccessOutcome,
                    cancelledMetadata),
                now);
            return;
        }

        var failedMetadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = job.GenerationId,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["templateKey"] = job.TemplateKey,
            ["templateVersion"] = job.TemplateVersion,
            ["format"] = job.Format,
            ["scopeKind"] = scopeKind,
            ["errorCode"] = job.ErrorCode ?? "report.lease_expired",
        };
        if (job.ProjectId is not null)
        {
            failedMetadata["projectId"] = job.ProjectId;
        }

        if (job.RendererId is not null && job.RendererVersion is not null)
        {
            failedMetadata["rendererId"] = job.RendererId;
            failedMetadata["rendererVersion"] = job.RendererVersion;
        }

        InsertGenerationAuditWithin(
            connection,
            transaction,
            organizationId,
            job.GenerationId,
            new ReportGenerationAuditRequest(
                ReportingAuditEvents.GenerationFailed,
                "fail",
                ReportingAuditContract.FailureOutcome,
                failedMetadata),
            now);
    }

    private static ReportGenerationJobRecord? FindGenerationByIdempotency(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string idempotencyKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"""
            {JobSelect}
            WHERE organization_id = $organization AND idempotency_key = $key;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$key", idempotencyKey);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadJobColumns(reader) : null;
    }

    private static ReportGenerationJobRecord? ReadJob(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string generationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"""
            {JobSelect}
            WHERE organization_id = $organization AND generation_id = $generation;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$generation", generationId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadJobColumns(reader) : null;
    }

    private static ReportGenerationJobRecord ReadJobColumns(SqliteDataReader reader)
    {
        var snapshotExpiresAt = reader.IsDBNull(29)
            ? (DateTimeOffset?)null
            : ParseTimestamp(reader.GetString(29));
        var snapshotExpired = reader.GetInt32(30) == 1
            || (snapshotExpiresAt is { } expiresAt
                && expiresAt <= DateTimeOffset.UtcNow);
        return new ReportGenerationJobRecord(
            reader.GetString(1),
            reader.GetString(0),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4),
            reader.GetString(5),
            reader.GetInt32(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.GetString(11),
            reader.GetInt32(12),
            reader.GetInt32(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15)),
            reader.IsDBNull(16) ? null : ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.GetInt32(18) == 1,
            reader.IsDBNull(19) ? null : reader.GetString(19),
            reader.IsDBNull(20) ? null : reader.GetString(20),
            reader.IsDBNull(21) ? null : reader.GetString(21),
            reader.IsDBNull(22) ? null : reader.GetInt32(22),
            reader.IsDBNull(23) ? null : reader.GetString(23),
            ParseTimestamp(reader.GetString(24)),
            ParseTimestamp(reader.GetString(25)),
            reader.IsDBNull(26) ? null : ParseTimestamp(reader.GetString(26)),
            reader.IsDBNull(27) ? null : ParseTimestamp(reader.GetString(27)),
            reader.IsDBNull(28) ? null : ParseTimestamp(reader.GetString(28)),
            snapshotExpiresAt,
            snapshotExpired,
            reader.GetInt64(31));
    }

    private static void SetSnapshotExpiry(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string generationId,
        string expiry)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE report_snapshots
            SET expires_at = $expiry
            WHERE organization_id = $organization
              AND generation_id = $generation
              AND expires_at IS NULL
              AND deleted_at IS NULL;
            """;
        Add(command, "$expiry", expiry);
        Add(command, "$organization", organizationId);
        Add(command, "$generation", generationId);
        command.ExecuteNonQuery();
    }
}
