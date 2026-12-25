namespace StoryForge.App.Web.Workflows;

public sealed partial class WorkflowBuilderService
{
    /// <summary>The starter templates the create flow can offer.</summary>
    public IReadOnlyList<WorkflowBuilderTemplateDto> Templates() =>
    [
        new(
            "blank",
            "Blank workflow",
            "Start with no models, inputs or steps."),
        new(
            "text-generation",
            "Text generation starter",
            "One input, one model, one text.generate step and one final output."),
        new(
            "review-pipeline",
            "Draft and review starter",
            "A text.generate step followed by a text.review step with a final output."),
    ];

}
