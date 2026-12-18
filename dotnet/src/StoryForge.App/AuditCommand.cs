using System.Globalization;
using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;

namespace StoryForge.App;

internal enum AuditAction
{
    Verify,
    Backup,
    Restore,
    Purge,
}

internal sealed record AuditCommandOptions(
    AuditAction Action,
    string DataDirectory,
    string? BackupPath,
    bool Force,
    DateTimeOffset? Before,
    bool Json)
{
    public static AuditCommandOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            throw new ArgumentException(
                "Use 'audit verify', 'audit backup --to <file>', "
                + "'audit restore <file> [--force]' or 'audit purge --before <timestamp>'.");
        }

        var action = args[0] switch
        {
            "verify" => AuditAction.Verify,
            "backup" => AuditAction.Backup,
            "restore" => AuditAction.Restore,
            "purge" => AuditAction.Purge,
            _ => throw new ArgumentException($"Unknown audit action '{args[0]}'."),
        };
        var data = "data";
        string? backup = null;
        var force = false;
        DateTimeOffset? before = null;
        var json = false;
        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (argument)
            {
                case "--data":
                    data = RequireValue(argument, value);
                    index++;
                    break;
                case "--to":
                    backup = RequireValue(argument, value);
                    index++;
                    break;
                case "--force":
                    force = true;
                    break;
                case "--before":
                    var text = RequireValue(argument, value);
                    if (!DateTimeOffset.TryParse(
                            text,
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                            out var parsed))
                    {
                        throw new ArgumentException("--before must be an ISO 8601 timestamp.");
                    }

                    before = parsed;
                    index++;
                    break;
                case "--json":
                    json = true;
                    break;
                default:
                    if (action == AuditAction.Restore && backup is null && !argument.StartsWith("--"))
                    {
                        backup = argument;
                        break;
                    }

                    throw new ArgumentException($"Unknown audit option '{argument}'.");
            }
        }

        if (action == AuditAction.Backup && backup is null)
        {
            throw new ArgumentException("audit backup requires --to <file>.");
        }

        if (action == AuditAction.Restore && backup is null)
        {
            throw new ArgumentException("audit restore requires a backup file.");
        }

        if (action == AuditAction.Purge && before is null)
        {
            throw new ArgumentException("audit purge requires --before <timestamp>.");
        }

        return new AuditCommandOptions(action, data, backup, force, before, json);
    }

    private static string RequireValue(string argument, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{argument} requires a value.");
        }

        return value;
    }
}

internal static class AuditCommand
{
    private static readonly JsonSerializerOptions Json = AuditContract.Json;

    public static async Task<int> ExecuteAsync(
        AuditCommandOptions options,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();

        HostPermissions.RestrictDirectory(options.DataDirectory);
        var databasePath = Path.Combine(options.DataDirectory, "audit.db");
        switch (options.Action)
        {
            case AuditAction.Verify:
                {
                    if (!File.Exists(databasePath))
                    {
                        throw new FileNotFoundException(
                            "The audit database was not found.",
                            databasePath);
                    }

                    var report = AuditStore.VerifyFile(databasePath);
                    await WriteAsync(output, report, options.Json, () =>
                        report.Valid
                            ? $"audit verify: valid ({report.EventsChecked} events, "
                              + $"sequences {report.FirstSequence}..{report.LastSequence})"
                            : $"audit verify: INVALID ({report.Failure})");
                    return report.Valid ? 0 : 1;
                }
            case AuditAction.Backup:
                {
                    if (!File.Exists(databasePath))
                    {
                        throw new FileNotFoundException(
                            "The audit database was not found.",
                            databasePath);
                    }

                    var store = new AuditStore(databasePath);
                    var report = store.VerifyIntegrity();
                    if (!report.Valid)
                    {
                        throw new InvalidDataException(
                            $"The audit database failed integrity verification: {report.Failure}");
                    }

                    store.BackupTo(options.BackupPath!);
                    var copy = AuditStore.VerifyFile(options.BackupPath!);
                    if (!copy.Valid)
                    {
                        throw new InvalidDataException(
                            $"The audit backup failed integrity verification: {copy.Failure}");
                    }

                    await WriteAsync(output, copy, options.Json, () =>
                        $"audit backup: {options.BackupPath} "
                        + $"(valid, {copy.EventsChecked} events)");
                    return 0;
                }
            case AuditAction.Restore:
                {
                    var exists = File.Exists(databasePath);
                    AuditStore.RestoreFrom(options.BackupPath!, databasePath, options.Force);
                    var report = AuditStore.VerifyFile(databasePath);
                    await WriteAsync(output, report, options.Json, () =>
                        $"audit restore: {databasePath} restored and verified "
                        + $"({report.EventsChecked} events)"
                        + (exists && options.Force ? "; previous database replaced" : string.Empty));
                    return 0;
                }
            case AuditAction.Purge:
                {
                    if (!File.Exists(databasePath))
                    {
                        throw new FileNotFoundException(
                            "The audit database was not found.",
                            databasePath);
                    }

                    var store = new AuditStore(databasePath);
                    var result = store.PurgeBefore(
                        options.Before!.Value,
                        "local-cli",
                        AuditService.HostProducer);
                    await WriteAsync(output, result, options.Json, () =>
                        $"audit purge: deleted {result.DeletedCount} events; "
                        + $"anchor is sequence {result.AnchorSequence}");
                    return 0;
                }
            default:
                throw new ArgumentException("Unsupported audit action.");
        }
    }

    private static async Task WriteAsync<T>(
        TextWriter output,
        T value,
        bool json,
        Func<string> text)
    {
        await output
            .WriteLineAsync(json ? JsonSerializer.Serialize(value, Json) : text())
            .ConfigureAwait(false);
    }
}
