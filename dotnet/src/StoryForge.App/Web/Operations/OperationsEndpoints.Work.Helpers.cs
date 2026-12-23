using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static IResult ListDecisions(
        HttpContext context,
        string workItemId,
        OperationsStore store,
        RbacService rbac)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsRead,
                out var scope, out var error))
        {
            return error!;
        }

        return OperationsEndpointSupport.Execute(context, () =>
        {
            if (store.GetWorkItem(scope.OrganizationId, workItemId) is null)
            {
                return OperationsProblems.NotFound(context, "work_item", workItemId);
            }

            var status = context.Request.Query["status"].ToString();
            var items = store.ListWorkItemDecisions(
                    scope.OrganizationId,
                    workItemId,
                    string.IsNullOrWhiteSpace(status) ? null : status)
                .Select(OperationsWorkDtoMapper.Decision)
                .ToArray();
            return OperationsEndpointSupport.Json(new { items });
        });
    }

    private static WorkItemDto ToWorkItemDto(
        OperationsStore store,
        OperationsScope scope,
        WorkItemRecord record) =>
        OperationsWorkDtoMapper.WorkItem(
            record,
            store.ListWorkItemDependencies(scope.OrganizationId, record.WorkItemId),
            store.GetWorkItemCompletionReadiness(scope.OrganizationId, record.WorkItemId));

    private static IResult? ValidateAssignee(
        HttpContext context,
        RbacService rbac,
        OperationsStore store,
        OperationsScope scope,
        string? assigneeType,
        string? assigneeId)
    {
        var type = assigneeType?.Trim().ToLowerInvariant() ?? string.Empty;
        var id = assigneeId?.Trim() ?? string.Empty;
        if (!WorkItemAssigneeTypes.IsValid(type))
        {
            throw new OperationsValidationException(
                "assigneeType must be person, team or queue.");
        }

        if (id.Length == 0)
        {
            throw new OperationsValidationException("assigneeId is required.");
        }

        switch (type)
        {
            case WorkItemAssigneeTypes.Person:
                RequireActiveMember(rbac, scope, id, "assigneeId");
                return null;
            case WorkItemAssigneeTypes.Team:
                if (store.GetTeam(scope.OrganizationId, id) is null)
                {
                    return OperationsProblems.NotFound(context, "team", id);
                }

                return null;
            default:
                if (store.GetQueue(scope.OrganizationId, id) is null)
                {
                    return OperationsProblems.NotFound(context, "queue", id);
                }

                return null;
        }
    }

    private static void ValidateMemberUsers(
        RbacService rbac,
        OperationsScope scope,
        IReadOnlyList<string>? userIds)
    {
        if (userIds is null)
        {
            return;
        }

        foreach (var userId in userIds)
        {
            RequireActiveMember(rbac, scope, userId, "memberUserIds");
        }
    }

    private static void RequireActiveMember(
        RbacService rbac,
        OperationsScope scope,
        string userId,
        string field)
    {
        var member = rbac.Store.GetOrganizationMembers(scope.OrganizationId)
            .FirstOrDefault(item =>
                string.Equals(item.UserId, userId, StringComparison.Ordinal));
        if (member is null
            || !string.Equals(member.Status, "active", StringComparison.Ordinal))
        {
            throw new OperationsValidationException(
                $"{field} must reference an active member of the organization.");
        }
    }

    private static IReadOnlyList<string>? OptionalStringList(
        JsonElement body,
        string name,
        out bool specified)
    {
        specified = false;
        if (!body.TryGetProperty(name, out var value))
        {
            return null;
        }

        specified = true;
        if (value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new OperationsValidationException(
                $"{name} must be an array of strings.");
        }

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new OperationsValidationException(
                    $"{name} must be an array of strings.");
            }

            items.Add(item.GetString() ?? string.Empty);
        }

        return items;
    }

    private static string? PatchNullableIdentifier(
        JsonElement body,
        string name,
        out bool specified)
    {
        specified = false;
        if (!body.TryGetProperty(name, out var value))
        {
            return null;
        }

        specified = true;
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new OperationsValidationException(
                $"{name} must be a string or null.");
        }

        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static bool TryPatchDateTime(
        JsonElement body,
        string name,
        out DateTimeOffset? value)
    {
        value = null;
        if (!body.TryGetProperty(name, out var element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw new OperationsValidationException($"{name} must be a string or null.");
        }

        var text = element.GetString();
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            throw new OperationsValidationException(
                $"{name} must be an ISO 8601 timestamp.");
        }

        value = parsed.ToUniversalTime();
        return true;
    }

    private static IResult? CheckWorkItemIfMatch(
        HttpContext context,
        OperationsStore store,
        OperationsScope scope,
        WorkItemRecord current,
        out int? expectedVersion)
    {
        expectedVersion = null;
        var header = context.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        var currentTag = OperationsEndpointSupport.WorkItemEtag(
            current.WorkItemId,
            current.Version);
        var candidates = header.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Select(value => value.StartsWith("W/", StringComparison.Ordinal)
                ? value[2..].Trim()
                : value);
        if (!candidates.Any(value => value == "*" || string.Equals(value, currentTag, StringComparison.Ordinal)))
        {
            return OperationsProblems.PreconditionFailedWithCurrent(
                context,
                ToWorkItemDto(store, scope, current));
        }

        expectedVersion = current.Version;
        return null;
    }

    private static IResult ExecuteWorkItem(
        HttpContext context,
        OperationsStore store,
        OperationsScope scope,
        string workItemId,
        Func<IResult> action) =>
        OperationsEndpointSupport.Execute(
            context,
            action,
            exception =>
            {
                var current = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (current is null)
                {
                    return null;
                }

                var dto = ToWorkItemDto(store, scope, current);
                return exception is OperationsPreconditionFailedException
                    ? OperationsProblems.PreconditionFailedWithCurrent(context, dto)
                    : OperationsProblems.ConflictWithCurrent(context, exception.Message, dto);
            });

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static long? ParseQueryCursor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!long.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed)
            || parsed < 0)
        {
            throw new OperationsValidationException(
                "cursor must be a non-negative integer sequence.");
        }

        return parsed;
    }

    private static int ParseQueryInt(string? value, int defaultValue, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new OperationsValidationException($"{name} must be an integer.");
        }

        return parsed;
    }

    private static DateTimeOffset? ParseQueryDate(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            throw new OperationsValidationException($"{name} must be an ISO 8601 timestamp.");
        }

        return parsed.ToUniversalTime();
    }
}
