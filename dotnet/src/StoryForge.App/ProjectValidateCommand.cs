namespace StoryForge.App;

/// <summary>
/// Validates one stored project without contacting the inference service.
/// </summary>
public sealed class ProjectValidateCommand
{
    private readonly ProjectValidator _validator;

    public ProjectValidateCommand(ProjectValidator validator)
    {
        ArgumentNullException.ThrowIfNull(validator);
        _validator = validator;
    }

    /// <returns>0 when the project is usable; 3 when it is not.</returns>
    public async Task<int> ExecuteAsync(
        string projectId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(output);

        var result = await _validator.ValidateAsync(projectId, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"project: {result.ProjectId}").ConfigureAwait(false);
        if (result.SchemaVersion is int schemaVersion)
        {
            await output.WriteLineAsync($"schema: {schemaVersion}").ConfigureAwait(false);
        }

        if (!result.IsValid)
        {
            foreach (var issue in result.Issues)
            {
                await output.WriteLineAsync($"  {issue.Path}: {issue.Message}")
                    .ConfigureAwait(false);
            }

            var noun = result.Issues.Count == 1 ? "error" : "errors";
            await output.WriteLineAsync(
                    $"validate: failed ({result.Issues.Count} {noun})")
                .ConfigureAwait(false);
            return 3;
        }

        await output.WriteLineAsync(
                $"hierarchy: {Count(result.Series, "series", "series")}, "
                + $"{Count(result.Seasons, "season", "seasons")}, "
                + $"{Count(result.Episodes, "episode", "episodes")}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"story bible: {Count(result.Characters, "character", "characters")}, "
                + $"{Count(result.Locations, "location", "locations")}, "
                + $"{Count(result.CanonFacts, "canon fact", "canon facts")}")
            .ConfigureAwait(false);
        await output.WriteLineAsync("validate: ok").ConfigureAwait(false);
        return 0;
    }

    private static string Count(int count, string singular, string plural) =>
        $"{count} {(count == 1 ? singular : plural)}";
}
