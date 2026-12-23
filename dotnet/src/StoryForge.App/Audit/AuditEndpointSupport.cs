using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Audit;

/// <summary>Write-side audit trail injected into host components and endpoints.</summary>
internal sealed class AuditTrail
{
    private readonly object _outboxGate = new();
    private readonly string? _outboxPath;
    private volatile AuditService? _service;

    public AuditTrail(AuditService? service, string? dataDirectory = null)
    {
        _service = service;
        if (!string.IsNullOrWhiteSpace(dataDirectory))
        {
            _outboxPath = Path.Combine(dataDirectory, "audit-outbox.ndjson");
        }
    }

    public void Attach(AuditService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        TryDrainOutbox();
    }

    public bool Enabled => _service is not null;

    public AuditService Service =>
        _service ?? throw new AuditUnavailableException("Audit is not configured.");

    public void RequireAvailable()
    {
        var service = _service
            ?? throw new AuditUnavailableException("Audit is not configured.");
        service.EnsureAvailable();
    }

    public void Record(AuditEventSubmission submission)
    {
        var service = _service
            ?? throw new AuditUnavailableException("Audit is not configured.");
        var eventWithId = string.IsNullOrWhiteSpace(submission.EventId)
            ? submission with { EventId = "aud_" + Guid.NewGuid().ToString("N") }
            : submission;
        try
        {
            service.Record(eventWithId, out _);
            if (_outboxPath is not null && File.Exists(_outboxPath))
            {
                TryDrainOutbox();
            }
        }
        catch (AuditUnavailableException)
        {
            var normalized = AuditStore.NormalizeForSpool(
                eventWithId,
                AuditService.HostProducer);
            if (!TrySpool(normalized))
            {
                throw;
            }
        }
    }

    private bool TrySpool(AuditEventSubmission submission)
    {
        if (_outboxPath is null)
        {
            return false;
        }

        try
        {
            lock (_outboxGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_outboxPath)!);
                var line = JsonSerializer.Serialize(submission, AuditContract.Json)
                    + Environment.NewLine;
                using var stream = new FileStream(
                    _outboxPath,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.Read);
                using var writer = new StreamWriter(stream);
                writer.Write(line);
                writer.Flush();
                stream.Flush(flushToDisk: true);
                HostPermissions.RestrictFile(_outboxPath);
            }

            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private void TryDrainOutbox()
    {
        var service = _service;
        if (_outboxPath is null || service is null)
        {
            return;
        }

        try
        {
            lock (_outboxGate)
            {
                if (!File.Exists(_outboxPath))
                {
                    return;
                }

                var lines = File.ReadAllLines(_outboxPath);
                var remaining = new List<string>();
                for (var index = 0; index < lines.Length; index++)
                {
                    var line = lines[index];
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    try
                    {
                        var item = JsonSerializer.Deserialize<AuditEventSubmission>(
                            line,
                            AuditContract.Json);
                        if (item is null)
                        {
                            throw new JsonException("The outbox line is empty.");
                        }

                        service.Record(
                            AuditStore.NormalizeForSpool(
                                item,
                                AuditService.HostProducer),
                            out _);
                    }
                    catch (AuditUnavailableException)
                    {
                        remaining.AddRange(lines[index..]);
                        break;
                    }
                    catch (Exception exception) when (
                        exception is JsonException
                            or AuditRequestException
                            or InvalidOperationException
                            or NotSupportedException)
                    {
                        try
                        {
                            var invalid = _outboxPath + ".invalid";
                            File.AppendAllText(
                                invalid,
                                line + Environment.NewLine);
                            HostPermissions.RestrictFile(invalid);
                        }
                        catch (Exception writeException) when (
                            writeException is IOException or UnauthorizedAccessException)
                        {
                            remaining.Add(line);
                        }
                    }
                }

                if (remaining.Count == 0)
                {
                    File.Delete(_outboxPath);
                    return;
                }

                var temporary = _outboxPath + ".tmp";
                File.WriteAllLines(temporary, remaining);
                HostPermissions.RestrictFile(temporary);
                File.Move(temporary, _outboxPath, overwrite: true);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // Keep the outbox for the next attempt.
        }
    }

    public void RecordBestEffort(AuditEventSubmission submission)
    {
        if (_service is null)
        {
            return;
        }

        try
        {
            _service.Record(submission, out _);
        }
        catch (Exception)
        {
            // The primary operation stands; the host logs the audit gap.
        }
    }
}

internal static class AuditEndpointSupport
{
    public static IResult? EnsureAvailable(AuditTrail? audit)
    {
        if (audit is null)
        {
            return Unavailable();
        }

        try
        {
            audit.RequireAvailable();
            return null;
        }
        catch (AuditUnavailableException)
        {
            return Unavailable();
        }
    }

    public static IResult Unavailable() =>
        Results.Json(
            new WorkflowErrorResponseDto(
                "The audit store is not available; the security-sensitive operation was refused.",
                []),
            statusCode: StatusCodes.Status503ServiceUnavailable);

    public static void Record(
        HttpContext context,
        AuditTrail? audit,
        string eventType,
        string category,
        string action,
        string outcome,
        string severity,
        string? targetType = null,
        string? targetId = null,
        object? metadata = null,
        string? reason = null,
        IReadOnlyList<AuditActorRef>? delegation = null,
        bool bestEffort = false,
        Action? rollback = null,
        string? actorType = null)
    {
        if (audit is null)
        {
            rollback?.Invoke();
            return;
        }

        var identity = context.Items["storivara.identity"] as AuthIdentity;
        var actor = Actor(identity, actorType);
        var source = Source(context, identity);
        var element = metadata is JsonElement json
            ? json
            : metadata is null
                ? (JsonElement?)null
                : JsonSerializer.SerializeToElement(metadata, AuditContract.Json);
        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            eventType,
            category,
            DateTimeOffset.UtcNow,
            outcome,
            severity,
            actor,
            delegation,
            targetType is null ? null : new AuditTargetRef(targetType, targetId),
            action,
            reason,
            element,
            source);
        if (bestEffort)
        {
            audit.RecordBestEffort(submission);
        }
        else
        {
            try
            {
                audit.Record(submission);
            }
            catch
            {
                rollback?.Invoke();
                throw;
            }
        }
    }

    public static (AuditActorRef Actor, AuditSourceRef Source) ActorAndSource(
        HttpContext context)
    {
        var identity = context.Items["storivara.identity"] as AuthIdentity;
        return (Actor(identity), Source(context, identity));
    }

    public static void RecordServiceLifecycle(
        AuditTrail? audit,
        bool started,
        string? mode = null)
    {
        if (audit is null)
        {
            return;
        }

        var metadata = JsonSerializer.SerializeToElement(
            new { mode = string.IsNullOrWhiteSpace(mode) ? "unknown" : mode },
            AuditContract.Json);
        audit.RecordBestEffort(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            started ? "service.started" : "service.stopped",
            "system",
            DateTimeOffset.UtcNow,
            "success",
            "info",
            new AuditActorRef("system", AuditService.HostProducer, "host"),
            null,
            new AuditTargetRef("service", AuditService.HostProducer),
            started ? "start" : "stop",
            null,
            metadata,
            new AuditSourceRef(AuditService.HostProducer)));
    }

    private static AuditActorRef Actor(AuthIdentity? identity, string? actorType = null)
    {
        if (identity is null)
        {
            return new AuditActorRef("anonymous", null, "anonymous");
        }

        if (actorType is null && !string.IsNullOrWhiteSpace(identity.AgentId))
        {
            return new AuditActorRef(
                "agent",
                Bound(identity.AgentId, 128),
                Bound(identity.Actor, 128) ?? "agent");
        }

        var type = actorType ?? identity.Kind switch
        {
            "owner" or "device" or "local" or "mcp-delegation" => "human",
            "token" => "service",
            _ => "service",
        };
        var name = identity.Actor.Trim();
        return new AuditActorRef(
            type,
            null,
            name.Length <= 128 ? name : name[..128]);
    }

    private static AuditSourceRef Source(HttpContext context, AuthIdentity? identity)
    {
        var requestId = context.Request.Headers["X-Request-Id"].ToString();
        if (string.IsNullOrWhiteSpace(requestId))
        {
            requestId = context.TraceIdentifier;
        }

        var correlation = context.Request.Headers["X-Correlation-Id"].ToString();
        return new AuditSourceRef(
            AuditService.HostProducer,
            null,
            null,
            identity?.Kind == "device" ? Bound(identity.Actor, 128) : null,
            Bound(requestId, 128),
            Bound(correlation, 128),
            Bound(context.Connection.RemoteIpAddress?.ToString(), 128));
    }

    private static string? Bound(string? value, int maxLength) =>
        AuditQueryParser.Bound(value, maxLength);
}

internal static class AuditQueryParser
{
    public static bool TryBuild(
        string? eventType,
        string? category,
        string? actorId,
        string? actorName,
        string? targetType,
        string? targetId,
        string? outcome,
        string? from,
        string? to,
        long? after,
        int limit,
        int maxLimit,
        out AuditQuery? query,
        out string? error)
    {
        query = null;
        error = null;
        if (limit < 1 || limit > maxLimit)
        {
            error = $"limit must be between 1 and {maxLimit}.";
            return false;
        }

        if (!TryParseTime(from, out var fromValue) || !TryParseTime(to, out var toValue))
        {
            error = "from and to must be UTC ISO 8601 timestamps.";
            return false;
        }

        if (after is < 0)
        {
            error = "after must be a non-negative sequence number.";
            return false;
        }

        query = new AuditQuery(
            Clean(eventType),
            Clean(category),
            Clean(actorId),
            Clean(actorName),
            Clean(targetType),
            Clean(targetId),
            Clean(outcome),
            fromValue,
            toValue,
            after,
            limit);
        return true;
    }

    public static object Filters(AuditQuery query) => new
    {
        eventType = query.EventType,
        category = query.Category,
        actorId = query.ActorId,
        actorName = query.ActorName,
        targetType = query.TargetType,
        targetId = query.TargetId,
        outcome = query.Outcome,
        from = query.From,
        to = query.To,
        afterSequence = query.AfterSequence,
        limit = query.Limit,
    };

    public static string? Bound(string? value, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return text.Length <= maxLength ? text : text[..maxLength];
    }

    private static bool TryParseTime(string? text, out DateTimeOffset? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (DateTimeOffset.TryParse(text, out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
