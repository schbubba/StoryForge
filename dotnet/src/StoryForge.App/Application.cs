using System.Text.Json;
using InferencePlatform.Client;
using InferencePlatform.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryForge.App.Storage;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;

namespace StoryForge.App;

/// <summary>
/// Console composition root. Host services are built here; the use case itself
/// lives in <see cref="DraftCommand"/>.
/// </summary>
public static class Application
{
    private const string Usage =
        "StoryForge drafting pipeline\n"
        + "\n"
        + "Usage:\n"
        + "  StoryForge.App draft --brief <path> [--drafts <dir>]\n"
        + "\n"
        + "The brief is a JSON object with a required title and premise, and optional\n"
        + "tone, targetMinutes, targetWords, cast and constraints (see briefs/example.json).\n"
        + "\n"
        + "Every run writes drafts/<timestamp>-<id>/draft.md and record.json, then reports\n"
        + "deterministic lint findings on stderr. --drafts overrides the directory.\n"
        + "\n"
        + "Configuration is read from appsettings.json and overridden by environment\n"
        + "variables, for example:\n"
        + "  STORYFORGE__INFERENCE__BASEADDRESS=http://127.0.0.1:8098\n"
        + "\n"
        + "Exit codes: 0 drafted, 130 cancelled, 2 usage, 3 unusable brief or\n"
        + "configuration, 4 inference failure, 1 stream ended without a draft.";

    /// <summary>Runs the command line and returns the process exit code.</summary>
    /// <remarks>
    /// Console logging goes to stderr so stdout carries only the episode text.
    /// No prompt or generated content is logged.
    /// </remarks>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter? standardOutput = null,
        TextWriter? standardError = null)
    {
        var output = standardOutput ?? Console.Out;
        var error = standardError ?? Console.Error;

        var parsed = DraftArguments.Parse(args);
        if (parsed.Kind == DraftInvocationKind.Help)
        {
            if (parsed.Error is not null)
            {
                await error.WriteLineAsync(parsed.Error).ConfigureAwait(false);
                await error.WriteLineAsync().ConfigureAwait(false);
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
            }

            await output.WriteLineAsync(Usage).ConfigureAwait(false);
            return 0;
        }

        try
        {
            // Deliberately no args: the command line describes this tool, not
            // host configuration, and would otherwise be parsed as settings.
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddConsole(options =>
                options.LogToStandardErrorThreshold = LogLevel.Trace);

            builder.Services.AddInferenceServiceClient(
                AppSetup.BindInferenceOptions(builder.Configuration));

            var draftsDirectory = parsed.DraftsPath
                ?? AppSetup.BindDraftDirectory(builder.Configuration);

            builder.Services.AddSingleton(AppSetup.BindDraftingOptions(builder.Configuration));
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton(new DraftStoreOptions { Directory = draftsDirectory });
            builder.Services.AddSingleton(new DraftLinter());
            builder.Services.AddSingleton<DraftStore>();
            builder.Services.AddSingleton<EpisodePromptBuilder>();
            builder.Services.AddSingleton<EpisodeDraftingService>();
            builder.Services.AddSingleton<IEpisodeDraftingService>(
                provider => provider.GetRequiredService<EpisodeDraftingService>());
            builder.Services.AddSingleton<DraftCommand>();

            using var host = builder.Build();
            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            Console.CancelKeyPress += onCancel;
            try
            {
                return await host.Services
                    .GetRequiredService<DraftCommand>()
                    .ExecuteAsync(parsed.BriefPath!, output, error, cancellation.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("Drafting was cancelled.").ConfigureAwait(false);
            return 130;
        }
        catch (InferenceServiceException exception)
        {
            await error.WriteLineAsync(string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"Inference failed: {exception.Message} "
                    + $"(code={exception.ErrorCode ?? "none"}, status={exception.StatusCode?.ToString() ?? "none"}, "
                    + $"retryable={exception.Retryable})"))
                .ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException or JsonException)
        {
            await error.WriteLineAsync($"Cannot draft: {exception.Message}").ConfigureAwait(false);
            return 3;
        }
    }
}
