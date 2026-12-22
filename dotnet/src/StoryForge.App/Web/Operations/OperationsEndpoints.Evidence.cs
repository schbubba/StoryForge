using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal sealed record ArtifactEvidenceDto(
    string LinkId,
    string? OperationId,
    string SourceType,
    string SourceId,
    string Relation,
    string ArtifactId,
    int? Version,
    string Status,
    string? ProjectId,
    string? ArtifactType,
    string? MediaType,
    long? ByteLength,
    string? RunId,
    string? StepId,
    DateTimeOffset? CreatedAt,
    string? ContentUrl);

internal sealed record ArtifactEvidenceResponseDto(
    IReadOnlyList<ArtifactEvidenceDto> Items,
    DateTimeOffset AsOf);

/// <summary>
/// Read-only artifact evidence and work-item timeline routes. Evidence resolves
/// references through existing project visibility checks and never copies or
/// changes artifact content.
/// </summary>
internal static partial class OperationsEndpoints
{
    private const string EvidenceAvailable = "available";
    private const string EvidenceUnavailable = "unavailable";

    private static void MapEvidence(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsReferenceResolver resolver)
    {
        group.MapGet("/work-items/{workItemId}/evidence", (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var workItem = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (workItem is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var preferredProjects = store
                    .ListWorkItemLinks(scope.OrganizationId, workItemId)
                    .Where(link => link.TargetType == "project"
                        && link.Relation == "project_context")
                    .Select(link => link.TargetId)
                    .ToList();
                if (workItem.OperationId is not null)
                {
                    preferredProjects.AddRange(store
                        .ListOperationLinks(scope.OrganizationId, workItem.OperationId)
                        .Where(link => link.SourceType == "operation"
                            && link.TargetType == "project"
                            && link.Relation == "project_context")
                        .Select(link => link.TargetId));
                }

                return OperationsEndpointSupport.Json(EvidenceResponse(
                    scope,
                    resolver,
                    store.ListWorkItemArtifactLinks(scope.OrganizationId, workItemId),
                    preferredProjects));
            });
        });

        group.MapGet("/{operationId}/evidence", (string operationId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (store.GetOperation(scope.OrganizationId, operationId) is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                var preferredProjects = store
                    .ListOperationLinks(scope.OrganizationId, operationId)
                    .Where(link => link.SourceType == "operation"
                        && link.TargetType == "project"
                        && link.Relation == "project_context")
                    .Select(link => link.TargetId)
                    .ToArray();
                return OperationsEndpointSupport.Json(EvidenceResponse(
                    scope,
                    resolver,
                    store.ListOperationArtifactLinks(scope.OrganizationId, operationId),
                    preferredProjects));
            });
        });

        group.MapGet("/work-items/{workItemId}/timeline",
            (string workItemId, HttpContext context) =>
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

                return OperationsEndpointSupport.Json(new
                {
                    items = store.ListWorkItemTimeline(scope.OrganizationId, workItemId)
                        .Select(OperationsDtoMapper.Timeline)
                        .ToArray(),
                });
            });
        });
    }

    private static ArtifactEvidenceResponseDto EvidenceResponse(
        OperationsScope scope,
        OperationsReferenceResolver resolver,
        IReadOnlyList<OperationLinkRecord> links,
        IReadOnlyList<string> preferredProjectIds) =>
        new(
            links.Select(link => MapEvidence(
                scope,
                resolver,
                link,
                preferredProjectIds)).ToArray(),
            DateTimeOffset.UtcNow);

    private static ArtifactEvidenceDto MapEvidence(
        OperationsScope scope,
        OperationsReferenceResolver resolver,
        OperationLinkRecord link,
        IReadOnlyList<string> preferredProjectIds)
    {
        var artifact = resolver.ResolveArtifact(
            scope,
            link.TargetId,
            link.TargetVersion,
            preferredProjectIds);
        if (artifact is null)
        {
            return new ArtifactEvidenceDto(
                link.LinkId,
                link.OperationId,
                link.SourceType,
                link.SourceId,
                link.Relation,
                link.TargetId,
                link.TargetVersion,
                EvidenceUnavailable,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null);
        }

        return new ArtifactEvidenceDto(
            link.LinkId,
            link.OperationId,
            link.SourceType,
            link.SourceId,
            link.Relation,
            artifact.ArtifactId,
            artifact.Version,
            EvidenceAvailable,
            artifact.ProjectId,
            artifact.ArtifactType,
            artifact.MediaType,
            artifact.ByteLength,
            artifact.RunId,
            artifact.StepId,
            artifact.CreatedAt,
            $"/api/artifacts/{Uri.EscapeDataString(artifact.ArtifactId)}/versions/{artifact.Version}/content?projectId={Uri.EscapeDataString(artifact.ProjectId)}");
    }
}
