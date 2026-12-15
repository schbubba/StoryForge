using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Logging;

/// <summary>
/// Appends one JSON line per log entry to <c>data/logs/host-&lt;date&gt;.jsonl</c>.
/// The diagnostics bundle reads this file, so a host started by hand or by a
/// service manager still carries logs. A write failure never breaks a request.
/// </summary>
internal sealed class HostLogFileProvider : ILoggerProvider
{
    /// <summary>How many days of host log files the host keeps, today included.</summary>
    private const int RetentionDays = 14;

    private const string FilePrefix = "host-";
    private const int DateLength = 8;

    private readonly string _directory;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private DateOnly _day;

    /// <param name="directory">The directory that holds the log files.</param>
    /// <param name="time">The clock. A test passes a fixed clock to move the day.</param>
    public HostLogFileProvider(string directory, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        _time = time ?? TimeProvider.System;
    }

    public ILogger CreateLogger(string categoryName) =>
        new HostLogFileLogger(this, categoryName);

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    internal void Write(
        string category,
        LogLevel level,
        EventId eventId,
        string message,
        Exception? exception)
    {
        lock (_gate)
        {
            try
            {
                var now = _time.GetUtcNow();
                var line = JsonSerializer.Serialize(new
                {
                    time = now,
                    level = level.ToString(),
                    category,
                    eventId = eventId.Id,
                    message = SecretRedaction.Redact(message),
                    exception = exception is null
                        ? null
                        : SecretRedaction.Redact(exception.ToString()),
                });

                var today = DateOnly.FromDateTime(now.UtcDateTime);
                var opened = false;
                if (_writer is null || _day != today)
                {
                    _writer?.Dispose();
                    Directory.CreateDirectory(_directory);
                    HostPermissions.RestrictDirectory(_directory);
                    var path = Path.Combine(
                        _directory,
                        $"{FilePrefix}{today:yyyyMMdd}.jsonl");
                    _writer = new StreamWriter(
                        new FileStream(
                            path,
                            FileMode.Append,
                            FileAccess.Write,
                            FileShare.Read),
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                    {
                        AutoFlush = true,
                    };
                    HostPermissions.RestrictFile(path);
                    _day = today;
                    opened = true;
                }

                _writer.WriteLine(line);
                if (opened)
                {
                    // Prune after the line is safe, so a failed sweep cannot
                    // drop the entry.
                    DeleteExpired(today);
                }
            }
            catch (Exception)
            {
                // A log write must never break a request or the host.
            }
        }
    }

    /// <summary>
    /// Deletes a host log file older than the retention. Only a name this
    /// provider writes is a candidate, so another file in the directory stays.
    /// </summary>
    private void DeleteExpired(DateOnly today)
    {
        var oldestKept = today.AddDays(-(RetentionDays - 1));
        foreach (var path in Directory.EnumerateFiles(_directory, $"{FilePrefix}*.jsonl"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!name.StartsWith(FilePrefix, StringComparison.Ordinal)
                || name.Length != FilePrefix.Length + DateLength
                || !DateOnly.TryParseExact(
                    name[FilePrefix.Length..],
                    "yyyyMMdd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var day))
            {
                continue;
            }

            if (day < oldestKept)
            {
                TryDelete(path);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class HostLogFileLogger : ILogger
    {
        private readonly HostLogFileProvider _provider;
        private readonly string _category;

        public HostLogFileLogger(HostLogFileProvider provider, string category)
        {
            _provider = provider;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            _provider.Write(
                _category,
                logLevel,
                eventId,
                formatter(state, exception),
                exception);
        }
    }
}
