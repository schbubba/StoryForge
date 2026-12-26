using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed record CalendarMigrationRecord(
    int Version,
    string Name,
    DateTimeOffset AppliedAt);

/// <summary>
/// The only writer of calendar.db. Connections stay private so every migration,
/// read and write goes through this store and carries an organization scope.
/// The module never opens another module database; host composition supplies a
/// narrow <see cref="ICalendarDirectoryPort"/> when cross-store checks are needed.
/// </summary>
public sealed partial class CalendarStore
{
    private sealed record Migration(int Version, string Name, string Sql);

    private static readonly Migration[] Migrations =
    [
        new(
            1,
            "calendar_core",
            """
            CREATE TABLE IF NOT EXISTS platform_calendars (
                calendar_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                scope TEXT NOT NULL CHECK (scope IN ('personal', 'organization', 'project')),
                owner_user_id TEXT NULL,
                project_id TEXT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                time_zone TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'archived')),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                CHECK (
                    (scope = 'personal' AND owner_user_id IS NOT NULL AND project_id IS NULL)
                    OR (scope = 'organization' AND owner_user_id IS NULL AND project_id IS NULL)
                    OR (scope = 'project' AND owner_user_id IS NULL AND project_id IS NOT NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS platform_calendars_org_scope_status
                ON platform_calendars (organization_id, scope, status, calendar_id);

            CREATE TABLE IF NOT EXISTS platform_events (
                event_id TEXT PRIMARY KEY,
                calendar_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                organizer_user_id TEXT NOT NULL,
                title TEXT NOT NULL,
                description TEXT NULL,
                location TEXT NULL,
                meeting_url TEXT NULL,
                visibility TEXT NOT NULL CHECK (visibility IN ('default', 'private')),
                status TEXT NOT NULL CHECK (status IN ('tentative', 'confirmed', 'cancelled')),
                all_day INTEGER NOT NULL CHECK (all_day IN (0, 1)),
                start_at TEXT NULL,
                end_at TEXT NULL,
                start_date TEXT NULL,
                end_date_exclusive TEXT NULL,
                time_zone TEXT NOT NULL,
                recurrence_frequency TEXT NULL CHECK (
                    recurrence_frequency IS NULL OR recurrence_frequency IN ('daily', 'weekly')),
                recurrence_interval INTEGER NULL CHECK (
                    recurrence_interval IS NULL OR recurrence_interval BETWEEN 1 AND 52),
                recurrence_by_day_json TEXT NOT NULL DEFAULT '[]',
                recurrence_count INTEGER NULL CHECK (
                    recurrence_count IS NULL OR recurrence_count BETWEEN 1 AND 500),
                recurrence_until_kind TEXT NULL CHECK (
                    recurrence_until_kind IS NULL
                    OR recurrence_until_kind IN ('local_date', 'utc_instant')),
                recurrence_until_value TEXT NULL,
                sequence INTEGER NOT NULL CHECK (sequence >= 0),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                cancelled_at TEXT NULL,
                CHECK (
                    (all_day = 1 AND start_at IS NULL AND end_at IS NULL
                        AND start_date IS NOT NULL AND end_date_exclusive IS NOT NULL
                        AND end_date_exclusive > start_date)
                    OR (all_day = 0 AND start_at IS NOT NULL AND end_at IS NOT NULL
                        AND start_date IS NULL AND end_date_exclusive IS NULL
                        AND end_at > start_at)
                ),
                CHECK (
                    (status = 'cancelled' AND cancelled_at IS NOT NULL)
                    OR (status <> 'cancelled' AND cancelled_at IS NULL)
                ),
                CHECK (
                    (recurrence_frequency IS NULL
                        AND recurrence_interval IS NULL
                        AND recurrence_by_day_json = '[]'
                        AND recurrence_count IS NULL
                        AND recurrence_until_kind IS NULL
                        AND recurrence_until_value IS NULL)
                    OR (recurrence_frequency IS NOT NULL
                        AND recurrence_interval BETWEEN 1 AND 52
                        AND (
                            (recurrence_count BETWEEN 1 AND 500
                                AND recurrence_until_kind IS NULL
                                AND recurrence_until_value IS NULL)
                            OR (recurrence_count IS NULL
                                AND recurrence_until_kind IS NOT NULL
                                AND recurrence_until_value IS NOT NULL)
                        ))
                )
            );
            CREATE INDEX IF NOT EXISTS platform_events_org_calendar_start_end
                ON platform_events (organization_id, calendar_id, start_at, end_at);
            CREATE INDEX IF NOT EXISTS platform_events_org_calendar_all_day
                ON platform_events (
                    organization_id, calendar_id, start_date, end_date_exclusive);
            CREATE INDEX IF NOT EXISTS platform_events_cancelled_retention
                ON platform_events (status, cancelled_at, organization_id, event_id);
            CREATE INDEX IF NOT EXISTS platform_events_org_calendar_status
                ON platform_events (organization_id, calendar_id, status, event_id);

            CREATE TABLE IF NOT EXISTS platform_event_occurrences (
                occurrence_id TEXT PRIMARY KEY,
                event_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                occurrence_key TEXT NOT NULL,
                action TEXT NOT NULL CHECK (action IN ('modified', 'cancelled')),
                replacement_all_day INTEGER NULL CHECK (
                    replacement_all_day IS NULL OR replacement_all_day IN (0, 1)),
                replacement_start_at TEXT NULL,
                replacement_end_at TEXT NULL,
                replacement_start_date TEXT NULL,
                replacement_end_date_exclusive TEXT NULL,
                replacement_title TEXT NULL,
                replacement_description TEXT NULL,
                replacement_location TEXT NULL,
                replacement_meeting_url TEXT NULL,
                replacement_reminders_json TEXT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (event_id, occurrence_key),
                CHECK (
                    (action = 'cancelled'
                        AND replacement_all_day IS NULL
                        AND replacement_start_at IS NULL
                        AND replacement_end_at IS NULL
                        AND replacement_start_date IS NULL
                        AND replacement_end_date_exclusive IS NULL
                        AND replacement_title IS NULL
                        AND replacement_description IS NULL
                        AND replacement_location IS NULL
                        AND replacement_meeting_url IS NULL
                        AND replacement_reminders_json IS NULL)
                    OR (action = 'modified'
                        AND replacement_all_day IS NOT NULL
                        AND (
                            (replacement_all_day = 1
                                AND replacement_start_date IS NOT NULL
                                AND replacement_end_date_exclusive IS NOT NULL
                                AND replacement_start_date < replacement_end_date_exclusive
                                AND replacement_start_at IS NULL
                                AND replacement_end_at IS NULL)
                            OR (replacement_all_day = 0
                                AND replacement_start_at IS NOT NULL
                                AND replacement_end_at IS NOT NULL
                                AND replacement_start_at < replacement_end_at
                                AND replacement_start_date IS NULL
                                AND replacement_end_date_exclusive IS NULL)
                        ))
                )
            );
            CREATE INDEX IF NOT EXISTS platform_event_occurrences_event
                ON platform_event_occurrences (event_id, occurrence_key);
            CREATE INDEX IF NOT EXISTS platform_event_occurrences_org
                ON platform_event_occurrences (organization_id, event_id);

            CREATE TABLE IF NOT EXISTS platform_event_participants (
                event_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                user_id TEXT NOT NULL,
                role TEXT NOT NULL CHECK (role IN ('organizer', 'attendee')),
                response TEXT NOT NULL CHECK (
                    response IN ('pending', 'accepted', 'tentative', 'declined')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (event_id, user_id)
            );
            CREATE INDEX IF NOT EXISTS platform_event_participants_org
                ON platform_event_participants (organization_id, event_id, user_id);

            CREATE TABLE IF NOT EXISTS platform_event_reminders (
                event_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                minutes_before_start INTEGER NOT NULL CHECK (
                    minutes_before_start BETWEEN 0 AND 10080),
                display_method TEXT NOT NULL DEFAULT 'display' CHECK (display_method = 'display'),
                created_at TEXT NOT NULL,
                PRIMARY KEY (event_id, minutes_before_start)
            );
            CREATE INDEX IF NOT EXISTS platform_event_reminders_org
                ON platform_event_reminders (organization_id, event_id);
            """),
        .. AdditionalMigrations(),
    ];

    private readonly string _connectionString;
    private readonly ICalendarDirectoryPort? _directory;
    private readonly object _gate = new();

    public CalendarStore(string databasePath, ICalendarDirectoryPort? directory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _directory = directory;
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
        }.ToString();
        Initialize();
    }

    public string DatabasePath { get; }

    public int SchemaVersion => Migrations[^1].Version;

    /// <summary>
    /// Runs ordered, additive SQLite migrations. Each version is recorded once,
    /// so repeated startup is idempotent and leaves existing data intact.
    /// </summary>
    public void Initialize()
    {
        lock (_gate)
        {
            using var connection = Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA journal_mode = WAL;";
                pragma.ExecuteNonQuery();
            }

            using var transaction = connection.BeginTransaction(deferred: false);
            using (var create = connection.CreateCommand())
            {
                create.Transaction = transaction;
                create.CommandText = """
                    CREATE TABLE IF NOT EXISTS schema_migrations (
                        version INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        applied_at TEXT NOT NULL
                    );
                    """;
                create.ExecuteNonQuery();
            }

            var applied = AppliedVersions(connection, transaction);
            foreach (var migration in Migrations)
            {
                if (applied.Contains(migration.Version))
                {
                    continue;
                }

                using (var migrate = connection.CreateCommand())
                {
                    migrate.Transaction = transaction;
                    migrate.CommandText = migration.Sql;
                    migrate.ExecuteNonQuery();
                }

                using var record = connection.CreateCommand();
                record.Transaction = transaction;
                record.CommandText = """
                    INSERT INTO schema_migrations (version, name, applied_at)
                    VALUES ($version, $name, $applied);
                    """;
                Add(record, "$version", migration.Version);
                Add(record, "$name", migration.Name);
                Add(record, "$applied", Timestamp(DateTimeOffset.UtcNow));
                record.ExecuteNonQuery();
            }

            transaction.Commit();
            RestrictFile(DatabasePath);
        }
    }

    public IReadOnlyList<CalendarMigrationRecord> AppliedMigrations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT version, name, applied_at
                FROM schema_migrations
                ORDER BY version;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarMigrationRecord>();
            while (reader.Read())
            {
                rows.Add(new CalendarMigrationRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    ParseTimestamp(reader.GetString(2))));
            }

            return rows;
        }
    }

    /// <summary>
    /// Removes every calendar row owned by one organization. Used when an
    /// organization is removed, and by local owner reset for all organizations.
    /// Connection rows carry vault:// references only; deleting the rows removes
    /// those references from calendar.db.
    /// </summary>
    public int PurgeOrganization(string organizationId)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var removed = 0;
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    $"DELETE FROM {table} WHERE organization_id = $organization;";
                Add(command, "$organization", organizationId);
                removed += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return removed;
        }
    }

    /// <summary>Removes every calendar row for all organizations (local owner reset).</summary>
    public int PurgeAllData()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var removed = 0;
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM {table};";
                removed += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return removed;
        }
    }

    private static readonly string[] OrganizationTables =
    [
        "platform_sync_outbox",
        "platform_sync_conflicts",
        "platform_sync_mappings",
        "platform_sync_bindings",
        "platform_connections",
        "platform_feeds",
        "platform_event_reminders",
        "platform_event_participants",
        "platform_event_occurrences",
        "platform_events",
        "platform_calendars",
    ];

    private static HashSet<int> AppliedVersions(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT version FROM schema_migrations;";
        using var reader = command.ExecuteReader();
        var versions = new HashSet<int>();
        while (reader.Read())
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private void RequireDirectoryCalendar(CalendarRecord calendar)
    {
        if (_directory is null)
        {
            return;
        }

        if (!_directory.IsActiveOrganization(calendar.OrganizationId))
        {
            throw Invalid("organization is not active.");
        }

        if (calendar.Scope == CalendarScope.Personal
            && !_directory.IsActiveOrganizationUser(
                calendar.OrganizationId,
                calendar.OwnerUserId!))
        {
            throw Invalid("A personal calendar requires an active user in the organization.");
        }

        if (calendar.Scope == CalendarScope.Project
            && !_directory.ProjectBelongsToOrganization(
                calendar.OrganizationId,
                calendar.ProjectId!))
        {
            throw Invalid("A project calendar requires a project in the same organization.");
        }
    }

    private void RequireDirectoryEvent(CalendarEventRecord calendarEvent)
    {
        if (_directory is null)
        {
            return;
        }

        if (!_directory.IsActiveOrganizationUser(
                calendarEvent.OrganizationId,
                calendarEvent.OrganizerUserId))
        {
            throw Invalid("The event organizer must be an active organization user.");
        }

        foreach (var participant in calendarEvent.Participants)
        {
            if (!_directory.IsActiveOrganizationUser(
                    calendarEvent.OrganizationId,
                    participant.UserId))
            {
                throw Invalid("Every participant must be an active organization user.");
            }
        }
    }

    private static string RequireOrganization(string? value) =>
        CalendarText.RequireId(value, "organizationId");

    private static string RequireJsonStringArray(
        string? value,
        string parameter,
        int maxItems = 32,
        int maxItemLength = 256)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > CalendarLimits.MaxJsonLength)
        {
            throw Invalid($"{parameter} must be a bounded JSON string array.");
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw Invalid($"{parameter} must be a JSON string array.");
            }

            var items = new List<string>();
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"{parameter} must contain only strings.");
                }

                var item = element.GetString()?.Trim() ?? string.Empty;
                if (item.Length == 0
                    || item.Length > maxItemLength
                    || item.Any(char.IsControl)
                    || CalendarText.ContainsHtml(item)
                    || !unique.Add(item))
                {
                    throw Invalid($"{parameter} contains an invalid or duplicate item.");
                }

                items.Add(item);
            }

            if (items.Count > maxItems)
            {
                throw Invalid($"{parameter} must contain at most {maxItems} items.");
            }

            return JsonSerializer.Serialize(items);
        }
        catch (JsonException exception)
        {
            throw Invalid($"{parameter} must be valid JSON.", exception);
        }
    }

    private static string? OptionalJsonObject(string? value, string parameter)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > CalendarLimits.MaxJsonLength)
        {
            throw Invalid($"{parameter} must be at most {CalendarLimits.MaxJsonLength} characters.");
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw Invalid($"{parameter} must be a JSON object.");
            }

            return document.RootElement.GetRawText();
        }
        catch (JsonException exception)
        {
            throw Invalid($"{parameter} must be valid JSON.", exception);
        }
    }

    private static string RequireOpaqueValue(
        string? value,
        string parameter,
        int maxLength = CalendarLimits.MaxOpaqueValueLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > maxLength)
        {
            throw Invalid($"{parameter} is required and must be bounded.");
        }

        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
                {
                    throw Invalid($"{parameter} must contain valid Unicode.");
                }

                index++;
                continue;
            }

            if (char.IsLowSurrogate(character) || char.IsControl(character))
            {
                throw Invalid($"{parameter} must not contain invalid Unicode or control characters.");
            }
        }

        return text;
    }

    private static string? OptionalOpaqueValue(
        string? value,
        string parameter,
        int maxLength = CalendarLimits.MaxOpaqueValueLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return RequireOpaqueValue(text, parameter, maxLength);
    }

    private static string RequireExternalId(string? value, string parameter)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)
            || text.Length > CalendarLimits.MaxExternalIdLength
            || !char.IsAsciiLetterOrDigit(text[0])
            || text.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '@' or '.' or '_' or ':' or '+' or '-' or '=')))
        {
            throw Invalid($"{parameter} must be a bounded external identifier.");
        }

        return text;
    }

    private static string? OptionalExternalId(string? value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireExternalId(value, parameter);
    }

    private static string RequireTokenSelector(string? value) =>
        CalendarText.RequireId(value, "tokenSelector");

    private static string RequireTokenHash(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length is < 32 or > CalendarLimits.MaxTokenHashLength
            || !text.All(char.IsAsciiHexDigit))
        {
            throw Invalid(
                $"tokenHash must be {32}-{CalendarLimits.MaxTokenHashLength} hexadecimal characters.");
        }

        return text;
    }

    private static string? OptionalSecretReference(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!text.StartsWith("vault://", StringComparison.Ordinal)
            || text.Length > CalendarLimits.MaxSecretReferenceLength
            || text.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is ':' or '/' or '.' or '_' or '-')))
        {
            throw Invalid("secretReference must be a vault:// reference, never a secret value.");
        }

        return text;
    }

    private static string RequireProvider(string? value)
    {
        var provider = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!string.Equals(provider, "google", StringComparison.Ordinal))
        {
            throw Invalid("provider must be google.");
        }

        return provider;
    }

    private static string? OptionalErrorCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var code = CalendarText.RequireId(value, "lastErrorCode");
        if (code.Length > CalendarLimits.MaxErrorCodeLength)
        {
            throw Invalid(
                $"lastErrorCode must be at most {CalendarLimits.MaxErrorCodeLength} characters.");
        }

        return code;
    }

    private static string? OptionalSafeLabel(string? value, string parameter, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return CalendarText.RequireSingleLineText(value, parameter, maxLength);
    }

    private static string RequireIdempotencyKey(string? value)
    {
        var key = CalendarText.RequireId(value, "idempotencyKey");
        if (key.Length > CalendarLimits.MaxIdempotencyKeyLength)
        {
            throw Invalid(
                $"idempotencyKey must be at most {CalendarLimits.MaxIdempotencyKeyLength} characters.");
        }

        return key;
    }

    private static string ScopeToken(CalendarScope scope) => Token(scope);

    private static string Token<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        var builder = new StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            var character = name[index];
            if (char.IsUpper(character) && index > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(character));
        }

        return builder.ToString();
    }

    private static T ParseToken<T>(string value, string parameter)
        where T : struct, Enum
    {
        var normalized = value.Replace("_", string.Empty, StringComparison.Ordinal);
        if (!Enum.TryParse<T>(normalized, ignoreCase: true, out var parsed)
            || !Enum.IsDefined(parsed))
        {
            throw Invalid($"{parameter} contains an unsupported value.");
        }

        return parsed;
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string DateText(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static DateOnly ParseDate(string value) =>
        DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool IsUniqueViolation(SqliteException exception) =>
        exception.SqliteErrorCode == 19;

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static CalendarValidationException Invalid(
        string message,
        Exception? inner = null) =>
        inner is null
            ? new CalendarValidationException(message)
            : new CalendarValidationException($"{message} ({inner.Message})");
}
