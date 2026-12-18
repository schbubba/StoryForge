using System.Text.Json;
using StoryForge.App.Audit;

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
    private static readonly HashSet<string> MandatoryAuditEvents =
        new(StringComparer.Ordinal)
        {
            "setup",
            "login",
            "password_change",
            "token_create",
            "token_revoke",
            "pairing_code",
            "pairing",
            "device_revoke",
        };

    private readonly string _path;
    private readonly long _maxBytes;
    private readonly AuditTrail? _audit;
    private readonly object _gate = new();

    public AuthEventLog(string dataDirectory, long maxBytes = MaxBytes, AuditTrail? audit = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        _maxBytes = maxBytes;
        _audit = audit;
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
            // The authentication log is a best-effort file; audit events are the
            // durable security record and have their own failure policy.
        }
        catch (UnauthorizedAccessException)
        {
            // The same: the authentication result stands.
        }

        var auditEvent = ToAuditEvent(name, result, actor, deviceId, remoteAddress, detail);
        if (MandatoryAuditEvents.Contains(name))
        {
            _audit?.Record(auditEvent);
        }
        else
        {
            _audit?.RecordBestEffort(auditEvent);
        }
    }

    private static AuditEventSubmission ToAuditEvent(
        string name,
        string result,
        string? actor,
        string? deviceId,
        string? remoteAddress,
        string? detail)
    {
        var (eventType, category, action) = name switch
        {
            "setup" => ("auth.setup", "authentication", "setup"),
            "login" => ("auth.login", "authentication", "login"),
            "logout" => ("auth.logout", "authentication", "logout"),
            "password_change" => ("auth.password.changed", "authentication", "change_password"),
            "owner_reset" => ("auth.owner.reset", "administration", "reset"),
            "token_create" => ("auth.token.created", "credentials", "create"),
            "token_revoke" => ("auth.token.revoked", "credentials", "revoke"),
            "pairing_code" => ("auth.pairing_code.created", "credentials", "create"),
            "pairing" => ("auth.pairing.confirmed", "credentials", "confirm"),
            "device_revoke" => ("auth.device.revoked", "credentials", "revoke"),
            _ => ("auth.event", "authentication", "event"),
        };
        var success = string.Equals(result, "success", StringComparison.Ordinal);
        var whose = Bound(actor, 128) ?? "anonymous";
        var safeDevice = Bound(deviceId, 128);
        var safeRemote = Bound(remoteAddress, 128);
        var safeDetail = Bound(detail, 200);
        var safeMetadata = Bound(detail, 1024);
        var targetType = name switch
        {
            "token_create" or "token_revoke" => "api_token",
            "pairing_code" or "pairing" => "pairing_code",
            "device_revoke" => "device",
            _ => null,
        };
        var targetId = name switch
        {
            "token_revoke" or "device_revoke" => safeDetail,
            _ => null,
        };
        var metadata = safeMetadata is null
            ? (object?)null
            : name is "token_create"
                ? new { name = safeMetadata }
                : new { detail = safeMetadata };
        return new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            eventType,
            category,
            DateTimeOffset.UtcNow,
            success ? "success" : "failure",
            success ? "info" : "warning",
            string.IsNullOrWhiteSpace(actor)
                ? new AuditActorRef("anonymous", null, "anonymous")
                : new AuditActorRef("human", null, whose),
            null,
            targetType is null ? null : new AuditTargetRef(targetType, targetId),
            action,
            null,
            metadata is null
                ? null
                : JsonSerializer.SerializeToElement(metadata, AuditContract.Json),
            new AuditSourceRef(
                AuditService.HostProducer,
                null,
                safeDevice,
                null,
                null,
                null,
                safeRemote));
    }

    private static string? Bound(string? value, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return text.Length <= maxLength ? text : text[..maxLength];
    }
}
