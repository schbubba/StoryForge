using InferencePlatform.Contracts;
using Microsoft.Extensions.Configuration;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.App;

/// <summary>Composition settings shared by the host and its tests.</summary>
public static class AppSetup
{
    /// <summary>Configuration section that feeds <see cref="InferenceServiceOptions"/>.</summary>
    public const string InferenceSection = "StoryForge:Inference";

    /// <summary>Configuration section that decides where draft records go.</summary>
    public const string DraftsSection = "StoryForge:Drafts";

    /// <summary>Configuration section that decides where project databases go.</summary>
    public const string ProjectsSection = "StoryForge:Projects";

    /// <summary>Configuration section that decides the output-token budget.</summary>
    public const string DraftingSection = "StoryForge:Drafting";

    /// <summary>Default directory for durable draft records.</summary>
    public const string DefaultDraftsDirectory = "drafts";

    /// <summary>Default directory for project databases.</summary>
    public const string DefaultProjectsDirectory = "projects";

    /// <summary>
    /// Binds the inference connection settings and validates them, so a bad
    /// address fails at startup instead of on the first draft.
    /// </summary>
    public static InferenceServiceOptions BindInferenceOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new InferenceServiceOptions();
        configuration.GetSection(InferenceSection).Bind(options);
        options.Validate();
        return options;
    }

    /// <summary>
    /// Binds the drafting settings and validates them, so a bad ratio fails at
    /// startup instead of producing a nonsense budget.
    /// </summary>
    public static DraftingOptions BindDraftingOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new DraftingOptions();
        configuration.GetSection(DraftingSection).Bind(options);
        options.Validate();
        return options;
    }

    /// <summary>Resolves where draft records are written.</summary>
    public static string BindDraftDirectory(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var directory = configuration[$"{DraftsSection}:Directory"];
        return string.IsNullOrWhiteSpace(directory)
            ? DefaultDraftsDirectory
            : directory.Trim();
    }

    /// <summary>Resolves where project databases are written.</summary>
    public static string BindProjectsDirectory(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var directory = configuration[$"{ProjectsSection}:Directory"];
        return string.IsNullOrWhiteSpace(directory)
            ? DefaultProjectsDirectory
            : directory.Trim();
    }
}
