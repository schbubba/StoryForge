using System.Text.Json;

namespace StoryForge.Reporting;

public sealed record ReportSnapshotDataset(
    string BindingId,
    string ProviderId,
    ReportDataset Dataset);

/// <summary>
/// Bounded canonical input snapshot. It holds the projected resolved datasets
/// and source references, never the parameter values or renderer output.
/// </summary>
public sealed record ReportInputSnapshot(
    string SchemaVersion,
    DateTimeOffset CapturedAt,
    DateTimeOffset AsOf,
    string TimeZone,
    string Locale,
    string ReportKey,
    int ReportVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string OrganizationLabel,
    string? ProjectLabel,
    string Sensitivity,
    IReadOnlyList<ReportSnapshotDataset> Datasets);

public static class ReportInputSnapshots
{
    public const string SchemaVersion = "storyforge.report-input-snapshot/v1";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public static byte[] Serialize(ReportInputSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Validate(snapshot);
        return JsonSerializer.SerializeToUtf8Bytes(snapshot, Json);
    }

    public static ReportInputSnapshot Deserialize(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0 || bytes.Length > ReportingLimits.MaxSnapshotBytes)
        {
            throw Invalid();
        }

        ReportInputSnapshot? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<ReportInputSnapshot>(bytes, Json);
        }
        catch (JsonException)
        {
            throw Invalid();
        }

        if (snapshot is null)
        {
            throw Invalid();
        }

        Validate(snapshot);
        return snapshot;
    }

    private static void Validate(ReportInputSnapshot snapshot)
    {
        if (!string.Equals(snapshot.SchemaVersion, SchemaVersion, StringComparison.Ordinal)
            || snapshot.CapturedAt == default
            || snapshot.AsOf == default
            || snapshot.Datasets is null
            || snapshot.Datasets.Count > ReportingLimits.MaxBindings)
        {
            throw Invalid();
        }

        if (!ReportSensitivities.IsValid(snapshot.Sensitivity)
            || snapshot.Sensitivity == ReportSensitivities.Restricted)
        {
            throw Invalid();
        }

        ReportingIdentifiers.Validate(snapshot.ReportKey, "snapshot.reportKey");
        ReportingIdentifiers.ValidateVersion(snapshot.ReportVersion, "snapshot.reportVersion");
        ReportingIdentifiers.Validate(snapshot.TemplateKey, "snapshot.templateKey");
        ReportingIdentifiers.ValidateVersion(snapshot.TemplateVersion, "snapshot.templateVersion");
        if (!ReportFormats.IsValid(snapshot.Format))
        {
            throw Invalid();
        }

        ReportValidationHelpers.RequireTimeZone(snapshot.TimeZone, "snapshot.timeZone");
        ReportValidationHelpers.RequireLocale(snapshot.Locale, "snapshot.locale");
        var bindings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in snapshot.Datasets)
        {
            if (item is null || item.Dataset is null)
            {
                throw Invalid();
            }

            ReportingIdentifiers.Validate(item.BindingId, "snapshot.bindingId");
            ReportingIdentifiers.Validate(item.ProviderId, "snapshot.providerId");
            if (!bindings.Add(item.BindingId)
                || !string.Equals(item.Dataset.ProviderId, item.ProviderId, StringComparison.Ordinal))
            {
                throw Invalid();
            }
        }
    }

    private static ReportingValidationException Invalid() =>
        new("The report snapshot is not valid.", "report.snapshot.invalid");
}
