using System.Globalization;
using System.Text;
using System.Text.Json;
using StoryForge.App.Web.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Workflows;

/// <summary>
/// Stores editable drafts outside the discovery root and publishes validated
/// drafts as canonical, immutable workflow package versions.
/// </summary>
public sealed class WorkflowBuilderService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _root;
    private readonly string _draftsDirectory;
    private readonly string _temporaryDirectory;
    private readonly WorkflowPackageLoader _loader;
    private readonly WorkflowRunApi? _runApi;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public WorkflowBuilderService(
        string workflowsDirectory,
        string dataDirectory,
        WorkflowPackageLoader? loader = null,
        WorkflowRunApi? runApi = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        _root = Path.GetFullPath(workflowsDirectory);
        var builderData = Path.Combine(Path.GetFullPath(dataDirectory), "workflow-builder");
        _draftsDirectory = Path.Combine(builderData, "drafts");
        _temporaryDirectory = Path.Combine(builderData, "tmp");
        _loader = loader ?? new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        _runApi = runApi;
    }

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

    /// <summary>Lists saved drafts newest first.</summary>
    public IReadOnlyList<WorkflowBuilderDraftSummaryDto> ListDrafts()
    {
        var published = PublishedVersions();
        if (!Directory.Exists(_draftsDirectory))
        {
            return [];
        }

        var drafts = new List<WorkflowBuilderDraftSummaryDto>();
        foreach (var file in Directory.EnumerateFiles(_draftsDirectory, "*.json"))
        {
            var record = TryReadRecord(Path.GetFileNameWithoutExtension(file));
            if (record is null)
            {
                continue;
            }

            drafts.Add(new(
                record.DraftId,
                record.Id,
                record.Name,
                record.Version,
                record.Description,
                record.CreatedAt,
                record.UpdatedAt,
                VersionsFor(published, record.Id)));
        }

        return drafts
            .OrderByDescending(draft => draft.UpdatedAt)
            .ThenBy(draft => draft.DraftId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Returns one draft, or null when it does not exist.</summary>
    public WorkflowBuilderDraftDto? GetDraft(string draftId)
    {
        var record = TryReadRecord(draftId);
        return record is null
            ? null
            : WorkflowBuilderPackage.ToDto(
                record,
                VersionsFor(PublishedVersions(), record.Id));
    }

    /// <summary>Creates a draft from a starter template or a copy of a package.</summary>
    public WorkflowBuilderDraftDto CreateDraft(WorkflowBuilderCreateRequestDto? request)
    {
        request ??= new();
        var now = DateTimeOffset.UtcNow;
        var draftId = "draft-" + Guid.NewGuid().ToString("N")[..16];
        WorkflowBuilderDraftRecord record;
        if (!string.IsNullOrWhiteSpace(request.CopyFromId)
            || string.Equals(request.Template, "copy", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(request.CopyFromId))
            {
                throw new ArgumentException("copyFromId is required to copy a package.");
            }

            var discovery = _loader.Discover(_root);
            var package = discovery.Packages.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, request.CopyFromId.Trim(), StringComparison.Ordinal)
                && (string.IsNullOrWhiteSpace(request.CopyFromVersion)
                    || string.Equals(
                        candidate.Version,
                        request.CopyFromVersion.Trim(),
                        StringComparison.Ordinal)));
            if (package is null)
            {
                throw new KeyNotFoundException(
                    $"Workflow '{request.CopyFromId}@{request.CopyFromVersion}' was not found.");
            }

            record = WorkflowBuilderPackage.ToDraftRecord(
                package,
                draftId,
                WorkflowBuilderPackage.ReadAdditionalFiles(
                    package.RootDirectory,
                    package.Models.Select(model => model.SourcePath).ToArray()),
                now);
        }
        else
        {
            record = Starter(request.Template, draftId, now);
        }

        Save(record);
        return WorkflowBuilderPackage.ToDto(
            record,
            VersionsFor(PublishedVersions(), record.Id));
    }

    /// <summary>Replaces the editable content of one draft.</summary>
    public WorkflowBuilderDraftDto UpdateDraft(
        string draftId,
        WorkflowBuilderDraftContentDto content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var existing = ReadRecord(draftId);
        var now = DateTimeOffset.UtcNow;
        var updated = new WorkflowBuilderDraftRecord(
            existing.DraftId,
            string.IsNullOrWhiteSpace(content.Schema)
                ? WorkflowBuilderPackage.DefaultSchema
                : content.Schema.Trim(),
            content.Id?.Trim() ?? string.Empty,
            content.Name?.Trim() ?? string.Empty,
            content.Version?.Trim() ?? string.Empty,
            content.Description?.Trim() ?? string.Empty,
            NullIfBlank(content.Category),
            NullIfBlank(content.Subcategory),
            CopyDictionary(content.Metadata),
            (content.RequiredCapabilities ?? [])
                .Where(capability => !string.IsNullOrWhiteSpace(capability))
                .Select(capability => capability.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList(),
            NormalizeInputs(content.Inputs),
            NormalizeOutputs(content.Outputs),
            NormalizeModels(content.Models),
            NormalizeSteps(content.Steps),
            existing.CreatedAt,
            now,
            existing.AdditionalFiles);
        Save(updated);
        return WorkflowBuilderPackage.ToDto(
            updated,
            VersionsFor(PublishedVersions(), updated.Id));
    }

    /// <summary>Deletes one draft. Published packages are not touched.</summary>
    public bool DeleteDraft(string draftId)
    {
        var path = DraftPath(draftId);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    /// <summary>Validates one draft through the real package loader.</summary>
    public WorkflowBuilderValidationResponseDto ValidateDraft(string draftId)
    {
        var record = ReadRecord(draftId);
        var staging = NewTemporaryDirectory();
        try
        {
            var (_, diagnostics) = LoadRecord(record, staging, overrideVersion: null);
            return new(
                diagnostics.All(diagnostic => diagnostic.Severity != "error"),
                diagnostics);
        }
        finally
        {
            DeleteDirectory(staging);
        }
    }

    /// <summary>
    /// Validates a draft and publishes it as a new canonical package directory.
    /// An existing id@version is never overwritten.
    /// </summary>
    public WorkflowBuilderPublishResponseDto PublishDraft(string draftId)
    {
        var record = ReadRecord(draftId);
        var staging = NewTemporaryDirectory();
        try
        {
            var (package, diagnostics) = LoadRecord(record, staging, overrideVersion: null);
            var errors = diagnostics
                .Where(diagnostic => diagnostic.Severity == "error")
                .ToArray();
            if (package is null || errors.Length > 0)
            {
                throw new WorkflowBuilderValidationException(
                    "The workflow draft has validation errors and was not published.",
                    diagnostics);
            }

            _writeGate.Wait();
            try
            {
                var discovery = _loader.Discover(_root);
                if (discovery.Packages.Any(candidate =>
                    string.Equals(candidate.Id, package.Id, StringComparison.Ordinal)
                    && string.Equals(candidate.Version, package.Version, StringComparison.Ordinal)))
                {
                    throw new WorkflowBuilderConflictException(
                        $"Workflow '{package.Id}@{package.Version}' is already published and cannot be overwritten. Change the version to publish a new version.");
                }

                Directory.CreateDirectory(_root);
                var directoryName = $"{package.Id}-v{package.Version}";
                var target = Path.Combine(_root, directoryName);
                EnsureInsideRoot(target);
                if (Directory.Exists(target) || File.Exists(target))
                {
                    throw new WorkflowBuilderConflictException(
                        $"Package directory '{directoryName}' already exists. Change the workflow version.");
                }

                var verified = _loader.Load(staging);
                if (!verified.IsValid || verified.Package is null)
                {
                    var verification = WorkflowBuilderPackage.MapDiagnostics(
                        verified.Diagnostics,
                        new Dictionary<string, string>(
                            package.Models.Select(model => new KeyValuePair<string, string>(
                                model.SourcePath,
                                model.Id)),
                            StringComparer.OrdinalIgnoreCase),
                        package.Steps.Select(step => step.Id).ToArray());
                    throw new WorkflowBuilderValidationException(
                        "The workflow did not pass package validation after publishing.",
                        verification);
                }

                if (string.Equals(
                        Path.GetPathRoot(staging),
                        Path.GetPathRoot(target),
                        StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        // Same-volume move is atomic: the package appears whole or not at all.
                        Directory.Move(staging, target);
                    }
                    catch (IOException) when (Directory.Exists(target) || File.Exists(target))
                    {
                        throw new WorkflowBuilderConflictException(
                            $"Package directory '{directoryName}' already exists. Change the workflow version.");
                    }
                }
                else
                {
                    // Copy beside the discovery root first, verify it, then move it
                    // into place on the workflow volume. The parent directory is
                    // outside discovery, so a partial copy is never discoverable.
                    var sibling = Path.Combine(
                        Path.GetDirectoryName(_root) ?? _root,
                        $".{directoryName}.{Guid.NewGuid():N}.tmp");
                    try
                    {
                        WorkflowBuilderPackage.CopyDirectory(staging, sibling);
                        var copied = _loader.Load(sibling);
                        if (!copied.IsValid || copied.Package is null)
                        {
                            var verification = WorkflowBuilderPackage.MapDiagnostics(
                                copied.Diagnostics,
                                new Dictionary<string, string>(
                                    package.Models.Select(model => new KeyValuePair<string, string>(
                                        model.SourcePath,
                                        model.Id)),
                                    StringComparer.OrdinalIgnoreCase),
                                package.Steps.Select(step => step.Id).ToArray());
                            throw new WorkflowBuilderValidationException(
                                "The workflow did not pass package validation after publishing.",
                                verification);
                        }

                        try
                        {
                            Directory.Move(sibling, target);
                        }
                        catch (IOException) when (Directory.Exists(target) || File.Exists(target))
                        {
                            throw new WorkflowBuilderConflictException(
                                $"Package directory '{directoryName}' already exists. Change the workflow version.");
                        }
                    }
                    finally
                    {
                        WorkflowBuilderPackage.DeleteDirectory(sibling);
                    }
                }

                return new(
                    verified.Package.Id,
                    verified.Package.Version,
                    verified.Package.Name,
                    $"{directoryName}/workflow.yaml");
            }
            finally
            {
                _writeGate.Release();
            }
        }
        finally
        {
            DeleteDirectory(staging);
        }
    }

    /// <summary>Exports one draft as a portable canonical package zip.</summary>
    public WorkflowBuilderExportDto ExportDraft(string draftId)
    {
        var record = ReadRecord(draftId);
        var staging = NewTemporaryDirectory();
        try
        {
            WorkflowBuilderPackage.Materialize(record, staging);
            return new(
                $"{FileNamePart(record.Id, record.DraftId)}-{FileNamePart(record.Version, "draft")}.zip",
                "application/zip",
                WorkflowBuilderPackage.ZipDirectoryBase64(staging));
        }
        finally
        {
            DeleteDirectory(staging);
        }
    }

    /// <summary>Exports one already published package version.</summary>
    public WorkflowBuilderExportDto ExportPublished(string id, string version)
    {
        var discovery = _loader.Discover(_root);
        var package = discovery.Packages.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.Ordinal)
            && string.Equals(candidate.Version, version, StringComparison.Ordinal));
        if (package is null)
        {
            throw new KeyNotFoundException(
                $"Workflow '{id}@{version}' was not found or is not valid.");
        }

        return new(
            $"{FileNamePart(package.Id, "workflow")}-{FileNamePart(package.Version, "version")}.zip",
            "application/zip",
            WorkflowBuilderPackage.ZipDirectoryBase64(package.RootDirectory));
    }

    /// <summary>Imports a portable package archive as a new editable draft.</summary>
    public WorkflowBuilderDraftDto ImportDraft(WorkflowBuilderImportRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ContentBase64))
        {
            throw new ArgumentException("contentBase64 is required.");
        }

        var extraction = NewTemporaryDirectory();
        try
        {
            string root;
            try
            {
                root = WorkflowBuilderPackage.ExtractPackage(
                    request.ContentBase64,
                    extraction);
            }
            catch (InvalidDataException exception)
            {
                throw new ArgumentException(
                    $"The package archive could not be read: {exception.Message}",
                    nameof(request),
                    exception);
            }

            var loaded = _loader.Load(root);
            if (!loaded.IsValid || loaded.Package is null)
            {
                var modelIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (loaded.Package is not null)
                {
                    foreach (var model in loaded.Package.Models)
                    {
                        modelIds[model.SourcePath] = model.Id;
                    }
                }

                var diagnostics = WorkflowBuilderPackage.MapDiagnostics(
                    loaded.Diagnostics,
                    modelIds,
                    []);
                throw new WorkflowBuilderValidationException(
                    "The imported package is not valid.",
                    diagnostics);
            }

            var package = loaded.Package;
            var draftId = "draft-" + Guid.NewGuid().ToString("N")[..16];
            var now = DateTimeOffset.UtcNow;
            var record = WorkflowBuilderPackage.ToDraftRecord(
                package,
                draftId,
                WorkflowBuilderPackage.ReadAdditionalFiles(
                    root,
                    package.Models.Select(model => model.SourcePath).ToArray()),
                now);
            Save(record);
            return WorkflowBuilderPackage.ToDto(
                record,
                VersionsFor(PublishedVersions(), record.Id));
        }
        finally
        {
            DeleteDirectory(extraction);
        }
    }

    /// <summary>Lists every discovered version of one workflow id, newest first.</summary>
    public IReadOnlyList<WorkflowPackageSummaryDto> ListVersions(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return [];
        }

        var discovery = _loader.Discover(_root);
        return discovery.Packages
            .Where(package => string.Equals(package.Id, id.Trim(), StringComparison.Ordinal))
            .OrderByDescending(package => package.Version, VersionComparer.Instance)
            .Select(Summary)
            .ToArray();
    }

    /// <summary>
    /// Starts a draft test run through the normal run API. The test package uses
    /// the same id and a version suffixed with "-draft", so the run is clearly
    /// distinct from a published version and is never discovered or published.
    /// </summary>
    public async Task<(WorkflowRunStartResponseDto? Response, string? Error)> TestDraftAsync(
        string draftId,
        WorkflowBuilderTestRunRequestDto request,
        CancellationToken cancellationToken = default,
        string? ownerUserId = null,
        string? initiatedByUserId = null,
        string? executingServiceIdentityId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_runApi is null)
        {
            throw new InvalidOperationException("This host cannot start draft test runs.");
        }

        if (request.Inputs is { } inputs
            && inputs.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
        {
            throw new ArgumentException("Workflow inputs must be a JSON object.");
        }

        var record = ReadRecord(draftId);
        var validation = NewTemporaryDirectory();
        try
        {
            var (_, diagnostics) = LoadRecord(record, validation, overrideVersion: null);
            if (diagnostics.Any(diagnostic => diagnostic.Severity == "error"))
            {
                throw new WorkflowBuilderValidationException(
                    "Fix the validation errors before you start a draft test run.",
                    diagnostics);
            }
        }
        finally
        {
            DeleteDirectory(validation);
        }

        var staging = NewTemporaryDirectory();
        try
        {
            var testVersion = TestVersion(record.Id, record.Version);
            var (package, diagnostics) = LoadRecord(record, staging, testVersion);
            if (package is null
                || diagnostics.Any(diagnostic => diagnostic.Severity == "error"))
            {
                throw new WorkflowBuilderValidationException(
                    "The workflow draft could not be prepared for a test run.",
                    diagnostics);
            }

            var start = new WorkflowRunStartRequestDto(
                package.Id,
                package.Version,
                request.Inputs,
                request.Provider,
                request.Model,
                request.ProjectId,
                request.Connections);
            return await _runApi
                .StartPackageAsync(
                    package,
                    start,
                    cancellationToken,
                    ownerUserId,
                    initiatedByUserId,
                    executingServiceIdentityId)
                .ConfigureAwait(false);
        }
        finally
        {
            DeleteDirectory(staging);
        }
    }

    private WorkflowBuilderDraftRecord Starter(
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

    private (WorkflowPackage? Package, List<WorkflowBuilderDiagnosticDto> Diagnostics)
        LoadRecord(
            WorkflowBuilderDraftRecord record,
            string destination,
            string? overrideVersion)
    {
        var modelIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var diagnostics = WorkflowBuilderPackage.Materialize(
            record,
            destination,
            overrideVersion,
            modelIds);
        var loaded = _loader.Load(destination);
        diagnostics.AddRange(WorkflowBuilderPackage.MapDiagnostics(
            loaded.Diagnostics,
            modelIds,
            record.Steps
                .Select(step => step.Id)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .ToArray()));
        return (loaded.Package, diagnostics);
    }

    private Dictionary<string, List<string>> PublishedVersions()
    {
        var discovery = _loader.Discover(_root);
        return discovery.Packages
            .GroupBy(package => package.Id, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(package => package.Version)
                    .OrderByDescending(version => version, VersionComparer.Instance)
                    .ToList(),
                StringComparer.Ordinal);
    }

    private static IReadOnlyList<string> VersionsFor(
        IReadOnlyDictionary<string, List<string>> published,
        string id) =>
        !string.IsNullOrWhiteSpace(id)
        && published.TryGetValue(id.Trim(), out var versions)
            ? versions
            : [];

    private WorkflowPackageSummaryDto Summary(WorkflowPackage package)
    {
        var relative = Path.GetRelativePath(_root, package.RootDirectory);
        return new(
            package.Id,
            package.Name,
            package.Version,
            package.Description,
            NullIfBlank(package.Category),
            NullIfBlank(package.Subcategory),
            string.IsNullOrEmpty(relative) ? "." : relative.Replace('\\', '/'),
            package.Metadata);
    }

    private WorkflowBuilderDraftRecord ReadRecord(string draftId) =>
        TryReadRecord(draftId)
        ?? throw new KeyNotFoundException($"Workflow draft '{draftId}' was not found.");

    private WorkflowBuilderDraftRecord? TryReadRecord(string draftId)
    {
        var path = DraftPath(draftId);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var record = JsonSerializer.Deserialize<WorkflowBuilderDraftRecord>(
                File.ReadAllText(path, Encoding.UTF8),
                Json);
            if (record is null)
            {
                return null;
            }

            return record with
            {
                DraftId = draftId,
                Schema = string.IsNullOrWhiteSpace(record.Schema)
                    ? WorkflowBuilderPackage.DefaultSchema
                    : record.Schema,
                Metadata = record.Metadata
                    ?? new Dictionary<string, string>(StringComparer.Ordinal),
                RequiredCapabilities = record.RequiredCapabilities ?? [],
                Inputs = record.Inputs ?? [],
                Outputs = record.Outputs ?? [],
                Models = record.Models ?? [],
                Steps = record.Steps ?? [],
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void Save(WorkflowBuilderDraftRecord record)
    {
        Directory.CreateDirectory(_draftsDirectory);
        var path = DraftPath(record.DraftId);
        var temporary = Path.Combine(
            _draftsDirectory,
            $".{record.DraftId}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(record, Json),
            new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    private string DraftPath(string draftId)
    {
        if (string.IsNullOrWhiteSpace(draftId)
            || draftId.Length > 64
            || !draftId.All(character =>
                char.IsAsciiLetterLower(character)
                || char.IsAsciiDigit(character)
                || character == '-')
            || draftId[0] == '-')
        {
            throw new ArgumentException("A valid draft id is required.", nameof(draftId));
        }

        return Path.Combine(_draftsDirectory, draftId + ".json");
    }

    private string NewTemporaryDirectory()
    {
        var path = Path.Combine(_temporaryDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void EnsureInsideRoot(string target)
    {
        var relative = Path.GetRelativePath(_root, target);
        if (relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            throw new ArgumentException("The published package must stay inside the workflow root.");
        }
    }

    private string TestVersion(string? id, string? version)
    {
        var baseVersion = string.IsNullOrWhiteSpace(version)
            ? "0.0.0"
            : version.Trim();
        var candidate = $"{baseVersion}-draft";
        var published = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(id))
        {
            foreach (var package in _loader.Discover(_root).Packages)
            {
                if (string.Equals(package.Id, id.Trim(), StringComparison.Ordinal))
                {
                    published.Add(package.Version);
                }
            }
        }

        var suffix = 2;
        while (published.Contains(candidate))
        {
            candidate = $"{baseVersion}-draft-{suffix}";
            suffix++;
        }

        return candidate;
    }

    private static List<WorkflowInputDto> NormalizeInputs(
        IReadOnlyList<WorkflowInputDto>? inputs) =>
        (inputs ?? [])
            .Where(input => input is not null)
            .Select(input => new WorkflowInputDto(
                input.Name?.Trim() ?? string.Empty,
                input.Model?.Trim() ?? string.Empty,
                input.Required,
                NullIfBlank(input.Description)))
            .ToList();

    private static List<WorkflowOutputDto> NormalizeOutputs(
        IReadOnlyList<WorkflowOutputDto>? outputs) =>
        (outputs ?? [])
            .Where(output => output is not null)
            .Select(output => new WorkflowOutputDto(
                output.Name?.Trim() ?? string.Empty,
                output.Model?.Trim() ?? string.Empty,
                output.From?.Trim() ?? string.Empty))
            .ToList();

    private static List<WorkflowModelDto> NormalizeModels(
        IReadOnlyList<WorkflowModelDto>? models) =>
        (models ?? [])
            .Where(model => model is not null)
            .Select(model =>
            {
                var id = model.Id?.Trim() ?? string.Empty;
                var path = model.Path?.Trim() ?? string.Empty;
                if (path.Length == 0 && WorkflowContractRules.IsSlug(id))
                {
                    path = $"models/{id}.yaml";
                }

                return new WorkflowModelDto(
                    id,
                    model.Name?.Trim() ?? string.Empty,
                    model.Version?.Trim() ?? string.Empty,
                    model.Kind?.Trim().ToLowerInvariant() ?? string.Empty,
                    model.Description?.Trim() ?? string.Empty,
                    path,
                    (model.Fields ?? [])
                        .Where(field => field is not null)
                        .Select(field => new WorkflowModelFieldDto(
                            field.Name?.Trim() ?? string.Empty,
                            field.Type?.Trim().ToLowerInvariant() ?? string.Empty,
                            field.Required,
                            NullIfBlank(field.Description),
                            NullIfBlank(field.Model),
                            field.Items is null
                                ? null
                                : new WorkflowModelArrayItemDto(
                                    field.Items.Type?.Trim().ToLowerInvariant() ?? string.Empty,
                                    NullIfBlank(field.Items.Model)),
                            CopyDictionary(field.Constraints)))
                        .ToList());
            })
            .ToList();

    private static List<WorkflowStepDto> NormalizeSteps(
        IReadOnlyList<WorkflowStepDto>? steps) =>
        (steps ?? [])
            .Where(step => step is not null)
            .Select(step => new WorkflowStepDto(
                step.Id?.Trim() ?? string.Empty,
                step.Type?.Trim() ?? string.Empty,
                step.Version?.Trim() ?? string.Empty,
                step.Description?.Trim() ?? string.Empty,
                CopyDictionary(step.Metadata),
                CopyDictionary(step.Configuration),
                (step.Inputs ?? [])
                    .Where(input => input is not null)
                    .Select(input => new WorkflowStepInputDto(
                        input.Name?.Trim() ?? string.Empty,
                        NullIfBlank(input.Model),
                        NullIfBlank(input.From)))
                    .ToList(),
                (step.Outputs ?? [])
                    .Where(output => output is not null)
                    .Select(output => new WorkflowStepOutputDto(
                        output.Name?.Trim() ?? string.Empty,
                        output.Model?.Trim() ?? string.Empty))
                    .ToList(),
                (step.DependsOn ?? [])
                    .Where(dependency => !string.IsNullOrWhiteSpace(dependency))
                    .Select(dependency => dependency.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToList(),
                NullIfBlank(step.When),
                NullIfBlank(step.ServiceKind),
                NullIfBlank(step.Operation)))
            .ToList();

    private static Dictionary<string, string> CopyDictionary(
        IReadOnlyDictionary<string, string>? source)
    {
        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in source ?? new Dictionary<string, string>())
        {
            copy[pair.Key] = pair.Value ?? string.Empty;
        }

        return copy;
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FileNamePart(string? value, string fallback)
    {
        var cleaned = string.IsNullOrWhiteSpace(value)
            ? fallback
            : value.Trim().ToLowerInvariant();
        var result = new string(cleaned
            .Select(character => char.IsAsciiLetterOrDigit(character)
                || character is '.' or '-' or '_'
                    ? character
                    : '-')
            .ToArray());
        return result.Trim('-', '.') is { Length: > 0 } safe ? safe : fallback;
    }

    private sealed class VersionComparer : IComparer<string>
    {
        public static readonly VersionComparer Instance = new();

        public int Compare(string? left, string? right)
        {
            var (leftCore, leftSuffix) = Split(left);
            var (rightCore, rightSuffix) = Split(right);
            var core = leftCore.CompareTo(rightCore);
            if (core != 0)
            {
                return core;
            }

            if (leftSuffix.Length == 0 && rightSuffix.Length == 0)
            {
                return 0;
            }

            if (leftSuffix.Length == 0)
            {
                return 1;
            }

            if (rightSuffix.Length == 0)
            {
                return -1;
            }

            return StringComparer.Ordinal.Compare(leftSuffix, rightSuffix);
        }

        private static (Version Core, string Suffix) Split(string? value)
        {
            var text = value?.Trim() ?? string.Empty;
            var dash = text.IndexOf('-');
            var core = dash >= 0 ? text[..dash] : text;
            var suffix = dash >= 0 ? text[(dash + 1)..] : string.Empty;
            var parts = core.Split('.');
            var major = 0;
            var minor = 0;
            var patch = 0;
            if (parts.Length > 0)
            {
                int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major);
            }

            if (parts.Length > 1)
            {
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor);
            }

            if (parts.Length > 2)
            {
                int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch);
            }

            return (new Version(major, minor, patch), suffix);
        }
    }
}
