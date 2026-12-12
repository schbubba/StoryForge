using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.App;

/// <summary>
/// Validates one brief file without contacting the inference service.
/// </summary>
/// <remarks>
/// The command is a preflight: a bad field or an over-limit prompt fails here
/// instead of after a service request has loaded a model or started generation.
/// </remarks>
public sealed class ValidateCommand
{
    private readonly BriefValidator _validator;

    public ValidateCommand(BriefValidator validator)
    {
        ArgumentNullException.ThrowIfNull(validator);
        _validator = validator;
    }

    /// <returns>0 when the brief is usable; 3 when it is not.</returns>
    public Task<int> ExecuteAsync(
        string briefPath,
        TextWriter output,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(briefPath, workspace: null, output, cancellationToken);

    /// <summary>Validates a brief in the context of an optional project workspace.</summary>
    public async Task<int> ExecuteAsync(
        string briefPath,
        ProjectWorkspace? workspace,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(briefPath);
        ArgumentNullException.ThrowIfNull(output);

        var result = await _validator.ValidateFileAsync(briefPath, cancellationToken)
            .ConfigureAwait(false);

        await output.WriteLineAsync($"brief: {briefPath}").ConfigureAwait(false);
        if (workspace is not null)
        {
            await output.WriteLineAsync($"project: {workspace.Project.Project.Id}")
                .ConfigureAwait(false);
            if (workspace.Episode is not null)
            {
                await output.WriteLineAsync($"episode: {workspace.Episode.Id}").ConfigureAwait(false);
            }
        }

        if (result.IsValid)
        {
            await output.WriteLineAsync(
                    $"title: {TerminalText.Sanitize(result.Brief!.Title, singleLine: true)}")
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"prompt: {result.PromptCharacters} characters "
                    + $"(limit {EpisodePromptBuilder.MaxPromptCharacters})")
                .ConfigureAwait(false);
            await output.WriteLineAsync("validate: ok").ConfigureAwait(false);
            return 0;
        }

        foreach (var error in result.Errors)
        {
            // The message quotes the brief's own values, which may carry a sequence.
            await output.WriteLineAsync(
                    $"  {TerminalText.Sanitize(error.Field, singleLine: true)}: "
                    + TerminalText.Sanitize(error.Message, singleLine: true))
                .ConfigureAwait(false);
        }

        var noun = result.Errors.Count == 1 ? "error" : "errors";
        await output.WriteLineAsync($"validate: failed ({result.Errors.Count} {noun})")
            .ConfigureAwait(false);
        return 3;
    }
}
