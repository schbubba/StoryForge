using System.Text.Json;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Episodes;

namespace StoryForge.Tests;

public sealed class ArtifactDiffTests
{
    [Fact]
    public void Text_diff_reports_added_removed_and_context_lines_in_order()
    {
        var diff = ArtifactDiff.Text("One\nOld\nThree", "One\nNew\nThree\nFour");

        Assert.Equal(2, diff.Added);
        Assert.Equal(1, diff.Removed);
        Assert.Equal(
            new[]
            {
                new DiffLine(DiffLineKind.Context, "One"),
                new DiffLine(DiffLineKind.Removed, "Old"),
                new DiffLine(DiffLineKind.Added, "New"),
                new DiffLine(DiffLineKind.Context, "Three"),
                new DiffLine(DiffLineKind.Added, "Four"),
            },
            diff.Lines);
        var normalized = ArtifactDiff.Text(
            "One\r\nOld\r\nThree", "One\nNew\nThree\nFour");
        Assert.Equal(diff.Lines, normalized.Lines);
        Assert.Equal(diff.Added, normalized.Added);
        Assert.Equal(diff.Removed, normalized.Removed);
    }

    [Fact]
    public void Text_diff_handles_empty_and_unchanged_content()
    {
        var empty = ArtifactDiff.Text(string.Empty, string.Empty);
        Assert.False(empty.HasChanges);
        Assert.Empty(empty.Lines);

        var added = ArtifactDiff.Text(string.Empty, "New");
        Assert.True(added.HasChanges);
        Assert.Equal(1, added.Added);
        Assert.Equal(0, added.Removed);
    }

    [Fact]
    public void Inline_diff_marks_only_changed_words()
    {
        var text = ArtifactDiff.Inline(
            "Mara takes the call.", "Mara ignores the call.");

        Assert.Equal("Mara [-takes-] {+ignores+} the call.", text);
    }

    [Fact]
    public void Outline_diff_reports_field_level_scene_changes()
    {
        var oldOutline = Outline("Old objective");
        var newOutline = Outline("New objective");
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        var diff = ArtifactDiff.Structure(
            JsonSerializer.Serialize(oldOutline, options),
            JsonSerializer.Serialize(newOutline, options));

        var change = Assert.Single(diff.Changes);
        Assert.Equal(FieldChangeKind.Changed, change.Kind);
        Assert.Equal("acts[0].scenes[0].objective", change.Path);
        Assert.Equal("\"Old objective\"", change.OldValue);
        Assert.Equal("\"New objective\"", change.NewValue);
        Assert.True(diff.Unchanged > 0);
    }

    [Fact]
    public void Scene_plan_diff_reports_added_and_changed_scene_fields()
    {
        var oldPlan = Plan("Old objective", "First beat");
        var newPlan = Plan("New objective", "First beat", "Second beat");
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        var diff = ArtifactDiff.Structure(
            JsonSerializer.Serialize(oldPlan, options),
            JsonSerializer.Serialize(newPlan, options));

        Assert.Contains(
            diff.Changes,
            change => change.Kind == FieldChangeKind.Changed
                && change.Path == "scenes[0].objective"
                && change.NewValue == "\"New objective\"");
        Assert.Contains(
            diff.Changes,
            change => change.Kind == FieldChangeKind.Added
                && change.Path == "scenes[0].beats[1]"
                && change.NewValue == "\"Second beat\"");
        Assert.Equal(2, diff.Changes.Count);
    }

    private static EpisodeOutline Outline(string objective) =>
        new()
        {
            Title = "The Quiet Part",
            Logline = "A dispatcher waits.",
            Acts = new[]
            {
                new EpisodeOutlineAct(
                    "act-1",
                    "The call arrives.",
                    new[]
                    {
                        new EpisodeOutlineScene(
                            "scene-1",
                            objective,
                            new[] { "The call arrives." },
                            new[] { "mara" },
                            new[] { "dispatch" },
                            Array.Empty<string>(),
                            Array.Empty<string>()),
                    }),
            },
        };

    private static EpisodeScenePlan Plan(string objective, params string[] beats) =>
        new(
            new[]
            {
                new EpisodeScenePlanEntry(
                    "scene-1",
                    1,
                    "dispatch",
                    new[] { "mara" },
                    Array.Empty<string>(),
                    objective,
                    beats,
                    Array.Empty<string>(),
                    100),
            },
            "outline-hash",
            Array.Empty<string>(),
            100);
}
