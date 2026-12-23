using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Operations;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// Domain, store and sample tests for P1.2 business operations definitions,
/// operations, records, parties, links, commitments and timeline behavior.
/// </summary>
public sealed class OperationsDomainTests
{
    private static readonly OperationsActor Owner = new("human", "user_owner");

    [Fact]
    public void Definition_versions_are_immutable_and_lifecycle_is_enforced()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        var draft = OperationDraft("engagement");

        var v1 = store.CreateOperationTypeDraft("org_a", draft, now);
        Assert.Equal(1, v1.Version);
        Assert.Equal(OperationsDefinitionStates.Draft, v1.State);
        Assert.Throws<OperationsConflictException>(
            () => store.CreateOperationTypeDraft("org_a", draft, now.AddSeconds(1)));

        var published1 = store.PublishOperationType("org_a", "engagement", null, now.AddSeconds(2))!;
        Assert.Equal(OperationsDefinitionStates.Published, published1.State);
        Assert.NotNull(published1.PublishedAt);
        Assert.Throws<OperationsConflictException>(
            () => store.PublishOperationType("org_a", "engagement", 1, now.AddSeconds(3)));

        var v2 = store.CreateOperationTypeDraft("org_a", draft, now.AddSeconds(4));
        Assert.Equal(2, v2.Version);
        var published2 = store.PublishOperationType("org_a", "engagement", null, now.AddSeconds(5))!;
        Assert.Equal(2, published2.Version);

        var disabled = store.DisableOperationType("org_a", "engagement", 1, now.AddSeconds(6))!;
        Assert.Equal(OperationsDefinitionStates.Disabled, disabled.State);
        Assert.NotNull(disabled.DisabledAt);
        Assert.Throws<OperationsConflictException>(
            () => store.PublishOperationType("org_a", "engagement", 1, now.AddSeconds(7)));
        Assert.Throws<OperationsConflictException>(
            () => store.DisableOperationType("org_a", "engagement", 1, now.AddSeconds(8)));

        var v3 = store.CreateOperationTypeDraft("org_a", draft, now.AddSeconds(9));
        Assert.Equal(3, v3.Version);
        var versions = store.ListOperationTypes("org_a");
        Assert.Equal([3, 2, 1], versions.Select(item => item.Version).ToArray());
        Assert.Equal(3, versions[0].Version);
        Assert.Equal(1, versions[2].Version);
        Assert.Null(store.GetOperationType("org_b", "engagement"));

        using var connection = new SqliteConnection($"Data Source={store.DatabasePath}");
        connection.Open();
        using var tamper = connection.CreateCommand();
        tamper.CommandText = """
            UPDATE operation_type_versions
            SET label = 'changed'
            WHERE organization_id = 'org_a' AND type_key = 'engagement' AND version = 2;
            """;
        Assert.Throws<SqliteException>(() => tamper.ExecuteNonQuery());

        using var tamperDisabled = connection.CreateCommand();
        tamperDisabled.CommandText = """
            UPDATE operation_type_versions
            SET label = 'changed after disable'
            WHERE organization_id = 'org_a' AND type_key = 'engagement' AND version = 1;
            """;
        Assert.Throws<SqliteException>(() => tamperDisabled.ExecuteNonQuery());

        store.Initialize();
        Assert.Equal(12, store.AppliedMigrations().Count);
        Assert.Equal(
            "operations_teams_queues_work_items",
            store.AppliedMigrations()[2].Name);
        Assert.Equal(
            "operations_views_and_timeline_indexes",
            store.AppliedMigrations()[3].Name);
        Assert.Equal(
            "operations_resource_links_and_versions",
            store.AppliedMigrations()[4].Name);
        Assert.Equal(
            "operations_business_events",
            store.AppliedMigrations()[6].Name);
        Assert.Equal(
            "operations_time_triggers",
            store.AppliedMigrations()[9].Name);
    }

    [Fact]
    public void Definition_validation_rejects_invalid_fields_states_relations_and_tokens()
    {
        var baseSchema = OperationSchema();
        var valid = new OperationTypeDefinitionDraft("engagement", "Engagement", null, baseSchema);
        Assert.NotNull(OperationsDefinitionValidator.NormalizeOperationType(valid));

        Assert.Throws<OperationsValidationException>(() =>
            OperationsDefinitionValidator.NormalizeOperationType(valid with
            {
                Schema = baseSchema with { InitialState = "closed" },
            }));
        Assert.Throws<OperationsValidationException>(() =>
            OperationsDefinitionValidator.NormalizeOperationType(valid with
            {
                Schema = baseSchema with { States = ["open", "closed"] },
            }));
        Assert.Throws<OperationsValidationException>(() =>
            OperationsDefinitionValidator.NormalizeOperationType(valid with
            {
                Schema = baseSchema with
                {
                    Transitions = new Dictionary<string, IReadOnlyList<string>>
                    {
                        ["open"] = ["closed"],
                        ["closed"] = ["open"],
                        ["cancelled"] = [],
                    },
                },
            }));
        Assert.Throws<OperationsValidationException>(() =>
            OperationsDefinitionValidator.NormalizeOperationType(valid with
            {
                Schema = baseSchema with
                {
                    Fields = [Field("summary", "text", searchable: true), Field("summary", "text")],
                },
            }));
        Assert.Throws<OperationsValidationException>(() =>
            OperationsDefinitionValidator.NormalizeOperationType(valid with
            {
                Schema = baseSchema with { Fields = [Field("tags", "list", searchable: true)] },
            }));
        Assert.Throws<OperationsValidationException>(() =>
            OperationsDefinitionValidator.NormalizeOperationType(valid with
            {
                Schema = baseSchema with
                {
                    Fields =
                    [
                        new OperationsFieldDefinition(
                            "tags",
                            "list",
                            Items: new OperationsFieldItems("list")),
                    ],
                },
            }));
        Assert.Throws<OperationsValidationException>(() =>
            OperationsDefinitionValidator.NormalizeOperationType(valid with
            {
                Schema = baseSchema with { DefaultWorkTemplate = "not a token" },
            }));

        var record = new RecordTypeDefinitionDraft(
            "client",
            "Client",
            null,
            new RecordTypeDefinitionSchema(
                "active",
                ["active", "inactive"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["active"] = ["inactive"],
                    ["inactive"] = [],
                },
                [Field("name", "text", required: true)],
                [
                    new OperationsRelationDefinition(
                        "client",
                        "party",
                        "one",
                        Required: true),
                ]));
        Assert.Throws<OperationsValidationException>(() =>
            OperationsDefinitionValidator.NormalizeRecordType(record with
            {
                Schema = record.Schema with
                {
                    Fields = [Field("name", "text")],
                    Relations =
                    [
                        new OperationsRelationDefinition("name", "party", "one"),
                    ],
                },
            }));
        Assert.Throws<OperationsValidationException>(() =>
            OperationsDefinitionValidator.NormalizeRecordType(record with
            {
                Schema = record.Schema with
                {
                    Relations =
                    [
                        new OperationsRelationDefinition("client", "party", "some"),
                    ],
                },
            }));
    }

    [Fact]
    public void Operation_lifecycle_validates_states_fields_and_pinned_versions()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        PublishOperationType(store, "org_a", OperationDraft("engagement"), now);

        var created = store.CreateOperation(
            "org_a",
            "engagement",
            null,
            "Acme engagement",
            "initial",
            null,
            null,
            null,
            Json("""{"summary":"Intake","amount":1250.5,"tags":["a"]}"""),
            Owner,
            now.AddMinutes(1));
        Assert.Equal("open", created.State);
        Assert.Equal(1, created.OperationTypeVersion);
        Assert.Throws<OperationsValidationException>(() => store.CreateOperation(
            "org_a", "engagement", null, "Bad", null, null, null, null,
            Json("""{"summary":"x","unknown":true}"""), Owner, now));
        Assert.Throws<OperationsValidationException>(() => store.CreateOperation(
            "org_a", "engagement", null, "Bad", null, null, null, null,
            Json("""{"summary":"x","tags":["a"],"amount":-1}"""), Owner, now));
        Assert.Throws<OperationsValidationException>(() => store.CreateOperation(
            "org_a", "engagement", null, "Bad", null, null, null, null,
            Json("""{"summary":"x","tags":["z"]}"""), Owner, now));

        var updated = store.UpdateOperation(
            "org_a",
            created.OperationId,
            new OperationUpdateInput(
                "Renamed",
                null,
                "high",
                null,
                null,
                Json("""{"summary":"Updated","amount":1250.5,"tags":["a","b"]}""")),
            created.UpdatedAt,
            Owner,
            now.AddMinutes(2))!;
        Assert.True(updated.Changed);
        Assert.Equal(["title", "priority", "fields"], updated.ChangedFields.ToArray());
        Assert.Throws<OperationsPreconditionFailedException>(() => store.UpdateOperation(
            "org_a",
            created.OperationId,
            new OperationUpdateInput("Stale", null, null, null, null, null),
            created.UpdatedAt,
            Owner,
            now.AddMinutes(3)));

        Assert.Throws<OperationsConflictException>(() => store.TransitionOperation(
            "org_a", created.OperationId, "closed", null, Owner, now.AddMinutes(4)));
        Assert.Throws<OperationsValidationException>(() => store.TransitionOperation(
            "org_a", created.OperationId, "unknown", null, Owner, now.AddMinutes(4)));
        var transitioned = store.TransitionOperation(
            "org_a",
            created.OperationId,
            "in_progress",
            updated.Current.UpdatedAt,
            Owner,
            now.AddMinutes(5))!;
        Assert.Equal("in_progress", transitioned.Current.State);
        Assert.Equal(["state"], transitioned.ChangedFields.ToArray());
        Assert.Equal("open", transitioned.PriorState);
        Assert.Throws<OperationsConflictException>(() => store.TransitionOperation(
            "org_a", created.OperationId, "open", null, Owner, now.AddMinutes(6)));

        var closed = store.CloseOperation(
            "org_a",
            created.OperationId,
            "delivered",
            transitioned.Current.UpdatedAt,
            Owner,
            now.AddMinutes(7))!;
        Assert.Equal("closed", closed.Current.State);
        Assert.Equal("delivered", closed.Current.OutcomeCode);
        Assert.Throws<OperationsConflictException>(() => store.CloseOperation(
            "org_a", created.OperationId, null, null, Owner, now.AddMinutes(8)));
        Assert.Throws<OperationsConflictException>(() => store.CancelOperation(
            "org_a", created.OperationId, "duplicate", null, Owner, now.AddMinutes(8)));

        var second = store.CreateOperation(
            "org_a", "engagement", null, "Second", null, null, null, null,
            Json("""{"summary":"x"}"""), Owner, now.AddMinutes(9));
        Assert.Throws<OperationsValidationException>(() => store.CancelOperation(
            "org_a", second.OperationId, null, null, Owner, now.AddMinutes(10)));
        var cancelled = store.CancelOperation(
            "org_a", second.OperationId, "no_longer_needed", null, Owner, now.AddMinutes(11))!;
        Assert.Equal("cancelled", cancelled.Current.State);
        Assert.Equal("no_longer_needed", cancelled.Current.CancellationReasonCode);
        Assert.Throws<OperationsConflictException>(() => store.UpdateOperation(
            "org_a",
            second.OperationId,
            new OperationUpdateInput("Still editable", null, null, null, null, null),
            null,
            Owner,
            now.AddMinutes(12)));
        var pinnedBeforeUpgrade = store.CreateOperation(
            "org_a", "engagement", null, "Pinned before upgrade", null, null, null, null,
            Json("""{"summary":"x"}"""), Owner, now.AddMinutes(12));

        var draft2 = OperationDraft("engagement") with
        {
            Schema = OperationSchema() with
            {
                Fields =
                [
                    Field("summary", "text", required: true, searchable: true),
                    Field("amount", "number", sensitivity: "financial", min: 0),
                    Field("tags", "list", items: new OperationsFieldItems(
                        "enum", EnumValues: ["a", "b"])),
                    new OperationsFieldDefinition("extra", "text", Required: true),
                ],
            },
        };
        store.CreateOperationTypeDraft("org_a", draft2, now.AddMinutes(12));
        store.PublishOperationType("org_a", "engagement", 2, now.AddMinutes(13));
        Assert.Throws<OperationsValidationException>(() => store.CreateOperation(
            "org_a", "engagement", null, "Missing extra", null, null, null, null,
            Json("""{"summary":"x"}"""), Owner, now.AddMinutes(14)));
        var pinned = store.UpdateOperation(
            "org_a",
            pinnedBeforeUpgrade.OperationId,
            new OperationUpdateInput("Still pinned", null, null, null, null, null),
            null,
            Owner,
            now.AddMinutes(15));
        Assert.NotNull(pinned);
    }

    [Fact]
    public void Records_validate_fields_relations_states_and_pinned_disabled_versions()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        PublishOperationType(store, "org_a", OperationDraft("engagement"), now);
        PublishRecordType(store, "org_a", RecordDraft("client"), now);
        PublishRecordType(store, "org_a", RecordDraft("note"), now);

        var operation = store.CreateOperation(
            "org_a", "engagement", null, "Acme", null, null, null, null,
            Json("""{"summary":"x"}"""), Owner, now.AddMinutes(1));
        var party = store.CreateParty(
            "org_a", "Acme Client", "organization", null, null, Owner, now.AddMinutes(2));
        var recordResult = store.CreateRecord(
            "org_a",
            operation.OperationId,
            "client",
            1,
            null,
            Json("""{"name":"Acme","severity":"low"}"""),
            [
                new RecordRelationInput("client", "party", party.PartyId),
            ],
            null,
            Owner,
            now.AddMinutes(3))!;
        var record = recordResult.Snapshot.Record;
        Assert.Equal("draft", record.State);
        Assert.Equal("low", JsonDocument.Parse(record.FieldsJson).RootElement.GetProperty("severity").GetString());
        Assert.Single(recordResult.Snapshot.Relations);
        var fetched = store.GetRecord("org_a", operation.OperationId, record.RecordId)!;
        Assert.Single(fetched.Index);
        Assert.Equal("Acme", fetched.Index[0].Value);

        Assert.Throws<OperationsValidationException>(() => store.UpdateRecord(
            "org_a", operation.OperationId, record.RecordId,
            Json("""{"name":"Acme","severity":"invalid"}"""), null, null, null, Owner, now));
        Assert.Throws<OperationsConflictException>(() => store.UpdateRecord(
            "org_a", operation.OperationId, record.RecordId,
            null, "archived", null, null, Owner, now));
        Assert.Throws<OperationsValidationException>(() => store.UpdateRecord(
            "org_a", operation.OperationId, record.RecordId,
            null, "unknown", null, null, Owner, now));
        Assert.Throws<OperationsValidationException>(() => store.UpdateRecord(
            "org_a", operation.OperationId, record.RecordId,
            null, null,
            [new RecordRelationInput("client", "record", record.RecordId)],
            null, Owner, now));
        Assert.Throws<OperationsValidationException>(() => store.CreateRecord(
            "org_a", operation.OperationId, "client", 1, null,
            Json("""{"name":"Missing relation","severity":"high"}"""),
            [], null, Owner, now));

        var changed = store.UpdateRecord(
            "org_a",
            operation.OperationId,
            record.RecordId,
            Json("""{"name":"Acme Updated","severity":"high"}"""),
            "submitted",
            [new RecordRelationInput("client", "party", party.PartyId)],
            record.UpdatedAt,
            Owner,
            now.AddMinutes(4))!;
        Assert.True(changed.Changed);
        Assert.Equal("submitted", changed.Current.Record.State);
        Assert.Contains("name", changed.ChangedFields);
        Assert.Contains("severity", changed.ChangedFields);
        Assert.Contains("state", changed.ChangedFields);
        Assert.Throws<OperationsPreconditionFailedException>(() => store.UpdateRecord(
            "org_a", operation.OperationId, record.RecordId,
            Json("""{"name":"stale","severity":"low"}"""), null, null,
            record.UpdatedAt, Owner, now.AddMinutes(5)));

        using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
        {
            connection.Open();
            using var check = connection.CreateCommand();
            check.CommandText = """
                SELECT value_text FROM record_index
                WHERE organization_id = 'org_a' AND record_id = $record AND field_name = 'name';
                """;
            check.Parameters.AddWithValue("$record", record.RecordId);
            Assert.Equal("Acme Updated", check.ExecuteScalar() as string);
        }

        store.DisableRecordType("org_a", "client", 1, now.AddMinutes(6));
        Assert.Throws<OperationsConflictException>(() => store.UpdateRecord(
            "org_a", operation.OperationId, record.RecordId,
            Json("""{"name":"Disabled","severity":"low"}"""), null, null,
            null, Owner, now.AddMinutes(7)));
        Assert.Throws<OperationsValidationException>(() => store.CreateRecord(
            "org_a", operation.OperationId, "client", null, null,
            Json("""{"name":"New","severity":"low"}"""),
            [new RecordRelationInput("client", "party", party.PartyId)],
            null, Owner, now.AddMinutes(8)));
    }

    [Fact]
    public void Record_listing_filters_by_persisted_index_fields_and_validates_filters()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        PublishOperationType(store, "org_a", OperationDraft("engagement"), now);
        PublishRecordType(store, "org_a", new RecordTypeDefinitionDraft(
            "searchable",
            "Searchable",
            null,
            new RecordTypeDefinitionSchema(
                "draft",
                ["draft", "submitted", "archived"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["draft"] = ["submitted"],
                    ["submitted"] = ["archived"],
                    ["archived"] = [],
                },
                [
                    Field("name", "text", required: true, searchable: true),
                    Field("code", "text", searchable: true),
                    Field("note", "text"),
                ],
                [])), now);
        var operation = store.CreateOperation(
            "org_a", "engagement", null, "Search operation", null, null, null, null,
            Json("""{"summary":"x"}"""), Owner, now.AddMinutes(1));
        var first = store.CreateRecord(
            "org_a", operation.OperationId, "searchable", null, null,
            Json("""{"name":"Acme","code":"a1","note":"first"}"""),
            [], null, Owner, now.AddMinutes(2))!.Snapshot;
        var second = store.CreateRecord(
            "org_a", operation.OperationId, "searchable", null, null,
            Json("""{"name":"Acme","code":"b2","note":"second"}"""),
            [], null, Owner, now.AddMinutes(3))!.Snapshot;

        Assert.Equal(
            2,
            store.ListRecords("org_a", operation.OperationId).Count);
        Assert.Equal(
            2,
            store.ListRecords(
                "org_a",
                operation.OperationId,
                indexFilters: [new OperationsIndexFilter("name", "Acme")]).Count);
        var narrowed = store.ListRecords(
            "org_a",
            operation.OperationId,
            indexFilters:
            [
                new OperationsIndexFilter("name", "Acme"),
                new OperationsIndexFilter("code", "b2"),
            ]);
        Assert.Single(narrowed);
        Assert.Equal(second.Record.RecordId, narrowed[0].Record.RecordId);
        Assert.NotEqual(first.Record.RecordId, narrowed[0].Record.RecordId);
        var firstPage = store.ListRecords(
            "org_a",
            operation.OperationId,
            limit: 1,
            offset: 0,
            indexFilters: [new OperationsIndexFilter("name", "Acme")]);
        var secondPage = store.ListRecords(
            "org_a",
            operation.OperationId,
            limit: 1,
            offset: 1,
            indexFilters: [new OperationsIndexFilter("name", "Acme")]);
        Assert.Single(firstPage);
        Assert.Single(secondPage);
        Assert.NotEqual(firstPage[0].Record.RecordId, secondPage[0].Record.RecordId);
        store.UpdateRecord(
            "org_a",
            operation.OperationId,
            second.Record.RecordId,
            Json("""{"name":"Acme","code":"c3","note":"second"}"""),
            null,
            null,
            null,
            Owner,
            now.AddMinutes(4));
        Assert.Empty(store.ListRecords(
            "org_a",
            operation.OperationId,
            indexFilters: [new OperationsIndexFilter("code", "b2")]));
        Assert.Equal(
            second.Record.RecordId,
            store.ListRecords(
                "org_a",
                operation.OperationId,
                indexFilters: [new OperationsIndexFilter("code", "c3")])
                .Single().Record.RecordId);
        Assert.Empty(store.ListRecords(
            "org_a",
            operation.OperationId,
            indexFilters: [new OperationsIndexFilter("name", "Beta")]));
        Assert.Empty(store.ListRecords(
            "org_a",
            operation.OperationId,
            indexFilters: [new OperationsIndexFilter("note", "first")]));
        Assert.Empty(store.ListRecords(
            "org_b",
            operation.OperationId,
            indexFilters: [new OperationsIndexFilter("name", "Acme")]));

        Assert.Throws<OperationsValidationException>(() => store.ListRecords(
            "org_a",
            operation.OperationId,
            indexFilters: [new OperationsIndexFilter("bad field", "x")]));
        Assert.Throws<OperationsValidationException>(() => store.ListRecords(
            "org_a",
            operation.OperationId,
            indexFilters:
            [
                new OperationsIndexFilter("name", "Acme"),
                new OperationsIndexFilter("name", "Beta"),
            ]));
        Assert.Throws<OperationsValidationException>(() => store.ListRecords(
            "org_a",
            operation.OperationId,
            indexFilters: [new OperationsIndexFilter("name", new string('x', 20001))]));
        Assert.Throws<OperationsValidationException>(() => store.ListRecords(
            "org_a",
            operation.OperationId,
            indexFilters: Enumerable.Range(0, 17)
                .Select(index => new OperationsIndexFilter($"f{index}", "x"))
                .ToArray()));
    }

    [Fact]
    public void Links_parties_commitments_and_timeline_keep_safe_operational_history()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        PublishOperationType(store, "org_a", OperationDraft("engagement"), now);
        var operation = store.CreateOperation(
            "org_a", "engagement", null, "Engagement", null, null, null, null,
            Json("""{"summary":"x"}"""), Owner, now.AddMinutes(1));
        var party = store.CreateParty(
            "org_a", "Client", "organization", "crm:123", null, Owner, now.AddMinutes(2));
        Assert.Throws<OperationsValidationException>(() => store.CreateParty(
            "org_a", "Bad", "team", null, null, Owner, now));

        var link = store.CreateOperationLink(
            "org_a",
            operation.OperationId,
            "project_context",
            "project",
            "project_1",
            "user_owner",
            Owner,
            now.AddMinutes(3))!;
        Assert.Throws<OperationsConflictException>(() => store.CreateOperationLink(
            "org_a", operation.OperationId, "project_context", "project", "project_1",
            "user_owner", Owner, now.AddMinutes(4)));
        Assert.Throws<OperationsValidationException>(() => store.CreateOperationLink(
            "org_a", operation.OperationId, "evidence", "project", "project_1",
            "user_owner", Owner, now.AddMinutes(4)));
        Assert.Throws<OperationsValidationException>(() => store.CreateOperationLink(
            "org_a", operation.OperationId, "project_context", "team", "team_1",
            "user_owner", Owner, now.AddMinutes(4)));
        var removed = store.RemoveOperationLink(
            "org_a",
            operation.OperationId,
            link.Link.LinkId,
            "unlinked_by_user",
            Owner,
            now.AddMinutes(5))!;
        Assert.Equal(link.Link.LinkId, removed.Previous.LinkId);
        store.RestoreOperationLink(removed.Previous, removed.TimelineId);
        Assert.Single(store.ListOperationLinks("org_a", operation.OperationId));
        var removedAgain = store.RemoveOperationLink(
            "org_a", operation.OperationId, link.Link.LinkId, null, Owner, now.AddMinutes(6))!;
        Assert.NotNull(removedAgain.TimelineId);
        Assert.Empty(store.ListOperationLinks("org_a", operation.OperationId));

        Assert.Throws<OperationsValidationException>(() => store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Both", now.AddHours(1),
            now.AddHours(2), now.AddHours(3), "UTC", null, Owner, now));
        Assert.Throws<OperationsValidationException>(() => store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Reverse", null,
            now.AddHours(3), now.AddHours(2), "UTC", null, Owner, now));
        Assert.Throws<OperationsValidationException>(() => store.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Bad zone", now.AddHours(2),
            null, null, "Not/AZone", null, Owner, now));
        var commitment = store.CreateCommitment(
            "org_a",
            operation.OperationId,
            "delivery",
            "First review",
            now.AddHours(2),
            null,
            null,
            "UTC",
            party.PartyId,
            Owner,
            now.AddMinutes(7))!.Current;
        Assert.Equal(CommitmentStates.Promised, commitment.State);
        var changed = store.ChangeCommitmentDue(
            "org_a",
            operation.OperationId,
            commitment.CommitmentId,
            new CommitmentDueInput(now.AddHours(4), null, null, "America/New_York"),
            commitment.UpdatedAt,
            Owner,
            now.AddMinutes(8))!;
        Assert.Equal("America/New_York", changed.Current.TimeZone);
        Assert.Equal(now.AddHours(4), changed.Current.DueAt);
        var fulfilled = store.FulfillCommitment(
            "org_a",
            operation.OperationId,
            commitment.CommitmentId,
            changed.Current.UpdatedAt,
            Owner,
            now.AddMinutes(9))!;
        Assert.Equal(CommitmentStates.Fulfilled, fulfilled.Current.State);
        Assert.Throws<OperationsConflictException>(() => store.CancelCommitment(
            "org_a", operation.OperationId, commitment.CommitmentId, "late",
            null, Owner, now.AddMinutes(10)));

        var timeline = store.ListTimeline("org_a", operation.OperationId);
        var eventTypes = timeline.Select(entry => entry.EventType).ToArray();
        Assert.Contains("operation.created", eventTypes);
        Assert.Contains("operation.link.created", eventTypes);
        Assert.Contains("operation.link.removed", eventTypes);
        Assert.Contains("commitment.created", eventTypes);
        Assert.Contains("commitment.due_changed", eventTypes);
        Assert.Contains("commitment.fulfilled", eventTypes);
        Assert.All(timeline, entry =>
            Assert.DoesNotContain("Acme", entry.MetadataJson, StringComparison.Ordinal));
        Assert.True(timeline.Zip(timeline.Skip(1)).All(pair => pair.First.Sequence < pair.Second.Sequence));

        var partyUpdate = store.UpdateParty(
            "org_a", party.PartyId, "Client Renamed", null, "", null, party.UpdatedAt, Owner, now.AddMinutes(11))!;
        Assert.True(partyUpdate.Changed);
        Assert.Contains("displayName", partyUpdate.ChangedFields);
        Assert.Null(partyUpdate.Current.ContactReference);
        Assert.Equal(party.PartyId, store.GetParty("org_a", party.PartyId)!.PartyId);
        Assert.Null(store.GetParty("org_b", party.PartyId));
    }

    [Fact]
    public void Sample_catalog_loads_versioned_professional_services_definitions()
    {
        var samplesRoot = RepositoryPath("samples/business-operations");
        var catalog = new OperationsSampleCatalog(samplesRoot);
        var samples = catalog.List();
        var sample = Assert.Single(samples);
        Assert.Equal("professional-services", sample.SampleKey);
        Assert.Equal("v1", sample.Version);
        Assert.Equal(["engagement"], sample.OperationTypes.Select(item => item.TypeKey).ToArray());
        Assert.Equal(
            ["client", "engagement", "engagement_intake", "statement_of_work"],
            sample.RecordTypes.Select(item => item.TypeKey).OrderBy(key => key, StringComparer.Ordinal).ToArray());
        Assert.NotNull(catalog.Find("professional-services", "v1"));
        Assert.Null(catalog.Find("unknown", "v1"));

        var sampleDirectory = RepositoryPath(
            "samples/business-operations/professional-services/v1");
        Assert.True(File.Exists(Path.Combine(sampleDirectory, "manifest.json")));
        Assert.True(File.Exists(Path.Combine(sampleDirectory, "operation-types", "engagement.json")));
        foreach (var recordType in new[] { "client", "engagement", "engagement_intake", "statement_of_work" })
        {
            Assert.True(File.Exists(Path.Combine(sampleDirectory, "record-types", recordType + ".json")));
        }

        var sourceDirectory = RepositoryPath("dotnet/src/StoryForge.App");
        foreach (var source in Directory.GetFiles(sourceDirectory, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(source);
            Assert.DoesNotContain("professional-services", text, StringComparison.Ordinal);
            Assert.DoesNotContain("engagement_intake", text, StringComparison.Ordinal);
            Assert.DoesNotContain("statement_of_work", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OpenApi_document_covers_operations_paths_and_schemas()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(RepositoryPath("openapi.app.json")));
        var paths = document.RootElement.GetProperty("paths");
        foreach (var path in new[]
                 {
                     "/api/operations",
                     "/api/operations/{operationId}",
                     "/api/operations/{operationId}/transition",
                     "/api/operations/{operationId}/close",
                     "/api/operations/{operationId}/cancel",
                     "/api/operations/{operationId}/runs",
                     "/api/operations/{operationId}/evidence",
                     "/api/operations/timeline",
                     "/api/operations/events",
                     "/api/operations/events/stream",
                     "/api/operations/failures",
                     "/api/operations/rules",
                     "/api/operations/rules/validate",
                     "/api/operations/rules/{ruleId}",
                     "/api/operations/rules/{ruleId}/versions",
                     "/api/operations/rules/{ruleId}/versions/{version}/validate",
                     "/api/operations/rules/{ruleId}/enable",
                     "/api/operations/rules/{ruleId}/disable",
                     "/api/operations/rules/{ruleId}/test",
                     "/api/operations/triggers",
                     "/api/operations/triggers/{triggerId}",
                     "/api/operations/triggers/{triggerId}/retry",
                     "/api/operations/today",
                     "/api/operations/overdue",
                     "/api/operations/views/at-risk",
                     "/api/operations/views/bottlenecks",
                     "/api/operations/organization-time-zone",
                     "/api/operations/calendars",
                     "/api/operations/calendars/{calendarId}",
                     "/api/operations/risk-policy",
                     "/api/operations/decisions",
                     "/api/operations/{operationId}/timeline",
                     "/api/operations/{operationId}/records",
                     "/api/operations/{operationId}/records/{recordId}",
                     "/api/operations/{operationId}/commitments",
                     "/api/operations/{operationId}/commitments/{commitmentId}",
                     "/api/operations/{operationId}/commitments/{commitmentId}/fulfill",
                     "/api/operations/{operationId}/commitments/{commitmentId}/cancel",
                     "/api/operations/{operationId}/links",
                     "/api/operations/{operationId}/links/{linkId}",
                     "/api/operations/operation-types",
                     "/api/operations/operation-types/{typeKey}",
                     "/api/operations/operation-types/{typeKey}/publish",
                     "/api/operations/operation-types/{typeKey}/disable",
                     "/api/operations/record-types",
                     "/api/operations/record-types/{typeKey}",
                     "/api/operations/record-types/{typeKey}/publish",
                     "/api/operations/record-types/{typeKey}/disable",
                     "/api/operations/definition-samples",
                     "/api/operations/definition-samples/import",
                     "/api/operations/parties",
                     "/api/operations/parties/{partyId}",
                     "/api/operations/teams",
                     "/api/operations/teams/{teamId}",
                     "/api/operations/queues",
                     "/api/operations/queues/{queueId}",
                     "/api/operations/work-items",
                     "/api/operations/work-items/{workItemId}",
                     "/api/operations/work-items/{workItemId}/transition",
                     "/api/operations/work-items/{workItemId}/assign",
                     "/api/operations/work-items/{workItemId}/reassign",
                     "/api/operations/work-items/{workItemId}/complete",
                     "/api/operations/work-items/{workItemId}/cancel",
                     "/api/operations/work-items/{workItemId}/events",
                     "/api/operations/work-items/{workItemId}/dependencies",
                     "/api/operations/work-items/{workItemId}/dependencies/{dependsOnWorkItemId}",
                     "/api/operations/work-items/{workItemId}/links",
                     "/api/operations/work-items/{workItemId}/links/{linkId}",
                     "/api/operations/work-items/{workItemId}/runs",
                     "/api/operations/work-items/{workItemId}/evidence",
                     "/api/operations/work-items/{workItemId}/timeline",
                     "/api/operations/work-items/{workItemId}/decisions",
                     "/api/operations/work-items/{workItemId}/decision",
                 })
        {
            Assert.True(paths.TryGetProperty(path, out _), path);
        }

        var schemas = document.RootElement
            .GetProperty("components")
            .GetProperty("schemas");
        foreach (var schema in new[]
                 {
                     "OperationsProblem",
                     "OperationsFieldDefinition",
                     "OperationTypeDefinition",
                     "RecordTypeDefinition",
                     "OperationTypeDefinitionDraft",
                     "RecordTypeDefinitionDraft",
                     "DefinitionVersionSummary",
                     "Operation",
                     "OperationRecord",
                     "OperationLink",
                     "OperationRunStart",
                     "OperationRunStartRequest",
                     "OutboxRunRequest",
                     "OperationsFailures",
                     "LinkedRunState",
                     "LinkedRunsResponse",
                     "ArtifactEvidence",
                     "ArtifactEvidenceResponse",
                     "WorkItemRunRequest",
                     "OperationTimelineEntry",
                     "BusinessEvent",
                     "OperationTimelineLink",
                     "TodayView",
                     "OverdueView",
                     "WorkItemDecisionInboxItem",
                     "Party",
                     "Commitment",
                     "DefinitionSample",
                     "DefinitionImportResult",
                     "Team",
                     "TeamCreateRequest",
                     "TeamUpdateRequest",
                     "Queue",
                     "QueueCreateRequest",
                     "QueueUpdateRequest",
                     "WorkItem",
                     "WorkItemCreateRequest",
                     "WorkItemUpdateRequest",
                     "WorkItemTransitionRequest",
                     "WorkItemAssignRequest",
                     "WorkItemCancelRequest",
                     "WorkItemExpectedVersionRequest",
                     "WorkItemDependencyAddRequest",
                     "WorkItemDependency",
                     "WorkItemEvent",
                     "WorkItemDecision",
                     "WorkItemDecisionRequest",
                     "WorkItemDecisionResponse",
                     "RuleDraft",
                     "RuleTriggerDefinition",
                     "RuleCondition",
                     "RuleAction",
                     "Rule",
                     "RuleSummary",
                     "RuleListResponse",
                     "RuleTrigger",
                     "RuleTriggerListResponse",
                     "TriggerRuntimeSettingsRequest",
                     "RuleValidationResponse",
                     "RuleSampleEvent",
                     "RuleTestRequest",
                     "RuleTestResult",
                     "RuleDryRunConditionResult",
                     "RuleDryRunPlannedAction",
                 })
        {
            Assert.True(schemas.TryGetProperty(schema, out _), schema);
        }
    }

    private static OperationTypeDefinitionDraft OperationDraft(string typeKey) =>
        new(typeKey, "Engagement", "Operation type", OperationSchema());

    private static OperationTypeDefinitionSchema OperationSchema() =>
        new(
            "open",
            ["open", "in_progress", "closed", "cancelled"],
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["open"] = ["in_progress", "closed", "cancelled"],
                ["in_progress"] = ["closed", "cancelled"],
                ["closed"] = [],
                ["cancelled"] = [],
            },
            [
                Field("summary", "text", required: true, searchable: true),
                Field("amount", "number", sensitivity: "financial", min: 0),
                Field(
                    "tags",
                    "list",
                    items: new OperationsFieldItems("enum", EnumValues: ["a", "b"])),
            ],
            [],
            "statement-of-work",
            "engagement-number",
            "standard");

    private static RecordTypeDefinitionDraft RecordDraft(string typeKey) =>
        new(
            typeKey,
            "Record " + typeKey,
            null,
            new RecordTypeDefinitionSchema(
                "draft",
                ["draft", "submitted", "archived"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["draft"] = ["submitted"],
                    ["submitted"] = ["archived"],
                    ["archived"] = [],
                },
                [
                    Field("name", "text", required: true, searchable: true),
                    Field("severity", "enum", enumValues: ["low", "high"]),
                ],
                [
                    new OperationsRelationDefinition(
                        "client",
                        "party",
                        "one",
                        Required: true),
                    new OperationsRelationDefinition(
                        "parent",
                        "record",
                        "many_to_one",
                        TargetTypeKey: typeKey),
                ]));

    private static OperationsFieldDefinition Field(
        string name,
        string type,
        bool required = false,
        bool searchable = false,
        string? sensitivity = null,
        int? minLength = null,
        int? maxLength = null,
        decimal? min = null,
        IReadOnlyList<string>? enumValues = null,
        OperationsFieldItems? items = null) =>
        new(
            name,
            type,
            required,
            searchable,
            sensitivity,
            minLength,
            maxLength,
            min,
            Max: null,
            EnumValues: enumValues,
            Items: items);

    private static void PublishOperationType(
        OperationsStore store,
        string organizationId,
        OperationTypeDefinitionDraft draft,
        DateTimeOffset now)
    {
        var created = store.CreateOperationTypeDraft(organizationId, draft, now);
        store.PublishOperationType(organizationId, draft.TypeKey, created.Version, now);
    }

    private static void PublishRecordType(
        OperationsStore store,
        string organizationId,
        RecordTypeDefinitionDraft draft,
        DateTimeOffset now)
    {
        var created = store.CreateRecordTypeDraft(organizationId, draft, now);
        store.PublishRecordType(organizationId, draft.TypeKey, created.Version, now);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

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
                "storyforge-operations-domain-" + Guid.NewGuid().ToString("N"));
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
