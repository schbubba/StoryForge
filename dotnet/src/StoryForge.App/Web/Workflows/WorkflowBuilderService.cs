using System.Text;
using System.Text.Json;
using StoryForge.App.Security;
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

    private readonly string _dataDirectory;
    private readonly WorkflowCatalog _catalog;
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

        _dataDirectory = Path.GetFullPath(dataDirectory);
        _loader = loader ?? new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        _catalog = new WorkflowCatalog(workflowsDirectory, _dataDirectory, _loader);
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

    /// <summary>Lists saved drafts for one organization, newest first.</summary>
    public IReadOnlyList<WorkflowBuilderDraftSummaryDto> ListDrafts(string organizationId)
    {
        var published = PublishedVersions(organizationId);
        var draftsDirectory = DraftsDirectory(organizationId);
        if (!Directory.Exists(draftsDirectory))
        {
            return [];
        }

        var drafts = new List<WorkflowBuilderDraftSummaryDto>();
        foreach (var file in Directory.EnumerateFiles(draftsDirectory, "*.json"))
        {
            var record = TryReadRecord(organizationId, Path.GetFileNameWithoutExtension(file));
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

    /// <summary>Returns one draft in the active organization, or null when it does not exist.</summary>
    public WorkflowBuilderDraftDto? GetDraft(string organizationId, string draftId)
    {
        var record = TryReadRecord(organizationId, draftId);
        return record is null
            ? null
            : WorkflowBuilderPackage.ToDto(
                record,
                VersionsFor(PublishedVersions(organizationId), record.Id));
    }

    /// <summary>Creates a draft from a starter template or a copy of a visible package.</summary>
    public WorkflowBuilderDraftDto CreateDraft(
        string organizationId,
        WorkflowBuilderCreateRequestDto? request)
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

            var discovery = _catalog.Discover(organizationId);
            var package = discovery.Packages.FirstOrDefault(candidate =>
                string.Equals(candidate.Package.Id, request.CopyFromId.Trim(), StringComparison.Ordinal)
                && (string.IsNullOrWhiteSpace(request.CopyFromVersion)
                    || string.Equals(
                        candidate.Package.Version,
                        request.CopyFromVersion.Trim(),
                        StringComparison.Ordinal)))?.Package;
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
            record = WorkflowBuilderStarters.Create(request.Template, draftId, now);
        }

        Save(organizationId, record);
        return WorkflowBuilderPackage.ToDto(
            record,
            VersionsFor(PublishedVersions(organizationId), record.Id));
    }

    /// <summary>Replaces the editable content of one draft in the active organization.</summary>
    public WorkflowBuilderDraftDto UpdateDraft(
        string organizationId,
        string draftId,
        WorkflowBuilderDraftContentDto content,
        string? ifMatch = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        _writeGate.Wait();
        try
        {
            var existing = ReadRecord(organizationId, draftId);
            var currentEtag = WorkflowDraftEtags.For(existing.DraftId, existing.UpdatedAt);
            if (!WorkflowDraftEtags.MatchesIfMatch(ifMatch, currentEtag))
            {
                throw new WorkflowBuilderPreconditionException(
                    "The workflow draft changed since you read it. Reload the latest draft and apply your edits again.");
            }

            var now = DateTimeOffset.UtcNow;
            if (now <= existing.UpdatedAt)
            {
                now = existing.UpdatedAt.AddTicks(1);
            }

            var updated = new WorkflowBuilderDraftRecord(
                existing.DraftId,
                string.IsNullOrWhiteSpace(content.Schema)
                    ? WorkflowBuilderPackage.DefaultSchema
                    : content.Schema.Trim(),
                content.Id?.Trim() ?? string.Empty,
                content.Name?.Trim() ?? string.Empty,
                content.Version?.Trim() ?? string.Empty,
                content.Description?.Trim() ?? string.Empty,
                WorkflowBuilderNormalization.NullIfBlank(content.Category),
                WorkflowBuilderNormalization.NullIfBlank(content.Subcategory),
                WorkflowBuilderNormalization.CopyDictionary(content.Metadata),
                (content.RequiredCapabilities ?? [])
                    .Where(capability => !string.IsNullOrWhiteSpace(capability))
                    .Select(capability => capability.Trim())
                    .Distinct(StringComparer.Ordinal)
                    .ToList(),
                WorkflowBuilderNormalization.NormalizeInputs(content.Inputs),
                WorkflowBuilderNormalization.NormalizeOutputs(content.Outputs),
                WorkflowBuilderNormalization.NormalizeModels(content.Models),
                WorkflowBuilderNormalization.NormalizeSteps(content.Steps),
                existing.CreatedAt,
                now,
                existing.AdditionalFiles);
            Save(organizationId, updated);
            return WorkflowBuilderPackage.ToDto(
                updated,
                VersionsFor(PublishedVersions(organizationId), updated.Id));
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Deletes one draft in the active organization. Published packages are not touched.</summary>
    public bool DeleteDraft(string organizationId, string draftId)
    {
        var path = DraftPath(organizationId, draftId);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    /// <summary>Validates one draft in the active organization through the real package loader.</summary>
    public WorkflowBuilderValidationResponseDto ValidateDraft(string organizationId, string draftId)
    {
        var record = ReadRecord(organizationId, draftId);
        var staging = NewTemporaryDirectory(organizationId);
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
    public WorkflowBuilderPublishResponseDto PublishDraft(string organizationId, string draftId)
    {
        var record = ReadRecord(organizationId, draftId);
        var staging = NewTemporaryDirectory(organizationId);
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
                var discovery = _catalog.Discover(organizationId);
                if (discovery.CollidingIds.Contains(package.Id)
                    || discovery.Packages.Any(candidate =>
                        candidate.Scope == WorkflowScopes.Installation
                        && string.Equals(candidate.Package.Id, package.Id, StringComparison.Ordinal)))
                {
                    throw new WorkflowBuilderConflictException(
                        $"Workflow id '{package.Id}' is reserved by an installation package. Choose a new id.");
                }

                if (discovery.Packages.Any(candidate =>
                    candidate.Scope == WorkflowScopes.Organization
                    && string.Equals(candidate.Package.Id, package.Id, StringComparison.Ordinal)
                    && string.Equals(candidate.Package.Version, package.Version, StringComparison.Ordinal)))
                {
                    throw new WorkflowBuilderConflictException(
                        $"Workflow '{package.Id}@{package.Version}' is already published and cannot be overwritten. Change the version to publish a new version.");
                }

                var targetRoot = _catalog.OrganizationRoot(organizationId);
                Directory.CreateDirectory(targetRoot);
                var directoryName = $"{package.Id}-v{package.Version}";
                var target = Path.Combine(targetRoot, directoryName);
                EnsureInsideRoot(targetRoot, target);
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
                        Path.GetDirectoryName(targetRoot) ?? targetRoot,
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

    /// <summary>Exports one draft in the active organization as a portable canonical package zip.</summary>
    public WorkflowBuilderExportDto ExportDraft(string organizationId, string draftId)
    {
        var record = ReadRecord(organizationId, draftId);
        var staging = NewTemporaryDirectory(organizationId);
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

    /// <summary>Exports one published package version visible to the active organization.</summary>
    public WorkflowBuilderExportDto ExportPublished(string organizationId, string id, string version)
    {
        var discovery = _catalog.Discover(organizationId);
        var package = discovery.Packages.FirstOrDefault(candidate =>
            string.Equals(candidate.Package.Id, id, StringComparison.Ordinal)
            && string.Equals(candidate.Package.Version, version, StringComparison.Ordinal))?.Package;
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

    /// <summary>Imports a portable package archive as a new editable draft in the active organization.</summary>
    public WorkflowBuilderDraftDto ImportDraft(
        string organizationId,
        WorkflowBuilderImportRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ContentBase64))
        {
            throw new ArgumentException("contentBase64 is required.");
        }

        var extraction = NewTemporaryDirectory(organizationId);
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
            Save(organizationId, record);
            return WorkflowBuilderPackage.ToDto(
                record,
                VersionsFor(PublishedVersions(organizationId), record.Id));
        }
        finally
        {
            DeleteDirectory(extraction);
        }
    }

    /// <summary>Lists every visible version of one workflow id, newest first.</summary>
    public IReadOnlyList<WorkflowPackageSummaryDto> ListVersions(string organizationId, string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return [];
        }

        var discovery = _catalog.Discover(organizationId);
        return discovery.Packages
            .Where(item => string.Equals(item.Package.Id, id.Trim(), StringComparison.Ordinal))
            .OrderByDescending(item => item.Package.Version, VersionComparer.Instance)
            .Select(item => item.ToSummary())
            .ToArray();
    }

    /// <summary>
    /// Starts a draft test run through the normal run API. The test package uses
    /// the same id and a version suffixed with "-draft", so the run is clearly
    /// distinct from a published version and is never discovered or published.
    /// </summary>
    public async Task<(WorkflowRunStartResponseDto? Response, string? Error)> TestDraftAsync(
        string organizationId,
        string draftId,
        WorkflowBuilderTestRunRequestDto request,
        CancellationToken cancellationToken = default,
        string? ownerUserId = null,
        string? initiatedByUserId = null,
        string? executingServiceIdentityId = null,
        string? executingAgentId = null,
        string? executingAgentName = null,
        int? executingAgentInstructionRevision = null,
        string? executingAgentInstructionSha256 = null,
        Func<RunAgentAttribution>? agentAttribution = null)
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

        var record = ReadRecord(organizationId, draftId);
        var validation = NewTemporaryDirectory(organizationId);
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

        var staging = NewTemporaryDirectory(organizationId);
        try
        {
            var testVersion = TestVersion(organizationId, record.Id, record.Version);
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
                    executingServiceIdentityId,
                    executingAgentId,
                    executingAgentName,
                    executingAgentInstructionRevision,
                    executingAgentInstructionSha256,
                    agentAttribution)
                .ConfigureAwait(false);
        }
        finally
        {
            DeleteDirectory(staging);
        }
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

    private Dictionary<string, List<string>> PublishedVersions(string organizationId)
    {
        var discovery = _catalog.Discover(organizationId);
        return discovery.Packages
            .GroupBy(item => item.Package.Id, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(item => item.Package.Version)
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

    private WorkflowBuilderDraftRecord ReadRecord(string organizationId, string draftId) =>
        TryReadRecord(organizationId, draftId)
        ?? throw new KeyNotFoundException($"Workflow draft '{draftId}' was not found.");

    private WorkflowBuilderDraftRecord? TryReadRecord(string organizationId, string draftId)
    {
        var path = DraftPath(organizationId, draftId);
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

    private void Save(string organizationId, WorkflowBuilderDraftRecord record)
    {
        var draftsDirectory = DraftsDirectory(organizationId);
        Directory.CreateDirectory(draftsDirectory);
        var path = DraftPath(organizationId, record.DraftId);
        var temporary = Path.Combine(
            draftsDirectory,
            $".{record.DraftId}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(record, Json),
            new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    private string DraftPath(string organizationId, string draftId)
    {
        if (!WorkflowStorageLayout.IsValidDraftId(draftId))
        {
            throw new ArgumentException("A valid draft id is required.", nameof(draftId));
        }

        return Path.Combine(DraftsDirectory(organizationId), draftId + ".json");
    }

    private string DraftsDirectory(string organizationId) =>
        WorkflowStorageLayout.OrganizationDraftsDirectory(_dataDirectory, organizationId);

    private string TemporaryDirectory(string organizationId) =>
        WorkflowStorageLayout.OrganizationTemporaryDirectory(_dataDirectory, organizationId);

    private string NewTemporaryDirectory(string organizationId)
    {
        var path = Path.Combine(
            TemporaryDirectory(organizationId),
            Guid.NewGuid().ToString("N"));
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

    private static void EnsureInsideRoot(string root, string target)
    {
        if (!WorkflowStorageLayout.IsInside(root, target))
        {
            throw new ArgumentException("The published package must stay inside the workflow root.");
        }
    }

    private string TestVersion(string organizationId, string? id, string? version)
    {
        var baseVersion = string.IsNullOrWhiteSpace(version)
            ? "0.0.0"
            : version.Trim();
        var candidate = $"{baseVersion}-draft";
        var published = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(id))
        {
            foreach (var package in _catalog.Discover(organizationId).Packages)
            {
                if (string.Equals(package.Package.Id, id.Trim(), StringComparison.Ordinal))
                {
                    published.Add(package.Package.Version);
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
}
