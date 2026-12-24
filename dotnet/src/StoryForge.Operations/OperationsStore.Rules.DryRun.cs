using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private Dictionary<string, JsonElement> BuildRuleSampleState(
        string organizationId,
        RuleSampleEvent sample)
    {
        var state = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        void Put(string path, object? value)
        {
            if (value is null)
            {
                return;
            }

            state[path] = JsonSerializer.SerializeToElement(value, OperationsJson.Options);
        }

        void PutOperation(string? operationId)
        {
            if (string.IsNullOrWhiteSpace(operationId))
            {
                return;
            }

            var operation = GetOperation(organizationId, operationId);
            if (operation is null)
            {
                return;
            }

            Put("operation.id", operation.OperationId);
            Put("operation.operationTypeKey", operation.OperationTypeKey);
            Put("operation.typeVersion", operation.OperationTypeVersion);
            Put("operation.state", operation.State);
            Put("operation.priority", operation.Priority);
            Put("operation.coordinatorUserId", operation.CoordinatorUserId);
        }

        void PutWorkItem(string? workItemId)
        {
            if (string.IsNullOrWhiteSpace(workItemId))
            {
                return;
            }

            var workItem = GetWorkItem(organizationId, workItemId);
            if (workItem is null)
            {
                return;
            }

            Put("work_item.id", workItem.WorkItemId);
            Put("work_item.kind", workItem.Kind);
            Put("work_item.status", workItem.Status);
            Put("work_item.priority", workItem.Priority);
            Put("work_item.operationId", workItem.OperationId);
            Put("work_item.queueId", workItem.QueueId);
            Put("work_item.assigneeType", workItem.AssigneeType);
            Put("work_item.assigneeId", workItem.AssigneeId);
            Put("work_item.dueAt", workItem.DueAt?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Put("work_item.version", workItem.Version);
            PutOperation(workItem.OperationId);
        }

        void PutCommitment(string? operationId, string? commitmentId)
        {
            if (string.IsNullOrWhiteSpace(operationId)
                || string.IsNullOrWhiteSpace(commitmentId))
            {
                return;
            }

            var commitment = GetCommitment(organizationId, operationId, commitmentId);
            if (commitment is null)
            {
                return;
            }

            Put("commitment.id", commitment.CommitmentId);
            Put("commitment.kind", commitment.Kind);
            Put("commitment.state", commitment.State);
            Put("commitment.operationId", commitment.OperationId);
            Put("commitment.dueAt", commitment.DueAt?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Put("commitment.serviceWindowStart", commitment.ServiceWindowStart?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Put("commitment.serviceWindowEnd", commitment.ServiceWindowEnd?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            Put("commitment.timeZone", commitment.TimeZone);
            Put("commitment.responsiblePartyId", commitment.ResponsiblePartyId);
            PutOperation(commitment.OperationId);
        }

        void PutDecision(string? workItemId, string? decisionId)
        {
            if (string.IsNullOrWhiteSpace(workItemId)
                || string.IsNullOrWhiteSpace(decisionId))
            {
                return;
            }

            var decision = GetWorkItemDecision(organizationId, workItemId, decisionId);
            if (decision is null)
            {
                return;
            }

            Put("decision.id", decision.DecisionId);
            Put("decision.workItemId", decision.WorkItemId);
            Put("decision.status", decision.Status);
            Put("decision.outcome", decision.Outcome);
            PutWorkItem(decision.WorkItemId);
        }

        void PutRecord(string? operationId, string? recordId)
        {
            if (string.IsNullOrWhiteSpace(operationId)
                || string.IsNullOrWhiteSpace(recordId))
            {
                return;
            }

            var snapshot = GetRecord(organizationId, operationId, recordId);
            if (snapshot is null)
            {
                return;
            }

            var record = snapshot.Record;
            Put("record.id", record.RecordId);
            Put("record.recordTypeKey", record.RecordTypeKey);
            Put("record.typeVersion", record.RecordTypeVersion);
            Put("record.state", record.State);
            Put("record.ownerUserId", record.OwnerUserId);
            PutOperation(operationId);
            try
            {
                using var document = JsonDocument.Parse(record.FieldsJson);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return;
                }

                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    {
                        state[$"record.fields.{property.Name}"] = property.Value.Clone();
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        string? PayloadString(string key)
        {
            if (sample.Payload is not { } payload
                || payload.ValueKind != JsonValueKind.Object
                || !payload.TryGetProperty(key, out var value)
                || value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return value.GetString();
        }

        var payloadOperationId = PayloadString("operationId");
        switch (sample.SubjectType)
        {
            case "operation":
                PutOperation(sample.SubjectId);
                break;
            case "work_item":
                PutWorkItem(sample.SubjectId);
                break;
            case "commitment":
                PutCommitment(payloadOperationId, sample.SubjectId);
                break;
            case "record":
                PutRecord(payloadOperationId, sample.SubjectId);
                break;
            case "decision":
                PutDecision(PayloadString("workItemId"), sample.SubjectId);
                break;
        }

        PutOperation(payloadOperationId);
        PutWorkItem(PayloadString("workItemId"));
        PutDecision(PayloadString("workItemId"), PayloadString("decisionId"));
        PutCommitment(payloadOperationId, PayloadString("commitmentId"));
        PutRecord(payloadOperationId, PayloadString("recordId"));
        return state;
    }

}
