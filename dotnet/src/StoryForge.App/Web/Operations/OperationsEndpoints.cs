using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Operations API registration. Every route has an entry in the central RBAC
/// route map; handlers resolve the active organization from the caller.
/// </summary>
internal static partial class OperationsEndpoints
{
    public const string RoutePrefix = "/api/operations";

    public static RouteGroupBuilder Map(
        WebApplication app,
        OperationsStore store,
        RbacService rbac,
        ProjectStore projects,
        WorkflowRunStore runs,
        AuditTrail? audit,
        IHostRunStarter? hostRunStarter = null,
        OperationsOutboxDispatcher? outboxDispatcher = null,
        WorkflowCatalog? workflowCatalog = null,
        OperationsIntegrationService? integrationService = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(runs);
        var group = app.MapGroup(RoutePrefix);
        var auditRecorder = new OperationsAuditRecorder(audit);
        var resolver = new OperationsReferenceResolver(projects, runs, rbac, store);
        var catalog = new OperationsSampleCatalog();
        var importer = new OperationsSampleImporter(store, auditRecorder);
        MapDefinitions(group, store, rbac, auditRecorder, catalog, importer);
        MapOperations(app, group, store, rbac, auditRecorder, resolver);
        MapRecords(group, store, rbac, auditRecorder);
        MapParties(group, store, rbac, auditRecorder);
        MapCommitments(group, store, rbac, auditRecorder);
        MapWork(group, store, rbac, auditRecorder);
        MapCalendars(group, store, rbac, auditRecorder);
        MapResources(group, store, rbac, auditRecorder);
        MapViews(group, store, rbac);
        MapPhase7(group, store, rbac, auditRecorder);
        MapEvents(group, store, rbac);
        MapLinks(group, store, rbac, auditRecorder, resolver);
        MapEvidence(group, store, rbac, resolver);
        MapWorkItemRuns(group, store, rbac, auditRecorder, outboxDispatcher);
        MapOperationRuns(group, store, rbac);
        MapRules(group, store, rbac, auditRecorder, resolver, workflowCatalog);
        MapTriggerRuntime(group, store, rbac, auditRecorder);
        MapRuleRuns(group, store, rbac, auditRecorder);
        MapRuleFailures(group, store, rbac);
        integrationService ??= new OperationsIntegrationService(
            store,
            auditRecorder,
            [
                new WebhookIntegrationAdapter(kind: IntegrationAdapterKinds.Webhook),
                new WebhookIntegrationAdapter(kind: IntegrationAdapterKinds.SignedWebhook),
            ]);
        MapIntegrations(group, store, rbac, auditRecorder, integrationService);
        if (hostRunStarter is not null)
        {
            MapRunStart(group, store, rbac, auditRecorder, hostRunStarter);
        }

        return group;
    }
}
