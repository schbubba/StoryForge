using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace StoryForge.App.Security;

/// <summary>The human, agent or service that initiated a proxied runtime action.</summary>
internal sealed record DelegatedHostActor(string Type, string? Id, string Name);

/// <summary>
/// Carries the current host request actor across async calls so runtime admin
/// clients can include it as advisory delegation metadata. The header is only
/// sent over the authenticated runtime transport and never contains a token.
/// </summary>
internal static class HostDelegationContext
{
    private static readonly AsyncLocal<DelegatedHostActor?> CurrentValue = new();

    public static DelegatedHostActor? Current => CurrentValue.Value;

    public static DelegatedHostActor? FromContext(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var identity = context.Items["storivara.identity"] as AuthIdentity;
        if (identity is null)
        {
            return null;
        }

        var isAgent = !string.IsNullOrWhiteSpace(identity.AgentId);
        var type = isAgent
            ? "agent"
            : string.Equals(
                identity.PrincipalType,
                RbacPrincipal.ServiceType,
                StringComparison.Ordinal)
                ? "service"
                : "human";
        var id = isAgent
            ? identity.AgentId
            : type == "service"
                ? identity.ServiceIdentityId ?? identity.UserId
                : identity.UserId;
        var name = string.IsNullOrWhiteSpace(identity.DisplayName)
            ? identity.Actor
            : identity.DisplayName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return new DelegatedHostActor(
            type,
            string.IsNullOrWhiteSpace(id) ? null : id,
            name);
    }

    public static IDisposable Use(HttpContext context)
    {
        var previous = CurrentValue.Value;
        CurrentValue.Value = FromContext(context);
        return new Scope(previous);
    }

    public static string? Encode(DelegatedHostActor? actor)
    {
        if (actor is null)
        {
            return null;
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = actor.Type,
            id = actor.Id,
            name = actor.Name,
        });
        return Convert.ToBase64String(payload)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private sealed class Scope : IDisposable
    {
        private readonly DelegatedHostActor? _previous;
        private bool _disposed;

        public Scope(DelegatedHostActor? previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CurrentValue.Value = _previous;
        }
    }
}
