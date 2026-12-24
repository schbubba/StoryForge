namespace StoryForge.Reporting;

public static class ReportFormats
{
    public const string Xlsx = "xlsx";
    public const string Docx = "docx";
    public const string Pdf = "pdf";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(
        [Xlsx, Docx, Pdf],
        StringComparer.Ordinal);

    public static bool IsValid(string? value) =>
        value is not null && All.Contains(value);

    public static string? MediaType(string? format) => format switch
    {
        Xlsx => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        Docx => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        Pdf => "application/pdf",
        _ => null,
    };
}
