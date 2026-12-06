using System.Globalization;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Episodes;

namespace StoryForge.App;

/// <summary>
/// Reports what the configured inference service can actually do: health, the
/// models it exposes, their output caps, and whether the token budget for a
/// brief fits any of them.
/// </summary>
/// <remarks>
/// Read-only. The command writes a report to the standard output and never
/// generates text, so it is safe to run before spending engine time.
/// </remarks>
public sealed class DoctorCommand
{
    private readonly IInferenceServiceClient _client;
    private readonly DraftingOptions _options;

    public DoctorCommand(IInferenceServiceClient client, DraftingOptions options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);

        _client = client;
        _options = options;
    }

    /// <returns>
    /// 0 when the service is healthy, has models and the budget fits; 5 when a
    /// check failed; 4 when the service could not be reached.
    /// </returns>
    public async Task<int> ExecuteAsync(
        string? briefPath,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        ServiceHealth health;
        IReadOnlyList<ModelDescriptor> models;
        try
        {
            health = await _client.GetHealthAsync(cancellationToken).ConfigureAwait(false);
            models = await _client
                .ListModelsAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            await error.WriteLineAsync(
                    $"Cannot reach the inference service: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }

        await output.WriteLineAsync(
                $"service: {health.Service} {health.Version}").ConfigureAwait(false);
        await output.WriteLineAsync($"status: {health.Status}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"contract: {health.ContractVersion}").ConfigureAwait(false);

        EpisodeBrief? brief = null;
        if (briefPath is not null)
        {
            brief = await BriefFile.ReadAsync(briefPath, cancellationToken).ConfigureAwait(false);
            await output.WriteLineAsync($"brief: {brief.Title}").ConfigureAwait(false);
        }

        var budget = brief is null ? null : _options.EstimateMaxTokens(brief);

        await WriteBudgetAsync(output, brief, budget).ConfigureAwait(false);

        await output.WriteLineAsync(
                $"models: {models.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);

        foreach (var model in models.OrderBy(m => m.QualifiedId, StringComparer.Ordinal))
        {
            var cap = model.MaxOutputTokens is long value
                ? value.ToString(CultureInfo.InvariantCulture)
                : "unknown";

            var fit = budget is not int required || model.MaxOutputTokens is not long max
                ? string.Empty
                : max >= required
                    ? " fits"
                    : $" over by {(required - max).ToString(CultureInfo.InvariantCulture)}";

            await output.WriteLineAsync(
                    $"  {model.QualifiedId} [{model.State}] max_output={cap}{fit}")
                .ConfigureAwait(false);
        }

        var problems = new List<string>();
        if (health.Status != HealthStatus.Healthy)
        {
            problems.Add($"service health is {health.Status}");
        }

        if (models.Count == 0)
        {
            problems.Add("no models are available");
        }

        if (budget is int budgetTokens && models.Count > 0)
        {
            var caps = models.Select(model => model.MaxOutputTokens).ToArray();
            if (caps.All(cap => cap is long value && value < budgetTokens))
            {
                problems.Add(
                    $"no model's output cap covers the "
                    + $"{budgetTokens.ToString(CultureInfo.InvariantCulture)}-token budget");
            }
        }

        if (problems.Count == 0)
        {
            await output.WriteLineAsync("doctor: ok").ConfigureAwait(false);
            return 0;
        }

        foreach (var problem in problems)
        {
            await output.WriteLineAsync($"problem: {problem}").ConfigureAwait(false);
        }

        return 5;
    }

    private async Task WriteBudgetAsync(
        TextWriter output,
        EpisodeBrief? brief,
        int? budget)
    {
        if (brief is null)
        {
            await output.WriteLineAsync(
                    "budget: not checked (pass --brief <path>)")
                .ConfigureAwait(false);
            return;
        }

        if (budget is not int tokens)
        {
            await output.WriteLineAsync(
                    "budget: none (the brief sets no target length)")
                .ConfigureAwait(false);
            return;
        }

        var words = brief.Length?.WordsAt(EpisodeLength.DefaultWordsPerMinute);
        var ratio = _options.TokensPerWord.ToString("0.###", CultureInfo.InvariantCulture);

        await output.WriteLineAsync(
                words is int target
                    ? $"budget: {tokens.ToString(CultureInfo.InvariantCulture)} tokens "
                        + $"({target.ToString(CultureInfo.InvariantCulture)} words at {ratio} tokens/word)"
                    : $"budget: {tokens.ToString(CultureInfo.InvariantCulture)} tokens")
            .ConfigureAwait(false);
    }
}
