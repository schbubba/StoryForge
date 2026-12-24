using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Settings;

internal sealed partial class FullInstanceBackupService
{
    /// <summary>
    /// Reads status for a diagnostics bundle without requiring the current
    /// process to hold the backup policy or passphrase.
    /// </summary>
    internal static FullBackupStatusDto? ReadStatusForDiagnostics(string dataDirectory)
    {
        try
        {
            var root = Path.GetFullPath(dataDirectory);
            var path = Path.Combine(root, StatusFileName);
            if (!File.Exists(path))
            {
                return null;
            }

            var stored = JsonSerializer.Deserialize<FullBackupStatusDto>(
                File.ReadAllText(path),
                Json);
            if (stored is null)
            {
                return null;
            }

            if (stored.LastError is { } error)
            {
                stored = stored with
                {
                    LastError = SecretRedaction
                        .Redact(error.Replace(root, "~", StringComparison.OrdinalIgnoreCase)),
                };
            }

            return stored;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private FullBackupStatusDto? LoadStoredStatus()
    {
        try
        {
            if (!File.Exists(_statusPath))
            {
                return null;
            }

            return JsonSerializer.Deserialize<FullBackupStatusDto>(
                File.ReadAllText(_statusPath),
                Json);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void SaveStatus(Func<FullBackupStatusDto, FullBackupStatusDto> update)
    {
        string? temporary = null;
        try
        {
            HostPermissions.RestrictDirectory(_dataDirectory);
            var current = LoadStoredStatus() ?? new FullBackupStatusDto(
                _policy.Enabled,
                _policy.IntervalHours,
                _policy.RetentionCount,
                null,
                null,
                null,
                null,
                null,
                null,
                null);
            var next = update(current) with
            {
                ScheduleEnabled = _policy.Enabled,
                IntervalHours = _policy.IntervalHours,
                RetentionCount = _policy.RetentionCount,
            };
            next = next with
            {
                NextScheduledAt = _policy.Enabled && next.LastAttemptAt is { } attempt
                    ? attempt.AddHours(_policy.IntervalHours)
                    : null,
            };
            temporary = _statusPath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, Json));
            HostPermissions.RestrictFile(temporary);
            File.Move(temporary, _statusPath, overwrite: true);
            temporary = null;
            HostPermissions.RestrictFile(_statusPath);
        }
        catch (IOException exception)
        {
            ReportStatusSaveFailure(exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            ReportStatusSaveFailure(exception);
        }
        finally
        {
            if (temporary is not null)
            {
                TryDeleteFile(temporary);
            }
        }
    }

    private void ReportStatusSaveFailure(Exception exception)
    {
        _logger?.LogWarning(
            "Full-instance backup status could not be saved ({Type}): {Message} "
            + "The in-memory attempt time still prevents a tight retry loop.",
            exception.GetType().Name,
            Sanitize(exception.Message));
    }

    private void RecordFailure(DateTimeOffset at, Exception exception)
    {
        RememberAttempt(at);
        var message = exception is InvalidDataException
            or InvalidOperationException
            or ArgumentException
            or FileNotFoundException
            or IOException
            ? exception.Message
            : exception.GetType().Name;
        var clean = Sanitize(message);
        if (clean.Length > 300)
        {
            clean = clean[..300];
        }

        SaveStatus(status => status with
        {
            LastAttemptAt = at,
            LastFailureAt = at,
            LastError = clean,
        });
    }

    private string Sanitize(string text)
    {
        var clean = text;
        foreach (var path in new[]
                 {
                     _dataDirectory,
                     _destinationDirectory,
                     Path.GetDirectoryName(_dataDirectory) ?? string.Empty,
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                     Environment.GetEnvironmentVariable("HOME") ?? string.Empty,
                     Environment.GetEnvironmentVariable("USERPROFILE") ?? string.Empty,
                 })
        {
            if (!string.IsNullOrWhiteSpace(path) && path.Length > 1)
            {
                clean = clean.Replace(path, "~", StringComparison.OrdinalIgnoreCase);
            }
        }

        clean = Regex.Replace(
            clean,
            @"(?:[A-Za-z]:\\|/)[^\s""']+",
            "~",
            RegexOptions.CultureInvariant);
        return SecretRedaction.Redact(clean);
    }
}
