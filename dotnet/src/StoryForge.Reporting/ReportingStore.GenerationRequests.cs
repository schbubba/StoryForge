using Microsoft.Data.Sqlite;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    private static readonly System.Text.Json.JsonSerializerOptions RequestJson =
        new(System.Text.Json.JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
        };

    public ReportGenerationRequestRecord? GetGenerationRequest(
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
                SELECT organization_id, generation_id, initiator_type, initiator_id,
                       initiator_name, initiator_organization_id, parameters_json,
                       as_of, time_zone, locale, request_kind, previous_generation_id
                FROM report_generation_requests
                WHERE organization_id = $organization AND generation_id = $generation;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$generation", generationId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            Dictionary<string, string?> parameters;
            try
            {
                parameters = System.Text.Json.JsonSerializer.Deserialize<
                        Dictionary<string, string?>>(
                        reader.GetString(6),
                        RequestJson)
                    ?? throw new ReportingCorruptionException(
                        "The generation request record is not valid.",
                        "report.generation.corrupt");
            }
            catch (System.Text.Json.JsonException)
            {
                throw new ReportingCorruptionException(
                    "The generation request record is not valid.",
                    "report.generation.corrupt");
            }

            return new ReportGenerationRequestRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                parameters,
                ParseTimestamp(reader.GetString(7)),
                reader.GetString(8),
                reader.GetString(9),
                reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11));
        }
    }

    public IReadOnlyList<ReportGenerationJobRecord> ListGenerationJobsForProject(
        string organizationId,
        string projectId,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(projectId, nameof(projectId));
        RequireListLimit(limit);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"""
                {JobSelect}
                WHERE organization_id = $organization AND project_id = $project
                ORDER BY created_at DESC, generation_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$project", projectId);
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

    public IReadOnlyList<ReportGenerationJobRecord> ListOrganizationGenerationJobs(
        string organizationId,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        RequireListLimit(limit);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"""
                {JobSelect}
                WHERE organization_id = $organization AND project_id IS NULL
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

    public IReadOnlyList<string> ListGenerationOrganizationsWithRunnableJobs(
        DateTimeOffset now)
    {
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT DISTINCT organization_id
                FROM report_generation_jobs
                WHERE (
                    state = 'queued'
                    AND cancellation_requested = 0
                    AND attempts < max_attempts
                    AND (next_attempt_at IS NULL OR next_attempt_at <= $now)
                  )
                  OR (
                    state = 'running'
                    AND lease_expires_at IS NOT NULL
                    AND lease_expires_at <= $now
                  )
                ORDER BY organization_id;
                """;
            Add(command, "$now", timestamp);
            using var reader = command.ExecuteReader();
            var organizations = new List<string>();
            while (reader.Read())
            {
                organizations.Add(reader.GetString(0));
            }

            return organizations;
        }
    }

    private static void RequireListLimit(int limit)
    {
        if (limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }
    }

    private static void ValidateRequestInput(ReportGenerationRequestInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ReportingIdentifiers.Validate(
            input.InitiatorType,
            nameof(input.InitiatorType));
        RequireSafeText(input.InitiatorId, 128, nameof(input.InitiatorId));
        RequireSafeText(input.InitiatorName, 128, nameof(input.InitiatorName));
        RequireOptionalId(
            input.InitiatorOrganizationId,
            nameof(input.InitiatorOrganizationId));
        if (!ReportGenerationRequestKinds.IsValid(input.RequestKind))
        {
            throw new ReportingValidationException(
                "requestKind is not valid.",
                "report.job.invalid");
        }

        if (input.PreviousGenerationId is not null)
        {
            RequireOptionalId(
                input.PreviousGenerationId,
                nameof(input.PreviousGenerationId));
        }

        if (input.AsOf == default)
        {
            throw new ReportingValidationException(
                "asOf is not valid.",
                "report.job.invalid");
        }

        ReportValidationHelpers.RequireTimeZone(input.TimeZone, "timeZone");
        ReportValidationHelpers.RequireLocale(input.Locale, "locale");
        var parameters = input.Parameters
            ?? new Dictionary<string, string?>(StringComparer.Ordinal);
        if (parameters.Count > ReportingLimits.MaxParameters)
        {
            throw new ReportingValidationException(
                "The report request has too many parameters.",
                "report.parameter.invalid");
        }

        foreach (var (key, value) in parameters)
        {
            ReportingIdentifiers.Validate(
                key,
                "parameter.key",
                "report.parameter.invalid");
            if (value is not null)
            {
                ReportValidationHelpers.OptionalText(
                    value,
                    500,
                    $"parameter '{key}'",
                    "report.parameter.invalid");
            }
        }
    }

    private static void InsertGenerationRequest(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string generationId,
        ReportGenerationRequestInput input,
        string timestamp)
    {
        var parameters = (input.Parameters
                ?? new Dictionary<string, string?>(StringComparer.Ordinal))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            """
            INSERT INTO report_generation_requests (
                organization_id, generation_id, initiator_type, initiator_id,
                initiator_name, initiator_organization_id, parameters_json,
                as_of, time_zone, locale, request_kind, previous_generation_id,
                created_at)
            VALUES (
                $organization, $generation, $type, $initiator,
                $name, $boundOrganization, $parameters,
                $asOf, $timeZone, $locale, $kind, $previous,
                $now);
            """;
        Add(insert, "$organization", organizationId);
        Add(insert, "$generation", generationId);
        Add(insert, "$type", input.InitiatorType);
        Add(insert, "$initiator", input.InitiatorId);
        Add(insert, "$name", input.InitiatorName);
        Add(insert, "$boundOrganization", input.InitiatorOrganizationId);
        Add(
            insert,
            "$parameters",
            System.Text.Json.JsonSerializer.Serialize(parameters, RequestJson));
        Add(insert, "$asOf", Timestamp(input.AsOf));
        Add(insert, "$timeZone", input.TimeZone);
        Add(insert, "$locale", input.Locale);
        Add(insert, "$kind", input.RequestKind);
        Add(insert, "$previous", input.PreviousGenerationId);
        Add(insert, "$now", timestamp);
        insert.ExecuteNonQuery();
    }
}
