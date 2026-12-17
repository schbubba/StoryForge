namespace StoryForge.Core.Workflows;

/// <summary>
/// The step types this build supports. These are platform operations;
/// a workflow package composes them.
/// </summary>
public static class WorkflowStepTypes
{
    private const string DefaultMaxTokens = "8192";
    private const decimal MinimumMaxTokens = 256;
    private const decimal MaximumMaxTokens = 65536;
    private const string MaxTokensDescription =
        "Output token budget; default 8192 in a conductor run. A direct step call uses the provider default when this is absent.";

    /// <summary>All supported step types, in declaration order.</summary>
    public static IReadOnlyList<WorkflowStepTypeDefinition> Platform { get; } =
    [
        new(
            "text.generate",
            "1.0.0",
            "Generate text from a structured request.",
            "The runtime renders the configured template and generates text from the request and optional context.",
            [
                new("request", WorkflowDataKind.Object, true, "Structured request for the generation."),
                new("plan", WorkflowDataKind.Object, false, "Optional structured plan to follow."),
                new("context", WorkflowDataKind.Text, false, "Optional supporting text."),
                new("structuredContext", WorkflowDataKind.Object, false, "Optional structured context.")
            ],
            [
                new("text", WorkflowDataKind.Text, true, "Generated text.")
            ],
            [
                new("instruction", WorkflowFieldType.String, true, "Instruction passed to the runtime."),
                new("system", WorkflowFieldType.String, false, "Optional system prompt."),
                new("template", WorkflowFieldType.String, true, "User prompt template with {{name}} placeholders."),
                new("format", WorkflowFieldType.String, true, "Expected response format: json or text."),
                new("maxTokens", WorkflowFieldType.Integer, false, MaxTokensDescription, DefaultMaxTokens, MinimumMaxTokens, MaximumMaxTokens)
            ],
            new("python", ["text-generation"]),
            [
                new("request-non-empty", "The request object must contain at least one field.")
            ],
            ServiceKindPrefix: "inference",
            Operation: "chat"),
        new(
            "plan.generate",
            "1.0.0",
            "Produce a structured plan from a request.",
            "The runtime renders the configured template and produces a structured plan from the request and optional context.",
            [
                new("request", WorkflowDataKind.Object, true, "Structured request for the plan."),
                new("context", WorkflowDataKind.Object, false, "Optional structured context.")
            ],
            [
                new("plan", WorkflowDataKind.Object, true, "Structured plan.")
            ],
            [
                new("instruction", WorkflowFieldType.String, true, "Instruction passed to the runtime."),
                new("system", WorkflowFieldType.String, false, "Optional system prompt."),
                new("template", WorkflowFieldType.String, true, "User prompt template with {{name}} placeholders."),
                new("format", WorkflowFieldType.String, true, "Expected response format: json or text."),
                new("maxTokens", WorkflowFieldType.Integer, false, MaxTokensDescription, DefaultMaxTokens, MinimumMaxTokens, MaximumMaxTokens)
            ],
            new("python", ["text-generation"]),
            [
                new("request-non-empty", "The request object must contain at least one field.")
            ],
            ServiceKindPrefix: "inference",
            Operation: "chat"),
        new(
            "text.review",
            "1.0.0",
            "Review text against a rubric.",
            "The runtime reviews the supplied text with the configured rubric and returns a structured result.",
            [
                new("text", WorkflowDataKind.Text, true, "Text to review."),
                new("criteria", WorkflowDataKind.Object, false, "Optional structured criteria."),
                new("brief", WorkflowDataKind.Object, false, "Optional structured brief."),
                new("context", WorkflowDataKind.Object, false, "Optional structured context.")
            ],
            [
                new("result", WorkflowDataKind.Object, true, "Structured review result.")
            ],
            [
                new("rubric", WorkflowFieldType.String, true, "Rubric passed to the runtime."),
                new("system", WorkflowFieldType.String, false, "Optional system prompt."),
                new("template", WorkflowFieldType.String, true, "User prompt template with {{name}} placeholders."),
                new("format", WorkflowFieldType.String, true, "Expected response format: json or text."),
                new("maxTokens", WorkflowFieldType.Integer, false, MaxTokensDescription, DefaultMaxTokens, MinimumMaxTokens, MaximumMaxTokens)
            ],
            new("python", ["text-generation"]),
            [
                new("text-non-empty", "The reviewed text must not be empty.")
            ],
            ServiceKindPrefix: "inference",
            Operation: "chat"),
        new(
            "text.review",
            "1.1.0",
            "Review text or a document set against a rubric.",
            "The runtime reviews one text or a whole document set with the configured rubric and returns a structured result.",
            [
                new("text", WorkflowDataKind.Text, false, "Text to review."),
                new("documents", WorkflowDataKind.Object, false, "Optional document set to review as one product."),
                new("criteria", WorkflowDataKind.Object, false, "Optional structured criteria."),
                new("brief", WorkflowDataKind.Object, false, "Optional structured brief."),
                new("context", WorkflowDataKind.Object, false, "Optional structured context.")
            ],
            [
                new("result", WorkflowDataKind.Object, true, "Structured review result.")
            ],
            [
                new("rubric", WorkflowFieldType.String, true, "Rubric passed to the runtime."),
                new("system", WorkflowFieldType.String, false, "Optional system prompt."),
                new("template", WorkflowFieldType.String, true, "User prompt template with {{name}} placeholders."),
                new("format", WorkflowFieldType.String, true, "Expected response format: json or text."),
                new("maxTokens", WorkflowFieldType.Integer, false, MaxTokensDescription, DefaultMaxTokens, MinimumMaxTokens, MaximumMaxTokens)
            ],
            new("python", ["text-generation"]),
            [
                new("text-non-empty", "The reviewed text or document set must not be empty.")
            ],
            ServiceKindPrefix: "inference",
            Operation: "chat"),
        new(
            "text.validate",
            "1.0.0",
            "Check text against declared rules.",
            "The runtime checks word counts and regular expressions on one text or every file in a document set, and fails the step with a report of each failure.",
            [
                new("text", WorkflowDataKind.Text, false, "Text to check."),
                new("documents", WorkflowDataKind.Object, false, "Optional document set to check file by file.")
            ],
            [
                new("report", WorkflowDataKind.Object, true, "Word counts and pass state.")
            ],
            [
                new("minWords", WorkflowFieldType.Integer, false, "Minimum words per text or file."),
                new("maxWords", WorkflowFieldType.Integer, false, "Maximum words per text or file."),
                new("requiredPatterns", WorkflowFieldType.String, false, "Regular expressions that must match; one per line."),
                new("forbiddenPatterns", WorkflowFieldType.String, false, "Regular expressions that must not match; one per line.")
            ],
            new("python", ["validation"]),
            [
                new("validate-input", "Provide text or a document set.")
            ]),
        new(
            "template.render",
            "1.0.0",
            "Fill a text template without a model.",
            "The runtime fills each {{name}} and {{name.path}} placeholder from the step configuration and inputs and returns the text.",
            [
                new("data", WorkflowDataKind.Object, false, "Optional structured values for placeholders."),
                new("text", WorkflowDataKind.Text, false, "Optional text for placeholders.")
            ],
            [
                new("text", WorkflowDataKind.Text, true, "Rendered text.")
            ],
            [
                new("template", WorkflowFieldType.String, true, "Template with {{name}} or {{name.path}} placeholders.")
            ],
            new("python", ["templating"]),
            [
                new("template-non-empty", "The template must render to non-empty text.")
            ]),
        new(
            "svg.sanitize",
            "1.0.0",
            "Make an SVG self-contained.",
            "The runtime removes scripts, external links, images and font URLs, maps font families to generic families, and reports each replacement. An external reference is not a failure.",
            [
                new("svg", WorkflowDataKind.Text, true, "SVG markup.")
            ],
            [
                new("svg", WorkflowDataKind.Text, true, "Self-contained SVG."),
                new("replacements", WorkflowDataKind.Object, true, "Object with an items array of replacement notes.")
            ],
            [],
            new("python", ["deterministic-transform"]),
            [
                new("svg-document", "The input must contain one complete SVG document.")
            ]),
        new(
            "foreach.apply",
            "1.0.0",
            "Apply a deterministic operation to each item in a list.",
            "The runtime runs the configured operation once per item and returns one result per item in order, with the item index and id where available. Operations are select and template.",
            [
                new("items", WorkflowDataKind.Object, true, "Array of items, or an object with an items or files array."),
                new("context", WorkflowDataKind.Object, false, "Optional shared context for every item.")
            ],
            [
                new("result", WorkflowDataKind.Object, true, "Object with an items array of {id, index, result}, one per item.")
            ],
            [
                new("operation", WorkflowFieldType.String, true, "Deterministic operation: select or template."),
                new("fields", WorkflowFieldType.String, false, "Comma-separated dot paths for select."),
                new("template", WorkflowFieldType.String, false, "Template with {{item}}, {{index}} and optional {{context}} placeholders for template.")
            ],
            new("python", ["deterministic-transform"]),
            [
                new("foreach-items", "items must be a non-empty array of objects."),
                new("foreach-operation", "operation must be select or template, with fields for select or template for template.")
            ],
            new[] { "item", "index" }),
        new(
            "foreach.generate",
            "1.1.0",
            "Generate one text result per item.",
            "The runtime renders the template once per item, calls the model for each item and returns one result per item in order.",
            [
                new("items", WorkflowDataKind.Object, true, "Array of items, or an object with an items or files array."),
                new("context", WorkflowDataKind.Object, false, "Optional shared context for every item.")
            ],
            [
                new("results", WorkflowDataKind.Object, true, "Object with an items array of {id, text}, one per item.")
            ],
            [
                new("template", WorkflowFieldType.String, true, "Prompt template with {{item}}, {{index}} and optional {{context}} placeholders."),
                new("system", WorkflowFieldType.String, false, "Optional system prompt."),
                new("maxTokens", WorkflowFieldType.Integer, false, MaxTokensDescription, DefaultMaxTokens, MinimumMaxTokens, MaximumMaxTokens)
            ],
            new("python", ["text-generation"]),
            [
                new("foreach-items", "items must be a non-empty array of objects.")
            ],
            new[] { "item", "index" },
            ServiceKindPrefix: "inference",
            Operation: "chat"),
        new(
            "data.select",
            "1.0.0",
            "Pick fields from one object.",
            "The runtime reads each dot path from the source object and returns a flat object keyed by the last path segment.",
            [
                new("source", WorkflowDataKind.Object, true, "Object to read.")
            ],
            [
                new("result", WorkflowDataKind.Object, true, "Selected fields.")
            ],
            [
                new("fields", WorkflowFieldType.String, true, "Comma-separated dot paths.")
            ],
            new("python", ["deterministic-transform"]),
            [
                new("select-fields", "Every field must resolve, and the last path segments must be unique.")
            ]),
        new(
            "data.collect",
            "1.0.0",
            "Collect per-item results into a file set.",
            "The runtime maps each item with a name and text into one files array, so a per-item loop can feed a later step.",
            [
                new("source", WorkflowDataKind.Object, true, "Object with an items array of objects that have a name and text.")
            ],
            [
                new("result", WorkflowDataKind.Object, true, "Object with a files array of {name, mediaType, text}.")
            ],
            [
                new("nameField", WorkflowFieldType.String, false, "Item field to use as the file name; default id."),
                new("mediaType", WorkflowFieldType.String, false, "Media type for every file; default text/markdown.")
            ],
            new("python", ["deterministic-transform"]),
            [
                new("collect-items", "source.items must be a non-empty array of objects with a name and text.")
            ]),
        new(
            "data.merge",
            "1.0.0",
            "Merge two objects into one.",
            "The runtime deep-merges the overlay into the base object; arrays and scalars replace the base value.",
            [
                new("base", WorkflowDataKind.Object, true, "Object to merge into."),
                new("overlay", WorkflowDataKind.Object, true, "Object whose values win.")
            ],
            [
                new("result", WorkflowDataKind.Object, true, "Merged object.")
            ],
            [],
            new("python", ["deterministic-transform"]),
            [
                new("merge-objects", "Both inputs must be JSON objects.")
            ]),
        new(
            "media.generate",
            "1.0.0",
            "Generate one or more media assets for a list of items.",
            "The runtime calls a media engine once per item and stores each result as an artifact. One step covers image, speech, music, effect and video. Artifact writes are capped; a cap failure names the limit.",
            [
                new("items", WorkflowDataKind.Object, true, "Items to generate, each with an id and a prompt."),
                new("reference", WorkflowDataKind.Binary, false, "Optional stored artifact the engine may read.")
            ],
            [
                new("assets", WorkflowDataKind.Object, true, "Generated assets in item order.")
            ],
            [
                new("modality", WorkflowFieldType.String, true, "image, speech, music, sound_effect or video."),
                new("engine", WorkflowFieldType.String, false, "Optional media engine id."),
                new("seed", WorkflowFieldType.Integer, false, "Seed passed to the engine; default 0."),
                new("durationSeconds", WorkflowFieldType.Number, false, "Requested duration for audio or video."),
                new("width", WorkflowFieldType.Integer, false, "Requested width with height."),
                new("height", WorkflowFieldType.Integer, false, "Requested height with width."),
                new("sampleRateHz", WorkflowFieldType.Integer, false, "Requested sample rate for audio."),
                new("voiceId", WorkflowFieldType.String, false, "Voice for the speech modality."),
                new("style", WorkflowFieldType.String, false, "Optional style direction.")
            ],
            new("python", ["media-generation"]),
            [
                new("media-modality", "modality must be image, speech, music, sound_effect or video."),
                new("media-items", "Every item needs a non-empty id and prompt."),
                new("media-speech-text", "Speech items need text."),
                new("media-shape", "durationSeconds is refused for image; voiceId applies to speech only; width and height come together.")
            ],
            ServiceKindPrefix: "media",
            Operation: "generate"),
        new(
            "timeline.build",
            "1.0.0",
            "Build a frame-quantised timeline from shots and audio.",
            "The runtime lays the shots on one video track, places the voice, music and effect cues, and refuses gaps, overlaps and cues outside the timeline.",
            [
                new("shots", WorkflowDataKind.Object, true, "Shot list."),
                new("stills", WorkflowDataKind.Object, false, "Generated stills keyed by shot id."),
                new("voice", WorkflowDataKind.Object, false, "Optional generated voice assets."),
                new("music", WorkflowDataKind.Object, false, "Optional generated music assets."),
                new("effects", WorkflowDataKind.Object, false, "Optional generated effect assets."),
                new("style", WorkflowDataKind.Object, false, "Optional frame size and rate.")
            ],
            [
                new("timeline", WorkflowDataKind.Object, true, "Frame-quantised timeline.")
            ],
            [
                new("fps", WorkflowFieldType.Integer, false, "Frames per second; default 24."),
                new("width", WorkflowFieldType.Integer, false, "Frame width; default from style or 1920."),
                new("height", WorkflowFieldType.Integer, false, "Frame height; default from style or 1080."),
                new("sampleRateHz", WorkflowFieldType.Integer, false, "Audio sample rate; default 48000.")
            ],
            new("python", ["deterministic-transform"]),
            [
                new("timeline-shots", "Every shot needs an asset and a positive duration."),
                new("timeline-cues", "Every cue must fall inside the timeline."),
                new("timeline-frames", "The frame count must be an integer at the configured fps.")
            ]),
        new(
            "timeline.render",
            "1.0.0",
            "Render a timeline to one video file.",
            "The runtime runs ffmpeg over the timeline artifacts and stores one MP4. Artifact writes are capped; a cap failure names the limit.",
            [
                new("timeline", WorkflowDataKind.Object, true, "Timeline with artifact references.")
            ],
            [
                new("video", WorkflowDataKind.Binary, true, "Rendered video artifact.")
            ],
            [
                new("codec", WorkflowFieldType.String, false, "Video codec; default h264."),
                new("crf", WorkflowFieldType.Integer, false, "Constant rate factor; default 20."),
                new("audioBitrate", WorkflowFieldType.String, false, "Audio bitrate; default 192k.")
            ],
            new("python", ["media-render"]),
            [
                new("render-artifacts", "Every artifact named by the timeline must exist."),
                new("render-ffmpeg", "ffmpeg must be on PATH.")
            ]),
        new(
            "export.package",
            "1.0.0",
            "Package a rendered video and its manifest.",
            "The runtime copies the rendered MP4 into the artifact store and writes one JSON manifest with the hashes and source ids. Artifact writes are capped; a cap failure names the limit.",
            [
                new("video", WorkflowDataKind.Binary, true, "Rendered video artifact.")
            ],
            [
                new("video", WorkflowDataKind.Binary, true, "Exported video artifact."),
                new("manifest", WorkflowDataKind.Binary, true, "Export manifest JSON artifact.")
            ],
            [
                new("fileName", WorkflowFieldType.String, false, "Optional export file name.")
            ],
            new("python", ["media-render"]),
            [
                new("export-video", "The rendered video artifact must exist."),
                new("export-manifest", "The manifest must list the exported video.")
            ]),
        new(
            "bundle.package",
            "1.0.0",
            "Bundle named documents into one downloadable archive.",
            "The runtime writes every named text file, an optional README and an optional cover into one zip archive with a JSON manifest of names, hashes and byte lengths. The manifest fileCount counts the content files and excludes manifest.json. Artifact writes are capped; a cap failure names the limit.",
            [
                new("documents", WorkflowDataKind.Object, true, "Document set with a files array of name, mediaType and text."),
                new("readme", WorkflowDataKind.Text, false, "Optional README text for the archive root."),
                new("cover", WorkflowDataKind.Text, false, "Optional cover markup stored as cover.svg.")
            ],
            [
                new("bundle", WorkflowDataKind.Binary, true, "Zip archive artifact."),
                new("manifest", WorkflowDataKind.Binary, true, "Bundle manifest JSON artifact.")
            ],
            [
                new("fileName", WorkflowFieldType.String, false, "Optional archive file name recorded in the manifest.")
            ],
            new("python", ["packaging"]),
            [
                new("bundle-documents", "The document set needs at least one named file with unique safe names and non-empty text."),
                new("bundle-cover", "The optional cover must not collide with a document name.")
            ]),
        new(
            "evaluate",
            "1.0.0",
            "Evaluate conditions against a previous step output and optionally reroute on failure.",
            "The runtime evaluates a non-empty JSON array of deterministic conditions against declared fields of the source object and returns internal structured metadata with each condition result and explanation. A failed evaluation can route execution back to an upstream retryStep with evaluation feedback, up to maxRetries; when retries are exhausted the run fails with the failed explanations.",
            [
                new("source", WorkflowDataKind.Object, true, "Output object from an earlier step to evaluate.")
            ],
            [],
            [
                new("conditions", WorkflowFieldType.String, false, "JSON array of conditions. Each has id, field, operator, value and optional explanation. Use this or model."),
                new("model", WorkflowFieldType.String, false, "Package model path to validate the source object against. Use this or conditions."),
                new("method", WorkflowFieldType.String, false, "Evaluation method: deterministic for conditions or model for model validation."),
                new("retryStep", WorkflowFieldType.String, false, "Upstream step to run again when evaluation fails."),
                new("maxRetries", WorkflowFieldType.Integer, false, "Maximum automatic retries after a failed evaluation; default 0, at most 20.", "0", 0, 20)
            ],
            new("python", ["evaluation"]),
            [
                new("evaluation-conditions", "conditions must be a non-empty JSON array with supported operators, unique ids, scalar values and declared source fields."),
                new("evaluation-retry", "retryStep must name an upstream step of the source step, and maxRetries must be at least 1 when retryStep is set.")
            ]),
        new(
            "human.approval",
            "1.0.0",
            "Pause a run for a person to approve, reject or request changes.",
            "The host records the pause, the decision and the resume. The runtime handler exists for contract completeness; an approval releases the run, a rejection ends it as cancelled with approval.rejected, and a change request runs the configured reviseStep and its dependents again before it pauses again. Optional cover and readme inputs let one approval cover every file a later bundle packages.",
            [
                new("subject", WorkflowDataKind.Object, true, "What the person is asked to approve."),
                new("cover", WorkflowDataKind.Text, false, "Optional cover the approval also covers."),
                new("readme", WorkflowDataKind.Text, false, "Optional README the approval also covers.")
            ],
            [
                new("decision", WorkflowDataKind.Object, true, "The recorded decision.")
            ],
            [
                new("prompt", WorkflowFieldType.String, true, "Question shown to the person."),
                new("allowReject", WorkflowFieldType.Boolean, false, "Whether rejection is allowed; default true."),
                new("noteRequired", WorkflowFieldType.Boolean, false, "Whether a rejection needs a note; default false."),
                new("allowChanges", WorkflowFieldType.Boolean, false, "Whether a change request is allowed; default true."),
                new("reviseStep", WorkflowFieldType.String, false, "Step to run again when a person requests changes; required for a change request.")
            ],
            new("python", ["approval"]),
            [
                new("approval-prompt", "The approval prompt must not be empty.")
            ])
    ];
}
