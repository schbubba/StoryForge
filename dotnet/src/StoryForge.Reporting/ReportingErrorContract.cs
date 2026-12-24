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
    public const string IdentifierInvalid = "report.identifier.invalid";
    public const string VersionInvalid = "report.version.invalid";
    public const string ValidationFailed = "reporting.validation-failed";
    public const string RequestFailed = "report.request.failed";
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
            [ReportingErrorCodes.IdentifierInvalid] =
                "A report identifier is invalid.",
            [ReportingErrorCodes.VersionInvalid] =
                "A report version is invalid.",
            [ReportingErrorCodes.ValidationFailed] =
                "The report request is not valid.",
            [ReportingErrorCodes.RequestFailed] =
                "The report request failed.",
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
