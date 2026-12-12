using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.ShortDrama.Exports;

namespace StoryForge.App.Exports;

/// <summary>
/// Stores a project's credits and custom export profiles in
/// <c>export-settings.json</c> beside the project database. The file is optional;
/// a project with no file exports with built-in profiles and no credits.
/// </summary>
public sealed class ProjectExportSettingsStore
{
    public const string FileName = "export-settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Reads the project's settings, or returns defaults when absent.</summary>
    /// <exception cref="InvalidDataException">The file exists but is not usable.</exception>
    public async Task<ProjectExportSettings> LoadAsync(
        string projectDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var path = Path.Combine(projectDirectory, FileName);
        if (!File.Exists(path))
        {
            return ProjectExportSettings.Empty;
        }

        try
        {
            var settings = JsonSerializer.Deserialize<ProjectExportSettings>(
                await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false),
                JsonOptions);
            if (settings is null)
            {
                throw new InvalidDataException(
                    $"Export settings '{path}' contain no settings object.");
            }

            if (settings.SchemaVersion != ProjectExportSettings.CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    $"Export settings '{path}' use schema {settings.SchemaVersion}; "
                    + $"this build supports {ProjectExportSettings.CurrentSchemaVersion}.");
            }

            settings.Validate();
            return settings;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read export settings '{path}': {exception.Message}", exception);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                $"Export settings '{path}' are invalid: {exception.Message}", exception);
        }
    }

    /// <summary>Writes settings atomically, replacing the previous file.</summary>
    public async Task SaveAsync(
        string projectDirectory,
        ProjectExportSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        Directory.CreateDirectory(projectDirectory);
        var path = Path.Combine(projectDirectory, FileName);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(
                    temporary,
                    JsonSerializer.Serialize(settings, JsonOptions) + "\n",
                    cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }

            throw;
        }
    }
}
