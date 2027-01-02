using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace CronusFlow.Data.SqlServer;

/// <summary>
/// Host-owned SQL Server connection configuration. Passwords and connection
/// strings stay internal to the provider assembly and are never written to
/// diagnostics, module contracts or backups.
/// </summary>
public sealed class CronusFlowSqlServerOptions
{
    private static readonly Regex ApplicationNamePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly string _password;

    public CronusFlowSqlServerOptions(
        string host,
        int port,
        string database,
        string username,
        string password,
        bool encrypt = true,
        bool trustServerCertificate = false,
        bool pooling = true,
        int maxPoolSize = 100,
        int connectTimeoutSeconds = 5,
        int commandTimeoutSeconds = 30,
        string applicationName = "cronusflow-module")
    {
        ValidatePart(host, 255, nameof(host), "A bounded host-owned SQL Server host is required.");
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(
                nameof(port),
                "The SQL Server port must be between 1 and 65535.");
        }

        ValidatePart(database, 128, nameof(database), "A bounded host-owned SQL Server database is required.");
        ValidatePart(username, 128, nameof(username), "A bounded host-owned SQL Server username is required.");
        if (string.IsNullOrEmpty(password)
            || password.Any(char.IsControl)
            || password.Contains('\0'))
        {
            throw new ArgumentException("A host-owned SQL Server password is required.", nameof(password));
        }

        if (trustServerCertificate && !encrypt)
        {
            throw new ArgumentException(
                "TrustServerCertificate requires encryption to be enabled.",
                nameof(trustServerCertificate));
        }

        if (maxPoolSize is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxPoolSize),
                "The SQL Server pool cap must be between 1 and 1000.");
        }

        if (connectTimeoutSeconds is < 1 or > 120)
        {
            throw new ArgumentOutOfRangeException(
                nameof(connectTimeoutSeconds),
                "The SQL Server connect timeout must be between 1 and 120 seconds.");
        }

        if (commandTimeoutSeconds is < 1 or > 600)
        {
            throw new ArgumentOutOfRangeException(
                nameof(commandTimeoutSeconds),
                "The SQL Server command timeout must be between 1 and 600 seconds.");
        }

        if (string.IsNullOrWhiteSpace(applicationName) || !ApplicationNamePattern.IsMatch(applicationName))
        {
            throw new ArgumentException(
                "A bounded SQL Server application name is required.",
                nameof(applicationName));
        }

        Host = host.Trim();
        Port = port;
        Database = database.Trim();
        Username = username.Trim();
        _password = password;
        Encrypt = encrypt;
        TrustServerCertificate = trustServerCertificate;
        Pooling = pooling;
        MaxPoolSize = maxPoolSize;
        ConnectTimeoutSeconds = connectTimeoutSeconds;
        CommandTimeoutSeconds = commandTimeoutSeconds;
        ApplicationName = applicationName;
    }

    public string Host { get; }

    public int Port { get; }

    public string Database { get; }

    public string Username { get; }

    public bool Encrypt { get; }

    public bool TrustServerCertificate { get; }

    public bool Pooling { get; }

    public int MaxPoolSize { get; }

    public int ConnectTimeoutSeconds { get; }

    public int CommandTimeoutSeconds { get; }

    public string ApplicationName { get; }

    public override string ToString() => $"sqlserver://{Host}:{Port}/{Database}";

    internal string CreateConnectionString(string? databaseOverride = null)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = Port == 1433 ? Host : $"{Host},{Port}",
            InitialCatalog = databaseOverride ?? Database,
            UserID = Username,
            Password = _password,
            ApplicationName = ApplicationName,
            Pooling = Pooling,
            MaxPoolSize = MaxPoolSize,
            MinPoolSize = 0,
            ConnectTimeout = ConnectTimeoutSeconds,
            CommandTimeout = CommandTimeoutSeconds,
            Encrypt = Encrypt,
            TrustServerCertificate = TrustServerCertificate,
            MultipleActiveResultSets = false,
        };
        return builder.ConnectionString;
    }

    private static void ValidatePart(
        string? value,
        int maxLength,
        string parameterName,
        string message)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maxLength
            || value.Any(char.IsControl)
            || value.Contains(';')
            || value.Contains('\0'))
        {
            throw new ArgumentException(message, parameterName);
        }
    }
}
