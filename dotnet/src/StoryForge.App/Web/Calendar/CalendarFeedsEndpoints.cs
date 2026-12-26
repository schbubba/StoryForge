using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Calendar;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

internal sealed record CalendarFeedDto(
    string FeedId,
    string CalendarId,
    string OrganizationId,
    string Scope,
    string PublisherUserId,
    IReadOnlyList<string> Fields,
    string Status,
    int TokenVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RotatedAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset UpdatedAt,
    int Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? FeedUrl = null);

internal sealed record CalendarFeedListDto(IReadOnlyList<CalendarFeedDto> Feeds);

internal sealed record CalendarFeedRevokedDto(
    string FeedId,
    string Status,
    DateTimeOffset? RevokedAt,
    IReadOnlyList<string> Fields,
    int Version);

/// <summary>
/// Feed management routes and the anonymous capability-URL feed route.
/// Management routes never return a token after creation or rotation; the
/// public route returns the same generic 404 for unknown, revoked, malformed
/// and permission-lost tokens.
/// </summary>
internal static class CalendarFeedsEndpoints
{
    public static void Map(
        WebApplication app,
        CalendarStore store,
        RbacService rbac,
        AuditTrail? auditTrail,
        CalendarFeedService? feedService = null,
        CalendarFeedRateLimiter? rateLimiter = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        var policy = new CalendarAccessPolicy(rbac, store);
        var audit = new CalendarAuditRecorder(auditTrail);
        var idempotency = new IdempotencyStore();
        var feeds = feedService ?? new CalendarFeedService(store, rbac);
        var limiter = rateLimiter ?? new CalendarFeedRateLimiter();

        app.MapGet("/api/calendar/feeds", (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var calendarId = context.Request.Query["calendarId"].FirstOrDefault();
                var list = store.ListFeeds(
                        scope.OrganizationId,
                        string.IsNullOrWhiteSpace(calendarId) ? null : calendarId,
                        limit: 500)
                    .Where(feed => policy.AuthorizeCalendar(
                        scope.Principal,
                        feed.CalendarId,
                        CalendarAccessLevel.Manage,
                        allowArchived: true).IsAllowed)
                    .Select(FeedDto)
                    .ToArray();
                return Results.Json(
                    new CalendarFeedListDto(list),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapPost("/api/calendar/feeds/preview", async Task<IResult> (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseFeedPreview(json);
                var decision = policy.AuthorizeCalendar(
                    scope.Principal,
                    input.CalendarId,
                    CalendarAccessLevel.Manage);
                if (!decision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, decision);
                }

                var calendar = store.GetCalendar(scope.OrganizationId, input.CalendarId);
                if (calendar is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var preview = feeds.Preview(calendar, input.Fields, DateTimeOffset.UtcNow);
                return Results.Json(preview, CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapPost("/api/calendar/feeds", async Task<IResult> (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseFeedCreate(json);
                var decision = policy.AuthorizeCalendar(
                    scope.Principal,
                    input.CalendarId,
                    CalendarAccessLevel.Manage);
                if (!decision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, decision);
                }

                var calendar = store.GetCalendar(scope.OrganizationId, input.CalendarId);
                if (calendar is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var token = CalendarFeedTokens.Generate();
                var record = new CalendarFeedRecord(
                    CalendarIds.NewFeed(),
                    scope.OrganizationId,
                    calendar.CalendarId,
                    calendar.Scope,
                    scope.Principal.Id,
                    CalendarFeedFields.Serialize(input.Fields),
                    token.Selector,
                    token.Hash,
                    TokenVersion: 1,
                    CalendarFeedStatus.Active,
                    now,
                    RotatedAt: null,
                    RevokedAt: null,
                    now,
                    Version: 1);
                var created = store.CreateFeed(record);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.FeedCreated,
                        scope.OrganizationId,
                        "create",
                        "calendar_feed",
                        created.FeedId,
                        new Dictionary<string, object?>
                        {
                            ["feedId"] = created.FeedId,
                            ["calendarId"] = created.CalendarId,
                            ["scope"] = CalendarDtoMapper.ScopeToken(created.Scope),
                            ["publisherUserId"] = created.PublisherUserId,
                            ["fieldSelectionCount"] = CalendarFeedFields.ParseStored(
                                created.FieldSelectionJson).Count,
                        }));
                var response = FeedDto(created) with
                {
                    FeedUrl = FeedPath(token.Selector, token.Secret),
                };
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status201Created,
                    response,
                    etag: FeedEtag(created.FeedId, created.Version));
            });
        });

        app.MapPatch("/api/calendar/feeds/{feedId}",
            async Task<IResult> (string feedId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseFeedUpdate(json);
                var current = store.GetFeed(scope.OrganizationId, feedId);
                if (current is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var access = policy.AuthorizeCalendar(
                    scope.Principal,
                    current.CalendarId,
                    CalendarAccessLevel.Manage,
                    allowArchived: true);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access);
                }

                var currentEtag = FeedEtag(current.FeedId, current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (current.Status != CalendarFeedStatus.Active)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.feed.revoked",
                        "The feed is revoked.");
                }

                var currentFields = CalendarFeedFields.ParseStored(current.FieldSelectionJson);
                if (input.Fields.SequenceEqual(currentFields, StringComparer.Ordinal))
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        FeedDto(current),
                        etag: currentEtag);
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var rotates = CalendarFeedFields.Expands(currentFields, input.Fields);
                var token = rotates ? CalendarFeedTokens.Generate() : default;
                var updated = store.UpdateFeedSelection(
                    scope.OrganizationId,
                    current.FeedId,
                    CalendarFeedFields.Serialize(input.Fields),
                    rotates,
                    rotates ? token.Selector : null,
                    rotates ? token.Hash : null,
                    current.Version,
                    now);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.FeedChanged,
                        scope.OrganizationId,
                        "update",
                        "calendar_feed",
                        updated.FeedId,
                        new Dictionary<string, object?>
                        {
                            ["feedId"] = updated.FeedId,
                            ["changedFields"] = new[] { "fields" },
                            ["version"] = updated.Version,
                            ["rotated"] = rotates,
                        }),
                    rollback: () => store.RestoreFeedForRollback(current));
                if (rotates)
                {
                    audit.RecordMandatory(
                        context,
                        new CalendarAuditEvent(
                            CalendarAuditEvents.FeedRotated,
                            scope.OrganizationId,
                            "rotate",
                            "calendar_feed",
                            updated.FeedId,
                            new Dictionary<string, object?>
                            {
                                ["feedId"] = updated.FeedId,
                                ["calendarId"] = updated.CalendarId,
                                ["tokenVersion"] = updated.TokenVersion,
                            }));
                }

                var response = FeedDto(updated) with
                {
                    FeedUrl = rotates ? FeedPath(token.Selector, token.Secret) : null,
                };
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    response,
                    etag: FeedEtag(updated.FeedId, updated.Version));
            });
        });

        app.MapPost("/api/calendar/feeds/{feedId}/rotate",
            async Task<IResult> (string feedId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var current = store.GetFeed(scope.OrganizationId, feedId);
                if (current is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var access = policy.AuthorizeCalendar(
                    scope.Principal,
                    current.CalendarId,
                    CalendarAccessLevel.Manage,
                    allowArchived: true);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access);
                }

                var currentEtag = FeedEtag(current.FeedId, current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (current.Status != CalendarFeedStatus.Active)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.feed.revoked",
                        "The feed is revoked.");
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var token = CalendarFeedTokens.Generate();
                var updated = store.RotateFeed(
                    scope.OrganizationId,
                    current.FeedId,
                    token.Selector,
                    token.Hash,
                    current.Version,
                    now);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.FeedRotated,
                        scope.OrganizationId,
                        "rotate",
                        "calendar_feed",
                        updated.FeedId,
                        new Dictionary<string, object?>
                        {
                            ["feedId"] = updated.FeedId,
                            ["calendarId"] = updated.CalendarId,
                            ["tokenVersion"] = updated.TokenVersion,
                        }),
                    rollback: () => store.RestoreFeedForRollback(current));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    FeedDto(updated) with
                    {
                        FeedUrl = FeedPath(token.Selector, token.Secret),
                    },
                    etag: FeedEtag(updated.FeedId, updated.Version));
            });
        });

        app.MapDelete("/api/calendar/feeds/{feedId}",
            async Task<IResult> (string feedId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var current = store.GetFeed(scope.OrganizationId, feedId);
                if (current is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var access = policy.AuthorizeCalendar(
                    scope.Principal,
                    current.CalendarId,
                    CalendarAccessLevel.Manage,
                    allowArchived: true);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access);
                }

                var currentEtag = FeedEtag(current.FeedId, current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (current.Status == CalendarFeedStatus.Revoked)
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        RevokedDto(current),
                        etag: currentEtag);
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var revoked = store.RevokeFeed(
                    scope.OrganizationId,
                    current.FeedId,
                    current.Version,
                    DateTimeOffset.UtcNow);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.FeedRevoked,
                        scope.OrganizationId,
                        "revoke",
                        "calendar_feed",
                        revoked.FeedId,
                        new Dictionary<string, object?>
                        {
                            ["feedId"] = revoked.FeedId,
                            ["reasonCode"] = "user_requested",
                        }),
                    rollback: () => store.RestoreFeedForRollback(current));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    RevokedDto(revoked),
                    etag: FeedEtag(revoked.FeedId, revoked.Version));
            });
        });

        app.MapGet("/calendar/feeds/{token}.ics", (string token, HttpContext context) =>
        {
            // Outside loopback development, capability URLs require HTTPS.
            if (!context.Request.IsHttps && !IsLoopbackHost(context.Request.Host.Host))
            {
                return CalendarProblems.NotFound(context, "calendar.feed.not-found");
            }

            var now = DateTimeOffset.UtcNow;
            var addressKey = "addr:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            if (!limiter.TryConsume(addressKey, now, out var addressRetry))
            {
                return RateLimited(context, addressRetry);
            }

            var resolution = feeds.ResolveToken(token);
            if (resolution.Outcome == CalendarFeedAccessOutcome.PermissionLost
                && resolution.Feed is not null)
            {
                RevokePermissionLostFeed(
                    store,
                    audit,
                    resolution,
                    token,
                    now);
                return CalendarProblems.NotFound(context, "calendar.feed.not-found");
            }

            if (resolution.Outcome != CalendarFeedAccessOutcome.Allowed
                || resolution.Feed is null
                || resolution.Calendar is null)
            {
                return CalendarProblems.NotFound(context, "calendar.feed.not-found");
            }

            if (CalendarFeedTokens.TryParse(token, out var selector, out _)
                && !limiter.TryConsume("token:" + selector, now, out var tokenRetry))
            {
                return RateLimited(context, tokenRetry);
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var fieldSelection = CalendarFeedFields.ParseStored(
                    resolution.Feed.FieldSelectionJson);
                var publication = feeds.Render(
                    resolution.Feed,
                    resolution.Calendar,
                    fieldSelection,
                    now);
                SetFeedHeaders(context, resolution.Feed, publication);
                var ifNoneMatch = context.Request.Headers.IfNoneMatch.ToString();
                if (!string.IsNullOrWhiteSpace(ifNoneMatch))
                {
                    if (MatchesIfNoneMatch(ifNoneMatch, publication.ETag))
                    {
                        return Results.StatusCode(StatusCodes.Status304NotModified);
                    }
                }
                else if (IsNotModifiedSince(context, publication.LastModified))
                {
                    return Results.StatusCode(StatusCodes.Status304NotModified);
                }

                return Results.Bytes(
                    publication.Content,
                    "text/calendar; charset=utf-8");
            });
        });
    }

    private static CalendarFeedDto FeedDto(CalendarFeedRecord feed) =>
        new(
            feed.FeedId,
            feed.CalendarId,
            feed.OrganizationId,
            CalendarDtoMapper.ScopeToken(feed.Scope),
            feed.PublisherUserId,
            CalendarFeedFields.ParseStored(feed.FieldSelectionJson),
            feed.Status == CalendarFeedStatus.Active ? "active" : "revoked",
            feed.TokenVersion,
            feed.CreatedAt,
            feed.RotatedAt,
            feed.RevokedAt,
            feed.UpdatedAt,
            feed.Version);

    private static CalendarFeedRevokedDto RevokedDto(CalendarFeedRecord feed) =>
        new(
            feed.FeedId,
            "revoked",
            feed.RevokedAt,
            CalendarFeedFields.ParseStored(feed.FieldSelectionJson),
            feed.Version);

    private static string FeedEtag(string feedId, int version) =>
        $"\"{feedId}-v{version}\"";

    private static string FeedPath(string selector, string secret) =>
        $"/calendar/feeds/{selector}.{secret}.ics";

    private static IResult RateLimited(HttpContext context, int retryAfterSeconds)
    {
        context.Response.Headers.RetryAfter = retryAfterSeconds.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        return CalendarProblems.Create(
            context,
            StatusCodes.Status429TooManyRequests,
            "calendar.feed.rate-limited",
            "Too many requests",
            "Too many feed requests. Try again later.");
    }

    private static void RevokePermissionLostFeed(
        CalendarStore store,
        CalendarAuditRecorder audit,
        CalendarFeedAccessResult resolution,
        string? token,
        DateTimeOffset now)
    {
        var feed = resolution.Feed!;
        try
        {
            audit.RecordMandatoryBackground(
                new CalendarAuditEvent(
                    CalendarAuditEvents.FeedRevoked,
                    feed.OrganizationId,
                    "revoke",
                    "calendar_feed",
                    feed.FeedId,
                    new Dictionary<string, object?>
                    {
                        ["feedId"] = feed.FeedId,
                        ["reasonCode"] = resolution.RevocationReason ?? "permission_lost",
                    }),
                actorServiceIdentityId: null,
                requestId: "feed-permission-loss");
        }
        catch (AuditUnavailableException)
        {
            // Keep the feed unservable even when audit cannot record the revoke.
            return;
        }
        catch (CalendarAuditValidationException)
        {
            return;
        }

        try
        {
            store.RevokeFeed(feed.OrganizationId, feed.FeedId, feed.Version, now);
        }
        catch (CalendarConflictException)
        {
            // Another request already changed or revoked the feed.
        }
        catch (CalendarNotFoundException)
        {
        }
    }

    private static void SetFeedHeaders(
        HttpContext context,
        CalendarFeedRecord feed,
        CalendarFeedPublication publication)
    {
        context.Response.Headers.ContentDisposition =
            $"inline; filename=\"storyforge-{feed.FeedId}.ics\"";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Cache-Control"] = "private, max-age=300";
        context.Response.Headers.ETag = publication.ETag;
        context.Response.Headers.LastModified = CalendarFeedService.FormatHttpDate(
            publication.LastModified);
        context.Response.Headers["X-Robots-Tag"] = "noindex";
        if (publication.Truncated)
        {
            context.Response.Headers["X-STORYFORGE-TRUNCATED"] = "true";
        }
    }

    private static bool MatchesIfNoneMatch(string header, string etag)
    {
        foreach (var raw in header.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var value = raw.Trim();
            if (value.StartsWith("W/", StringComparison.Ordinal))
            {
                value = value[2..].Trim();
            }

            if (value == "*" || string.Equals(value, etag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNotModifiedSince(
        HttpContext context,
        DateTimeOffset lastModified)
    {
        var header = context.Request.Headers.IfModifiedSince.ToString();
        if (string.IsNullOrWhiteSpace(header)
            || !DateTimeOffset.TryParse(
                header,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal
                | System.Globalization.DateTimeStyles.AdjustToUniversal,
                out var since))
        {
            return false;
        }

        return lastModified.ToUnixTimeSeconds() <= since.ToUnixTimeSeconds();
    }

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "127.0.0.1", StringComparison.Ordinal)
        || string.Equals(host, "::1", StringComparison.Ordinal)
        || string.Equals(host, "[::1]", StringComparison.Ordinal);
}
