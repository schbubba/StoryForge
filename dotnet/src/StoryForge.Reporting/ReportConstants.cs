namespace StoryForge.Reporting;

public static class ReportingSchemaVersions
{
    public const string Definition = "storyforge.report-definition/v1";
    public const string Template = "storyforge.report-template/v1";
    public const string DocumentModel = "storyforge.report-document-model/v1";
    public const string Branding = "storyforge.report-branding/v1";
}

public static class ReportDefinitionStatuses
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Archived = "archived";

    public static bool IsValid(string? value) =>
        value is Draft or Published or Archived;
}

public static class ReportScopeKinds
{
    public const string Project = "project";
    public const string Organization = "organization";

    public static bool IsValid(string? value) =>
        value is Project or Organization;
}

public static class ReportFieldPolicies
{
    public const string ProviderDefault = "provider-default";

    public static bool IsValid(string? value) =>
        value is ProviderDefault;
}

public static class ReportReviewPolicies
{
    public const string None = "none";
    public const string ArtifactReviewRequired = "artifact_review_required";

    public static bool IsValid(string? value) =>
        value is None or ArtifactReviewRequired;
}

public static class ReportSensitivities
{
    public const string Public = "public";
    public const string Internal = "internal";
    public const string Confidential = "confidential";
    public const string Restricted = "restricted";

    public static bool IsValid(string? value) =>
        value is Public or Internal or Confidential or Restricted;
}

public static class ReportValueTypes
{
    public const string Text = "text";
    public const string Number = "number";
    public const string Integer = "integer";
    public const string Boolean = "boolean";
    public const string Date = "date";
    public const string DateTime = "date_time";
    public const string Null = "null";

    public static bool IsScalar(string? value) =>
        value is Text or Number or Integer or Boolean or Date or DateTime;

    public static bool IsParameterType(string? value) =>
        value is Text or Number or Integer or Boolean or Date or DateTime or "timestamp" or "enum";
}

public static class ReportPageSizes
{
    public const string A4 = "a4";
    public const string Letter = "letter";

    public static bool IsValid(string? value) =>
        value is A4 or Letter;
}

public static class ReportOrientations
{
    public const string Portrait = "portrait";
    public const string Landscape = "landscape";

    public static bool IsValid(string? value) =>
        value is Portrait or Landscape;
}

public static class ReportTextAlignments
{
    public const string Left = "left";
    public const string Center = "center";
    public const string Right = "right";

    public static bool IsValid(string? value) =>
        value is Left or Center or Right;
}

public static class ReportChartKinds
{
    public const string Bar = "bar";
    public const string Line = "line";

    public static bool IsValid(string? value) =>
        value is Bar or Line;
}
