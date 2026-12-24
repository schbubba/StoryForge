using System.Text.Json;
using StoryForge.App.Web.Operations;
using StoryForge.Operations;
using Xunit;

namespace StoryForge.Tests;

public sealed class OperationsRequestValuesTests
{
    [Fact]
    public void Optional_body_timestamp_handles_missing_null_offset_and_invalid_values()
    {
        var body = Json(
            """
            {
              "offset": "2026-12-22T10:00:00+02:00",
              "noOffset": "2026-12-22T10:00:00",
              "nullValue": null,
              "invalid": "yesterday",
              "number": 7
            }
            """);

        Assert.Null(OperationsRequestValues.OptionalBodyTimestamp(body, "missing"));
        Assert.Null(OperationsRequestValues.OptionalBodyTimestamp(body, "nullValue"));
        var offset = OperationsRequestValues.OptionalBodyTimestamp(body, "offset");
        Assert.Equal(DateTimeOffset.Parse("2026-12-22T08:00:00Z"), offset);
        Assert.Equal(TimeSpan.Zero, offset!.Value.Offset);
        var noOffset = OperationsRequestValues.OptionalBodyTimestamp(body, "noOffset");
        Assert.Equal(DateTimeOffset.Parse("2026-12-22T10:00:00Z"), noOffset);
        Assert.Equal(
            "invalid must be an ISO 8601 timestamp.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.OptionalBodyTimestamp(body, "invalid")).Message);
        Assert.Equal(
            "number must be an ISO 8601 timestamp.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.OptionalBodyTimestamp(body, "number")).Message);
    }

    [Fact]
    public void Required_body_timestamp_requires_a_present_value()
    {
        var body = Json(
            """
            {
              "nullValue": null,
              "value": "2026-12-22T10:00:00-05:00"
            }
            """);

        Assert.Equal(
            "startAt is required.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.RequiredBodyTimestamp(body, "startAt")).Message);
        Assert.Equal(
            "nullValue is required.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.RequiredBodyTimestamp(body, "nullValue")).Message);
        Assert.Equal(
            DateTimeOffset.Parse("2026-12-22T15:00:00Z"),
            OperationsRequestValues.RequiredBodyTimestamp(body, "value"));
    }

    [Fact]
    public void Query_timestamp_helpers_share_utc_normalization_and_errors()
    {
        Assert.Null(OperationsRequestValues.OptionalQueryTimestamp(null, "from"));
        Assert.Null(OperationsRequestValues.OptionalQueryTimestamp("  ", "from"));
        var offset = OperationsRequestValues.OptionalQueryTimestamp(
            "2026-12-22T10:00:00+02:00",
            "from");
        Assert.Equal(DateTimeOffset.Parse("2026-12-22T08:00:00Z"), offset);
        Assert.Equal(
            DateTimeOffset.Parse("2026-12-22T10:00:00Z"),
            OperationsRequestValues.OptionalQueryTimestamp("2026-12-22T10:00:00", "from"));
        Assert.Equal(
            "from must be an ISO 8601 timestamp.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.OptionalQueryTimestamp("yesterday", "from")).Message);
        Assert.Equal(
            "from is required.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.RequiredQueryTimestamp(" ", "from")).Message);
        var fallback = DateTimeOffset.Parse("2026-12-22T12:00:00Z");
        Assert.Equal(
            fallback,
            OperationsRequestValues.QueryTimestampOrDefault(null, "asOf", fallback));
        Assert.Equal(
            DateTimeOffset.Parse("2026-12-22T08:00:00Z"),
            OperationsRequestValues.QueryTimestampOrDefault(
                "2026-12-22T10:00:00+02:00",
                "asOf",
                fallback));
        Assert.Equal(
            "asOf must be an ISO 8601 timestamp.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.QueryTimestampOrDefault("yesterday", "asOf", fallback))
                .Message);
    }

    [Fact]
    public void Query_integer_helpers_handle_absent_valid_and_invalid_values()
    {
        Assert.Null(OperationsRequestValues.OptionalQueryInt(null, "limit"));
        Assert.Null(OperationsRequestValues.OptionalQueryInt(" ", "limit"));
        Assert.Equal(5, OperationsRequestValues.OptionalQueryInt("5", "limit"));
        Assert.Equal(
            "limit must be an integer.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.OptionalQueryInt("five", "limit")).Message);
        Assert.Equal(100, OperationsRequestValues.QueryIntOrDefault(null, 100, "limit"));
        Assert.Equal(0, OperationsRequestValues.QueryIntOrDefault("0", 100, "limit"));
        Assert.Equal(
            "limit must be an integer.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.QueryIntOrDefault("five", 100, "limit")).Message);
    }

    [Fact]
    public void String_readers_and_patch_text_preserve_expected_shapes()
    {
        var body = Json(
            """
            {
              "name": "value",
              "nullValue": null,
              "number": 7,
              "list": ["one", "two"],
              "badList": ["one", 2]
            }
            """);

        Assert.Equal("value", OperationsRequestValues.OptionalString(body, "name"));
        Assert.Null(OperationsRequestValues.OptionalString(body, "nullValue"));
        Assert.Equal(
            "number must be a string.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.OptionalString(body, "number")).Message);
        Assert.Null(OperationsRequestValues.StringValue(body, "number"));
        Assert.Null(OperationsRequestValues.OptionalElement(body, "nullValue"));
        Assert.Equal(7, OperationsRequestValues.OptionalInt(body, "number"));
        Assert.Equal(
            new[] { "one", "two" },
            OperationsRequestValues.StringListValue(body, "list")!.ToArray());
        Assert.Equal(
            "badList must be an array of strings.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.StringListValue(body, "badList")).Message);
        Assert.Null(OperationsRequestValues.PatchText(body, "missing"));
        Assert.Equal(string.Empty, OperationsRequestValues.PatchText(body, "nullValue"));
        Assert.Equal("value", OperationsRequestValues.PatchText(body, "name"));
        Assert.Equal(
            "number must be a string or null.",
            Assert.Throws<OperationsValidationException>(
                () => OperationsRequestValues.PatchText(body, "number")).Message);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
