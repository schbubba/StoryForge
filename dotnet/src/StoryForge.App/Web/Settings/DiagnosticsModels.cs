namespace StoryForge.App.Web.Settings;

/// <summary>One diagnostics bundle on disk. It carries no absolute path.</summary>
public sealed record DiagnosticsBundleDto(
    string BundleId,
    DateTimeOffset CreatedAt,
    long SizeBytes,
    string DownloadUrl);
