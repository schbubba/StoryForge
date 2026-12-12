namespace StoryForge.Core.Workflows;

/// <summary>
/// The step types this build supports. These are platform operations, not
/// short-drama definitions; a workflow package composes them.
/// </summary>
public static class WorkflowStepTypes
{
    /// <summary>All supported step types, in declaration order.</summary>
    public static IReadOnlyList<WorkflowStepTypeDefinition> Platform { get; } =
    [
        new(
            "text.generate",
            "1.0.0",
            "Generate text from a structured request.",
            "The runtime renders the configured instruction and generates text from the request and optional context.",
            [
                new("request", WorkflowDataKind.Object, true, "Structured request for the generation."),
                new("plan", WorkflowDataKind.Object, false, "Optional structured plan to follow."),
                new("context", WorkflowDataKind.Text, false, "Optional supporting text.")
            ],
            [
                new("text", WorkflowDataKind.Text, true, "Generated text.")
            ],
            [
                new("instruction", WorkflowFieldType.String, true, "Instruction passed to the runtime.")
            ],
            new("python", ["text-generation"]),
            [
                new("request-non-empty", "The request object must contain at least one field.")
            ]),
        new(
            "plan.generate",
            "1.0.0",
            "Produce a structured plan from a request.",
            "The runtime renders the configured instruction and produces a structured plan from the request and optional context.",
            [
                new("request", WorkflowDataKind.Object, true, "Structured request for the plan."),
                new("context", WorkflowDataKind.Object, false, "Optional structured context.")
            ],
            [
                new("plan", WorkflowDataKind.Object, true, "Structured plan.")
            ],
            [
                new("instruction", WorkflowFieldType.String, true, "Instruction passed to the runtime.")
            ],
            new("python", ["text-generation"]),
            [
                new("request-non-empty", "The request object must contain at least one field.")
            ]),
        new(
            "text.review",
            "1.0.0",
            "Review text against a rubric.",
            "The runtime reviews the supplied text with the configured rubric and returns a structured result.",
            [
                new("text", WorkflowDataKind.Text, true, "Text to review."),
                new("criteria", WorkflowDataKind.Object, false, "Optional structured criteria.")
            ],
            [
                new("result", WorkflowDataKind.Object, true, "Structured review result.")
            ],
            [
                new("rubric", WorkflowFieldType.String, true, "Rubric passed to the runtime.")
            ],
            new("python", ["text-generation"]),
            [
                new("text-non-empty", "The reviewed text must not be empty.")
            ])
    ];
}
