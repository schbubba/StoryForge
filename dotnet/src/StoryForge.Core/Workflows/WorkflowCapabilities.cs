namespace StoryForge.Core.Workflows;

/// <summary>
/// The capabilities this build provides. A package declares the ones it needs;
/// the runtime must supply them before the package can run.
/// </summary>
public static class WorkflowCapabilities
{
    /// <summary>All supported capabilities, in declaration order.</summary>
    public static IReadOnlyList<WorkflowCapabilityDefinition> Platform { get; } =
    [
        new(
            "text-generation",
            "1.0.0",
            "Turn a structured request into text or a structured plan."),
        new(
            "validation",
            "1.0.0",
            "Check text or a document set against declared rules."),
        new(
            "templating",
            "1.0.0",
            "Fill a text template from step inputs with no provider."),
        new(
            "deterministic-transform",
            "1.0.0",
            "Run a deterministic transform in process with no provider."),
        new(
            "media-generation",
            "1.0.0",
            "Call a media engine for an image, speech, music, effect or video."),
        new(
            "media-render",
            "1.0.0",
            "Render a timeline to a video file with ffmpeg."),
        new(
            "evaluation",
            "1.0.0",
            "Evaluate conditions against a workflow step output and route bounded retries."),
        new(
            "approval",
            "1.0.0",
            "Pause a run for a person to approve or reject."),
        new(
            "packaging",
            "1.0.0",
            "Bundle named text files into one downloadable archive."),
    ];
}
