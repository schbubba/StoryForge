namespace StoryForge.Reporting;

/// <summary>Checks template and renderer capabilities before a generation job is queued.</summary>
public static class ReportCompatibilityValidator
{
    public const string UnsupportedBlockCode = "report.renderer.unsupported-block";
    public const string UnsupportedFormatCode = "report.renderer.unsupported-format";
    public const string InvalidCapabilitiesCode = "report.renderer.invalid-capabilities";

    public static ReportRendererCapabilities ValidateCapabilities(
        ReportRendererCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        ReportingIdentifiers.Validate(
            capabilities.RendererId,
            "rendererId",
            InvalidCapabilitiesCode);
        ReportingIdentifiers.ValidateVersionToken(
            capabilities.RendererVersion,
            "rendererVersion");
        if (!ReportFormats.IsValid(capabilities.Format))
        {
            throw Invalid(
                $"Renderer format '{capabilities.Format}' is unsupported.",
                UnsupportedFormatCode);
        }

        if (capabilities.SupportedBlocks is null || capabilities.SupportedBlocks.Count == 0)
        {
            throw Invalid(
                "Renderer must declare at least one supported block kind.",
                InvalidCapabilitiesCode);
        }

        foreach (var block in capabilities.SupportedBlocks)
        {
            if (!ReportBlockKinds.IsKnown(block))
            {
                throw Invalid(
                    $"Renderer declares unsupported block kind '{block}'.",
                    InvalidCapabilitiesCode);
            }
        }

        return capabilities;
    }

    public static void ValidateTemplate(ReportDefinition definition, ReportTemplate template)
    {
        ReportDefinitionValidator.Validate(definition);
        ReportTemplateValidator.Validate(template);

        if (!string.Equals(
                definition.OrganizationId,
                template.OrganizationId,
                StringComparison.Ordinal))
        {
            throw Invalid(
                "Template belongs to a different organization.",
                "report.template.scope-mismatch");
        }

        if (definition.Template.TemplateKey != template.TemplateKey
            || definition.Template.Version != template.Version)
        {
            throw Invalid(
                "Definition template reference does not match the template version.",
                "report.template.version-mismatch");
        }

        var missing = definition.Sections
            .Select(section => section.Kind)
            .Distinct(StringComparer.Ordinal)
            .Where(kind => !template.AllowedBlocks.Contains(kind, StringComparer.Ordinal))
            .OrderBy(kind => kind, StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
        {
            throw Invalid(
                $"Template does not allow blocks: {string.Join(", ", missing)}.",
                "report.template.block-not-allowed");
        }
    }

    public static void ValidateRenderer(
        ReportDefinition definition,
        ReportRendererCapabilities capabilities)
    {
        ReportDefinitionValidator.Validate(definition);
        ValidateCapabilities(capabilities);

        if (!definition.Formats.Contains(capabilities.Format, StringComparer.Ordinal))
        {
            throw Invalid(
                $"Renderer format '{capabilities.Format}' is not requested by the definition.",
                UnsupportedFormatCode);
        }

        var missing = definition.Sections
            .Select(section => section.Kind)
            .Distinct(StringComparer.Ordinal)
            .Where(kind => !capabilities.SupportedBlocks.Contains(kind))
            .OrderBy(kind => kind, StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
        {
            throw Invalid(
                $"Renderer does not support blocks: {string.Join(", ", missing)}.",
                UnsupportedBlockCode);
        }
    }

    public static void ValidateRenderer(
        ReportDocumentModel model,
        ReportRendererCapabilities capabilities)
    {
        ReportDocumentValidator.Validate(model);
        ValidateCapabilities(capabilities);

        if (!string.Equals(model.Metadata.Format, capabilities.Format, StringComparison.Ordinal))
        {
            throw Invalid(
                $"Renderer format '{capabilities.Format}' does not match document format '{model.Metadata.Format}'.",
                UnsupportedFormatCode);
        }

        var missing = model.Sections
            .Select(section => section.Kind)
            .Distinct(StringComparer.Ordinal)
            .Where(kind => !capabilities.SupportedBlocks.Contains(kind))
            .OrderBy(kind => kind, StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
        {
            throw Invalid(
                $"Renderer does not support blocks: {string.Join(", ", missing)}.",
                UnsupportedBlockCode);
        }
    }

    public static void ValidateRenderers(
        ReportDefinition definition,
        IReadOnlyCollection<ReportRendererCapabilities> renderers)
    {
        ReportDefinitionValidator.Validate(definition);
        if (renderers is null || renderers.Count == 0)
        {
            throw Invalid("No report renderers are configured.", UnsupportedFormatCode);
        }

        foreach (var capabilities in renderers)
        {
            ValidateCapabilities(capabilities);
        }

        foreach (var format in definition.Formats)
        {
            var matching = renderers
                .Where(capabilities => string.Equals(
                    capabilities.Format,
                    format,
                    StringComparison.Ordinal))
                .ToArray();
            if (matching.Length == 0)
            {
                throw Invalid(
                    $"No renderer supports format '{format}'.",
                    UnsupportedFormatCode);
            }

            foreach (var capabilities in matching)
            {
                ValidateRenderer(definition, capabilities);
            }
        }
    }

    public static void ValidateTemplateCapabilities(
        ReportTemplate template,
        IReadOnlyCollection<ReportRendererCapabilities> renderers,
        ReportBranding? branding = null)
    {
        ReportTemplateValidator.Validate(template, branding);
        if (renderers is null || renderers.Count == 0)
        {
            throw Invalid("No report renderers are configured.", UnsupportedFormatCode);
        }

        foreach (var capabilities in renderers)
        {
            ValidateCapabilities(capabilities);
        }

        var unsupported = template.AllowedBlocks
            .Distinct(StringComparer.Ordinal)
            .Where(block => !renderers.Any(capabilities =>
                capabilities.SupportedBlocks.Contains(block)))
            .OrderBy(block => block, StringComparer.Ordinal)
            .ToArray();
        if (unsupported.Length > 0)
        {
            throw Invalid(
                $"No renderer supports template blocks: {string.Join(", ", unsupported)}.",
                UnsupportedBlockCode);
        }
    }

    public static ReportTemplateBinding ValidateTemplateBinding(ReportTemplateBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ReportTemplateValidator.Validate(binding.Template);
        ReportingIdentifiers.Validate(binding.TemplateKey, "templateKey");
        ReportingIdentifiers.ValidateVersion(binding.Version, "version");
        if (binding.TemplateKey != binding.Template.TemplateKey
            || binding.Version != binding.Template.Version)
        {
            throw Invalid(
                "Template binding does not match the template version.",
                "report.template.version-mismatch");
        }

        return binding;
    }

    public static RenderResult ValidateRenderResult(
        RenderResult result,
        ReportRendererCapabilities capabilities)
    {
        ValidateCapabilities(capabilities);
        ArgumentNullException.ThrowIfNull(result);

        if (result.Bytes is null || result.Bytes.Length == 0)
        {
            throw Invalid("Render result bytes are required.", "report.renderer.invalid-result");
        }

        if (result.Bytes.Length > ReportingLimits.MaxOutputBytes)
        {
            throw Invalid("Render result exceeds the output size cap.", "report.limit.exceeded");
        }

        if (!string.Equals(
                result.MediaType,
                ReportFormats.MediaType(capabilities.Format),
                StringComparison.Ordinal))
        {
            throw Invalid(
                "Render result media type does not match the renderer format.",
                "report.renderer.invalid-result");
        }

        if (!IsSafeFileName(result.FileName, capabilities.Format))
        {
            throw Invalid(
                "Render result file name must be a safe relative name with the format extension.",
                "report.renderer.invalid-result");
        }

        if (result.Warnings is null || result.Warnings.Count > 50)
        {
            throw Invalid(
                "Render result warnings must be a bounded list.",
                "report.renderer.invalid-result");
        }

        foreach (var warning in result.Warnings)
        {
            if (string.IsNullOrWhiteSpace(warning) || warning.Length > 500
                || ReportValidationHelpers.HasControlCharacters(warning))
            {
                throw Invalid(
                    "Render result warnings must be safe bounded text.",
                    "report.renderer.invalid-result");
            }
        }

        if (string.IsNullOrWhiteSpace(result.CanonicalContentDescriptor)
            || result.CanonicalContentDescriptor.Length > 500
            || ReportValidationHelpers.HasControlCharacters(result.CanonicalContentDescriptor))
        {
            throw Invalid(
                "Render result requires a bounded canonical content descriptor.",
                "report.renderer.invalid-result");
        }

        return result;
    }

    private static bool IsSafeFileName(string? value, string format)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200)
        {
            return false;
        }

        if (value.Contains('/')
            || value.Contains('\\')
            || value.Contains(':')
            || value.Contains("..", StringComparison.Ordinal)
            || value.Any(char.IsControl)
            || value.StartsWith(".", StringComparison.Ordinal))
        {
            return false;
        }

        return value.EndsWith($".{format}", StringComparison.OrdinalIgnoreCase);
    }

    private static ReportingValidationException Invalid(string message, string code) =>
        new(message, code);
}
