using System.Net;
using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Web.Uploads;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Reads and changes safe host settings in <c>data/host-settings.json</c>.
/// A changed bind or security mode needs a restart, so the response says so.
/// </summary>
internal sealed class HostSettingsService
{
    public const int MaxJsonBodyBytes = 1024 * 1024;
    public const int MaxUploadBytes = UploadService.DefaultMaxUploadBytes;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly IReadOnlyDictionary<string, bool> Features =
        new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["projects"] = true,
            ["runs"] = true,
            ["artifacts"] = true,
            ["settings"] = true,
        };

    private readonly string _path;
    private readonly SecurityService _security;
    private readonly object _gate = new();
    private HostSettingsFile _active;
    private HostSettingsFile _current;

    public HostSettingsService(
        string dataDirectory,
        SecurityMode mode,
        string host,
        int port,
        SecurityService security,
        int maxJsonBodyBytes = MaxJsonBodyBytes,
        int maxUploadBytes = MaxUploadBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(security);

        _path = Path.Combine(dataDirectory, "host-settings.json");
        _security = security;
        _active = new(
            HostSettingsFile.CurrentVersion,
            ModeName(mode),
            host,
            port,
            maxJsonBodyBytes,
            maxUploadBytes);
        _current = LoadSaved(
                dataDirectory,
                security.Store.HasOwner(),
                security.Certificate is not null
                    || File.Exists(DefaultCertificatePath(dataDirectory)))
            ?? _active;
    }

    /// <summary>
    /// Reads stored settings that are safe to apply on this start. Malformed
    /// values and Network mode without an owner or certificate are ignored.
    /// </summary>
    internal static HostSettingsFile? LoadSaved(
        string dataDirectory,
        bool hasOwner,
        bool hasCertificate)
    {
        var path = Path.Combine(dataDirectory, "host-settings.json");
        var loaded = Load(path);
        return loaded is not null && IsValid(loaded, hasOwner, hasCertificate)
            ? loaded
            : null;
    }

    internal static string DefaultCertificatePath(string dataDirectory) =>
        Path.Combine(dataDirectory, "certs", "host.pfx");

    /// <summary>The current safe settings.</summary>
    public HostSettingsDto Get() => ToDto(_current);

    internal HostSettingsFile Snapshot()
    {
        lock (_gate)
        {
            return _current;
        }
    }

    internal void Restore(HostSettingsFile snapshot)
    {
        lock (_gate)
        {
            Write(snapshot);
            _current = snapshot;
        }
    }

    /// <summary>Reports the actual bound port after an ephemeral bind.</summary>
    public void SetBoundPort(int port)
    {
        if (port <= 0)
        {
            return;
        }

        _active = _active with { Port = port };
        if (_current.Port == 0)
        {
            _current = _current with { Port = port };
        }
    }

    /// <summary>Applies one safe change and stores it for the next start.</summary>
    public HostSettingsDto Update(HostSettingsUpdateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);

        lock (_gate)
        {
            if (request.Additional is { Count: > 0 } extra)
            {
                throw new ArgumentException(
                    $"Unknown host setting '{extra.Keys.First()}'. Allowed settings: "
                    + "securityMode, host, port.");
            }

            var mode = string.IsNullOrWhiteSpace(request.SecurityMode)
                ? _current.SecurityMode
                : ParseMode(request.SecurityMode);
            var host = string.IsNullOrWhiteSpace(request.Host)
                ? _current.Host
                : request.Host.Trim();
            var port = request.Port ?? _current.Port;

            ValidateHost(host, mode);
            if (port is < 0 or > 65535)
            {
                throw new ArgumentException("The port must be between 0 and 65535.");
            }

            if (mode == NetworkMode
                && (!_security.Store.HasOwner()
                    || (_security.Certificate is null
                        && !File.Exists(
                            DefaultCertificatePath(Path.GetDirectoryName(_path)!)))))
            {
                throw new InvalidOperationException(
                    "Network mode needs an owner account and a certificate.");
            }

            var changed = _current with
            {
                SecurityMode = mode,
                Host = host,
                Port = port,
            };
            if (changed == _current)
            {
                return Get();
            }

            Write(changed);
            _current = changed;
            return Get();
        }
    }

    private HostSettingsDto ToDto(HostSettingsFile value) => new(
        value.SecurityMode,
        value.Host,
        value.Port,
        value.MaxJsonBodyBytes,
        value.MaxUploadBytes,
        value != _active,
        Features);

    private void Write(HostSettingsFile value)
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);
        // A unique temporary name lets overlapping writes finish without a
        // shared file; cleanup removes it when the move fails.
        var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }

        HostPermissions.RestrictFile(_path);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsValid(
        HostSettingsFile value,
        bool hasOwner,
        bool hasCertificate)
    {
        if (value.Version != HostSettingsFile.CurrentVersion
            || value.MaxJsonBodyBytes is <= 0 or > 100 * 1024 * 1024
            || value.MaxUploadBytes is <= 0 or > 1024 * 1024 * 1024
            || value.Port is < 0 or > 65535
            || !IPAddress.TryParse(value.Host?.Trim('[', ']'), out var address))
        {
            return false;
        }

        if (!TryParseMode(value.SecurityMode, out var mode))
        {
            return false;
        }

        if (mode == LocalMode && !IPAddress.IsLoopback(address))
        {
            return false;
        }

        return mode != NetworkMode || (hasOwner && hasCertificate);
    }

    private static bool TryParseMode(string? value, out string mode)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "local" or "localowner":
                mode = LocalMode;
                return true;
            case "network":
                mode = NetworkMode;
                return true;
            default:
                mode = string.Empty;
                return false;
        }
    }

    private static HostSettingsFile? Load(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<HostSettingsFile>(
                File.ReadAllText(path),
                Json);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string ParseMode(string value) =>
        TryParseMode(value, out var mode)
            ? mode
            : throw new ArgumentException(
                "securityMode must be 'local' or 'network'.");

    private static void ValidateHost(string host, string mode)
    {
        if (!IPAddress.TryParse(host.Trim('[', ']'), out var address))
        {
            throw new ArgumentException("host must be an IP address.");
        }

        if (mode == LocalMode && !IPAddress.IsLoopback(address))
        {
            throw new ArgumentException(
                "Local mode must bind to a loopback address.");
        }
    }

    private static string ModeName(SecurityMode mode) =>
        mode == SecurityMode.Network ? NetworkMode : LocalMode;

    private const string LocalMode = "local";
    private const string NetworkMode = "network";

    internal sealed record HostSettingsFile(
        int Version,
        string SecurityMode,
        string Host,
        int Port,
        int MaxJsonBodyBytes,
        int MaxUploadBytes)
    {
        public const int CurrentVersion = 1;
    }
}
