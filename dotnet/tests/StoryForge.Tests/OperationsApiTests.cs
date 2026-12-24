using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Organizations;

namespace StoryForge.Tests;

/// <summary>Host API tests for the P1.2 operations routes.</summary>
public sealed class OperationsApiTests
{
    [Fact]
    public async Task Host_operations_api_supports_definitions_operations_records_links_commitments_and_audit()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        using (var samplesResponse = await client.GetAsync("/api/operations/definition-samples"))
        {
            Assert.Equal(HttpStatusCode.OK, samplesResponse.StatusCode);
            using var samples = JsonDocument.Parse(await samplesResponse.Content.ReadAsStringAsync());
            var items = samples.RootElement.GetProperty("samples");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal("professional-services", items[0].GetProperty("sampleKey").GetString());
            Assert.Equal("v1", items[0].GetProperty("version").GetString());
        }

        using (var missingKey = await SendAsync(client, HttpMethod.Post, "/api/operations/definition-samples/import",
                   new { }, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
        }

        string firstImportBody;
        using (var firstImport = await SendAsync(client, HttpMethod.Post, "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" }, idempotencyKey: "import-1"))
        {
            Assert.Equal(HttpStatusCode.OK, firstImport.StatusCode);
            firstImportBody = await firstImport.Content.ReadAsStringAsync();
            using var result = JsonDocument.Parse(firstImportBody);
            var operationTypes = result.RootElement.GetProperty("operationTypes");
            Assert.Equal(1, operationTypes.GetArrayLength());
            Assert.Equal("engagement", operationTypes[0].GetProperty("typeKey").GetString());
            Assert.Equal(1, operationTypes[0].GetProperty("version").GetInt32());
            Assert.False(operationTypes[0].GetProperty("reused").GetBoolean());
            var recordTypes = result.RootElement.GetProperty("recordTypes");
            Assert.Equal(4, recordTypes.GetArrayLength());
            Assert.All(recordTypes.EnumerateArray(), item =>
            {
                Assert.Equal(1, item.GetProperty("version").GetInt32());
                Assert.Equal("published", item.GetProperty("state").GetString());
            });
        }

        using (var replayImport = await SendAsync(client, HttpMethod.Post, "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" }, idempotencyKey: "import-1"))
        {
            Assert.Equal(HttpStatusCode.OK, replayImport.StatusCode);
            Assert.True(replayImport.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
            Assert.Equal(firstImportBody, await replayImport.Content.ReadAsStringAsync());
        }

        using (var repeatedImport = await SendAsync(client, HttpMethod.Post, "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" }, idempotencyKey: "import-2"))
        {
            Assert.Equal(HttpStatusCode.OK, repeatedImport.StatusCode);
            using var result = JsonDocument.Parse(await repeatedImport.Content.ReadAsStringAsync());
            Assert.All(
                result.RootElement.GetProperty("operationTypes").EnumerateArray(),
                item =>
                {
                    Assert.Equal(1, item.GetProperty("version").GetInt32());
                    Assert.True(item.GetProperty("reused").GetBoolean());
                });
            Assert.All(
                result.RootElement.GetProperty("recordTypes").EnumerateArray(),
                item =>
                {
                    Assert.Equal(1, item.GetProperty("version").GetInt32());
                    Assert.True(item.GetProperty("reused").GetBoolean());
                });
        }

        using (var definitions = await client.GetAsync("/api/operations/operation-types"))
        {
            Assert.Equal(HttpStatusCode.OK, definitions.StatusCode);
            using var body = JsonDocument.Parse(await definitions.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        }

        string operationId;
        string etag;
        using (var noKey = await SendAsync(client, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Acme onboarding",
                   fields = new { engagement_summary = "Intake", service_line = "advisory" },
               }, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        }

        using (var create = await SendAsync(client, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Acme onboarding",
                   fields = new { engagement_summary = "Intake", service_line = "advisory" },
               }, idempotencyKey: "op-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            etag = create.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(etag));
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
            Assert.Equal("intake", body.RootElement.GetProperty("state").GetString());
            Assert.Equal("advisory", body.RootElement.GetProperty("fields").GetProperty("service_line").GetString());
        }

        using (var replay = await SendAsync(client, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Acme onboarding",
                   fields = new { engagement_summary = "Intake", service_line = "advisory" },
               }, idempotencyKey: "op-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var replayed));
            Assert.Equal("true", replayed!.Single());
            using var body = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.Equal(operationId, body.RootElement.GetProperty("operationId").GetString());
        }

        using (var conflict = await SendAsync(client, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Different body",
                   fields = new { engagement_summary = "Intake", service_line = "advisory" },
               }, idempotencyKey: "op-create-1"))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }

        using (var stalePatch = await SendAsync(client, HttpMethod.Patch, $"/api/operations/{operationId}",
                   new { title = "Stale" }, ifMatch: "\"stale\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stalePatch.StatusCode);
        }

        using (var update = await SendAsync(client, HttpMethod.Patch, $"/api/operations/{operationId}",
                   new
                   {
                       title = "Acme onboarding updated",
                       description = "Updated scope",
                       priority = "high",
                       fields = new { engagement_summary = "Updated", service_line = "audit" },
                   }, ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            etag = update.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
            Assert.Equal("Acme onboarding updated", body.RootElement.GetProperty("title").GetString());
            Assert.Equal("audit", body.RootElement.GetProperty("fields").GetProperty("service_line").GetString());
        }

        using (var transition = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/transition", new { state = "active" },
                   idempotencyKey: "transition-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, transition.StatusCode);
            etag = transition.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await transition.Content.ReadAsStringAsync());
            Assert.Equal("active", body.RootElement.GetProperty("state").GetString());
        }

        using (var invalidTransition = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/transition", new { state = "intake" },
                   idempotencyKey: "transition-2", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Conflict, invalidTransition.StatusCode);
        }

        using (var deliver = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/transition", new { state = "delivered" },
                   idempotencyKey: "transition-deliver", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, deliver.StatusCode);
            etag = deliver.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var close = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/close", new { outcomeCode = "delivered" },
                   idempotencyKey: "close-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
            etag = close.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await close.Content.ReadAsStringAsync());
            Assert.Equal("closed", body.RootElement.GetProperty("state").GetString());
            Assert.Equal("delivered", body.RootElement.GetProperty("outcomeCode").GetString());
        }

        using (var secondClose = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/close", new { }, idempotencyKey: "close-2", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Conflict, secondClose.StatusCode);
        }

        string secondOperationId;
        using (var second = await SendAsync(client, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Second engagement",
                   fields = new { engagement_summary = "Second", service_line = "tax" },
               }, idempotencyKey: "op-create-2"))
        {
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            using var body = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
            secondOperationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        using (var cancel = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{secondOperationId}/cancel", new { reasonCode = "client_withdrew" },
                   idempotencyKey: "cancel-1"))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            using var body = JsonDocument.Parse(await cancel.Content.ReadAsStringAsync());
            Assert.Equal("cancelled", body.RootElement.GetProperty("state").GetString());
            Assert.Equal("client_withdrew", body.RootElement.GetProperty("cancellationReasonCode").GetString());
        }

        string partyId;
        using (var party = await SendAsync(client, HttpMethod.Post, "/api/operations/parties", new
               {
                   displayName = "Acme Client",
                   kind = "organization",
                   contactReference = "crm:123",
               }, idempotencyKey: "party-1"))
        {
            Assert.Equal(HttpStatusCode.Created, party.StatusCode);
            using var body = JsonDocument.Parse(await party.Content.ReadAsStringAsync());
            partyId = body.RootElement.GetProperty("partyId").GetString()!;
        }

        using (var partyPatch = await SendAsync(client, HttpMethod.Patch, $"/api/operations/parties/{partyId}",
                   new { displayName = "Acme Client Ltd", contactReference = "" }))
        {
            Assert.Equal(HttpStatusCode.OK, partyPatch.StatusCode);
            using var body = JsonDocument.Parse(await partyPatch.Content.ReadAsStringAsync());
            Assert.Equal("Acme Client Ltd", body.RootElement.GetProperty("displayName").GetString());
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("contactReference").ValueKind);
        }

        string recordId;
        using (var record = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/records", new
                   {
                       recordTypeKey = "client",
                       data = new { legal_name = "Acme Client" },
                   }, idempotencyKey: "record-1"))
        {
            Assert.Equal(HttpStatusCode.Created, record.StatusCode);
            using var body = JsonDocument.Parse(await record.Content.ReadAsStringAsync());
            recordId = body.RootElement.GetProperty("recordId").GetString()!;
            Assert.Equal("active", body.RootElement.GetProperty("state").GetString());
        }

        using (var recordPatch = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/{operationId}/records/{recordId}",
                   new { data = new { legal_name = "Acme Client Updated" } }))
        {
            Assert.Equal(HttpStatusCode.OK, recordPatch.StatusCode);
            using var body = JsonDocument.Parse(await recordPatch.Content.ReadAsStringAsync());
            Assert.Equal(
                "Acme Client Updated",
                body.RootElement.GetProperty("data").GetProperty("legal_name").GetString());
        }

        string commitmentId;
        using (var commitment = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/commitments", new
                   {
                       kind = "delivery",
                       title = "Kickoff review",
                       dueAt = DateTimeOffset.UtcNow.AddDays(2).ToString("O"),
                       timeZone = "UTC",
                       responsiblePartyId = partyId,
                   }, idempotencyKey: "commitment-1"))
        {
            Assert.Equal(HttpStatusCode.Created, commitment.StatusCode);
            using var body = JsonDocument.Parse(await commitment.Content.ReadAsStringAsync());
            commitmentId = body.RootElement.GetProperty("commitmentId").GetString()!;
            Assert.Equal("promised", body.RootElement.GetProperty("state").GetString());
        }

        using (var dueChange = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/{operationId}/commitments/{commitmentId}",
                   new { dueAt = DateTimeOffset.UtcNow.AddDays(3).ToString("O") }))
        {
            Assert.Equal(HttpStatusCode.OK, dueChange.StatusCode);
        }

        using (var fulfill = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/commitments/{commitmentId}/fulfill", new { },
                   idempotencyKey: "commitment-fulfill-1"))
        {
            Assert.Equal(HttpStatusCode.OK, fulfill.StatusCode);
            using var body = JsonDocument.Parse(await fulfill.Content.ReadAsStringAsync());
            Assert.Equal("fulfilled", body.RootElement.GetProperty("state").GetString());
        }

        string projectId;
        using (var project = await client.PostAsJsonAsync("/api/projects", new { name = "Operations project" }))
        {
            Assert.Equal(HttpStatusCode.Created, project.StatusCode);
            using var body = JsonDocument.Parse(await project.Content.ReadAsStringAsync());
            projectId = body.RootElement.GetProperty("projectId").GetString()!;
        }

        string linkId;
        using (var link = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/links", new
                   {
                       relation = "project_context",
                       targetType = "project",
                       targetId = projectId,
                   }, idempotencyKey: "link-1"))
        {
            Assert.Equal(HttpStatusCode.Created, link.StatusCode);
            using var body = JsonDocument.Parse(await link.Content.ReadAsStringAsync());
            linkId = body.RootElement.GetProperty("linkId").GetString()!;
            Assert.Equal("operation", body.RootElement.GetProperty("sourceType").GetString());
        }

        using (var badLink = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/links", new
                   {
                       relation = "evidence",
                       targetType = "project",
                       targetId = projectId,
                   }, idempotencyKey: "link-2"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badLink.StatusCode);
        }

        using (var missingTarget = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/links", new
                   {
                       relation = "project_context",
                       targetType = "project",
                       targetId = "project_missing",
                   }, idempotencyKey: "link-3"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingTarget.StatusCode);
        }

        using (var links = await client.GetAsync($"/api/operations/{operationId}/links"))
        {
            Assert.Equal(HttpStatusCode.OK, links.StatusCode);
            using var body = JsonDocument.Parse(await links.Content.ReadAsStringAsync());
            Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
        }

        using (var deleteLink = await client.DeleteAsync($"/api/operations/{operationId}/links/{linkId}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleteLink.StatusCode);
        }

        using (var deleteAgain = await client.DeleteAsync($"/api/operations/{operationId}/links/{linkId}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleteAgain.StatusCode);
        }

        using (var timeline = await client.GetAsync($"/api/operations/{operationId}/timeline"))
        {
            Assert.Equal(HttpStatusCode.OK, timeline.StatusCode);
            using var body = JsonDocument.Parse(await timeline.Content.ReadAsStringAsync());
            var eventTypes = body.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("eventType").GetString())
                .ToList();
            foreach (var expected in new[]
                     {
                         "operation.created",
                         "operation.updated",
                         "operation.state_changed",
                         "operation.closed",
                         "record.created",
                         "record.updated",
                         "commitment.created",
                         "commitment.due_changed",
                         "commitment.fulfilled",
                         "operation.link.created",
                         "operation.link.removed",
                     })
            {
                Assert.Contains(expected, eventTypes);
            }

            Assert.DoesNotContain(
                body.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetRawText()),
                text => text.Contains("Acme Client Updated", StringComparison.Ordinal));
        }

        using (var audit = await client.GetAsync("/api/audit/events?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
            using var body = JsonDocument.Parse(await audit.Content.ReadAsStringAsync());
            var events = body.RootElement.GetProperty("items").EnumerateArray().ToList();
            var operationsEvents = events
                .Where(item => item.GetProperty("category").GetString() == "operations")
                .ToList();
            var eventTypes = operationsEvents
                .Select(item => item.GetProperty("eventType").GetString())
                .ToList();
            foreach (var expected in new[]
                     {
                         "operations.definition.published",
                         "operation.created",
                         "operation.updated",
                         "operation.closed",
                         "operation.cancelled",
                         "operation.link.created",
                         "operation.link.removed",
                     })
            {
                Assert.Contains(expected, eventTypes);
            }

            foreach (var forbidden in new[]
                     {
                         "record.created",
                         "record.updated",
                         "party.created",
                         "party.updated",
                         "commitment.created",
                         "commitment.fulfilled",
                     })
            {
                Assert.DoesNotContain(forbidden, eventTypes);
            }

            Assert.Equal(
                5,
                operationsEvents.Count(item =>
                    item.GetProperty("eventType").GetString() == "operations.definition.published"));
            Assert.All(operationsEvents, item =>
                Assert.DoesNotContain("Acme", item.GetRawText(), StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Records_listing_filters_by_indexed_fields_and_rejects_invalid_pairs()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        using (var import = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   idempotencyKey: "import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        string operationId;
        using (var operation = await SendAsync(client, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Record search engagement",
                   fields = new { engagement_summary = "Intake", service_line = "advisory" },
               }, idempotencyKey: "operation"))
        {
            Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
            using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        string acmeRecordId;
        using (var acme = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/records", new
                   {
                       recordTypeKey = "client",
                       data = new { legal_name = "Acme Client" },
                   }, idempotencyKey: "record-acme"))
        {
            Assert.Equal(HttpStatusCode.Created, acme.StatusCode);
            using var body = JsonDocument.Parse(await acme.Content.ReadAsStringAsync());
            acmeRecordId = body.RootElement.GetProperty("recordId").GetString()!;
        }

        string betaRecordId;
        using (var beta = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/records", new
                   {
                       recordTypeKey = "client",
                       data = new { legal_name = "Beta Client" },
                   }, idempotencyKey: "record-beta"))
        {
            Assert.Equal(HttpStatusCode.Created, beta.StatusCode);
            using var body = JsonDocument.Parse(await beta.Content.ReadAsStringAsync());
            betaRecordId = body.RootElement.GetProperty("recordId").GetString()!;
        }

        using (var duplicateAcme = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/records", new
                   {
                       recordTypeKey = "client",
                       data = new { legal_name = "Acme Client" },
                   }, idempotencyKey: "record-acme-2"))
        {
            Assert.Equal(HttpStatusCode.Created, duplicateAcme.StatusCode);
        }

        var encodedValue = Uri.EscapeDataString("Acme Client");
        using (var filtered = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=legal_name&value={encodedValue}"))
        {
            Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
            using var body = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("items");
            Assert.Equal(2, items.GetArrayLength());
            var matches = items.EnumerateArray()
                .Select(item => item.GetProperty("recordId").GetString())
                .ToArray();
            Assert.Contains(acmeRecordId, matches);
            Assert.All(items.EnumerateArray(), item => Assert.Equal(
                "Acme Client",
                item.GetProperty("data").GetProperty("legal_name").GetString()));
        }

        using (var firstPage = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=legal_name&value={encodedValue}&limit=1&offset=0"))
        using (var secondPage = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=legal_name&value={encodedValue}&limit=1&offset=1"))
        {
            Assert.Equal(HttpStatusCode.OK, firstPage.StatusCode);
            Assert.Equal(HttpStatusCode.OK, secondPage.StatusCode);
            using var firstBody = JsonDocument.Parse(await firstPage.Content.ReadAsStringAsync());
            using var secondBody = JsonDocument.Parse(await secondPage.Content.ReadAsStringAsync());
            var firstItems = firstBody.RootElement.GetProperty("items");
            var secondItems = secondBody.RootElement.GetProperty("items");
            Assert.Equal(1, firstItems.GetArrayLength());
            Assert.Equal(1, secondItems.GetArrayLength());
            Assert.NotEqual(
                firstItems[0].GetProperty("recordId").GetString(),
                secondItems[0].GetProperty("recordId").GetString());
        }

        using (var betaPatch = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/{operationId}/records/{betaRecordId}",
                   new { data = new { legal_name = "Beta Updated" } }))
        {
            Assert.Equal(HttpStatusCode.OK, betaPatch.StatusCode);
        }

        using (var oldValue = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=legal_name&value=Beta%20Client"))
        using (var newValue = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=legal_name&value=Beta%20Updated"))
        {
            Assert.Equal(HttpStatusCode.OK, oldValue.StatusCode);
            Assert.Equal(HttpStatusCode.OK, newValue.StatusCode);
            using var oldBody = JsonDocument.Parse(await oldValue.Content.ReadAsStringAsync());
            using var newBody = JsonDocument.Parse(await newValue.Content.ReadAsStringAsync());
            Assert.Equal(0, oldBody.RootElement.GetProperty("items").GetArrayLength());
            var updatedItems = newBody.RootElement.GetProperty("items");
            Assert.Equal(1, updatedItems.GetArrayLength());
            Assert.Equal(
                betaRecordId,
                updatedItems[0].GetProperty("recordId").GetString());
        }

        using (var combined = await client.GetAsync(
                   $"/api/operations/{operationId}/records?recordTypeKey=client&state=active&field=legal_name&value={encodedValue}"))
        {
            Assert.Equal(HttpStatusCode.OK, combined.StatusCode);
            using var body = JsonDocument.Parse(await combined.Content.ReadAsStringAsync());
            Assert.Equal(2, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var empty = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=legal_name&value=Missing"))
        {
            Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
            using var body = JsonDocument.Parse(await empty.Content.ReadAsStringAsync());
            Assert.Equal(0, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var missingValue = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=legal_name"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingValue.StatusCode);
        }

        using (var extraValue = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=legal_name&value=Acme&value=Beta"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, extraValue.StatusCode);
        }

        using (var badField = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=bad%20name&value=x"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badField.StatusCode);
        }

        using (var duplicateField = await client.GetAsync(
                   $"/api/operations/{operationId}/records?field=legal_name&value=Acme&field=legal_name&value=Beta"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, duplicateField.StatusCode);
        }
    }

    [Fact]
    public async Task Operations_validation_and_cross_org_ids_fail_without_side_effects()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        using (var invalid = await SendAsync(client, HttpMethod.Post, "/api/operations/operation-types", new
               {
                   typeKey = "bad",
                   label = "Bad",
                   schema = new
                   {
                       initialState = "closed",
                       states = new[] { "closed", "cancelled" },
                       transitions = new { },
                       fields = Array.Empty<object>(),
                   },
               }, idempotencyKey: "bad-definition"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        using (var createOperation = await SendAsync(client, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "missing",
                   title = "Missing type",
               }, idempotencyKey: "missing-type"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, createOperation.StatusCode);
        }

        using (var missing = await client.GetAsync("/api/operations/op_missing"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    [Fact]
    public async Task Operations_api_validates_links_before_resolution_preserves_commitment_terms_and_freezes_terminal_operations()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        using (var import = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   idempotencyKey: "import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        string operationId;
        string etag;
        using (var create = await SendAsync(client, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Lifecycle engagement",
                   fields = new { engagement_summary = "Intake", service_line = "tax" },
               }, idempotencyKey: "op"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            etag = create.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        using (var badTargetType = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/links",
                   new { relation = "project_context", targetType = "unknown", targetId = "x" },
                   idempotencyKey: "link-bad-type"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badTargetType.StatusCode);
        }

        using (var badRelation = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/links",
                   new { relation = "evidence", targetType = "project", targetId = "p_1" },
                   idempotencyKey: "link-bad-relation"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badRelation.StatusCode);
        }

        var dueAt = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        string commitmentId;
        string commitmentEtag;
        using (var commitment = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/commitments", new
                   {
                       kind = "delivery",
                       title = "Deliver report",
                       dueAt,
                       timeZone = "UTC",
                   }, idempotencyKey: "commitment"))
        {
            Assert.Equal(HttpStatusCode.Created, commitment.StatusCode);
            commitmentEtag = commitment.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await commitment.Content.ReadAsStringAsync());
            commitmentId = body.RootElement.GetProperty("commitmentId").GetString()!;
        }

        using (var timeZoneOnly = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/{operationId}/commitments/{commitmentId}",
                   new { timeZone = "America/New_York" }, ifMatch: commitmentEtag))
        {
            Assert.Equal(HttpStatusCode.OK, timeZoneOnly.StatusCode);
            using var body = JsonDocument.Parse(await timeZoneOnly.Content.ReadAsStringAsync());
            Assert.Equal("America/New_York", body.RootElement.GetProperty("timeZone").GetString());
            Assert.Equal(
                dueAt,
                DateTimeOffset.Parse(body.RootElement.GetProperty("dueAt").GetString()!));
            Assert.Equal(
                JsonValueKind.String,
                body.RootElement.GetProperty("dueAt").ValueKind);
        }

        using (var cancel = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/{operationId}/cancel",
                   new { reasonCode = "client_withdrew" },
                   idempotencyKey: "cancel", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            etag = cancel.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var patchClosed = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/{operationId}", new { title = "Changed after cancel" },
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Conflict, patchClosed.StatusCode);
        }
    }

    [Fact]
    public async Task Sample_import_conflict_preflight_writes_no_definition()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        using (var conflictingDraft = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/operation-types", new
                   {
                       typeKey = "engagement",
                       label = "Different engagement",
                       schema = new
                       {
                           initialState = "intake",
                           states = new[] { "intake", "closed", "cancelled" },
                           transitions = new
                           {
                               intake = new[] { "closed", "cancelled" },
                               closed = Array.Empty<string>(),
                               cancelled = Array.Empty<string>(),
                           },
                           fields = new[]
                           {
                               new { name = "engagement_summary", type = "long_text", required = true },
                           },
                       },
                   }, idempotencyKey: "draft"))
        {
            Assert.Equal(HttpStatusCode.Created, conflictingDraft.StatusCode);
        }

        using (var import = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   idempotencyKey: "import"))
        {
            Assert.Equal(HttpStatusCode.Conflict, import.StatusCode);
        }

        using (var operationTypes = await client.GetAsync("/api/operations/operation-types"))
        using (var recordTypes = await client.GetAsync("/api/operations/record-types"))
        {
            using var operationBody = JsonDocument.Parse(
                await operationTypes.Content.ReadAsStringAsync());
            using var recordBody = JsonDocument.Parse(
                await recordTypes.Content.ReadAsStringAsync());
            var operationItems = operationBody.RootElement.GetProperty("items");
            Assert.Equal(1, operationItems.GetArrayLength());
            Assert.Equal("draft", operationItems[0].GetProperty("state").GetString());
            Assert.Equal(0, recordBody.RootElement.GetProperty("items").GetArrayLength());
        }
    }

    [Fact]
    public async Task Operations_routes_enforce_role_permissions_for_read_write_and_definitions()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

        using (var import = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" }, ownerCsrf, "seed"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        async Task CreateRoleUserAsync(string loginName, string role)
        {
            using var response = await SendNetworkAsync(owner, HttpMethod.Post,
                $"/api/organizations/{OrganizationIds.LocalOrganization}/users",
                new
                {
                    displayName = loginName,
                    loginName,
                    password = loginName + "-pass-12345",
                    roles = new[] { role },
                }, ownerCsrf);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        await CreateRoleUserAsync("viewer1", "viewer");
        await CreateRoleUserAsync("manager1", "manager");
        await CreateRoleUserAsync("contributor1", "contributor");

        using var viewer = Client(server);
        var (_, viewerCsrf) = await LoginAsync(viewer, "viewer1", "viewer1-pass-12345");
        using (var list = await viewer.GetAsync("/api/operations"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        }

        using (var viewerEvents = await viewer.GetAsync("/api/operations/events"))
        {
            Assert.Equal(HttpStatusCode.OK, viewerEvents.StatusCode);
        }

        using var anonymous = server.CreateClient();
        using (var anonymousEvents = await anonymous.GetAsync("/api/operations/events"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousEvents.StatusCode);
        }

        using (var anonymousStream = await anonymous.GetAsync(
                   "/api/operations/events/stream"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousStream.StatusCode);
        }

        using (var write = await SendNetworkAsync(viewer, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Viewer write",
                   fields = new { engagement_summary = "Intake", service_line = "advisory" },
               }, viewerCsrf, "viewer-op"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        }

        using (var definitions = await viewer.GetAsync("/api/operations/operation-types"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, definitions.StatusCode);
        }

        using var manager = Client(server);
        var (_, managerCsrf) = await LoginAsync(manager, "manager1", "manager1-pass-12345");
        using (var managerDefinitions = await manager.GetAsync("/api/operations/operation-types"))
        {
            Assert.Equal(HttpStatusCode.OK, managerDefinitions.StatusCode);
        }

        using (var managerImport = await SendNetworkAsync(manager, HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   managerCsrf, "manager-import"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, managerImport.StatusCode);
        }

        using (var managerCreateDefinition = await SendNetworkAsync(manager, HttpMethod.Post,
                   "/api/operations/operation-types",
                   new { typeKey = "other", label = "Other", schema = new { } },
                   managerCsrf, "manager-definition"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, managerCreateDefinition.StatusCode);
        }

        using (var managerWrite = await SendNetworkAsync(manager, HttpMethod.Post,
                   "/api/operations", new
                   {
                       operationTypeKey = "engagement",
                       title = "Manager engagement",
                       fields = new { engagement_summary = "Intake", service_line = "advisory" },
                   }, managerCsrf, "manager-op"))
        {
            Assert.Equal(HttpStatusCode.Created, managerWrite.StatusCode);
        }

        using var contributor = Client(server);
        var (_, contributorCsrf) = await LoginAsync(
            contributor, "contributor1", "contributor1-pass-12345");
        using (var contributorDefinitions = await contributor.GetAsync(
                   "/api/operations/operation-types"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, contributorDefinitions.StatusCode);
        }

        using (var contributorWrite = await SendNetworkAsync(contributor, HttpMethod.Post,
                   "/api/operations", new
                   {
                       operationTypeKey = "engagement",
                       title = "Contributor engagement",
                       fields = new { engagement_summary = "Intake", service_line = "advisory" },
                   }, contributorCsrf, "contributor-op"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, contributorWrite.StatusCode);
        }

    }

    [Fact]
    public async Task Operations_routes_isolate_organizations_and_hide_cross_org_ids()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string orgA;
        using (var active = await owner.GetAsync("/api/organizations/active"))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
            using var body = JsonDocument.Parse(await active.Content.ReadAsStringAsync());
            orgA = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        string orgB;
        using (var created = await SendNetworkAsync(owner, HttpMethod.Post, "/api/organizations",
                   new { name = "Operations second organization" }, csrf))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            orgB = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        Assert.NotEqual(orgA, orgB);
        using (var switchOrg = await SendNetworkAsync(owner, HttpMethod.Put, "/api/organizations/active",
                   new { organizationId = orgB }, csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        using (var import = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" }, csrf, "org-b-import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        string operationId;
        using (var create = await SendNetworkAsync(owner, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Org B engagement",
                   fields = new { engagement_summary = "Only B", service_line = "audit" },
               }, csrf, "org-b-op"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        string partyId;
        using (var party = await SendNetworkAsync(owner, HttpMethod.Post, "/api/operations/parties",
                   new { displayName = "Org B Party", kind = "organization" }, csrf, "org-b-party"))
        {
            Assert.Equal(HttpStatusCode.Created, party.StatusCode);
            using var body = JsonDocument.Parse(await party.Content.ReadAsStringAsync());
            partyId = body.RootElement.GetProperty("partyId").GetString()!;
        }

        using (var switchBack = await SendNetworkAsync(owner, HttpMethod.Put, "/api/organizations/active",
                   new { organizationId = orgA }, csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchBack.StatusCode);
        }

        using (var getOperation = await owner.GetAsync($"/api/operations/{operationId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, getOperation.StatusCode);
        }

        using (var patchOperation = await SendNetworkAsync(owner, HttpMethod.Patch,
                   $"/api/operations/{operationId}", new { title = "Cross org" }, csrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, patchOperation.StatusCode);
        }

        using (var getTimeline = await owner.GetAsync($"/api/operations/{operationId}/timeline"))
        {
            Assert.Equal(HttpStatusCode.NotFound, getTimeline.StatusCode);
        }

        using (var getParty = await owner.GetAsync($"/api/operations/parties/{partyId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, getParty.StatusCode);
        }

        using (var list = await owner.GetAsync("/api/operations"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(0, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var events = await owner.GetAsync(
                   "/api/operations/events?type=operation.created"))
        {
            Assert.Equal(HttpStatusCode.OK, events.StatusCode);
            var text = await events.Content.ReadAsStringAsync();
            using var body = JsonDocument.Parse(text);
            Assert.Equal(0, body.RootElement.GetProperty("items").GetArrayLength());
            Assert.DoesNotContain(operationId, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Host_integration_connections_reject_non_public_webhook_destinations_on_save()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        foreach (var (url, index) in new[]
                 {
                     "https://127.0.0.1/hook",
                     "https://169.254.169.254/latest/meta-data",
                     "https://[::ffff:127.0.0.1]/hook",
                     "https://localhost/hook",
                 }.Select((url, index) => (url, index)))
        {
            using var blocked = await SendNetworkAsync(owner, HttpMethod.Post,
                "/api/operations/integrations/connections", new
                {
                    name = $"Blocked {index}",
                    adapterKind = "signed_webhook",
                    secretReference = "vault://integrations/blocked",
                    status = "active",
                    config = new Dictionary<string, string> { ["endpointUrl"] = url },
                }, csrf, $"blocked-connection-{index}");
            Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        }

        string connectionId;
        using (var create = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/integrations/connections", new
                   {
                       name = "Public webhook",
                       adapterKind = "signed_webhook",
                       secretReference = "vault://integrations/public",
                       status = "active",
                       config = new Dictionary<string, string>
                       {
                           ["endpointUrl"] = "https://93.184.216.34/hook",
                       },
                   }, csrf, "public-connection"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            connectionId = body.RootElement.GetProperty("connectionId").GetString()!;
        }

        using var patch = await SendNetworkAsync(owner, HttpMethod.Patch,
            $"/api/operations/integrations/connections/{connectionId}", new
            {
                config = new Dictionary<string, string>
                {
                    ["endpointUrl"] = "https://10.0.0.5/hook",
                },
            }, csrf, "blocked-connection-patch");
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
    }

    [Fact]
    public async Task Host_integration_routes_store_vault_references_enforce_rbac_etag_idempotency_and_audit()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        using (var rawSecret = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/integrations/connections", new
                   {
                       name = "Raw secret",
                       adapterKind = "signed_webhook",
                       secretReference = "raw-secret-value",
                       status = "active",
                   }, csrf, "conn-raw-secret"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, rawSecret.StatusCode);
        }

        string connectionId;
        string etag;
        using (var create = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/integrations/connections", new
                   {
                       name = "Owner webhook",
                       adapterKind = "signed_webhook",
                       secretReference = "vault://integrations/owner-hook",
                       status = "active",
                       config = new Dictionary<string, string>
                       {
                           ["endpointUrl"] = "https://example.test/hook",
                       },
                   }, csrf, "conn-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            etag = create.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(etag));
            var text = await create.Content.ReadAsStringAsync();
            Assert.DoesNotContain("raw-secret-value", text, StringComparison.Ordinal);
            using var body = JsonDocument.Parse(text);
            connectionId = body.RootElement.GetProperty("connectionId").GetString()!;
            Assert.Equal(
                "vault://integrations/owner-hook",
                body.RootElement.GetProperty("secretReference").GetString());
        }

        using (var replay = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/integrations/connections", new
                   {
                       name = "Different body",
                       adapterKind = "webhook",
                       secretReference = "vault://integrations/owner-hook",
                       status = "active",
                   }, csrf, "conn-create-1"))
        {
            Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        }

        using (var stale = await SendNetworkAsync(owner, HttpMethod.Patch,
                   $"/api/operations/integrations/connections/{connectionId}",
                   new { name = "Stale rename" }, csrf, "conn-patch-stale", ifMatch: "\"stale\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        string endpointId;
        using (var endpoint = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/integrations/endpoints", new
                   {
                       connectionId,
                       name = "Owner inbound",
                       mappingType = "work_item.create",
                       mappingConfig = new Dictionary<string, string>
                       {
                           ["priority"] = "high",
                           ["kind"] = "task",
                       },
                       status = "active",
                       maxBodyBytes = 4096,
                       rateLimitPerMinute = 10,
                       replayWindowSeconds = 120,
                   }, csrf, "endpoint-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, endpoint.StatusCode);
            using var body = JsonDocument.Parse(await endpoint.Content.ReadAsStringAsync());
            endpointId = body.RootElement.GetProperty("endpointId").GetString()!;
        }

        using (var grant = await SendNetworkAsync(owner, HttpMethod.Post,
                   $"/api/operations/integrations/connections/{connectionId}/grants", new
                   {
                       granteeType = "endpoint",
                       granteeId = endpointId,
                       operations = new[] { "inbound.receive" },
                       status = "active",
                   }, csrf, "grant-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, grant.StatusCode);
        }

        using (var ensureActionGrant = await SendNetworkAsync(owner, HttpMethod.Post,
                   $"/api/operations/integrations/connections/{connectionId}/grants", new
                   {
                       granteeType = "rule",
                       granteeId = "rule_owner",
                       operations = new[] { "notification.deliver" },
                       status = "active",
                   }, csrf, "grant-create-2"))
        {
            Assert.Equal(HttpStatusCode.Created, ensureActionGrant.StatusCode);
        }

        using (var overview = await owner.GetAsync("/api/operations/integrations"))
        {
            Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
            var text = await overview.Content.ReadAsStringAsync();
            Assert.Contains("vault://integrations/owner-hook", text, StringComparison.Ordinal);
            Assert.DoesNotContain("raw-secret-value", text, StringComparison.Ordinal);
            using var body = JsonDocument.Parse(text);
            Assert.Equal(1, body.RootElement.GetProperty("connections").GetArrayLength());
            Assert.Equal(2, body.RootElement.GetProperty("grants").GetArrayLength());
            Assert.Equal(1, body.RootElement.GetProperty("endpoints").GetArrayLength());
        }

        using (var enqueueMissingGrant = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/integrations/actions", new
                   {
                       connectionId,
                       operation = "webhook.post",
                       ruleId = "rule_owner",
                       idempotencyKey = "hook-post-1",
                       payload = new { eventKey = "evt_1" },
                   }, csrf, "action-missing-grant"))
        {
            Assert.Equal(HttpStatusCode.Conflict, enqueueMissingGrant.StatusCode);
        }

        using (var enqueue = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/integrations/actions", new
                   {
                       connectionId,
                       operation = "notification.deliver",
                       ruleId = "rule_owner",
                       idempotencyKey = "notif-owner-1",
                       payload = new
                       {
                           conditionKey = "overdue",
                           attentionType = "deadline",
                           severity = "high",
                           ruleId = "rule_owner",
                       },
                   }, csrf, "action-create-1"))
        {
            Assert.Equal(HttpStatusCode.Accepted, enqueue.StatusCode);
            using var body = JsonDocument.Parse(await enqueue.Content.ReadAsStringAsync());
            Assert.Equal("pending", body.RootElement.GetProperty("status").GetString());
        }

        using (var rejected = await owner.PostAsync(
                   $"/api/operations/integrations/inbound/{endpointId}",
                   JsonContent.Create(new { })))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        }

        using (var audit = await owner.GetAsync(
                   "/api/audit/events?eventType=integration.event.rejected&limit=10"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
            using var body = JsonDocument.Parse(await audit.Content.ReadAsStringAsync());
            Assert.Contains(
                body.RootElement.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("metadata").GetProperty("reasonCode").GetString()
                    == "secret.unavailable");
        }
    }

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Host_phase4_time_zone_calendar_risk_and_view_routes_support_idempotency_etag_and_validation()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        string timeZoneEtag;
        using (var readTimeZone = await client.GetAsync("/api/operations/organization-time-zone"))
        {
            Assert.Equal(HttpStatusCode.OK, readTimeZone.StatusCode);
            timeZoneEtag = readTimeZone.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(timeZoneEtag));
            using var body = JsonDocument.Parse(await readTimeZone.Content.ReadAsStringAsync());
            Assert.Equal("UTC", body.RootElement.GetProperty("timeZone").GetString());
        }

        using (var missingKey = await SendAsync(client, HttpMethod.Put,
                   "/api/operations/organization-time-zone",
                   new { timeZone = "America/New_York" }, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
        }

        using (var change = await SendAsync(client, HttpMethod.Put,
                   "/api/operations/organization-time-zone",
                   new { timeZone = "America/New_York" },
                   idempotencyKey: "tz-change-1", ifMatch: timeZoneEtag))
        {
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
            timeZoneEtag = change.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await change.Content.ReadAsStringAsync());
            Assert.Equal("America/New_York", body.RootElement.GetProperty("timeZone").GetString());
        }

        using (var replay = await SendAsync(client, HttpMethod.Put,
                   "/api/operations/organization-time-zone",
                   new { timeZone = "America/New_York" },
                   idempotencyKey: "tz-change-1"))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
        }

        using (var stale = await SendAsync(client, HttpMethod.Put,
                   "/api/operations/organization-time-zone",
                   new { timeZone = "Europe/Berlin" },
                   idempotencyKey: "tz-change-2", ifMatch: "\"stale\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using (var invalidZone = await SendAsync(client, HttpMethod.Put,
                   "/api/operations/organization-time-zone",
                   new { timeZone = "Eastern Standard Time" },
                   idempotencyKey: "tz-change-3"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidZone.StatusCode);
        }

        string calendarEtag;
        string calendarId;
        var calendarBody = new
        {
            name = "NY weekdays",
            timeZone = "America/New_York",
            weeklyWindows = new[] { new { dayOfWeek = "mon", start = "09:00", end = "17:00" } },
            closures = new[] { new { startDate = "2026-12-25", endDate = "2026-12-25" } },
        };
        using (var missingKey = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/calendars", calendarBody, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
        }

        using (var create = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/calendars", calendarBody, idempotencyKey: "cal-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            calendarEtag = create.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(calendarEtag));
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            calendarId = body.RootElement.GetProperty("calendarId").GetString()!;
            Assert.Equal(1, body.RootElement.GetProperty("version").GetInt32());
        }

        using (var replay = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/calendars", calendarBody, idempotencyKey: "cal-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
        }

        using (var list = await client.GetAsync("/api/operations/calendars"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var stale = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/calendars/{calendarId}",
                   new { description = "Stale update" },
                   idempotencyKey: "cal-update-stale", ifMatch: "\"stale\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using (var update = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/calendars/{calendarId}",
                   new
                   {
                       closures = new[]
                       {
                           new { startDate = "2026-12-24", endDate = "2026-12-26" },
                       },
                   },
                   idempotencyKey: "cal-update-1", ifMatch: calendarEtag))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            calendarEtag = update.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
            Assert.Contains(
                "2026-12-26",
                body.RootElement.GetProperty("closures")[0].GetProperty("endDate").GetString());
        }

        using (var staleDelete = await SendAsync(client, HttpMethod.Delete,
                   $"/api/operations/calendars/{calendarId}", null,
                   idempotencyKey: "cal-delete-stale", ifMatch: "\"stale\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, staleDelete.StatusCode);
        }

        using (var delete = await SendAsync(client, HttpMethod.Delete,
                   $"/api/operations/calendars/{calendarId}", null,
                   idempotencyKey: "cal-delete-1", ifMatch: calendarEtag))
        {
            Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
        }

        using (var missing = await client.GetAsync($"/api/operations/calendars/{calendarId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using (var policy = await client.GetAsync("/api/operations/risk-policy"))
        {
            Assert.Equal(HttpStatusCode.OK, policy.StatusCode);
            using var body = JsonDocument.Parse(await policy.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.TryGetProperty("defaultPolicy", out _));
        }

        using (var policyChange = await SendAsync(client, HttpMethod.Put,
                   "/api/operations/risk-policy",
                   new { atRiskLeadSeconds = 3600, requireIncompleteWork = false },
                   idempotencyKey: "risk-policy-1"))
        {
            Assert.Equal(HttpStatusCode.OK, policyChange.StatusCode);
            using var body = JsonDocument.Parse(await policyChange.Content.ReadAsStringAsync());
            Assert.Equal(3600, body.RootElement.GetProperty("atRiskLeadSeconds").GetInt32());
        }

        using (var atRisk = await client.GetAsync(
                   "/api/operations/views/at-risk?asOf=2026-12-22T10:00:00Z"))
        {
            Assert.Equal(HttpStatusCode.OK, atRisk.StatusCode);
            using var body = JsonDocument.Parse(await atRisk.Content.ReadAsStringAsync());
            Assert.Equal("America/New_York", body.RootElement.GetProperty("timeZone").GetString());
            Assert.True(body.RootElement.TryGetProperty("items", out _));
        }

        using (var bottlenecks = await client.GetAsync(
                   "/api/operations/views/bottlenecks?asOf=2026-12-22T10:00:00Z"))
        {
            Assert.Equal(HttpStatusCode.OK, bottlenecks.StatusCode);
            using var body = JsonDocument.Parse(await bottlenecks.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.TryGetProperty("queues", out _));
            Assert.True(body.RootElement.TryGetProperty("oldestOpenAgeSeconds", out _));
        }
    }

    [Fact]
    public async Task Host_operations_api_supports_resources_availability_reservations_and_audit()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        string resourceTypeId;
        string resourceTypeEtag;
        var resourceTypeBody = new
        {
            key = "room",
            name = "Room",
            capacityShape = "calendar_time",
            maxCapacity = 1,
            defaultCapacity = 1,
            allowSameOperationOverlap = false,
            defaultSetupBufferSeconds = 0,
            defaultTeardownBufferSeconds = 0,
            defaultMinGapSeconds = 0,
        };
        using (var created = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/resource-types", resourceTypeBody, idempotencyKey: "rt-1"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            resourceTypeEtag = created.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(resourceTypeEtag));
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            resourceTypeId = body.RootElement.GetProperty("resourceTypeId").GetString()!;
        }

        using (var replay = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/resource-types", resourceTypeBody, idempotencyKey: "rt-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
        }

        using (var listTypes = await client.GetAsync("/api/operations/resource-types"))
        {
            Assert.Equal(HttpStatusCode.OK, listTypes.StatusCode);
            using var body = JsonDocument.Parse(await listTypes.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        }

        string resourceId;
        var resourceEtagHolder = new List<string>();
        using (var created = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/resources", new
                   {
                       resourceTypeId,
                       name = "Room A",
                       timeZone = "UTC",
                       status = "active",
                       capacity = 1,
                   }, idempotencyKey: "res-1"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var etag = created.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(etag));
            resourceEtagHolder.Add(etag);
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            resourceId = body.RootElement.GetProperty("resourceId").GetString()!;
        }

        using (var listResources = await client.GetAsync("/api/operations/resources?status=active"))
        {
            Assert.Equal(HttpStatusCode.OK, listResources.StatusCode);
            using var body = JsonDocument.Parse(await listResources.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var stalePatch = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/resources/{resourceId}", new { description = "Stale" },
                   idempotencyKey: "res-patch-stale", ifMatch: "\"stale\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stalePatch.StatusCode);
        }

        using (var patch = await SendAsync(client, HttpMethod.Patch,
                   $"/api/operations/resources/{resourceId}", new { description = "Room A description" },
                   idempotencyKey: "res-patch-1", ifMatch: resourceEtagHolder[0]))
        {
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
            resourceEtagHolder[0] = patch.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await patch.Content.ReadAsStringAsync());
            Assert.Equal("Room A description", body.RootElement.GetProperty("description").GetString());
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
        }

        var start = "2027-01-05T10:00:00Z";
        var end = "2027-01-05T11:00:00Z";
        string reservationSetId;
        string reservationItemId;
        string reservationEtag;
        using (var hold = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/reservations", new
                   {
                       resourceId,
                       startAt = start,
                       endAt = end,
                       holdMinutes = 15,
                   }, idempotencyKey: "rsv-1"))
        {
            Assert.Equal(HttpStatusCode.Created, hold.StatusCode);
            reservationEtag = hold.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(reservationEtag));
            using var body = JsonDocument.Parse(await hold.Content.ReadAsStringAsync());
            reservationSetId = body.RootElement.GetProperty("reservationSetId").GetString()!;
            Assert.StartsWith("rset_", reservationSetId);
            Assert.Equal("held", body.RootElement.GetProperty("status").GetString());
            reservationItemId = body.RootElement.GetProperty("items")[0]
                .GetProperty("reservationId").GetString()!;
            Assert.StartsWith("rsv_", reservationItemId);
        }

        using (var replayHold = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/reservations", new
                   {
                       resourceId,
                       startAt = start,
                       endAt = end,
                       holdMinutes = 15,
                   }, idempotencyKey: "rsv-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replayHold.StatusCode);
            Assert.True(replayHold.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
        }

        using (var conflict = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/reservations", new
                   {
                       resourceId,
                       startAt = start,
                       endAt = end,
                       holdMinutes = 15,
                   }, idempotencyKey: "rsv-2"))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal("application/problem+json", conflict.Content.Headers.ContentType?.MediaType);
            using var body = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            Assert.Equal("operations.reservation-conflict", body.RootElement.GetProperty("code").GetString());
            Assert.Equal(resourceId, body.RootElement.GetProperty("failingResourceId").GetString());
            Assert.Contains(
                reservationItemId,
                body.RootElement.GetProperty("competingReservationIds")
                    .EnumerateArray().Select(item => item.GetString()!).ToArray());
        }

        using (var availability = await client.GetAsync(
                   $"/api/operations/resources/{resourceId}/availability?from=2027-01-05T09:00:00Z&to=2027-01-05T12:00:00Z"))
        {
            Assert.Equal(HttpStatusCode.OK, availability.StatusCode);
            using var body = JsonDocument.Parse(await availability.Content.ReadAsStringAsync());
            Assert.Equal(resourceId, body.RootElement.GetProperty("resourceId").GetString());
            Assert.Equal(1, body.RootElement.GetProperty("conflicts").GetArrayLength());
            Assert.Equal(
                reservationItemId,
                body.RootElement.GetProperty("conflicts")[0].GetProperty("reservationId").GetString());
        }

        using (var alternatives = await client.GetAsync(
                   $"/api/operations/resources/{resourceId}/alternatives?from={start}&to={end}&quantity=1&limit=2"))
        {
            Assert.Equal(HttpStatusCode.OK, alternatives.StatusCode);
            using var body = JsonDocument.Parse(await alternatives.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("alternatives");
            Assert.True(items.GetArrayLength() >= 1);
            Assert.Equal(resourceId, items[0].GetProperty("resourceId").GetString());
            Assert.NotEqual(
                DateTimeOffset.Parse(start, System.Globalization.CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(items[0].GetProperty("startAt").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        }

        string confirmedEtag;
        using (var confirm = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/reservations/{reservationSetId}/confirm", new { },
                   idempotencyKey: "confirm-1", ifMatch: reservationEtag))
        {
            Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
            confirmedEtag = confirm.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await confirm.Content.ReadAsStringAsync());
            Assert.Equal("confirmed", body.RootElement.GetProperty("status").GetString());
            Assert.True(
                !body.RootElement.TryGetProperty("holdExpiresAt", out var hold)
                || hold.ValueKind == JsonValueKind.Null);
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
        }

        using (var staleConfirm = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/reservations/{reservationSetId}/confirm", new { },
                   idempotencyKey: "confirm-stale", ifMatch: reservationEtag))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, staleConfirm.StatusCode);
        }

        string movedEtag;
        using (var move = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/reservations/{reservationSetId}/move", new
                   {
                       startAt = "2027-01-05T12:00:00Z",
                       endAt = "2027-01-05T13:00:00Z",
                   }, idempotencyKey: "move-1", ifMatch: confirmedEtag))
        {
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
            movedEtag = move.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await move.Content.ReadAsStringAsync());
            Assert.Equal("confirmed", body.RootElement.GetProperty("status").GetString());
            Assert.Equal(3, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(
                new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeSpan.Zero),
                DateTimeOffset.Parse(
                    body.RootElement.GetProperty("items")[0].GetProperty("startAt").GetString()!,
                    System.Globalization.CultureInfo.InvariantCulture));
        }

        using (var oldSlot = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/reservations", new
                   {
                       resourceId,
                       startAt = start,
                       endAt = end,
                       holdMinutes = 15,
                   }, idempotencyKey: "rsv-old-slot"))
        {
            Assert.Equal(HttpStatusCode.Created, oldSlot.StatusCode);
        }

        using (var newSlotConflict = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/reservations", new
                   {
                       resourceId,
                       startAt = "2027-01-05T12:00:00Z",
                       endAt = "2027-01-05T13:00:00Z",
                       holdMinutes = 15,
                   }, idempotencyKey: "rsv-new-slot"))
        {
            Assert.Equal(HttpStatusCode.Conflict, newSlotConflict.StatusCode);
            using var body = JsonDocument.Parse(await newSlotConflict.Content.ReadAsStringAsync());
            Assert.Equal("operations.reservation-conflict", body.RootElement.GetProperty("code").GetString());
        }

        using (var cancel = await SendAsync(client, HttpMethod.Post,
                   $"/api/operations/reservations/{reservationSetId}/cancel",
                   new { reasonCode = "customer_request" },
                   idempotencyKey: "cancel-1", ifMatch: movedEtag))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            using var body = JsonDocument.Parse(await cancel.Content.ReadAsStringAsync());
            Assert.Equal("cancelled", body.RootElement.GetProperty("status").GetString());
        }

        string secondResourceId;
        string secondResourceEtag;
        using (var second = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/resources", new
                   {
                       resourceTypeId,
                       name = "Room B",
                       timeZone = "UTC",
                       status = "active",
                       capacity = 1,
                   }, idempotencyKey: "res-2"))
        {
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            secondResourceEtag = second.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
            secondResourceId = body.RootElement.GetProperty("resourceId").GetString()!;
        }

        string expiringSetId;
        using (var expiring = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/reservations", new
                   {
                       resourceId = secondResourceId,
                       startAt = "2027-01-05T14:00:00Z",
                       endAt = "2027-01-05T15:00:00Z",
                       holdMinutes = 15,
                   }, idempotencyKey: "rsv-expire"))
        {
            Assert.Equal(HttpStatusCode.Created, expiring.StatusCode);
            using var body = JsonDocument.Parse(await expiring.Content.ReadAsStringAsync());
            expiringSetId = body.RootElement.GetProperty("reservationSetId").GetString()!;
        }

        using (var connection = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "operations.db")}"))
        {
            connection.Open();
            using var expire = connection.CreateCommand();
            expire.CommandText = """
                UPDATE reservation_sets
                SET hold_expires_at = '2000-01-01T00:00:00.0000000Z'
                WHERE reservation_set_id = $set;
                """;
            expire.Parameters.AddWithValue("$set", expiringSetId);
            Assert.Equal(1, expire.ExecuteNonQuery());
        }

        using (var expired = await client.GetAsync(
                   $"/api/operations/reservations/{expiringSetId}"))
        {
            Assert.Equal(HttpStatusCode.OK, expired.StatusCode);
            using var body = JsonDocument.Parse(await expired.Content.ReadAsStringAsync());
            Assert.Equal("expired", body.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
        }

        using (var listReservations = await client.GetAsync(
                   $"/api/operations/reservations?resourceId={secondResourceId}&status=expired"))
        {
            Assert.Equal(HttpStatusCode.OK, listReservations.StatusCode);
            using var body = JsonDocument.Parse(await listReservations.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var deleteWithHistory = await SendAsync(client, HttpMethod.Delete,
                   $"/api/operations/resources/{resourceId}", null,
                   idempotencyKey: "res-delete-used", ifMatch: resourceEtagHolder[0]))
        {
            Assert.Equal(HttpStatusCode.Conflict, deleteWithHistory.StatusCode);
        }

        using (var deleteTypeInUse = await SendAsync(client, HttpMethod.Delete,
                   $"/api/operations/resource-types/{resourceTypeId}", null,
                   idempotencyKey: "rt-delete-used", ifMatch: resourceTypeEtag))
        {
            Assert.Equal(HttpStatusCode.Conflict, deleteTypeInUse.StatusCode);
        }

        using (var disposable = await SendAsync(client, HttpMethod.Post,
                   "/api/operations/resources", new
                   {
                       resourceTypeId,
                       name = "Room C",
                       timeZone = "UTC",
                       status = "active",
                       capacity = 1,
                   }, idempotencyKey: "res-3"))
        {
            Assert.Equal(HttpStatusCode.Created, disposable.StatusCode);
            var disposableEtag = disposable.Headers.ETag?.Tag ?? string.Empty;
            string disposableId;
            using (var body = JsonDocument.Parse(await disposable.Content.ReadAsStringAsync()))
            {
                disposableId = body.RootElement.GetProperty("resourceId").GetString()!;
            }

            using (var delete = await SendAsync(client, HttpMethod.Delete,
                       $"/api/operations/resources/{disposableId}", null,
                       idempotencyKey: "res-delete-disposable", ifMatch: disposableEtag))
            {
                Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
            }

            using (var missing = await client.GetAsync(
                       $"/api/operations/resources/{disposableId}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            }
        }

        using (var audit = await client.GetAsync("/api/audit/events?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
            using var body = JsonDocument.Parse(await audit.Content.ReadAsStringAsync());
            var eventTypes = body.RootElement.GetProperty("items").EnumerateArray()
                .Where(item => item.GetProperty("category").GetString() == "operations")
                .Select(item => item.GetProperty("eventType").GetString()!)
                .ToList();
            foreach (var expected in new[]
                     {
                         "resource.changed",
                         "reservation.created",
                         "reservation.changed",
                         "reservation.cancelled",
                     })
            {
                Assert.Contains(expected, eventTypes);
            }
        }
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartNetworkAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new System.Net.CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    private static Task<WebServerHandle> StartLocalAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-operations-api-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
