using System.Text.Json;
using StoryForge.App.Web.Settings;

namespace StoryForge.App;

internal enum BackupAction
{
    Create,
    List,
    Status,
    Restore,
}

internal sealed record BackupCommandOptions(
    BackupAction Action,
    string DataDirectory,
    string? OutputDirectory,
    string? ArchivePath,
    string? PassphraseFile,
    bool Json)
{
    public static BackupCommandOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            throw new ArgumentException(
                "Use 'backup create', 'backup list', 'backup status' or "
                + "'backup restore <archive>'.");
        }

        var action = args[0] switch
        {
            "create" => BackupAction.Create,
            "list" => BackupAction.List,
            "status" => BackupAction.Status,
            "restore" => BackupAction.Restore,
            _ => throw new ArgumentException($"Unknown backup action '{args[0]}'."),
        };
        var data = "data";
        string? output = null;
        string? archive = null;
        string? passphraseFile = null;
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
                case "--output":
                    output = RequireValue(argument, value);
                    index++;
                    break;
                case "--passphrase-file":
                    passphraseFile = RequireValue(argument, value);
                    index++;
                    break;
                case "--json":
                    json = true;
                    break;
                default:
                    if (action == BackupAction.Restore
                        && archive is null
                        && !argument.StartsWith("--", StringComparison.Ordinal))
                    {
                        archive = argument;
                        break;
                    }

                    throw new ArgumentException($"Unknown backup option '{argument}'.");
            }
        }

        if (action == BackupAction.Restore && archive is null)
        {
            throw new ArgumentException("backup restore requires an archive file.");
        }

        return new BackupCommandOptions(
            action,
            data,
            output,
            archive,
            passphraseFile,
            json);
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

internal static class BackupCommand
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static async Task<int> ExecuteAsync(
        BackupCommandOptions options,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();

        var policy = BackupPolicy.FromEnvironment();
        if (!string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            policy = policy with { Destination = options.OutputDirectory };
        }

        switch (options.Action)
        {
            case BackupAction.Create:
                {
                    if (!string.IsNullOrWhiteSpace(options.PassphraseFile))
                    {
                        policy = policy with { PassphraseFile = options.PassphraseFile };
                    }

                    var service = new FullInstanceBackupService(options.DataDirectory, policy);
                    var entry = await service.CreateAsync(cancellationToken).ConfigureAwait(false);
                    await WriteAsync(
                            output,
                            entry,
                            options.Json,
                            () => $"backup create: {entry.BackupId} "
                                + $"({entry.SizeBytes} bytes, encrypted)")
                        .ConfigureAwait(false);
                    return 0;
                }
            case BackupAction.List:
                {
                    var service = new FullInstanceBackupService(options.DataDirectory, policy);
                    var list = service.List();
                    await WriteAsync(
                            output,
                            new FullBackupListDto(list),
                            options.Json,
                            () =>
                            {
                                if (list.Count == 0)
                                {
                                    return "backup list: no full-instance backups";
                                }

                                return string.Join(
                                    Environment.NewLine,
                                    list.Select(item =>
                                        $"{item.BackupId} {item.SizeBytes} bytes encrypted"));
                            })
                        .ConfigureAwait(false);
                    return 0;
                }
            case BackupAction.Status:
                {
                    var service = new FullInstanceBackupService(options.DataDirectory, policy);
                    var status = service.GetStatus();
                    await WriteAsync(output, status, options.Json, () =>
                        $"backup status: schedule={(status.ScheduleEnabled ? "enabled" : "disabled")} "
                        + $"intervalHours={status.IntervalHours.ToString(System.Globalization.CultureInfo.InvariantCulture)} "
                        + $"retention={status.RetentionCount} "
                        + $"lastSuccess={status.LastSuccessAt?.ToString("O") ?? "never"} "
                        + $"lastFailure={status.LastFailureAt?.ToString("O") ?? "never"}"
                        + (status.LastError is null ? string.Empty : $" lastError={status.LastError}"))
                        .ConfigureAwait(false);
                    return 0;
                }
            case BackupAction.Restore:
                {
                    var result = FullInstanceBackupService.Restore(
                        options.ArchivePath!,
                        options.DataDirectory,
                        options.PassphraseFile,
                        policy,
                        cancellationToken);
                    await WriteAsync(
                            output,
                            result,
                            options.Json,
                            () => $"backup restore: {result.FilesRestored} files restored; "
                                + $"audit chain {(result.AuditChainValid ? "valid" : "invalid")} "
                                + $"({result.AuditEventsChecked} events)")
                        .ConfigureAwait(false);
                    return 0;
                }
            default:
                throw new ArgumentException("Unsupported backup action.");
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
