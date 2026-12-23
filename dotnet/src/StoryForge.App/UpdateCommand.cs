using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StoryForge.App.UpdateCheck;

namespace StoryForge.App;

/// <summary>Options for <c>StoryForge.App update check</c>.</summary>
internal sealed record UpdateCommandOptions(
    bool Check,
    string? ArtifactPath,
    bool Json,
    bool Help)
{
    public const string Usage =
        "Use 'update check [--artifact <file>] [--json]'. The check is opt-in, "
        + "fetches signed release metadata from StoryForge:Update:MetadataUrl and "
        + "never installs an update.";

    public static UpdateCommandOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            throw new ArgumentException(Usage);
        }

        if (args[0] is "--help" or "-h" or "help")
        {
            return new UpdateCommandOptions(false, null, false, Help: true);
        }

        if (args[0] != "check")
        {
            throw new ArgumentException($"Unknown update action '{args[0]}'. {Usage}");
        }

        string? artifact = null;
        var json = false;
        var help = false;
        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (argument)
            {
                case "--artifact":
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        throw new ArgumentException("--artifact requires a file path.");
                    }

                    artifact = value;
                    index++;
                    break;
                case "--json":
                    json = true;
                    break;
                case "--help" or "-h":
                    help = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown update option '{argument}'.");
            }
        }

        return new UpdateCommandOptions(true, artifact, json, help);
    }
}

internal sealed class UpdateCommand
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Runs the update command and returns its process exit code.</summary>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        TextWriter error,
        IConfiguration? configuration = null,
        HttpClient? client = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        UpdateCommandOptions commandOptions;
        try
        {
            commandOptions = UpdateCommandOptions.Parse(args);
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }

        if (commandOptions.Help)
        {
            await output.WriteLineAsync(UpdateCommandOptions.Usage).ConfigureAwait(false);
            return 0;
        }

        try
        {
            var bound = configuration ?? LoadConfiguration();
            var options = UpdateCheckOptions.FromConfiguration(bound);
            return await ExecuteAsync(
                    options,
                    commandOptions,
                    output,
                    error,
                    client,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidOperationException or UpdateCheckException)
        {
            await error
                .WriteLineAsync($"Cannot run 'update': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }

    private static IConfiguration LoadConfiguration()
    {
        var builder = Host.CreateApplicationBuilder(Application.HostSettings());
        builder.Logging.ClearProviders();
        return builder.Configuration;
    }

    /// <summary>Executes one update check with explicit options.</summary>
    internal static async Task<int> ExecuteAsync(
        UpdateCheckOptions options,
        UpdateCommandOptions commandOptions,
        TextWriter output,
        TextWriter error,
        HttpClient? client = null,
        string? currentVersion = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(commandOptions);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (commandOptions.Help)
        {
            await output.WriteLineAsync(UpdateCommandOptions.Usage).ConfigureAwait(false);
            return 0;
        }

        if (!commandOptions.Check)
        {
            await error.WriteLineAsync(UpdateCommandOptions.Usage).ConfigureAwait(false);
            return 2;
        }

        try
        {
            using var service = new UpdateCheckService(options, client, currentVersion);
            var result = await service
                .CheckAsync(commandOptions.ArtifactPath, cancellationToken)
                .ConfigureAwait(false);
            if (commandOptions.Json)
            {
                await output
                    .WriteLineAsync(JsonSerializer.Serialize(result, Json))
                    .ConfigureAwait(false);
                return 0;
            }

            var artifactNote = result.ArtifactVerified
                ? "; artifact hash verified"
                : string.Empty;
            if (result.UpdateAvailable)
            {
                await output
                    .WriteLineAsync(
                        $"update: available {result.LatestVersion} "
                        + $"(current {result.CurrentVersion}, channel {result.Channel})"
                        + artifactNote)
                    .ConfigureAwait(false);
            }
            else
            {
                await output
                    .WriteLineAsync(
                        $"update: up to date (current {result.CurrentVersion}, "
                        + $"latest {result.LatestVersion}, channel {result.Channel})"
                        + artifactNote)
                    .ConfigureAwait(false);
            }

            return 0;
        }
        catch (UpdateCheckException exception)
        {
            await error.WriteLineAsync($"update: {exception.Message}").ConfigureAwait(false);
            return 3;
        }
        catch (OperationCanceledException)
        {
            await error
                .WriteLineAsync("update: the update check was cancelled.")
                .ConfigureAwait(false);
            return 130;
        }
    }
}
