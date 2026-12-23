using Microsoft.Extensions.Configuration;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Full-instance backup policy. Values come from the
/// <c>StoryForge:Backup</c> configuration section (environment variables such
/// as <c>STORYFORGE__BACKUP__ENABLED</c> bind there) or directly from the
/// process environment for CLI commands. Passphrases are never part of the
/// policy object; they are resolved from an environment variable or an
/// owner-only file only when a backup or restore runs.
/// </summary>
public sealed record BackupPolicy
{
    /// <summary>Configuration section that carries the backup policy.</summary>
    public const string Section = "StoryForge:Backup";

    public bool Enabled { get; init; }

    public double IntervalHours { get; init; } = 24;

    public int RetentionCount { get; init; } = 7;

    /// <summary>Optional destination directory for full-instance archives.</summary>
    public string? Destination { get; init; }

    /// <summary>Optional owner-only file that holds the backup passphrase.</summary>
    public string? PassphraseFile { get; init; }

    /// <summary>Reads the policy from an application configuration.</summary>
    public static BackupPolicy FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        return Create(
            section["Enabled"],
            section["IntervalHours"],
            section["RetentionCount"],
            section["Destination"],
            section["PassphraseFile"]);
    }

    /// <summary>Reads the policy from <c>STORYFORGE__BACKUP__*</c> variables.</summary>
    public static BackupPolicy FromEnvironment() =>
        Create(
            Environment.GetEnvironmentVariable("STORYFORGE__BACKUP__ENABLED"),
            Environment.GetEnvironmentVariable("STORYFORGE__BACKUP__INTERVALHOURS"),
            Environment.GetEnvironmentVariable("STORYFORGE__BACKUP__RETENTIONCOUNT"),
            Environment.GetEnvironmentVariable("STORYFORGE__BACKUP__DESTINATION"),
            Environment.GetEnvironmentVariable("STORYFORGE__BACKUP__PASSPHRASEFILE"));

    /// <summary>Validates the range and shape of the policy values.</summary>
    public BackupPolicy Validate()
    {
        if (double.IsNaN(IntervalHours)
            || double.IsInfinity(IntervalHours)
            || IntervalHours <= 0
            || IntervalHours > 24 * 366)
        {
            throw new ArgumentException(
                "StoryForge:Backup:IntervalHours must be greater than 0 and at most 8784.");
        }

        if (RetentionCount is < 1 or > 1000)
        {
            throw new ArgumentException(
                "StoryForge:Backup:RetentionCount must be between 1 and 1000.");
        }

        if (Destination is not null && string.IsNullOrWhiteSpace(Destination))
        {
            throw new ArgumentException(
                "StoryForge:Backup:Destination must not be blank when it is set.");
        }

        if (PassphraseFile is not null && string.IsNullOrWhiteSpace(PassphraseFile))
        {
            throw new ArgumentException(
                "StoryForge:Backup:PassphraseFile must not be blank when it is set.");
        }

        return this;
    }

    /// <summary>Resolves the destination directory for one data directory.</summary>
    public string ResolveDestination(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var root = Path.GetFullPath(dataDirectory);
        if (string.IsNullOrWhiteSpace(Destination))
        {
            return Path.Combine(root, "backups", "full");
        }

        var configured = Destination.Trim();
        var resolved = Path.IsPathFullyQualified(configured)
            ? Path.GetFullPath(configured)
            : Path.GetFullPath(configured, root);
        var backupsRoot = Path.GetFullPath(Path.Combine(root, "backups"));
        if (IsSameOrChild(resolved, root) && !IsSameOrChild(resolved, backupsRoot))
        {
            throw new ArgumentException(
                "StoryForge:Backup:Destination must be outside the data directory "
                + "or inside its excluded backups/ directory.");
        }

        return resolved;
    }

    private static bool IsSameOrChild(string path, string parent)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var normalizedPath = Path.TrimEndingDirectorySeparator(path);
        var normalizedParent = Path.TrimEndingDirectorySeparator(parent);
        if (normalizedPath.Equals(normalizedParent, comparison))
        {
            return true;
        }

        var prefix = normalizedParent.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedParent
            : normalizedParent + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(prefix, comparison);
    }

    /// <summary>
    /// Resolves the backup passphrase. The environment variable is checked
    /// first, then the explicit file, the policy file and the environment file.
    /// The value is never logged or echoed in an error message.
    /// </summary>
    public string ResolvePassphrase(string? explicitFile = null)
    {
        var environment = Environment.GetEnvironmentVariable("STORYFORGE_BACKUP_PASSPHRASE");
        if (!string.IsNullOrEmpty(environment))
        {
            return ValidatePassphrase(environment);
        }

        var file = explicitFile
            ?? PassphraseFile
            ?? Environment.GetEnvironmentVariable("STORYFORGE_BACKUP_PASSPHRASE_FILE");
        if (string.IsNullOrWhiteSpace(file))
        {
            throw new InvalidOperationException(
                "A backup passphrase is required. Set STORYFORGE_BACKUP_PASSPHRASE, "
                + "STORYFORGE_BACKUP_PASSPHRASE_FILE, StoryForge:Backup:PassphraseFile "
                + "or pass --passphrase-file.");
        }

        var path = Path.GetFullPath(file);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                "The backup passphrase file was not found.",
                path);
        }

        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode shared =
                UnixFileMode.GroupRead
                | UnixFileMode.GroupWrite
                | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead
                | UnixFileMode.OtherWrite
                | UnixFileMode.OtherExecute;
            if ((File.GetUnixFileMode(path) & shared) != 0)
            {
                throw new ArgumentException(
                    "The backup passphrase file must be owner-only (0600).");
            }
        }

        var password = File.ReadAllText(path).TrimEnd('\r', '\n');
        if (password.Length == 0)
        {
            throw new ArgumentException("The backup passphrase file is empty.");
        }

        return ValidatePassphrase(password);
    }

    private static string ValidatePassphrase(string passphrase)
    {
        if (passphrase.Length < 12)
        {
            throw new ArgumentException(
                "The backup passphrase must be at least 12 characters long.");
        }

        return passphrase;
    }

    private static BackupPolicy Create(
        string? enabled,
        string? intervalHours,
        string? retentionCount,
        string? destination,
        string? passphraseFile)
    {
        var policy = new BackupPolicy
        {
            Enabled = ParseBoolean(enabled, "StoryForge:Backup:Enabled"),
            IntervalHours = ParseDouble(
                intervalHours,
                24,
                "StoryForge:Backup:IntervalHours"),
            RetentionCount = ParseInteger(
                retentionCount,
                7,
                "StoryForge:Backup:RetentionCount"),
            Destination = string.IsNullOrWhiteSpace(destination) ? null : destination.Trim(),
            PassphraseFile = string.IsNullOrWhiteSpace(passphraseFile)
                ? null
                : passphraseFile.Trim(),
        };
        return policy.Validate();
    }

    private static bool ParseBoolean(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (bool.TryParse(value.Trim(), out var parsed))
        {
            return parsed;
        }

        throw new ArgumentException($"{name} must be true or false.");
    }

    private static double ParseDouble(string? value, double fallback, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (double.TryParse(
                value.Trim(),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed))
        {
            return parsed;
        }

        throw new ArgumentException($"{name} must be a number.");
    }

    private static int ParseInteger(string? value, int fallback, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (int.TryParse(
                value.Trim(),
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed))
        {
            return parsed;
        }

        throw new ArgumentException($"{name} must be an integer.");
    }
}
