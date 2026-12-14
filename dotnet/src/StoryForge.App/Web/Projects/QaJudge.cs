using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Projects;

/// <summary>One model judgment result.</summary>
public sealed record QaJudgeResult(string Model, string Result);

/// <summary>Runs one bounded model judgment for a project summary.</summary>
public interface IQaJudge
{
    Task<QaJudgeResult> JudgeAsync(
        string projectId,
        QaSummaryDto summary,
        string? model,
        CancellationToken cancellationToken);
}

/// <summary>Asks the workflow runtime for one text review.</summary>
public sealed class RuntimeQaJudge : IQaJudge
{
    private const string Rubric =
        "Score the artifact set from 1 to 5 and name the weakest area.";

    private const string Template =
        "Review this project QA summary and return a JSON object with score and notes.\n\n{{text}}";

    private readonly IWorkflowStepRuntime _runtime;

    public RuntimeQaJudge(IWorkflowStepRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        _runtime = runtime;
    }

    public async Task<QaJudgeResult> JudgeAsync(
        string projectId,
        QaSummaryDto summary,
        string? model,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var response = await _runtime.ExecuteAsync(
                new WorkflowStepRequest(
                    "qa",
                    "qa",
                    "1.0.0",
                    "judgment",
                    "text.review",
                    "1.0.0",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["rubric"] = Rubric,
                        ["template"] = Template,
                        ["format"] = "json",
                    },
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                    {
                        ["text"] = JsonValue.Create(
                            JsonSerializer.Serialize(new
                            {
                                projectId,
                                summary.ArtifactFamilies,
                                summary.Approved,
                                summary.Rejected,
                                summary.Pending,
                                summary.Blockers,
                            })),
                    },
                    "result",
                    Model: model),
                cancellationToken)
            .ConfigureAwait(false);
        if (!response.Succeeded)
        {
            throw new InvalidOperationException(
                response.Diagnostics.Count == 0
                    ? "The model judgment failed."
                    : response.Diagnostics[0]);
        }

        return new QaJudgeResult(
            response.Model ?? model ?? "runtime",
            response.Outputs.TryGetValue("result", out var result)
                ? result?.ToJsonString() ?? string.Empty
                : string.Empty);
    }
}
