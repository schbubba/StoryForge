namespace StoryForge.Reporting;

/// <summary>Stable reporting error codes from the reporting design.</summary>
public static class ReportingErrorCodes
{
    public const string BindingNotFound = "report.binding.not_found";
    public const string FieldNotAllowed = "report.field_not_allowed";
    public const string TemplateIncompatible = "report.template_incompatible";
    public const string LimitExceeded = "report.limit.exceeded";
    public const string GenerationForbidden = "report.generation.forbidden";
    public const string RendererFailed = "report.renderer.failed";
    public const string RendererTimeout = "report.renderer.timeout";
    public const string RendererMemoryLimit = "report.renderer.memory-limit";
    public const string RendererInvalidHtml = "report.renderer.invalid-html";
    public const string IdentifierInvalid = "report.identifier.invalid";
    public const string VersionInvalid = "report.version.invalid";
    public const string ValidationFailed = "reporting.validation-failed";
    public const string RequestFailed = "report.request.failed";
    public const string NotFound = "report.not_found";
    public const string RequestInvalid = "report.request.invalid";
    public const string VersionExists = "report.version.exists";
    public const string VersionImmutable = "report.version.immutable";
    public const string TemplateNotFound = "report.template.not_found";
    public const string TemplateLogoNotFound = "report.template.logo-not-found";
    public const string BrandingInvalid = "report.branding.invalid";
    public const string BrandingLogoInvalid = "report.branding.logo.invalid";
    public const string ProjectTemplateNotFound = "report.project-template.not-found";
}

/// <summary>Safe Problem Details payload for a reporting error.</summary>
public sealed record ReportingProblem(string Code, string Message);

/// <summary>
/// Maps reporting failures to stable codes and generic messages. It never
/// echoes source rows, parameters, prompts, document bytes, paths or secrets.
/// </summary>
public static class ReportingErrorContract
{
    private static readonly IReadOnlyDictionary<string, string> SafeMessages =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ReportingErrorCodes.BindingNotFound] =
                "A requested report binding was not found.",
            [ReportingErrorCodes.FieldNotAllowed] =
                "A requested report field is not allowed.",
            [ReportingErrorCodes.TemplateIncompatible] =
                "The report template is not compatible with the requested report.",
            [ReportingErrorCodes.LimitExceeded] =
                "The report request exceeds an approved limit.",
            [ReportingErrorCodes.GenerationForbidden] =
                "Report generation is not permitted.",
            [ReportingErrorCodes.RendererFailed] =
                "The report renderer failed.",
            [ReportingErrorCodes.RendererTimeout] =
                "The report renderer timed out.",
            [ReportingErrorCodes.RendererMemoryLimit] =
                "The report renderer exceeded its memory limit.",
            [ReportingErrorCodes.RendererInvalidHtml] =
                "The report renderer rejected unsafe report markup.",
            [ReportingErrorCodes.IdentifierInvalid] =
                "A report identifier is invalid.",
            [ReportingErrorCodes.VersionInvalid] =
                "A report version is invalid.",
            [ReportingErrorCodes.ValidationFailed] =
                "The report request is not valid.",
            [ReportingErrorCodes.RequestFailed] =
                "The report request failed.",
            [ReportingErrorCodes.NotFound] =
                "The report resource was not found.",
            [ReportingErrorCodes.RequestInvalid] =
                "The report request is not valid.",
            [ReportingErrorCodes.VersionExists] =
                "That report version already exists.",
            [ReportingErrorCodes.VersionImmutable] =
                "Published report versions are immutable.",
            [ReportingErrorCodes.TemplateNotFound] =
                "The report template version was not found.",
            [ReportingErrorCodes.TemplateLogoNotFound] =
                "The template logo is not a validated organization branding asset.",
            [ReportingErrorCodes.BrandingInvalid] =
                "The report branding defaults are not valid.",
            [ReportingErrorCodes.BrandingLogoInvalid] =
                "The report branding logo is not valid.",
            [ReportingErrorCodes.ProjectTemplateNotFound] =
                "Published report template version was not found.",
            ["report.version.invalid"] =
                "A report version is invalid.",
            ["report.status.invalid"] =
                "The report status is not valid.",
            ["report.scope.invalid"] =
                "The report scope is not valid.",
            ["report.policy.invalid"] =
                "The report policy is not valid.",
            ["report.format.invalid"] =
                "The report format is not supported.",
            ["report.parameter.invalid"] =
                "A report parameter is not valid.",
            ["report.field.not_found"] =
                "A requested report field was not found.",
            ["report.block.unknown"] =
                "A requested report block is not supported.",
            ["report.section.invalid"] =
                "A report section is not valid.",
            ["report.definition.invalid"] =
                "The report definition is not valid.",
            ["report.template.unsafe-field"] =
                "The report template contains an unsafe field.",
            ["report.template.invalid"] =
                "The report template is not valid.",
            ["report.template.scope-mismatch"] =
                "The report template belongs to a different organization.",
            ["report.template.version-mismatch"] =
                "The report template version does not match the definition.",
            ["report.template.block-not-allowed"] =
                "The report template does not allow a requested block.",
            ["report.template.not-published"] =
                "The report template version must be published.",
            ["report.branding.corrupt"] =
                "Stored report branding is not valid.",
            ["report.renderer.unsupported-block"] =
                "A requested report block is not supported by the renderer.",
            ["report.renderer.unsupported-format"] =
                "The report format is not supported by a configured renderer.",
            ["report.renderer.invalid-capabilities"] =
                "A report renderer capability declaration is not valid.",
            ["report.version.not_found"] =
                "The report version was not found.",
            ["report.version.not_published"] =
                "The report version must be published.",
            ["report.generation.not_found"] =
                "The report generation was not found.",
            ["report.generation.not_completed"] =
                "The report generation has no completed output.",
            ["report.generation.conflict"] =
                "The report generation state does not allow that action.",
            ["report.generation.claim-conflict"] =
                "The report generation could not be claimed.",
            ["report.generation.lease-lost"] =
                "The report generation lease was lost.",
            ["report.generation.cancelled"] =
                "The report generation was cancelled.",
            ["report.generation.corrupt"] =
                "The stored report generation record is not valid.",
            ["report.idempotency.conflict"] =
                "The idempotency key was already used with a different request.",
            ["report.job.invalid"] =
                "The report generation job request is not valid.",
            ["report.snapshot.invalid"] =
                "The report snapshot is not valid.",
            ["report.snapshot.exists"] =
                "The report generation already has a snapshot.",
            ["report.snapshot.expired"] =
                "The report snapshot is not available.",
            ["report.lease_expired"] =
                "The report generation worker lease expired.",
            ["report.document.asset-missing"] =
                "A report image asset was not found.",
            ["report.renderer.asset-missing"] =
                "A report image asset was not found.",
            ["report.renderer.unsupported-media"] =
                "A report image media type is not supported.",
            ["report.renderer.invalid-image"] =
                "A report image asset is not valid.",
            ["report.renderer.invalid-format"] =
                "A report column format is not supported.",
            ["report.renderer.invalid-result"] =
                "The report renderer returned an invalid result.",
        };

    public static IReadOnlyDictionary<string, string> Messages => SafeMessages;

    public static bool IsKnown(string? code) =>
        code is not null && SafeMessages.ContainsKey(code);

    public static ReportingProblem ProblemFor(string? code)
    {
        if (code is not null && SafeMessages.TryGetValue(code, out var message))
        {
            return new ReportingProblem(code, message);
        }

        return new ReportingProblem(
            ReportingErrorCodes.RequestFailed,
            SafeMessages[ReportingErrorCodes.RequestFailed]);
    }
}
