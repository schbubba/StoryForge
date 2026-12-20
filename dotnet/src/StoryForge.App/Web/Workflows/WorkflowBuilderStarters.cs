namespace StoryForge.App.Web.Workflows;

/// <summary>Builds the editable starter drafts offered by the workflow builder.</summary>
internal static class WorkflowBuilderStarters
{
    internal static WorkflowBuilderDraftRecord Create(
        string? template,
        string draftId,
        DateTimeOffset now)
    {
        var selected = string.IsNullOrWhiteSpace(template)
            ? "blank"
            : template.Trim().ToLowerInvariant();
        return selected switch
        {
            "blank" => Blank(draftId, now),
            "text-generation" => TextGenerationStarter(draftId, now),
            "review-pipeline" => ReviewPipelineStarter(draftId, now),
            _ => throw new ArgumentException(
                $"Unknown workflow template '{template}'. Use blank, text-generation, review-pipeline or copy."),
        };
    }

    private static WorkflowBuilderDraftRecord Blank(
        string draftId,
        DateTimeOffset now) => new(
            draftId,
            WorkflowBuilderPackage.DefaultSchema,
            string.Empty,
            string.Empty,
            "1.0.0",
            string.Empty,
            null,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal),
            [],
            [],
            [],
            [],
            [],
            now,
            now);

    private static WorkflowBuilderDraftRecord TextGenerationStarter(
        string draftId,
        DateTimeOffset now)
    {
        const string requestPath = "models/request.yaml";
        const string responsePath = "models/response.yaml";
        return new WorkflowBuilderDraftRecord(
            draftId,
            WorkflowBuilderPackage.DefaultSchema,
            "text-workflow",
            "Text generation workflow",
            "1.0.0",
            "Generates a text response from a short brief.",
            "general",
            null,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ["text-generation@1.0.0"],
            [
                new WorkflowInputDto(
                    "brief",
                    requestPath,
                    true,
                    "The brief for the generated text."),
            ],
            [
                new WorkflowOutputDto("text", responsePath, "generate.text"),
            ],
            [
                new WorkflowModelDto(
                    "request",
                    "Request",
                    "1.0.0",
                    "object",
                    "The brief supplied to the text step.",
                    requestPath,
                    [
                        new WorkflowModelFieldDto(
                            "topic",
                            "string",
                            true,
                            "What the output should cover.",
                            null,
                            null,
                            new Dictionary<string, string>(StringComparer.Ordinal)),
                        new WorkflowModelFieldDto(
                            "details",
                            "string",
                            false,
                            "Optional details to include.",
                            null,
                            null,
                            new Dictionary<string, string>(StringComparer.Ordinal)),
                    ]),
                new WorkflowModelDto(
                    "response",
                    "Response text",
                    "1.0.0",
                    "text",
                    "Generated response text.",
                    responsePath,
                    []),
            ],
            [
                new WorkflowStepDto(
                    "generate",
                    "text.generate",
                    "1.0.0",
                    "Generate the response from the brief.",
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["instruction"] = "Write a clear response from the brief.",
                        ["template"] = "{{instruction}}\n\nBrief:\n{{request}}",
                        ["format"] = "text",
                    },
                    [
                        new WorkflowStepInputDto("request", requestPath, "inputs.brief"),
                    ],
                    [
                        new WorkflowStepOutputDto("text", responsePath),
                    ],
                    [],
                    null),
            ],
            now,
            now);
    }

    private static WorkflowBuilderDraftRecord ReviewPipelineStarter(
        string draftId,
        DateTimeOffset now)
    {
        const string requestPath = "models/request.yaml";
        const string draftPath = "models/draft.yaml";
        const string reviewPath = "models/review.yaml";
        return new WorkflowBuilderDraftRecord(
            draftId,
            WorkflowBuilderPackage.DefaultSchema,
            "review-workflow",
            "Draft and review workflow",
            "1.0.0",
            "Drafts a response from a brief and reviews it with a rubric.",
            "general",
            null,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ["text-generation@1.0.0"],
            [
                new WorkflowInputDto(
                    "brief",
                    requestPath,
                    true,
                    "The brief for the draft."),
            ],
            [
                new WorkflowOutputDto("review", reviewPath, "review.result"),
            ],
            [
                new WorkflowModelDto(
                    "request",
                    "Request",
                    "1.0.0",
                    "object",
                    "The brief supplied to the workflow.",
                    requestPath,
                    [
                        new WorkflowModelFieldDto(
                            "title",
                            "string",
                            true,
                            "Working title.",
                            null,
                            null,
                            new Dictionary<string, string>(StringComparer.Ordinal)),
                        new WorkflowModelFieldDto(
                            "premise",
                            "string",
                            true,
                            "What the draft should cover.",
                            null,
                            null,
                            new Dictionary<string, string>(StringComparer.Ordinal)),
                    ]),
                new WorkflowModelDto(
                    "draft",
                    "Draft text",
                    "1.0.0",
                    "text",
                    "Generated draft text.",
                    draftPath,
                    []),
                new WorkflowModelDto(
                    "review",
                    "Review result",
                    "1.0.0",
                    "object",
                    "Structured review of the draft.",
                    reviewPath,
                    [
                        new WorkflowModelFieldDto(
                            "score",
                            "integer",
                            true,
                            "Overall score from 1 to 5.",
                            null,
                            null,
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["minimum"] = "1",
                                ["maximum"] = "5",
                            }),
                        new WorkflowModelFieldDto(
                            "notes",
                            "string",
                            true,
                            "Short review notes.",
                            null,
                            null,
                            new Dictionary<string, string>(StringComparer.Ordinal)),
                    ]),
            ],
            [
                new WorkflowStepDto(
                    "draft",
                    "text.generate",
                    "1.0.0",
                    "Draft the response from the brief.",
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["instruction"] = "Write a clear draft from the brief.",
                        ["template"] = "{{instruction}}\n\nBrief:\n{{request}}",
                        ["format"] = "text",
                    },
                    [
                        new WorkflowStepInputDto("request", requestPath, "inputs.brief"),
                    ],
                    [
                        new WorkflowStepOutputDto("text", draftPath),
                    ],
                    [],
                    null),
                new WorkflowStepDto(
                    "review",
                    "text.review",
                    "1.0.0",
                    "Review the draft against the brief.",
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["rubric"] = "Check clarity, completeness and usefulness.",
                        ["template"] =
                            "{{rubric}}\n\nDraft:\n{{text}}\n\nBrief:\n{{brief}}\n\nReturn one JSON object with score and notes.",
                        ["format"] = "json",
                    },
                    [
                        new WorkflowStepInputDto("text", draftPath, "draft.text"),
                        new WorkflowStepInputDto("brief", requestPath, "inputs.brief"),
                    ],
                    [
                        new WorkflowStepOutputDto("result", reviewPath),
                    ],
                    ["draft"],
                    null),
            ],
            now,
            now);
    }
}
