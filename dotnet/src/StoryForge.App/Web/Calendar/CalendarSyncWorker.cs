using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Calendar;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

internal sealed record CalendarSyncRunResult(
    int Claimed,
    int Succeeded,
    int Retried,
    int Unknown,
    int Skipped,
    int Failed,
    int Disabled);

internal sealed record CalendarSyncInboundResult(
    bool Enabled,
    int Bindings,
    int Applied,
    int Conflicts,
    int Skipped,
    int Failed);

/// <summary>
/// Durable calendar sync worker for outbound outbox dispatch, unknown-outcome
/// reconciliation and two-way incremental inbound sync. The worker resolves
/// tokens only at dispatch time and never logs payloads, tokens or event text.
/// </summary>
internal sealed class CalendarSyncWorker
{
    private const int MaxPages = 20;
    private const int MaxItems = 2000;
    private readonly CalendarConnectionRuntime _runtime;
    private readonly CalendarStore _store;
    private readonly Dictionary<string, int> _bindingFailures = new(StringComparer.Ordinal);
    private readonly string _leaseOwner = "worker-" + Guid.NewGuid().ToString("N");

    public CalendarSyncWorker(CalendarConnectionRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
        _store = runtime.Store;
    }

    public async Task<CalendarSyncRunResult> RunOnceAsync(
        DateTimeOffset? now = null,
        string? connectionId = null,
        CancellationToken cancellationToken = default)
    {
        return await RunOnceCoreAsync(now, connectionId, null, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<CalendarSyncRunResult> RunOnceAsync(
        string organizationId,
        DateTimeOffset? now = null,
        string? connectionId = null,
        CancellationToken cancellationToken = default)
    {
        return await RunOnceCoreAsync(now, connectionId, organizationId, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<CalendarSyncRunResult> RunOnceCoreAsync(
        DateTimeOffset? now,
        string? connectionId,
        string? organizationId,
        CancellationToken cancellationToken)
    {
        var nowUtc = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var claimed = _store.ClaimDueOutbox(
            _leaseOwner,
            nowUtc,
            _runtime.Options.OutboxLeaseDuration,
            limit: 50,
            organizationId: organizationId,
            connectionId: connectionId);
        var succeeded = 0;
        var retried = 0;
        var unknown = 0;
        var skipped = 0;
        var failed = 0;
        var disabled = 0;
        var reconciledConnections = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in claimed)
        {
            if (reconciledConnections.Add(item.ConnectionId))
            {
                var reconcileConnection = _store.GetConnection(
                    item.OrganizationId,
                    item.ConnectionId);
                if (reconcileConnection is not null)
                {
                    await ReconcileUnknownForConnectionAsync(
                            reconcileConnection,
                            nowUtc,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            var outcome = await ProcessOutboxAsync(item, nowUtc, cancellationToken)
                .ConfigureAwait(false);
            succeeded += outcome == OutboxOutcome.Succeeded ? 1 : 0;
            retried += outcome == OutboxOutcome.Retried ? 1 : 0;
            unknown += outcome == OutboxOutcome.Unknown ? 1 : 0;
            skipped += outcome == OutboxOutcome.Skipped ? 1 : 0;
            failed += outcome == OutboxOutcome.Failed ? 1 : 0;
            disabled += outcome == OutboxOutcome.Disabled ? 1 : 0;
        }

        if (_runtime.TwoWayEnabled && !string.IsNullOrWhiteSpace(organizationId))
        {
            var inbound = await RunInboundAsync(
                    organizationId,
                    nowUtc,
                    connectionId,
                    cancellationToken)
                .ConfigureAwait(false);
            skipped += inbound.Skipped;
            failed += inbound.Failed;
        }

        return new CalendarSyncRunResult(
            claimed.Count,
            succeeded,
            retried,
            unknown,
            skipped,
            failed,
            disabled);
    }

    private enum OutboxOutcome
    {
        Succeeded,
        Retried,
        Unknown,
        Skipped,
        Failed,
        Disabled,
    }

    private async Task<OutboxOutcome> ProcessOutboxAsync(
        CalendarSyncOutboxRecord item,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var connection = _store.GetConnection(item.OrganizationId, item.ConnectionId);
        var binding = _store.GetBinding(item.OrganizationId, item.BindingId);
        if (connection is null || binding is null)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "binding_missing",
                null,
                now);
            return OutboxOutcome.Failed;
        }

        if (connection.Status != CalendarConnectionStatus.Connected)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "connection_not_connected",
                null,
                now);
            await DisableBindingAsync(connection, binding, "connection_disabled", now, item.EventId)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }

        if (binding.Status != CalendarSyncBindingStatus.Active)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "binding_not_active",
                null,
                now);
            return OutboxOutcome.Disabled;
        }

        var calendar = _store.GetCalendar(item.OrganizationId, binding.CalendarId);
        if (calendar is null || calendar.Status != CalendarStatus.Active)
        {
            await DisableBindingAsync(
                    connection,
                    binding,
                    calendar is null ? "calendar_missing" : "calendar_archived",
                    now,
                    item.EventId)
                .ConfigureAwait(false);
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "calendar_unavailable",
                null,
                now);
            return OutboxOutcome.Disabled;
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            connection.OwnerUserId,
            OrganizationId: item.OrganizationId);
        var access = _runtime.Policy.AuthorizeCalendar(
            principal,
            binding.CalendarId,
            CalendarAccessLevel.Manage);
        if (!access.IsAllowed)
        {
            await DisableBindingAsync(
                    connection,
                    binding,
                    "permission_lost",
                    now,
                    item.EventId)
                .ConfigureAwait(false);
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "permission_lost",
                null,
                now);
            return OutboxOutcome.Disabled;
        }

        var calendarEvent = _store.GetEvent(item.OrganizationId, item.EventId, includeCancelled: true);
        if (calendarEvent is null)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "event_missing",
                null,
                now);
            return OutboxOutcome.Failed;
        }

        if (!CalendarSyncSnapshot.IsSyncable(calendarEvent))
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                CalendarSyncSnapshot.SkipReason(calendarEvent),
                null,
                now);
            return OutboxOutcome.Skipped;
        }

        CalendarOAuthSecret accessSecret;
        try
        {
            accessSecret = await _runtime
                .ResolveAccessTokenAsync(connection, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderAuthException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "scope_revoked",
                    item,
                    now)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }
        catch (CalendarVaultException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "owner_removed",
                    item,
                    now)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }
        catch (ProviderTransientException)
        {
            return RetryOrFail(item, "provider_unavailable", now, null);
        }

        var token = accessSecret.AccessToken;
        try
        {
            if (item.Operation == CalendarSyncOutboxOperation.Delete
                || calendarEvent.Status == CalendarEventStatus.Cancelled)
            {
                return await ProcessDeleteAsync(
                        item,
                        connection,
                        binding,
                        calendarEvent,
                        token,
                        now,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return await ProcessUpsertAsync(
                    item,
                    connection,
                    binding,
                    calendarEvent,
                    token,
                    now,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderScopeException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "scope_revoked",
                    item,
                    now)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }
        catch (ProviderAuthException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "provider_revoked",
                    item,
                    now)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }
        catch (ProviderRateLimitException exception)
        {
            return RetryOrFail(item, "rate_limit_exceeded", now, exception.RetryAfter);
        }
        catch (ProviderTransientException exception)
        {
            return RetryOrFail(item, exception.Code, now, null);
        }
        catch (ProviderValidationException exception)
        {
            return RetryOrFail(item, exception.Code, now, null);
        }
        catch (ProviderUnknownOutcomeException)
        {
            _store.MarkOutboxUnknown(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "unknown_commit",
                now);
            var reconciled = await ReconcileSingleUnknownAsync(
                    item with
                    {
                        Status = CalendarSyncOutboxStatus.Unknown,
                        LeaseOwner = null,
                        LeaseExpiresAt = null,
                    },
                    connection,
                    binding,
                    calendarEvent,
                    token,
                    now,
                    cancellationToken)
                .ConfigureAwait(false);
            return reconciled switch
            {
                UnknownReconcileResult.Succeeded => OutboxOutcome.Succeeded,
                UnknownReconcileResult.Retried => OutboxOutcome.Retried,
                UnknownReconcileResult.Failed => OutboxOutcome.Failed,
                _ => OutboxOutcome.Unknown,
            };
        }
    }

    private async Task<OutboxOutcome> ProcessUpsertAsync(
        CalendarSyncOutboxRecord item,
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarEventRecord calendarEvent,
        string accessToken,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var mapping = _store.GetMappingForEvent(
            item.OrganizationId,
            binding.BindingId,
            calendarEvent.EventId);
        var draft = CalendarSyncSnapshot.ToProviderDraft(calendarEvent);
        if (mapping is not null && !string.IsNullOrWhiteSpace(mapping.ICalUid))
        {
            draft = draft with { ICalUid = mapping.ICalUid };
        }

        ProviderMutationResult result;
        if (mapping?.ExternalEventId is { Length: > 0 } externalId)
        {
            var localHash = CalendarSyncSnapshot.Hash(calendarEvent);
            var external = await _runtime.Provider
                .GetEventAsync(
                    accessToken,
                    binding.ExternalCalendarId,
                    externalId,
                    cancellationToken)
                .ConfigureAwait(false);
            var externalHash = external is null || external.Deleted
                ? "provider-deleted"
                : CalendarSyncSnapshot.Hash(external.Draft);
            var externalChanged = external is null
                || external.Deleted
                || !string.Equals(externalHash, mapping.LastSyncedHash, StringComparison.Ordinal)
                || (mapping.ExternalEtag is not null
                    && external.ETag is not null
                    && !string.Equals(mapping.ExternalEtag, external.ETag, StringComparison.Ordinal));
            var localChanged = mapping.LastSyncedLocalVersion != calendarEvent.Version
                || !string.Equals(localHash, mapping.LastSyncedHash, StringComparison.Ordinal);
            if (externalChanged && localChanged)
            {
                if (external is { Deleted: false }
                    && string.Equals(externalHash, localHash, StringComparison.Ordinal))
                {
                    SaveMapping(
                        binding,
                        mapping,
                        calendarEvent.EventId,
                        external.ExternalEventId,
                        external.ETag,
                        external.UpdatedAt,
                        calendarEvent.Version,
                        localHash,
                        mapping.ICalUid,
                        localTombstone: null,
                        externalTombstone: null,
                        now);
                    _store.CompleteOutbox(
                        item.OrganizationId,
                        item.OutboxId,
                        _leaseOwner,
                        external.ExternalEventId,
                        now);
                    MarkBindingSuccess(binding, now);
                    return OutboxOutcome.Succeeded;
                }

                var draftForConflict = external?.Draft
                    ?? CalendarSyncSnapshot.ToProviderDraft(calendarEvent) with
                    {
                        Status = "cancelled",
                    };
                var conflictExternal = external
                    ?? new ProviderEvent(
                        externalId,
                        mapping.ICalUid,
                        mapping.ExternalEtag,
                        mapping.ExternalUpdatedAt,
                        draftForConflict,
                        Deleted: true);
                var differing = CalendarSyncSnapshot.DifferingFields(
                    calendarEvent,
                    draftForConflict);
                await OpenConflictAsync(
                        connection,
                        binding,
                        calendarEvent,
                        conflictExternal,
                        localHash,
                        externalHash,
                        differing,
                        now)
                    .ConfigureAwait(false);
                _store.FailOutbox(
                    item.OrganizationId,
                    item.OutboxId,
                    _leaseOwner,
                    "conflict_open",
                    null,
                    now);
                return OutboxOutcome.Skipped;
            }

            try
            {
                result = await _runtime.Provider
                    .UpdateEventAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        externalId,
                        draft,
                        mapping.ExternalEtag,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ProviderTransientException exception)
                when (exception.Code == "provider_not_found")
            {
                result = await _runtime.Provider
                    .InsertEventAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        draft,
                        item.IdempotencyKey,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            result = await _runtime.Provider
                .InsertEventAsync(
                    accessToken,
                    binding.ExternalCalendarId,
                    draft,
                    item.IdempotencyKey,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        SaveMapping(
            binding,
            mapping,
            calendarEvent.EventId,
            result.ExternalEventId,
            result.ETag,
            result.UpdatedAt,
            calendarEvent.Version,
            CalendarSyncSnapshot.Hash(calendarEvent),
            mapping?.ICalUid ?? CalendarSyncSnapshot.ICalUid(calendarEvent),
            localTombstone: null,
            externalTombstone: null,
            now);
        _store.CompleteOutbox(
            item.OrganizationId,
            item.OutboxId,
            _leaseOwner,
            result.ExternalEventId,
            now);
        MarkBindingSuccess(binding, now);
        _bindingFailures.Remove(binding.BindingId);
        return OutboxOutcome.Succeeded;
    }

    private async Task<OutboxOutcome> ProcessDeleteAsync(
        CalendarSyncOutboxRecord item,
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarEventRecord calendarEvent,
        string accessToken,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var mapping = _store.GetMappingForEvent(
            item.OrganizationId,
            binding.BindingId,
            calendarEvent.EventId);
        if (mapping?.ExternalEventId is { Length: > 0 } externalId)
        {
            try
            {
                await _runtime.Provider
                    .DeleteEventAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        externalId,
                        mapping.ExternalEtag,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ProviderTransientException exception)
                when (exception.Code == "provider_not_found")
            {
                // Already missing is success.
            }
        }

        if (mapping is not null)
        {
            SaveMapping(
                binding,
                mapping,
                calendarEvent.EventId,
                mapping.ExternalEventId,
                mapping.ExternalEtag,
                mapping.ExternalUpdatedAt,
                calendarEvent.Version,
                CalendarSyncSnapshot.Hash(calendarEvent),
                mapping.ICalUid,
                localTombstone: calendarEvent.CancelledAt ?? now,
                externalTombstone: now,
                now);
        }

        _store.CompleteOutbox(
            item.OrganizationId,
            item.OutboxId,
            _leaseOwner,
            mapping?.ExternalEventId,
            now);
        MarkBindingSuccess(binding, now);
        _bindingFailures.Remove(binding.BindingId);
        return OutboxOutcome.Succeeded;
    }

    public async Task ReconcileUnknownForConnectionAsync(
        CalendarConnectionRecord connection,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var unknowns = _store
            .ListOutbox(connection.OrganizationId, CalendarSyncOutboxStatus.Unknown, 200)
            .Where(item => string.Equals(item.ConnectionId, connection.ConnectionId, StringComparison.Ordinal))
            .ToArray();
        if (unknowns.Length == 0)
        {
            return;
        }

        CalendarOAuthSecret secret;
        try
        {
            secret = await _runtime
                .ResolveAccessTokenAsync(connection, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderAuthException)
        {
            return;
        }
        catch (ProviderTransientException)
        {
            return;
        }
        catch (CalendarVaultException)
        {
            return;
        }

        foreach (var item in unknowns)
        {
            var binding = _store.GetBinding(item.OrganizationId, item.BindingId);
            var calendarEvent = _store.GetEvent(
                item.OrganizationId,
                item.EventId,
                includeCancelled: true);
            if (binding is null || calendarEvent is null)
            {
                continue;
            }

            await ReconcileSingleUnknownAsync(
                    item,
                    connection,
                    binding,
                    calendarEvent,
                    secret.AccessToken,
                    now,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<UnknownReconcileResult> ReconcileSingleUnknownAsync(
        CalendarSyncOutboxRecord item,
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarEventRecord calendarEvent,
        string accessToken,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var mapping = _store.GetMappingForEvent(
            item.OrganizationId,
            binding.BindingId,
            calendarEvent.EventId);
        ProviderEvent? existing;
        try
        {
            existing = mapping?.ExternalEventId is { Length: > 0 } externalId
                ? await _runtime.Provider
                    .GetEventAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        externalId,
                        cancellationToken)
                    .ConfigureAwait(false)
                : await _runtime.Provider
                    .FindEventByICalUidAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        mapping?.ICalUid ?? CalendarSyncSnapshot.ICalUid(calendarEvent),
                        cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (ProviderAuthException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "scope_revoked",
                    item,
                    now)
                .ConfigureAwait(false);
            return UnknownReconcileResult.Unknown;
        }
        catch (ProviderTransientException)
        {
            return UnknownReconcileResult.Unknown;
        }

        if (item.Operation == CalendarSyncOutboxOperation.Delete
            || calendarEvent.Status == CalendarEventStatus.Cancelled)
        {
            if (existing is null || existing.Deleted)
            {
                _store.ResolveUnknownOutbox(
                    item.OrganizationId,
                    item.OutboxId,
                    succeeded: true,
                    existing?.ExternalEventId ?? mapping?.ExternalEventId,
                    errorCode: null,
                    nextAttemptAt: null,
                    now);
                if (mapping is not null)
                {
                    SaveMapping(
                        binding,
                        mapping,
                        calendarEvent.EventId,
                        mapping.ExternalEventId,
                        existing?.ETag ?? mapping.ExternalEtag,
                        existing?.UpdatedAt ?? mapping.ExternalUpdatedAt,
                        calendarEvent.Version,
                        CalendarSyncSnapshot.Hash(calendarEvent),
                        mapping.ICalUid,
                        calendarEvent.CancelledAt ?? now,
                        now,
                        now);
                }

                MarkBindingSuccess(binding, now);
                return UnknownReconcileResult.Succeeded;
            }
        }
        else if (existing is { Deleted: false })
        {
            SaveMapping(
                binding,
                mapping,
                calendarEvent.EventId,
                existing.ExternalEventId,
                existing.ETag,
                existing.UpdatedAt,
                calendarEvent.Version,
                CalendarSyncSnapshot.Hash(calendarEvent),
                mapping?.ICalUid ?? CalendarSyncSnapshot.ICalUid(calendarEvent),
                localTombstone: null,
                externalTombstone: null,
                now);
            _store.ResolveUnknownOutbox(
                item.OrganizationId,
                item.OutboxId,
                succeeded: true,
                existing.ExternalEventId,
                errorCode: null,
                nextAttemptAt: null,
                now);
            MarkBindingSuccess(binding, now);
            return UnknownReconcileResult.Succeeded;
        }

        var nextDelay = Backoff(item.Attempts);
        var next = item.Attempts >= _runtime.Options.MaxOutboxAttempts
            ? (DateTimeOffset?)null
            : now.Add(nextDelay);
        _store.ResolveUnknownOutbox(
            item.OrganizationId,
            item.OutboxId,
            succeeded: false,
            externalEventId: null,
            errorCode: "unknown_not_found",
            nextAttemptAt: next,
            now);
        return next is null ? UnknownReconcileResult.Failed : UnknownReconcileResult.Retried;
    }

    private enum UnknownReconcileResult
    {
        Succeeded,
        Retried,
        Failed,
        Unknown,
    }

    private OutboxOutcome RetryOrFail(
        CalendarSyncOutboxRecord item,
        string errorCode,
        DateTimeOffset now,
        TimeSpan? retryAfter)
    {
        var maxAttempts = _runtime.Options.MaxOutboxAttempts;
        if (item.Attempts >= maxAttempts)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                errorCode,
                null,
                now);
            return OutboxOutcome.Failed;
        }

        var delay = retryAfter is { } rateDelay && rateDelay > TimeSpan.Zero
            ? rateDelay
            : Backoff(item.Attempts);
        if (delay > TimeSpan.FromMinutes(5))
        {
            delay = TimeSpan.FromMinutes(5);
        }

        _store.FailOutbox(
            item.OrganizationId,
            item.OutboxId,
            _leaseOwner,
            errorCode,
            now.Add(delay),
            now);
        return OutboxOutcome.Retried;
    }

    private TimeSpan Backoff(int attempts)
    {
        var exponent = Math.Clamp(attempts - 1, 0, 8);
        var seconds = _runtime.Options.RetryBaseDelay.TotalSeconds * Math.Pow(2, exponent);
        return TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 300));
    }

    private Task HandleAuthFailureAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        string reasonCode,
        CalendarSyncOutboxRecord? item,
        DateTimeOffset now)
    {
        _runtime.RecordConnectionChangedBackground(
            connection,
            ["status"],
            "needs_reauth",
            binding.BindingId,
            binding.CalendarId);
        var updatedConnection = _store.UpdateConnection(
            connection with
            {
                Status = CalendarConnectionStatus.NeedsReauth,
            },
            connection.Version,
            now);
        _ = updatedConnection;
        if (binding.Status != CalendarSyncBindingStatus.Disabled)
        {
            _runtime.RecordSyncDisabledBackground(
                connection,
                binding,
                reasonCode,
                item?.EventId);
            _store.UpdateBinding(
                binding with
                {
                    Status = CalendarSyncBindingStatus.Disabled,
                    LastErrorCode = reasonCode,
                },
                binding.Version,
                now);
        }

        _store.StopOutboxForConnection(
            connection.OrganizationId,
            connection.ConnectionId,
            reasonCode,
            now);
        if (item is not null)
        {
            try
            {
                _store.FailOutbox(
                    item.OrganizationId,
                    item.OutboxId,
                    _leaseOwner,
                    "needs_reauth",
                    null,
                    now);
            }
            catch (CalendarConflictException)
            {
            }
        }

        return Task.CompletedTask;
    }

    private async Task DisableBindingAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        string reasonCode,
        DateTimeOffset now,
        string? eventId)
    {
        if (binding.Status == CalendarSyncBindingStatus.Disabled)
        {
            return;
        }

        _runtime.RecordSyncDisabledBackground(connection, binding, reasonCode, eventId);
        try
        {
            _store.UpdateBinding(
                binding with
                {
                    Status = CalendarSyncBindingStatus.Disabled,
                    LastErrorCode = reasonCode,
                },
                binding.Version,
                now);
        }
        catch (CalendarConflictException)
        {
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private void MarkBindingSuccess(CalendarSyncBindingRecord binding, DateTimeOffset now)
    {
        var current = _store.GetBinding(binding.OrganizationId, binding.BindingId);
        if (current is null || current.Status == CalendarSyncBindingStatus.Disabled)
        {
            return;
        }

        try
        {
            _store.UpdateBinding(
                current with
                {
                    LastSuccessAt = now,
                    LastErrorCode = null,
                },
                current.Version,
                now);
        }
        catch (CalendarConflictException)
        {
        }
    }

    private void SaveMapping(
        CalendarSyncBindingRecord binding,
        CalendarSyncMappingRecord? existing,
        string eventId,
        string? externalEventId,
        string? etag,
        DateTimeOffset? externalUpdatedAt,
        int localVersion,
        string hash,
        string iCalUid,
        DateTimeOffset? localTombstone,
        DateTimeOffset? externalTombstone,
        DateTimeOffset now)
    {
        if (existing is null)
        {
            var created = _store.CreateMapping(new CalendarSyncMappingRecord(
                CalendarIds.NewSyncMapping(),
                binding.OrganizationId,
                binding.BindingId,
                eventId,
                binding.ExternalCalendarId,
                externalEventId,
                string.IsNullOrWhiteSpace(iCalUid)
                    ? $"{eventId}@storyforge"
                    : iCalUid,
                etag,
                externalUpdatedAt,
                localVersion,
                hash,
                localTombstone,
                externalTombstone,
                now,
                now));
            _ = created;
            return;
        }

        _store.UpdateMapping(
            existing with
            {
                ExternalEventId = externalEventId ?? existing.ExternalEventId,
                ExternalEtag = etag ?? existing.ExternalEtag,
                ExternalUpdatedAt = externalUpdatedAt ?? existing.ExternalUpdatedAt,
                LastSyncedLocalVersion = localVersion,
                LastSyncedHash = hash,
                LocalTombstoneAt = localTombstone,
                ExternalTombstoneAt = externalTombstone,
                UpdatedAt = now,
            },
            existing.UpdatedAt);
    }

    // ---------------------------------------------------------------------
    // Inbound two-way sync (feature-gated by CalendarGoogleOptions.TwoWayEnabled)
    // ---------------------------------------------------------------------

    public async Task<CalendarSyncInboundResult> RunInboundAsync(
        string organizationId,
        DateTimeOffset? now = null,
        string? connectionId = null,
        CancellationToken cancellationToken = default)
    {
        if (!_runtime.TwoWayEnabled)
        {
            return new CalendarSyncInboundResult(false, 0, 0, 0, 0, 0);
        }

        var nowUtc = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var bindingsRun = 0;
        var applied = 0;
        var conflicts = 0;
        var skipped = 0;
        var failed = 0;
        foreach (var connection in _store.ListConnections(organizationId))
        {
            if (!string.IsNullOrWhiteSpace(connectionId)
                && !string.Equals(connection.ConnectionId, connectionId, StringComparison.Ordinal))
            {
                continue;
            }

            if (connection.Status != CalendarConnectionStatus.Connected)
            {
                continue;
            }

            foreach (var binding in _store.ListBindingsForConnection(
                         organizationId,
                         connection.ConnectionId))
            {
                if (binding.Direction != CalendarSyncBindingDirection.TwoWay
                    || binding.Status != CalendarSyncBindingStatus.Active)
                {
                    continue;
                }

                bindingsRun++;
                var result = await SyncBindingInboundAsync(
                        connection,
                        binding,
                        nowUtc,
                        cancellationToken)
                    .ConfigureAwait(false);
                applied += result.Applied;
                conflicts += result.Conflicts;
                skipped += result.Skipped;
                failed += result.Failed;
            }
        }

        return new CalendarSyncInboundResult(
            true,
            bindingsRun,
            applied,
            conflicts,
            skipped,
            failed);
    }

    private sealed record InboundApplyResult(int Applied, int Conflicts, int Skipped, int Failed);

    private async Task<InboundApplyResult> SyncBindingInboundAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var calendar = _store.GetCalendar(binding.OrganizationId, binding.CalendarId);
        if (calendar is null || calendar.Status != CalendarStatus.Active)
        {
            await DisableBindingAsync(
                    connection,
                    binding,
                    calendar is null ? "calendar_missing" : "calendar_archived",
                    now,
                    null)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            connection.OwnerUserId,
            OrganizationId: binding.OrganizationId);
        if (!_runtime.Policy.AuthorizeCalendar(
                principal,
                binding.CalendarId,
                CalendarAccessLevel.Manage).IsAllowed)
        {
            await DisableBindingAsync(connection, binding, "permission_lost", now, null)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        CalendarOAuthSecret secret;
        try
        {
            secret = await _runtime
                .ResolveAccessTokenAsync(connection, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderAuthException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "scope_revoked",
                    item: null,
                    now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderTransientException)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_unavailable", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (CalendarVaultException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "owner_removed",
                    item: null,
                    now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        var fullSync = string.IsNullOrWhiteSpace(binding.SyncToken);
        ProviderEventPage? finalPage = null;
        var collected = new List<ProviderEvent>();
        try
        {
            finalPage = await FetchPagesAsync(
                    secret.AccessToken,
                    binding.ExternalCalendarId,
                    binding.SyncToken,
                    collected,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderFullSyncRequiredException)
        {
            fullSync = true;
            collected.Clear();
            try
            {
                finalPage = await FetchPagesAsync(
                        secret.AccessToken,
                        binding.ExternalCalendarId,
                        syncToken: null,
                        collected,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ProviderAuthException
                or ProviderTransientException
                or ProviderRateLimitException
                or ProviderValidationException
                or ProviderUnknownOutcomeException)
            {
                await RecordBindingFailureAsync(connection, binding, "full_sync_failed", now)
                    .ConfigureAwait(false);
                return new InboundApplyResult(0, 0, 0, 1);
            }
        }
        catch (ProviderAuthException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "scope_revoked",
                    item: null,
                    now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderRateLimitException)
        {
            await RecordBindingFailureAsync(connection, binding, "rate_limit_exceeded", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderTransientException)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_unavailable", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderUnknownOutcomeException)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_unavailable", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderValidationException)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_invalid_data", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        if (finalPage is null || string.IsNullOrWhiteSpace(finalPage.NextSyncToken))
        {
            await RecordBindingFailureAsync(connection, binding, "missing_sync_token", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        var applied = 0;
        var conflicts = 0;
        var skipped = 0;
        var failed = 0;
        var seenExternalIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var external in collected)
        {
            seenExternalIds.Add(external.ExternalEventId);
            var outcome = await ApplyExternalEventAsync(
                    connection,
                    binding,
                    calendar,
                    external,
                    now,
                    allowDeletion: true,
                    cancellationToken)
                .ConfigureAwait(false);
            applied += outcome.Applied;
            conflicts += outcome.Conflicts;
            skipped += outcome.Skipped;
            failed += outcome.Failed;
        }

        if (fullSync)
        {
            foreach (var mapping in _store.ListMappings(binding.OrganizationId, binding.BindingId, 500))
            {
                if (string.IsNullOrWhiteSpace(mapping.ExternalEventId)
                    || seenExternalIds.Contains(mapping.ExternalEventId)
                    || mapping.ExternalTombstoneAt is not null)
                {
                    continue;
                }

                var outcome = await ApplyExternalDeletionAsync(
                        connection,
                        binding,
                        calendar,
                        mapping,
                        now)
                    .ConfigureAwait(false);
                applied += outcome.Applied;
                conflicts += outcome.Conflicts;
                skipped += outcome.Skipped;
                failed += outcome.Failed;
            }
        }

        var latest = _store.GetBinding(binding.OrganizationId, binding.BindingId);
        if (latest is not null && latest.Status == CalendarSyncBindingStatus.Active)
        {
            try
            {
                _store.UpdateBinding(
                    latest with
                    {
                        SyncToken = finalPage.NextSyncToken,
                        LastSuccessAt = now,
                        LastErrorCode = null,
                    },
                    latest.Version,
                    now);
            }
            catch (CalendarConflictException)
            {
                failed++;
            }
        }

        _bindingFailures.Remove(binding.BindingId);
        return new InboundApplyResult(applied, conflicts, skipped, failed);
    }

    private async Task<ProviderEventPage> FetchPagesAsync(
        string accessToken,
        string externalCalendarId,
        string? syncToken,
        List<ProviderEvent> collected,
        CancellationToken cancellationToken)
    {
        string? pageToken = null;
        ProviderEventPage? final = null;
        for (var page = 0; page < MaxPages; page++)
        {
            final = await _runtime.Provider
                .ListEventsAsync(
                    accessToken,
                    externalCalendarId,
                    pageToken,
                    syncToken,
                    cancellationToken)
                .ConfigureAwait(false);
            collected.AddRange(final.Events);
            if (collected.Count > MaxItems)
            {
                throw new ProviderValidationException("inbound_item_cap_exceeded");
            }

            pageToken = final.NextPageToken;
            if (string.IsNullOrWhiteSpace(pageToken))
            {
                break;
            }
        }

        if (final is null || !string.IsNullOrWhiteSpace(final.NextPageToken))
        {
            throw new ProviderValidationException("inbound_page_cap_exceeded");
        }

        return final;
    }

    private async Task<InboundApplyResult> ApplyExternalEventAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarRecord calendar,
        ProviderEvent external,
        DateTimeOffset now,
        bool allowDeletion,
        CancellationToken cancellationToken)
    {
        if (external.Draft.Unsupported)
        {
            return new InboundApplyResult(0, 0, 1, 0);
        }

        if (CalendarSyncSnapshot.ValidateProviderDraft(external.Draft) is not null)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_invalid_data", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 1, 0);
        }

        if (external.Deleted
            || string.Equals(external.Draft.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            if (!allowDeletion)
            {
                return new InboundApplyResult(0, 0, 1, 0);
            }

            var mapping = _store.GetMappingByExternalEvent(
                binding.OrganizationId,
                binding.BindingId,
                external.ExternalEventId);
            if (mapping is null)
            {
                var uidEventId = CalendarSyncSnapshot.EventIdFromUid(external.ICalUid);
                if (!string.IsNullOrEmpty(uidEventId))
                {
                    mapping = _store.GetMappingForEvent(
                        binding.OrganizationId,
                        binding.BindingId,
                        uidEventId);
                }
            }

            return mapping is null
                ? new InboundApplyResult(0, 0, 1, 0)
                : await ApplyExternalDeletionAsync(
                        connection,
                        binding,
                        calendar,
                        mapping with
                        {
                            ExternalEtag = external.ETag ?? mapping.ExternalEtag,
                            ExternalUpdatedAt = external.UpdatedAt ?? mapping.ExternalUpdatedAt,
                        },
                        now)
                    .ConfigureAwait(false);
        }

        var existingMapping = _store.GetMappingByExternalEvent(
            binding.OrganizationId,
            binding.BindingId,
            external.ExternalEventId);
        CalendarEventRecord? localEvent = null;
        if (existingMapping is not null)
        {
            localEvent = _store.GetEvent(
                binding.OrganizationId,
                existingMapping.EventId,
                includeCancelled: true);
        }
        else
        {
            var uidEventId = CalendarSyncSnapshot.EventIdFromUid(external.ICalUid);
            if (!string.IsNullOrEmpty(uidEventId))
            {
                localEvent = _store.GetEvent(
                    binding.OrganizationId,
                    uidEventId,
                    includeCancelled: true);
                if (localEvent is not null)
                {
                    existingMapping = _store.GetMappingForEvent(
                        binding.OrganizationId,
                        binding.BindingId,
                        localEvent.EventId);
                }
            }
        }

        if (localEvent is null)
        {
            if (existingMapping is not null)
            {
                return new InboundApplyResult(0, 0, 1, 0);
            }

            return await CreateLocalFromExternalAsync(
                    connection,
                    binding,
                    calendar,
                    external,
                    now)
                .ConfigureAwait(false);
        }

        var localHash = CalendarSyncSnapshot.Hash(localEvent);
        var externalHash = CalendarSyncSnapshot.Hash(external.Draft);
        if (existingMapping is null)
        {
            if (string.Equals(localHash, externalHash, StringComparison.Ordinal))
            {
                SaveMapping(
                    binding,
                    existing: null,
                    localEvent.EventId,
                    external.ExternalEventId,
                    external.ETag,
                    external.UpdatedAt,
                    localEvent.Version,
                    externalHash,
                    CalendarSyncSnapshot.ICalUid(localEvent),
                    localTombstone: null,
                    externalTombstone: null,
                    now);
                return new InboundApplyResult(1, 0, 0, 0);
            }

            return await OpenConflictAsync(
                    connection,
                    binding,
                    localEvent,
                    external,
                    localHash,
                    externalHash,
                    CalendarSyncSnapshot.DifferingFields(localEvent, external.Draft),
                    now)
                .ConfigureAwait(false);
        }

        var localChanged = localEvent.Version != existingMapping.LastSyncedLocalVersion
            || !string.Equals(localHash, existingMapping.LastSyncedHash, StringComparison.Ordinal);
        var externalChanged = !string.Equals(externalHash, existingMapping.LastSyncedHash, StringComparison.Ordinal)
            || (existingMapping.ExternalEtag is not null
                && external.ETag is not null
                && !string.Equals(existingMapping.ExternalEtag, external.ETag, StringComparison.Ordinal));
        if (!externalChanged)
        {
            return new InboundApplyResult(0, 0, 1, 0);
        }

        if (localChanged)
        {
            var differing = CalendarSyncSnapshot.DifferingFields(localEvent, external.Draft);
            if (differing.Count == 0)
            {
                SaveMapping(
                    binding,
                    existingMapping,
                    localEvent.EventId,
                    external.ExternalEventId,
                    external.ETag,
                    external.UpdatedAt,
                    localEvent.Version,
                    externalHash,
                    existingMapping.ICalUid,
                    localTombstone: null,
                    externalTombstone: null,
                    now);
                return new InboundApplyResult(1, 0, 0, 0);
            }

            return await OpenConflictAsync(
                    connection,
                    binding,
                    localEvent,
                    external,
                    localHash,
                    externalHash,
                    differing,
                    now)
                .ConfigureAwait(false);
        }

        if (localEvent.Status == CalendarEventStatus.Cancelled)
        {
            if (existingMapping.ExternalTombstoneAt is null)
            {
                SaveMapping(
                    binding,
                    existingMapping,
                    localEvent.EventId,
                    external.ExternalEventId,
                    external.ETag,
                    external.UpdatedAt,
                    localEvent.Version,
                    externalHash,
                    existingMapping.ICalUid,
                    localTombstone: localEvent.CancelledAt ?? now,
                    externalTombstone: null,
                    now);
            }

            return new InboundApplyResult(0, 0, 1, 0);
        }

        var updated = ApplyExternalToLocal(localEvent, external.Draft, now);
        SaveMapping(
            binding,
            existingMapping,
            localEvent.EventId,
            external.ExternalEventId,
            external.ETag,
            external.UpdatedAt,
            updated.Version,
            externalHash,
            existingMapping.ICalUid,
            localTombstone: null,
            externalTombstone: null,
            now);
        return new InboundApplyResult(1, 0, 0, 0);
    }

    private Task<InboundApplyResult> CreateLocalFromExternalAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarRecord calendar,
        ProviderEvent external,
        DateTimeOffset now)
    {
        var draft = external.Draft;
        CalendarEventTime time = draft.AllDay
            ? new CalendarEventTime.AllDay(
                draft.StartDate!.Value,
                draft.EndDateExclusive!.Value)
            : new CalendarEventTime.Timed(draft.StartAt!.Value, draft.EndAt!.Value);
        var created = _store.CreateEvent(
            new CalendarEventRecord(
                CalendarIds.NewEvent(),
                calendar.CalendarId,
                binding.OrganizationId,
                connection.OwnerUserId,
                draft.Title,
                draft.Description,
                draft.Location,
                MeetingUrl: null,
                CalendarEventVisibility.Default,
                CalendarEventStatus.Confirmed,
                time,
                draft.TimeZone,
                Recurrence: null,
                Exceptions: [],
                Participants: [],
                Reminders: draft.Reminders,
                Sequence: 0,
                Version: 1,
                CreatedAt: now,
                UpdatedAt: now,
                CancelledAt: null),
            now);
        SaveMapping(
            binding,
            existing: null,
            created.EventId,
            external.ExternalEventId,
            external.ETag,
            external.UpdatedAt,
            created.Version,
            CalendarSyncSnapshot.Hash(draft),
            CalendarSyncSnapshot.ICalUid(created),
            localTombstone: null,
            externalTombstone: null,
            now);
        return Task.FromResult(new InboundApplyResult(1, 0, 0, 0));
    }

    private CalendarEventRecord ApplyExternalToLocal(
        CalendarEventRecord localEvent,
        ProviderEventDraft draft,
        DateTimeOffset now)
    {
        CalendarEventTime time = draft.AllDay
            ? new CalendarEventTime.AllDay(
                draft.StartDate!.Value,
                draft.EndDateExclusive!.Value)
            : new CalendarEventTime.Timed(draft.StartAt!.Value, draft.EndAt!.Value);
        return _store.UpdateEvent(
            localEvent with
            {
                Title = draft.Title,
                Description = draft.Description,
                Location = draft.Location,
                Time = time,
                TimeZone = draft.TimeZone,
                Status = CalendarEventStatus.Confirmed,
                Reminders = draft.Reminders,
                Sequence = localEvent.Sequence + 1,
                Version = localEvent.Version + 1,
                UpdatedAt = now,
            },
            now);
    }

    private async Task<InboundApplyResult> ApplyExternalDeletionAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarRecord calendar,
        CalendarSyncMappingRecord mapping,
        DateTimeOffset now)
    {
        var localEvent = _store.GetEvent(
            binding.OrganizationId,
            mapping.EventId,
            includeCancelled: true);
        if (localEvent is null)
        {
            return new InboundApplyResult(0, 0, 1, 0);
        }

        var localHash = CalendarSyncSnapshot.Hash(localEvent);
        var localChanged = localEvent.Version != mapping.LastSyncedLocalVersion
            || !string.Equals(localHash, mapping.LastSyncedHash, StringComparison.Ordinal);
        if (localEvent.Status == CalendarEventStatus.Cancelled)
        {
            SaveMapping(
                binding,
                mapping,
                localEvent.EventId,
                mapping.ExternalEventId,
                mapping.ExternalEtag,
                mapping.ExternalUpdatedAt,
                localEvent.Version,
                localHash,
                mapping.ICalUid,
                localTombstone: localEvent.CancelledAt ?? now,
                externalTombstone: now,
                now);
            return new InboundApplyResult(1, 0, 0, 0);
        }

        if (localChanged)
        {
            var external = new ProviderEvent(
                mapping.ExternalEventId ?? "unknown",
                mapping.ICalUid,
                mapping.ExternalEtag,
                mapping.ExternalUpdatedAt,
                CalendarSyncSnapshot.ToProviderDraft(localEvent) with
                {
                    Status = "cancelled",
                },
                Deleted: true);
            return await OpenConflictAsync(
                    connection,
                    binding,
                    localEvent,
                    external,
                    localHash,
                    "provider-deleted",
                    ["status"],
                    now)
                .ConfigureAwait(false);
        }

        var cancelled = _store.CancelEvent(
            binding.OrganizationId,
            localEvent.EventId,
            localEvent.Version,
            now);
        SaveMapping(
            binding,
            mapping,
            localEvent.EventId,
            mapping.ExternalEventId,
            mapping.ExternalEtag,
            mapping.ExternalUpdatedAt,
            cancelled.Version,
            CalendarSyncSnapshot.Hash(cancelled),
            mapping.ICalUid,
            localTombstone: now,
            externalTombstone: now,
            now);
        return new InboundApplyResult(1, 0, 0, 0);
    }

    private async Task<InboundApplyResult> OpenConflictAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarEventRecord localEvent,
        ProviderEvent external,
        string localHash,
        string externalHash,
        IReadOnlyList<string> fields,
        DateTimeOffset now)
    {
        var safeFields = fields.Count == 0 ? ["status"] : fields.ToArray();
        var existingOpen = _store
            .ListConflicts(binding.OrganizationId, CalendarSyncConflictState.Open, 200)
            .FirstOrDefault(item =>
                string.Equals(item.BindingId, binding.BindingId, StringComparison.Ordinal)
                && string.Equals(item.EventId, localEvent.EventId, StringComparison.Ordinal));
        CalendarSyncConflictRecord conflict;
        if (existingOpen is not null)
        {
            // A conflict already exists for this binding and event; keep the
            // existing open record so the user resolves it once.
            conflict = existingOpen;
        }
        else
        {
            conflict = _store.CreateConflict(new CalendarSyncConflictRecord(
                CalendarIds.NewSyncConflict(),
                binding.OrganizationId,
                connection.ConnectionId,
                binding.BindingId,
                localEvent.EventId,
                JsonSerializer.Serialize(safeFields),
                localEvent.Version,
                localHash,
                external.ETag,
                externalHash,
                CalendarSyncConflictState.Open,
                1,
                now,
                now,
                ResolvedAt: null));
        }

        _runtime.Audit.RecordMandatoryBackground(
            new CalendarAuditEvent(
                CalendarAuditEvents.SyncConflictDetected,
                binding.OrganizationId,
                "conflict",
                "calendar_sync_conflict",
                conflict.ConflictId,
                new Dictionary<string, object?>
                {
                    ["conflictId"] = conflict.ConflictId,
                    ["connectionId"] = connection.ConnectionId,
                    ["bindingId"] = binding.BindingId,
                    ["eventId"] = localEvent.EventId,
                    ["fieldCount"] = safeFields.Length,
                    ["localVersion"] = localEvent.Version,
                }),
            actorServiceIdentityId: null,
            requestId: "calendar-sync-worker");
        await Task.CompletedTask.ConfigureAwait(false);
        return new InboundApplyResult(0, 1, 0, 0);
    }

    private async Task RecordBindingFailureAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        string errorCode,
        DateTimeOffset now)
    {
        var failures = _bindingFailures.GetValueOrDefault(binding.BindingId) + 1;
        _bindingFailures[binding.BindingId] = failures;
        var latest = _store.GetBinding(binding.OrganizationId, binding.BindingId);
        if (latest is null)
        {
            return;
        }

        try
        {
            _store.UpdateBinding(
                latest with
                {
                    LastErrorCode = errorCode,
                },
                latest.Version,
                now);
        }
        catch (CalendarConflictException)
        {
        }

        if (failures >= _runtime.Options.CircuitBreakerFailureThreshold
            && latest.Status != CalendarSyncBindingStatus.Disabled)
        {
            await DisableBindingAsync(connection, latest, "sync_error", now, null)
                .ConfigureAwait(false);
            _bindingFailures.Remove(binding.BindingId);
        }
    }

    /// <summary>
    /// Applies the external side of a conflict resolution. The endpoint then
    /// resolves the conflict row and records the audit event.
    /// </summary>
    public async Task<CalendarEventRecord?> ApplyExternalResolutionAsync(
        CalendarSyncConflictRecord conflict,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var binding = _store.GetBinding(conflict.OrganizationId, conflict.BindingId);
        var connection = _store.GetConnection(conflict.OrganizationId, conflict.ConnectionId);
        if (binding is null || connection is null
            || connection.Status != CalendarConnectionStatus.Connected
            || binding.Status != CalendarSyncBindingStatus.Active)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.unavailable",
                "Sync unavailable",
                "The connection or binding is not active.");
        }

        var mapping = _store.GetMappingForEvent(
            conflict.OrganizationId,
            conflict.BindingId,
            conflict.EventId);
        if (mapping?.ExternalEventId is not { Length: > 0 } externalId)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.missing-mapping",
                "Mapping missing",
                "The event has no mapped external event.");
        }

        var access = await _runtime
            .ResolveAccessTokenAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        var external = await _runtime.Provider
            .GetEventAsync(
                access.AccessToken,
                binding.ExternalCalendarId,
                externalId,
                cancellationToken)
            .ConfigureAwait(false);
        if (external is null)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.external-missing",
                "External event missing",
                "The external event no longer exists.");
        }

        if (external.Deleted)
        {
            var local = _store.GetEvent(
                conflict.OrganizationId,
                conflict.EventId,
                includeCancelled: true);
            if (local is null)
            {
                return null;
            }

            var cancelled = _store.CancelEvent(
                conflict.OrganizationId,
                local.EventId,
                local.Version,
                now);
            SaveMapping(
                binding,
                mapping,
                cancelled.EventId,
                mapping.ExternalEventId,
                external.ETag,
                external.UpdatedAt,
                cancelled.Version,
                CalendarSyncSnapshot.Hash(cancelled),
                mapping.ICalUid,
                localTombstone: now,
                externalTombstone: now,
                now);
            return cancelled;
        }

        if (CalendarSyncSnapshot.ValidateProviderDraft(external.Draft) is not null)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.invalid-external",
                "Invalid external event",
                "The external event does not pass content validation.");
        }

        var localEvent = _store.GetEvent(
                conflict.OrganizationId,
                conflict.EventId,
                includeCancelled: true)
            ?? throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.local-missing",
                "Local event missing",
                "The local event no longer exists.");
        if (localEvent.Status == CalendarEventStatus.Cancelled)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.local-cancelled",
                "Local event cancelled",
                "A cancelled local event cannot accept external updates.");
        }

        var updated = ApplyExternalToLocal(localEvent, external.Draft, now);
        SaveMapping(
            binding,
            mapping,
            updated.EventId,
            mapping.ExternalEventId,
            external.ETag,
            external.UpdatedAt,
            updated.Version,
            CalendarSyncSnapshot.Hash(external.Draft),
            mapping.ICalUid,
            localTombstone: null,
            externalTombstone: null,
            now);
        return updated;
    }
}
