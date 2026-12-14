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
                    message,
                    exception = exception?.ToString(),
                });

                var today = DateOnly.FromDateTime(now.UtcDateTime);
                if (_writer is null || _day != today)
                {
                    _writer?.Dispose();
                    Directory.CreateDirectory(_directory);
                    HostPermissions.RestrictDirectory(_directory);
                    var path = Path.Combine(_directory, $"host-{today:yyyyMMdd}.jsonl");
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
                }

                _writer.WriteLine(line);
            }
            catch (Exception)
            {
                // A log write must never break a request or the host.
            }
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
