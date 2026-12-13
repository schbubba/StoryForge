using System.Text.Json;

namespace StoryForge.App.Security;

/// <summary>
/// One append-only JSON line per authentication event. The file lives in the
/// private data folder and survives a restart. A caller must never pass a
/// password, token, cookie or key as a value here.
/// </summary>
internal sealed class AuthEventLog
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private const long MaxBytes = 1024 * 1024;
    private readonly string _path;
    private readonly long _maxBytes;
    private readonly object _gate = new();

    public AuthEventLog(string dataDirectory, long maxBytes = MaxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        _maxBytes = maxBytes;
        _path = System.IO.Path.Combine(dataDirectory, "auth.log");
        if (!File.Exists(_path))
        {
            File.WriteAllText(_path, string.Empty);
        }

        HostPermissions.RestrictFile(_path);
    }



    public void Write(
        string name,
        string result,
        string? actor = null,
        string? deviceId = null,
        string? remoteAddress = null,
        string? detail = null)
    {
        var entry = JsonSerializer.Serialize(
            new
            {
                timestamp = DateTimeOffset.UtcNow,
                level = "warning",
                @event = name,
                actor,
                deviceId,
                remoteAddress,
                result,
                detail,
            },
            Json);

        try
        {
            lock (_gate)
            {
                // Keep one previous file, so a noisy client cannot fill the disk.
                var file = new FileInfo(_path);
                if (file.Exists && file.Length > _maxBytes)
                {
                    File.Move(_path, _path + ".1", overwrite: true);
                }

                File.AppendAllText(_path, entry + Environment.NewLine);
                // An older file may have been created with a wider mode.
                HostPermissions.RestrictFile(_path);
            }
        }
        catch (IOException)
        {
            // An audit line is valuable, but a full or read-only disk must never
            // turn a completed login or setup into a failure.
        }
        catch (UnauthorizedAccessException)
        {
            // The same: the authentication result stands.
        }
    }
}
