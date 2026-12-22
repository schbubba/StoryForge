using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Explicitly imports one versioned sample into the active organization through
/// the normal validation, draft, publish and audit path. Conflict checks and
/// validation run for every definition before any write, and a later failure
/// rolls back definitions published earlier in the same import. Identical
/// published definitions are reused so repeated import creates no duplicate
/// versions.
/// </summary>
internal sealed class OperationsSampleImporter
{
    private readonly OperationsStore _store;
    private readonly OperationsAuditRecorder _audit;

    public OperationsSampleImporter(OperationsStore store, OperationsAuditRecorder audit)
    {
        _store = store;
        _audit = audit;
    }

    public DefinitionImportResultDto Import(
        OperationsScope scope,
        DefinitionSampleDto sample,
        HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(context);
        var now = DateTimeOffset.UtcNow;
        var operationPlans = sample.OperationTypes
            .Select(draft => PlanOperationType(scope.OrganizationId, draft))
            .ToArray();
        var recordPlans = sample.RecordTypes
            .Select(draft => PlanRecordType(scope.OrganizationId, draft))
            .ToArray();

        var undo = new List<Action>();
        var operationResults = new List<ImportedDefinitionDto>();
        var recordResults = new List<ImportedDefinitionDto>();
        try
        {
            foreach (var plan in operationPlans)
            {
                operationResults.Add(ImportOperationType(scope, plan, context, now, undo));
            }

            foreach (var plan in recordPlans)
            {
                recordResults.Add(ImportRecordType(scope, plan, context, now, undo));
            }
        }
        catch
        {
            for (var index = undo.Count - 1; index >= 0; index--)
            {
                undo[index]();
            }

            throw;
        }

        return new DefinitionImportResultDto(
            sample.SampleKey,
            sample.Version,
            operationResults,
            recordResults);
    }

    private OperationTypePlan PlanOperationType(
        string organizationId,
        OperationTypeDefinitionDraft draft)
    {
        var normalized = OperationsDefinitionValidator.NormalizeOperationType(draft);
        var latest = _store.GetOperationType(organizationId, normalized.TypeKey);
        var same = latest is not null && SameOperation(latest, normalized);
        if (same && latest!.State == OperationsDefinitionStates.Published)
        {
            return new OperationTypePlan(normalized, latest, Reused: true);
        }

        if (latest is not null && latest.State == OperationsDefinitionStates.Draft)
        {
            if (!same)
            {
                throw new OperationsConflictException(
                    "An identical draft definition is required before import can publish it.");
            }

            return new OperationTypePlan(normalized, latest, Reused: false);
        }

        return new OperationTypePlan(normalized, Existing: null, Reused: false);
    }

    private RecordTypePlan PlanRecordType(
        string organizationId,
        RecordTypeDefinitionDraft draft)
    {
        var normalized = OperationsDefinitionValidator.NormalizeRecordType(draft);
        var latest = _store.GetRecordType(organizationId, normalized.TypeKey);
        var same = latest is not null && SameRecord(latest, normalized);
        if (same && latest!.State == OperationsDefinitionStates.Published)
        {
            return new RecordTypePlan(normalized, latest, Reused: true);
        }

        if (latest is not null && latest.State == OperationsDefinitionStates.Draft)
        {
            if (!same)
            {
                throw new OperationsConflictException(
                    "An identical draft definition is required before import can publish it.");
            }

            return new RecordTypePlan(normalized, latest, Reused: false);
        }

        return new RecordTypePlan(normalized, Existing: null, Reused: false);
    }

    private ImportedDefinitionDto ImportOperationType(
        OperationsScope scope,
        OperationTypePlan plan,
        HttpContext context,
        DateTimeOffset now,
        List<Action> undo)
    {
        var organizationId = scope.OrganizationId;
        var draft = plan.Draft;
        if (plan.Reused)
        {
            return new ImportedDefinitionDto(
                plan.Existing!.TypeKey,
                plan.Existing.Version,
                plan.Existing.State,
                Reused: true);
        }

        var createdNew = plan.Existing is null;
        int version;
        DateTimeOffset previousUpdatedAt;
        DateTimeOffset? previousPublishedAt;
        DateTimeOffset? previousDisabledAt;
        if (plan.Existing is not null)
        {
            version = plan.Existing.Version;
            previousUpdatedAt = plan.Existing.UpdatedAt;
            previousPublishedAt = plan.Existing.PublishedAt;
            previousDisabledAt = plan.Existing.DisabledAt;
        }
        else
        {
            var created = _store.CreateOperationTypeDraft(organizationId, draft, now);
            version = created.Version;
            previousUpdatedAt = created.CreatedAt;
            previousPublishedAt = null;
            previousDisabledAt = null;
        }

        OperationTypeVersionRecord published;
        try
        {
            published = _store.PublishOperationType(organizationId, draft.TypeKey, version, now)
                ?? throw new InvalidOperationException(
                    "Sample operation type was not found after draft.");
        }
        catch
        {
            if (createdNew)
            {
                _store.DeleteDefinitionVersion(
                    organizationId,
                    OperationsDefinitionKinds.OperationType,
                    draft.TypeKey,
                    version);
            }

            throw;
        }

        void Rollback()
        {
            _store.RestoreDefinitionState(
                organizationId,
                OperationsDefinitionKinds.OperationType,
                draft.TypeKey,
                version,
                OperationsDefinitionStates.Draft,
                previousUpdatedAt,
                previousPublishedAt,
                previousDisabledAt);
            if (createdNew)
            {
                _store.DeleteDefinitionVersion(
                    organizationId,
                    OperationsDefinitionKinds.OperationType,
                    draft.TypeKey,
                    version);
            }
        }

        try
        {
            _audit.RecordMandatory(
                context,
                new OperationsAuditEvent(
                    OperationsAuditEvents.OperationsDefinitionPublished,
                    organizationId,
                    "publish",
                    "operations_definition",
                    $"{OperationsDefinitionKinds.OperationType}:{draft.TypeKey}",
                    new Dictionary<string, object?>
                    {
                        ["definitionKind"] = OperationsDefinitionKinds.OperationType,
                        ["typeKey"] = draft.TypeKey,
                        ["version"] = version,
                        ["state"] = OperationsDefinitionStates.Published,
                    }),
                rollback: Rollback);
        }
        catch
        {
            Rollback();
            throw;
        }

        undo.Add(Rollback);
        return new ImportedDefinitionDto(
            published.TypeKey,
            published.Version,
            published.State,
            Reused: false);
    }

    private ImportedDefinitionDto ImportRecordType(
        OperationsScope scope,
        RecordTypePlan plan,
        HttpContext context,
        DateTimeOffset now,
        List<Action> undo)
    {
        var organizationId = scope.OrganizationId;
        var draft = plan.Draft;
        if (plan.Reused)
        {
            return new ImportedDefinitionDto(
                plan.Existing!.TypeKey,
                plan.Existing.Version,
                plan.Existing.State,
                Reused: true);
        }

        var createdNew = plan.Existing is null;
        int version;
        DateTimeOffset previousUpdatedAt;
        DateTimeOffset? previousPublishedAt;
        DateTimeOffset? previousDisabledAt;
        if (plan.Existing is not null)
        {
            version = plan.Existing.Version;
            previousUpdatedAt = plan.Existing.UpdatedAt;
            previousPublishedAt = plan.Existing.PublishedAt;
            previousDisabledAt = plan.Existing.DisabledAt;
        }
        else
        {
            var created = _store.CreateRecordTypeDraft(organizationId, draft, now);
            version = created.Version;
            previousUpdatedAt = created.CreatedAt;
            previousPublishedAt = null;
            previousDisabledAt = null;
        }

        RecordTypeVersionRecord published;
        try
        {
            published = _store.PublishRecordType(organizationId, draft.TypeKey, version, now)
                ?? throw new InvalidOperationException(
                    "Sample record type was not found after draft.");
        }
        catch
        {
            if (createdNew)
            {
                _store.DeleteDefinitionVersion(
                    organizationId,
                    OperationsDefinitionKinds.RecordType,
                    draft.TypeKey,
                    version);
            }

            throw;
        }

        void Rollback()
        {
            _store.RestoreDefinitionState(
                organizationId,
                OperationsDefinitionKinds.RecordType,
                draft.TypeKey,
                version,
                OperationsDefinitionStates.Draft,
                previousUpdatedAt,
                previousPublishedAt,
                previousDisabledAt);
            if (createdNew)
            {
                _store.DeleteDefinitionVersion(
                    organizationId,
                    OperationsDefinitionKinds.RecordType,
                    draft.TypeKey,
                    version);
            }
        }

        try
        {
            _audit.RecordMandatory(
                context,
                new OperationsAuditEvent(
                    OperationsAuditEvents.OperationsDefinitionPublished,
                    organizationId,
                    "publish",
                    "operations_definition",
                    $"{OperationsDefinitionKinds.RecordType}:{draft.TypeKey}",
                    new Dictionary<string, object?>
                    {
                        ["definitionKind"] = OperationsDefinitionKinds.RecordType,
                        ["typeKey"] = draft.TypeKey,
                        ["version"] = version,
                        ["state"] = OperationsDefinitionStates.Published,
                    }),
                rollback: Rollback);
        }
        catch
        {
            Rollback();
            throw;
        }

        undo.Add(Rollback);
        return new ImportedDefinitionDto(
            published.TypeKey,
            published.Version,
            published.State,
            Reused: false);
    }

    private static bool SameOperation(
        OperationTypeVersionRecord existing,
        OperationTypeDefinitionDraft draft) =>
        string.Equals(existing.Label, draft.Label, StringComparison.Ordinal)
        && string.Equals(existing.Description, draft.Description, StringComparison.Ordinal)
        && string.Equals(
            JsonSerializer.Serialize(existing.Schema, OperationsJson.Options),
            JsonSerializer.Serialize(draft.Schema, OperationsJson.Options),
            StringComparison.Ordinal);

    private static bool SameRecord(
        RecordTypeVersionRecord existing,
        RecordTypeDefinitionDraft draft) =>
        string.Equals(existing.Label, draft.Label, StringComparison.Ordinal)
        && string.Equals(existing.Description, draft.Description, StringComparison.Ordinal)
        && string.Equals(
            JsonSerializer.Serialize(existing.Schema, OperationsJson.Options),
            JsonSerializer.Serialize(draft.Schema, OperationsJson.Options),
            StringComparison.Ordinal);

    private sealed record OperationTypePlan(
        OperationTypeDefinitionDraft Draft,
        OperationTypeVersionRecord? Existing,
        bool Reused);

    private sealed record RecordTypePlan(
        RecordTypeDefinitionDraft Draft,
        RecordTypeVersionRecord? Existing,
        bool Reused);
}
