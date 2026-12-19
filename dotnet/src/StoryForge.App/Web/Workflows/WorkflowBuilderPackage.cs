using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Workflows;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace StoryForge.App.Web.Workflows;

/// <summary>
/// Writes a builder draft to the canonical package layout and reads packages
/// back into editable drafts. The loader remains the authority on validity.
/// </summary>
internal static class WorkflowBuilderPackage
{
    internal const string RuntimeContract = "storyforge.workflow-runtime/v1";
    internal const string DefaultSchema = "storyforge.workflow/v2";
    internal const string DataModelSchema = "storyforge.data-model/v1";
    internal const string ManifestFileName = "workflow.yaml";
    internal const int MaxArchiveEntries = 500;
    internal const int MaxArchiveFileBytes = 2 * 1024 * 1024;
    internal const int MaxArchiveTotalBytes = 10 * 1024 * 1024;

    private static readonly HashSet<string> AllowedExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".yaml",
            ".yml",
            ".md",
            ".markdown",
            ".json",
            ".txt",
        };

    private static readonly Regex StepMention = new(
        "Step '([^']+)'",
        RegexOptions.CultureInvariant);

    private static readonly Regex SensitiveKey = new(
        "(api[-_]?key|secret|password|passwd|credential|access[-_]?token|auth[-_]?token)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(HyphenatedNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    /// <summary>Writes the draft as package files and returns builder-level issues.</summary>
    public static List<WorkflowBuilderDiagnosticDto> Materialize(
        WorkflowBuilderDraftRecord draft,
        string destination,
        string? overrideVersion = null,
        IDictionary<string, string>? modelIdByPath = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        Directory.CreateDirectory(destination);
        var issues = new List<WorkflowBuilderDiagnosticDto>();
        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var effectivePaths = new List<string>(draft.Models.Count);
        var rewrites = new Dictionary<string, string>(StringComparer.Ordinal);

        ScanSecrets(draft, issues);

        for (var index = 0; index < draft.Models.Count; index++)
        {
            var model = draft.Models[index];
            var original = model.Path?.Trim() ?? string.Empty;
            var normalizedOriginal = NormalizePackagePath(original);
            var effective = normalizedOriginal;
            if (effective is null
                || !HasAllowedExtension(effective)
                || !usedPaths.Add(effective))
            {
                if (effective is not null && HasAllowedExtension(effective))
                {
                    issues.Add(new(
                        "builder.model-path-duplicate",
                        "error",
                        $"Model '{model.Id}' path '{effective}' is already used. Each model needs its own YAML file.",
                        ModelId: NullIfBlank(model.Id),
                        File: effective));
                }
                else if (original.Length > 0)
                {
                    issues.Add(new(
                        "builder.model-path-invalid",
                        "error",
                        $"Model '{model.Id}' path '{original}' must be a package-relative .yaml or .yml path.",
                        ModelId: NullIfBlank(model.Id),
                        File: ManifestFileName));
                }

                effective = FallbackModelPath(model, index, usedPaths);
                usedPaths.Add(effective);
            }

            effectivePaths.Add(effective);
            if (modelIdByPath is not null && !string.IsNullOrWhiteSpace(model.Id))
            {
                modelIdByPath[effective] = model.Id.Trim();
            }

            if (normalizedOriginal is not null)
            {
                rewrites[normalizedOriginal] = effective;
            }

            var derived = DerivedModelPath(model);
            if (derived is not null && !rewrites.ContainsKey(derived))
            {
                rewrites[derived] = effective;
            }
        }

        for (var index = 0; index < draft.Models.Count; index++)
        {
            var model = draft.Models[index];
            var effective = effectivePaths[index];
            var modelYaml = new BuilderModelYaml
            {
                Schema = DataModelSchema,
                Id = model.Id?.Trim(),
                Name = model.Name?.Trim(),
                Version = model.Version?.Trim(),
                Kind = model.Kind?.Trim().ToLowerInvariant(),
                Description = model.Description?.Trim(),
                Fields = model.Fields.Select(field => new BuilderFieldYaml
                {
                    Name = field.Name?.Trim(),
                    Type = field.Type?.Trim().ToLowerInvariant(),
                    Required = field.Required,
                    Description = NullIfBlank(field.Description),
                    Model = NullIfBlank(field.Model),
                    Items = field.Items is null
                        ? null
                        : new BuilderItemsYaml
                        {
                            Type = NullIfBlank(field.Items.Type)?.ToLowerInvariant(),
                            Model = NullIfBlank(field.Items.Model),
                        },
                    Constraints = field.Constraints.Count == 0
                        ? null
                        : field.Constraints.ToDictionary(
                            pair => pair.Key,
                            pair => pair.Value ?? string.Empty,
                            StringComparer.Ordinal),
                }).ToList(),
            };
            WriteText(
                destination,
                effective,
                Serializer.Serialize(modelYaml));
        }

        var manifest = new BuilderWorkflowYaml
        {
            Schema = NullIfBlank(draft.Schema) ?? DefaultSchema,
            Id = draft.Id?.Trim(),
            Name = draft.Name?.Trim(),
            Version = overrideVersion ?? draft.Version?.Trim(),
            Description = draft.Description?.Trim(),
            Category = NullIfBlank(draft.Category)?.Trim(),
            Subcategory = NullIfBlank(draft.Subcategory)?.Trim(),
            Metadata = draft.Metadata.Count == 0
                ? null
                : draft.Metadata.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value ?? string.Empty,
                    StringComparer.Ordinal),
            Runtime = new BuilderRuntimeYaml { Contract = RuntimeContract },
            Requirements = new BuilderRequirementsYaml
            {
                Capabilities = draft.RequiredCapabilities
                    .Where(capability => !string.IsNullOrWhiteSpace(capability))
                    .Select(capability => capability.Trim())
                    .ToList(),
            },
            Inputs = draft.Inputs.Select(input => new BuilderInputYaml
            {
                Name = input.Name?.Trim(),
                Model = RewriteModel(input.Model, rewrites),
                Required = input.Required,
                Description = NullIfBlank(input.Description),
            }).ToList(),
            Outputs = draft.Outputs.Select(output => new BuilderOutputYaml
            {
                Name = output.Name?.Trim(),
                Model = RewriteModel(output.Model, rewrites),
                From = output.From?.Trim(),
            }).ToList(),
            Models = effectivePaths
                .Select(path => new BuilderModelReferenceYaml { Path = path })
                .ToList(),
            Steps = draft.Steps.Select(step => new BuilderStepYaml
            {
                Id = step.Id?.Trim(),
                Uses = NullIfBlank(step.Type) is { } type
                    ? $"{type.Trim()}@{step.Version?.Trim()}"
                    : string.Empty,
                Description = step.Description?.Trim(),
                When = NullIfBlank(step.When)?.Trim(),
                ServiceKind = NullIfBlank(step.ServiceKind)?.Trim(),
                Operation = NullIfBlank(step.Operation)?.Trim(),
                Metadata = step.Metadata.Count == 0
                    ? null
                    : step.Metadata.ToDictionary(
                        pair => pair.Key,
                        pair => pair.Value ?? string.Empty,
                        StringComparer.Ordinal),
                Config = step.Configuration.Count == 0
                    ? null
                    : step.Configuration.ToDictionary(
                        pair => pair.Key,
                        pair => pair.Value ?? string.Empty,
                        StringComparer.Ordinal),
                Inputs = step.Inputs.Select(input => new BuilderStepInputYaml
                {
                    Name = input.Name?.Trim(),
                    Model = RewriteModel(input.Model, rewrites),
                    From = NullIfBlank(input.From)?.Trim(),
                }).ToList(),
                Outputs = step.Outputs.Select(output => new BuilderStepOutputYaml
                {
                    Name = output.Name?.Trim(),
                    Model = RewriteModel(output.Model, rewrites) ?? string.Empty,
                }).ToList(),
                DependsOn = step.DependsOn
                    .Where(dependency => !string.IsNullOrWhiteSpace(dependency))
                    .Select(dependency => dependency.Trim())
                    .ToList(),
            }).ToList(),
        };
        WriteText(destination, ManifestFileName, Serializer.Serialize(manifest));

        WriteAdditionalFiles(draft, destination, effectivePaths, issues);

        if (draft.Outputs.Count == 0)
        {
            issues.Add(new(
                "builder.no-final-outputs",
                "warning",
                "This workflow declares no final outputs. Runs still execute, but the package names no deliverables.",
                File: ManifestFileName));
        }

        return issues;
    }

    /// <summary>Maps a loaded package and its extra files to a new draft record.</summary>
    public static WorkflowBuilderDraftRecord ToDraftRecord(
        WorkflowPackage package,
        string draftId,
        Dictionary<string, string> additionalFiles,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(package);

        return new WorkflowBuilderDraftRecord(
            draftId,
            package.Schema,
            package.Id,
            package.Name,
            package.Version,
            package.Description,
            NullIfBlank(package.Category),
            NullIfBlank(package.Subcategory),
            package.Metadata.ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.Ordinal),
            package.RequiredCapabilities.ToList(),
            package.Inputs.Select(input => new WorkflowInputDto(
                input.Name,
                input.ModelPath,
                input.Required,
                input.Description)).ToList(),
            package.Outputs.Select(output => new WorkflowOutputDto(
                output.Name,
                output.ModelPath,
                output.From)).ToList(),
            package.Models.Select(model => new WorkflowModelDto(
                model.Id,
                model.Name,
                model.Version,
                model.Kind.ToString().ToLowerInvariant(),
                model.Description,
                model.SourcePath,
                model.Fields.Select(field => new WorkflowModelFieldDto(
                    field.Name,
                    field.Type.ToString().ToLowerInvariant(),
                    field.Required,
                    field.Description,
                    field.Reference,
                    field.Items is null
                        ? null
                        : new WorkflowModelArrayItemDto(
                            field.Items.Type.ToString().ToLowerInvariant(),
                            field.Items.Reference),
                    new Dictionary<string, string>(
                        field.Constraints,
                        StringComparer.Ordinal))).ToList())).ToList(),
            package.Steps.Select(step => new WorkflowStepDto(
                step.Id,
                step.TypeId,
                step.TypeVersion,
                step.Description,
                new Dictionary<string, string>(
                    step.Metadata,
                    StringComparer.Ordinal),
                new Dictionary<string, string>(
                    step.Configuration,
                    StringComparer.Ordinal),
                step.Inputs.Select(input => new WorkflowStepInputDto(
                    input.Name,
                    input.ModelPath,
                    input.From)).ToList(),
                step.Outputs.Select(output => new WorkflowStepOutputDto(
                    output.Name,
                    output.ModelPath)).ToList(),
                step.DependsOn.ToList(),
                step.When,
                step.ServiceKind,
                step.Operation)).ToList(),
            now,
            now,
            additionalFiles);
    }

    /// <summary>Creates the API shape of a stored draft.</summary>
    public static WorkflowBuilderDraftDto ToDto(
        WorkflowBuilderDraftRecord record,
        IReadOnlyList<string> publishedVersions) => new(
            record.DraftId,
            record.Schema,
            record.Id,
            record.Name,
            record.Version,
            record.Description,
            record.Category,
            record.Subcategory,
            record.Metadata,
            record.RequiredCapabilities,
            record.Inputs,
            record.Outputs,
            record.Models,
            record.Steps,
            record.CreatedAt,
            record.UpdatedAt,
            publishedVersions);

    /// <summary>Maps loader diagnostics to builder diagnostics without losing step or model context.</summary>
    public static IReadOnlyList<WorkflowBuilderDiagnosticDto> MapDiagnostics(
        IEnumerable<WorkflowDiagnostic> diagnostics,
        IReadOnlyDictionary<string, string> modelIdByPath,
        IReadOnlyCollection<string> stepIds)
    {
        var knownSteps = stepIds.ToHashSet(StringComparer.Ordinal);
        return diagnostics.Select(diagnostic =>
        {
            var mention = StepMention.Match(diagnostic.Message);
            var stepId = mention.Success && knownSteps.Contains(mention.Groups[1].Value)
                ? mention.Groups[1].Value
                : null;
            var modelId = diagnostic.File is not null
                && modelIdByPath.TryGetValue(diagnostic.File, out var found)
                    ? found
                    : null;
            return new WorkflowBuilderDiagnosticDto(
                diagnostic.Code,
                "error",
                diagnostic.Message,
                stepId,
                modelId,
                diagnostic.File);
        }).ToArray();
    }

    /// <summary>Writes a package directory into a zip archive and returns it as base64.</summary>
    public static string ZipDirectoryBase64(string directory)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            var files = Directory
                .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal);
            foreach (var file in files)
            {
                var relative = Path.GetRelativePath(directory, file)
                    .Replace('\\', '/');
                var entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
                using var output = entry.Open();
                using var input = File.OpenRead(file);
                input.CopyTo(output);
            }
        }

        return Convert.ToBase64String(memory.ToArray());
    }

    /// <summary>
    /// Extracts an archive into a fresh directory using only safe allowed files,
    /// then returns the directory that holds workflow.yaml.
    /// </summary>
    public static string ExtractPackage(string base64, string destination)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("The package archive is not valid base64.", nameof(base64), exception);
        }

        Directory.CreateDirectory(destination);
        using var memory = new MemoryStream(bytes);
        using var archive = new ZipArchive(memory, ZipArchiveMode.Read);
        if (archive.Entries.Count > MaxArchiveEntries)
        {
            throw new ArgumentException(
                $"A package archive can contain at most {MaxArchiveEntries} entries.");
        }

        long total = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                continue;
            }

            var relative = NormalizePackagePath(entry.FullName);
            if (relative is null)
            {
                throw new ArgumentException(
                    $"Archive entry '{entry.FullName}' is not a safe package path.");
            }

            if (!HasAllowedExtension(relative))
            {
                throw new ArgumentException(
                    $"Package file '{relative}' is not a YAML, Markdown, JSON or text file.");
            }

            if (entry.Length > MaxArchiveFileBytes)
            {
                throw new ArgumentException(
                    $"Package file '{relative}' is larger than the import limit.");
            }

            if (entry.Length > MaxArchiveTotalBytes - total)
            {
                throw new ArgumentException(
                    "The package archive is larger than the import limit.");
            }

            var target = ContainedPath(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = File.Create(target);
            var copied = CopyLimited(input, output, MaxArchiveFileBytes);
            total += copied;
            if (total > MaxArchiveTotalBytes)
            {
                throw new ArgumentException(
                    "The package archive is larger than the import limit.");
            }
        }

        var rootManifest = Path.Combine(destination, ManifestFileName);
        if (File.Exists(rootManifest))
        {
            return destination;
        }

        var topLevel = Directory.GetDirectories(destination);
        if (topLevel.Length == 1)
        {
            var nestedManifest = Path.Combine(topLevel[0], ManifestFileName);
            if (File.Exists(nestedManifest))
            {
                return topLevel[0];
            }
        }

        throw new ArgumentException(
            "The package archive does not contain workflow.yaml at its root.");
    }

    /// <summary>Copies a package directory to a new target without following links.</summary>
    public static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(
            source,
            "*",
            SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, directory);
            Directory.CreateDirectory(Path.Combine(destination, relative));
        }

        foreach (var file in Directory.EnumerateFiles(
            source,
            "*",
            SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>Deletes a staging or package directory, ignoring cleanup failures.</summary>
    public static void DeleteDirectory(string path)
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

    /// <summary>Reads the non-manifest, non-model files of an imported package.</summary>
    public static Dictionary<string, string> ReadAdditionalFiles(
        string root,
        IReadOnlyCollection<string> modelPaths)
    {
        var reserved = new HashSet<string>(
            modelPaths.Select(path => path.Replace('\\', '/')),
            StringComparer.OrdinalIgnoreCase)
        {
            ManifestFileName,
        };
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory
            .EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (reserved.Contains(relative))
            {
                continue;
            }

            if (!HasAllowedExtension(relative)
                || new FileInfo(file).Length > MaxArchiveFileBytes)
            {
                continue;
            }

            files[relative] = File.ReadAllText(file, Encoding.UTF8);
        }

        return files;
    }

    internal static string? NormalizePackagePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Replace('\\', '/').Trim();
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        if (normalized.Length == 0
            || normalized.StartsWith('/')
            || Path.IsPathRooted(value)
            || normalized.Contains(':'))
        {
            return null;
        }

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0
            || parts.Any(part => part is "." or ".." or ""))
        {
            return null;
        }

        return string.Join('/', parts);
    }

    private static bool HasAllowedExtension(string path) =>
        AllowedExtensions.Contains(Path.GetExtension(path));

    private static string? RewriteModel(
        string? model,
        IReadOnlyDictionary<string, string> rewrites)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        var normalized = NormalizePackagePath(model) ?? model.Trim();
        return rewrites.TryGetValue(normalized, out var effective)
            ? effective
            : model.Trim();
    }

    private static string FallbackModelPath(
        WorkflowModelDto model,
        int index,
        HashSet<string> usedPaths)
    {
        var derived = DerivedModelPath(model);
        var candidate = derived;
        if (candidate is null
            || !HasAllowedExtension(candidate)
            || usedPaths.Contains(candidate))
        {
            candidate = $"models/model-{index + 1}.yaml";
        }

        var suffix = 2;
        while (usedPaths.Contains(candidate))
        {
            candidate = $"models/model-{index + 1}-{suffix}.yaml";
            suffix++;
        }

        return candidate;
    }

    private static string? DerivedModelPath(WorkflowModelDto model)
    {
        if (string.IsNullOrWhiteSpace(model.Id)
            || !WorkflowContractRules.IsSlug(model.Id.Trim()))
        {
            return null;
        }

        return $"models/{model.Id.Trim()}.yaml";
    }

    private static void ScanSecrets(
        WorkflowBuilderDraftRecord draft,
        List<WorkflowBuilderDiagnosticDto> issues)
    {
        foreach (var key in draft.Metadata.Keys)
        {
            if (SensitiveKey.IsMatch(key))
            {
                issues.Add(new(
                    "builder.credential-field",
                    "error",
                    $"Metadata key '{key}' looks like a credential. Keep provider credentials in Connections, not in the workflow definition.",
                    File: ManifestFileName));
            }
        }

        foreach (var model in draft.Models)
        {
            foreach (var field in model.Fields)
            {
                if (SensitiveKey.IsMatch(field.Name ?? string.Empty))
                {
                    issues.Add(new(
                        "builder.credential-field",
                        "error",
                        $"Model '{model.Id}' field '{field.Name}' looks like a credential. Keep provider credentials in Connections, not in the workflow definition.",
                        ModelId: NullIfBlank(model.Id),
                        File: NullIfBlank(model.Path)));
                    continue;
                }

                foreach (var key in field.Constraints.Keys)
                {
                    if (SensitiveKey.IsMatch(key))
                    {
                        issues.Add(new(
                            "builder.credential-field",
                            "error",
                            $"Model '{model.Id}' field '{field.Name}' constraint '{key}' looks like a credential. Keep provider credentials in Connections, not in the workflow definition.",
                            ModelId: NullIfBlank(model.Id),
                            File: NullIfBlank(model.Path)));
                    }
                }
            }
        }

        foreach (var step in draft.Steps)
        {
            foreach (var key in step.Metadata.Keys.Concat(step.Configuration.Keys))
            {
                if (SensitiveKey.IsMatch(key))
                {
                    issues.Add(new(
                        "builder.credential-field",
                        "error",
                        $"Step '{step.Id}' field '{key}' looks like a credential. Keep provider credentials in Connections, not in the workflow definition.",
                        StepId: NullIfBlank(step.Id),
                        File: ManifestFileName));
                }
            }
        }
    }

    private static void WriteAdditionalFiles(
        WorkflowBuilderDraftRecord draft,
        string destination,
        IReadOnlyCollection<string> modelPaths,
        List<WorkflowBuilderDiagnosticDto> issues)
    {
        if (draft.AdditionalFiles is null || draft.AdditionalFiles.Count == 0)
        {
            return;
        }

        var reserved = new HashSet<string>(
            modelPaths,
            StringComparer.OrdinalIgnoreCase)
        {
            ManifestFileName,
        };
        foreach (var pair in draft.AdditionalFiles.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var relative = NormalizePackagePath(pair.Key);
            if (relative is null || !HasAllowedExtension(relative))
            {
                issues.Add(new(
                    "builder.extra-file-invalid",
                    "error",
                    $"Package file '{pair.Key}' must be a safe YAML, Markdown, JSON or text path.",
                    File: pair.Key));
                continue;
            }

            if (reserved.Contains(relative))
            {
                continue;
            }

            WriteText(destination, relative, pair.Value ?? string.Empty);
        }
    }

    private static void WriteText(string root, string relative, string content)
    {
        var target = ContainedPath(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, content, new UTF8Encoding(false));
    }

    private static string ContainedPath(string root, string relative)
    {
        var fullRoot = Path.GetFullPath(root);
        var target = Path.GetFullPath(Path.Combine(
            fullRoot,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        var contained = Path.GetRelativePath(fullRoot, target);
        if (contained == ".."
            || contained.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(contained))
        {
            throw new ArgumentException($"Path '{relative}' must stay inside the package.");
        }

        return target;
    }

    private static long CopyLimited(Stream input, Stream output, long limit)
    {
        var buffer = new byte[8192];
        long written = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            written += read;
            if (written > limit)
            {
                throw new ArgumentException(
                    "A package file is larger than the import limit.");
            }

            output.Write(buffer, 0, read);
        }

        return written;
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class BuilderWorkflowYaml
    {
        [YamlMember(Alias = "schema")]
        public string? Schema { get; set; }

        [YamlMember(Alias = "id")]
        public string? Id { get; set; }

        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "version")]
        public string? Version { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }

        [YamlMember(Alias = "category")]
        public string? Category { get; set; }

        [YamlMember(Alias = "subcategory")]
        public string? Subcategory { get; set; }

        [YamlMember(Alias = "metadata")]
        public Dictionary<string, string>? Metadata { get; set; }

        [YamlMember(Alias = "runtime")]
        public BuilderRuntimeYaml? Runtime { get; set; }

        [YamlMember(Alias = "requirements")]
        public BuilderRequirementsYaml? Requirements { get; set; }

        [YamlMember(Alias = "inputs")]
        public List<BuilderInputYaml>? Inputs { get; set; }

        [YamlMember(Alias = "outputs")]
        public List<BuilderOutputYaml>? Outputs { get; set; }

        [YamlMember(Alias = "models")]
        public List<BuilderModelReferenceYaml>? Models { get; set; }

        [YamlMember(Alias = "steps")]
        public List<BuilderStepYaml>? Steps { get; set; }
    }

    private sealed class BuilderRuntimeYaml
    {
        [YamlMember(Alias = "contract")]
        public string? Contract { get; set; }
    }

    private sealed class BuilderRequirementsYaml
    {
        [YamlMember(Alias = "capabilities")]
        public List<string>? Capabilities { get; set; }
    }

    private sealed class BuilderModelReferenceYaml
    {
        [YamlMember(Alias = "path")]
        public string? Path { get; set; }
    }

    private sealed class BuilderInputYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }

        [YamlMember(Alias = "required")]
        public bool Required { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }
    }

    private sealed class BuilderOutputYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }

        [YamlMember(Alias = "from")]
        public string? From { get; set; }
    }

    private sealed class BuilderStepInputYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }

        [YamlMember(Alias = "from")]
        public string? From { get; set; }
    }

    private sealed class BuilderStepOutputYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }
    }

    private sealed class BuilderStepYaml
    {
        [YamlMember(Alias = "id")]
        public string? Id { get; set; }

        [YamlMember(Alias = "uses")]
        public string? Uses { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }

        [YamlMember(Alias = "when")]
        public string? When { get; set; }

        [YamlMember(Alias = "service-kind")]
        public string? ServiceKind { get; set; }

        [YamlMember(Alias = "operation")]
        public string? Operation { get; set; }

        [YamlMember(Alias = "metadata")]
        public Dictionary<string, string>? Metadata { get; set; }

        [YamlMember(Alias = "config")]
        public Dictionary<string, string>? Config { get; set; }

        [YamlMember(Alias = "inputs")]
        public List<BuilderStepInputYaml>? Inputs { get; set; }

        [YamlMember(Alias = "outputs")]
        public List<BuilderStepOutputYaml>? Outputs { get; set; }

        [YamlMember(Alias = "depends-on")]
        public List<string>? DependsOn { get; set; }
    }

    private sealed class BuilderModelYaml
    {
        [YamlMember(Alias = "schema")]
        public string? Schema { get; set; }

        [YamlMember(Alias = "id")]
        public string? Id { get; set; }

        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "version")]
        public string? Version { get; set; }

        [YamlMember(Alias = "kind")]
        public string? Kind { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }

        [YamlMember(Alias = "fields")]
        public List<BuilderFieldYaml>? Fields { get; set; }
    }

    private sealed class BuilderFieldYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "type")]
        public string? Type { get; set; }

        [YamlMember(Alias = "required")]
        public bool Required { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }

        [YamlMember(Alias = "items")]
        public BuilderItemsYaml? Items { get; set; }

        [YamlMember(Alias = "constraints")]
        public Dictionary<string, string>? Constraints { get; set; }
    }

    private sealed class BuilderItemsYaml
    {
        [YamlMember(Alias = "type")]
        public string? Type { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }
    }
}
