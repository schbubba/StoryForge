using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;

namespace StoryForge.App;

/// <summary>Lists supported contracts, or lists or validates portable packages.</summary>
public sealed class WorkflowCommand
{
    public async Task<int> ExecuteAsync(
        WorkflowCommandArguments arguments,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        cancellationToken.ThrowIfCancellationRequested();
        if (arguments.Action == WorkflowAction.Types)
        {
            await output.WriteLineAsync("Step types:").ConfigureAwait(false);
            foreach (var type in WorkflowStepTypeCatalog.Platform.Definitions)
            {
                await output.WriteLineAsync($"  {type.Id}@{type.Version}  {type.Purpose}")
                    .ConfigureAwait(false);
            }

            await output.WriteLineAsync().ConfigureAwait(false);
            await output.WriteLineAsync("Capabilities:").ConfigureAwait(false);
            foreach (var capability in WorkflowCapabilityCatalog.Platform.Definitions)
            {
                await output.WriteLineAsync(
                        $"  {capability.Id}@{capability.Version}  {capability.Description}")
                    .ConfigureAwait(false);
            }

            return 0;
        }

        var discovery = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform)
            .Discover(arguments.Directory);

        foreach (var package in discovery.Packages)
        {
            await output.WriteLineAsync(
                    $"{package.Id} {package.Version} {package.RootDirectory}")
                .ConfigureAwait(false);
        }

        foreach (var diagnostic in discovery.Diagnostics)
        {
            var location = diagnostic.File is null ? string.Empty : $" [{diagnostic.File}]";
            await error.WriteLineAsync(
                    $"{diagnostic.Code}: {diagnostic.Message}{location}")
                .ConfigureAwait(false);
        }

        if (arguments.Action == WorkflowAction.List)
        {
            if (discovery.Packages.Count == 0 && discovery.Diagnostics.Count == 0)
            {
                await output.WriteLineAsync(
                        $"No workflow packages found in '{arguments.Directory}'.")
                    .ConfigureAwait(false);
            }

            return 0;
        }

        if (discovery.Packages.Count == 0 && discovery.Diagnostics.Count == 0)
        {
            await error.WriteLineAsync(
                    $"No workflow packages found in '{arguments.Directory}'.")
                .ConfigureAwait(false);
            return 3;
        }

        return discovery.Diagnostics.Count == 0 ? 0 : 3;
    }
}
