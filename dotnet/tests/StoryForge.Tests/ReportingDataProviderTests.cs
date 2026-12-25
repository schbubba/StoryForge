using System.Text.Json;
using StoryForge.Operations;
using StoryForge.Reporting;

using static StoryForge.Tests.ReportingProviderTestSupport;

namespace StoryForge.Tests;

/// <summary>R5 Operations providers: allowlists, asOf, scoping, truncation and failures.</summary>
public sealed class ReportingDataProviderTests
{
    [Fact]
    public void Catalog_exposes_allowlisted_operations_and_project_metadata()
    {
        using var fixture = new ReportingProviderFixture();
        var catalog = fixture.Providers.Catalog;
        var ids = catalog.Datasets.Select(dataset => dataset.Id).ToArray();
        foreach (var id in new[]
                 {
                     "operations.summary",
                     "operations.operations",
                     "operations.work_items",
                     "operations.commitments",
                     "operations.reservations",
                     "operations.resources",
                     "operations.events",
                     "project.metadata",
                     "project.artifact",
                     "project.deliverable",
                 })
        {
            Assert.Contains(id, ids);
        }

        Assert.Equal(10, ids.Length);
        Assert.Equal(10, fixture.Providers.Providers.Count);
        Assert.All(catalog.Datasets, dataset =>
        {
            Assert.NotEmpty(dataset.Fields);
            Assert.True(dataset.DefaultRowLimit >= 1);
            Assert.True(dataset.MaxRowLimit >= dataset.DefaultRowLimit);
            Assert.All(dataset.Fields, field =>
            {
                Assert.False(string.IsNullOrWhiteSpace(field.Name));
                Assert.False(string.IsNullOrWhiteSpace(field.Label));
                Assert.True(ReportValueTypes.IsScalar(field.ValueType));
                Assert.True(ReportSensitivities.IsValid(field.Sensitivity));
                Assert.DoesNotContain("email", field.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("phone", field.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("contact", field.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("assignee", field.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("payload", field.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secret", field.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("prompt", field.Name, StringComparison.OrdinalIgnoreCase);
            });
        });

        var events = catalog.FindDataset("operations.events")!;
        Assert.DoesNotContain(events.Fields, field => field.Name == "payload");
        var workItems = catalog.FindDataset("operations.work_items")!;
        Assert.DoesNotContain(workItems.Fields, field => field.Name.StartsWith("assignee"));
        var artifact = catalog.FindDataset("project.artifact")!;
        var content = Assert.Single(artifact.Fields, field => field.Name == "content");
        Assert.Equal(ReportSensitivities.Confidential, content.Sensitivity);
        Assert.True(content.Reportable);
    }

    [Fact]
    public void Operations_summary_is_asof_stable_timezone_aware_and_bounded()
    {
        using var fixture = new ReportingProviderFixture();
        SeedOperationTypes(fixture.Operations, "org_a");
        var operation = fixture.Operations.CreateOperation(
            "org_a",
            "engagement",
            null,
            "Reporting engagement",
            null,
            null,
            null,
            null,
            Json("""{"engagement_summary":"Summary","service_line":"advisory"}"""),
            Owner,
            Now.AddHours(-2));
        fixture.Operations.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "CURRENT_OPEN_WORK_ITEM",
                null,
                "normal",
                operation.OperationId,
                null,
                Now.AddHours(2),
                null,
                null),
            Owner,
            Now.AddHours(-1));
        fixture.Operations.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "OVERDUE_WORK_ITEM",
                null,
                "normal",
                operation.OperationId,
                null,
                Now.AddHours(-3),
                null,
                null),
            Owner,
            Now.AddHours(-2));

        var request = new ReportProviderRequest("org_a", null, Now, "UTC");
        var first = fixture.Providers.Resolve("operations.summary", request);
        var second = fixture.Providers.Resolve("operations.summary", request);
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));
        Assert.Equal(Now, first.AsOf);
        Assert.Equal("UTC", first.TimeZone);
        Assert.Equal(
            ["group", "key", "label", "primary_value", "secondary_value", "tertiary_value", "time_zone"],
            first.Columns.Select(column => column.Name).ToArray());
        var open = first.Rows.First(row => Text(row, first, "key") == "open_work_items");
        Assert.Equal(2, Number(open, first, "primary_value"));
        var overdue = first.Rows.First(row => Text(row, first, "key") == "overdue_work_items");
        Assert.Equal(1, Number(overdue, first, "primary_value"));
        var dueToday = first.Rows.First(row => Text(row, first, "key") == "due_today");
        Assert.Equal(2, Number(dueToday, first, "primary_value"));
        Assert.Contains(first.Rows, row => Text(row, first, "group") == "aging");
        Assert.All(first.Rows, row => Assert.Equal("UTC", Text(row, first, "time_zone")));
        var source = Assert.Single(first.SourceReferences);
        Assert.Equal("operations", source.SourceType);
        Assert.Equal("operations.summary", source.ProviderId);
        Assert.Equal(Now, source.AsOf);
        Assert.Equal(first.ReturnedRowCount, source.RowCount);

        var zone = fixture.Providers.Resolve(
            "operations.summary",
            request with { TimeZone = "America/New_York" });
        Assert.Equal("America/New_York", zone.TimeZone);
        Assert.All(zone.Rows, row => Assert.Equal("America/New_York", Text(row, zone, "time_zone")));

        var bounded = fixture.Providers.Resolve(
            "operations.summary",
            request with { RowLimit = 2 });
        Assert.Equal(2, bounded.ReturnedRowCount);
        Assert.True(bounded.Truncated);
        Assert.True(bounded.TotalRowCount > bounded.ReturnedRowCount);
        Assert.Equal(2, bounded.SourceReferences[0].RowCount);
        Assert.Equal(
            ReportingErrorCodes.LimitExceeded,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "operations.summary",
                    request with { RowLimit = ReportingLimits.MaxRowsPerTable + 1 })).Code);
    }

    [Fact]
    public void Operations_datasets_project_allowlisted_fields_and_remove_sensitive_columns()
    {
        using var fixture = new ReportingProviderFixture();
        SeedOperationTypes(fixture.Operations, "org_a");
        var operation = fixture.Operations.CreateOperation(
            "org_a",
            "engagement",
            null,
            "Projection engagement",
            null,
            null,
            null,
            null,
            Json("""{"engagement_summary":"Projection","service_line":"advisory"}"""),
            Owner,
            Now.AddHours(-2));
        var first = fixture.Operations.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "FIRST_TASK",
                null,
                "normal",
                operation.OperationId,
                null,
                Now.AddHours(1),
                null,
                null),
            Owner,
            Now.AddHours(-1)).Current;
        fixture.Operations.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput(
                "task",
                "SECOND_TASK",
                null,
                "normal",
                operation.OperationId,
                null,
                Now.AddHours(2),
                null,
                null),
            Owner,
            Now.AddMinutes(-30));
        Assert.NotNull(fixture.Operations.AssignWorkItem(
            "org_a",
            first.WorkItemId,
            "person",
            "user_personal_secret",
            null,
            null,
            Owner,
            Now.AddMinutes(-20)));

        var raw = fixture.Operations.ExportPhase7Rows(
            "org_a",
            "work_items",
            null,
            null,
            100);
        Assert.Contains("assignee_type", raw.Columns);
        Assert.Contains(raw.Rows, row =>
            string.Equals(
                Convert.ToString(row["assignee_type"]),
                "person",
                StringComparison.Ordinal));
        var rawEvents = fixture.Operations.ExportPhase7Rows(
            "org_a",
            "events",
            null,
            null,
            100);
        Assert.Contains("payload", rawEvents.Columns);

        var request = new ReportProviderRequest("org_a", null, Now, "UTC");
        foreach (var key in new[]
                 {
                     "operations",
                     "work_items",
                     "commitments",
                     "reservations",
                     "resources",
                     "events",
                 })
        {
            var providerId = $"operations.{key}";
            var dataset = fixture.Providers.Resolve(providerId, request);
            var descriptor = fixture.Providers.Catalog.FindDataset(providerId)!;
            Assert.Equal(
                descriptor.Fields.Select(field => field.Name).ToArray(),
                dataset.Columns.Select(column => column.Name).ToArray());
            Assert.Equal(
                descriptor.Fields.Select(field => field.ValueType).ToArray(),
                dataset.Columns.Select(column => column.ValueType).ToArray());
            Assert.Equal(
                descriptor.Fields.Select(field => field.Sensitivity).ToArray(),
                dataset.Columns.Select(column => column.Sensitivity).ToArray());
            Assert.Equal(Now, dataset.AsOf);
            Assert.Equal("UTC", dataset.TimeZone);
            var source = Assert.Single(dataset.SourceReferences);
            Assert.Equal("operations", source.SourceType);
            Assert.Equal(Now, source.AsOf);
        }

        var workItems = fixture.Providers.Resolve("operations.work_items", request);
        Assert.Equal(2, workItems.ReturnedRowCount);
        Assert.DoesNotContain(workItems.Columns, column => column.Name.StartsWith("assignee"));
        Assert.DoesNotContain(
            "user_personal_secret",
            JsonSerializer.Serialize(workItems),
            StringComparison.Ordinal);
        var events = fixture.Providers.Resolve("operations.events", request);
        Assert.DoesNotContain(events.Columns, column => column.Name == "payload");
        Assert.DoesNotContain(
            "payload",
            JsonSerializer.Serialize(events),
            StringComparison.OrdinalIgnoreCase);

        var truncated = fixture.Providers.Resolve(
            "operations.work_items",
            request with { RowLimit = 1 });
        Assert.Equal(1, truncated.ReturnedRowCount);
        Assert.True(truncated.Truncated);
        Assert.Equal(2, truncated.TotalRowCount);
        var filtered = fixture.Providers.Resolve(
            "operations.work_items",
            request with
            {
                Parameters = new Dictionary<string, string?>
                {
                    ["from"] = Now.AddHours(10).ToString("O"),
                    ["to"] = Now.AddHours(11).ToString("O"),
                },
            });
        Assert.Empty(filtered.Rows);
        Assert.False(filtered.Truncated);

        Assert.Equal(
            ReportingErrorCodes.BindingNotFound,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve("operations.unknown", request)).Code);
        Assert.Equal(
            ReportingErrorCodes.ValidationFailed,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "operations.work_items",
                    request with
                    {
                        Parameters = new Dictionary<string, string?> { ["from"] = "not-a-date" },
                    })).Code);
        Assert.Equal(
            ReportingErrorCodes.ValidationFailed,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "operations.work_items",
                    request with
                    {
                        Parameters = new Dictionary<string, string?>
                        {
                            ["from"] = Now.AddHours(1).ToString("O"),
                            ["to"] = Now.ToString("O"),
                        },
                    })).Code);
        Assert.Equal(
            ReportingErrorCodes.ValidationFailed,
            Assert.Throws<ReportingValidationException>(() =>
                fixture.Providers.Resolve(
                    "operations.summary",
                    request with
                    {
                        Parameters = new Dictionary<string, string?> { ["secret"] = "SENTINEL" },
                    })).Code);
    }

    [Fact]
    public void Operations_datasets_are_organization_scoped()
    {
        using var fixture = new ReportingProviderFixture();
        SeedOperationTypes(fixture.Operations, "org_a");
        SeedOperationTypes(fixture.Operations, "org_b");
        fixture.Operations.CreateOperation(
            "org_a",
            "engagement",
            null,
            "ORG_A_OPERATION_MARKER",
            null,
            null,
            null,
            null,
            Json("""{"engagement_summary":"A","service_line":"advisory"}"""),
            Owner,
            Now.AddHours(-2));
        fixture.Operations.CreateOperation(
            "org_b",
            "engagement",
            null,
            "ORG_B_OPERATION_MARKER",
            null,
            null,
            null,
            null,
            Json("""{"engagement_summary":"B","service_line":"advisory"}"""),
            Owner,
            Now.AddHours(-2));

        var orgB = fixture.Providers.Resolve(
            "operations.operations",
            new ReportProviderRequest("org_b", null, Now, "UTC"));
        Assert.Single(orgB.Rows);
        Assert.Contains(orgB.Rows, row => Text(row, orgB, "operation_id") is not null);
        Assert.DoesNotContain(
            "ORG_A_OPERATION_MARKER",
            JsonSerializer.Serialize(orgB),
            StringComparison.Ordinal);
        Assert.Equal("org_b", orgB.SourceReferences[0].SourceId);
    }
}
