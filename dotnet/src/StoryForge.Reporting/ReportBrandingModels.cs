namespace StoryForge.Reporting;

/// <summary>Validated organization logo asset metadata used by report templates.</summary>
public sealed record ReportBrandingLogo(
    string AssetId,
    string MediaType,
    long ByteLength,
    string AltText);

/// <summary>Organization-level reporting branding defaults.</summary>
public sealed record ReportBranding(
    string SchemaVersion,
    string OrganizationId,
    IReadOnlyDictionary<string, string> Colors,
    string? HeaderText = null,
    string? FooterText = null,
    ReportBrandingLogo? Logo = null);

/// <summary>Stored organization branding with its last update time.</summary>
public sealed record ReportBrandingRecord(
    ReportBranding Branding,
    DateTimeOffset UpdatedAt);

/// <summary>Controlled project selection of one published organization template.</summary>
public sealed record ReportProjectTemplateOverrideRecord(
    string OrganizationId,
    string ProjectId,
    string TemplateKey,
    int TemplateVersion,
    DateTimeOffset UpdatedAt);

public static class ReportBrandingDefaults
{
    public static ReportBranding Create(string organizationId) =>
        new(
            ReportingSchemaVersions.Branding,
            organizationId,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["primary"] = "#1F2937",
                ["accent"] = "#2563EB",
                ["background"] = "#FFFFFF",
            });
}

/// <summary>Validates organization branding defaults and template logo references.</summary>
public static class ReportBrandingValidator
{
    public const string InvalidCode = "report.branding.invalid";
    public const string LogoInvalidCode = "report.branding.logo.invalid";
    public const string LogoNotFoundCode = "report.template.logo-not-found";

    private static readonly IReadOnlySet<string> AllowedLogoMediaTypes =
        new HashSet<string>(
            ["image/png", "image/jpeg", "image/webp"],
            StringComparer.OrdinalIgnoreCase);

    public static ReportBranding Validate(ReportBranding branding)
    {
        ArgumentNullException.ThrowIfNull(branding);
        if (!string.Equals(
                branding.SchemaVersion,
                ReportingSchemaVersions.Branding,
                StringComparison.Ordinal))
        {
            throw Invalid("schemaVersion is not the approved branding schema version.", "report.version.invalid");
        }

        ReportingIdentifiers.Validate(branding.OrganizationId, "organizationId");
        if (branding.Colors is null)
        {
            throw Invalid("colors must be a dictionary.", InvalidCode);
        }

        if (branding.Colors.Count > ReportingLimits.MaxTemplateColors)
        {
            throw Invalid(
                $"colors can contain at most {ReportingLimits.MaxTemplateColors} entries.",
                InvalidCode);
        }

        foreach (var (token, color) in branding.Colors)
        {
            if (!ReportingIdentifiers.IsValid(token))
            {
                throw Invalid(
                    "color token names must be safe identifiers.",
                    InvalidCode);
            }

            ReportValidationHelpers.RequireColor(color, $"colors['{token}']", InvalidCode);
        }

        ValidatePlainText(branding.HeaderText, "headerText");
        ValidatePlainText(branding.FooterText, "footerText");
        if (branding.Logo is not null)
        {
            ValidateLogo(branding.Logo);
        }

        return branding;
    }

    public static ReportBrandingLogo ValidateLogo(ReportBrandingLogo logo)
    {
        ArgumentNullException.ThrowIfNull(logo);
        ReportingIdentifiers.Validate(logo.AssetId, "logo.assetId", LogoInvalidCode);
        var mediaType = logo.MediaType?.Trim() ?? string.Empty;
        if (!AllowedLogoMediaTypes.Contains(mediaType))
        {
            throw Invalid(
                "logo.mediaType must be image/png, image/jpeg or image/webp.",
                LogoInvalidCode);
        }

        if (logo.ByteLength < 1 || logo.ByteLength > ReportingLimits.MaxAssetBytes)
        {
            throw Invalid(
                $"logo.byteLength must be between 1 and {ReportingLimits.MaxAssetBytes} bytes.",
                LogoInvalidCode);
        }

        var altText = ReportValidationHelpers.RequireText(
            logo.AltText,
            200,
            "logo.altText",
            LogoInvalidCode,
            plain: true);
        ReportValidationHelpers.RejectExternalReferences(
            altText,
            "logo.altText",
            LogoInvalidCode);
        return logo;
    }

    public static void ValidateTemplateLogo(ReportTemplate template, ReportBranding branding)
    {
        ArgumentNullException.ThrowIfNull(template);
        Validate(branding);
        if (string.IsNullOrWhiteSpace(template.LogoAssetId))
        {
            return;
        }

        if (branding.Logo is null
            || !string.Equals(
                branding.Logo.AssetId,
                template.LogoAssetId,
                StringComparison.Ordinal))
        {
            throw Invalid(
                "Template logoAssetId does not reference a validated organization branding asset.",
                LogoNotFoundCode);
        }

        ValidateLogo(branding.Logo);
    }

    private static void ValidatePlainText(string? value, string field)
    {
        var text = ReportValidationHelpers.OptionalText(
            value,
            ReportingLimits.MaxTitleLength,
            field,
            InvalidCode,
            plain: true);
        if (text is not null)
        {
            ReportValidationHelpers.RejectExternalReferences(text, field, InvalidCode);
        }
    }

    private static ReportingValidationException Invalid(string message, string code) =>
        new(message, code);
}
