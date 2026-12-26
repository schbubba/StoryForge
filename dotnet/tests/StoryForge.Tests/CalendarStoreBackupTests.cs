using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Settings;
using StoryForge.Calendar;

namespace StoryForge.Tests;

/// <summary>Full-instance backup and restore coverage for calendar.db.</summary>
public sealed class CalendarStoreBackupTests
{
    private const string Passphrase = "calendar-backup-test-passphrase-2026";
    private static readonly DateTimeOffset BaseTime = CalendarTestSupport.BaseTime;

    [Fact]
    public async Task Full_backup_restores_calendar_rows_and_validates_calendar_organization_references()
    {
        using var temp = new TempDirectory();
        var passphraseFile = WritePassphraseFile(temp.Path);

        var data = Path.Combine(temp.Path, "data");
        CreateAppDatabase(data, ["org_backup"]);
        CreateProjectDatabase(data, [("proj_backup", "org_backup")]);
        var store = new CalendarStore(Path.Combine(data, "calendar.db"));
        const string organizationId = "org_backup";
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_backup"));
        _ = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                scope: CalendarScope.Project,
                projectId: "proj_backup",
                organizationId: organizationId,
                calendarId: "cal_backup_project"));
        var eventRecord = store.CreateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                eventId: "cevt_backup",
                participants:
                [
                    new CalendarParticipant(
                        "user_owner",
                        CalendarParticipantRole.Organizer,
                        CalendarParticipantResponse.Accepted),
                ],
                reminders: [new CalendarReminder(10)]),
            BaseTime);
        var connection = store.CreateConnection(new CalendarConnectionRecord(
            "cconn_backup",
            organizationId,
            "user_owner",
            CalendarConnectionOwnerType.User,
            "google",
            CalendarConnectionStatus.Connected,
            "vault://calendar/cconn_backup",
            """["calendar.events"]""",
            "owner@example.com",
            1,
            BaseTime,
            BaseTime,
            null));
        var externalCalendarId = "ext_cal_backup@group.calendar.google.com";
        var binding = store.CreateBinding(new CalendarSyncBindingRecord(
            "bind_backup",
            organizationId,
            connection.ConnectionId,
            calendar.CalendarId,
            CalendarSyncBindingDirection.TwoWay,
            CalendarSyncBindingStatus.Active,
            externalCalendarId,
            "sync-token-backup",
            """{"channelId":"ch-backup"}""",
            null,
            null,
            1,
            BaseTime,
            BaseTime));
        var mapping = store.CreateMapping(new CalendarSyncMappingRecord(
            "map_backup",
            organizationId,
            binding.BindingId,
            eventRecord.EventId,
            externalCalendarId,
            "ext_evt_backup@google.com",
            "ical-uid-backup",
            "etag-backup",
            BaseTime,
            1,
            new string('b', 64),
            null,
            null,
            BaseTime,
            BaseTime));
        var conflict = store.CreateConflict(new CalendarSyncConflictRecord(
            "conf_backup",
            organizationId,
            connection.ConnectionId,
            binding.BindingId,
            eventRecord.EventId,
            """["title","start"]""",
            1,
            new string('b', 64),
            "etag-backup",
            new string('c', 64),
            CalendarSyncConflictState.Open,
            1,
            BaseTime,
            BaseTime,
            null));
        var outbox = store.EnqueueOutbox(new CalendarSyncOutboxRecord(
            "cout_backup",
            organizationId,
            connection.ConnectionId,
            binding.BindingId,
            eventRecord.EventId,
            1,
            CalendarSyncOutboxOperation.Upsert,
            "idem_backup",
            CalendarSyncOutboxStatus.Pending,
            0,
            null,
            null,
            BaseTime,
            null,
            null,
            BaseTime,
            BaseTime,
            null));

        var policy = new BackupPolicy { PassphraseFile = passphraseFile };
        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync(BaseTime.AddMinutes(1));
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        Assert.True(File.Exists(archivePath));

        var restoredDirectory = Path.Combine(temp.Path, "restored");
        var result = FullInstanceBackupService.Restore(
            archivePath,
            restoredDirectory,
            passphraseFile,
            policy);
        Assert.True(result.FilesRestored > 0);

        var restored = new CalendarStore(Path.Combine(restoredDirectory, "calendar.db"));
        Assert.Equal(3, restored.SchemaVersion);
        Assert.Equal(calendar, restored.GetCalendar(organizationId, calendar.CalendarId));
        Assert.Equal(
            "proj_backup",
            restored.GetCalendar(organizationId, "cal_backup_project")!.ProjectId);
        var restoredEvent = restored.GetEvent(organizationId, eventRecord.EventId)!;
        Assert.Equal(eventRecord.EventId, restoredEvent.EventId);
        Assert.Equal(eventRecord.Title, restoredEvent.Title);
        Assert.Equal(eventRecord.Time, restoredEvent.Time);
        Assert.Equal(eventRecord.Participants, restoredEvent.Participants);
        Assert.Equal(eventRecord.Reminders, restoredEvent.Reminders);
        Assert.Equal(connection, restored.GetConnection(organizationId, connection.ConnectionId));
        Assert.Equal(binding, restored.GetBinding(organizationId, binding.BindingId));
        Assert.Equal(mapping, restored.GetMapping(organizationId, mapping.MappingId));
        Assert.Equal(conflict, restored.GetConflict(organizationId, conflict.ConflictId));
        Assert.Equal(outbox, restored.GetOutbox(organizationId, outbox.OutboxId));

        foreach (var (name, organizationIds) in new (string Name, IReadOnlyList<string>? Ids)[]
                 {
                     ("missing-org-data", ["org_other"]),
                     ("no-org-table-data", null),
                 })
        {
            var invalidData = Path.Combine(temp.Path, name);
            if (organizationIds is not null)
            {
                CreateAppDatabase(invalidData, organizationIds);
            }

            var invalidStore = new CalendarStore(Path.Combine(invalidData, "calendar.db"));
            var invalidCalendar = invalidStore.CreateCalendar(
                CalendarTestSupport.SharedCalendar(
                    organizationId: "org_missing_from_app",
                    calendarId: "cal_invalid"));
            _ = invalidStore.CreateEvent(
                CalendarTestSupport.EventRecord(invalidCalendar, eventId: "cevt_invalid"),
                BaseTime);
            var invalidService = new FullInstanceBackupService(invalidData, policy);
            var invalidBackup = await invalidService.CreateAsync(BaseTime.AddMinutes(1));
            var invalidArchive = Path.Combine(
                invalidService.DestinationDirectory,
                invalidBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
            var target = Path.Combine(temp.Path, name + "-restored");
            var failure = Assert.Throws<InvalidDataException>(() =>
                FullInstanceBackupService.Restore(invalidArchive, target, passphraseFile));
            Assert.Contains(
                "organization is missing",
                failure.Message,
                StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(target));
        }

        var missingProjectData = Path.Combine(temp.Path, "missing-project-data");
        CreateAppDatabase(missingProjectData, ["org_backup"]);
        CreateProjectDatabase(missingProjectData, []);
        var missingProjectStore = new CalendarStore(Path.Combine(missingProjectData, "calendar.db"));
        _ = missingProjectStore.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                scope: CalendarScope.Project,
                projectId: "proj_missing",
                organizationId: "org_backup",
                calendarId: "cal_missing_project"));
        var missingProjectService = new FullInstanceBackupService(missingProjectData, policy);
        var missingProjectBackup = await missingProjectService.CreateAsync(BaseTime.AddMinutes(1));
        var missingProjectArchive = Path.Combine(
            missingProjectService.DestinationDirectory,
            missingProjectBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var missingProjectTarget = Path.Combine(temp.Path, "missing-project-restored");
        var missingProjectFailure = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(
                missingProjectArchive,
                missingProjectTarget,
                passphraseFile));
        Assert.Contains(
            "project calendar whose project is missing",
            missingProjectFailure.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(missingProjectTarget));

        var danglingData = Path.Combine(temp.Path, "dangling-data");
        CreateAppDatabase(danglingData, ["org_backup"]);
        var danglingStore = new CalendarStore(Path.Combine(danglingData, "calendar.db"));
        var danglingCalendar = danglingStore.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: "org_backup",
                calendarId: "cal_dangling"));
        _ = danglingStore.CreateEvent(
            CalendarTestSupport.EventRecord(danglingCalendar, eventId: "cevt_dangling"),
            BaseTime);
        using (var raw = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = Path.Combine(danglingData, "calendar.db"),
                       Pooling = false,
                   }.ToString()))
        {
            raw.Open();
            using var command = raw.CreateCommand();
            command.CommandText =
                "DELETE FROM platform_calendars WHERE calendar_id = 'cal_dangling';";
            command.ExecuteNonQuery();
        }

        var danglingService = new FullInstanceBackupService(danglingData, policy);
        var danglingBackup = await danglingService.CreateAsync(BaseTime.AddMinutes(1));
        var danglingArchive = Path.Combine(
            danglingService.DestinationDirectory,
            danglingBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var danglingTarget = Path.Combine(temp.Path, "dangling-restored");
        var danglingFailure = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(danglingArchive, danglingTarget, passphraseFile));
        Assert.Contains(
            "event whose calendar is missing",
            danglingFailure.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(danglingTarget));
    }

    private static void CreateProjectDatabase(
        string data,
        IReadOnlyList<(string ProjectId, string OrganizationId)> projects)
    {
        Directory.CreateDirectory(data);
        using var runs = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(data, "runs.db"),
                Pooling = false,
            }.ToString());
        runs.Open();
        using (var create = runs.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE projects (
                    project_id TEXT PRIMARY KEY,
                    organization_id TEXT NULL
                );
                """;
            create.ExecuteNonQuery();
        }

        foreach (var (projectId, organizationId) in projects)
        {
            using var insert = runs.CreateCommand();
            insert.CommandText =
                "INSERT INTO projects (project_id, organization_id) VALUES ($id, $org);";
            insert.Parameters.AddWithValue("$id", projectId);
            insert.Parameters.AddWithValue("$org", organizationId);
            insert.ExecuteNonQuery();
        }
    }

    private static void CreateAppDatabase(string data, IReadOnlyList<string> organizationIds)
    {
        Directory.CreateDirectory(data);
        using var app = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(data, "app.db"),
                Pooling = false,
            }.ToString());
        app.Open();
        using (var create = app.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE organizations (
                    organization_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    status TEXT NOT NULL
                );
                """;
            create.ExecuteNonQuery();
        }

        foreach (var organizationId in organizationIds)
        {
            using var insert = app.CreateCommand();
            insert.CommandText =
                "INSERT INTO organizations (organization_id, name, status) "
                + "VALUES ($id, $name, 'active');";
            insert.Parameters.AddWithValue("$id", organizationId);
            insert.Parameters.AddWithValue("$name", "Organization " + organizationId);
            insert.ExecuteNonQuery();
        }
    }

    private static string WritePassphraseFile(string root)
    {
        var path = Path.Combine(root, "passphrase.txt");
        File.WriteAllText(path, Passphrase + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-backup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
