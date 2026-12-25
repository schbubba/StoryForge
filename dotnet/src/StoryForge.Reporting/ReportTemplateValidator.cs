namespace StoryForge.Reporting;

/// <summary>Validates declarative templates and rejects unsafe layout fields.</summary>
public static class ReportTemplateValidator
{
    public const string UnsafeFieldCode = "report.template.unsafe-field";
    public const string InvalidCode = "report.template.invalid";

    public static ReportTemplate Validate(ReportTemplate template, ReportBranding? branding = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!string.Equals(
                template.SchemaVersion,
                ReportingSchemaVersions.Template,
                StringComparison.Ordinal))
        {
            throw Invalid("schemaVersion is not the approved template schema version.", "report.version.invalid");
        }

        ReportingIdentifiers.Validate(template.OrganizationId, "organizationId");
        ReportingIdentifiers.Validate(template.TemplateKey, "templateKey");
        ReportingIdentifiers.ValidateVersion(template.Version, "version");
        if (!ReportDefinitionStatuses.IsValid(template.Status))
        {
            throw Invalid("status must be draft, published or archived.", "report.status.invalid");
        }

        var title = ReportValidationHelpers.RequireText(
            template.Title,
            ReportingLimits.MaxTitleLength,
            "title",
            InvalidCode,
            plain: true);
        ReportValidationHelpers.RejectExternalReferences(title, "title", UnsafeFieldCode);

        if (template.Page is null)
        {
            throw Invalid("page settings are required.", InvalidCode);
        }

        if (!ReportPageSizes.IsValid(template.Page.PageSize))
        {
            throw Invalid("page.pageSize must be a4 or letter.", InvalidCode);
        }

        if (!ReportOrientations.IsValid(template.Page.Orientation))
        {
            throw Invalid("page.orientation must be portrait or landscape.", InvalidCode);
        }

        ValidateMargin(template.Page.MarginTopMm, "page.marginTopMm");
        ValidateMargin(template.Page.MarginRightMm, "page.marginRightMm");
        ValidateMargin(template.Page.MarginBottomMm, "page.marginBottomMm");
        ValidateMargin(template.Page.MarginLeftMm, "page.marginLeftMm");

        if (template.Typography is null)
        {
            throw Invalid("typography settings are required.", InvalidCode);
        }

        if (template.Typography.FontFamilies is null
            || template.Typography.FontFamilies.Count == 0
            || template.Typography.FontFamilies.Count > ReportingLimits.MaxTemplateFonts)
        {
            throw Invalid(
                $"typography.fontFamilies must contain 1 to {ReportingLimits.MaxTemplateFonts} entries.",
                InvalidCode);
        }

        foreach (var family in template.Typography.FontFamilies)
        {
            ReportValidationHelpers.RequireFontFamily(
                family,
                "typography.fontFamilies",
                UnsafeFieldCode);
        }

        if (!ReportValidationHelpers.IsGenericFontFallback(
                template.Typography.FontFamilies[^1]))
        {
            throw Invalid(
                "typography.fontFamilies must end with a generic fallback family (sans-serif, serif or monospace).",
                InvalidCode);
        }

        if (template.Typography.BaseFontSizePt is < 6 or > 48)
        {
            throw Invalid("typography.baseFontSizePt must be between 6 and 48.", InvalidCode);
        }

        if (template.Typography.Colors is not null)
        {
            if (template.Typography.Colors.Count > ReportingLimits.MaxTemplateColors)
            {
                throw Invalid(
                    $"typography.colors can contain at most {ReportingLimits.MaxTemplateColors} entries.",
                    InvalidCode);
            }

            foreach (var (token, color) in template.Typography.Colors)
            {
                if (!ReportingIdentifiers.IsValid(token))
                {
                    throw Invalid(
                        "typography.colors token names must be safe identifiers.",
                        UnsafeFieldCode);
                }

                ReportValidationHelpers.RequireColor(
                    color,
                    $"typography.colors['{token}']",
                    UnsafeFieldCode);
            }
        }

        var header = ReportValidationHelpers.OptionalText(
            template.HeaderText,
            ReportingLimits.MaxTitleLength,
            "headerText",
            UnsafeFieldCode,
            plain: true);
        if (header is not null)
        {
            ReportValidationHelpers.RejectExternalReferences(
                header,
                "headerText",
                UnsafeFieldCode);
        }

        var footer = ReportValidationHelpers.OptionalText(
            template.FooterText,
            ReportingLimits.MaxTitleLength,
            "footerText",
            UnsafeFieldCode,
            plain: true);
        if (footer is not null)
        {
            ReportValidationHelpers.RejectExternalReferences(
                footer,
                "footerText",
                UnsafeFieldCode);
        }

        if (!string.IsNullOrWhiteSpace(template.LogoAssetId)
            && !ReportingIdentifiers.IsValid(template.LogoAssetId))
        {
            throw Invalid(
                "logoAssetId must be a safe identifier without path characters.",
                UnsafeFieldCode);
        }

        if (template.AllowedBlocks is null || template.AllowedBlocks.Count == 0)
        {
            throw Invalid("allowedBlocks must contain at least one block kind.", InvalidCode);
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var block in template.AllowedBlocks)
        {
            if (!ReportBlockKinds.IsKnown(block))
            {
                throw Invalid($"Unsupported block kind '{block}'.", "report.block.unknown");
            }

            if (!allowed.Add(block))
            {
                throw Invalid($"Block kind '{block}' is listed more than once.", InvalidCode);
            }
        }

        if (branding is not null)
        {
            ReportBrandingValidator.ValidateTemplateLogo(template, branding);
        }

        return template;
    }

    private static void ValidateMargin(decimal margin, string field)
    {
        if (margin is < 0 or > 50)
        {
            throw Invalid($"{field} must be between 0 and 50 mm.", InvalidCode);
        }
    }

    private static ReportingValidationException Invalid(string message, string code) =>
        new(message, code);
}
