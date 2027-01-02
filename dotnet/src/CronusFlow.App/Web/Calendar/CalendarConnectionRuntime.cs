using System.Text.Json;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Calendar;
using CronusFlow.Calendar.Audit;

namespace CronusFlow.App.Web.Calendar;

/// <summary>
/// Shared runtime for Google Calendar connections, vault access, outbox
/// enqueue hooks and provider dispatch. It never logs tokens, authorization
/// codes or event content.
/// </summary>
internal sealed class CalendarConnectionRuntime
{
    private static readonly JsonSerializerOptions SecretJson = new(JsonSerializerDefaults.Web);

    public CalendarConnectionRuntime(
        ICalendarStore store,
        RbacService rbac,
        AuditTrail? auditTrail,
        CalendarGoogleOptions options,
        HttpClient? httpClient = null,
        CalendarOAuthStateStore? oauthStates = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(options);
        Store = store;
        Rbac = rbac;
        AuditTrail = auditTrail;
        Options = options;
        Policy = new CalendarAccessPolicy(rbac, store);
        Audit = new CalendarAuditRecorder(auditTrail);
        Provider = options.Provider
            ?? (options.UseFakeProvider
                ? new FakeGoogleCalendarProvider()
                : new GoogleCalendarProvider(
                    httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
                    options));
        Vault = options.Vault ?? new UnavailableCalendarSecretVault();
        OAuthStates = oauthStates ?? new CalendarOAuthStateStore();
    }

    public ICalendarStore Store { get; }

    public RbacService Rbac { get; }

    public AuditTrail? AuditTrail { get; }

    public CalendarGoogleOptions Options { get; }

    public CalendarAccessPolicy Policy { get; }

    public CalendarAuditRecorder Audit { get; }

    public ICalendarProvider Provider { get; }

    public ICalendarSecretVault Vault { get; }

    public CalendarOAuthStateStore OAuthStates { get; }

    public bool IsGoogleConfigured => Options.IsConfigured;

    public bool TwoWayEnabled => Options.TwoWayEnabled;

    public bool CanViewConnection(CalendarScopeContext scope, CalendarConnectionRecord connection)
    {
        if (!string.Equals(
                connection.OrganizationId,
                scope.OrganizationId,
                StringComparison.Ordinal))
        {
            return false;
        }

        if (HasOrganizationPermission(scope, RbacPermissions.CalendarConnectionsManage))
        {
            return true;
        }

        return connection.OwnerType == CalendarConnectionOwnerType.User
            && string.Equals(
                connection.OwnerUserId,
                scope.Principal.Id,
                StringComparison.Ordinal)
            && HasOrganizationPermission(scope, RbacPermissions.CalendarWrite);
    }

    public bool CanManageConnection(CalendarScopeContext scope, CalendarConnectionRecord connection)
    {
        if (!string.Equals(
                connection.OrganizationId,
                scope.OrganizationId,
                StringComparison.Ordinal))
        {
            return false;
        }

        if (connection.OwnerType == CalendarConnectionOwnerType.Organization)
        {
            return HasOrganizationPermission(scope, RbacPermissions.CalendarConnectionsManage);
        }

        return string.Equals(
                connection.OwnerUserId,
                scope.Principal.Id,
                StringComparison.Ordinal)
            && HasOrganizationPermission(scope, RbacPermissions.CalendarWrite);
    }

    public bool CanDisableConnection(CalendarScopeContext scope, CalendarConnectionRecord connection) =>
        CanManageConnection(scope, connection)
        || HasOrganizationPermission(scope, RbacPermissions.CalendarConnectionsManage);

    public bool HasOrganizationPermission(CalendarScopeContext scope, string permission) =>
        Rbac.HasOrganizationPermission(
            scope.Principal,
            scope.OrganizationId,
            permission);

    public async Task<string> StoreSecretAsync(
        CalendarConnectionRecord connection,
        CalendarOAuthSecret secret,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var json = JsonSerializer.Serialize(secret, SecretJson);
        try
        {
            return await Vault
                .StoreAsync(
                    connection.OrganizationId,
                    connection.ConnectionId,
                    json,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (CalendarVaultException exception)
        {
            throw new CalendarVaultException(exception.Message);
        }
    }

    public async Task<CalendarOAuthSecret> ResolveSecretAsync(
        CalendarConnectionRecord connection,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(connection.SecretReference))
        {
            throw new CalendarVaultException("The connection has no vault reference.");
        }

        string? value;
        try
        {
            value = await Vault
                .ResolveAsync(connection.SecretReference, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (CalendarVaultException exception)
        {
            throw new CalendarVaultException(exception.Message);
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new CalendarVaultException("The credential vault has no connection secret.");
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<CalendarOAuthSecret>(value, SecretJson);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.AccessToken))
            {
                throw new CalendarVaultException("The connection secret is invalid.");
            }

            return parsed;
        }
        catch (JsonException)
        {
            throw new CalendarVaultException("The connection secret is invalid.");
        }
    }

    public async Task<CalendarOAuthSecret> ResolveAccessTokenAsync(
        CalendarConnectionRecord connection,
        CancellationToken cancellationToken,
        bool forceRefresh = false)
    {
        var secret = await ResolveSecretAsync(connection, cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        if (!forceRefresh
            && secret.ExpiresAt is { } expires
            && expires > now.AddMinutes(2))
        {
            return secret;
        }

        if (string.IsNullOrWhiteSpace(secret.RefreshToken))
        {
            throw new ProviderAuthException("missing_refresh_token");
        }

        ProviderToken refreshed;
        try
        {
            refreshed = await Provider
                .RefreshAccessTokenAsync(secret.RefreshToken, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderTransientException)
        {
            throw;
        }

        ValidateGrantedScopes(refreshed.Scopes);
        var updated = new CalendarOAuthSecret(
            refreshed.AccessToken,
            refreshed.RefreshToken ?? secret.RefreshToken,
            refreshed.ExpiresAt);
        try
        {
            await StoreSecretAsync(connection, updated, cancellationToken).ConfigureAwait(false);
        }
        catch (CalendarVaultException exception)
        {
            throw new ProviderAuthException("vault_unavailable")
            {
                Data = { ["detail"] = exception.Message },
            };
        }

        return updated;
    }

    public static void ValidateGrantedScopes(IReadOnlyList<string> scopes)
    {
        var required = CalendarGoogleOptions.NarrowScope;
        if (scopes is null
            || !scopes.Contains(required, StringComparer.Ordinal)
            || scopes.Any(scope => !string.Equals(scope, required, StringComparison.Ordinal)))
        {
            throw new ProviderScopeException("scope_not_approved");
        }
    }

    public int EnqueueEvent(CalendarEventRecord calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        if (calendarEvent.Status == CalendarEventStatus.Cancelled)
        {
            // Cancelled tombstones still enqueue deletes for mapped events.
        }

        var bindings = Store.ListBindings(
            calendarEvent.OrganizationId,
            calendarEvent.CalendarId,
            limit: 50);
        if (bindings.Count == 0)
        {
            return 0;
        }

        var enqueued = 0;
        foreach (var binding in bindings)
        {
            if (binding.Status != CalendarSyncBindingStatus.Active)
            {
                continue;
            }

            var connection = Store.GetConnection(
                calendarEvent.OrganizationId,
                binding.ConnectionId);
            if (connection is not { Status: CalendarConnectionStatus.Connected })
            {
                continue;
            }

            if (!CalendarSyncSnapshot.IsSyncable(calendarEvent))
            {
                // Recurring and attendee events are visibly skipped; no outbox
                // row is created so the provider never receives unsupported
                // payloads.
                continue;
            }

            var operation = calendarEvent.Status == CalendarEventStatus.Cancelled
                ? CalendarSyncOutboxOperation.Delete
                : CalendarSyncOutboxOperation.Upsert;
            var now = DateTimeOffset.UtcNow;
            var key = $"{binding.BindingId}:{calendarEvent.EventId}:{calendarEvent.Version}:{operation.ToString().ToLowerInvariant()}";
            var existing = Store.ListOutbox(calendarEvent.OrganizationId, null, 500)
                .Any(item =>
                    string.Equals(item.BindingId, binding.BindingId, StringComparison.Ordinal)
                    && string.Equals(item.IdempotencyKey, key, StringComparison.Ordinal));
            if (existing)
            {
                continue;
            }

            var mapping = Store.GetMappingForEvent(
                calendarEvent.OrganizationId,
                binding.BindingId,
                calendarEvent.EventId);
            Store.EnqueueOutbox(new CalendarSyncOutboxRecord(
                CalendarIds.NewSyncOutbox(),
                calendarEvent.OrganizationId,
                binding.ConnectionId,
                binding.BindingId,
                calendarEvent.EventId,
                calendarEvent.Version,
                operation,
                key,
                CalendarSyncOutboxStatus.Pending,
                Attempts: 0,
                LeaseOwner: null,
                LeaseExpiresAt: null,
                NextAttemptAt: now,
                LastErrorCode: null,
                ExternalEventId: mapping?.ExternalEventId,
                CreatedAt: now,
                UpdatedAt: now,
                CompletedAt: null));
            enqueued++;
        }

        return enqueued;
    }

    public int EnqueueForBinding(
        CalendarSyncBindingRecord binding,
        DateTimeOffset now,
        ICollection<CalendarSyncSkippedDto>? skipped = null)
    {
        var connection = Store.GetConnection(binding.OrganizationId, binding.ConnectionId);
        if (connection is not { Status: CalendarConnectionStatus.Connected }
            || binding.Status != CalendarSyncBindingStatus.Active)
        {
            return 0;
        }

        var range = Store.QueryEventsForRange(
            binding.OrganizationId,
            [binding.CalendarId],
            now.AddYears(-2),
            now.AddYears(10),
            includeCancelled: true,
            limit: 500);
        var enqueued = 0;
        foreach (var calendarEvent in range.Events)
        {
            if (!CalendarSyncSnapshot.IsSyncable(calendarEvent))
            {
                if (calendarEvent.Status != CalendarEventStatus.Cancelled)
                {
                    skipped?.Add(new CalendarSyncSkippedDto(
                        calendarEvent.EventId,
                        binding.BindingId,
                        CalendarSyncSnapshot.SkipReason(calendarEvent)));
                }

                continue;
            }

            if (calendarEvent.Status == CalendarEventStatus.Cancelled
                && calendarEvent.CancelledAt is null)
            {
                continue;
            }

            enqueued += EnqueueEventForBinding(binding, calendarEvent, now);
        }

        return enqueued;
    }

    public int EnqueueEventForBinding(
        CalendarSyncBindingRecord binding,
        CalendarEventRecord calendarEvent,
        DateTimeOffset now,
        string? idempotencySuffix = null)
    {
        var mapping = Store.GetMappingForEvent(
            binding.OrganizationId,
            binding.BindingId,
            calendarEvent.EventId);
        if (mapping is not null
            && mapping.LastSyncedLocalVersion == calendarEvent.Version
            && string.Equals(
                mapping.LastSyncedHash,
                CalendarSyncSnapshot.Hash(calendarEvent),
                StringComparison.Ordinal))
        {
            // The provider already reflects this local revision (for example an
            // inbound-applied change). Do not echo it back as a new outbox row.
            return 0;
        }

        var operation = calendarEvent.Status == CalendarEventStatus.Cancelled
            ? CalendarSyncOutboxOperation.Delete
            : CalendarSyncOutboxOperation.Upsert;
        var key = $"{binding.BindingId}:{calendarEvent.EventId}:{calendarEvent.Version}:{operation.ToString().ToLowerInvariant()}";
        if (!string.IsNullOrWhiteSpace(idempotencySuffix))
        {
            key += ":" + idempotencySuffix;
        }

        if (Store.ListOutbox(binding.OrganizationId, null, 500).Any(item =>
                string.Equals(item.BindingId, binding.BindingId, StringComparison.Ordinal)
                && string.Equals(item.IdempotencyKey, key, StringComparison.Ordinal)))
        {
            return 0;
        }
        Store.EnqueueOutbox(new CalendarSyncOutboxRecord(
            CalendarIds.NewSyncOutbox(),
            binding.OrganizationId,
            binding.ConnectionId,
            binding.BindingId,
            calendarEvent.EventId,
            calendarEvent.Version,
            operation,
            key,
            CalendarSyncOutboxStatus.Pending,
            Attempts: 0,
            LeaseOwner: null,
            LeaseExpiresAt: null,
            NextAttemptAt: now,
            LastErrorCode: null,
            ExternalEventId: mapping?.ExternalEventId,
            CreatedAt: now,
            UpdatedAt: now,
            CompletedAt: null));
        return 1;
    }

    public void RecordConnectionChangedBackground(
        CalendarConnectionRecord connection,
        IReadOnlyList<string> changedFields,
        string status,
        string? bindingId = null,
        string? calendarId = null)
    {
        Audit.RecordMandatoryBackground(
            new CalendarAuditEvent(
                CalendarAuditEvents.ConnectionChanged,
                connection.OrganizationId,
                "update",
                "calendar_connection",
                connection.ConnectionId,
                new Dictionary<string, object?>
                {
                    ["connectionId"] = connection.ConnectionId,
                    ["changedFields"] = changedFields.ToArray(),
                    ["status"] = status,
                    ["version"] = connection.Version,
                    ["bindingId"] = bindingId,
                    ["calendarId"] = calendarId,
                }),
            actorServiceIdentityId: null,
            requestId: "calendar-sync-worker");
    }

    public void RecordSyncDisabledBackground(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        string reasonCode,
        string? eventId = null)
    {
        Audit.RecordMandatoryBackground(
            new CalendarAuditEvent(
                CalendarAuditEvents.SyncDisabled,
                connection.OrganizationId,
                "disable",
                "calendar_sync_binding",
                binding.BindingId,
                new Dictionary<string, object?>
                {
                    ["connectionId"] = connection.ConnectionId,
                    ["bindingId"] = binding.BindingId,
                    ["reasonCode"] = reasonCode,
                    ["eventId"] = eventId,
                }),
            actorServiceIdentityId: null,
            requestId: "calendar-sync-worker");
    }

    public IReadOnlyList<CalendarSyncBindingRecord> DisableBindingsForConnection(
        CalendarConnectionRecord connection,
        DateTimeOffset now,
        string reasonCode)
    {
        var disabled = new List<CalendarSyncBindingRecord>();
        foreach (var binding in Store.ListBindingsForConnection(
                     connection.OrganizationId,
                     connection.ConnectionId))
        {
            if (binding.Status == CalendarSyncBindingStatus.Disabled)
            {
                continue;
            }

            var updated = Store.UpdateBinding(
                binding with
                {
                    Status = CalendarSyncBindingStatus.Disabled,
                    LastErrorCode = reasonCode,
                },
                binding.Version,
                now);
            disabled.Add(updated);
        }

        return disabled;
    }
}

internal sealed record CalendarSyncSkippedDto(
    string EventId,
    string BindingId,
    string ReasonCode);
